# SlabMath Light Prompts Kit (Bring Your Own Problem)

No API keys, no plugins, no accounts. Copy any prompt below into **ChatGPT, Claude, Gemini, or Copilot**, describe your real spreadsheet or planning decision in plain English, and drop the returned JSON, XML, or CSV directly into the **SlabMath GitHub Pages app** (`docs/index.html`) or local CLI.

---

## Prompt 1 · Business, Pricing & Launch Planning

```text
Convert my planning problem below into a valid SlabMath JSON file (schemaVersion: "slabmath.stamp-spec.v1") so I can test up to 65,536 combinations instantly.

Rules for the JSON output:
- Return ONLY raw JSON (no markdown commentary).
- Include 4 to 7 "wheels" (kinds: "category" with options[{value,label,numeric}], "date_range" with start/step/count, or "value_range" with min/max/steps/unit). Aim for a product of wheel counts between 4,096 and 65,536.
- Optional "derivedFeatures" using ops: "product", "scaled_diff", "net_revenue", "step_gt", "step_lt", "ratio".
- Include 4 to 8 "rules" (scoring lenses like Base Profit, Stress Profit, Risk, Burn) with "id", "label", "unit", "goal" ("maximize"|"minimize"), "bias", optional "constraint": {"min": null, "max": null}, and "weights" keyed by wheel id, "wheel_id=option_value", "date_wheel__peak", or derived feature id.
- Set "primaryObjectives": [rule_id_1, rule_id_2] and "precision": "int8".

My problem:
[PASTE YOUR SCENARIO, BUDGET LIMITS, AND DECISION VARIABLES HERE]
```

---

## Prompt 2 · Engineering, Cloud & AI Fleet Capacity Sizing

```text
Create a SlabMath StampSpec v1 JSON (schemaVersion: "slabmath.stamp-spec.v1") to sweep architectural combinations for the engineering system below.

Requirements:
- Output ONLY valid JSON.
- Model discrete choices (hardware tier, region, cache/quant mode, redundancy) as "category" wheels; rollout schedule as a "date_range" wheel; utilization, concurrency, replication, or batch sizes as "value_range" wheels.
- Include realistic hard limits using rule "constraint": {"min": ..., "max": ...} (e.g., max budget, max p95 risk, max power draw).
- Include at least 5 rules covering Cost, Latency/Risk, Throughput, Power, and Resilience, with "primaryObjectives" set to the top two competing trade-offs.

System to size:
[DESCRIBE YOUR WORKLOAD, CANDIDATE HARDWARE/CLOUD OPTIONS, AND SLA LIMITS]
```

---

## Prompt 3 · Convert an Existing Excel / CSV Table into JSON or XML

```text
I have a spreadsheet with input columns (dropdowns, date ranges, and numeric assumptions) and KPI formulas. Translate it into a SlabMath StampSpec v1 JSON (or <StampSpec schemaVersion="slabmath.stamp-spec.v1"> XML if I ask for XML).

Mapping rules:
- Each dropdown column -> wheel kind "category" with options[{value,label,numeric}]
- Each date column -> wheel kind "date_range" (step: "month" | "quarter" | "week")
- Each numeric slider/assumption -> wheel kind "value_range" (min, max, steps, unit)
- Multiplicative terms like price*(1-discount/100)*volume -> derivedFeatures op "net_revenue" or "scaled_diff"
- Each KPI column or stress scenario -> an entry in "rules" with linear weights + bias + optional min/max constraint.

Output ONLY the valid JSON/XML. Here are my columns and KPIs:
[PASTE YOUR COLUMN HEADERS, RANGES, AND FORMULAS HERE]
```

---

## Bonus · Minimal CSV Template (Paste Directly into Import Studio)

```csv
id,label,kind,spec,unit,weight_profit,weight_risk
region,Region,category,na=1|eu=2|apac=3,,18,6
quarter,Launch Quarter,date_range,2027-Q1|quarter|8,,4,1.5
price,Unit Price,value_range,25|125|8,$,1.4,0.18
discount,Discount,value_range,0|30|4,%,-1.1,0.25
team,Team Size,value_range,2|14|4,people,-8,-0.5
```
