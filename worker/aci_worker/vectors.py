from __future__ import annotations

import concurrent.futures
import sqlite3
from pathlib import Path

from aci_worker.models import ChunkRecord, ProviderBag, VectorRecord, WorkerJobRequest
from aci_worker.providers.base import ProviderError
from aci_worker.providers.factory import create_provider
from aci_worker.storage import ProjectPaths, append_jsonl, clear_file, load_jsonl, read_manifest, write_manifest
from aci_worker.utils import clean_text, progress


def run(job: WorkerJobRequest) -> None:
    paths = ProjectPaths(job.project_directory)
    paths.ensure()
    clear_file(paths.vector_path("vectors.jsonl"))

    manifest = read_manifest(paths)
    manifest.status = "build-vectors"
    write_manifest(paths, manifest)

    chunks = load_jsonl(paths.json_path("chunks.jsonl"), ChunkRecord)
    if not chunks:
        progress("build-vectors", "No chunks available for indexing.", 1.0)
        return

    progress("build-vectors", f"Loaded {len(chunks)} chunks.", 0.1)
    _build_keyword_index(paths.vector_path("keyword.db"), chunks)
    progress("build-vectors", "Keyword index created.", 0.4)

    embedding_model = job.embedding_model or "mxbai-embed-large:latest"
    parallel_workers = _resolve_parallel_workers(job, len(chunks))

    if parallel_workers <= 1:
        provider = create_provider("ollama", job.providers)
        vector_count = _embed_chunks_sequential(paths, chunks, provider, embedding_model)
    else:
        progress(
            "build-vectors",
            f"Parallel embedding enabled with {parallel_workers} worker threads.",
            0.43,
        )
        vector_count = _embed_chunks_parallel(paths, chunks, job.providers, embedding_model, parallel_workers)

    manifest.status = "vectors-ready"
    manifest.object_counts["vectors"] = vector_count
    write_manifest(paths, manifest)
    progress("build-vectors", f"Vector index built with {vector_count} embeddings.", 1.0)


def _resolve_parallel_workers(job: WorkerJobRequest, chunk_count: int) -> int:
    if not job.enable_parallel_embeddings:
        return 1

    requested = job.embedding_parallel_workers if job.embedding_parallel_workers > 0 else 3
    bounded = max(2, min(8, requested))
    return max(1, min(bounded, chunk_count))


def _embed_chunks_sequential(paths: ProjectPaths, chunks: list[ChunkRecord], provider, embedding_model: str) -> int:
    vector_count = 0
    for index, chunk in enumerate(chunks, start=1):
        segment_vectors = _embed_chunk_with_fallback(provider, embedding_model, chunk.text)
        vector_count += _append_chunk_vectors(paths, chunk, segment_vectors)

        progress(
            "build-vectors",
            f"Embedded {index} / {len(chunks)} source chunks into {vector_count} vector rows.",
            0.4 + (0.6 * (index / len(chunks))),
        )

    return vector_count


def _embed_chunks_parallel(
    paths: ProjectPaths,
    chunks: list[ChunkRecord],
    providers: ProviderBag,
    embedding_model: str,
    workers: int,
) -> int:
    vector_count = 0
    completed = 0
    next_index = 0
    in_flight_limit = max(workers * 2, workers)
    future_map: dict[concurrent.futures.Future[list[list[float]]], tuple[int, ChunkRecord]] = {}

    with concurrent.futures.ThreadPoolExecutor(max_workers=workers) as executor:
        while next_index < len(chunks) and len(future_map) < in_flight_limit:
            chunk = chunks[next_index]
            future = executor.submit(_embed_chunk_task, chunk.text, embedding_model, providers)
            future_map[future] = (next_index, chunk)
            next_index += 1

        while future_map:
            done, _ = concurrent.futures.wait(
                future_map.keys(),
                return_when=concurrent.futures.FIRST_COMPLETED,
            )

            for future in done:
                _, chunk = future_map.pop(future)
                segment_vectors = future.result()
                vector_count += _append_chunk_vectors(paths, chunk, segment_vectors)
                completed += 1

                progress(
                    "build-vectors",
                    f"Embedded {completed} / {len(chunks)} source chunks into {vector_count} vector rows.",
                    0.4 + (0.6 * (completed / len(chunks))),
                )

            while next_index < len(chunks) and len(future_map) < in_flight_limit:
                chunk = chunks[next_index]
                future = executor.submit(_embed_chunk_task, chunk.text, embedding_model, providers)
                future_map[future] = (next_index, chunk)
                next_index += 1

    return vector_count


def _embed_chunk_task(chunk_text: str, embedding_model: str, providers: ProviderBag) -> list[list[float]]:
    provider = create_provider("ollama", providers)
    return _embed_chunk_with_fallback(provider, embedding_model, chunk_text)


def _append_chunk_vectors(paths: ProjectPaths, chunk: ChunkRecord, segment_vectors: list[list[float]]) -> int:
    if not segment_vectors:
        return 0

    appended = 0
    for segment_index, embedding in enumerate(segment_vectors, start=1):
        vector_id = chunk.id if len(segment_vectors) == 1 else f"{chunk.id}_S{segment_index:03d}"
        append_jsonl(
            paths.vector_path("vectors.jsonl"),
            VectorRecord(
                id=vector_id,
                source_id=chunk.source_id,
                page=chunk.page,
                text=chunk.text,
                embedding=embedding,
            ),
        )
        appended += 1

    return appended


def _embed_chunk_with_fallback(provider, embedding_model: str, chunk_text: str) -> list[list[float]]:
    segments = _split_for_embedding(chunk_text)
    embeddings: list[list[float]] = []

    for segment in segments:
        normalized = clean_text(segment)
        if not normalized:
            continue

        current = normalized
        while True:
            try:
                vector = provider.embed_texts(embedding_model, [current])[0]
                embeddings.append(vector)
                break
            except ProviderError as exc:
                if not _is_context_limit_error(exc):
                    raise
                reduced = _shrink_for_embedding(current)
                if reduced == current:
                    raise ProviderError(
                        "Ollama embedding input exceeded context length and could not be reduced safely."
                    ) from exc
                current = reduced

    return embeddings


def _split_for_embedding(text: str, max_chars: int = 1200) -> list[str]:
    normalized = clean_text(text)
    if not normalized:
        return []

    if len(normalized) <= max_chars:
        return [normalized]

    parts: list[str] = []
    current: list[str] = []
    current_len = 0

    tokens = normalized.replace("\n", " \n ").split(" ")
    for token in tokens:
        token_len = len(token) + 1
        if current and current_len + token_len > max_chars:
            parts.append(clean_text(" ".join(current)))
            overlap = current[-20:] if len(current) > 20 else current
            current = overlap.copy()
            current_len = len(" ".join(current))

        current.append(token)
        current_len += token_len

    if current:
        parts.append(clean_text(" ".join(current)))

    return [part for part in parts if part]


def _is_context_limit_error(error: Exception) -> bool:
    message = str(error).lower()
    return "context length" in message or "input length exceeds" in message or "too long" in message


def _shrink_for_embedding(text: str, min_chars: int = 160) -> str:
    normalized = clean_text(text)
    if len(normalized) <= min_chars:
        return normalized

    target = max(min_chars, int(len(normalized) * 0.75))
    shortened = normalized[:target].rstrip()
    if not shortened:
        return normalized
    return shortened


def _build_keyword_index(path: Path, chunks: list[ChunkRecord]) -> None:
    if path.exists():
        path.unlink()
    connection = sqlite3.connect(path)
    try:
        connection.execute("CREATE VIRTUAL TABLE chunk_index USING fts5(chunk_id, source_id, page UNINDEXED, text)")
        connection.executemany(
            "INSERT INTO chunk_index (chunk_id, source_id, page, text) VALUES (?, ?, ?, ?)",
            [(chunk.id, chunk.source_id, chunk.page, chunk.text) for chunk in chunks],
        )
        connection.commit()
    finally:
        connection.close()
