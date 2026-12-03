"""Project raw matrix output C [N x M] + StampSpec into ResultGraph v1."""

from __future__ import annotations

import hashlib
import json
import time
from datetime import datetime, timezone
from typing import Any

import numpy as np

from .engines import EngineResult
from .projector_stats import compute_heatmap_slice, compute_pareto, compute_wheel_sensitivities
from .stamper import StampedSlab

RESULT_SCHEMA_VERSION = "slabmath.result-graph.v1"


def _row_dict(
    slab: StampedSlab, C: np.ndarray, row_idx: int, feasible: bool, rank: int | None = None
) -> dict[str, Any]:
    wheels_obj = {
        ew.id: ew.labels[int(slab.wheel_indices[row_idx, j])]
        for j, ew in enumerate(slab.expanded_wheels)
    }
    scores_obj = {rid: round(float(C[row_idx, m]), 4) for m, rid in enumerate(slab.rule_ids)}
    entry: dict[str, Any] = {
        "rowIndex": int(row_idx),
        "feasible": bool(feasible),
        "wheels": wheels_obj,
        "scores": scores_obj,
    }
    if rank is not None:
        entry["rank"] = int(rank)
    return entry


def project_result_graph(
    slab: StampedSlab,
    engine_res: EngineResult,
    quantization_audit: dict[str, Any],
    *,
    top_k: int = 25,
) -> dict[str, Any]:
    """Transform C [N x M] + StampedSlab into a schema-valid ResultGraph v1 object."""
    t0 = time.perf_counter()
    C = engine_res.C
    spec = slab.spec
    rules = spec["rules"]
    n_rows, m_rules = C.shape
    k_cols = len(slab.feature_names)

    feas_mask = np.ones(n_rows, dtype=bool)
    eps = 1e-9
    for m, rule in enumerate(rules):
        con = rule.get("constraint") or {}
        if con.get("min") is not None:
            feas_mask &= C[:, m] >= float(con["min"]) - eps
        if con.get("max") is not None:
            feas_mask &= C[:, m] <= float(con["max"]) + eps
    feasible_count = int(np.sum(feas_mask))
    feas_idx = np.flatnonzero(feas_mask)
    pool = feas_idx if feasible_count > 0 else np.arange(n_rows, dtype=np.int64)

    p0_id, p1_id = spec["primaryObjectives"][0], spec["primaryObjectives"][1]
    p0_idx = slab.rule_ids.index(p0_id)
    p1_idx = slab.rule_ids.index(p1_id)
    sign0 = -1.0 if rules[p0_idx]["goal"] == "maximize" else 1.0
    sign1 = -1.0 if rules[p1_idx]["goal"] == "maximize" else 1.0

    rank_order = np.lexsort((sign1 * C[pool, p1_idx], sign0 * C[pool, p0_idx]))
    top_indices = pool[rank_order[: min(top_k, pool.size)]]
    top_scenarios = [
        _row_dict(slab, C, int(r), bool(feas_mask[r]), rank=rank)
        for rank, r in enumerate(top_indices, start=1)
    ]

    pareto_idx = compute_pareto(C, pool, p0_idx, sign0, p1_idx, sign1)
    pareto_frontier = [_row_dict(slab, C, r, bool(feas_mask[r])) for r in pareto_idx]

    p0_vals = C[:, p0_idx]
    sensitivities = compute_wheel_sensitivities(slab, p0_vals, feas_mask)
    heatmap_slice = compute_heatmap_slice(slab, p0_vals, feas_mask, rules[p0_idx], sensitivities)

    rule_ranges = {
        rid: {
            "label": rules[m]["label"],
            "unit": rules[m].get("unit", ""),
            "goal": rules[m]["goal"],
            "min": round(float(np.min(C[:, m])), 4),
            "max": round(float(np.max(C[:, m])), 4),
            "mean": round(float(np.mean(C[:, m])), 4),
        }
        for m, rid in enumerate(slab.rule_ids)
    }

    project_ms = (time.perf_counter() - t0) * 1000.0
    evaluated_cells = int(n_rows * m_rules)
    compute_s = max(engine_res.compute_ms / 1000.0, 1e-9)
    fp64_bytes = int((n_rows * k_cols + k_cols * m_rules) * 8)
    slab_byte_len = len(slab.slab_bytes)

    execution: dict[str, Any] = {
        "backend": engine_res.backend,
        "device": engine_res.device,
        "precision": engine_res.precision,
        "scenariosEvaluated": int(n_rows),
        "totalCombinations": int(slab.total_combinations),
        "samplingMode": slab.sampling_mode,
        "featureColumns": int(k_cols),
        "ruleCount": int(m_rules),
        "evaluatedCells": evaluated_cells,
        "stampMs": round(slab.stamp_ms, 4),
        "compileMs": round(engine_res.compile_ms, 4),
        "computeMs": round(engine_res.compute_ms, 4),
        "projectMs": round(project_ms, 4),
        "cellsPerSecond": round(evaluated_cells / compute_s, 2),
        "slabBytes": int(slab_byte_len),
        "fp64BaselineBytes": fp64_bytes,
        "memoryCompressionRatio": round(fp64_bytes / float(max(1, slab_byte_len)), 3),
        "receiptSha256": "",
    }
    graph: dict[str, Any] = {
        "schemaVersion": RESULT_SCHEMA_VERSION,
        "specId": spec["id"],
        "specTitle": spec["title"],
        "generatedAtUtc": datetime.now(timezone.utc).isoformat().replace("+00:00", "Z"),
        "execution": execution,
        "quantizationAudit": quantization_audit,
        "summary": {
            "primaryObjectives": spec["primaryObjectives"],
            "feasibleCount": feasible_count,
            "infeasibleCount": int(n_rows - feasible_count),
            "feasibilityPct": round(100.0 * feasible_count / float(max(1, n_rows)), 3),
            "bestScenario": top_scenarios[0] if top_scenarios else None,
            "ruleRanges": rule_ranges,
        },
        "topScenarios": top_scenarios,
        "paretoFrontier": pareto_frontier,
        "wheelSensitivities": sensitivities,
        "heatmapSlice": heatmap_slice,
    }
    canon = json.dumps(graph, sort_keys=True, separators=(",", ":")).encode("utf-8")
    graph["execution"]["receiptSha256"] = hashlib.sha256(canon).hexdigest()
    return graph
