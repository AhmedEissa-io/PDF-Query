# JSON Schemas

These are the canonical local data contracts implemented by the worker and consumed by the desktop app.

## Base Structured Record

```json
{
  "schema_version": "1.0",
  "id": "CL_22_5_1",
  "document_id": "aci-2019-20260409030100",
  "object_type": "clause",
  "page_start": 412,
  "page_end": 412,
  "hierarchy": {
    "chapter": "22",
    "section": "22.5",
    "subsection": "22.5.1",
    "clause_path": ["22", "5", "1"],
    "parent_id": "CL_22_5"
  },
  "raw_text": "original extracted text",
  "cleaned_text": "normalized text",
  "language": "en",
  "source_bbox": {
    "page": 412,
    "x0": 0.0,
    "y0": 0.0,
    "x1": 0.0,
    "y1": 0.0
  },
  "confidence": {
    "ocr": 0.92,
    "parsing": 0.88,
    "structure": 0.9,
    "overall": 0.9
  }
}
```

## Clause

Adds:

```json
{
  "title": "Nominal shear strength",
  "clause_number": "22.5.1",
  "referenced_clause_tokens": ["22.5.2", "21.2.1"]
}
```

## Definition

Adds:

```json
{
  "term": "specified compressive strength",
  "aliases": ["f'c"],
  "definition_text": "compressive strength of concrete used for design",
  "source_clause_id": "CL_19_2_1"
}
```

## Table

Adds:

```json
{
  "caption": "Table on page 215",
  "headers": ["Parameter", "Value"],
  "rows": [["phi", "0.75"]],
  "table_markdown": "| Parameter | Value |",
  "source_clause_id": "CL_21_2_1"
}
```

## Figure

Adds:

```json
{
  "caption": "Figure 4. Detailing requirement",
  "image_path": "C:/.../markdown/assets/figure-p0215-001.png",
  "source_clause_id": "CL_25_4_1"
}
```

## Equation

Adds:

```json
{
  "equation_text": "Vn = Vc + Vs",
  "latex": "V_n = V_c + V_s",
  "variables": [
    {
      "symbol": "Vn",
      "name": "nominal shear strength",
      "definition_id": "DEF_Vn",
      "unit": null,
      "confidence": 0.82
    }
  ],
  "context_text": "equation context near source clause",
  "source_clause_id": "CL_22_5_1"
}
```

## Relationship

Stored in `json/relations.jsonl`.

```json
{
  "id": "REL_00001",
  "source_id": "CL_22_5_1",
  "target_id": "EQ_CL_22_5_1_001",
  "relation_type": "has_equation",
  "evidence_text": "Vn = Vc + Vs",
  "confidence": 0.9
}
```

## Query Response

Returned from the worker `query` command and displayed in the UI.

```json
{
  "status": "Ok",
  "question": "What is the equation for nominal shear strength?",
  "answer": "The grounded answer text.",
  "confidence": 0.74,
  "source_ids": ["CL_22_5_1"],
  "sources": [
    {
      "id": "CL_22_5_1",
      "page": 412,
      "excerpt": "Vn = Vc + Vs ..."
    }
  ],
  "related_equation_ids": ["EQ_CL_22_5_1_001"]
}
```
