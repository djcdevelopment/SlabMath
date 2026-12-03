"""Hardware throughput envelope benchmark: 65,536 x 32 x 64 = 4,194,304 cells."""

from __future__ import annotations

import time
from typing import Any

import numpy as np

from .engines import _cpu_name
from .npu_openvino import run_npu_raw_matmul


def run_throughput_envelope(iters_npu: int = 15) -> dict[str, Any]:
    """Benchmark 65,536 scenarios x 32 features x 64 rules across NPU, NumPy, and Python."""
    N, K, M = 65536, 32, 64
    cells = N * M
    rng = np.random.default_rng(2026)
    A_i8 = rng.integers(-127, 128, size=(N, K), dtype=np.int8)
    B_i8 = rng.integers(-127, 128, size=(K, M), dtype=np.int8)
    A_i4 = rng.integers(-7, 8, size=(N, K), dtype=np.int8)
    B_i4 = rng.integers(-7, 8, size=(K, M), dtype=np.int8)
    ref_i8 = A_i8.astype(np.int32) @ B_i8.astype(np.int32)
    ref_i4 = A_i4.astype(np.int32) @ B_i4.astype(np.int32)

    y_i4, c_i4, t_i4, dev, m_i4 = run_npu_raw_matmul(A_i4, B_i4, "int4", dynamic=False, iters=iters_npu)
    y_i8, c_i8, t_i8, _, m_i8 = run_npu_raw_matmul(A_i8, B_i8, "int8", dynamic=False, iters=iters_npu)
    y_dyn, c_dyn, t_dyn, _, m_dyn = run_npu_raw_matmul(A_i8, B_i8, "int8", dynamic=True, iters=iters_npu)

    A_f32 = A_i8.astype(np.float32)
    B_f32 = B_i8.astype(np.float32)
    _ = A_f32 @ B_f32
    f32_times: list[float] = []
    for _ in range(10):
        t0 = time.perf_counter()
        _ = A_f32 @ B_f32
        f32_times.append((time.perf_counter() - t0) * 1000.0)
    t_f32 = float(np.median(f32_times))

    # Pure-Python nested loop: measured on 512 rows & explicitly labeled extrapolated!
    py_rows = 512
    a_py = A_f32[:py_rows].tolist()
    b_py = B_f32.T.tolist()
    t0 = time.perf_counter()
    for row in a_py:
        for col in b_py:
            acc = 0.0
            for k in range(K):
                acc += row[k] * col[k]
    py_measured_ms = (time.perf_counter() - t0) * 1000.0
    py_extrap_ms = py_measured_ms * (N / float(py_rows))

    max_ref8 = float(max(1, int(np.max(np.abs(ref_i8)))))
    return {
        "shape": {"N": N, "K": K, "M": M},
        "evaluatedCells": cells,
        "runs": [
            {
                "backend": "openvino-npu-int4",
                "device": dev,
                "measurementMethod": "measured_full_65536_rows",
                "compileMs": round(c_i4, 4),
                "steadyStateComputeMs": round(t_i4, 4),
                "cellsPerSecond": round(cells / (t_i4 / 1000.0), 2),
                "maxIntAbsErrorVsExact": round(float(np.max(np.abs(y_i4 - ref_i4))), 6),
                "meta": m_i4,
            },
            {
                "backend": "openvino-npu-int8",
                "device": dev,
                "measurementMethod": "measured_full_65536_rows",
                "compileMs": round(c_i8, 4),
                "steadyStateComputeMs": round(t_i8, 4),
                "cellsPerSecond": round(cells / (t_i8 / 1000.0), 2),
                "relErrorVsExactInt32": round(float(np.max(np.abs(y_i8 - ref_i8)) / max_ref8), 6),
                "meta": m_i8,
            },
            {
                "backend": "openvino-npu-int8-dynamic",
                "device": dev,
                "measurementMethod": "measured_full_65536_rows",
                "compileMs": round(c_dyn, 4),
                "steadyStateComputeMs": round(t_dyn, 4),
                "cellsPerSecond": round(cells / (t_dyn / 1000.0), 2),
                "relErrorVsExactInt32": round(float(np.max(np.abs(y_dyn - ref_i8)) / max_ref8), 6),
                "meta": m_dyn,
            },
            {
                "backend": "numpy-fp32",
                "device": _cpu_name(),
                "measurementMethod": "measured_full_65536_rows",
                "compileMs": 0.0,
                "steadyStateComputeMs": round(t_f32, 4),
                "cellsPerSecond": round(cells / (t_f32 / 1000.0), 2),
            },
            {
                "backend": "pure-python-nested-loop",
                "device": _cpu_name(),
                "measurementMethod": "measured_512_rows_extrapolated_to_65536",
                "measuredRows": py_rows,
                "measuredMs": round(py_measured_ms, 4),
                "extrapolatedFull65536Ms": round(py_extrap_ms, 2),
                "extrapolatedCellsPerSecond": round(cells / (py_extrap_ms / 1000.0), 2),
                "extrapolatedSpeedupVsNpuInt4": round(py_extrap_ms / max(t_i4, 1e-6), 1),
            },
        ],
    }
