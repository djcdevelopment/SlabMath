/* SlabMath built-in presets & copyable Light Prompts for users' own AI agents. */
(function (root, factory) {
  const api = factory();
  if (typeof module !== "undefined" && module.exports) {
    module.exports = api;
  }
  if (typeof root !== "undefined") {
    root.SLAB_PRESETS = api;
  }
})(typeof globalThis !== "undefined" ? globalThis : this, function () {
  "use strict";

  const PRESETS = [
    {
      schemaVersion: "slabmath.stamp-spec.v1",
      id: "saas-pricing-launch",
      title: "SaaS Pricing & Launch Planner",
      description:
        "Stamp 65,536 combinations of plan tier, region, launch month, seat price, discount, team size, and billing cycle against 8 financial and risk scoring lenses.",
      precision: "int8",
      maxPermutations: 65536,
      primaryObjectives: ["net_profit_base", "execution_risk"],
      wheels: [
        {
          id: "tier",
          label: "Plan Tier",
          kind: "category",
          options: [
            { value: "starter", label: "Starter", numeric: 1.0 },
            { value: "growth", label: "Growth", numeric: 2.0 },
            { value: "business", label: "Business", numeric: 3.0 },
            { value: "enterprise", label: "Enterprise", numeric: 4.0 }
          ]
        },
        {
          id: "region",
          label: "Launch Region",
          kind: "category",
          options: [
            { value: "na", label: "North America", numeric: 1.0 },
            { value: "eu", label: "Europe (GDPR)", numeric: 2.0 },
            { value: "apac", label: "APAC", numeric: 3.0 },
            { value: "global", label: "Global Simultaneous", numeric: 4.0 }
          ]
        },
        {
          id: "launch_month",
          label: "Launch Month",
          kind: "date_range",
          start: "2027-05",
          step: "month",
          count: 8
        },
        {
          id: "price_usd",
          label: "Seat Price ($/mo)",
          kind: "value_range",
          min: 24,
          max: 164,
          steps: 8,
          unit: "$"
        },
        {
          id: "discount_pct",
          label: "Launch Discount (%)",
          kind: "value_range",
          min: 0,
          max: 30,
          steps: 4,
          unit: "%"
        },
        {
          id: "team_size",
          label: "Go-To-Market Team",
          kind: "value_range",
          min: 4,
          max: 18,
          steps: 8,
          unit: "people"
        },
        {
          id: "billing",
          label: "Billing Cadence",
          kind: "category",
          options: [
            { value: "monthly", label: "Monthly", numeric: 1.0 },
            { value: "annual", label: "Annual Prepay", numeric: 2.0 }
          ]
        }
      ],
      derivedFeatures: [
        { id: "realized_price", label: "Net Realized Price ($)", op: "scaled_diff", args: ["price_usd", "discount_pct"] },
        { id: "gtm_revenue_lift", label: "GTM Revenue Lift", op: "net_revenue", args: ["price_usd", "discount_pct", "team_size"] },
        { id: "high_price_flag", label: "Premium Price (> $100)", op: "step_gt", args: ["price_usd"], threshold: 100 },
        { id: "deep_discount_flag", label: "Deep Discount (> 20%)", op: "step_gt", args: ["discount_pct"], threshold: 20 }
      ],
      rules: [
        {
          id: "net_profit_base",
          label: "Net Profit (Base Case)",
          unit: "$k",
          goal: "maximize",
          bias: 40.0,
          weights: {
            realized_price: 1.85, gtm_revenue_lift: 0.24, team_size: -14.5,
            "tier=starter": -35.0, "tier=growth": 42.0, "tier=business": 96.0, "tier=enterprise": 148.0,
            "region=na": 45.0, "region=eu": 24.0, "region=apac": 18.0, "region=global": 82.0,
            launch_month__peak: 38.0, "billing=annual": 52.0, high_price_flag: -22.0, deep_discount_flag: -44.0
          }
        },
        {
          id: "net_profit_recession",
          label: "Net Profit (Downturn Stress)",
          unit: "$k",
          goal: "maximize",
          bias: 10.0,
          weights: {
            realized_price: 1.1, gtm_revenue_lift: 0.14, team_size: -18.0,
            "tier=starter": 15.0, "tier=growth": 36.0, "tier=business": 48.0, "tier=enterprise": 22.0,
            "region=na": 25.0, "region=eu": 10.0, "region=apac": 12.0, "region=global": -18.0,
            launch_month__peak: 22.0, "billing=annual": 68.0, high_price_flag: -75.0, deep_discount_flag: -15.0
          },
          constraint: { min: 0.0, max: null }
        },
        {
          id: "execution_risk",
          label: "Execution & Churn Risk",
          unit: "pts",
          goal: "minimize",
          bias: 12.0,
          weights: {
            "tier=starter": 4.0, "tier=growth": 9.0, "tier=business": 16.0, "tier=enterprise": 28.0,
            "region=na": 5.0, "region=eu": 15.0, "region=apac": 18.0, "region=global": 34.0,
            launch_month: -0.8, launch_month__peak: 6.0, price_usd: 0.12, discount_pct: 0.35,
            team_size: -0.9, "billing=monthly": 11.0, high_price_flag: 14.0, deep_discount_flag: 10.0
          },
          constraint: { min: null, max: 68.0 }
        },
        {
          id: "cash_burn",
          label: "6-Month Cash Burn",
          unit: "$k",
          goal: "minimize",
          bias: 55.0,
          weights: {
            team_size: 21.0, "tier=enterprise": 65.0, "tier=business": 30.0,
            "region=eu": 28.0, "region=apac": 35.0, "region=global": 95.0,
            "billing=annual": -48.0, discount_pct: 1.2
          },
          constraint: { min: null, max: 420.0 }
        },
        {
          id: "gross_margin_pts",
          label: "Margin Health Score",
          unit: "pts",
          goal: "maximize",
          bias: 48.0,
          weights: {
            realized_price: 0.34, discount_pct: -0.95, "tier=enterprise": 10.0,
            "tier=business": 8.0, "tier=starter": -6.0, "billing=annual": 9.0, deep_discount_flag: -14.0
          }
        },
        {
          id: "adoption_velocity",
          label: "Adoption Velocity",
          unit: "pts",
          goal: "maximize",
          bias: 50.0,
          weights: {
            price_usd: -0.32, discount_pct: 0.85, team_size: 2.4, "tier=starter": 18.0,
            "tier=growth": 14.0, "tier=enterprise": -16.0, "region=global": 22.0,
            "region=na": 12.0, launch_month__peak: 15.0, "billing=monthly": 10.0
          }
        },
        {
          id: "payback_score",
          label: "Capital Efficiency",
          unit: "pts",
          goal: "maximize",
          bias: 35.0,
          weights: {
            realized_price: 0.42, team_size: -1.8, "billing=annual": 26.0,
            "region=global": -14.0, "tier=growth": 12.0, "tier=business": 16.0
          }
        },
        {
          id: "upside_expansion",
          label: "Year-2 Expansion Upside",
          unit: "$k",
          goal: "maximize",
          bias: 25.0,
          weights: {
            gtm_revenue_lift: 0.32, "tier=enterprise": 190.0, "tier=business": 110.0,
            "tier=growth": 50.0, "region=global": 95.0, "region=na": 48.0,
            "billing=annual": 35.0, launch_month__peak: 25.0
          }
        }
      ]
    },
    {
      schemaVersion: "slabmath.stamp-spec.v1",
      id: "cloud-fleet-cost",
      title: "AI Inference Fleet & Silicon Sizer",
      description:
        "Evaluate 65,536 deployment topologies across local NPU, edge GPU, cloud GPU, quantization mode, regions, quarters, utilization, concurrency, and spot mix.",
      precision: "int8",
      maxPermutations: 65536,
      primaryObjectives: ["monthly_cost_k", "sla_latency_risk"],
      wheels: [
        {
          id: "silicon",
          label: "Compute Tier",
          kind: "category",
          options: [
            { value: "local_npu", label: "Local Client NPU", numeric: 1.0 },
            { value: "edge_gpu", label: "Workstation GPU", numeric: 2.0 },
            { value: "cloud_l40s", label: "Cloud Mid-GPU", numeric: 3.0 },
            { value: "cloud_h200", label: "Cloud Flagship GPU", numeric: 4.0 }
          ]
        },
        {
          id: "quant",
          label: "Precision Slab",
          kind: "category",
          options: [
            { value: "int4", label: "INT4 Packed", numeric: 4.0 },
            { value: "int8", label: "INT8 Quantized", numeric: 8.0 },
            { value: "fp16", label: "FP16 Half", numeric: 16.0 },
            { value: "fp32", label: "FP32 Full", numeric: 32.0 }
          ]
        },
        {
          id: "region",
          label: "Hosting Region",
          kind: "category",
          options: [
            { value: "onprem", label: "On-Prem / Desk", numeric: 1.0 },
            { value: "us_east", label: "US-East", numeric: 2.0 },
            { value: "eu_central", label: "EU-Central", numeric: 3.0 },
            { value: "multi_geo", label: "Multi-Region Active", numeric: 4.0 }
          ]
        },
        { id: "quarter", label: "Rollout Quarter", kind: "date_range", start: "2027-Q1", step: "quarter", count: 8 },
        { id: "utilization_pct", label: "Target Utilization (%)", kind: "value_range", min: 25, max: 95, steps: 8, unit: "%" },
        { id: "concurrency", label: "Parallel Workers", kind: "value_range", min: 4, max: 32, steps: 4, unit: "lanes" },
        { id: "spot_pct", label: "Spot / Off-Peak Mix (%)", kind: "value_range", min: 0, max: 75, steps: 4, unit: "%" }
      ],
      derivedFeatures: [
        { id: "effective_load", label: "Effective Load Index", op: "product", args: ["utilization_pct", "concurrency"] },
        { id: "spot_adjusted_load", label: "On-Demand Load", op: "scaled_diff", args: ["concurrency", "spot_pct"] },
        { id: "over_util_flag", label: "Hot Queue (> 80% Util)", op: "step_gt", args: ["utilization_pct"], threshold: 80 }
      ],
      rules: [
        {
          id: "monthly_cost_k",
          label: "Monthly Spend ($k)",
          unit: "$k",
          goal: "minimize",
          bias: 18.0,
          weights: {
            "silicon=local_npu": 1.2, "silicon=edge_gpu": 6.5, "silicon=cloud_l40s": 24.0, "silicon=cloud_h200": 62.0,
            "quant=int4": -8.0, "quant=int8": -4.5, "quant=fp16": 6.0, "quant=fp32": 18.0,
            "region=onprem": -6.0, "region=eu_central": 5.0, "region=multi_geo": 19.0,
            spot_adjusted_load: 1.35, quarter: -0.6
          },
          constraint: { min: 2.0, max: 110.0 }
        },
        {
          id: "sla_latency_risk",
          label: "p95 Tail Latency Risk",
          unit: "pts",
          goal: "minimize",
          bias: 15.0,
          weights: {
            "silicon=local_npu": 10.0, "silicon=edge_gpu": 8.0, "silicon=cloud_l40s": 14.0, "silicon=cloud_h200": 4.0,
            "quant=int4": -9.0, "quant=int8": -6.0, "quant=fp32": 16.0,
            utilization_pct: 0.48, spot_pct: 0.34, over_util_flag: 22.0, "region=multi_geo": -10.0, quarter__peak: 7.0
          },
          constraint: { min: null, max: 72.0 }
        },
        {
          id: "throughput_score",
          label: "Batch Throughput Index",
          unit: "pts",
          goal: "maximize",
          bias: 20.0,
          weights: {
            effective_load: 0.045, "quant=int4": 34.0, "quant=int8": 26.0, "quant=fp16": 10.0, "quant=fp32": -12.0,
            "silicon=local_npu": 14.0, "silicon=edge_gpu": 22.0, "silicon=cloud_h200": 45.0
          }
        },
        {
          id: "power_watts_idx",
          label: "Energy & Carbon Draw",
          unit: "kWh",
          goal: "minimize",
          bias: 25.0,
          weights: {
            "silicon=local_npu": 8.0, "silicon=edge_gpu": 95.0, "silicon=cloud_l40s": 210.0, "silicon=cloud_h200": 480.0,
            "quant=int4": -45.0, "quant=int8": -25.0, "quant=fp32": 90.0, concurrency: 6.5
          }
        },
        {
          id: "privacy_sovereignty",
          label: "Data Sovereignty Score",
          unit: "pts",
          goal: "maximize",
          bias: 30.0,
          weights: {
            "silicon=local_npu": 45.0, "silicon=edge_gpu": 35.0, "silicon=cloud_l40s": 5.0, "silicon=cloud_h200": 0.0,
            "region=onprem": 30.0, "region=eu_central": 14.0, "region=multi_geo": -12.0
          }
        },
        {
          id: "accuracy_fidelity",
          label: "Numerical Fidelity Score",
          unit: "pts",
          goal: "maximize",
          bias: 78.0,
          weights: { "quant=int4": -11.0, "quant=int8": -2.5, "quant=fp16": 14.0, "quant=fp32": 20.0 }
        }
      ]
    },
    {
      schemaVersion: "slabmath.stamp-spec.v1",
      id: "retail-promo-calendar",
      title: "Retail Inventory & Promo Calendar",
      description:
        "Stamp 16,384 merchandising plans across categories, sales channels, 16 calendar weeks, markdown depths, safety stock buffers, and promo formats.",
      precision: "int8",
      maxPermutations: 65536,
      primaryObjectives: ["gross_margin_dollars", "stockout_risk"],
      wheels: [
        {
          id: "category",
          label: "Product Line",
          kind: "category",
          options: [
            { value: "apparel", label: "Apparel", numeric: 1.0 },
            { value: "electronics", label: "Electronics", numeric: 2.0 },
            { value: "home", label: "Home & Kitchen", numeric: 3.0 },
            { value: "outdoor", label: "Outdoor Gear", numeric: 4.0 }
          ]
        },
        {
          id: "channel",
          label: "Sales Channel",
          kind: "category",
          options: [
            { value: "web_dtc", label: "Direct Web", numeric: 1.0 },
            { value: "marketplace", label: "Marketplace", numeric: 2.0 },
            { value: "retail_store", label: "Brick & Mortar", numeric: 3.0 },
            { value: "omnichannel", label: "Omnichannel", numeric: 4.0 }
          ]
        },
        { id: "promo_week", label: "Campaign Week", kind: "date_range", start: "2027-W33", step: "week", count: 16 },
        { id: "markdown_pct", label: "Markdown (%)", kind: "value_range", min: 0, max: 35, steps: 8, unit: "%" },
        { id: "safety_days", label: "Safety Stock (days)", kind: "value_range", min: 7, max: 28, steps: 4, unit: "days" },
        {
          id: "promo_type",
          label: "Promo Mechanic",
          kind: "category",
          options: [
            { value: "bundle", label: "Bundle Offer", numeric: 1.0 },
            { value: "flash", label: "Flash Sale", numeric: 2.0 }
          ]
        }
      ],
      derivedFeatures: [
        { id: "margin_retention", label: "Retained Margin Index", op: "scaled_diff", args: ["safety_days", "markdown_pct"] },
        { id: "deep_markdown_flag", label: "Steep Markdown (> 25%)", op: "step_gt", args: ["markdown_pct"], threshold: 25 }
      ],
      rules: [
        {
          id: "gross_margin_dollars",
          label: "Campaign Gross Margin ($k)",
          unit: "$k",
          goal: "maximize",
          bias: 85.0,
          weights: {
            "category=apparel": 42.0, "category=electronics": 18.0, "category=home": 35.0, "category=outdoor": 48.0,
            "channel=web_dtc": 36.0, "channel=marketplace": 12.0, "channel=retail_store": 20.0, "channel=omnichannel": 54.0,
            promo_week__peak: 46.0, markdown_pct: -1.65, safety_days: -0.8, margin_retention: 2.1,
            "promo_type=bundle": 24.0, "promo_type=flash": -6.0, deep_markdown_flag: -28.0
          }
        },
        {
          id: "stockout_risk",
          label: "Stockout Risk",
          unit: "pts",
          goal: "minimize",
          bias: 32.0,
          weights: {
            safety_days: -1.5, markdown_pct: 0.9, promo_week__peak: 18.0, "promo_type=flash": 16.0,
            "channel=omnichannel": 11.0, "category=electronics": 12.0, deep_markdown_flag: 14.0
          },
          constraint: { min: null, max: 55.0 }
        },
        {
          id: "unit_velocity",
          label: "Unit Sell-Through Velocity",
          unit: "pts",
          goal: "maximize",
          bias: 30.0,
          weights: {
            markdown_pct: 1.45, promo_week__peak: 24.0, "promo_type=flash": 19.0,
            "channel=omnichannel": 22.0, "channel=marketplace": 16.0
          }
        },
        {
          id: "holding_cost",
          label: "Warehouse Holding Cost ($k)",
          unit: "$k",
          goal: "minimize",
          bias: 8.0,
          weights: { safety_days: 1.8, "category=home": 14.0, "category=outdoor": 11.0, "channel=retail_store": 15.0 },
          constraint: { min: null, max: 62.0 }
        }
      ]
    }
  ];

  const LIGHT_PROMPTS = [
    {
      id: "business-planning",
      title: "Turn My Business / Pricing Problem into a Slab",
      audience: "Founders, Product, Finance, RevOps",
      description: "Paste your rough planning notes into ChatGPT, Claude, Gemini, or Copilot to get a ready-to-run 65,536-scenario JSON spec.",
      prompt: `Convert my planning problem below into a valid SlabMath JSON file (schemaVersion: "slabmath.stamp-spec.v1") so I can test up to 65,536 combinations instantly.

Rules for the JSON output:
- Return ONLY raw JSON (no markdown commentary).
- Include 4 to 7 "wheels" (kinds: "category" with options[{value,label,numeric}], "date_range" with start/step/count, or "value_range" with min/max/steps/unit). Aim for a product of wheel counts between 4,096 and 65,536.
- Optional "derivedFeatures" using ops: "product", "scaled_diff", "net_revenue", "step_gt", "step_lt", "ratio".
- Include 4 to 8 "rules" (scoring lenses like Base Profit, Stress Profit, Risk, Burn) with "id", "label", "unit", "goal" ("maximize"|"minimize"), "bias", optional "constraint": {"min": null, "max": null}, and "weights" keyed by wheel id, "wheel_id=option_value", "date_wheel__peak", or derived feature id.
- Set "primaryObjectives": [rule_id_1, rule_id_2] and "precision": "int8".

My problem:
[PASTE YOUR SCENARIO, BUDGET LIMITS, AND DECISION VARIABLES HERE]`
    },
    {
      id: "infra-sizing",
      title: "Turn My Engineering / Capacity Trade-Off into a Slab",
      audience: "Architects, SRE, Platform & AI Engineers",
      description: "Generate a multi-objective hardware, cloud, or workload sweep (cost vs. p95 latency vs. energy) ready for browser or local NPU.",
      prompt: `Create a SlabMath StampSpec v1 JSON (schemaVersion: "slabmath.stamp-spec.v1") to sweep architectural combinations for the engineering system below.

Requirements:
- Output ONLY valid JSON.
- Model discrete choices (hardware tier, region, cache/quant mode, redundancy) as "category" wheels; rollout schedule as a "date_range" wheel; utilization, concurrency, replication, or batch sizes as "value_range" wheels.
- Include realistic hard limits using rule "constraint": {"min": ..., "max": ...} (e.g., max budget, max p95 risk, max power draw).
- Include at least 5 rules covering Cost, Latency/Risk, Throughput, Power, and Resilience, with "primaryObjectives" set to the top two competing trade-offs.

System to size:
[DESCRIBE YOUR WORKLOAD, CANDIDATE HARDWARE/CLOUD OPTIONS, AND SLA LIMITS]`
    },
    {
      id: "spreadsheet-to-xml",
      title: "Convert My Existing Excel / CSV Table into XML or JSON",
      audience: "Analysts & Excel Power Users",
      description: "Have your AI assistant translate an existing spreadsheet's dropdowns, ranges, and KPI weights into interchangeable SlabMath JSON or XML.",
      prompt: `I have a spreadsheet with input columns (dropdowns, date ranges, and numeric assumptions) and KPI formulas. Translate it into a SlabMath StampSpec v1 JSON (or <StampSpec schemaVersion="slabmath.stamp-spec.v1"> XML if I ask for XML).

Mapping rules:
- Each dropdown column -> wheel kind "category" with options[{value,label,numeric}]
- Each date column -> wheel kind "date_range" (step: "month" | "quarter" | "week")
- Each numeric slider/assumption -> wheel kind "value_range" (min, max, steps, unit)
- Multiplicative terms like price*(1-discount/100)*volume -> derivedFeatures op "net_revenue" or "scaled_diff"
- Each KPI column or stress scenario -> an entry in "rules" with linear weights + bias + optional min/max constraint.

Output ONLY the valid JSON/XML. Here are my columns and KPIs:
[PASTE YOUR COLUMN HEADERS, RANGES, AND FORMULAS HERE]`
    }
  ];

  return { PRESETS, LIGHT_PROMPTS };
});
