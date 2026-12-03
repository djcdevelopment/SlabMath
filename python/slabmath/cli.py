"""SlabMath CLI: stamp, run, bench, and export-sample-xlsx."""

from __future__ import annotations

import argparse
import json
from pathlib import Path
import sys

from .bench import run_benchmark_suite
from .engines import compute_quantization_audit, run_numpy_fp64, run_numpy_int4, run_numpy_int8
from .export_results import save_result_csv, save_result_json, save_result_xlsx, save_result_xml
from .io_specs import load_spec
from .io_specs_xlsx import spec_to_xlsx
from .npu_openvino import run_openvino_npu
from .projector import project_result_graph
from .slab_binary import save_slab
from .stamper import stamp_spec


def _cmd_stamp(args: argparse.Namespace) -> int:
    spec = load_spec(args.input)
    slab = stamp_spec(spec, precision=args.precision)
    out = save_slab(args.out_slab, slab.slab_bytes)
    print(json.dumps({
        "command": "stamp",
        "specId": spec["id"],
        "precision": slab.precision,
        "shape": [slab.n_rows, len(slab.feature_names), len(slab.rule_ids)],
        "slabBytes": len(slab.slab_bytes),
        "stampMs": round(slab.stamp_ms, 3),
        "output": str(out),
    }, indent=2))
    return 0


def _cmd_run(args: argparse.Namespace) -> int:
    spec = load_spec(args.input)
    precision = args.precision or spec.get("precision", "int8")
    slab = stamp_spec(spec, precision=precision)
    if args.out_slab:
        save_slab(args.out_slab, slab.slab_bytes)

    if args.backend == "openvino-npu":
        res = run_openvino_npu(slab, dynamic=args.dynamic)
    elif args.backend == "numpy":
        if precision == "fp64":
            res = run_numpy_fp64(slab)
        elif precision == "int8":
            res = run_numpy_int8(slab)
        else:
            res = run_numpy_int4(slab)
    else:
        raise ValueError(f"Unsupported backend: {args.backend!r}")

    C_ref = res.C if precision == "fp64" else (slab.A_fp64 @ slab.B_fp64 + slab.bias[None, :])
    audit = compute_quantization_audit(res.C, C_ref, spec, sample_size=4096)
    graph = project_result_graph(slab, res, audit)

    if args.out_json:
        save_result_json(graph, args.out_json)
    if args.out_xml:
        save_result_xml(graph, args.out_xml)
    if args.out_csv:
        save_result_csv(graph, args.out_csv)
    if args.out_xlsx:
        save_result_xlsx(graph, args.out_xlsx)

    ex = graph["execution"]
    print(json.dumps({
        "specId": graph["specId"],
        "backend": ex["backend"],
        "device": ex["device"],
        "precision": ex["precision"],
        "scenariosEvaluated": ex["scenariosEvaluated"],
        "evaluatedCells": ex["evaluatedCells"],
        "compileMs": ex["compileMs"],
        "computeMs": ex["computeMs"],
        "cellsPerSecond": ex["cellsPerSecond"],
        "feasibleCount": graph["summary"]["feasibleCount"],
        "quantizationAudit": {
            k: graph["quantizationAudit"][k]
            for k in ("maxAbsError", "rmse", "normalizedMaePct", "top10Overlap", "spearmanApprox")
        },
        "receiptSha256": ex["receiptSha256"],
    }, indent=2))
    return 0


def _cmd_bench(args: argparse.Namespace) -> int:
    repo_root = Path(args.repo_root).resolve()
    receipt = run_benchmark_suite(repo_root, out_path=args.out)
    print(json.dumps({
        "status": "ok",
        "output": str(args.out or (repo_root / "benchmarks" / "arrow-lake-npu-receipt.v1.json")),
        "npuDevice": receipt["environment"]["npuDevice"],
        "jepa18097Online": receipt["jepaDaemon18097Health"].get("online"),
        "receiptSha256": receipt["receiptSha256"],
    }, indent=2))
    return 0


def _cmd_export_sample_xlsx(args: argparse.Namespace) -> int:
    spec = load_spec(args.input)
    out = spec_to_xlsx(spec, args.out_xlsx)
    print(json.dumps({"status": "ok", "specId": spec["id"], "output": str(out)}, indent=2))
    return 0


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(prog="slabmath", description="SlabMath quantized spreadsheet-slab CLI")
    sub = p.add_subparsers(dest="cmd", required=True)

    ps = sub.add_parser("stamp", help="Stamp a StampSpec into a SLAB0001 binary container")
    ps.add_argument("--input", required=True)
    ps.add_argument("--precision", choices=["int8", "int4", "fp64"], default="int8")
    ps.add_argument("--out-slab", required=True)
    ps.set_defaults(func=_cmd_stamp)

    pr = sub.add_parser("run", help="Stamp, compute, project ResultGraph v1, and export outputs")
    pr.add_argument("--input", required=True)
    pr.add_argument("--precision", choices=["int8", "int4", "fp64"], default=None)
    pr.add_argument("--backend", choices=["numpy", "openvino-npu"], default="numpy")
    pr.add_argument("--dynamic", action="store_true", help="Use dynamic A+B inputs on NPU (int8)")
    pr.add_argument("--out-json", default=None)
    pr.add_argument("--out-xml", default=None)
    pr.add_argument("--out-csv", default=None)
    pr.add_argument("--out-xlsx", default=None)
    pr.add_argument("--out-slab", default=None)
    pr.set_defaults(func=_cmd_run)

    pb = sub.add_parser("bench", help="Run live Arrow Lake NPU + NumPy benchmark receipt suite")
    pb.add_argument("--repo-root", default=str(Path(__file__).resolve().parents[2]))
    pb.add_argument("--out", default=None)
    pb.set_defaults(func=_cmd_bench)

    px = sub.add_parser("export-sample-xlsx", help="Export a JSON/XML StampSpec to genuine .xlsx")
    px.add_argument("--input", required=True)
    px.add_argument("--out-xlsx", required=True)
    px.set_defaults(func=_cmd_export_sample_xlsx)
    return p


def main(argv: list[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    return int(args.func(args))


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
