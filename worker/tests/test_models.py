from aci_worker.models import ChunkRecord, WorkerJobRequest


def test_worker_job_defaults():
    job = WorkerJobRequest(command="parse", project_directory="c:/tmp/project", document_id="doc-1")
    assert job.max_results == 8


def test_chunk_record_roundtrip():
    record = ChunkRecord(id="CHK_1", document_id="doc-1", source_id="CL_1", page=1, text="hello")
    payload = record.model_dump_json()
    loaded = ChunkRecord.model_validate_json(payload)
    assert loaded.id == "CHK_1"
