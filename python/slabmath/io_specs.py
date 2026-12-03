"""StampSpec v1 normalization and unified JSON/XML/XLSX/CSV loader & saver."""

from __future__ import annotations

import json
from pathlib import Path
from typing import Any

SCHEMA_VERSION = "slabmath.stamp-spec.v1"


def normalize_spec(raw: dict[str, Any]) -> dict[str, Any]:
    """Return a canonical normalized StampSpec v1 dictionary."""
    wheels: list[dict[str, Any]] = []
    for w in raw["wheels"]:
        kind = w["kind"]
        item: dict[str, Any] = {"id": str(w["id"]), "label": str(w["label"]), "kind": kind}
        if w.get("unit"):
            item["unit"] = str(w["unit"])
        if kind == "category":
            item["options"] = [
                {
                    "value": str(o["value"]),
                    "label": str(o.get("label", o["value"])),
                    "numeric": float(o.get("numeric", i)),
                }
                for i, o in enumerate(w["options"])
            ]
        elif kind == "date_range":
            item.update({"start": str(w["start"]), "step": str(w["step"]), "count": int(w["count"])})
        elif kind == "value_range":
            item.update({"min": float(w["min"]), "max": float(w["max"]), "steps": int(w["steps"])})
        else:
            raise ValueError(f"Unsupported wheel kind: {kind!r}")
        wheels.append(item)

    derived: list[dict[str, Any]] = []
    for df in raw.get("derivedFeatures", []):
        entry: dict[str, Any] = {
            "id": str(df["id"]), "label": str(df["label"]),
            "op": str(df["op"]), "args": [str(a) for a in df["args"]],
        }
        if df.get("threshold") is not None:
            entry["threshold"] = float(df["threshold"])
        derived.append(entry)

    rules: list[dict[str, Any]] = []
    for r in raw["rules"]:
        entry = {
            "id": str(r["id"]), "label": str(r["label"]), "unit": str(r.get("unit", "")),
            "goal": str(r["goal"]), "bias": float(r.get("bias", 0.0)),
            "weights": {str(k): float(v) for k, v in r["weights"].items()},
        }
        c = r.get("constraint")
        if c and (c.get("min") is not None or c.get("max") is not None):
            entry["constraint"] = {
                "min": None if c.get("min") is None else float(c["min"]),
                "max": None if c.get("max") is None else float(c["max"]),
            }
        rules.append(entry)

    return {
        "schemaVersion": SCHEMA_VERSION,
        "id": str(raw["id"]),
        "title": str(raw["title"]),
        "description": str(raw.get("description", "")),
        "precision": str(raw.get("precision", "int8")),
        "maxPermutations": int(raw.get("maxPermutations", 65536)),
        "primaryObjectives": [str(x) for x in raw["primaryObjectives"]],
        "wheels": wheels,
        "derivedFeatures": derived,
        "rules": rules,
    }


def load_spec(path: str | Path) -> dict[str, Any]:
    from .io_specs_csv import spec_from_csv
    from .io_specs_xlsx import spec_from_xlsx
    from .io_specs_xml import spec_from_xml_text

    p = Path(path)
    ext = p.suffix.lower()
    if ext == ".json":
        return normalize_spec(json.loads(p.read_text(encoding="utf-8")))
    if ext == ".xml":
        return spec_from_xml_text(p.read_text(encoding="utf-8"))
    if ext == ".xlsx":
        return spec_from_xlsx(p)
    if ext == ".csv":
        return spec_from_csv(p)
    raise ValueError(f"Unsupported StampSpec extension: {ext!r}")


def save_spec(spec: dict[str, Any], path: str | Path) -> Path:
    from .io_specs_csv import spec_to_csv
    from .io_specs_xlsx import spec_to_xlsx
    from .io_specs_xml import spec_to_xml_text

    p = Path(path)
    p.parent.mkdir(parents=True, exist_ok=True)
    ext = p.suffix.lower()
    if ext == ".json":
        p.write_text(json.dumps(normalize_spec(spec), indent=2) + "\n", encoding="utf-8")
        return p
    if ext == ".xml":
        p.write_text(spec_to_xml_text(spec), encoding="utf-8")
        return p
    if ext == ".xlsx":
        return spec_to_xlsx(spec, p)
    if ext == ".csv":
        return spec_to_csv(spec, p)
    raise ValueError(f"Unsupported StampSpec extension: {ext!r}")
