"""CSV StampSpec v1 codec."""

from __future__ import annotations

import csv
from pathlib import Path
from typing import Any

from .io_specs import normalize_spec
from .io_specs_xlsx import decode_weights, decode_wheel_spec, encode_weights, encode_wheel_spec


def spec_to_csv(spec: dict[str, Any], path: str | Path) -> Path:
    s = normalize_spec(spec)
    out = Path(path)
    out.parent.mkdir(parents=True, exist_ok=True)
    with out.open("w", newline="", encoding="utf-8") as fh:
        w = csv.writer(fh)
        w.writerow(["section", "c1", "c2", "c3", "c4", "c5", "c6", "c7", "c8"])
        for k, v in [
            ("id", s["id"]), ("title", s["title"]), ("description", s["description"]),
            ("precision", s["precision"]), ("maxPermutations", str(s["maxPermutations"])),
            ("primaryObjectives", ",".join(s["primaryObjectives"])),
        ]:
            w.writerow(["meta", k, v, "", "", "", "", "", ""])
        for wh in s["wheels"]:
            w.writerow(["wheel", wh["id"], wh["label"], wh["kind"], encode_wheel_spec(wh), wh.get("unit", ""), "", "", ""])
        for df in s["derivedFeatures"]:
            w.writerow(["derived", df["id"], df["label"], df["op"], ",".join(df["args"]), df.get("threshold", ""), "", "", ""])
        for rl in s["rules"]:
            c = rl.get("constraint") or {}
            w.writerow([
                "rule", rl["id"], rl["label"], rl["unit"], rl["goal"], rl["bias"],
                "" if c.get("min") is None else c["min"],
                "" if c.get("max") is None else c["max"],
                encode_weights(rl["weights"]),
            ])
    return out


def spec_from_csv(path: str | Path) -> dict[str, Any]:
    meta: dict[str, str] = {}
    wheels: list[dict[str, Any]] = []
    derived: list[dict[str, Any]] = []
    rules: list[dict[str, Any]] = []
    with Path(path).open("r", newline="", encoding="utf-8") as fh:
        reader = csv.reader(fh)
        next(reader, None)
        for row in reader:
            if not row or not row[0].strip():
                continue
            sec = row[0].strip().lower()
            pad = row + [""] * (9 - len(row))
            if sec == "meta":
                meta[pad[1]] = pad[2]
            elif sec == "wheel":
                item: dict[str, Any] = {"id": pad[1], "label": pad[2], "kind": pad[3]}
                if pad[5]:
                    item["unit"] = pad[5]
                item.update(decode_wheel_spec(pad[3], pad[4]))
                wheels.append(item)
            elif sec == "derived":
                d: dict[str, Any] = {
                    "id": pad[1], "label": pad[2], "op": pad[3],
                    "args": [a.strip() for a in pad[4].split(",") if a.strip()],
                }
                if pad[5] != "":
                    d["threshold"] = float(pad[5])
                derived.append(d)
            elif sec == "rule":
                r: dict[str, Any] = {
                    "id": pad[1], "label": pad[2], "unit": pad[3], "goal": pad[4],
                    "bias": float(pad[5] or 0.0), "weights": decode_weights(pad[8]),
                }
                if pad[6] != "" or pad[7] != "":
                    r["constraint"] = {
                        "min": None if pad[6] == "" else float(pad[6]),
                        "max": None if pad[7] == "" else float(pad[7]),
                    }
                rules.append(r)
    prim = [p.strip() for p in meta.get("primaryObjectives", "").split(",") if p.strip()]
    return normalize_spec({
        "id": meta.get("id", Path(path).stem),
        "title": meta.get("title", Path(path).stem),
        "description": meta.get("description", ""),
        "precision": meta.get("precision", "int8"),
        "maxPermutations": int(float(meta.get("maxPermutations", "65536"))),
        "primaryObjectives": prim if len(prim) == 2 else [rules[0]["id"], rules[1]["id"]],
        "wheels": wheels, "derivedFeatures": derived, "rules": rules,
    })
