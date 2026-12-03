"""Pareto frontier, wheel sensitivity, and 2D heatmap slice helpers for ResultGraph v1."""

from __future__ import annotations

from typing import Any

import numpy as np

from .stamper import StampedSlab


def compute_pareto(
    C: np.ndarray,
    pool: np.ndarray,
    idx0: int,
    sign0: float,
    idx1: int,
    sign1: float,
    max_points: int = 40,
) -> list[int]:
    """Compute exact 2D non-dominated Pareto frontier in O(N log N)."""
    if pool.size == 0:
        return []
    k0 = sign0 * C[pool, idx0]
    k1 = sign1 * C[pool, idx1]
    order = np.lexsort((k1, k0))
    frontier: list[int] = []
    best_k1 = float("inf")
    for pos in order:
        v1 = float(k1[pos])
        if v1 < best_k1 - 1e-9:
            frontier.append(int(pool[pos]))
            best_k1 = v1
    if len(frontier) > max_points:
        pick = np.linspace(0, len(frontier) - 1, max_points, dtype=np.int64)
        frontier = [frontier[int(i)] for i in pick]
    return frontier


def compute_wheel_sensitivities(
    slab: StampedSlab,
    p0_vals: np.ndarray,
    feas_mask: np.ndarray,
) -> list[dict[str, Any]]:
    sensitivities: list[dict[str, Any]] = []
    for j, ew in enumerate(slab.expanded_wheels):
        wcol = slab.wheel_indices[:, j]
        opt_stats: list[dict[str, Any]] = []
        means: list[float] = []
        for oi, lbl in enumerate(ew.labels):
            sel = wcol == oi
            vals = p0_vals[sel]
            mean_v = float(np.mean(vals)) if vals.size else 0.0
            means.append(mean_v)
            opt_stats.append({
                "option": lbl,
                "meanPrimaryScore": round(mean_v, 4),
                "minPrimaryScore": round(float(np.min(vals)) if vals.size else 0.0, 4),
                "maxPrimaryScore": round(float(np.max(vals)) if vals.size else 0.0, 4),
                "feasibleCount": int(np.sum(feas_mask[sel])),
            })
        spread = (max(means) - min(means)) if means else 0.0
        sensitivities.append({
            "wheelId": ew.id,
            "wheelLabel": ew.label,
            "impactSpread": round(spread, 4),
            "options": opt_stats,
        })
    sensitivities.sort(key=lambda s: s["impactSpread"], reverse=True)
    return sensitivities


def compute_heatmap_slice(
    slab: StampedSlab,
    p0_vals: np.ndarray,
    feas_mask: np.ndarray,
    p0_rule: dict[str, Any],
    sensitivities: list[dict[str, Any]],
) -> dict[str, Any]:
    wheel_pos = {ew.id: j for j, ew in enumerate(slab.expanded_wheels)}
    hm_ids = [s["wheelId"] for s in sensitivities[:2]]
    if len(hm_ids) < 2:
        hm_ids = [ew.id for ew in slab.expanded_wheels[:2]]
    wj_x = wheel_pos[hm_ids[0]]
    wj_y = wheel_pos[hm_ids[1]] if len(hm_ids) > 1 else wj_x
    ew_x, ew_y = slab.expanded_wheels[wj_x], slab.expanded_wheels[wj_y]
    maximize = p0_rule["goal"] == "maximize"

    grid: list[list[float | None]] = []
    for yi in range(len(ew_y.labels)):
        row_cells: list[float | None] = []
        ymask = slab.wheel_indices[:, wj_y] == yi
        for xi in range(len(ew_x.labels)):
            cmask = ymask & (slab.wheel_indices[:, wj_x] == xi)
            fmask = cmask & feas_mask
            target = fmask if np.any(fmask) else cmask
            if np.any(target):
                vals = p0_vals[target]
                best_v = float(np.max(vals) if maximize else np.min(vals))
                row_cells.append(round(best_v, 4))
            else:
                row_cells.append(None)
        grid.append(row_cells)

    return {
        "metricId": p0_rule["id"],
        "metricLabel": p0_rule["label"],
        "xWheelId": ew_x.id,
        "xWheelLabel": ew_x.label,
        "xLabels": ew_x.labels,
        "yWheelId": ew_y.id,
        "yWheelLabel": ew_y.label,
        "yLabels": ew_y.labels,
        "values": grid,
    }
