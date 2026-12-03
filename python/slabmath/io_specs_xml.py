"""XML StampSpec v1 bidirectional codec matching examples/saas-pricing.xml."""

from __future__ import annotations

from typing import Any
import xml.etree.ElementTree as ET

from .io_specs import SCHEMA_VERSION, normalize_spec


def _fmt_num(val: float) -> str:
    return str(int(val)) if float(val).is_integer() else repr(float(val))


def spec_from_xml_text(xml_text: str) -> dict[str, Any]:
    root = ET.fromstring(xml_text)
    if root.tag != "StampSpec":
        raise ValueError(f"Expected <StampSpec> root, got <{root.tag}>")
    wheels: list[dict[str, Any]] = []
    for w in root.findall("./Wheels/Wheel"):
        kind = w.attrib["kind"]
        item: dict[str, Any] = {"id": w.attrib["id"], "label": w.attrib["label"], "kind": kind}
        if "unit" in w.attrib:
            item["unit"] = w.attrib["unit"]
        if kind == "category":
            item["options"] = [
                {
                    "value": o.attrib["value"],
                    "label": o.attrib.get("label", o.attrib["value"]),
                    "numeric": float(o.attrib.get("numeric", i)),
                }
                for i, o in enumerate(w.findall("./Option"))
            ]
        elif kind == "date_range":
            item.update({"start": w.attrib["start"], "step": w.attrib["step"], "count": int(w.attrib["count"])})
        elif kind == "value_range":
            item.update({"min": float(w.attrib["min"]), "max": float(w.attrib["max"]), "steps": int(w.attrib["steps"])})
        wheels.append(item)

    derived = [
        {
            "id": d.attrib["id"], "label": d.attrib["label"], "op": d.attrib["op"],
            "args": [a.strip() for a in d.attrib["args"].split(",") if a.strip()],
            **({"threshold": float(d.attrib["threshold"])} if "threshold" in d.attrib else {}),
        }
        for d in root.findall("./DerivedFeatures/Derived")
    ]
    rules = []
    for r in root.findall("./Rules/Rule"):
        cmin, cmax = r.attrib.get("min"), r.attrib.get("max")
        rules.append({
            "id": r.attrib["id"], "label": r.attrib["label"], "unit": r.attrib.get("unit", ""),
            "goal": r.attrib["goal"], "bias": float(r.attrib.get("bias", "0")),
            "weights": {wt.attrib["feature"]: float(wt.attrib["value"]) for wt in r.findall("./Weight")},
            **(
                {"constraint": {"min": None if cmin is None else float(cmin), "max": None if cmax is None else float(cmax)}}
                if (cmin is not None or cmax is not None)
                else {}
            ),
        })
    return normalize_spec({
        "id": root.attrib["id"],
        "title": (root.findtext("./Title") or "").strip(),
        "description": (root.findtext("./Description") or "").strip(),
        "precision": root.attrib.get("precision", "int8"),
        "maxPermutations": int(root.attrib.get("maxPermutations", "65536")),
        "primaryObjectives": [(o.text or "").strip() for o in root.findall("./PrimaryObjectives/Objective")],
        "wheels": wheels, "derivedFeatures": derived, "rules": rules,
    })


def spec_to_xml_text(spec: dict[str, Any]) -> str:
    s = normalize_spec(spec)
    root = ET.Element("StampSpec", {
        "schemaVersion": SCHEMA_VERSION, "id": s["id"],
        "precision": s["precision"], "maxPermutations": str(s["maxPermutations"]),
    })
    ET.SubElement(root, "Title").text = s["title"]
    ET.SubElement(root, "Description").text = s["description"]
    po = ET.SubElement(root, "PrimaryObjectives")
    for obj in s["primaryObjectives"]:
        ET.SubElement(po, "Objective").text = obj
    ws = ET.SubElement(root, "Wheels")
    for w in s["wheels"]:
        attrs = {"id": w["id"], "label": w["label"], "kind": w["kind"]}
        if w["kind"] == "date_range":
            attrs.update({"start": w["start"], "step": w["step"], "count": str(w["count"])})
        elif w["kind"] == "value_range":
            attrs.update({"min": _fmt_num(w["min"]), "max": _fmt_num(w["max"]), "steps": str(w["steps"])})
        if w.get("unit"):
            attrs["unit"] = w["unit"]
        w_el = ET.SubElement(ws, "Wheel", attrs)
        for o in w.get("options", []):
            ET.SubElement(w_el, "Option", {"value": o["value"], "label": o["label"], "numeric": str(o["numeric"])})
    dfs = ET.SubElement(root, "DerivedFeatures")
    for d in s["derivedFeatures"]:
        attrs = {"id": d["id"], "label": d["label"], "op": d["op"], "args": ",".join(d["args"])}
        if "threshold" in d:
            attrs["threshold"] = _fmt_num(d["threshold"])
        ET.SubElement(dfs, "Derived", attrs)
    rs = ET.SubElement(root, "Rules")
    for r in s["rules"]:
        attrs = {"id": r["id"], "label": r["label"], "unit": r["unit"], "goal": r["goal"], "bias": str(r["bias"])}
        c = r.get("constraint") or {}
        if c.get("min") is not None:
            attrs["min"] = str(c["min"])
        if c.get("max") is not None:
            attrs["max"] = str(c["max"])
        r_el = ET.SubElement(rs, "Rule", attrs)
        for feat, val in r["weights"].items():
            ET.SubElement(r_el, "Weight", {"feature": feat, "value": str(val)})
    ET.indent(root, space="  ")
    return '<?xml version="1.0" encoding="utf-8"?>\n' + ET.tostring(root, encoding="unicode") + "\n"
