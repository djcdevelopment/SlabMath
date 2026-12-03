"""SLAB0001 binary container pack/unpack, exact round_half_away, INT4 nibble packing."""

from __future__ import annotations

import hashlib
import json
import struct
from dataclasses import dataclass
from pathlib import Path
from typing import Any

import numpy as np

SLAB_MAGIC = b"SLAB0001"
SLAB_HEADER_FMT = "<8sIIIIIIQQ16s"
SLAB_HEADER_SIZE = struct.calcsize(SLAB_HEADER_FMT)
assert SLAB_HEADER_SIZE == 64

PRECISION_TO_BITS = {"int4": 4, "int8": 8, "fp64": 64}
BITS_TO_PRECISION = {4: "int4", 8: "int8", 64: "fp64"}


def round_half_away(x: np.ndarray | float) -> np.ndarray:
    """Exact cross-language Round Half Away From Zero matching SPEC-SLAB-FORMAT.md."""
    arr = np.asarray(x, dtype=np.float64)
    return np.where(arr >= 0.0, np.floor(arr + 0.5), -np.floor(-arr + 0.5))


def pack_int4(values: np.ndarray) -> bytes:
    """Pack row-major signed INT4 array [-8, +7] into ceil(L/2) nibble bytes."""
    flat = np.asarray(values, dtype=np.int8).reshape(-1)
    if flat.size % 2 == 1:
        flat = np.append(flat, np.int8(0))
    lo = flat[0::2].astype(np.uint8) & np.uint8(0x0F)
    hi = (flat[1::2].astype(np.uint8) & np.uint8(0x0F)) << np.uint8(4)
    return (lo | hi).tobytes()


def unpack_int4(buf: bytes | bytearray | memoryview, length: int) -> np.ndarray:
    """Unpack ceil(L/2) nibble bytes back into signed int8 values in [-8, +7]."""
    raw = np.frombuffer(buf, dtype=np.uint8)
    lo = (raw & np.uint8(0x0F)).astype(np.int16)
    hi = ((raw >> np.uint8(4)) & np.uint8(0x0F)).astype(np.int16)
    out = np.empty(raw.size * 2, dtype=np.int16)
    out[0::2] = lo
    out[1::2] = hi
    out = out[:length]
    return np.where(out >= 8, out - 16, out).astype(np.int8)


@dataclass
class SlabBinaryPayload:
    precision: str
    n_rows: int
    k_cols: int
    m_rules: int
    sA: np.ndarray
    sB: np.ndarray
    bias: np.ndarray
    A_data: np.ndarray
    B_data: np.ndarray
    meta: dict[str, Any]
    total_bytes: int


def pack_slab_bytes(
    *,
    precision: str,
    sA: np.ndarray,
    sB: np.ndarray,
    bias: np.ndarray,
    A_data: np.ndarray,
    B_data: np.ndarray,
    spec_id: str,
    feature_names: list[str],
    rule_ids: list[str],
    sampling_mode: str,
    total_combinations: int,
) -> bytes:
    """Serialize matrices, scales, bias, and metadata into exact SLAB0001 binary."""
    if precision not in PRECISION_TO_BITS:
        raise ValueError(f"Unsupported precision: {precision!r}")
    n_rows, k_cols = A_data.shape
    k_b, m_rules = B_data.shape
    if k_b != k_cols:
        raise ValueError(f"Shape mismatch: A={A_data.shape}, B={B_data.shape}")

    sA_b = np.asarray(sA, dtype="<f8").tobytes()
    sB_b = np.asarray(sB, dtype="<f8").tobytes()
    bias_b = np.asarray(bias, dtype="<f8").tobytes()
    if precision == "int4":
        a_bytes = pack_int4(A_data)
        b_bytes = pack_int4(B_data)
    elif precision == "int8":
        a_bytes = np.asarray(A_data, dtype=np.int8).tobytes()
        b_bytes = np.asarray(B_data, dtype=np.int8).tobytes()
    else:
        a_bytes = np.asarray(A_data, dtype="<f8").tobytes()
        b_bytes = np.asarray(B_data, dtype="<f8").tobytes()

    h = hashlib.sha256()
    for chunk in (sA_b, sB_b, bias_b, a_bytes, b_bytes):
        h.update(chunk)
    meta = {
        "specId": spec_id,
        "featureNames": feature_names,
        "ruleIds": rule_ids,
        "samplingMode": sampling_mode,
        "totalCombinations": int(total_combinations),
        "sha256Payload": h.hexdigest(),
    }
    meta_bytes = json.dumps(meta, separators=(",", ":"), sort_keys=True).encode("utf-8")
    header = struct.pack(
        SLAB_HEADER_FMT,
        SLAB_MAGIC,
        1,
        PRECISION_TO_BITS[precision],
        n_rows,
        k_cols,
        m_rules,
        len(meta_bytes),
        len(a_bytes),
        len(b_bytes),
        b"\x00" * 16,
    )
    return b"".join((header, sA_b, sB_b, bias_b, a_bytes, b_bytes, meta_bytes))


def unpack_slab_bytes(blob: bytes) -> SlabBinaryPayload:
    """Deserialize and verify a SLAB0001 binary container."""
    if len(blob) < SLAB_HEADER_SIZE:
        raise ValueError("Truncated .slab binary: shorter than 64-byte header")
    magic, version, bits, n_rows, k_cols, m_rules, meta_len, a_len, b_len, _ = struct.unpack(
        SLAB_HEADER_FMT, blob[:SLAB_HEADER_SIZE]
    )
    if magic != SLAB_MAGIC or version != 1:
        raise ValueError(f"Invalid SLAB header: magic={magic!r}, version={version}")
    if bits not in BITS_TO_PRECISION:
        raise ValueError(f"Unsupported SLAB precision bits: {bits}")
    precision = BITS_TO_PRECISION[bits]

    off = SLAB_HEADER_SIZE
    sA_b = blob[off : off + k_cols * 8]; off += k_cols * 8
    sB_b = blob[off : off + m_rules * 8]; off += m_rules * 8
    bias_b = blob[off : off + m_rules * 8]; off += m_rules * 8
    a_b = blob[off : off + a_len]; off += a_len
    b_b = blob[off : off + b_len]; off += b_len
    meta_b = blob[off : off + meta_len]

    meta = json.loads(meta_b.decode("utf-8"))
    h = hashlib.sha256()
    for chunk in (sA_b, sB_b, bias_b, a_b, b_b):
        h.update(chunk)
    if meta.get("sha256Payload") and h.hexdigest() != meta["sha256Payload"]:
        raise ValueError("SLAB0001 payload SHA-256 verification failed")

    sA = np.frombuffer(sA_b, dtype="<f8").copy()
    sB = np.frombuffer(sB_b, dtype="<f8").copy()
    bias = np.frombuffer(bias_b, dtype="<f8").copy()
    if precision == "int4":
        A_data = unpack_int4(a_b, n_rows * k_cols).reshape(n_rows, k_cols)
        B_data = unpack_int4(b_b, k_cols * m_rules).reshape(k_cols, m_rules)
    elif precision == "int8":
        A_data = np.frombuffer(a_b, dtype=np.int8).reshape(n_rows, k_cols).copy()
        B_data = np.frombuffer(b_b, dtype=np.int8).reshape(k_cols, m_rules).copy()
    else:
        A_data = np.frombuffer(a_b, dtype="<f8").reshape(n_rows, k_cols).copy()
        B_data = np.frombuffer(b_b, dtype="<f8").reshape(k_cols, m_rules).copy()

    return SlabBinaryPayload(
        precision=precision,
        n_rows=n_rows,
        k_cols=k_cols,
        m_rules=m_rules,
        sA=sA,
        sB=sB,
        bias=bias,
        A_data=A_data,
        B_data=B_data,
        meta=meta,
        total_bytes=len(blob),
    )


def save_slab(path: str | Path, blob: bytes) -> Path:
    out = Path(path)
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_bytes(blob)
    return out


def load_slab(path: str | Path) -> SlabBinaryPayload:
    return unpack_slab_bytes(Path(path).read_bytes())
