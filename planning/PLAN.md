# SlabMath Architecture, Goals & CP-SAT Execution Plan

**Owner:** Derek Ciula · **Date:** 2026-12-03  
**Design Posture:** `design-methodology` (Bounded Ownership `I1`, Orthogonal State `I2`, Scenario-First Anti-Widget UX `I3`, Verification != Validation `I4`, Surface Profile 3 Public Proof + Profile 4 Human-Partner Kit)

---

## 1. Core Goal & Why This Project Exists

SteppeWatch proved that an idle client NPU can execute quantized matrix slabs (`INT8`/`INT4`) at zero GPU VRAM and zero API cost, but asked first-time readers to cross **four unfamiliar abstractions at once** (NPU silicon + quantized matrix slabs + neural embeddings + JEPA agent watchdogs).

**SlabMath** narrows the front door to **one visceral mental model everyone already understands**:
1. **A Spreadsheet** with dropdown categories, date ranges, and value ranges.
2. **A Rotating Library Date Stamp** that spins those columns to stamp up to **65,536 concrete rows** into a compact `INT4` or `INT8` slab.
3. **Spreadsheet x Spreadsheet = Output Spreadsheet** (`Stamped Scenarios [N x K]` x `Scoring Rules / What-If Lenses [K x M]` = `Evaluated Outcomes [N x M]`) — running at **1.5–3.2 ms** on a client Arrow Lake NPU (`2.5B–2.7B cells/sec`).
4. **Output Spreadsheet -> Typed Object Graph -> Visualization** — strict architectural separation so inputs (JSON / XML / Excel `.xlsx` / CSV / Light AI Prompts), compute engines (Python OpenVINO NPU, Python NumPy, C# `.NET 10` SIMD, Browser JS), object projections, and visuals are **100% interchangeable**.

---

## 2. How We Gauge Success (Verification vs. Validation)

| Level | Question Answered | Concrete Evidence Gate |
| :--- | :--- | :--- |
| **Form (Engineering)** | Did every artifact conform to schema, syntax, and build rules? | `dotnet build -c Release` with `TreatWarningsAsErrors=true`; valid JSON/XML/XLSX/SLAB0001 files; zero JS console errors. |
| **Setup (Interchangeability & Parity)** | Can stages actually swap without drift or hidden fallbacks? | 4-way cross-engine parity test (`Python NumPy` = `C# .NET 10` = `JS Node/Browser` bit-exact integers, and live `Intel Arrow Lake NPU` bounded match); `.slab` binary round-trip across Python <-> C#; `:18097` JEPA untouched. |
| **Substance (Human Understanding)** | Does a cold LinkedIn/GitHub visitor grasp what an NPU is good for in <= 30s and apply it to their own problem? | Interactive browser stamp works zero-install on 65,536 rows; `INT4` vs `INT8` vs `FP64` error audit is visible inline; Light Prompts convert a real domain problem into a runnable spec; browser visual QA on desktop & mobile passes 3-mode cognitive check (2 PM Architect / 3 AM Triage / 3-Week Cold Return). |

---

## 3. Segments, Impact, Outcomes & Dependencies

| Segment | Tasks | Why It Matters | Impact (1-10) | Primary Outcome |
| :--- | :--- | :--- | :---: | :--- |
| **S1 · Framing & Contracts** | `T01` | Locks exact math (`round_half_away`), feature order, binary `.slab`, JSON/XML/XLSX schemas so parallel engines never drift. | 10 | `docs/SPEC-SLAB-FORMAT.md`, `schemas/*.json`, `examples/*.json,*.xml` |
| **S2 · Python & Live NPU** | `T02`, `T05` | Rapid reference prototype + live Intel Core Ultra 9 285K Arrow Lake NPU INT4/INT8 execution & SHA-256 hardware receipts. | 10 | `python/slabmath/*`, `benchmarks/arrow-lake-npu-receipt.v1.json` |
| **S3 · C# .NET 10 Core & CLI** | `T03` | Production-grade zero-dependency `.NET 10` library & CLI with SIMD INT4/INT8, native OpenXML `.xlsx`, JSON, XML, `.slab`. | 9 | `dotnet/SlabMath.sln`, `SlabMath.Core`, `SlabMath.Cli`, `SlabMath.Tests` |
| **S4 · GitHub Pages Interactive** | `T04`, `T07` | Zero-install LinkedIn/GitHub entry point: rotating stamp press, 5-stage pipeline inspector, Object Graph -> SVG visuals, Light Prompts kit. | 10 | `docs/index.html`, `docs/styles.css`, `docs/js/*` |
| **S5 · Cross-Engine Parity & QA** | `T06`, `T08` | Mechanical 4-way parity proof + headless Firefox visual QA + degraded-mode & 3-mode cognitive validation. | 10 | `tests/test_cross_engine_parity.py`, `benchmarks/parity-receipt.v1.json`, QA audit |
| **S6 · Release & Launch Kit** | `T09` | GitHub Pages + CI workflows, cold-start README, Agent Prompt Cookbook, LinkedIn launch summary, final CP-SAT replan retro. | 9 | `README.md`, `.github/workflows/*`, `docs/PROMPTS.md`, CP-SAT Rev 2+ |

---

## 4. CP-SAT Revision 1 Schedule (Initial Baseline)

Solved by `planning/schedule_cpsat.py` (OR-Tools CP-SAT `9.15.6755`, `max_parallel = 3` lanes):
- **Status:** `OPTIMAL`
- **Makespan:** `54m` vs. `98m` serial (**1.81x parallel speedup**)
- **Critical Path:** `T01 -> T02 -> T04 -> T05 -> T06 -> T07 -> T08 -> T09`

```text
ID   Lane         Start-End  CP  | 0         10        20        30        40        50  
----------------------------------------------------------------------------------------
T01  architect      0-8  m   *   | ########                                                Freeze StampSpec, .slab binary, and ResultGraph v1 schemas + 3 presets
T02  python_npu     8-22 m   *   |         ##############                                  Implement Python stamper, INT4/INT8/FP64 engines, OpenVINO NPU runner & CLI
T03  dotnet_core    8-24 m       |         ================                                Implement C# .NET 10 SlabMath.Core, SIMD engine, zero-dep XLSX/JSON/XML IO & CLI
T04  web_surface    8-26 m   *   |         ##################                              Build GitHub Pages interactive Spreadsheet-Stamp-Slab-ObjectGraph-Visual app
T05  python_npu    22-28 m   *   |                       ######                            Capture live Arrow Lake NPU vs CPU vs INT4/INT8 benchmark receipts (SHA-256)
T06  qa_verify     26-36 m   *   |                           ##########                    Run 4-way cross-engine parity & interchangeability suite (Python, NPU, C#, JS)
T07  web_surface   28-36 m   *   |                             ########                    Wire live NPU receipts, Light Prompts kit, XLSX export & degraded-mode honesty in Pages
T08  qa_verify     36-46 m   *   |                                     ##########          Visual browser QA, cold-visitor cognitive walkthrough & solo validation audit
T09  architect     46-54 m   *   |                                               ########  Author README, GitHub Actions (Pages + CI), LinkedIn launch kit & final CP-SAT retro
```

---

## 5. Planned CP-SAT Replan Checkpoints

We will NOT blindly charge forward on Rev 1 estimates. We will re-run `planning/schedule_cpsat.py` after Wave 2 completes (`Rev 2`) and after Parity + QA (`Rev 3`) with:
- Actual measured task durations (`actual_min`)
- Newly discovered technical constraints (e.g., OpenVINO NPU INT4 shape alignment, cross-language tie-break fixes, browser responsiveness on 65,536 rows, or UX layout fixes discovered during visual QA)
- Recorded delta & replanning rationale appended below (never overwriting Rev 1 history, per `design-methodology` `I4`).

---

## 6. Immutable CP-SAT Replan Ledger (Learning-Driven Revisions)

### Revision 2 — Wave 2 Supervision & Live Hardware Calibration (`planning/schedule_rev2.json`)
- **Status:** `OPTIMAL` · **Makespan:** `49m` vs `78m` serial (`1.59x` speedup)
- **What we learned & why we replanned instead of charging forward:**
  1. **Monolithic Web Subagent Stall (`T04 -> T04a + T04b`):** Direct `transcript.jsonl` inspection caught `T04` spending >3m planning all 6 web files at once without writing disk output. Killing and re-slicing into `T04a` (JS engine + presets) and `T04b` (HTML/CSS/SVG/UI) cut Wave 2 wall time cleanly.
  2. **Arithmetic Truth Check (`T05b` inserted):** Both C# and Python engines independently caught that `examples/saas-pricing.json` initially had `4*4*8*8*4*4*2 = 32,768` combinations rather than `65,536`. Updating `team_size` from `4` to `8` steps (`4..18` by 2) brought `saas-pricing` to **exact `65,536`**.
  3. **Constraint Knife-Edge Calibration (`T05b`):** Live execution on `cloud-fleet-cost.json` revealed an artificial near-zero cost (`+0.05`) sitting right on `constraint.min = 0.0`, where INT8's tiny `0.125%` quantization step flipped feasibility (`0/10` feasible top-10 despite `0.99996` Spearman). Fixing unrealistic negative cost bias (`4.0 -> 18.0`) raised INT8 feasible top-10 match to **`10/10`**, and we documented the two-stage INT4/INT8-screen -> FP64-verify rule for razor-thin constraints.
  4. **IEEE-754 Summation Order Parity (`T05b`):** Cross-engine FP64 testing caught 6 exact `72.0` rows flipping across `72.000000000000014` (`+1.4e-14`) between OpenBLAS FMA and left-to-right loops. Specifying inclusive boundary tolerance `eps = 1e-9` across `SPEC-SLAB-FORMAT.md`, Python, C#, and JS brought **9/9 4-way cross-engine parity checks to PASS (`0.0e+00` quantized diff)**.

### Revision 3 — Visual Firefox QA Remediation & Final Actuals (`planning/schedule_rev3.json`)
- **Status:** `OPTIMAL` · **Makespan:** `44m` vs `73m` serial (`1.66x` speedup) · **Actual Wall Time:** `~38m`
- **What we learned in `T08` (Pixel-Level Visual QA) & why `T08b` was inserted:**
  1. Static `node --check` and unit tests passed 100%, yet real headless Firefox renders immediately exposed **5 defects**: 7-wheel header truncation/orphan row wrap, dark-mode initial FOUC on buttons/nav links, deep-link `?preset=` active pill mismatch, top-table KPI score hidden behind horizontal scroll, and copyable local CLI flag drift (`--out`/`--xlsx` vs actual `--input`/`--out-json`/`--out-xlsx`).
  2. Inserting `T08b` (4m), fixing all 5 defects, executing both CLI commands verbatim, and re-capturing light + dark hero and table views verified every fix cleanly.

```text
ID   Lane         Start-End  CP  | 0         10        20        30        40  
------------------------------------------------------------------------------
T01  architect      0-7  m   *   | ########                                      Freeze StampSpec, .slab binary, and ResultGraph v1 schemas + 3 presets
T02  python_npu     7-20 m   *   |       ##############                          Implement Python stamper, INT4/INT8/FP64 engines, OpenVINO NPU runner & CLI
T03  dotnet_core    7-19 m       |       ==============                          Implement C# .NET 10 SlabMath.Core, SIMD engine, zero-dep XLSX/JSON/XML IO & CLI
T04a web_engine     7-14 m       |       ========                                Build JS slab-engine.js + presets.js (re-sliced after T04 stall)
T04b web_surface    7-15 m       |       ==========                              Build GitHub Pages HTML, CSS, SVG charts & XSS-safe app.js (re-sliced)
T05  python_npu    20-22 m   *   |                     ##                        Capture live Arrow Lake NPU vs CPU vs INT4/INT8 benchmark receipts (SHA-256)
T05b architect     22-27 m   *   |                       ######                  Fix saas-pricing 32K->65K, cloud-cost cliff, IEEE-754 eps=1e-9 & re-receipt NPU
T06  qa_verify     27-31 m   *   |                           ######              Run 4-way cross-engine parity & interchangeability suite (Python, NPU, C#, JS)
T07  web_surface   27-29 m       |                           ====                Wire live NPU receipts, Light Prompts kit, XLSX export & degraded-mode honesty in Pages
T08  qa_verify     31-36 m   *   |                               ######          Visual browser QA, cold-visitor cognitive walkthrough & solo validation audit
T08b web_surface   36-40 m   *   |                                     ####      Fix 5 visual/CLI defects found in Firefox QA & re-verify screenshots
T09  architect     40-44 m   *   |                                         ####  Author README, GitHub Actions (Pages + CI), LinkedIn launch kit & final CP-SAT retro
```
