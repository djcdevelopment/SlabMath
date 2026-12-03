# SlabMath

**Your laptop's NPU sits at 0% all day. Think of it as a spreadsheet printing press.**

[![CI](https://github.com/djcdevelopment/SlabMath/actions/workflows/ci.yml/badge.svg)](https://github.com/djcdevelopment/SlabMath/actions/workflows/ci.yml)
[![Pages](https://github.com/djcdevelopment/SlabMath/actions/workflows/pages.yml/badge.svg)](https://github.com/djcdevelopment/SlabMath/actions/workflows/pages.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![Spec: v1](https://img.shields.io/badge/Wire%20Contract-StampSpec%20%7C%20SLAB0001%20%7C%20ResultGraph%20v1-087db8)](docs/SPEC-SLAB-FORMAT.md)

**Live Interactive Landing Page:** **[https://djcdevelopment.github.io/SlabMath/](https://djcdevelopment.github.io/SlabMath/)** (or run locally with `python3 -m http.server 8080 --directory docs`).

---

## Why SlabMath Exists

Modern laptops and desktops ship dedicated low-power matrix silicon — Intel AI Boost NPUs, AMD Ryzen AI NPUs, Qualcomm Hexagon, Apple Neural Engines — that sit completely idle while we wait on slow Excel Data Tables or Python `for`-loops.

Most NPU demos jump straight into chatbots, embeddings, or ML jargon. **SlabMath starts with a mental model every engineer, analyst, and operator already understands:**

1. **A Spreadsheet** with columns: dropdown categories (`Plan Tier`, `Region`), date ranges (`Launch Month`), and numeric value ranges (`Seat Price`, `Discount %`, `Team Size`).
2. **A Rotating Library Date Stamp ("Printing Press"):** Spin those columns like the wheels on an old rubber date stamp to stamp out **65,536 concrete spreadsheet rows** packed into a compact **INT4** (4-bit, `16×` smaller) or **INT8** (8-bit, `8×` smaller) **Slab**.
3. **Spreadsheet × Spreadsheet = Output Spreadsheet:** Multiply your Stamped Scenarios (`A_slab [65,536 × K]`) by your Scoring Rules / What-If Lenses (`B_slab [K × M]`) in **one single matrix multiply** (`C_slab [65,536 × M]`).
4. **Output Spreadsheet → Typed Object Graph → Visualization:** Never wire raw matrix cells straight into UI charts. Project `C_slab` into a language-neutral **Object Graph (`ResultGraph v1`)** first — then render charts, tables, or export to **Excel `.xlsx`**, **JSON**, **XML**, or **CSV**.

---

## The 5 Interchangeable Stages

Every stage speaks an open, deterministic wire contract ([`docs/SPEC-SLAB-FORMAT.md`](docs/SPEC-SLAB-FORMAT.md)). Swap **JSON, XML, Excel `.xlsx`, CSV, Python, Intel OpenVINO NPU, C# `.NET 10`, Browser JS, or Rust** at any boundary without rewriting the rest of the pipeline:

```text
Stage 1: StampSpec v1          (JSON | XML | Excel .xlsx | CSV | Light AI Prompt)
    │
    ▼
Stage 2: SlabStamper           (Deterministic odometer + Round-Half-Away INT4/INT8 -> SLAB0001 binary)
    │
    ▼
Stage 3: ComputeBackend        (A_slab × B_slab = C_slab: OpenVINO NPU | C# .NET 10 SIMD | Browser JS | NumPy)
    │
    ▼
Stage 4: ResultGraph v1        (Typed Object Graph: Top Scenarios, Pareto, Sensitivities, Heatmap, Quant Audit)
    │
    ▼
Stage 5: Render-Only Surface   (GitHub Pages Interactive App | 4-Sheet Excel .xlsx | JSON | XML | CSV)
```

---

## Verified Live Hardware Benchmarks (No Hype, Full Receipts)

Measured on **Intel Core Ultra 9 285K** (`Intel(R) AI Boost` Arrow Lake NPU, OpenVINO `2026.4.0`, `.NET 10.0.401`, Node `v24.21.0`) with the co-resident NPU JEPA daemon (`:18097`) online and **`0.0 MiB` discrete GPU VRAM** touched. Full SHA-256 receipts live in [`benchmarks/arrow-lake-npu-receipt.v1.json`](benchmarks/arrow-lake-npu-receipt.v1.json) and [`benchmarks/parity-receipt.v1.json`](benchmarks/parity-receipt.v1.json).

### 1. Real Workload: `saas-pricing.json` (`65,536` scenarios × `23` features × `8` lenses = `524,288` cells)

| Engine & Silicon | Precision | Compute Time | Throughput | Slab Size vs FP64 | nMAE vs FP64 | Top-10 Feasible Match |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: |
| **Intel Arrow Lake NPU** (OpenVINO) | `INT4` | **`0.88 ms`** | `598M cells/s` | `16.0×` smaller | `3.71%` | `2 / 10` (coarse screen) |
| **Intel Arrow Lake NPU** (OpenVINO) | `INT8` | **`0.90–1.00 ms`** | `526–582M cells/s` | `8.0×` smaller | **`0.18%`** | **`10 / 10` (Spearman 0.9998)** |
| **C# `.NET 10` AVX2-VPMADDWD** (24 threads) | `INT8` | **`0.93 ms`** | `563M cells/s` | `8.0×` smaller | `0.18%` | **`10 / 10` (Spearman 0.9997)** |
| **Python NumPy** (24-core CPU) | `FP64` | `3.00 ms` | `175M cells/s` | `1.0×` baseline | `0.00%` | `10 / 10` (oracle) |
| **Browser JS** (zero install, single thread) | `INT8` | `7–13 ms` | `40–75M cells/s` | `8.0×` smaller | `0.18%` | **`10 / 10`** |

### 2. Full Matrix Envelope (`65,536` scenarios × `32` features × `64` lenses = `4,194,304` cells)

| Backend | Precision | Steady-State Compute | Throughput | Notes |
| :--- | :---: | :---: | :---: | :--- |
| **Intel Arrow Lake NPU** (OpenVINO pinned) | `INT8` | **`1.55 ms`** | **`2.71B cells/s`** | ~5–10 W NPU, 0 CPU cores, 0 MiB GPU VRAM |
| **Intel Arrow Lake NPU** (OpenVINO dynamic) | `INT8` | **`1.68 ms`** | **`2.50B cells/s`** | Swap *both* spreadsheets with zero recompile |
| **Intel Arrow Lake NPU** (OpenVINO packed) | `INT4` | **`1.71 ms`** | **`2.45B cells/s`** | Exact `0.0` integer error vs NumPy INT4 |
| **NumPy OpenBLAS** (24-core 285K CPU) | `FP32` | `3.00 ms` | `1.40B cells/s` | 24-core desktop CPU baseline |
| **Pure Python Nested Loop** (extrapolated from 512 rows) | `FP64` | `~2,014 ms` | `2.08M cells/s` | `1,175×–1,300×` slower than NPU slab |

> **Honest Quantization Lesson:** `INT4` (`16×` compression) is awesome for ultra-fast coarse screening (eliminating 90% of bad plans in `<1 ms`), but its 15 discrete integer levels (`-7..+7`) can shift rankings near tight margins (`2/10` top-10 match on `saas-pricing`). Stepping up to **`INT8`** (`8×` compression) achieves **`0.12–0.18%` error and `10/10` exact top-10 winners** in ~`1.0 ms` on NPU. For razor-thin constraint boundaries, shortlist with INT4/INT8 and verify finalists in exact FP64.

---

## Quickstarts (Pick Any Stage or Language)

### Option 1 — Zero-Install Interactive Web App (Browser / GitHub Pages)
```bash
python3 -m http.server 8080 --directory docs
# Open http://127.0.0.1:8080/
```
Spin the rotating stamp drums, toggle `INT4` / `INT8` / `FP64`, inspect live signed integer slab tiles, inspect the **Typed Object Graph** in JSON/XML/CSV, download a 4-sheet **Excel `.xlsx`** workbook, or paste an AI-generated spec from your own problem.

### Option 2 — Production C# `.NET 10` CLI (Zero External NuGet Packages)
```bash
dotnet build dotnet/SlabMath.sln -c Release
dotnet run --project dotnet/tests/SlabMath.Tests -c Release

# Stamp 65,536 rows, compute with native AVX2/SIMD, export Object Graph + 4-sheet Excel workbook
dotnet run --project dotnet/src/SlabMath.Cli -c Release -- run \
  --input examples/saas-pricing.json \
  --precision int8 \
  --out-json result-graph.json \
  --out-xlsx result-workbook.xlsx

# Prove interchangeability: convert JSON -> XLSX -> XML, or stamp/compute .slab binaries
dotnet run --project dotnet/src/SlabMath.Cli -c Release -- convert --input examples/saas-pricing.json --out saas.xlsx
dotnet run --project dotnet/src/SlabMath.Cli -c Release -- bench --input examples/saas-pricing.json
```

### Option 3 — Python Prototype + Live Intel OpenVINO NPU
```bash
# NumPy CPU (works anywhere)
PYTHONPATH=python python3 -m slabmath run \
  --input examples/saas-pricing.json \
  --backend numpy \
  --precision int8 \
  --out-json result-graph.json \
  --out-xlsx result-workbook.xlsx

# Native Intel Arrow Lake / Meteor Lake / Lunar Lake NPU (requires openvino)
PYTHONPATH=python python3 -m slabmath run \
  --input examples/saas-pricing.json \
  --backend openvino-npu \
  --precision int8 \
  --out-json result-graph.json \
  --out-xlsx result-workbook.xlsx
```

### Option 4 — Verify 4-Way Cross-Engine Parity Yourself
```bash
PYTHONPATH=python python3 tests/test_cross_engine_parity.py
```
Verifies bit-identical `.slab` (`SLAB0001`) handoff across Python ↔ C# `.NET 10`, `0.0e+00` numerical diff across Python ↔ C# ↔ JS on all quantized presets, JSON ↔ XML ↔ `.xlsx` round-trips, and live Intel Arrow Lake NPU parity when OpenVINO NPU is present.

---

## Bring Your Own Problem (Light Prompts for Your AI Agent)

Open [`docs/PROMPTS.md`](docs/PROMPTS.md) (or the **Prompt Your Agent** section on the interactive page) for 3 copy-paste prompts that work in ChatGPT, Claude, Gemini, or Copilot with zero plugins or API keys — paste your rough planning problem, copy the agent's JSON/XML/CSV output, and drop it straight into the browser or CLI.

---

## Where SlabMath Shines — and Where It Intentionally Stops

- **Shines:** Combinatorial what-if grids (`10k–262k` rows) over dropdowns, schedules, prices, discounts, and capacity tiers; linear scoring lenses plus deterministic derived basis terms (`product`, `scaled_diff`, `net_revenue`, `step_gt`, `step_lt`, `ratio`); fast Pareto frontier and driver sensitivity discovery at tiny wattage.
- **Intentionally stops:** Stateful multi-step simulations where row `t` depends sequentially on row `t-1`; circular spreadsheet formulas; exact global MILP/CP-SAT optimization over continuous variables; cent-exact accounting ledgers (use INT4/INT8 to shortlist, then verify finalists in FP64).

---

## Architecture, Planning & CP-SAT Replan History

- Wire & Math Spec: [`docs/SPEC-SLAB-FORMAT.md`](docs/SPEC-SLAB-FORMAT.md)
- JSON Schemas: [`schemas/stamp-spec.v1.schema.json`](schemas/stamp-spec.v1.schema.json), [`schemas/result-graph.v1.schema.json`](schemas/result-graph.v1.schema.json)
- CP-SAT Scheduler & Multi-Revision Plan (`Rev 1 -> Rev 2 -> Rev 3`): [`planning/PLAN.md`](planning/PLAN.md), [`planning/schedule_cpsat.py`](planning/schedule_cpsat.py)
- Verification & Validation Receipts: [`benchmarks/arrow-lake-npu-receipt.v1.json`](benchmarks/arrow-lake-npu-receipt.v1.json), [`benchmarks/parity-receipt.v1.json`](benchmarks/parity-receipt.v1.json), [`benchmarks/qa-validation-receipt.v1.json`](benchmarks/qa-validation-receipt.v1.json)
