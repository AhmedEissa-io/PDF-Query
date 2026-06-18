from __future__ import annotations

import argparse
import traceback

from aci_worker.parse_pipeline import run as run_parse
from aci_worker.query_pipeline import run as run_query
from aci_worker.relations import run as run_relations
from aci_worker.storage import read_job
from aci_worker.utils import error
from aci_worker.vectors import run as run_vectors


def main() -> int:
    parser = argparse.ArgumentParser(description="ACI local worker")
    subparsers = parser.add_subparsers(dest="command", required=True)
    for command in ("parse", "build-relations", "build-vectors", "query"):
        subparser = subparsers.add_parser(command)
        subparser.add_argument("--job", required=True, help="Path to worker job JSON file.")

    args = parser.parse_args()
    job = read_job(args.job)

    try:
        if args.command == "parse":
            run_parse(job)
        elif args.command == "build-relations":
            run_relations(job)
        elif args.command == "build-vectors":
            run_vectors(job)
        elif args.command == "query":
            run_query(job)
        else:  # pragma: no cover
            raise ValueError(f"Unsupported command: {args.command}")
        return 0
    except Exception as exc:  # noqa: BLE001
        error(args.command, f"{exc}\n{traceback.format_exc()}")
        return 1
