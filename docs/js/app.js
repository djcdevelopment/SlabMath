(function (global) {
  "use strict";

  var REFERENCE_NPU = {
    device: "Intel Core Ultra 9 285K NPU (Arrow Lake)",
    int4Ms: 1.54,
    int8Ms: 1.68,
    envelopeCells: 4194304,
    envelopeRateText: "2.72B cells/s (INT4)",
    note: "Reference Receipt (fetch unavailable offline) — live Intel Core Ultra 9 285K NPU OpenVINO pre-check (65,536 × 32 × 64 = 4.19M cells).",
  };

  var state = {
    presetIndex: 0,
    spec: null,
    precision: "int8",
    activeStage: "stage1",
    stage1Fmt: "json",
    stage4Fmt: "json",
    packed: null,
    C: null,
    graph: null,
    selectedScenario: null,
    sortRuleId: null,
    feasibleOnly: true,
    npuReceipt: null,
    npuReceiptLoaded: false,
  };

  function $(id) {
    return document.getElementById(id);
  }

  function clearEl(el) {
    while (el && el.firstChild) {
      el.removeChild(el.firstChild);
    }
  }

  function h(tag, className, text) {
    var el = document.createElement(tag);
    if (className) el.className = className;
    if (text !== undefined && text !== null) el.textContent = String(text);
    return el;
  }

  function deepClone(obj) {
    return JSON.parse(JSON.stringify(obj));
  }

  function fmtNum(val, digits) {
    if (typeof val !== "number" || !isFinite(val)) return "--";
    var d = digits !== undefined ? digits : (Math.abs(val) >= 100 ? 1 : 2);
    return val.toLocaleString(undefined, { minimumFractionDigits: 0, maximumFractionDigits: d });
  }

  function fmtCompactRate(cps) {
    if (typeof cps !== "number" || !isFinite(cps) || cps <= 0) return "--";
    if (cps >= 1e9) return (cps / 1e9).toFixed(2) + "B cells/s";
    if (cps >= 1e6) return (cps / 1e6).toFixed(2) + "M cells/s";
    if (cps >= 1e3) return (cps / 1e3).toFixed(1) + "K cells/s";
    return Math.round(cps) + " cells/s";
  }

  function fmtBytes(bytes) {
    if (typeof bytes !== "number" || !isFinite(bytes)) return "--";
    if (bytes >= 1024 * 1024) return (bytes / (1024 * 1024)).toFixed(2) + " MiB";
    if (bytes >= 1024) return (bytes / 1024).toFixed(1) + " KiB";
    return bytes + " B";
  }

  function getScenarioIndex(item) {
    if (!item) return -1;
    if (typeof item.scenarioIndex === "number") return item.scenarioIndex;
    if (typeof item.rowIndex === "number") return item.rowIndex;
    return -1;
  }

  function getScenarioWheelLabels(item) {
    if (!item) return {};
    return item.wheelLabels || item.wheels || {};
  }

  function getPrimaryIds(graph, spec) {
    var sum = (graph && graph.summary) || {};
    var p0 = sum.primaryObjectiveId || (sum.primaryObjectives && sum.primaryObjectives[0]) || (spec.primaryObjectives && spec.primaryObjectives[0]) || (spec.rules[0] && spec.rules[0].id);
    var p1 = sum.secondaryObjectiveId || (sum.primaryObjectives && sum.primaryObjectives[1]) || (spec.primaryObjectives && spec.primaryObjectives[1]) || (spec.rules[1] && spec.rules[1].id);
    return [p0, p1];
  }

  function getRuleById(spec, id) {
    for (var i = 0; i < spec.rules.length; i++) {
      if (spec.rules[i].id === id) return spec.rules[i];
    }
    return { id: id, label: id, unit: "", goal: "maximize" };
  }

  function copyTextWithFeedback(text, btn, idleLabel) {
    var restore = idleLabel || btn.textContent;
    function done() {
      btn.textContent = "Copied!";
      setTimeout(function () {
        btn.textContent = restore;
      }, 1400);
    }
    if (navigator.clipboard && navigator.clipboard.writeText) {
      navigator.clipboard.writeText(text).then(done).catch(function () {
        fallbackCopy(text);
        done();
      });
    } else {
      fallbackCopy(text);
      done();
    }
  }

  function fallbackCopy(text) {
    var ta = document.createElement("textarea");
    ta.value = text;
    ta.style.position = "fixed";
    ta.style.left = "-9999px";
    document.body.appendChild(ta);
    ta.select();
    try { document.execCommand("copy"); } catch (_err) { /* ignore */ }
    document.body.removeChild(ta);
  }

  function triggerDownload(filename, content, mimeType) {
    var blob = content instanceof Uint8Array
      ? new Blob([content], { type: mimeType })
      : new Blob([content], { type: mimeType });
    var url = URL.createObjectURL(blob);
    var a = document.createElement("a");
    a.href = url;
    a.download = filename;
    document.body.appendChild(a);
    a.click();
    document.body.removeChild(a);
    setTimeout(function () { URL.revokeObjectURL(url); }, 1000);
  }

  function computeTotalCombinations(spec) {
    var total = 1;
    var counts = [];
    (spec.wheels || []).forEach(function (w) {
      var expanded = global.SlabMath.expandWheel(w);
      var len = expanded && expanded.labels ? expanded.labels.length : 1;
      counts.push(len);
      total *= Math.max(1, len);
    });
    return { total: total, counts: counts };
  }

  // ---- THEME TOGGLE ----
  function initSkinToggle() {
    var btn = $("skinToggleBtn");
    if (!btn) return;
    function applySkin(dark) {
      if (dark) {
        document.documentElement.dataset.skin = "dark";
        btn.textContent = "Light Mode";
        btn.setAttribute("aria-pressed", "true");
      } else {
        delete document.documentElement.dataset.skin;
        btn.textContent = "Dark Mode";
        btn.setAttribute("aria-pressed", "false");
      }
      try { global.localStorage.setItem("slabmath-skin", dark ? "dark" : "light"); } catch (_e) { /* ignore */ }
    }
    var saved = null;
    try { saved = global.localStorage.getItem("slabmath-skin"); } catch (_e) { /* ignore */ }
    var qp = typeof URLSearchParams !== "undefined" ? new URLSearchParams(global.location.search || "") : null;
    var qSkin = qp ? qp.get("skin") : null;
    var startDark = qSkin === "dark" ? true : (qSkin === "light" ? false : saved === "dark");
    applySkin(startDark);
    btn.addEventListener("click", function () {
      applySkin(document.documentElement.dataset.skin !== "dark");
    });
  }

  // ---- PRESETS & HERO STAMP PRESS ----
  function renderPresetPills() {
    var host = $("presetPills");
    if (!host) return;
    clearEl(host);
    var presets = (global.SLAB_PRESETS && global.SLAB_PRESETS.PRESETS) || [];
    presets.forEach(function (p, idx) {
      var combo = computeTotalCombinations(p);
      var rows = Math.min(combo.total, p.maxPermutations || 65536);
      var shortTitle = p.id === "saas-pricing-launch"
        ? "SaaS Pricing"
        : (p.id === "cloud-fleet-cost" ? "AI Fleet Sizer" : (p.id === "retail-promo-calendar" ? "Retail Promo" : p.title));
      var btn = h("button", "pill-btn" + (idx === state.presetIndex ? " active" : ""), shortTitle + " · " + rows.toLocaleString());
      btn.type = "button";
      btn.addEventListener("click", function () {
        state.presetIndex = idx;
        state.spec = deepClone(presets[idx]);
        state.sortRuleId = null;
        renderPresetPills();
        runAndRender(true);
      });
      host.appendChild(btn);
    });
  }

  function renderStampWheels(animate) {
    var strip = $("stampWheelsStrip");
    var formulaPill = $("stampFormulaPill");
    if (!strip || !state.spec) return;
    clearEl(strip);

    var combo = computeTotalCombinations(state.spec);
    var cap = state.spec.maxPermutations || 65536;
    var stamped = Math.min(combo.total, cap);
    formulaPill.textContent = combo.counts.join(" × ") + " = " + combo.total.toLocaleString() + " combos" + (stamped < combo.total ? " (strided to " + stamped.toLocaleString() + ")" : "");

    var activeLabels = getScenarioWheelLabels(state.selectedScenario);
    var kindLabelMap = { category: "Dropdown", date_range: "Date", value_range: "Range" };

    state.spec.wheels.forEach(function (w, idx) {
      var exp = global.SlabMath.expandWheel(w);
      var labels = (exp && exp.labels) || ["—"];
      var curLabel = activeLabels[w.id];
      var curIdx = curLabel !== undefined ? labels.indexOf(String(curLabel)) : -1;
      if (curIdx < 0) curIdx = Math.floor(labels.length / 2);

      var prevLabel = labels[(curIdx - 1 + labels.length) % labels.length];
      var nextLabel = labels[(curIdx + 1) % labels.length];

      var drum = h("div", "wheel-drum" + (animate ? " is-spinning" : ""));
      var top = h("div", "wheel-drum-top");
      top.appendChild(h("span", "wheel-drum-name", w.label));
      top.appendChild(h("span", "kind-badge kind-" + w.kind, kindLabelMap[w.kind] || w.kind));
      drum.appendChild(top);

      var win = h("div", "drum-window");
      var reel = h("div", "drum-reel");
      reel.appendChild(h("span", "drum-prev", prevLabel));
      reel.appendChild(h("span", "drum-current", labels[curIdx]));
      reel.appendChild(h("span", "drum-next", nextLabel));
      win.appendChild(reel);
      drum.appendChild(win);

      var foot = h("div", "wheel-drum-foot");
      foot.appendChild(h("span", null, idx === state.spec.wheels.length - 1 ? "Fastest wheel" : "Wheel #" + (idx + 1)));
      foot.appendChild(h("span", "wheel-count-pill", labels.length + " opts"));
      drum.appendChild(foot);

      strip.appendChild(drum);
      if (animate) {
        (function (d) {
          setTimeout(function () { d.classList.remove("is-spinning"); }, 380);
        })(drum);
      }
    });
  }

  function renderMetricsStrip() {
    var g = state.graph;
    if (!g) return;
    var ex = g.execution || {};
    var sum = g.summary || {};

    $("activeSpecTitle").textContent = state.spec.title || state.spec.id;
    $("activeSpecDesc").textContent = state.spec.description || "";

    $("metricScenarios").textContent = (ex.scenariosEvaluated || 0).toLocaleString();
    $("metricSampling").textContent = ex.samplingMode === "uniform_stride"
      ? "Uniform stride of " + (ex.totalCombinations || 0).toLocaleString()
      : "Exact full Cartesian stamp";

    $("metricCells").textContent = (ex.evaluatedCells || 0).toLocaleString();
    $("metricShape").textContent = (ex.scenariosEvaluated || 0).toLocaleString() + " × " + (ex.featureColumns || 0) + " × " + (ex.ruleCount || 0) + " (" + String(ex.precision || state.precision).toUpperCase() + ")";

    var totalMs = (ex.stampMs || 0) + (ex.computeMs || 0) + (ex.projectMs || 0);
    $("metricBrowserTime").textContent = fmtNum(ex.computeMs, 1) + " ms";
    $("metricBrowserRate").textContent = "Compute only · " + fmtNum(totalMs, 1) + " ms end-to-end JS";

    $("metricSlabSize").textContent = fmtBytes(ex.slabBytes);
    $("metricCompression").textContent = fmtNum(ex.memoryCompressionRatio, 1) + "x smaller than " + fmtBytes(ex.fp64BaselineBytes);

    var feasCount = sum.feasibleCount !== undefined ? sum.feasibleCount : 0;
    var pct = ex.scenariosEvaluated ? ((100 * feasCount) / ex.scenariosEvaluated) : 0;
    $("metricFeasible").textContent = feasCount.toLocaleString();
    $("metricBestPlan").textContent = fmtNum(pct, 1) + "% pass all constraints";

    var sha = ex.receiptSha256 ? String(ex.receiptSha256).slice(0, 12) : "local";
    $("pipelineReceiptTag").textContent = "Receipt SHA-256: " + sha + "…";
  }

  // ---- STAGE 1 WORKBENCH ----
  function renderStage1() {
    if (!state.spec) return;
    var maxPerm = $("maxPermInput");
    if (maxPerm) maxPerm.value = state.spec.maxPermutations || 65536;

    var combo = computeTotalCombinations(state.spec);
    $("stage1ComboSummary").textContent = state.spec.wheels.length + " wheels · " + combo.total.toLocaleString() + " total combinations";

    // Wheels Editor Table
    var wb = $("wheelsEditorBody");
    clearEl(wb);
    state.spec.wheels.forEach(function (w, wIdx) {
      var tr = document.createElement("tr");
      var tdName = document.createElement("td");
      tdName.appendChild(h("strong", null, w.label));
      tdName.appendChild(document.createElement("br"));
      tdName.appendChild(h("span", "receipt-meta", w.id));
      tr.appendChild(tdName);

      var tdKind = document.createElement("td");
      tdKind.appendChild(h("span", "kind-badge kind-" + w.kind, w.kind));
      tr.appendChild(tdKind);

      var tdEdit = document.createElement("td");
      if (w.kind === "value_range") {
        var wrap = h("div", "inline-controls");
        wrap.appendChild(h("span", "metric-sub", "Min"));
        var inMin = h("input", "table-input table-input-sm");
        inMin.type = "number";
        inMin.step = "any";
        inMin.value = w.min;
        inMin.setAttribute("aria-label", w.label + " min");
        inMin.addEventListener("change", function () {
          var v = parseFloat(inMin.value);
          if (isFinite(v)) state.spec.wheels[wIdx].min = v;
          updateStage1SourcePreview();
        });
        wrap.appendChild(inMin);

        wrap.appendChild(h("span", "metric-sub", "Max"));
        var inMax = h("input", "table-input table-input-sm");
        inMax.type = "number";
        inMax.step = "any";
        inMax.value = w.max;
        inMax.setAttribute("aria-label", w.label + " max");
        inMax.addEventListener("change", function () {
          var v = parseFloat(inMax.value);
          if (isFinite(v)) state.spec.wheels[wIdx].max = v;
          updateStage1SourcePreview();
        });
        wrap.appendChild(inMax);

        wrap.appendChild(h("span", "metric-sub", "Steps"));
        var inSteps = h("input", "table-input table-input-sm");
        inSteps.type = "number";
        inSteps.min = "1";
        inSteps.max = "32";
        inSteps.step = "1";
        inSteps.value = w.steps;
        inSteps.setAttribute("aria-label", w.label + " steps");
        inSteps.addEventListener("change", function () {
          var v = Math.max(1, Math.min(32, parseInt(inSteps.value, 10) || 1));
          inSteps.value = v;
          state.spec.wheels[wIdx].steps = v;
          renderStage1();
        });
        wrap.appendChild(inSteps);
        tdEdit.appendChild(wrap);
      } else if (w.kind === "date_range") {
        var dWrap = h("div", "inline-controls");
        dWrap.appendChild(h("span", "metric-sub", "Start (" + (w.step || "month") + ")"));
        var inStart = h("input", "table-input");
        inStart.type = "text";
        inStart.value = w.start || "2027-01";
        inStart.setAttribute("aria-label", w.label + " start");
        inStart.addEventListener("change", function () {
          state.spec.wheels[wIdx].start = inStart.value.trim() || "2027-01";
          updateStage1SourcePreview();
        });
        dWrap.appendChild(inStart);

        dWrap.appendChild(h("span", "metric-sub", "Periods"));
        var inCnt = h("input", "table-input table-input-sm");
        inCnt.type = "number";
        inCnt.min = "1";
        inCnt.max = "24";
        inCnt.value = w.count || 4;
        inCnt.setAttribute("aria-label", w.label + " period count");
        inCnt.addEventListener("change", function () {
          var v = Math.max(1, Math.min(24, parseInt(inCnt.value, 10) || 1));
          inCnt.value = v;
          state.spec.wheels[wIdx].count = v;
          renderStage1();
        });
        dWrap.appendChild(inCnt);
        tdEdit.appendChild(dWrap);
      } else {
        var opts = (w.options || []).map(function (o) { return o.label; }).join(" · ");
        tdEdit.appendChild(h("span", "metric-sub", opts));
      }
      tr.appendChild(tdEdit);

      var exp = global.SlabMath.expandWheel(w);
      var tdSlots = h("td", "num-cell", (exp && exp.labels ? exp.labels.length : 0));
      tr.appendChild(tdSlots);
      wb.appendChild(tr);
    });

    // Rules Weights Matrix Editor
    var rb = $("rulesEditorBody");
    clearEl(rb);
    state.spec.rules.forEach(function (rule, rIdx) {
      var tr = document.createElement("tr");
      var tdR = document.createElement("td");
      tdR.appendChild(h("strong", null, rule.label));
      if (rule.unit) {
        tdR.appendChild(h("span", "metric-sub", " (" + rule.unit + ")"));
      }
      tr.appendChild(tdR);

      var tdGoal = document.createElement("td");
      var gCls = rule.goal === "maximize" ? "badge-success" : (rule.goal === "minimize" ? "badge-warning" : "badge-muted");
      tdGoal.appendChild(h("span", "badge " + gCls, rule.goal));
      tr.appendChild(tdGoal);

      // Bias input
      var tdBias = h("td", "num-cell");
      var inBias = h("input", "table-input table-input-sm");
      inBias.type = "number";
      inBias.step = "any";
      inBias.value = rule.bias !== undefined ? rule.bias : 0;
      inBias.setAttribute("aria-label", rule.label + " bias");
      inBias.addEventListener("change", function () {
        var v = parseFloat(inBias.value);
        state.spec.rules[rIdx].bias = isFinite(v) ? v : 0;
        updateStage1SourcePreview();
      });
      tdBias.appendChild(inBias);
      tr.appendChild(tdBias);

      // Constraint Min
      var tdCMin = h("td", "num-cell");
      var inCMin = h("input", "table-input table-input-sm");
      inCMin.type = "number";
      inCMin.step = "any";
      inCMin.placeholder = "none";
      if (rule.constraint && rule.constraint.min !== null && rule.constraint.min !== undefined) {
        inCMin.value = rule.constraint.min;
      }
      inCMin.setAttribute("aria-label", rule.label + " minimum constraint");
      inCMin.addEventListener("change", function () {
        var raw = inCMin.value.trim();
        if (!state.spec.rules[rIdx].constraint) state.spec.rules[rIdx].constraint = { min: null, max: null };
        state.spec.rules[rIdx].constraint.min = raw === "" ? null : parseFloat(raw);
        updateStage1SourcePreview();
      });
      tdCMin.appendChild(inCMin);
      tr.appendChild(tdCMin);

      // Constraint Max
      var tdCMax = h("td", "num-cell");
      var inCMax = h("input", "table-input table-input-sm");
      inCMax.type = "number";
      inCMax.step = "any";
      inCMax.placeholder = "none";
      if (rule.constraint && rule.constraint.max !== null && rule.constraint.max !== undefined) {
        inCMax.value = rule.constraint.max;
      }
      inCMax.setAttribute("aria-label", rule.label + " maximum constraint");
      inCMax.addEventListener("change", function () {
        var raw = inCMax.value.trim();
        if (!state.spec.rules[rIdx].constraint) state.spec.rules[rIdx].constraint = { min: null, max: null };
        state.spec.rules[rIdx].constraint.max = raw === "" ? null : parseFloat(raw);
        updateStage1SourcePreview();
      });
      tdCMax.appendChild(inCMax);
      tr.appendChild(tdCMax);

      // Top 3 editable feature weights
      var tdW = document.createElement("td");
      var wWrap = h("div", "inline-controls");
      var weightEntries = Object.keys(rule.weights || {}).map(function (k) {
        return { key: k, val: rule.weights[k] };
      }).sort(function (a, b) {
        return Math.abs(b.val) - Math.abs(a.val);
      }).slice(0, 3);

      weightEntries.forEach(function (entry) {
        var chip = h("label", "inline-controls");
        chip.style.gap = "4px";
        chip.appendChild(h("span", "receipt-meta", entry.key + ":"));
        var inp = h("input", "table-input table-input-sm");
        inp.type = "number";
        inp.step = "any";
        inp.value = entry.val;
        inp.addEventListener("change", function () {
          var v = parseFloat(inp.value);
          if (isFinite(v)) state.spec.rules[rIdx].weights[entry.key] = v;
          updateStage1SourcePreview();
        });
        chip.appendChild(inp);
        wWrap.appendChild(chip);
      });
      tdW.appendChild(wWrap);
      tr.appendChild(tdW);

      rb.appendChild(tr);
    });

    updateStage1SourcePreview();
  }

  function updateStage1SourcePreview() {
    var pre = $("stage1SourcePre");
    if (!pre || !state.spec) return;
    if (state.stage1Fmt === "xml" && global.SlabMath.specToXml) {
      pre.textContent = global.SlabMath.specToXml(state.spec);
    } else {
      pre.textContent = JSON.stringify(state.spec, null, 2);
    }
  }

  // ---- STAGE 2 & 3 WORKBENCH ----
  function renderStage23() {
    if (!state.graph || !state.spec) return;
    var ex = state.graph.execution || {};
    $("slabPrecisionBadge").textContent = String(ex.precision || state.precision).toUpperCase();

    global.SlabCharts.renderSlabMatrixPreview($("slabMatrixPreview"), state.packed, state.C, state.spec, state.graph);

    // Quantization Error Audit Table
    var audit = state.graph.quantizationAudit || {};
    var sampleSize = audit.exactOracleSampleSize || audit.sampleRows || 0;
    $("auditSampleBadge").textContent = state.precision === "fp64"
      ? "Exact FP64 mode (0 quantization error)"
      : "Audited vs exact FP64 on " + Number(sampleSize).toLocaleString() + " sampled rows";

    var tbody = $("quantAuditBody");
    clearEl(tbody);

    var auditRows = [];
    if (Array.isArray(audit.rules)) {
      auditRows = audit.rules;
    } else if (audit.perRule && Array.isArray(audit.perRule)) {
      auditRows = audit.perRule;
    } else if (typeof audit.maxAbsError === "number") {
      auditRows = [{
        ruleId: getPrimaryIds(state.graph, state.spec)[0],
        maxAbsError: audit.maxAbsError,
        rmse: audit.rmse,
        normalizedMaePct: audit.normalizedMaePct,
        top10Overlap: audit.top10Overlap,
        spearmanApprox: audit.spearmanApprox,
      }];
    }

    if (auditRows.length === 0) {
      var emptyTr = document.createElement("tr");
      var td = h("td", "metric-sub", "No per-rule quantization audit records returned.");
      td.colSpan = 6;
      emptyTr.appendChild(td);
      tbody.appendChild(emptyTr);
    } else {
      auditRows.forEach(function (row) {
        var rule = getRuleById(state.spec, row.ruleId);
        var tr = document.createElement("tr");
        var tdName = document.createElement("td");
        tdName.appendChild(h("strong", null, rule.label));
        if (rule.unit) tdName.appendChild(h("span", "metric-sub", " (" + rule.unit + ")"));
        tr.appendChild(tdName);

        tr.appendChild(h("td", "num-cell", fmtNum(row.maxAbsError, 3)));
        tr.appendChild(h("td", "num-cell", fmtNum(row.rmse, 3)));

        var nmae = typeof row.normalizedMaePct === "number" ? fmtNum(row.normalizedMaePct, 2) + "%" : "--";
        tr.appendChild(h("td", "num-cell", nmae));

        var overlap = typeof row.top10Overlap === "number"
          ? (row.top10Overlap <= 1 ? Math.round(row.top10Overlap * 100) + "%" : row.top10Overlap + "/10")
          : "--";
        tr.appendChild(h("td", "num-cell", overlap));

        var sp = typeof row.spearmanApprox === "number" ? row.spearmanApprox.toFixed(4) : "--";
        tr.appendChild(h("td", "num-cell", sp));
        tbody.appendChild(tr);
      });
    }

    // Silicon Proof: Live Browser CPU vs Verified Arrow Lake NPU
    $("silBrowserBackend").textContent = (ex.backend || "browser-js") + " · " + String(ex.precision || state.precision).toUpperCase();
    $("silBrowserComputeMs").textContent = fmtNum(ex.computeMs, 2) + " ms";
    $("silBrowserCells").textContent = (ex.evaluatedCells || 0).toLocaleString();
    $("silBrowserRate").textContent = fmtCompactRate(ex.cellsPerSecond);
    $("silBrowserMeta").textContent = "Measured live on your browser CPU (" + (ex.device || "Web JS engine") + ") · Stamp " + fmtNum(ex.stampMs, 1) + " ms · Project " + fmtNum(ex.projectMs, 1) + " ms.";

    renderNpuReceiptPanel();
  }

  function renderNpuReceiptPanel() {
    var statusBadge = $("npuReceiptStatusBadge");
    var sourceTag = $("silNpuSourceTag");

    if (state.npuReceiptLoaded && state.npuReceipt) {
      var r = state.npuReceipt;
      var env = r.environment || {};
      var envelope = r.throughputEnvelope || {};
      var envRuns = envelope.runs || [];

      var runI4 = envRuns.find(function (x) { return x.backend === "openvino-npu-int4"; });
      var runI8 = envRuns.find(function (x) { return x.backend === "openvino-npu-int8"; });

      // If current preset matches a workload inside the receipt, highlight its verified numbers too
      var matchedWl = null;
      if (r.workloads && state.spec) {
        Object.keys(r.workloads).forEach(function (wk) {
          var w = r.workloads[wk];
          if (w && w.specId === state.spec.id) matchedWl = w;
        });
      }

      var wlI4 = matchedWl && (matchedWl.runs || []).find(function (x) { return x.backend === "openvino-npu-int4"; });
      var wlI8 = matchedWl && (matchedWl.runs || []).find(function (x) { return x.backend === "openvino-npu-int8"; });

      var showI4 = wlI4 || runI4;
      var showI8 = wlI8 || runI8;

      statusBadge.className = "badge badge-success";
      statusBadge.textContent = "Verified Hardware Receipt Loaded";
      sourceTag.className = "badge badge-success";
      sourceTag.textContent = "Verified ./data/npu-receipt.json";

      $("silNpuInt4Ms").textContent = showI4 ? fmtNum(showI4.steadyStateComputeMs, 2) + " ms" : "1.54 ms";
      $("silNpuInt8Ms").textContent = showI8 ? fmtNum(showI8.steadyStateComputeMs, 2) + " ms" : "1.68 ms";
      $("silNpuRate").textContent = runI4 ? fmtCompactRate(runI4.cellsPerSecond) : REFERENCE_NPU.envelopeRateText;
      $("silNpuDevice").textContent = env.npuDevice || REFERENCE_NPU.device;

      var metaParts = [];
      if (matchedWl) {
        metaParts.push("Matched workload (" + matchedWl.specId + ", " + (matchedWl.evaluatedCells || 0).toLocaleString() + " cells)");
      }
      if (runI4 && runI8) {
        metaParts.push("4.19M-cell envelope: " + fmtNum(runI4.steadyStateComputeMs, 2) + " ms INT4 / " + fmtNum(runI8.steadyStateComputeMs, 2) + " ms INT8");
      }
      if (r.receiptSha256) {
        metaParts.push("SHA-256: " + String(r.receiptSha256).slice(0, 14) + "…");
      }
      if (r.jepaDaemon18097Health && r.jepaDaemon18097Health.online) {
        metaParts.push("Co-resident NPU JEPA daemon online (0 MiB GPU VRAM used)");
      }
      $("silNpuMeta").textContent = metaParts.join(" · ");
    } else {
      statusBadge.className = "badge badge-warning";
      statusBadge.textContent = "Reference Receipt (offline fallback)";
      sourceTag.className = "badge badge-warning";
      sourceTag.textContent = "Reference Receipt (fetch unavailable offline)";

      $("silNpuInt4Ms").textContent = REFERENCE_NPU.int4Ms.toFixed(2) + " ms";
      $("silNpuInt8Ms").textContent = REFERENCE_NPU.int8Ms.toFixed(2) + " ms";
      $("silNpuRate").textContent = REFERENCE_NPU.envelopeRateText;
      $("silNpuDevice").textContent = REFERENCE_NPU.device;
      $("silNpuMeta").textContent = REFERENCE_NPU.note;
    }
  }

  function fetchNpuReceipt() {
    if (typeof fetch !== "function") {
      renderNpuReceiptPanel();
      return;
    }
    fetch("./data/npu-receipt.json", { cache: "no-store" })
      .then(function (resp) {
        if (!resp.ok) throw new Error("HTTP " + resp.status);
        return resp.json();
      })
      .then(function (data) {
        if (data && data.schemaVersion) {
          state.npuReceipt = data;
          state.npuReceiptLoaded = true;
        }
        renderNpuReceiptPanel();
      })
      .catch(function () {
        state.npuReceiptLoaded = false;
        renderNpuReceiptPanel();
      });
  }

  // ---- STAGE 4 OBJECT GRAPH ----
  function getStage4Serialized(fmt) {
    if (!state.graph) return "";
    if (fmt === "xml") return global.SlabMath.resultGraphToXml(state.graph);
    if (fmt === "csv") return global.SlabMath.resultGraphToCsv(state.graph);
    return JSON.stringify(state.graph, null, 2);
  }

  function renderStage4() {
    if (!state.graph) return;
    var text = getStage4Serialized(state.stage4Fmt);
    var preview = text.length > 26000 ? text.slice(0, 26000) + "\n\n... (preview truncated at 26 KiB; Download gives full file)" : text;
    $("stage4PreviewPre").textContent = preview;
    $("stage4ByteTag").textContent = state.stage4Fmt.toUpperCase() + " · " + fmtBytes(new Blob([text]).size);
  }

  // ---- STAGE 5 DECISION VISUALS ----
  function findScenarioByIndex(scenarioIndex, cellFallback) {
    var g = state.graph;
    if (!g) return null;
    var pools = [g.topScenarios || [], g.paretoFrontier || [], g.scatterSample || []];
    if (typeof scenarioIndex === "number" && scenarioIndex >= 0) {
      for (var p = 0; p < pools.length; p++) {
        for (var i = 0; i < pools[p].length; i++) {
          if (getScenarioIndex(pools[p][i]) === scenarioIndex) return pools[p][i];
        }
      }
    }
    if (cellFallback && cellFallback.rowWheelId && cellFallback.colWheelId) {
      for (var p2 = 0; p2 < pools.length; p2++) {
        for (var j = 0; j < pools[p2].length; j++) {
          var wl = getScenarioWheelLabels(pools[p2][j]);
          if (String(wl[cellFallback.rowWheelId]) === String(cellFallback.rowVal) &&
              String(wl[cellFallback.colWheelId]) === String(cellFallback.colVal)) {
            return pools[p2][j];
          }
        }
      }
    }
    return (g.topScenarios && g.topScenarios[0]) || (g.paretoFrontier && g.paretoFrontier[0]) || null;
  }

  function selectScenario(scenarioOrIdx, cellFallback) {
    var resolved = typeof scenarioOrIdx === "object" && scenarioOrIdx !== null
      ? scenarioOrIdx
      : findScenarioByIndex(scenarioOrIdx, cellFallback);
    if (!resolved) return;
    state.selectedScenario = resolved;
    renderSelectedStrip();
    renderStampWheels(false);
    renderStage5Charts();
    renderTopTable();
  }

  function renderSelectedStrip() {
    var sc = state.selectedScenario;
    if (!sc || !state.spec) return;

    var idx = getScenarioIndex(sc);
    var rankTxt = sc.rank ? "Rank #" + sc.rank + " · " : "";
    $("selScenarioHeading").textContent = rankTxt + "Scenario #" + idx;

    var badge = $("selFeasibleBadge");
    if (sc.feasible !== false) {
      badge.className = "badge badge-success";
      badge.textContent = "Feasible (passes all constraints)";
    } else {
      badge.className = "badge badge-danger";
      badge.textContent = "Violates constraint";
    }

    var viols = sc.violatedConstraints || [];
    $("selConstraintNote").textContent = viols.length > 0 ? "Violations: " + viols.join(", ") : "";

    var chips = $("selWheelChips");
    clearEl(chips);
    var labels = getScenarioWheelLabels(sc);
    state.spec.wheels.forEach(function (w) {
      var chip = h("span", "spec-chip");
      chip.appendChild(h("span", null, w.label + ":"));
      chip.appendChild(document.createTextNode(labels[w.id] !== undefined ? String(labels[w.id]) : "--"));
      chips.appendChild(chip);
    });

    var scoresHost = $("selScorePills");
    clearEl(scoresHost);
    var scScores = sc.scores || {};
    state.spec.rules.forEach(function (r) {
      var pill = h("span", "score-pill");
      pill.appendChild(h("span", "score-k", r.label + ":"));
      var val = scScores[r.id];
      pill.appendChild(document.createTextNode(fmtNum(val, 1) + (r.unit ? " " + r.unit : "")));
      scoresHost.appendChild(pill);
    });
  }

  function renderStage5Charts() {
    if (!state.graph || !state.spec) return;
    var selIdx = getScenarioIndex(state.selectedScenario);

    var ids = getPrimaryIds(state.graph, state.spec);
    var r0 = getRuleById(state.spec, ids[0]);
    var r1 = getRuleById(state.spec, ids[1]);
    $("paretoSubtitle").textContent = r0.label + " vs. " + r1.label;
    $("paretoCountBadge").textContent = ((state.graph.paretoFrontier || []).length) + " frontier pts";

    var hm = state.graph.heatmapSlice || {};
    var hmRow = hm.rowLabel || hm.yWheelLabel || "--";
    var hmCol = hm.colLabel || hm.xWheelLabel || "--";
    $("heatmapAxesBadge").textContent = hmRow + " × " + hmCol;
    $("sensitivitySubtitle").textContent = "Impact on " + r0.label + (r0.unit ? " (" + r0.unit + ")" : "") + " across each rotating column";

    global.SlabCharts.renderParetoChart($("paretoChartStage"), state.graph, state.spec, selIdx, function (pt) {
      selectScenario(pt);
    });

    global.SlabCharts.renderHeatmapChart($("heatmapChartStage"), state.graph, state.spec, selIdx, function (scIdx, cellInfo) {
      selectScenario(scIdx, cellInfo);
    });

    global.SlabCharts.renderSensitivityChart($("sensitivityChartStage"), state.graph, state.spec);
  }

  function renderTopTableControls() {
    var sel = $("tableSortSelect");
    if (!sel || !state.spec) return;
    clearEl(sel);
    var ids = getPrimaryIds(state.graph, state.spec);
    if (!state.sortRuleId) state.sortRuleId = ids[0];
    state.spec.rules.forEach(function (r) {
      var opt = document.createElement("option");
      opt.value = r.id;
      opt.textContent = r.label + " (" + r.goal + ")";
      if (r.id === state.sortRuleId) opt.selected = true;
      sel.appendChild(opt);
    });
  }

  function renderTopTable() {
    var thead = $("topTableHead");
    var tbody = $("topTableBody");
    if (!thead || !tbody || !state.graph || !state.spec) return;
    clearEl(thead);
    clearEl(tbody);

    var hr = document.createElement("tr");
    hr.appendChild(h("th", null, "Rank"));
    hr.appendChild(h("th", null, "Status"));
    var pIds = getPrimaryIds(state.graph, state.spec);
    var primaryRules = pIds.map(function (id) { return getRuleById(state.spec, id); }).filter(Boolean);
    var otherRules = state.spec.rules.filter(function (r) { return pIds.indexOf(r.id) === -1; }).slice(0, 3);
    primaryRules.forEach(function (r) {
      hr.appendChild(h("th", "num-cell", r.label + (r.unit ? " (" + r.unit + ")" : "")));
    });
    state.spec.wheels.forEach(function (w) {
      hr.appendChild(h("th", null, w.label));
    });
    otherRules.forEach(function (r) {
      hr.appendChild(h("th", "num-cell", r.label + (r.unit ? " (" + r.unit + ")" : "")));
    });
    thead.appendChild(hr);

    var rows = (state.graph.topScenarios || []).slice();
    if (state.feasibleOnly) {
      var onlyFeas = rows.filter(function (r) { return r.feasible !== false; });
      if (onlyFeas.length > 0) rows = onlyFeas;
    }

    var sortRule = getRuleById(state.spec, state.sortRuleId || getPrimaryIds(state.graph, state.spec)[0]);
    rows.sort(function (a, b) {
      var va = (a.scores && a.scores[sortRule.id]) || 0;
      var vb = (b.scores && b.scores[sortRule.id]) || 0;
      return sortRule.goal === "minimize" ? (va - vb) : (vb - va);
    });

    var selIdx = getScenarioIndex(state.selectedScenario);
    rows.slice(0, 20).forEach(function (row, i) {
      var idx = getScenarioIndex(row);
      var tr = document.createElement("tr");
      tr.className = "clickable-row" + (idx === selIdx ? " selected-row" : "");

      var tdRank = document.createElement("td");
      tdRank.appendChild(h("span", "badge badge-primary", "#" + (row.rank || (i + 1))));
      tr.appendChild(tdRank);

      var tdFeas = document.createElement("td");
      tdFeas.appendChild(h("span", "badge " + (row.feasible !== false ? "badge-success" : "badge-danger"), row.feasible !== false ? "Feasible" : "Violated"));
      tr.appendChild(tdFeas);

      primaryRules.forEach(function (r) {
        var val = row.scores ? row.scores[r.id] : null;
        tr.appendChild(h("td", "num-cell", fmtNum(val, 1)));
      });

      var labels = getScenarioWheelLabels(row);
      state.spec.wheels.forEach(function (w) {
        tr.appendChild(h("td", null, labels[w.id] !== undefined ? String(labels[w.id]) : "--"));
      });

      otherRules.forEach(function (r) {
        var val = row.scores ? row.scores[r.id] : null;
        tr.appendChild(h("td", "num-cell", fmtNum(val, 1)));
      });

      tr.addEventListener("click", function () {
        selectScenario(row);
      });
      tbody.appendChild(tr);
    });
  }

  // ---- PIPELINE EXECUTION ----
  function runAndRender(animateWheels) {
    if (!state.spec || !global.SlabMath) return;
    var v = global.SlabMath.validateSpec(state.spec);
    if (!v.valid) {
      $("activeSpecDesc").textContent = "Spec validation error: " + (v.errors || []).join("; ");
      return;
    }

    var res = global.SlabMath.runPipeline(state.spec, state.precision);
    state.packed = res.packed;
    state.C = res.C;
    state.graph = res.graph;
    state.selectedScenario =
      (state.graph.topScenarios && state.graph.topScenarios[0]) ||
      (state.graph.paretoFrontier && state.graph.paretoFrontier[0]) ||
      null;

    renderMetricsStrip();
    renderStampWheels(Boolean(animateWheels));
    renderStage1();
    renderStage23();
    renderStage4();
    renderSelectedStrip();
    renderStage5Charts();
    renderTopTableControls();
    renderTopTable();
  }

  // ---- STAGE NAVIGATION ----
  function setActiveStage(stageId, focusTarget) {
    var railBtns = $("pipelineRail").querySelectorAll(".stage-node");
    railBtns.forEach(function (btn) {
      var matches = btn.dataset.stage === stageId && (!focusTarget || btn.dataset.focus === focusTarget);
      if (stageId === "stage23" && !focusTarget) {
        matches = btn.dataset.stage === "stage23" && btn.dataset.focus === "slab";
      }
      btn.classList.toggle("active", matches);
      btn.setAttribute("aria-selected", matches ? "true" : "false");
    });

    if (stageId === "stage5") {
      var vis = $("visuals");
      if (vis) vis.scrollIntoView({ behavior: "smooth", block: "start" });
      return;
    }

    state.activeStage = stageId;
    var panes = document.querySelectorAll(".stage-pane");
    panes.forEach(function (pane) {
      pane.classList.toggle("active", pane.id === "pane-" + stageId);
    });

    if (stageId === "stage23" && focusTarget === "silicon") {
      var anchor = $("siliconProofAnchor");
      if (anchor) anchor.scrollIntoView({ behavior: "smooth", block: "nearest" });
    }
  }

  // ---- LIGHT PROMPTS & IMPORT STUDIO ----
  function renderLightPrompts() {
    var host = $("lightPromptCards");
    if (!host) return;
    clearEl(host);
    var prompts = (global.SLAB_PRESETS && global.SLAB_PRESETS.LIGHT_PROMPTS) || [];
    prompts.forEach(function (item) {
      var card = h("article", "prompt-card");
      card.appendChild(h("span", "badge badge-primary", item.audience || "Any AI Assistant"));
      card.appendChild(h("h3", null, item.title));
      card.appendChild(h("p", null, item.description));
      card.appendChild(h("pre", "prompt-pre", item.prompt));

      var btn = h("button", "btn btn-sm btn-primary", "Copy Prompt");
      btn.type = "button";
      btn.addEventListener("click", function () {
        copyTextWithFeedback(item.prompt, btn, "Copy Prompt");
      });
      card.appendChild(btn);
      host.appendChild(card);
    });
  }

  function parseImportedText(rawText) {
    var text = (rawText || "").trim();
    if (!text) return { ok: false, errors: ["Input is empty. Paste a StampSpec v1 JSON, XML, or CSV first."] };

    var parsed = null;
    try {
      if (text.charAt(0) === "{") {
        parsed = JSON.parse(text);
      } else if (text.charAt(0) === "<") {
        parsed = global.SlabMath.parseSpecXml(text);
      } else {
        parsed = global.SlabMath.parseSimpleCsvSpec(text);
      }
    } catch (err) {
      return { ok: false, errors: ["Parse error: " + (err && err.message ? err.message : String(err))] };
    }

    var check = global.SlabMath.validateSpec(parsed);
    if (!check.valid) {
      return { ok: false, errors: check.errors || ["Spec failed schema validation."] };
    }
    return { ok: true, spec: parsed };
  }

  function showImportValidation(result) {
    var box = $("importValidationBox");
    if (!box) return;
    clearEl(box);
    if (result.ok) {
      var sp = result.spec;
      var combo = computeTotalCombinations(sp);
      box.className = "validation-box is-valid";
      box.appendChild(h("strong", null, "Valid StampSpec v1: " + sp.title));
      box.appendChild(document.createTextNode(" · " + sp.wheels.length + " wheels, " + sp.rules.length + " rules, " + combo.total.toLocaleString() + " combinations."));
    } else {
      box.className = "validation-box is-error";
      box.appendChild(h("strong", null, "Validation failed (fail-loud):"));
      var ul = document.createElement("ul");
      (result.errors || []).forEach(function (err) {
        ul.appendChild(h("li", null, err));
      });
      box.appendChild(ul);
    }
  }

  function initImportStudio() {
    var ta = $("importSpecTextarea");
    var fileIn = $("specFileInput");
    var dz = $("specDropzone");

    function handleFile(file) {
      if (!file) return;
      var reader = new FileReader();
      reader.onload = function () {
        ta.value = String(reader.result || "");
        showImportValidation(parseImportedText(ta.value));
      };
      reader.readAsText(file);
    }

    if (fileIn) {
      fileIn.addEventListener("change", function () {
        if (fileIn.files && fileIn.files[0]) handleFile(fileIn.files[0]);
      });
    }

    if (dz) {
      dz.addEventListener("dragover", function (e) {
        e.preventDefault();
        dz.classList.add("drag-over");
      });
      dz.addEventListener("dragleave", function () {
        dz.classList.remove("drag-over");
      });
      dz.addEventListener("drop", function (e) {
        e.preventDefault();
        dz.classList.remove("drag-over");
        if (e.dataTransfer && e.dataTransfer.files && e.dataTransfer.files[0]) {
          handleFile(e.dataTransfer.files[0]);
        }
      });
    }

    $("pasteCurrentJsonBtn").addEventListener("click", function () {
      ta.value = JSON.stringify(state.spec, null, 2);
      showImportValidation(parseImportedText(ta.value));
    });

    $("pasteCurrentXmlBtn").addEventListener("click", function () {
      ta.value = global.SlabMath.specToXml(state.spec);
      showImportValidation(parseImportedText(ta.value));
    });

    $("clearImportBtn").addEventListener("click", function () {
      ta.value = "";
      var box = $("importValidationBox");
      box.className = "validation-box";
      box.textContent = "Paste or drop a spec above to validate against slabmath.stamp-spec.v1.";
    });

    $("validateImportBtn").addEventListener("click", function () {
      showImportValidation(parseImportedText(ta.value));
    });

    $("loadAndStampBtn").addEventListener("click", function () {
      var res = parseImportedText(ta.value);
      showImportValidation(res);
      if (!res.ok) return;
      state.presetIndex = -1;
      state.spec = res.spec;
      state.sortRuleId = null;
      renderPresetPills();
      runAndRender(true);
      var press = $("press");
      if (press) press.scrollIntoView({ behavior: "smooth", block: "start" });
    });
  }

  // ---- WIRE CONTROLS ----
  function wireControls() {
    // Precision segmented toggle
    $("precisionGroup").addEventListener("click", function (e) {
      var btn = e.target.closest(".seg-btn");
      if (!btn || !btn.dataset.precision) return;
      state.precision = btn.dataset.precision;
      $("precisionGroup").querySelectorAll(".seg-btn").forEach(function (b) {
        b.classList.toggle("active", b === btn);
      });
      runAndRender(true);
    });

    $("stampRunBtn").addEventListener("click", function () {
      runAndRender(true);
    });

    $("resetPresetBtn").addEventListener("click", function () {
      var presets = (global.SLAB_PRESETS && global.SLAB_PRESETS.PRESETS) || [];
      if (state.presetIndex < 0 || !presets[state.presetIndex]) state.presetIndex = 0;
      state.spec = deepClone(presets[state.presetIndex]);
      state.sortRuleId = null;
      renderPresetPills();
      runAndRender(true);
    });

    // Pipeline stage tabs
    $("pipelineRail").addEventListener("click", function (e) {
      var btn = e.target.closest(".stage-node");
      if (!btn || !btn.dataset.stage) return;
      setActiveStage(btn.dataset.stage, btn.dataset.focus);
    });

    // Stage 1 controls
    $("applyStage1Btn").addEventListener("click", function () {
      var mp = parseInt($("maxPermInput").value, 10);
      if (isFinite(mp) && mp >= 16) {
        state.spec.maxPermutations = Math.min(262144, mp);
      }
      runAndRender(true);
    });

    $("stage1FormatGroup").addEventListener("click", function (e) {
      var btn = e.target.closest(".seg-btn");
      if (!btn || !btn.dataset.specFmt) return;
      state.stage1Fmt = btn.dataset.specFmt;
      $("stage1FormatGroup").querySelectorAll(".seg-btn").forEach(function (b) {
        b.classList.toggle("active", b === btn);
      });
      updateStage1SourcePreview();
    });

    $("copySpecSourceBtn").addEventListener("click", function () {
      copyTextWithFeedback($("stage1SourcePre").textContent, $("copySpecSourceBtn"), "Copy Spec");
    });

    // Stage 4 controls
    $("stage4FormatGroup").addEventListener("click", function (e) {
      var btn = e.target.closest(".seg-btn");
      if (!btn || !btn.dataset.graphFmt) return;
      state.stage4Fmt = btn.dataset.graphFmt;
      $("stage4FormatGroup").querySelectorAll(".seg-btn").forEach(function (b) {
        b.classList.toggle("active", b === btn);
      });
      renderStage4();
    });

    $("dlXlsxBtn").addEventListener("click", function () {
      if (!state.graph) return;
      var bytes = global.SlabMath.buildMinimalXlsxBytes(state.graph);
      triggerDownload((state.spec.id || "slabmath") + "-results.xlsx", bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
    });

    $("dlJsonBtn").addEventListener("click", function () {
      if (!state.graph) return;
      triggerDownload((state.spec.id || "slabmath") + "-result-graph.json", getStage4Serialized("json"), "application/json;charset=utf-8");
    });

    $("dlXmlBtn").addEventListener("click", function () {
      if (!state.graph) return;
      triggerDownload((state.spec.id || "slabmath") + "-result-graph.xml", getStage4Serialized("xml"), "application/xml;charset=utf-8");
    });

    $("dlCsvBtn").addEventListener("click", function () {
      if (!state.graph) return;
      triggerDownload((state.spec.id || "slabmath") + "-scenarios.csv", getStage4Serialized("csv"), "text/csv;charset=utf-8");
    });

    $("copyGraphPreviewBtn").addEventListener("click", function () {
      copyTextWithFeedback(getStage4Serialized(state.stage4Fmt), $("copyGraphPreviewBtn"), "Copy Preview");
    });

    // Stage 5 table controls
    $("tableSortSelect").addEventListener("change", function () {
      state.sortRuleId = $("tableSortSelect").value;
      renderTopTable();
    });

    $("feasibleOnlyToggle").addEventListener("change", function () {
      state.feasibleOnly = $("feasibleOnlyToggle").checked;
      renderTopTable();
    });

    // Local NPU copy buttons
    document.querySelectorAll(".copy-cmd-btn").forEach(function (btn) {
      btn.addEventListener("click", function () {
        var target = $(btn.dataset.copyTarget);
        if (target) copyTextWithFeedback(target.textContent, btn, "Copy");
      });
    });
  }

  function boot() {
    initSkinToggle();
    if (!global.SlabMath || !global.SLAB_PRESETS || !global.SLAB_PRESETS.PRESETS || !global.SLAB_PRESETS.PRESETS.length) {
      $("activeSpecTitle").textContent = "SlabMath engine scripts did not load.";
      $("activeSpecDesc").textContent = "Ensure docs/js/slab-engine.js and docs/js/presets.js are present alongside docs/index.html.";
      return;
    }

    var params = typeof URLSearchParams !== "undefined" ? new URLSearchParams(global.location.search || "") : null;
    var presets = global.SLAB_PRESETS.PRESETS;
    var chosenIdx = 0;
    if (params && params.get("preset")) {
      var foundIdx = presets.findIndex(function (p) { return p.id === params.get("preset"); });
      if (foundIdx >= 0) chosenIdx = foundIdx;
    }
    state.presetIndex = chosenIdx;
    state.spec = deepClone(presets[chosenIdx]);
    var qPrec = params ? params.get("precision") : null;
    state.precision = (qPrec === "int4" || qPrec === "int8" || qPrec === "fp64") ? qPrec : (state.spec.precision || "int8");

    $("precisionGroup").querySelectorAll(".seg-btn").forEach(function (b) {
      b.classList.toggle("active", b.dataset.precision === state.precision);
    });

    renderPresetPills();
    renderLightPrompts();
    wireControls();
    initImportStudio();
    if (params && params.get("stage")) {
      var st = params.get("stage");
      if (st === "stage1" || st === "stage23" || st === "stage4") setActiveStage(st, false);
    }
    fetchNpuReceipt();
    runAndRender(false);
  }

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", boot);
  } else {
    boot();
  }
})(window);
