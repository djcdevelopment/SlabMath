"""XLSX StampSpec v1 codec (Wheels, Rules, optional Derived & Meta sheets)."""

from __future__ import annotations

from pathlib import Path
from typing import Any

from .io_specs import normalize_spec
from .io_xlsx import read_xlsx, write_xlsx


def encode_wheel_spec(w: dict[str, Any]) -> str:
    kind = w["kind"]
    if kind == "category":
        parts = []
        for o in w["options"]:
            head = o["value"] if o["label"] == o["value"] else f"{o['value']}:{o['label']}"
            parts.append(f"{head}={o['numeric']}")
        return "|".join(parts)
    if kind == "date_range":
        return f"{w['start']}|{w['step']}|{w['count']}"
    if kind == "value_range":
        return f"{w['min']}|{w['max']}|{w['steps']}"
    raise ValueError(f"Unsupported wheel kind: {kind!r}")


def decode_wheel_spec(kind: str, spec_str: str) -> dict[str, Any]:
    parts = [p.strip() for p in spec_str.split("|") if p.strip()]
    if kind == "category":
        opts = []
        for i, tok in enumerate(parts):
            head, _, num_s = tok.partition("=")
            val, sep, lbl = head.partition(":")
            opts.append({
                "value": val.strip(),
                "label": lbl.strip() if sep else val.strip(),
                "numeric": float(num_s) if num_s.strip() else float(i),
            })
        return {"options": opts}
    if kind == "date_range":
        return {"start": parts[0], "step": parts[1], "count": int(float(parts[2]))}
    if kind == "value_range":
        return {"min": float(parts[0]), "max": float(parts[1]), "steps": int(float(parts[2]))}
    raise ValueError(f"Unsupported wheel kind: {kind!r}")


def encode_weights(weights: dict[str, float]) -> str:
    return ";".join(f"{k}:{v}" for k, v in weights.items())


def decode_weights(raw: str) -> dict[str, float]:
    out: dict[str, float] = {}
    for tok in raw.split(";"):
        tok = tok.strip()
        if not tok:
            continue
        feat, val = tok.rsplit(":", 1)
        out[feat.strip()] = float(val.strip())
    return out


def spec_to_xlsx(spec: dict[str, Any], path: str | Path) -> Path:
    s = normalize_spec(spec)
    wheels_rows: list[list[Any]] = [["id", "label", "kind", "spec", "unit"]]
    for w in s["wheels"]:
        wheels_rows.append([w["id"], w["label"], w["kind"], encode_wheel_spec(w), w.get("unit", "")])

    rules_rows: list[list[Any]] = [
        ["id", "label", "unit", "goal", "bias", "constraint_min", "constraint_max", "weights"]
    ]
    for r in s["rules"]:
        c = r.get("constraint") or {}
        rules_rows.append([
            r["id"], r["label"], r["unit"], r["goal"], r["bias"],
            "" if c.get("min") is None else c["min"],
            "" if c.get("max") is None else c["max"],
            encode_weights(r["weights"]),
        ])

    sheets: dict[str, list[list[Any]]] = {"Wheels": wheels_rows, "Rules": rules_rows}
    if s["derivedFeatures"]:
        d_rows: list[list[Any]] = [["id", "label", "op", "args", "threshold"]]
        for d in s["derivedFeatures"]:
            d_rows.append([d["id"], d["label"], d["op"], ",".join(d["args"]), d.get("threshold", "")])
        sheets["Derived"] = d_rows

    sheets["Meta"] = [
        ["key", "value"],
        ["id", s["id"]],
        ["title", s["title"]],
        ["description", s["description"]],
        ["precision", s["precision"]],
        ["maxPermutations", s["maxPermutations"]],
        ["primaryObjectives", ",".join(s["primaryObjectives"])],
    ]
    return write_xlsx(path, sheets)


def _rows_to_dicts(rows: list[list[str]]) -> list[dict[str, str]]:
    if not rows:
        return []
    header = [h.strip() for h in rows[0]]
    out: list[dict[str, str]] = []
    for row in rows[1:]:
        if any(c.strip() for c in row):
            out.append({header[i]: (row[i].strip() if i < len(row) else "") for i in range(len(header))})
    return out


def spec_from_xlsx(path: str | Path) -> dict[str, Any]:
    sheets = read_xlsx(path)
    meta = {r["key"]: r["value"] for r in _rows_to_dicts(sheets.get("Meta", [])) if r.get("key")}
    wheels = []
    for r in _rows_to_dicts(sheets["Wheels"]):
        w: dict[str, Any] = {"id": r["id"], "label": r["label"], "kind": r["kind"]}
        if r.get("unit"):
            w["unit"] = r["unit"]
        w.update(decode_wheel_spec(r["kind"], r["spec"]))
        wheels.append(w)

    derived = []
    for r in _rows_to_dicts(sheets.get("Derived", [])):
        d: dict[str, Any] = {
            "id": r["id"], "label": r["label"], "op": r["op"],
            "args": [a.strip() for a in r["args"].split(",") if a.strip()],
        }
        if r.get("threshold", "") != "":
            d["threshold"] = float(r["threshold"])
        derived.append(d)

    rules = []
    for r in _rows_to_dicts(sheets["Rules"]):
        entry: dict[str, Any] = {
            "id": r["id"], "label": r["label"], "unit": r.get("unit", ""),
            "goal": r["goal"], "bias": float(r.get("bias") or 0.0),
            "weights": decode_weights(r["weights"]),
        }
        cmin, cmax = r.get("constraint_min", ""), r.get("constraint_max", "")
        if cmin != "" or cmax != "":
            entry["constraint"] = {
                "min": None if cmin == "" else float(cmin),
                "max": None if cmax == "" else float(cmax),
            }
        rules.append(entry)

    stem = Path(path).stem.lower().replace(" ", "-")
    prim = [p.strip() for p in meta.get("primaryObjectives", "").split(",") if p.strip()]
    return normalize_spec({
        "id": meta.get("id", stem),
        "title": meta.get("title", stem),
        "description": meta.get("description", ""),
        "precision": meta.get("precision", "int8"),
        "maxPermutations": int(float(meta.get("maxPermutations", "65536"))),
        "primaryObjectives": prim if len(prim) == 2 else [rules[0]["id"], rules[1]["id"]],
        "wheels": wheels, "derivedFeatures": derived, "rules": rules,
    })
