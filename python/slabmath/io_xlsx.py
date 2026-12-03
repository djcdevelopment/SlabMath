"""Zero-dependency OpenXML (.xlsx) workbook reader and writer."""

from __future__ import annotations

import re
import zipfile
from pathlib import Path
from typing import Any
import xml.etree.ElementTree as ET
from xml.sax.saxutils import escape

NS_MAIN = "http://schemas.openxmlformats.org/spreadsheetml/2006/main"
NS_REL = "http://schemas.openxmlformats.org/officeDocument/2006/relationships"
NS_PKG = "http://schemas.openxmlformats.org/package/2006/relationships"
NS_CT = "http://schemas.openxmlformats.org/package/2006/content-types"
_CELL_REF_RE = re.compile(r"^([A-Z]+)(\d+)$")


def _col_letter(idx: int) -> str:
    out: list[str] = []
    n = idx + 1
    while n > 0:
        n, rem = divmod(n - 1, 26)
        out.append(chr(65 + rem))
    return "".join(reversed(out))


def _col_index(letters: str) -> int:
    idx = 0
    for ch in letters:
        idx = idx * 26 + (ord(ch) - 64)
    return idx - 1


def _xml_text(val: Any) -> str:
    return escape("" if val is None else str(val), {'"': "&quot;", "'": "&apos;"})


def _build_sheet_xml(rows: list[list[Any]]) -> str:
    lines = [
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>',
        f'<worksheet xmlns="{NS_MAIN}"><sheetData>',
    ]
    for r_idx, row in enumerate(rows, start=1):
        cells: list[str] = []
        for c_idx, val in enumerate(row):
            if val is None or val == "":
                continue
            ref = f"{_col_letter(c_idx)}{r_idx}"
            if isinstance(val, bool):
                cells.append(f'<c r="{ref}" t="b"><v>{1 if val else 0}</v></c>')
            elif isinstance(val, (int, float)):
                cells.append(f'<c r="{ref}"><v>{val!r}</v></c>')
            else:
                txt = _xml_text(val)
                cells.append(
                    f'<c r="{ref}" t="inlineStr"><is><t xml:space="preserve">{txt}</t></is></c>'
                )
        lines.append(f'<row r="{r_idx}">{"".join(cells)}</row>')
    lines.append("</sheetData></worksheet>")
    return "\n".join(lines)


def write_xlsx(path: str | Path, sheets: dict[str, list[list[Any]]]) -> Path:
    """Write a multi-sheet genuine OpenXML .xlsx workbook using only stdlib."""
    out_path = Path(path)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    sheet_items = list(sheets.items())
    hdr = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'

    ct_parts = [
        '<Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>',
        '<Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>',
    ]
    wb_sheets: list[str] = []
    wb_rels = [
        '<Relationship Id="rIdStyle" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>'
    ]
    for i, (name, _) in enumerate(sheet_items, start=1):
        safe = _xml_text(name[:31])
        ct_parts.append(
            f'<Override PartName="/xl/worksheets/sheet{i}.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>'
        )
        wb_sheets.append(f'<sheet name="{safe}" sheetId="{i}" r:id="rId{i}"/>')
        wb_rels.append(
            f'<Relationship Id="rId{i}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet{i}.xml"/>'
        )

    content_types = (
        f'{hdr}<Types xmlns="{NS_CT}">'
        '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>'
        '<Default Extension="xml" ContentType="application/xml"/>'
        f'{"".join(ct_parts)}</Types>'
    )
    root_rels = (
        f'{hdr}<Relationships xmlns="{NS_PKG}">'
        '<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>'
        "</Relationships>"
    )
    workbook_xml = f'{hdr}<workbook xmlns="{NS_MAIN}" xmlns:r="{NS_REL}"><sheets>{"".join(wb_sheets)}</sheets></workbook>'
    workbook_rels = f'{hdr}<Relationships xmlns="{NS_PKG}">{"".join(wb_rels)}</Relationships>'
    styles_xml = (
        f'{hdr}<styleSheet xmlns="{NS_MAIN}">'
        '<fonts count="1"><font><sz val="11"/><name val="Calibri"/></font></fonts>'
        '<fills count="1"><fill><patternFill patternType="none"/></fill></fills>'
        '<borders count="1"><border/></borders>'
        '<cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>'
        '<cellXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/></cellXfs>'
        "</styleSheet>"
    )

    with zipfile.ZipFile(out_path, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        zf.writestr("[Content_Types].xml", content_types)
        zf.writestr("_rels/.rels", root_rels)
        zf.writestr("xl/workbook.xml", workbook_xml)
        zf.writestr("xl/_rels/workbook.xml.rels", workbook_rels)
        zf.writestr("xl/styles.xml", styles_xml)
        for i, (_, rows) in enumerate(sheet_items, start=1):
            zf.writestr(f"xl/worksheets/sheet{i}.xml", _build_sheet_xml(rows))
    return out_path


def _parse_shared_strings(zf: zipfile.ZipFile) -> list[str]:
    if "xl/sharedStrings.xml" not in zf.namelist():
        return []
    root = ET.fromstring(zf.read("xl/sharedStrings.xml"))
    return ["".join(t.text or "" for t in si.iter(f"{{{NS_MAIN}}}t")) for si in root.findall(f"{{{NS_MAIN}}}si")]


def _parse_cell(cell: ET.Element, shared: list[str]) -> str:
    ctype = cell.attrib.get("t", "")
    if ctype == "inlineStr":
        return "".join(t.text or "" for t in cell.iter(f"{{{NS_MAIN}}}t"))
    val_el = cell.find(f"{{{NS_MAIN}}}v")
    raw = "" if val_el is None or val_el.text is None else val_el.text
    if ctype == "s" and raw.isdigit():
        idx = int(raw)
        return shared[idx] if 0 <= idx < len(shared) else ""
    return ("true" if raw == "1" else "false") if ctype == "b" else raw


def read_xlsx(path: str | Path) -> dict[str, list[list[str]]]:
    """Read all sheets of an OpenXML .xlsx workbook into dict[sheet_name, rows]."""
    with zipfile.ZipFile(path, "r") as zf:
        shared = _parse_shared_strings(zf)
        wb = ET.fromstring(zf.read("xl/workbook.xml"))
        rels = ET.fromstring(zf.read("xl/_rels/workbook.xml.rels"))
        rel_map = {r.attrib["Id"]: r.attrib["Target"].lstrip("/") for r in rels.findall(f"{{{NS_PKG}}}Relationship")}
        sheets: dict[str, list[list[str]]] = {}
        for sh in wb.findall(f".//{{{NS_MAIN}}}sheet"):
            target = rel_map[sh.attrib[f"{{{NS_REL}}}id"]]
            target = target if target.startswith("xl/") else f"xl/{target}"
            sroot = ET.fromstring(zf.read(target))
            rows: list[list[str]] = []
            for row_el in sroot.findall(f".//{{{NS_MAIN}}}sheetData/{{{NS_MAIN}}}row"):
                row_vals: dict[int, str] = {}
                col_cursor = 0
                for c_el in row_el.findall(f"{{{NS_MAIN}}}c"):
                    m = _CELL_REF_RE.match(c_el.attrib.get("r", ""))
                    c_idx = _col_index(m.group(1)) if m else col_cursor
                    row_vals[c_idx] = _parse_cell(c_el, shared)
                    col_cursor = c_idx + 1
                if row_vals:
                    width = max(row_vals.keys()) + 1
                    rows.append([row_vals.get(i, "") for i in range(width)])
            sheets[sh.attrib["name"]] = rows
    return sheets
