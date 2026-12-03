"""Real Intel Arrow Lake OpenVINO NPU compute engine (INT4 packed & INT8)."""

from __future__ import annotations

import time
from typing import Any

import numpy as np

from .engines import EngineResult
from .slab_binary import pack_int4
from .stamper import StampedSlab


def _pad_multiple(val: int, mult: int = 16) -> int:
    return ((val + mult - 1) // mult) * mult


def _pad_2d(arr: np.ndarray, rows: int, cols: int) -> np.ndarray:
    r, c = arr.shape
    if r == rows and c == cols:
        return np.ascontiguousarray(arr)
    out = np.zeros((rows, cols), dtype=arr.dtype)
    out[:r, :c] = arr
    return out


def _require_npu_core() -> tuple[Any, Any, Any, str]:
    try:
        import openvino as ov
        from openvino import opset13 as ops
    except ImportError as exc:
        raise RuntimeError(
            "OpenVINO is not installed in this Python environment; refusing CPU fallback."
        ) from exc
    core = ov.Core()
    if "NPU" not in core.available_devices:
        raise RuntimeError(
            f"OpenVINO NPU device unavailable (found: {core.available_devices}); "
            "refusing to silently fall back to CPU."
        )
    device_name = str(core.get_property("NPU", "FULL_DEVICE_NAME"))
    return ov, ops, core, device_name


def run_npu_raw_matmul(
    A_q: np.ndarray,
    B_q: np.ndarray,
    precision: str = "int8",
    *,
    dynamic: bool = False,
    iters: int = 10,
) -> tuple[np.ndarray, float, float, str, dict[str, Any]]:
    """Execute A_q [N, K] @ B_q [K, M] natively on Intel Arrow Lake OpenVINO NPU.

    Returns (C_int_approx [N, M] float64, compile_ms, steady_state_compute_ms, device_name, meta).
    """
    if precision not in ("int8", "int4"):
        raise ValueError(f"OpenVINO NPU backend supports 'int8' or 'int4', got {precision!r}")
    if dynamic and precision != "int8":
        raise ValueError("Dynamic A+B NPU mode is supported for 'int8' only")

    ov, ops, core, device_name = _require_npu_core()
    n_orig, k_orig = A_q.shape
    k_b, m_orig = B_q.shape
    if k_b != k_orig:
        raise ValueError(f"MatMul shape mismatch: A={A_q.shape}, B={B_q.shape}")

    n_pad = _pad_multiple(n_orig, 16)
    k_pad = _pad_multiple(k_orig, 16)
    m_pad = _pad_multiple(m_orig, 16)
    A_pad = _pad_2d(np.asarray(A_q, dtype=np.int8), n_pad, k_pad)
    B_pad = _pad_2d(np.asarray(B_q, dtype=np.int8), k_pad, m_pad)

    # Power-of-2 pre-scaling avoids FP16 overflow while preserving exact FP16 mantissa bits.
    if precision == "int4":
        in_scale = 1.0 if (k_pad * 49 <= 2048) else 0.125
        out_unscale = 1.0 / (in_scale * in_scale)
        packed = np.frombuffer(pack_int4(A_pad), dtype=np.int8)
        t_i4 = ov.Tensor(ov.Type.i4, [n_pad, k_pad])
        t_i4.data[:] = packed.reshape(t_i4.data.shape)
        a_node = ops.convert(ops.constant(t_i4), ov.Type.f16)
        if in_scale != 1.0:
            a_node = ops.multiply(a_node, ops.constant(np.float16(in_scale), ov.Type.f16))
        p_bt = ops.parameter([m_pad, k_pad], ov.Type.f16, name="B_T")
        mm = ops.matmul(p_bt, a_node, False, True)
        model = ov.Model([mm], [p_bt], "slabmath_npu_int4_const")
        inp_b = np.ascontiguousarray((B_pad.T.astype(np.float32) * in_scale).astype(np.float16))
        feed: dict[int, np.ndarray] = {0: inp_b}
    elif not dynamic:
        in_scale = 1.0 / 128.0
        out_unscale = 128.0 * 128.0
        s_node = ops.constant(np.float16(in_scale), ov.Type.f16)
        a_node = ops.multiply(ops.convert(ops.constant(A_pad, ov.Type.i8), ov.Type.f16), s_node)
        p_bt = ops.parameter([m_pad, k_pad], ov.Type.f16, name="B_T")
        mm = ops.matmul(p_bt, a_node, False, True)
        model = ov.Model([mm], [p_bt], "slabmath_npu_int8_const")
        inp_b = np.ascontiguousarray((B_pad.T.astype(np.float32) * in_scale).astype(np.float16))
        feed = {0: inp_b}
    else:
        in_scale = 1.0 / 128.0
        out_unscale = 128.0 * 128.0
        s_node = ops.constant(np.float16(in_scale), ov.Type.f16)
        p_bt = ops.parameter([m_pad, k_pad], ov.Type.f16, name="B_T")
        p_a = ops.parameter([n_pad, k_pad], ov.Type.i8, name="A_i8")
        a_node = ops.multiply(ops.convert(p_a, ov.Type.f16), s_node)
        mm = ops.matmul(p_bt, a_node, False, True)
        model = ov.Model([mm], [p_bt, p_a], "slabmath_npu_int8_dynamic")
        inp_b = np.ascontiguousarray((B_pad.T.astype(np.float32) * in_scale).astype(np.float16))
        feed = {0: inp_b, 1: A_pad}

    t_compile = time.perf_counter()
    compiled = core.compile_model(model, "NPU")
    compile_ms = (time.perf_counter() - t_compile) * 1000.0

    req = compiled.create_infer_request()
    req.infer(feed)  # single warmup pass outside steady-state timer

    times: list[float] = []
    for _ in range(max(1, iters)):
        t0 = time.perf_counter()
        req.infer(feed)
        times.append((time.perf_counter() - t0) * 1000.0)
    steady_ms = float(np.median(times))

    out_t = req.get_output_tensor(0).data.T[:n_orig, :m_orig].astype(np.float64) * out_unscale
    meta = {
        "paddedShape": [n_pad, k_pad, m_pad],
        "originalShape": [n_orig, k_orig, m_orig],
        "inputPowerOf2Scale": in_scale,
        "dynamicInputs": dynamic,
        "warmupIters": 1,
        "timedIters": max(1, iters),
        "minComputeMs": round(float(np.min(times)), 4),
        "p95ComputeMs": round(float(np.percentile(times, 95)), 4),
    }
    return out_t, compile_ms, steady_ms, device_name, meta


def run_openvino_npu(
    slab: StampedSlab,
    *,
    dynamic: bool = False,
    iters: int = 10,
) -> EngineResult:
    """Run a StampedSlab on live Intel Arrow Lake OpenVINO NPU and dequantize to domain units."""
    if slab.precision not in ("int8", "int4"):
        raise ValueError(f"OpenVINO NPU requires int8 or int4 slab, got {slab.precision!r}")
    c_int_hat, compile_ms, compute_ms, device_name, meta = run_npu_raw_matmul(
        slab.A_q, slab.B_q, precision=slab.precision, dynamic=dynamic, iters=iters
    )
    C_hat = c_int_hat * slab.sB[None, :] + slab.bias[None, :]
    suffix = "-dynamic" if dynamic else ""
    return EngineResult(
        C=C_hat,
        backend=f"openvino-npu-{slab.precision}{suffix}",
        device=device_name,
        precision=slab.precision,
        compute_ms=compute_ms,
        compile_ms=compile_ms,
        notes=f"padded={meta['paddedShape']} scale={meta['inputPowerOf2Scale']}",
    )
