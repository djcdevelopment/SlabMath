"""Exporters for SlabMath ResultGraph v1: JSON, XML, CSV, and 4-sheet XLSX."""

from __future__ import annotations

import csv
import json
from pathlib import Path
from typing import Any
import xml.etree.ElementTree as ET

from .io_xlsx import write_xlsx


def save_result_json(graph: dict[str, Any], path: str | Path) -> Path:
    out = Path(path)
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(json.dumps(graph, indent=2) + "\n", encoding="utf-8")
    return out


def result_to_xml_text(graph: dict[str, Any]) -> str:
    ex = graph["execution"]
    qa = graph["quantizationAudit"]
    sm = graph["summary"]
    root = ET.Element("ResultGraph", {
        "schemaVersion": str(graph["schemaVersion"]),
        "specId": str(graph["specId"]),
        "specTitle": str(graph["specTitle"]),
        "generatedAtUtc": str(graph["generatedAtUtc"]),
    })
    ex_el = ET.SubElement(root, "Execution")
    for k, v in ex.items():
        ex_el.attrib[str(k)] = str(v)

    qa_el = ET.SubElement(root, "QuantizationAudit")
    for k, v in qa.items():
        if k != "perRule":
            qa_el.attrib[str(k)] = str(v)
    for pr in qa.get("perRule", []):
        ET.SubElement(qa_el, "RuleAudit", {str(k): str(v) for k, v in pr.items()})

    sm_el = ET.SubElement(root, "Summary", {
        "feasibleCount": str(sm["feasibleCount"]),
        "infeasibleCount": str(sm["infeasibleCount"]),
        "feasibilityPct": str(sm["feasibilityPct"]),
        "primaryObjectives": ",".join(sm["primaryObjectives"]),
    })
    for rid, rinfo in sm.get("ruleRanges", {}).items():
        ET.SubElement(sm_el, "RuleRange", {"id": rid, **{str(k): str(v) for k, v in rinfo.items()}})

    def _add_scenarios(parent_tag: str, rows: list[dict[str, Any]]) -> None:
        sec = ET.SubElement(root, parent_tag)
        for item in rows:
            attrs = {"rowIndex": str(item["rowIndex"]), "feasible": str(item["feasible"]).lower()}
            if "rank" in item:
                attrs["rank"] = str(item["rank"])
            s_el = ET.SubElement(sec, "Scenario", attrs)
            for wk, wv in item["wheels"].items():
                ET.SubElement(s_el, "Wheel", {"id": str(wk), "value": str(wv)})
            for rk, rv in item["scores"].items():
                ET.SubElement(s_el, "Score", {"rule": str(rk), "value": str(rv)})

    _add_scenarios("TopScenarios", graph.get("topScenarios", []))
    _add_scenarios("ParetoFrontier", graph.get("paretoFrontier", []))

    ws_el = ET.SubElement(root, "WheelSensitivities")
    for ws in graph.get("wheelSensitivities", []):
        w_node = ET.SubElement(ws_el, "WheelSensitivity", {
            "wheelId": str(ws["wheelId"]),
            "wheelLabel": str(ws["wheelLabel"]),
            "impactSpread": str(ws["impactSpread"]),
        })
        for opt in ws.get("options", []):
            ET.SubElement(w_node, "Option", {str(k): str(v) for k, v in opt.items()})

    ET.indent(root, space="  ")
    return '<?xml version="1.0" encoding="utf-8"?>\n' + ET.tostring(root, encoding="unicode") + "\n"


def save_result_xml(graph: dict[str, Any], path: str | Path) -> Path:
    out = Path(path)
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(result_to_xml_text(graph), encoding="utf-8")
    return out


def _scenario_table(rows: list[dict[str, Any]], include_rank: bool) -> list[list[Any]]:
    if not rows:
        return [["rank", "rowIndex", "feasible"] if include_rank else ["rowIndex", "feasible"]]
    wheel_keys = list(rows[0]["wheels"].keys())
    score_keys = list(rows[0]["scores"].keys())
    header: list[Any] = (["rank"] if include_rank else []) + ["rowIndex", "feasible"] + wheel_keys + score_keys
    table: list[list[Any]] = [header]
    for item in rows:
        prefix: list[Any] = ([item.get("rank", "")] if include_rank else []) + [item["rowIndex"], item["feasible"]]
        table.append(
            prefix
            + [item["wheels"].get(k, "") for k in wheel_keys]
            + [item["scores"].get(k, "") for k in score_keys]
        )
    return table


def save_result_csv(graph: dict[str, Any], path: str | Path) -> Path:
    out = Path(path)
    out.parent.mkdir(parents=True, exist_ok=True)
    table = _scenario_table(graph.get("topScenarios", []), include_rank=True)
    with out.open("w", newline="", encoding="utf-8") as fh:
        csv.writer(fh).writerows(table)
    return out


def save_result_xlsx(graph: dict[str, Any], path: str | Path) -> Path:
    """Write genuine 4-sheet Excel workbook: Summary, TopScenarios, ParetoFrontier, WheelSensitivity."""
    ex = graph["execution"]
    qa = graph["quantizationAudit"]
    sm = graph["summary"]

    summary_rows: list[list[Any]] = [
        ["section", "metric", "value"],
        ["meta", "schemaVersion", graph["schemaVersion"]],
        ["meta", "specId", graph["specId"]],
        ["meta", "specTitle", graph["specTitle"]],
        ["meta", "generatedAtUtc", graph["generatedAtUtc"]],
    ]
    for k, v in ex.items():
        summary_rows.append(["execution", k, v])
    for k, v in qa.items():
        if k != "perRule":
            summary_rows.append(["quantizationAudit", k, v])
    summary_rows.extend([
        ["summary", "feasibleCount", sm["feasibleCount"]],
        ["summary", "infeasibleCount", sm["infeasibleCount"]],
        ["summary", "feasibilityPct", sm["feasibilityPct"]],
        ["summary", "primaryObjectives", ", ".join(sm["primaryObjectives"])],
    ])

    sens_rows: list[list[Any]] = [
        ["wheelId", "wheelLabel", "impactSpread", "option", "meanPrimaryScore", "minPrimaryScore", "maxPrimaryScore", "feasibleCount"]
    ]
    for ws in graph.get("wheelSensitivities", []):
        for opt in ws.get("options", []):
            sens_rows.append([
                ws["wheelId"], ws["wheelLabel"], ws["impactSpread"],
                opt["option"], opt["meanPrimaryScore"], opt["minPrimaryScore"],
                opt["maxPrimaryScore"], opt["feasibleCount"],
            ])

    sheets = {
        "Summary": summary_rows,
        "TopScenarios": _scenario_table(graph.get("topScenarios", []), include_rank=True),
        "ParetoFrontier": _scenario_table(graph.get("paretoFrontier", []), include_rank=False),
        "WheelSensitivity": sens_rows,
    }
    return write_xlsx(path, sheets)
