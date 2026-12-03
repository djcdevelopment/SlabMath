"""Live Arrow Lake NPU vs NumPy workload benchmark suite with SHA-256 receipt."""

from __future__ import annotations

import hashlib
import json
import sys
import urllib.request
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

import numpy as np

from .bench_envelope import run_throughput_envelope
from .engines import _cpu_name, compute_quantization_audit, run_numpy_fp64, run_numpy_int4, run_numpy_int8
from .export_results import save_result_xlsx
from .io_specs import load_spec
from .io_specs_xlsx import spec_to_xlsx
from .npu_openvino import run_openvino_npu
from .projector import project_result_graph
from .stamper import stamp_spec


def _check_jepa_18097() -> dict[str, Any]:
    url = "http://127.0.0.1:18097/health"
    try:
        with urllib.request.urlopen(url, timeout=3.0) as resp:
            data = json.loads(resp.read().decode("utf-8"))
        b70 = data.get("b70_vram_telemetry") or {}
        return {
            "url": url,
            "online": bool(data.get("daemon_18097_online", False)),
            "status": data.get("status"),
            "encoderDevice": data.get("encoder_device"),
            "requestsServed": data.get("requests_served"),
            "vramB70Xpu0Mib": b70.get("vram_b70_xpu0_mib"),
            "vramB70Xpu1Mib": b70.get("vram_b70_xpu1_mib"),
        }
    except Exception as exc:
        return {"url": url, "online": False, "error": f"{type(exc).__name__}: {exc}"}


def _bench_workload(spec_path: Path, iters_npu: int = 12) -> tuple[dict[str, Any], dict[str, Any] | None]:
    spec = load_spec(spec_path)
    slab_fp64 = stamp_spec(spec, precision="fp64")
    slab_i8 = stamp_spec(spec, precision="int8")
    slab_i4 = stamp_spec(spec, precision="int4")

    res_fp64 = run_numpy_fp64(slab_fp64, iters=10)
    C_ref = res_fp64.C
    runs_cfg = [
        ("numpy-fp64", slab_fp64, res_fp64),
        ("numpy-int8", slab_i8, run_numpy_int8(slab_i8, iters=10)),
        ("numpy-int4", slab_i4, run_numpy_int4(slab_i4, iters=10)),
        ("openvino-npu-int8", slab_i8, run_openvino_npu(slab_i8, iters=iters_npu)),
        ("openvino-npu-int4", slab_i4, run_openvino_npu(slab_i4, iters=iters_npu)),
    ]

    k_cols, m_rules = len(slab_fp64.feature_names), len(slab_fp64.rule_ids)
    fp64_bytes = int((slab_fp64.n_rows * k_cols + k_cols * m_rules) * 8)
    eval_cells = int(slab_fp64.n_rows * m_rules)
    rows_out: list[dict[str, Any]] = []
    npu_i8_graph: dict[str, Any] | None = None

    for label, slab, res in runs_cfg:
        audit = compute_quantization_audit(res.C, C_ref, spec, sample_size=4096)
        compute_s = max(res.compute_ms / 1000.0, 1e-9)
        sbytes = len(slab.slab_bytes)
        rows_out.append({
            "backend": label,
            "device": res.device,
            "precision": res.precision,
            "scenariosEvaluated": int(slab.n_rows),
            "featureColumns": int(k_cols),
            "ruleCount": int(m_rules),
            "evaluatedCells": eval_cells,
            "stampMs": round(slab.stamp_ms, 4),
            "compileMs": round(res.compile_ms, 4),
            "steadyStateComputeMs": round(res.compute_ms, 4),
            "cellsPerSecond": round(eval_cells / compute_s, 2),
            "slabBytes": sbytes,
            "fp64BaselineBytes": fp64_bytes,
            "memoryCompressionRatio": round(fp64_bytes / float(max(1, sbytes)), 3),
            "quantizationAudit": {
                k: audit[k]
                for k in (
                    "maxAbsError", "rmse", "normalizedMaePct",
                    "top10Overlap", "top10OverlapCount",
                    "feasibleTop10Overlap", "feasibleTop10OverlapCount",
                    "spearmanApprox", "sampleRows",
                )
            },
        })
        if label == "openvino-npu-int8":
            npu_i8_graph = project_result_graph(slab, res, audit)

    return {
        "specId": spec["id"],
        "specFile": str(spec_path),
        "shape": {"N": slab_fp64.n_rows, "K": k_cols, "M": m_rules},
        "totalCartesianCombinations": int(slab_fp64.total_combinations),
        "evaluatedCells": eval_cells,
        "runs": rows_out,
    }, npu_i8_graph


def run_benchmark_suite(repo_root: str | Path, out_path: str | Path | None = None) -> dict[str, Any]:
    import openvino as ov

    root = Path(repo_root)
    core = ov.Core()
    saas_path = root / "examples" / "saas-pricing.json"
    cloud_path = root / "examples" / "cloud-fleet-cost.json"
    bench_dir = root / "benchmarks"
    bench_dir.mkdir(parents=True, exist_ok=True)

    saas_bench, saas_graph = _bench_workload(saas_path)
    cloud_bench, _ = _bench_workload(cloud_path)
    envelope = run_throughput_envelope()

    spec_to_xlsx(load_spec(saas_path), bench_dir / "saas-pricing-sample.xlsx")
    if saas_graph is not None:
        save_result_xlsx(saas_graph, bench_dir / "saas-pricing-output.xlsx")

    jepa_health = _check_jepa_18097()
    payload: dict[str, Any] = {
        "schemaVersion": "slabmath.npu-benchmark-receipt.v1",
        "generatedAtUtc": datetime.now(timezone.utc).isoformat().replace("+00:00", "Z"),
        "environment": {
            "hostCpu": _cpu_name(),
            "npuDevice": str(core.get_property("NPU", "FULL_DEVICE_NAME")),
            "availableOpenVinoDevices": list(core.available_devices),
            "openvinoVersion": str(ov.__version__),
            "numpyVersion": str(np.__version__),
            "pythonVersion": sys.version.split()[0],
        },
        "jepaDaemon18097Health": jepa_health,
        "workloads": {"saasPricing": saas_bench, "cloudFleetCost": cloud_bench},
        "throughputEnvelope": envelope,
    }
    canon = json.dumps(payload, sort_keys=True, separators=(",", ":")).encode("utf-8")
    payload["receiptSha256"] = hashlib.sha256(canon).hexdigest()

    dest = Path(out_path) if out_path else (bench_dir / "arrow-lake-npu-receipt.v1.json")
    dest.parent.mkdir(parents=True, exist_ok=True)
    dest.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
    return payload
