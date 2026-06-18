from __future__ import annotations

import json
from datetime import datetime, timezone
from pathlib import Path
from typing import TypeVar

from pydantic import BaseModel

from aci_worker.models import ProjectManifest, WorkerJobRequest
from aci_worker.utils import ensure_parent

T = TypeVar("T", bound=BaseModel)


class ProjectPaths:
    def __init__(self, project_directory: str):
        self.root = Path(project_directory)
        self.json_dir = self.root / "json"
        self.markdown_dir = self.root / "markdown"
        self.assets_dir = self.markdown_dir / "assets"
        self.vectors_dir = self.root / "vectors"
        self.graph_dir = self.root / "graph"
        self.logs_dir = self.root / "logs"
        self.manifest_path = self.root / "manifest.json"

    def ensure(self) -> None:
        self.json_dir.mkdir(parents=True, exist_ok=True)
        self.markdown_dir.mkdir(parents=True, exist_ok=True)
        self.assets_dir.mkdir(parents=True, exist_ok=True)
        self.vectors_dir.mkdir(parents=True, exist_ok=True)
        self.graph_dir.mkdir(parents=True, exist_ok=True)
        self.logs_dir.mkdir(parents=True, exist_ok=True)

    def json_path(self, name: str) -> Path:
        return self.json_dir / name

    def markdown_path(self, name: str) -> Path:
        return self.markdown_dir / name

    def vector_path(self, name: str) -> Path:
        return self.vectors_dir / name

    def graph_path(self, name: str) -> Path:
        return self.graph_dir / name

    def log_path(self, name: str) -> Path:
        return self.logs_dir / name


def read_job(job_path: str) -> WorkerJobRequest:
    return WorkerJobRequest.model_validate_json(Path(job_path).read_text(encoding="utf-8-sig"))


def read_manifest(paths: ProjectPaths) -> ProjectManifest:
    if paths.manifest_path.exists():
        return ProjectManifest.model_validate_json(paths.manifest_path.read_text(encoding="utf-8-sig"))
    now = datetime.now(timezone.utc).isoformat()
    return ProjectManifest(
        document_id=paths.root.name,
        project_directory=str(paths.root),
        pdf_path="",
        status="created",
        created_at_utc=now,
        updated_at_utc=now,
    )


def write_manifest(paths: ProjectPaths, manifest: ProjectManifest) -> None:
    manifest.updated_at_utc = datetime.now(timezone.utc).isoformat()
    ensure_parent(paths.manifest_path)
    paths.manifest_path.write_text(manifest.model_dump_json(indent=2), encoding="utf-8")


def clear_file(path: Path) -> None:
    ensure_parent(path)
    path.write_text("", encoding="utf-8")


def append_jsonl(path: Path, model: BaseModel) -> None:
    ensure_parent(path)
    with path.open("a", encoding="utf-8") as handle:
        handle.write(model.model_dump_json(exclude_none=True) + "\n")


def append_text(path: Path, text: str) -> None:
    ensure_parent(path)
    with path.open("a", encoding="utf-8") as handle:
        handle.write(text)


def load_jsonl(path: Path, model_type: type[T]) -> list[T]:
    if not path.exists():
        return []
    items: list[T] = []
    with path.open("r", encoding="utf-8") as handle:
        for line in handle:
            line = line.strip()
            if not line:
                continue
            items.append(model_type.model_validate_json(line))
    return items


def write_json(path: Path, payload: dict) -> None:
    ensure_parent(path)
    path.write_text(json.dumps(payload, ensure_ascii=False, indent=2), encoding="utf-8")
