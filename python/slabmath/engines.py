"""NumPy FP64/INT8/INT4 compute engines and quantization error auditor."""

from __future__ import annotations

import platform
import time
from dataclasses import dataclass
from typing import Any

import numpy as np

from .stamper import StampedSlab


@dataclass
class EngineResult:
    C: np.ndarray
    backend: str
    device: str
    precision: str
    compute_ms: float
    compile_ms: float = 0.0
    notes: str = ""


def _cpu_name() -> str:
    try:
        with open("/proc/cpuinfo", encoding="utf-8") as fh:
            for line in fh:
                if line.startswith("model name"):
                    return line.split(":", 1)[1].strip()
    except OSError:
        pass
    return platform.processor() or "CPU"


def run_numpy_fp64(slab: StampedSlab, iters: int = 3) -> EngineResult:
    """Exact IEEE-754 FP64 baseline matrix multiply."""
    A, B, bias = slab.A_fp64, slab.B_fp64, slab.bias
    _ = A @ B + bias[None, :]  # warmup
    times: list[float] = []
    C = np.empty((slab.n_rows, len(slab.rule_ids)), dtype=np.float64)
    for _ in range(max(1, iters)):
        t0 = time.perf_counter()
        C = A @ B + bias[None, :]
        times.append((time.perf_counter() - t0) * 1000.0)
    return EngineResult(
        C=C,
        backend="numpy-fp64",
        device=_cpu_name(),
        precision="fp64",
        compute_ms=float(np.median(times)),
        compile_ms=0.0,
    )


def run_numpy_int8(slab: StampedSlab, iters: int = 3) -> EngineResult:
    """Exact int32-accumulated symmetric INT8 slab multiply."""
    if slab.precision != "int8":
        raise ValueError(f"run_numpy_int8 requires int8 slab, got {slab.precision!r}")
    A_i32 = slab.A_q.astype(np.int32)
    B_i32 = slab.B_q.astype(np.int32)
    sB, bias = slab.sB, slab.bias
    _ = (A_i32 @ B_i32).astype(np.float64) * sB[None, :] + bias[None, :]
    times: list[float] = []
    C_hat = np.empty((slab.n_rows, len(slab.rule_ids)), dtype=np.float64)
    for _ in range(max(1, iters)):
        t0 = time.perf_counter()
        C_int = A_i32 @ B_i32
        C_hat = C_int.astype(np.float64) * sB[None, :] + bias[None, :]
        times.append((time.perf_counter() - t0) * 1000.0)
    return EngineResult(
        C=C_hat,
        backend="numpy-int8",
        device=_cpu_name(),
        precision="int8",
        compute_ms=float(np.median(times)),
        compile_ms=0.0,
    )


def run_numpy_int4(slab: StampedSlab, iters: int = 3) -> EngineResult:
    """Exact int32-accumulated symmetric INT4 slab multiply."""
    if slab.precision != "int4":
        raise ValueError(f"run_numpy_int4 requires int4 slab, got {slab.precision!r}")
    A_i32 = slab.A_q.astype(np.int32)
    B_i32 = slab.B_q.astype(np.int32)
    sB, bias = slab.sB, slab.bias
    _ = (A_i32 @ B_i32).astype(np.float64) * sB[None, :] + bias[None, :]
    times: list[float] = []
    C_hat = np.empty((slab.n_rows, len(slab.rule_ids)), dtype=np.float64)
    for _ in range(max(1, iters)):
        t0 = time.perf_counter()
        C_int = A_i32 @ B_i32
        C_hat = C_int.astype(np.float64) * sB[None, :] + bias[None, :]
        times.append((time.perf_counter() - t0) * 1000.0)
    return EngineResult(
        C=C_hat,
        backend="numpy-int4",
        device=_cpu_name(),
        precision="int4",
        compute_ms=float(np.median(times)),
        compile_ms=0.0,
    )


def _spearman_corr(x: np.ndarray, y: np.ndarray) -> float:
    if x.size < 2:
        return 1.0
    rx = np.argsort(np.argsort(x)).astype(np.float64)
    ry = np.argsort(np.argsort(y)).astype(np.float64)
    rx -= rx.mean()
    ry -= ry.mean()
    denom = float(np.sqrt(np.sum(rx * rx) * np.sum(ry * ry)))
    return 1.0 if denom < 1e-12 else float(np.sum(rx * ry) / denom)


def _feasible_mask(C: np.ndarray, rules: list[dict[str, Any]]) -> np.ndarray:
    mask = np.ones(C.shape[0], dtype=bool)
    eps = 1e-9
    for m, rule in enumerate(rules):
        c = rule.get("constraint") or {}
        if c.get("min") is not None:
            mask &= C[:, m] >= float(c["min"]) - eps
        if c.get("max") is not None:
            mask &= C[:, m] <= float(c["max"]) + eps
    return mask


def compute_quantization_audit(
    C_hat: np.ndarray,
    C_fp64: np.ndarray,
    spec: dict[str, Any],
    sample_size: int = 4096,
) -> dict[str, Any]:
    """Compare quantized C_hat against exact FP64 reference across all rules."""
    n_rows, m_rules = C_fp64.shape
    if n_rows > sample_size:
        idx = np.linspace(0, n_rows - 1, sample_size, dtype=np.int64)
    else:
        idx = np.arange(n_rows, dtype=np.int64)

    diff_s = C_hat[idx] - C_fp64[idx]
    abs_s = np.abs(diff_s)
    max_abs = float(np.max(np.abs(C_hat - C_fp64)))
    rmse = float(np.sqrt(np.mean(diff_s * diff_s)))

    rules = spec["rules"]
    rule_ids = [r["id"] for r in rules]
    per_rule: list[dict[str, Any]] = []
    norm_maes: list[float] = []
    for m, rule in enumerate(rules):
        span = float(np.ptp(C_fp64[:, m]))
        mae_m = float(np.mean(abs_s[:, m]))
        nmae = 0.0 if span < 1e-12 else (100.0 * mae_m / span)
        norm_maes.append(nmae)
        per_rule.append({
            "ruleId": rule["id"],
            "maxAbsError": float(np.max(np.abs(C_hat[:, m] - C_fp64[:, m]))),
            "mae": mae_m,
            "normalizedMaePct": round(nmae, 6),
        })

    p0_id = spec["primaryObjectives"][0]
    p0_idx = rule_ids.index(p0_id)
    sign = -1.0 if rules[p0_idx]["goal"] == "maximize" else 1.0
    k_unc = min(10, n_rows)
    unc_ref = set(np.argsort(sign * C_fp64[:, p0_idx], kind="stable")[:k_unc].tolist())
    unc_hat = set(np.argsort(sign * C_hat[:, p0_idx], kind="stable")[:k_unc].tolist())
    unc_hits = len(unc_ref & unc_hat)

    feas_ref = _feasible_mask(C_fp64, rules)
    feas_hat = _feasible_mask(C_hat, rules)
    ref_pool = np.flatnonzero(feas_ref) if np.any(feas_ref) else np.arange(n_rows)
    hat_pool = np.flatnonzero(feas_hat) if np.any(feas_hat) else np.arange(n_rows)
    k_top = min(10, ref_pool.size, hat_pool.size)
    top_ref = set(ref_pool[np.argsort(sign * C_fp64[ref_pool, p0_idx], kind="stable")[:k_top]].tolist())
    top_hat = set(hat_pool[np.argsort(sign * C_hat[hat_pool, p0_idx], kind="stable")[:k_top]].tolist())
    feas_hits = len(top_ref & top_hat)

    spearman = _spearman_corr(C_hat[idx, p0_idx], C_fp64[idx, p0_idx])
    return {
        "maxAbsError": round(max_abs, 6),
        "rmse": round(rmse, 6),
        "normalizedMaePct": round(float(np.mean(norm_maes)), 6),
        "top10Overlap": round(unc_hits / float(max(1, k_unc)), 4),
        "top10OverlapCount": unc_hits,
        "feasibleTop10Overlap": round(feas_hits / float(max(1, k_top)), 4),
        "feasibleTop10OverlapCount": feas_hits,
        "spearmanApprox": round(spearman, 6),
        "sampleRows": int(idx.size),
        "totalRows": int(n_rows),
        "perRule": per_rule,
    }
