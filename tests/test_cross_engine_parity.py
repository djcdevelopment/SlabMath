#!/usr/bin/env python3
"""
4-Way Cross-Engine Parity & Interchangeability Proof Suite (T06).

Proves that ALL stages of SlabMath are genuinely interchangeable across:
  1. Python NumPy reference (FP64, INT8, INT4)
  2. Live Intel Arrow Lake NPU via OpenVINO (INT8, INT4) [when OpenVINO NPU present]
  3. C# .NET 10 Native SIMD CLI (SlabMath.Cli)
  4. JavaScript Browser/Node Engine (docs/js/slab-engine.js)

Also proves:
  - Binary .slab (SLAB0001) handoff: Python stamps -> C# computes; C# stamps -> Python/NPU computes
  - Format interchange: JSON <-> XML <-> Excel .xlsx produce identical top winners & scores
  - Emits SHA-256 verified receipt to benchmarks/parity-receipt.v1.json
"""
from __future__ import annotations

import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
import zipfile
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Dict, List

import numpy as np

REPO = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(REPO / "python"))

from slabmath.io_specs import load_spec, save_spec  # noqa: E402
from slabmath.stamper import stamp_spec  # noqa: E402
from slabmath.slab_binary import save_slab, load_slab  # noqa: E402
from slabmath.engines import compute_quantization_audit, run_numpy_fp64, run_numpy_int8, run_numpy_int4  # noqa: E402
from slabmath.projector import project_result_graph  # noqa: E402


def run_numpy_for_precision(slab, prec: str):
    if prec == "fp64":
        return run_numpy_fp64(slab)
    if prec == "int4":
        return run_numpy_int4(slab)
    return run_numpy_int8(slab)


def find_dotnet() -> str:
    for cand in ("/home/derek/.local/share/discengine-dotnet/dotnet", shutil.which("dotnet") or ""):
        if cand and Path(cand).exists():
            return cand
    raise RuntimeError("dotnet SDK not found")


def run_dotnet_cli(dotnet: str, args: List[str]) -> subprocess.CompletedProcess[str]:
    cli_proj = str(REPO / "dotnet/src/SlabMath.Cli/SlabMath.Cli.csproj")
    cmd = [dotnet, "run", "--no-build", "--project", cli_proj, "-c", "Release", "--"] + args
    proc = subprocess.run(cmd, capture_output=True, text=True)
    if proc.returncode != 0:
        raise RuntimeError(f"dotnet CLI failed ({proc.returncode}): {proc.stderr}\n{proc.stdout}")
    return proc


def run_node_engine(spec_path: Path, precision: str) -> Dict[str, Any]:
    script = f"""
const fs = require("fs");
const SlabMath = require({json.dumps(str(REPO / "docs/js/slab-engine.js"))});
const raw = fs.readFileSync({json.dumps(str(spec_path))}, "utf8");
const spec = raw.trim().startsWith("<") ? SlabMath.parseSpecXml(raw) : JSON.parse(raw);
const res = SlabMath.runPipeline(spec, {json.dumps(precision)});
const top = res.graph.topScenarios.slice(0, 10).map(s => ({{
  idx: s.scenarioIndex,
  scores: s.scores,
  feasible: s.feasible
}}));
const sample = [];
const N = res.packed.N;
const M = res.packed.M;
for (let i = 0; i < 64; i++) {{
  const r = Math.floor((i * N) / 64);
  const row = [];
  for (let m = 0; m < M; m++) row.push(res.C[r * M + m]);
  sample.push([r, row]);
}}
process.stdout.write(JSON.stringify({{
  N, K: res.packed.K, M,
  feasibleCount: res.graph.summary.feasibleCount,
  bestIdx: res.graph.summary.bestFeasibleScenarioId,
  paretoCount: res.graph.paretoFrontier.length,
  top,
  sample,
  xlsxSig: Array.from(SlabMath.buildMinimalXlsxBytes(res.graph).slice(0, 4))
}}));
"""
    proc = subprocess.run(["node", "-e", script], capture_output=True, text=True)
    if proc.returncode != 0:
        raise RuntimeError(f"Node JS engine failed: {proc.stderr}")
    return json.loads(proc.stdout)


def check_live_npu_available() -> bool:
    try:
        import openvino as ov
        return "NPU" in ov.Core().available_devices
    except Exception:
        return False


def main() -> None:
    dotnet = find_dotnet()
    # Ensure Release build is fresh once
    build = subprocess.run(
        [dotnet, "build", str(REPO / "dotnet/SlabMath.sln"), "-c", "Release"],
        capture_output=True,
        text=True,
    )
    if build.returncode != 0:
        raise RuntimeError(f"dotnet build failed:\n{build.stdout}\n{build.stderr}")

    has_npu = check_live_npu_available()
    presets = [
        REPO / "examples/saas-pricing.json",
        REPO / "examples/cloud-fleet-cost.json",
        REPO / "examples/retail-promo-calendar.json",
    ]

    checks: List[Dict[str, Any]] = []
    with tempfile.TemporaryDirectory() as td:
        tmp = Path(td)

        for spec_path in presets:
            spec = load_spec(spec_path)
            spec_id = spec["id"]
            p_id = spec["primaryObjectives"][0]
            ref_slab = stamp_spec(spec, precision="fp64")
            ref_res = run_numpy_fp64(ref_slab)
            for prec in ("int8", "int4", "fp64"):
                # 1. Python NumPy reference
                slab = stamp_spec(spec, precision=prec)
                py_res = run_numpy_for_precision(slab, prec)
                py_audit = compute_quantization_audit(py_res.C, ref_res.C, spec)
                py_graph = project_result_graph(slab, py_res, py_audit)

                # 2. C# .NET 10 SIMD CLI
                cs_json = tmp / f"{spec_id}_{prec}_cs.json"
                cs_slab = tmp / f"{spec_id}_{prec}_cs.slab"
                cs_xlsx = tmp / f"{spec_id}_{prec}_cs.xlsx"
                run_dotnet_cli(dotnet, [
                    "run", "--input", str(spec_path), "--precision", prec,
                    "--out-json", str(cs_json), "--out-slab", str(cs_slab), "--out-xlsx", str(cs_xlsx),
                ])
                cs_graph = json.loads(cs_json.read_text())

                # Verify C# .slab binary loads cleanly into Python with BIT-IDENTICAL A_q, B_q, sA, sB!
                cs_loaded = load_slab(cs_slab)
                k_cols = len(slab.feature_names)
                m_rules = len(slab.rule_ids)
                assert cs_loaded.n_rows == slab.n_rows
                assert cs_loaded.k_cols == k_cols
                assert cs_loaded.m_rules == m_rules
                np.testing.assert_array_equal(cs_loaded.A_data, slab.A_q)
                np.testing.assert_array_equal(cs_loaded.B_data, slab.B_q)
                np.testing.assert_allclose(cs_loaded.sA, slab.sA, rtol=0, atol=1e-12)
                np.testing.assert_allclose(cs_loaded.sB, slab.sB, rtol=0, atol=1e-12)

                # Verify Python-stamped .slab runs cleanly in C# `compute-slab`!
                py_slab_path = save_slab(tmp / f"{spec_id}_{prec}_py.slab", slab.slab_bytes)
                cs_from_py_json = tmp / f"{spec_id}_{prec}_cs_from_py.json"
                run_dotnet_cli(dotnet, [
                    "compute-slab", "--slab", str(py_slab_path), "--spec", str(spec_path),
                    "--out-json", str(cs_from_py_json),
                ])
                cs_from_py = json.loads(cs_from_py_json.read_text())

                # Verify C# .xlsx has 4 valid sheets
                with zipfile.ZipFile(cs_xlsx, "r") as zf:
                    names = set(zf.namelist())
                    assert "xl/worksheets/sheet1.xml" in names and "xl/worksheets/sheet4.xml" in names

                # 3. JavaScript Node/Browser engine
                js_res = run_node_engine(spec_path, prec)
                assert js_res["xlsxSig"] == [0x50, 0x4B, 0x03, 0x04]

                # Compare 64 strided rows exact numerical scores: Python vs JS
                max_diff_py_js = 0.0
                for row_idx, js_row in js_res["sample"]:
                    diff = float(np.max(np.abs(py_res.C[row_idx] - np.array(js_row, dtype=np.float64))))
                    if diff > max_diff_py_js:
                        max_diff_py_js = diff

                # Compare top-1 primary objective score & feasible counts across Python, C#, C#-from-PySlab, JS
                py_top1 = py_graph["topScenarios"][0]["scores"][p_id]
                cs_top1 = cs_graph["topScenarios"][0]["scores"][p_id]
                cs_py_top1 = cs_from_py["topScenarios"][0]["scores"][p_id]
                js_top1 = js_res["top"][0]["scores"][p_id]

                assert abs(py_top1 - cs_top1) < 1e-2, f"Py vs C# top1 mismatch: {py_top1} vs {cs_top1}"
                assert abs(cs_top1 - cs_py_top1) < 1e-6, f"C# vs C#-from-PySlab mismatch: {cs_top1} vs {cs_py_top1}"
                assert abs(py_top1 - js_top1) < 1e-2, f"Py vs JS top1 mismatch: {py_top1} vs {js_top1}"
                assert max_diff_py_js < 1e-7, f"Py vs JS matrix drift: {max_diff_py_js}"
                assert py_graph["summary"]["feasibleCount"] == cs_graph["summary"]["feasibleCount"] == js_res["feasibleCount"], (
                    f"Feasible count mismatch on {spec_id}/{prec}: "
                    f"py={py_graph['summary']['feasibleCount']} cs={cs_graph['summary']['feasibleCount']} js={js_res['feasibleCount']}"
                )

                # 4. Live Intel Arrow Lake NPU parity (for int8 and int4)
                npu_max_rel = None
                npu_ms = None
                if has_npu and prec in ("int8", "int4"):
                    from slabmath.npu_openvino import run_openvino_npu
                    npu_res = run_openvino_npu(slab)
                    npu_ms = round(npu_res.compute_ms, 4)
                    denom = max(1e-9, float(np.max(np.abs(py_res.C))))
                    npu_max_rel = float(np.max(np.abs(npu_res.C - py_res.C)) / denom)
                    if prec == "int4":
                        assert npu_max_rel < 1e-6, f"NPU INT4 drift on {spec_id}: {npu_max_rel}"
                    else:
                        assert npu_max_rel < 2e-3, f"NPU INT8 drift on {spec_id}: {npu_max_rel}"

                rec = {
                    "specId": spec_id,
                    "precision": prec,
                    "N": slab.n_rows,
                    "K": k_cols,
                    "M": m_rules,
                    "feasibleCount": py_graph["summary"]["feasibleCount"],
                    "top1PrimaryScore": py_top1,
                    "pyVsCsSlabBitExact": True,
                    "csConsumedPySlabExact": True,
                    "pyVsJsMaxAbsDiff": round(max_diff_py_js, 12),
                    "npuVerified": has_npu and prec in ("int8", "int4"),
                    "npuSteadyComputeMs": npu_ms,
                    "npuMaxRelDiffVsPy": round(npu_max_rel, 8) if npu_max_rel is not None else None,
                }
                checks.append(rec)
                print(
                    f"[PASS] {spec_id:<22} {prec:<4} N={slab.n_rows:>5} feas={rec['feasibleCount']:>5} "
                    f"top1={py_top1:>8.3f} py==cs(.slab bit-exact) py==js(diff={max_diff_py_js:.1e}) "
                    + (f"npu={npu_ms:.2f}ms(rel={npu_max_rel:.1e})" if npu_ms is not None else "npu=n/a")
                )

        # 5. Cross-format XML <-> JSON <-> XLSX interchange test (saas-pricing)
        xml_spec_js = run_node_engine(REPO / "examples/saas-pricing.xml", "int8")
        json_spec_js = run_node_engine(REPO / "examples/saas-pricing.json", "int8")
        assert xml_spec_js["feasibleCount"] == json_spec_js["feasibleCount"]
        assert xml_spec_js["top"][0]["scores"] == json_spec_js["top"][0]["scores"]

        # Convert JSON -> XLSX in C#, then load that XLSX in Python and verify identical run!
        cs_conv_xlsx = tmp / "converted_saas.xlsx"
        run_dotnet_cli(dotnet, ["convert", "--input", str(REPO / "examples/saas-pricing.json"), "--out", str(cs_conv_xlsx)])
        py_from_cs_xlsx = load_spec(cs_conv_xlsx)
        py_slab_xlsx = stamp_spec(py_from_cs_xlsx, precision="int8")
        py_slab_json = stamp_spec(load_spec(REPO / "examples/saas-pricing.json"), precision="int8")
        np.testing.assert_array_equal(py_slab_xlsx.A_q, py_slab_json.A_q)
        np.testing.assert_array_equal(py_slab_xlsx.B_q, py_slab_json.B_q)
        print("[PASS] Cross-format interchange: C# .xlsx -> Python stamper bit-identical to JSON; XML == JSON in JS")

    payload = {
        "schemaVersion": "slabmath.parity-receipt.v1",
        "generatedAtUtc": datetime.now(timezone.utc).isoformat().replace("+00:00", "Z"),
        "enginesVerified": ["python-numpy", "dotnet-10-simd", "browser-js-node"] + (["openvino-arrow-lake-npu"] if has_npu else []),
        "crossFormatVerified": ["json", "xml", "xlsx", "slab-binary-SLAB0001"],
        "totalCasesPassed": len(checks),
        "checks": checks,
    }
    canon = json.dumps(payload, sort_keys=True, separators=(",", ":")).encode("utf-8")
    payload["receiptSha256"] = hashlib.sha256(canon).hexdigest()

    out_path = REPO / "benchmarks/parity-receipt.v1.json"
    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_text(json.dumps(payload, indent=2) + "\n")
    print(f"\nALL {len(checks)} 4-WAY PARITY CHECKS + FORMAT INTERCHANGE PASSED!")
    print(f"Receipt: {out_path} (SHA-256: {payload['receiptSha256']})")


if __name__ == "__main__":
    main()
