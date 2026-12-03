#!/usr/bin/env python3
"""
SlabMath CP-SAT Project Planner & Replanner (OR-Tools CP-SAT).

Models goals, segments, impacts, outcomes, dependencies, parallel work lanes,
and actuals-vs-estimates so we can solve optimal schedules (Gantt charts) and
replan whenever empirical learning shifts durations, risks, or dependencies.
"""
from __future__ import annotations

import argparse
import json
from dataclasses import dataclass, asdict
from pathlib import Path
from typing import List, Dict, Any

from ortools.sat.python import cp_model


@dataclass
class TaskSpec:
    id: str
    segment: str
    title: str
    lane: str
    duration_min: int
    impact: int  # 1..10 business/user impact
    why: str
    outcome: str
    success_metric: str
    deps: List[str]
    risk: str
    status: str = "pending"  # pending | done | replanned
    actual_min: int | None = None


def build_tasks(revision: int, actuals: Dict[str, int] | None = None) -> List[TaskSpec]:
    """Return task graph for a given planning revision."""
    actuals = actuals or {}
    tasks = [
        TaskSpec(
            id="T01",
            segment="S1_Framing_Contracts",
            title="Freeze StampSpec, .slab binary, and ResultGraph v1 schemas + 3 presets",
            lane="architect",
            duration_min=8,
            impact=10,
            why="Interchangeable Python/C#/JS/JSON/XML/XLSX stages fail without one strict shared contract.",
            outcome="schemas/*.json, docs/SPEC-SLAB-FORMAT.md, examples/*.json + *.xml",
            success_metric="All 3 presets validate cleanly; deterministic feature & symmetric INT4/INT8 math locked.",
            deps=[],
            risk="Nonlinear spreadsheet formulas may need derived basis ops.",
        ),
        TaskSpec(
            id="T02",
            segment="S2_Python_NPU_Engine",
            title="Implement Python stamper, INT4/INT8/FP64 engines, OpenVINO NPU runner & CLI",
            lane="python_npu",
            duration_min=14,
            impact=10,
            why="Fast prototyping + real Arrow Lake NPU hardware proof (INT4 & INT8) grounds every claim in truth.",
            outcome="python/slabmath/* (stamper, slab_io, engines, npu_openvino, projector, exporters, cli)",
            success_metric="Runs 65,536 scenarios on live Intel AI Boost NPU (INT4 & INT8) with zero error against FP64 audit.",
            deps=["T01"],
            risk="OpenVINO NPU INT4 packing or dynamic shape limits may require padding K/N.",
        ),
        TaskSpec(
            id="T03",
            segment="S3_DotNet_Production",
            title="Implement C# .NET 10 SlabMath.Core, SIMD engine, zero-dep XLSX/JSON/XML IO & CLI",
            lane="dotnet_core",
            duration_min=16,
            impact=9,
            why="Derek prefers prototyping in Python and writing durable user tools in C# (.NET 10, zero-friction CLI).",
            outcome="dotnet/src/SlabMath.Core, dotnet/src/SlabMath.Cli, dotnet/tests/SlabMath.Tests",
            success_metric="dotnet build/test pass with TreatWarningsAsErrors=true; reads/writes genuine .xlsx, .json, .xml, .slab.",
            deps=["T01"],
            risk="Zero-dependency OpenXML .xlsx parser/writer must handle sharedStrings and numeric styles cleanly.",
        ),
        TaskSpec(
            id="T04",
            segment="S4_Web_Interactive",
            title="Build GitHub Pages interactive Spreadsheet-Stamp-Slab-ObjectGraph-Visual app",
            lane="web_surface",
            duration_min=18,
            impact=10,
            why="Primary landing page for LinkedIn & GitHub: must deliver the 30-second visceral 'aha!' with zero install.",
            outcome="docs/index.html, docs/styles.css, docs/js/{slab-engine.js,presets.js,charts.js,app.js}",
            success_metric="Evaluates 65,536 scenarios in browser, animates stamp press, shows JSON/XML/XLSX Object Graph, copies Light Prompts.",
            deps=["T01"],
            risk="65,536-row browser execution must stay responsive (<150ms or off-thread worker) and clear on mobile/desktop.",
        ),
        TaskSpec(
            id="T05",
            segment="S2_Python_NPU_Engine",
            title="Capture live Arrow Lake NPU vs CPU vs INT4/INT8 benchmark receipts (SHA-256)",
            lane="python_npu",
            duration_min=6,
            impact=9,
            why="Real verifiable receipts (ms, cells/s, compression, quantization error) separate proof from hype.",
            outcome="benchmarks/arrow-lake-npu-receipt.v1.json + embedded into docs/data/npu-receipt.json",
            success_metric="Live OpenVINO NPU INT4 + INT8 + CPU NumPy measurements recorded with SHA-256 receipt and JEPA :18097 healthy.",
            deps=["T02"],
            risk="NPU compilation warmup vs steady-state must be reported honestly as separate columns.",
        ),
        TaskSpec(
            id="T06",
            segment="S5_Parity_Validation",
            title="Run 4-way cross-engine parity & interchangeability suite (Python, NPU, C#, JS)",
            lane="qa_verify",
            duration_min=10,
            impact=10,
            why="Proves every pipeline stage is genuinely interchangeable: Python/C# .slab & JSON/XML/XLSX round-trips match.",
            outcome="tests/test_cross_engine_parity.py + benchmarks/parity-receipt.v1.json",
            success_metric="Exact integer INT8/INT4 parity across Python NumPy, C# .NET 10, JS Node, and bounded match on Arrow Lake NPU.",
            deps=["T02", "T03", "T04"],
            risk="Floating-point rounding ties at 0.5 during quantization can cause +/-1 LSB drift unless tie-breaking is unified.",
        ),
        TaskSpec(
            id="T07",
            segment="S4_Web_Interactive",
            title="Wire live NPU receipts, Light Prompts kit, XLSX export & degraded-mode honesty in Pages",
            lane="web_surface",
            duration_min=8,
            impact=9,
            why="Closes the loop from browser demo -> user's own AI agent prompt -> local NPU/C# execution with zero hype.",
            outcome="Updated docs/ with live receipts, copyable Light Prompts, CSV/JSON/XML/XLSX import-export, and inline error audits",
            success_metric="Cold visitor can paste an agent-generated JSON/XML/CSV spec and immediately see stamped results + visuals.",
            deps=["T04", "T05"],
            risk="Imported malformed agent JSON/XML must fail loudly with actionable field-level guidance (SG8).",
        ),
        TaskSpec(
            id="T08",
            segment="S5_Parity_Validation",
            title="Visual browser QA, cold-visitor cognitive walkthrough & solo validation audit",
            lane="qa_verify",
            duration_min=10,
            impact=9,
            why="Verification != Validation (design-methodology I4): prove layout, readability, interactions & 30s comprehension.",
            outcome="Real headless Firefox captures, DOM/JS smoke tests, Form/Setup/Substance audit receipt",
            success_metric="Zero console errors, verified desktop + mobile renders, 3-mode cognitive check (2PM/3AM/3-week) documented.",
            deps=["T06", "T07"],
            risk="Chart text overlap or dense layout on smaller screens may require layout tuning.",
        ),
        TaskSpec(
            id="T09",
            segment="S6_GitHub_Release_Ready",
            title="Author README, GitHub Actions (Pages + CI), LinkedIn launch kit & final CP-SAT retro",
            lane="architect",
            duration_min=8,
            impact=9,
            why="Makes the repo immediately publishable to GitHub + Pages + LinkedIn with clean cold-start orientation.",
            outcome="README.md, .github/workflows/{pages.yml,ci.yml}, docs/PROMPTS.md, planning/PLAN.md (final rev)",
            success_metric="Clean git history, reproducible 1-command local checks, zero unverified claims.",
            deps=["T08"],
            risk="CI workflow must match repo directory structure and GitHub Pages branch/artifact rules.",
        ),
    ]

    # Revision 2+: Learning-driven replanning from live Wave 1-2 empirical findings:
    # 1. Split monolithic T04 -> T04a (JS engine + presets) + T04b (HTML/CSS/SVG/UI)
    #    after direct transcript.jsonl supervision caught T04 stalling in planning.
    # 2. Insert T05b (Preset 65K calibration, cloud-cost boundary cliff fix, IEEE-754 eps=1e-9 parity fix,
    #    and refreshed Arrow Lake NPU SHA-256 receipt) discovered by Python/C# live execution!
    if revision >= 2:
        t04_orig = [t for t in tasks if t.id == "T04"][0]
        tasks = [t for t in tasks if t.id != "T04"]
        t04a = TaskSpec(
            id="T04a",
            segment="S4_Web_Interactive",
            title="Build JS slab-engine.js + presets.js (re-sliced after T04 stall)",
            lane="web_engine",
            duration_min=actuals.get("T04a", 7),
            impact=10,
            why="Re-sliced monolithic T04 after supervisor transcript check caught long planning stall.",
            outcome="docs/js/slab-engine.js, docs/js/presets.js",
            success_metric="Runs 65,536 rows in ~10-13ms in V8, XML round-trip & XLSX PK zip pass.",
            deps=["T01"],
            risk="Quoted attribute slashes in XML regex (caught & fixed immediately).",
            status="done" if "T04a" in actuals else "replanned",
            actual_min=actuals.get("T04a"),
        )
        t04b = TaskSpec(
            id="T04b",
            segment="S4_Web_Interactive",
            title="Build GitHub Pages HTML, CSS, SVG charts & XSS-safe app.js (re-sliced)",
            lane="web_surface",
            duration_min=actuals.get("T04b", 8),
            impact=10,
            why="Decoupled UI/SVG authoring in parallel against frozen SlabMath JS contract.",
            outcome="docs/index.html, docs/styles.css, docs/js/charts.js, docs/js/app.js",
            success_metric="Zero innerHTML, 0 broken IDs/anchors, live NPU receipt slot wired.",
            deps=["T01"],
            risk="Chart readability & responsive spacing verified in T08 visual QA.",
            status="done" if "T04b" in actuals else "replanned",
            actual_min=actuals.get("T04b"),
        )
        t05b = TaskSpec(
            id="T05b",
            segment="S2_Python_NPU_Engine",
            title="Fix saas-pricing 32K->65K, cloud-cost cliff, IEEE-754 eps=1e-9 & re-receipt NPU",
            lane="architect",
            duration_min=actuals.get("T05b", 5),
            impact=10,
            why="Live execution caught 32,768 vs 65,536 wheel math, cloud-cost bias cliff, and 1e-14 FMA boundary flips.",
            outcome="Synced examples/*.json/*.xml, docs/data/npu-receipt.json, SPEC-SLAB-FORMAT.md eps=1e-9",
            success_metric="Both flagship presets stamp exact 65,536 rows; INT8 achieves 10/10 feasible top-10 overlap.",
            deps=["T02", "T03", "T04a", "T05"],
            risk="Re-running tests across Python, C#, and JS confirms zero regression.",
            status="done" if "T05b" in actuals else "replanned",
            actual_min=actuals.get("T05b"),
        )
        # Rewire T06 and T07 dependencies to the re-sliced tasks
        for t in tasks:
            if t.id == "T06":
                t.deps = ["T05b", "T04a"]
            elif t.id == "T07":
                t.deps = ["T04b", "T05b"]
            if t.id in actuals:
                t.actual_min = actuals[t.id]
                t.duration_min = max(1, actuals[t.id])
                t.status = "done"
        tasks.extend([t04a, t04b, t05b])

    # Revision 3: Visual browser QA (Firefox headless light/dark + full-scroll bands) caught 5 real UX/CLI defects
    # (7-wheel title truncation/wrap, dark-mode FOUC/contrast, deep-link pill state, top-table KPI scroll, CLI flag drift).
    # Insert T08b (Visual & CLI Remediation + Re-Capture) before T09 release packaging.
    if revision >= 3:
        t08b = TaskSpec(
            id="T08b",
            segment="S5_Parity_Validation",
            title="Fix 5 visual/CLI defects found in Firefox QA & re-verify screenshots",
            lane="web_surface",
            duration_min=actuals.get("T08b", 5),
            impact=9,
            why="Visual pixel inspection caught 5 real defects static checks missed (CLI flags, dark contrast, 7-wheel wrap, table KPI order).",
            outcome="Updated docs/{index.html,styles.css,js/app.js}, verbatim CLI proof, clean light/dark Firefox captures",
            success_metric="All 7 wheels single-row readable, dark mode zero-FOUC high-contrast, verbatim CLI commands exit 0.",
            deps=["T08"],
            risk="Low; verified mechanically via re-capture.",
            status="done" if "T08b" in actuals else "replanned",
            actual_min=actuals.get("T08b"),
        )
        for t in tasks:
            if t.id == "T09":
                t.deps = ["T08b"]
        tasks.append(t08b)
    return tasks


def solve_schedule(tasks: List[TaskSpec], max_parallel: int = 3) -> Dict[str, Any]:
    model = cp_model.CpModel()
    horizon = sum(t.duration_min for t in tasks) + 10

    starts, ends, intervals = {}, {}, {}
    lane_intervals: Dict[str, List[Any]] = {}

    for t in tasks:
        s = model.NewIntVar(0, horizon, f"start_{t.id}")
        e = model.NewIntVar(0, horizon, f"end_{t.id}")
        iv = model.NewIntervalVar(s, t.duration_min, e, f"iv_{t.id}")
        starts[t.id] = s
        ends[t.id] = e
        intervals[t.id] = iv
        lane_intervals.setdefault(t.lane, []).append(iv)

    # Precedence DAG
    for t in tasks:
        for dep in t.deps:
            model.Add(starts[t.id] >= ends[dep])

    # NoOverlap per workstream lane
    for lane, ivs in lane_intervals.items():
        model.AddNoOverlap(ivs)

    # Global concurrency cap (cumulative capacity)
    model.AddCumulative(list(intervals.values()), [1] * len(tasks), max_parallel)

    makespan = model.NewIntVar(0, horizon, "makespan")
    model.AddMaxEquality(makespan, list(ends.values()))

    # Multi-objective: minimize makespan primarily, and pull high-impact tasks earlier
    weighted_completion = sum(t.impact * ends[t.id] for t in tasks)
    model.Minimize(makespan * 1000 + weighted_completion)

    solver = cp_model.CpSolver()
    solver.parameters.max_time_in_seconds = 5.0
    status = solver.Solve(model)
    status_name = solver.StatusName(status)
    if status not in (cp_model.OPTIMAL, cp_model.FEASIBLE):
        raise RuntimeError(f"CP-SAT failed: {status_name}")

    scheduled = []
    for t in tasks:
        st = int(solver.Value(starts[t.id]))
        en = int(solver.Value(ends[t.id]))
        d = asdict(t)
        d["start_min"] = st
        d["end_min"] = en
        scheduled.append(d)

    scheduled.sort(key=lambda x: (x["start_min"], x["id"]))

    # Compute critical path (tasks with zero slack on optimal makespan)
    ms = int(solver.Value(makespan))
    by_id = {x["id"]: x for x in scheduled}
    # Backward pass for latest finish
    latest_finish = {x["id"]: ms for x in scheduled}
    for x in sorted(scheduled, key=lambda r: -r["end_min"]):
        lf = latest_finish[x["id"]]
        ls = lf - x["duration_min"]
        for dep in x["deps"]:
            latest_finish[dep] = min(latest_finish[dep], ls)
    for x in scheduled:
        x["slack_min"] = latest_finish[x["id"]] - x["end_min"]
        x["critical_path"] = (x["slack_min"] == 0)

    total_effort = sum(x["duration_min"] for x in scheduled)
    return {
        "solver": "OR-Tools CP-SAT",
        "status": status_name,
        "max_parallel_lanes": max_parallel,
        "makespan_min": ms,
        "total_effort_min": total_effort,
        "parallelism_speedup": round(total_effort / ms, 2) if ms else 1.0,
        "critical_path_ids": [x["id"] for x in scheduled if x["critical_path"]],
        "tasks": scheduled,
    }


def render_ascii_gantt(result: Dict[str, Any]) -> str:
    ms = result["makespan_min"]
    scale = 2  # 2 mins per char
    cols = (ms + scale - 1) // scale
    lines = [
        f"CP-SAT Schedule ({result['status']}) | Makespan: {ms}m vs Serial: {result['total_effort_min']}m "
        f"({result['parallelism_speedup']}x speedup) | Critical Path: {' -> '.join(result['critical_path_ids'])}",
        "",
        f"{'ID':<4} {'Lane':<12} {'Start-End':<10} {'CP':<3} | " + "".join(f"{i*scale:<2}" if i % 5 == 0 else "  " for i in range(cols)),
        "-" * (34 + cols * 2),
    ]
    for t in result["tasks"]:
        bar = ["  "] * cols
        s_idx = t["start_min"] // scale
        e_idx = max(s_idx + 1, (t["end_min"] + scale - 1) // scale)
        ch = "##" if t["critical_path"] else "=="
        for i in range(s_idx, min(cols, e_idx)):
            bar[i] = ch
        cp_mark = "*" if t["critical_path"] else " "
        lines.append(
            f"{t['id']:<4} {t['lane']:<12} {t['start_min']:>3}-{t['end_min']:<3}m   {cp_mark:<3} | {''.join(bar)}  {t['title']}"
        )
    return "\n".join(lines)


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--rev", type=int, default=1)
    parser.add_argument("--max-parallel", type=int, default=3)
    parser.add_argument("--actuals-json", type=str, default="")
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()

    actuals = json.loads(args.actuals_json) if args.actuals_json else {}
    tasks = build_tasks(args.rev, actuals)
    result = solve_schedule(tasks, max_parallel=args.max_parallel)
    result["revision"] = args.rev
    args.out.parent.mkdir(parents=True, exist_ok=True)
    args.out.write_text(json.dumps(result, indent=2) + "\n")
    print(render_ascii_gantt(result))


if __name__ == "__main__":
    main()
