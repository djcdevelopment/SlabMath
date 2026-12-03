"""Deterministic odometer stamper and symmetric INT8/INT4 slab quantizer."""

from __future__ import annotations

import math
import time
from dataclasses import dataclass
from typing import Any

import numpy as np

from .slab_binary import pack_slab_bytes, round_half_away
from .wheels import ExpandedWheel, expand_wheel


@dataclass
class StampedSlab:
    spec: dict[str, Any]
    precision: str
    n_rows: int
    total_combinations: int
    sampling_mode: str
    wheel_indices: np.ndarray
    expanded_wheels: list[ExpandedWheel]
    feature_names: list[str]
    rule_ids: list[str]
    A_fp64: np.ndarray
    B_fp64: np.ndarray
    bias: np.ndarray
    sA: np.ndarray
    sB: np.ndarray
    A_q: np.ndarray
    B_q: np.ndarray
    slab_bytes: bytes
    stamp_ms: float


def _build_derived(df: dict[str, Any], feat_map: dict[str, np.ndarray]) -> np.ndarray:
    op, args = df["op"], df["args"]
    if op == "product":
        return feat_map[args[0]] * feat_map[args[1]]
    if op == "scaled_diff":
        return feat_map[args[0]] * (1.0 - feat_map[args[1]] / 100.0)
    if op == "net_revenue":
        return feat_map[args[0]] * (1.0 - feat_map[args[1]] / 100.0) * feat_map[args[2]]
    if op == "step_gt":
        return (feat_map[args[0]] > float(df["threshold"])).astype(np.float64)
    if op == "step_lt":
        return (feat_map[args[0]] < float(df["threshold"])).astype(np.float64)
    if op == "ratio":
        denom = feat_map[args[1]]
        safe = np.where(np.abs(denom) > 1e-12, denom, 1.0)
        return np.where(np.abs(denom) > 1e-12, feat_map[args[0]] / safe, 0.0)
    raise ValueError(f"Unsupported derived op: {op!r}")


def stamp_spec(spec: dict[str, Any], precision: str | None = None) -> StampedSlab:
    """Deterministically stamp A [N x K], B [K x M], quantize, and pack SLAB0001."""
    t0 = time.perf_counter()
    prec = (precision or spec.get("precision", "int8")).lower()
    if prec not in ("int8", "int4", "fp64"):
        raise ValueError(f"Unsupported precision: {prec!r}")

    expanded = [expand_wheel(w) for w in spec["wheels"]]
    lengths = [len(ew.labels) for ew in expanded]
    n_total = math.prod(lengths)
    n_rows = min(n_total, int(spec.get("maxPermutations", 65536)))
    sampling_mode = "exact_cartesian" if n_rows == n_total else "uniform_stride"

    r_idx = np.arange(n_rows, dtype=np.int64)
    combo = r_idx if sampling_mode == "exact_cartesian" else (r_idx * n_total) // n_rows
    wheel_indices = np.empty((n_rows, len(expanded)), dtype=np.int32)
    rem = combo.copy()
    for j in range(len(expanded) - 1, -1, -1):
        lj = lengths[j]
        wheel_indices[:, j] = rem % lj
        rem //= lj

    feat_names: list[str] = ["const_one"]
    feat_cols: list[np.ndarray] = [np.ones(n_rows, dtype=np.float64)]
    feat_map: dict[str, np.ndarray] = {"const_one": feat_cols[0]}

    for j, ew in enumerate(expanded):
        widx = wheel_indices[:, j]
        if ew.kind == "category":
            for opt_i, val in enumerate(ew.values):
                cname = f"{ew.id}={val}"
                col = (widx == opt_i).astype(np.float64)
                feat_names.append(cname); feat_cols.append(col); feat_map[cname] = col
            num_col = ew.numerics[widx]
            feat_names.append(ew.id); feat_cols.append(num_col); feat_map[ew.id] = num_col
        elif ew.kind == "date_range":
            num_col = ew.numerics[widx]
            peak_col = ew.peaks[widx]  # type: ignore[index]
            feat_names.append(ew.id); feat_cols.append(num_col); feat_map[ew.id] = num_col
            pname = f"{ew.id}__peak"
            feat_names.append(pname); feat_cols.append(peak_col); feat_map[pname] = peak_col
        elif ew.kind == "value_range":
            num_col = ew.numerics[widx]
            feat_names.append(ew.id); feat_cols.append(num_col); feat_map[ew.id] = num_col

    for df in spec.get("derivedFeatures", []):
        col = _build_derived(df, feat_map)
        feat_names.append(df["id"]); feat_cols.append(col); feat_map[df["id"]] = col

    A_fp64 = np.column_stack(feat_cols).astype(np.float64, copy=False)
    k_cols = A_fp64.shape[1]
    feat_idx = {name: i for i, name in enumerate(feat_names)}
    rules = spec["rules"]
    m_rules = len(rules)
    B_fp64 = np.zeros((k_cols, m_rules), dtype=np.float64)
    bias = np.zeros(m_rules, dtype=np.float64)
    rule_ids: list[str] = []
    for m, r in enumerate(rules):
        rule_ids.append(r["id"])
        bias[m] = float(r.get("bias", 0.0))
        for fname, wt in r["weights"].items():
            if fname not in feat_idx:
                raise ValueError(f"Rule {r['id']!r} references unknown feature {fname!r}")
            B_fp64[feat_idx[fname], m] = float(wt)

    if prec in ("int8", "int4"):
        qmax = 127.0 if prec == "int8" else 7.0
        max_a = np.max(np.abs(A_fp64), axis=0)
        sA = np.where(max_a > 0.0, max_a / qmax, 1.0)
        A_q = np.clip(round_half_away(A_fp64 / sA[None, :]), -qmax, qmax).astype(np.int8)
        B_scaled = sA[:, None] * B_fp64
        max_b = np.max(np.abs(B_scaled), axis=0)
        sB = np.where(max_b > 0.0, max_b / qmax, 1.0)
        B_q = np.clip(round_half_away(B_scaled / sB[None, :]), -qmax, qmax).astype(np.int8)
    else:
        sA = np.ones(k_cols, dtype=np.float64)
        sB = np.ones(m_rules, dtype=np.float64)
        A_q, B_q = A_fp64, B_fp64

    blob = pack_slab_bytes(
        precision=prec, sA=sA, sB=sB, bias=bias, A_data=A_q, B_data=B_q,
        spec_id=spec["id"], feature_names=feat_names, rule_ids=rule_ids,
        sampling_mode=sampling_mode, total_combinations=n_total,
    )
    return StampedSlab(
        spec=spec, precision=prec, n_rows=n_rows, total_combinations=n_total,
        sampling_mode=sampling_mode, wheel_indices=wheel_indices,
        expanded_wheels=expanded, feature_names=feat_names, rule_ids=rule_ids,
        A_fp64=A_fp64, B_fp64=B_fp64, bias=bias, sA=sA, sB=sB, A_q=A_q, B_q=B_q,
        slab_bytes=blob, stamp_ms=(time.perf_counter() - t0) * 1000.0,
    )
