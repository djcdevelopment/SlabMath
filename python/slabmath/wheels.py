"""Deterministic wheel expansion for category, date_range, and value_range wheels."""

from __future__ import annotations

import re
from dataclasses import dataclass
from typing import Any

import numpy as np

_MONTH_RE = re.compile(r"^(\d{4})-(\d{2})$")
_QUARTER_RE = re.compile(r"^(\d{4})-Q([1-4])$")
_WEEK_RE = re.compile(r"^(\d{4})-W(\d{2})$")


@dataclass
class ExpandedWheel:
    id: str
    label: str
    kind: str
    labels: list[str]
    values: list[str]
    numerics: np.ndarray
    peaks: np.ndarray | None = None


def expand_wheel(w: dict[str, Any]) -> ExpandedWheel:
    kind = w["kind"]
    if kind == "category":
        opts = w["options"]
        return ExpandedWheel(
            id=w["id"], label=w["label"], kind=kind,
            labels=[o["label"] for o in opts],
            values=[o["value"] for o in opts],
            numerics=np.array([float(o.get("numeric", i)) for i, o in enumerate(opts)], dtype=np.float64),
        )
    if kind == "date_range":
        step, count, start = w["step"], int(w["count"]), w["start"]
        labels: list[str] = []
        peaks = np.zeros(count, dtype=np.float64)
        if step == "month":
            m = _MONTH_RE.match(start)
            if not m:
                raise ValueError(f"Invalid YYYY-MM start date: {start!r}")
            y0, m0 = int(m.group(1)), int(m.group(2))
            for i in range(count):
                yr = y0 + (m0 - 1 + i) // 12
                mo = (m0 - 1 + i) % 12 + 1
                labels.append(f"{yr:04d}-{mo:02d}")
                peaks[i] = 1.0 if mo in (10, 11, 12) else 0.0
        elif step == "quarter":
            m = _QUARTER_RE.match(start)
            if not m:
                raise ValueError(f"Invalid YYYY-Q# start date: {start!r}")
            y0, q0 = int(m.group(1)), int(m.group(2))
            for i in range(count):
                yr = y0 + (q0 - 1 + i) // 4
                q = (q0 - 1 + i) % 4 + 1
                labels.append(f"{yr:04d}-Q{q}")
                peaks[i] = 1.0 if q == 4 else 0.0
        elif step == "week":
            m = _WEEK_RE.match(start)
            if not m:
                raise ValueError(f"Invalid YYYY-W## start date: {start!r}")
            y0, w0 = int(m.group(1)), int(m.group(2))
            for i in range(count):
                yr = y0 + (w0 - 1 + i) // 52
                wk = (w0 - 1 + i) % 52 + 1
                labels.append(f"{yr:04d}-W{wk:02d}")
                peaks[i] = 1.0 if wk >= 40 else 0.0
        else:
            raise ValueError(f"Unsupported date_range step: {step!r}")
        return ExpandedWheel(
            id=w["id"], label=w["label"], kind=kind, labels=labels, values=labels,
            numerics=np.arange(count, dtype=np.float64), peaks=peaks,
        )
    if kind == "value_range":
        vmin, vmax, steps = float(w["min"]), float(w["max"]), int(w["steps"])
        unit = w.get("unit", "")
        nums = (
            np.array([vmin], dtype=np.float64)
            if steps <= 1
            else np.array([vmin + (vmax - vmin) * i / (steps - 1) for i in range(steps)], dtype=np.float64)
        )
        labels = [f"{v:g}{unit}" if unit else f"{v:g}" for v in nums]
        return ExpandedWheel(
            id=w["id"], label=w["label"], kind=kind, labels=labels,
            values=[f"{v:g}" for v in nums], numerics=nums,
        )
    raise ValueError(f"Unsupported wheel kind: {kind!r}")
