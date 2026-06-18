from __future__ import annotations

from collections import defaultdict

from aci_worker.models import ClauseRecord, DefinitionRecord, EquationRecord, FigureRecord, RelationshipRecord, TableRecord, WorkerJobRequest
from aci_worker.storage import ProjectPaths, append_jsonl, clear_file, load_jsonl, read_manifest, write_json, write_manifest
from aci_worker.utils import clean_text, progress


def run(job: WorkerJobRequest) -> None:
    paths = ProjectPaths(job.project_directory)
    paths.ensure()
    clear_file(paths.json_path("relations.jsonl"))

    manifest = read_manifest(paths)
    manifest.status = "build-relations"
    write_manifest(paths, manifest)

    clauses = load_jsonl(paths.json_path("clauses.jsonl"), ClauseRecord)
    definitions = load_jsonl(paths.json_path("definitions.jsonl"), DefinitionRecord)
    tables = load_jsonl(paths.json_path("tables.jsonl"), TableRecord)
    figures = load_jsonl(paths.json_path("figures.jsonl"), FigureRecord)
    equations = load_jsonl(paths.json_path("equations.jsonl"), EquationRecord)

    progress("build-relations", "Loaded structured JSON artifacts.", 0.1)

    relations: list[RelationshipRecord] = []
    clause_by_number = {clause.clause_number: clause for clause in clauses if clause.clause_number}
    definitions_by_key = {}
    for definition in definitions:
        definitions_by_key[clean_text(definition.term).lower()] = definition
        for alias in definition.aliases:
            definitions_by_key[clean_text(alias).lower()] = definition

    for clause in clauses:
        for token in clause.referenced_clause_tokens:
            target = clause_by_number.get(token)
            if not target:
                continue
            relations.append(RelationshipRecord(
                id=f"REL_{len(relations) + 1:05d}",
                source_id=clause.id,
                target_id=target.id,
                relation_type="references",
                evidence_text=token,
                confidence=0.85,
            ))

    for definition in definitions:
        relations.append(RelationshipRecord(
            id=f"REL_{len(relations) + 1:05d}",
            source_id=definition.source_clause_id,
            target_id=definition.id,
            relation_type="defines",
            evidence_text=definition.term,
            confidence=0.92,
        ))

    for table in tables:
        relations.append(RelationshipRecord(
            id=f"REL_{len(relations) + 1:05d}",
            source_id=table.source_clause_id,
            target_id=table.id,
            relation_type="has_table",
            evidence_text=table.caption or table.id,
            confidence=0.88,
        ))

    for figure in figures:
        relations.append(RelationshipRecord(
            id=f"REL_{len(relations) + 1:05d}",
            source_id=figure.source_clause_id,
            target_id=figure.id,
            relation_type="has_figure",
            evidence_text=figure.caption or figure.id,
            confidence=0.8,
        ))

    updated_equations: list[EquationRecord] = []
    for equation in equations:
        relations.append(RelationshipRecord(
            id=f"REL_{len(relations) + 1:05d}",
            source_id=equation.source_clause_id,
            target_id=equation.id,
            relation_type="has_equation",
            evidence_text=equation.equation_text,
            confidence=0.9,
        ))
        for variable in equation.variables:
            key = clean_text(variable.name or variable.symbol).lower()
            definition = definitions_by_key.get(key) or definitions_by_key.get(clean_text(variable.symbol).lower())
            if definition:
                variable.definition_id = definition.id
                variable.name = variable.name or definition.term
                variable.confidence = max(variable.confidence, 0.82)
                relations.append(RelationshipRecord(
                    id=f"REL_{len(relations) + 1:05d}",
                    source_id=equation.id,
                    target_id=definition.id,
                    relation_type="uses_variable",
                    evidence_text=variable.symbol,
                    confidence=0.82,
                ))
        updated_equations.append(equation)

    clear_file(paths.json_path("equations.jsonl"))
    for equation in updated_equations:
        append_jsonl(paths.json_path("equations.jsonl"), equation)

    for relation in relations:
        append_jsonl(paths.json_path("relations.jsonl"), relation)

    adjacency = defaultdict(list)
    for relation in relations:
        adjacency[relation.source_id].append({
            "target_id": relation.target_id,
            "relation_type": relation.relation_type,
            "confidence": relation.confidence,
        })
    write_json(paths.graph_path("adjacency.json"), {"edges": len(relations), "adjacency": adjacency})

    manifest.status = "relations-ready"
    manifest.object_counts["relations"] = len(relations)
    write_manifest(paths, manifest)
    progress("build-relations", f"Built {len(relations)} relationships.", 1.0)
