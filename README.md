# ACI Local PDF Intelligence

Local-first desktop MVP for importing large Arabic/English PDFs, extracting structured engineering content, storing it in deterministic local formats, building relationships, and answering grounded questions with citations.

## Stack

- `WPF (.NET 8)` for UI and orchestration
- `Python 3.14` for PDF parsing, OCR fallback, embeddings, graph build, and query pipeline
- `Ollama` for local embeddings and optional local query/parsing models

## Solution Layout

- `src/AciPdfIntelligence.App`: WPF shell, MVVM screens, worker orchestration
- `src/AciPdfIntelligence.Core`: shared contracts, settings, storage, worker process service
- `worker/aci_worker`: Python CLI pipeline with `parse`, `build-relations`, `build-vectors`, and `query`
- `docs/SCHEMAS.md`: human-readable data contract reference

## Local Setup

1. Install Python dependencies:
   ```powershell
   cd worker
   python -m pip install -r requirements.txt
   ```
2. Make sure `Ollama` is running and the local models exist:
   - `qwen2.5-coder:7b`
   - `nomic-embed-text:latest`
3. Install Tesseract if OCR is needed, then set the path in the app Settings screen.
4. Build and run the desktop app:
   ```powershell
   dotnet build AciPdfIntelligence.slnx
   dotnet run --project src/AciPdfIntelligence.App
   ```

## Processing Output

Each imported document is written locally under:

```text
/project/{documentId}/
  manifest.json
  /json/
    clauses.jsonl
    definitions.jsonl
    tables.jsonl
    figures.jsonl
    equations.jsonl
    relations.jsonl
    chunks.jsonl
  /markdown/
  /vectors/
  /graph/
  /logs/
```

## Notes

- The app never returns an answer without source snippets.
- Retrieval is hybrid: SQLite FTS5 + vector similarity + relationship expansion.
- The worker CLI accepts a JSON job file and streams NDJSON progress events back to the WPF app.
