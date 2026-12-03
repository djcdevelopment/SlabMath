"""Unit and live Arrow Lake NPU parity tests for SlabMath."""

from __future__ import annotations

import json
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path

import numpy as np

REPO_ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(REPO_ROOT / "python"))

from slabmath import (
    compute_quantization_audit,
    load_slab,
    load_spec,
    pack_int4,
    project_result_graph,
    round_half_away,
    run_numpy_fp64,
    run_numpy_int4,
    run_numpy_int8,
    run_openvino_npu,
    save_result_csv,
    save_result_json,
    save_result_xlsx,
    save_result_xml,
    save_slab,
    save_spec,
    stamp_spec,
    unpack_int4,
    unpack_slab_bytes,
)
from slabmath.io_xlsx import read_xlsx

SAAS_JSON = REPO_ROOT / "examples" / "saas-pricing.json"
SAAS_XML = REPO_ROOT / "examples" / "saas-pricing.xml"
CLOUD_JSON = REPO_ROOT / "examples" / "cloud-fleet-cost.json"
RG_SCHEMA = REPO_ROOT / "schemas" / "result-graph.v1.schema.json"


def _has_live_npu() -> bool:
    try:
        import openvino as ov
        return "NPU" in ov.Core().available_devices
    except Exception:
        return False


class SlabMathTests(unittest.TestCase):
    def test_round_half_away_edges(self) -> None:
        vals = np.array([-2.5, -1.5, -0.5, -0.49, 0.0, 0.49, 0.5, 1.5, 2.5])
        expected = np.array([-3.0, -2.0, -1.0, 0.0, 0.0, 0.0, 1.0, 2.0, 3.0])
        np.testing.assert_array_equal(round_half_away(vals), expected)

    def test_int4_nibble_pack_unpack(self) -> None:
        arr = np.array([-8, -7, -1, 0, 1, 7, -4], dtype=np.int8)
        packed = pack_int4(arr)
        self.assertEqual(len(packed), 4)
        np.testing.assert_array_equal(unpack_int4(packed, arr.size), arr)

    def test_spec_json_xml_xlsx_csv_roundtrip(self) -> None:
        s_json = load_spec(SAAS_JSON)
        s_xml = load_spec(SAAS_XML)
        self.assertEqual(s_json, s_xml)

        with tempfile.TemporaryDirectory() as td:
            p_xml = Path(td) / "rt.xml"
            p_xlsx = Path(td) / "rt.xlsx"
            p_csv = Path(td) / "rt.csv"
            save_spec(s_json, p_xml)
            save_spec(s_json, p_xlsx)
            save_spec(s_json, p_csv)

            self.assertEqual(load_spec(p_xml), s_json)
            self.assertEqual(load_spec(p_xlsx), s_json)
            self.assertEqual(load_spec(p_csv), s_json)
            sheets = read_xlsx(p_xlsx)
            self.assertIn("Wheels", sheets)
            self.assertIn("Rules", sheets)
            self.assertIn("Derived", sheets)

    def test_feature_order_and_slab_binary_roundtrip(self) -> None:
        spec = load_spec(SAAS_JSON)
        # saas-pricing wheels: 4 * 4 * 8 * 8 * 4 * 8 * 2 = 65,536 exact Cartesian rows
        for prec in ("int8", "int4", "fp64"):
            slab = stamp_spec(spec, precision=prec)
            self.assertEqual(slab.n_rows, 65536)
            self.assertEqual(slab.total_combinations, 65536)
            self.assertEqual(slab.sampling_mode, "exact_cartesian")
            self.assertEqual(slab.feature_names[0], "const_one")
            self.assertEqual(slab.feature_names[1:6], [
                "tier=starter", "tier=growth", "tier=business", "tier=enterprise", "tier"
            ])
            self.assertIn("launch_month__peak", slab.feature_names)
            self.assertEqual(slab.feature_names[-4:], [
                "realized_price", "gtm_revenue_lift", "high_price_flag", "deep_discount_flag"
            ])

            with tempfile.TemporaryDirectory() as td:
                sp = save_slab(Path(td) / f"test_{prec}.slab", slab.slab_bytes)
                loaded = load_slab(sp)
            self.assertEqual(loaded.precision, prec)
            self.assertEqual((loaded.n_rows, loaded.k_cols, loaded.m_rules), (65536, len(slab.feature_names), 8))
            np.testing.assert_array_equal(loaded.A_data, slab.A_q)
            np.testing.assert_array_equal(loaded.B_data, slab.B_q)
            np.testing.assert_array_equal(loaded.sA, slab.sA)
            np.testing.assert_array_equal(loaded.sB, slab.sB)
            np.testing.assert_array_equal(loaded.bias, slab.bias)

            # Tampering with payload must fail SHA-256 verification loudly
            tampered = bytearray(slab.slab_bytes)
            tampered[120] ^= 0xFF
            with self.assertRaises(ValueError):
                unpack_slab_bytes(bytes(tampered))

        # Verify uniform_stride when maxPermutations < N_total
        stride_spec = dict(spec, maxPermutations=1024)
        stride_slab = stamp_spec(stride_spec, precision="int8")
        self.assertEqual(stride_slab.n_rows, 1024)
        self.assertEqual(stride_slab.sampling_mode, "uniform_stride")

    def test_numpy_quantization_audit(self) -> None:
        spec = load_spec(SAAS_JSON)
        slab_fp = stamp_spec(spec, precision="fp64")
        slab_i8 = stamp_spec(spec, precision="int8")
        slab_i4 = stamp_spec(spec, precision="int4")

        r_fp = run_numpy_fp64(slab_fp, iters=1)
        r_i8 = run_numpy_int8(slab_i8, iters=1)
        r_i4 = run_numpy_int4(slab_i4, iters=1)

        a_i8 = compute_quantization_audit(r_i8.C, r_fp.C, spec)
        a_i4 = compute_quantization_audit(r_i4.C, r_fp.C, spec)
        self.assertLess(a_i8["normalizedMaePct"], 1.0)
        self.assertGreater(a_i8["spearmanApprox"], 0.995)
        self.assertLess(a_i4["normalizedMaePct"], 10.0)
        self.assertGreater(a_i4["spearmanApprox"], 0.90)

    def test_result_graph_schema_and_exports(self) -> None:
        spec = load_spec(SAAS_JSON)
        slab_fp = stamp_spec(spec, precision="fp64")
        slab_i8 = stamp_spec(spec, precision="int8")
        r_fp = run_numpy_fp64(slab_fp, iters=1)
        r_i8 = run_numpy_int8(slab_i8, iters=1)
        audit = compute_quantization_audit(r_i8.C, r_fp.C, spec)
        graph = project_result_graph(slab_i8, r_i8, audit)
        schema = json.loads(RG_SCHEMA.read_text(encoding="utf-8"))
        for req_key in schema["required"]:
            self.assertIn(req_key, graph)
        for ex_key in schema["properties"]["execution"]["required"]:
            self.assertIn(ex_key, graph["execution"])
        self.assertGreater(len(graph["topScenarios"]), 0)
        self.assertGreater(len(graph["paretoFrontier"]), 0)
        self.assertEqual(len(graph["wheelSensitivities"]), len(spec["wheels"]))

        with tempfile.TemporaryDirectory() as td:
            j_p = save_result_json(graph, Path(td) / "out.json")
            x_p = save_result_xml(graph, Path(td) / "out.xml")
            c_p = save_result_csv(graph, Path(td) / "out.csv")
            e_p = save_result_xlsx(graph, Path(td) / "out.xlsx")
            self.assertEqual(json.loads(j_p.read_text())["schemaVersion"], "slabmath.result-graph.v1")
            self.assertEqual(ET.fromstring(x_p.read_text()).tag, "ResultGraph")
            self.assertTrue(c_p.read_text().startswith("rank,rowIndex,feasible"))
            wb = read_xlsx(e_p)
            self.assertEqual(list(wb.keys()), ["Summary", "TopScenarios", "ParetoFrontier", "WheelSensitivity"])

    @unittest.skipUnless(_has_live_npu(), "Requires live Intel OpenVINO NPU device")
    def test_live_openvino_npu_parity(self) -> None:
        spec = load_spec(SAAS_JSON)
        slab_i8 = stamp_spec(spec, precision="int8")
        slab_i4 = stamp_spec(spec, precision="int4")
        r_np_i8 = run_numpy_int8(slab_i8, iters=1)
        r_np_i4 = run_numpy_int4(slab_i4, iters=1)

        r_npu_i8 = run_openvino_npu(slab_i8, iters=5)
        r_npu_i8_dyn = run_openvino_npu(slab_i8, dynamic=True, iters=5)
        r_npu_i4 = run_openvino_npu(slab_i4, iters=5)

        self.assertIn("AI Boost", r_npu_i8.device)
        np.testing.assert_allclose(r_npu_i4.C, r_np_i4.C, rtol=0.0, atol=1e-9)
        span = np.maximum(np.ptp(r_np_i8.C, axis=0), 1.0)
        self.assertLess(np.max(np.abs(r_npu_i8.C - r_np_i8.C) / span[None, :]), 0.002)
        self.assertLess(np.max(np.abs(r_npu_i8_dyn.C - r_np_i8.C) / span[None, :]), 0.002)

    @unittest.skipUnless(_has_live_npu(), "Requires live Intel OpenVINO NPU device")
    def test_cloud_fleet_cost_npu(self) -> None:
        spec = load_spec(CLOUD_JSON)
        slab_i4 = stamp_spec(spec, precision="int4")
        r_np = run_numpy_int4(slab_i4, iters=1)
        r_npu = run_openvino_npu(slab_i4, iters=3)
        np.testing.assert_allclose(r_npu.C, r_np.C, rtol=0.0, atol=1e-9)


if __name__ == "__main__":
    unittest.main()
