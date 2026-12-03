(function (global) {
  "use strict";

  var SVG_NS = "http://www.w3.org/2000/svg";

  function clearEl(el) {
    while (el && el.firstChild) {
      el.removeChild(el.firstChild);
    }
  }

  function svgEl(tag, attrs, text) {
    var el = document.createElementNS(SVG_NS, tag);
    if (attrs) {
      Object.keys(attrs).forEach(function (k) {
        if (attrs[k] !== undefined && attrs[k] !== null) {
          el.setAttribute(k, String(attrs[k]));
        }
      });
    }
    if (text !== undefined && text !== null) {
      el.textContent = String(text);
    }
    return el;
  }

  function htmlEl(tag, className, text) {
    var el = document.createElement(tag);
    if (className) el.className = className;
    if (text !== undefined && text !== null) el.textContent = String(text);
    return el;
  }

  function fmtNum(val, digits) {
    if (typeof val !== "number" || !isFinite(val)) return "--";
    var d = digits !== undefined ? digits : (Math.abs(val) >= 100 ? 1 : (Math.abs(val) >= 10 ? 1 : 2));
    return val.toLocaleString(undefined, {
      minimumFractionDigits: 0,
      maximumFractionDigits: d,
    });
  }

  function getScenarioIndex(item) {
    if (!item) return -1;
    if (typeof item.scenarioIndex === "number") return item.scenarioIndex;
    if (typeof item.rowIndex === "number") return item.rowIndex;
    return -1;
  }

  function getPrimaryRuleIds(graph, spec) {
    var sum = (graph && graph.summary) || {};
    var p0 = sum.primaryObjectiveId || (sum.primaryObjectives && sum.primaryObjectives[0]) || (spec && spec.primaryObjectives && spec.primaryObjectives[0]);
    var p1 = sum.secondaryObjectiveId || (sum.primaryObjectives && sum.primaryObjectives[1]) || (spec && spec.primaryObjectives && spec.primaryObjectives[1]);
    var rules = (spec && spec.rules) || [];
    if (!p0 && rules[0]) p0 = rules[0].id;
    if (!p1 && rules[1]) p1 = rules[1].id;
    return [p0, p1];
  }

  function findRule(spec, ruleId) {
    var rules = (spec && spec.rules) || [];
    for (var i = 0; i < rules.length; i++) {
      if (rules[i].id === ruleId) return rules[i];
    }
    return { id: ruleId || "score", label: ruleId || "Score", unit: "", goal: "maximize" };
  }

  function readMatrixCell(mat, rows, cols, r, c, precision) {
    if (!mat) return null;
    if (Array.isArray(mat) && Array.isArray(mat[r])) {
      var v2 = mat[r][c];
      return typeof v2 === "number" ? v2 : null;
    }
    var idx = r * cols + c;
    var expected = rows * cols;
    // Detect nibble-packed INT4 Uint8Array
    if (precision === "int4" && mat.length === Math.ceil(expected / 2) && mat.length < expected) {
      var byteVal = mat[idx >> 1];
      var nib = (idx & 1) === 0 ? (byteVal & 0x0f) : ((byteVal >> 4) & 0x0f);
      return nib >= 8 ? nib - 16 : nib;
    }
    if (idx >= 0 && idx < mat.length) {
      return Number(mat[idx]);
    }
    return null;
  }

  function tileBgStyle(val, maxAbs) {
    if (val === null || !isFinite(val) || maxAbs <= 0) {
      return { bg: "var(--panel-soft)", border: "var(--border-subtle)" };
    }
    var norm = Math.min(1, Math.abs(val) / maxAbs);
    var alpha = (0.08 + norm * 0.34).toFixed(2);
    if (val > 0) {
      return { bg: "rgba(8, 125, 184, " + alpha + ")", border: "rgba(8, 125, 184, 0.25)" };
    }
    if (val < 0) {
      return { bg: "rgba(185, 74, 72, " + alpha + ")", border: "rgba(185, 74, 72, 0.25)" };
    }
    return { bg: "var(--panel-soft)", border: "var(--border-subtle)" };
  }

  /**
   * Stage 2/3: Live Integer Slab Tile Matrix Preview (A_slab x B_slab = C_slab)
   */
  function renderSlabMatrixPreview(container, packed, C, spec, graph) {
    if (!container) return;
    clearEl(container);

    var exec = (graph && graph.execution) || {};
    var precision = (packed && packed.precision) || exec.precision || "int8";
    var N = (packed && (packed.N || packed.nRows)) || exec.scenariosEvaluated || 0;
    var K = (packed && (packed.K || (packed.featureNames && packed.featureNames.length))) || exec.featureColumns || 0;
    var M = (packed && (packed.M || (packed.ruleIds && packed.ruleIds.length))) || exec.ruleCount || (spec && spec.rules ? spec.rules.length : 0);

    var sampleN = Math.min(N, 7);
    var sampleK = Math.min(K, 7);
    var sampleM = Math.min(M, 5);

    if (sampleN <= 0 || sampleK <= 0 || sampleM <= 0) {
      container.appendChild(htmlEl("p", "metric-sub", "Stamp a scenario first to inspect quantized slab tiles."));
      return;
    }

    var matA = packed && (packed.A_q || packed.Aq || packed.aQ || packed.A_int || packed.A_packed || packed.A_fp64 || packed.A);
    var matB = packed && (packed.B_q || packed.Bq || packed.bQ || packed.B_int || packed.B_packed || packed.B_fp64 || packed.B);
    var matC = C || (packed && (packed.C || packed.C_int));

    var qMax = precision === "int4" ? 7 : (precision === "int8" ? 127 : 0);
    var maxA = qMax || 1;
    var maxB = qMax || 1;
    var maxC = 1;

    var valsA = [];
    var valsB = [];
    var valsC = [];

    for (var r = 0; r < sampleN; r++) {
      for (var k = 0; k < sampleK; k++) {
        var va = readMatrixCell(matA, N, K, r, k, precision);
        valsA.push(va);
        if (!qMax && va !== null && Math.abs(va) > maxA) maxA = Math.abs(va);
      }
      for (var m = 0; m < sampleM; m++) {
        var vc = readMatrixCell(matC, N, M, r, m, "fp64");
        valsC.push(vc);
        if (vc !== null && Math.abs(vc) > maxC) maxC = Math.abs(vc);
      }
    }

    for (var kb = 0; kb < sampleK; kb++) {
      for (var mb = 0; mb < sampleM; mb++) {
        var vb = readMatrixCell(matB, K, M, kb, mb, precision);
        valsB.push(vb);
        if (!qMax && vb !== null && Math.abs(vb) > maxB) maxB = Math.abs(vb);
      }
    }

    function buildBlock(title, subtitle, rows, cols, values, maxAbs, isFloat) {
      var block = htmlEl("div", "slab-tile-block");
      block.appendChild(htmlEl("div", "slab-tile-title", title));
      block.appendChild(htmlEl("div", "slab-tile-sub", subtitle));
      var grid = htmlEl("div", "tile-matrix");
      grid.style.gridTemplateColumns = "repeat(" + cols + ", minmax(28px, 1fr))";

      for (var i = 0; i < rows * cols; i++) {
        var v = values[i];
        var cell = htmlEl("div", "tile-cell");
        if (v === null || !isFinite(v)) {
          cell.textContent = "·";
        } else if (isFloat) {
          cell.textContent = Math.abs(v) >= 100 ? Math.round(v).toString() : v.toFixed(1);
        } else {
          cell.textContent = (v > 0 ? "+" : "") + Math.round(v);
        }
        var st = tileBgStyle(v, maxAbs);
        cell.style.background = st.bg;
        cell.style.borderColor = st.border;
        cell.title = v === null ? "Unavailable" : String(v);
        grid.appendChild(cell);
      }
      block.appendChild(grid);
      return block;
    }

    var eq = htmlEl("div", "slab-eq-grid");
    var precLabel = precision.toUpperCase();
    var isFp64 = precision === "fp64";
    var rangeText = precision === "int4" ? "signed [-7..+7]" : (precision === "int8" ? "signed [-127..+127]" : "exact float64");

    eq.appendChild(buildBlock(
      "A_slab (" + precLabel + " Scenarios)",
      N.toLocaleString() + " × " + K + " · showing " + sampleN + "×" + sampleK + " (" + rangeText + ")",
      sampleN,
      sampleK,
      valsA,
      maxA,
      isFp64
    ));

    eq.appendChild(htmlEl("div", "slab-op", "×"));

    eq.appendChild(buildBlock(
      "B_slab (" + precLabel + " Rules)",
      K + " × " + M + " · showing " + sampleK + "×" + sampleM,
      sampleK,
      sampleM,
      valsB,
      maxB,
      isFp64
    ));

    eq.appendChild(htmlEl("div", "slab-op", "="));

    eq.appendChild(buildBlock(
      "C_out (Dequantized Scores)",
      N.toLocaleString() + " × " + M + " · domain units",
      sampleN,
      sampleM,
      valsC,
      maxC,
      true
    ));

    container.appendChild(eq);

    var footer = htmlEl("div", "receipt-meta");
    footer.style.marginTop = "10px";
    var kbSlab = ((exec.slabBytes || 0) / 1024).toFixed(1);
    var kbFp = ((exec.fp64BaselineBytes || 0) / 1024).toFixed(1);
    var comp = exec.memoryCompressionRatio ? exec.memoryCompressionRatio.toFixed(2) + "x" : "--";
    footer.textContent = "Slab binary payload: " + kbSlab + " KiB (" + precLabel + ") vs " + kbFp + " KiB FP64 baseline (" + comp + " compression) · Round-Half-Away-From-Zero parity across JS / Python / C#.";
    container.appendChild(footer);
  }

  /**
   * Stage 5a: Pareto Trade-Off Frontier SVG
   */
  function renderParetoChart(container, graph, spec, selectedScenarioIndex, onSelectScenario) {
    if (!container) return;
    clearEl(container);

    var ids = getPrimaryRuleIds(graph, spec);
    var idX = ids[0];
    var idY = ids[1];
    var ruleX = findRule(spec, idX);
    var ruleY = findRule(spec, idY);

    var frontier = (graph && graph.paretoFrontier) || [];
    var scatter = (graph && graph.scatterSample) || (graph && graph.topScenarios) || [];

    var allPts = [];
    scatter.forEach(function (pt) {
      if (pt && pt.scores && typeof pt.scores[idX] === "number" && typeof pt.scores[idY] === "number") {
        allPts.push(pt);
      }
    });
    frontier.forEach(function (pt) {
      if (pt && pt.scores && typeof pt.scores[idX] === "number" && typeof pt.scores[idY] === "number") {
        allPts.push(pt);
      }
    });

    if (allPts.length === 0) {
      container.appendChild(htmlEl("p", "metric-sub", "No scored scenarios available for Pareto frontier."));
      return;
    }

    var W = 540;
    var H = 310;
    var pad = { top: 28, right: 20, bottom: 48, left: 62 };
    var plotW = W - pad.left - pad.right;
    var plotH = H - pad.top - pad.bottom;

    var minX = Infinity, maxX = -Infinity, minY = Infinity, maxY = -Infinity;
    allPts.forEach(function (pt) {
      var vx = pt.scores[idX];
      var vy = pt.scores[idY];
      if (vx < minX) minX = vx;
      if (vx > maxX) maxX = vx;
      if (vy < minY) minY = vy;
      if (vy > maxY) maxY = vy;
    });
    if (minX === maxX) { minX -= 1; maxX += 1; }
    if (minY === maxY) { minY -= 1; maxY += 1; }
    var spanX = maxX - minX;
    var spanY = maxY - minY;
    minX -= spanX * 0.06;
    maxX += spanX * 0.06;
    minY -= spanY * 0.08;
    maxY += spanY * 0.08;

    function sx(v) { return pad.left + ((v - minX) / (maxX - minX)) * plotW; }
    function sy(v) { return pad.top + plotH - ((v - minY) / (maxY - minY)) * plotH; }

    var svg = svgEl("svg", {
      viewBox: "0 0 " + W + " " + H,
      role: "img",
      "aria-label": "Pareto trade-off frontier between " + ruleX.label + " and " + ruleY.label,
    });

    // Gridlines + ticks (4 divisions)
    for (var t = 0; t <= 4; t++) {
      var frac = t / 4;
      var xv = minX + frac * (maxX - minX);
      var yv = minY + frac * (maxY - minY);
      var gx = sx(xv);
      var gy = sy(yv);

      svg.appendChild(svgEl("line", { x1: pad.left, y1: gy, x2: W - pad.right, y2: gy, class: "svg-grid-line" }));
      svg.appendChild(svgEl("line", { x1: gx, y1: pad.top, x2: gx, y2: pad.top + plotH, class: "svg-grid-line" }));

      svg.appendChild(svgEl("text", { x: pad.left - 8, y: gy + 3, "text-anchor": "end", class: "svg-tick" }, fmtNum(yv, 1)));
      svg.appendChild(svgEl("text", { x: gx, y: pad.top + plotH + 16, "text-anchor": "middle", class: "svg-tick" }, fmtNum(xv, 1)));
    }

    // Axes
    svg.appendChild(svgEl("line", { x1: pad.left, y1: pad.top + plotH, x2: W - pad.right, y2: pad.top + plotH, class: "svg-axis-line" }));
    svg.appendChild(svgEl("line", { x1: pad.left, y1: pad.top, x2: pad.left, y2: pad.top + plotH, class: "svg-axis-line" }));

    var xDir = ruleX.goal === "minimize" ? " (lower is better ←)" : " (higher is better →)";
    var yDir = ruleY.goal === "minimize" ? " (lower is better ↓)" : " (higher is better ↑)";
    var xUnit = ruleX.unit ? " [" + ruleX.unit + "]" : "";
    var yUnit = ruleY.unit ? " [" + ruleY.unit + "]" : "";

    svg.appendChild(svgEl("text", {
      x: pad.left + plotW / 2,
      y: H - 8,
      "text-anchor": "middle",
      class: "svg-axis-label",
    }, ruleX.label + xUnit + xDir));

    svg.appendChild(svgEl("text", {
      x: 15,
      y: pad.top + plotH / 2,
      "text-anchor": "middle",
      transform: "rotate(-90 15 " + (pad.top + plotH / 2) + ")",
      class: "svg-axis-label",
    }, ruleY.label + yUnit + yDir));

    // Compact legend top-left inside frame
    var leg = svgEl("g", { transform: "translate(" + (pad.left + 8) + ", 12)" });
    leg.appendChild(svgEl("circle", { cx: 0, cy: 0, r: 4, fill: "var(--primary)" }));
    leg.appendChild(svgEl("text", { x: 8, y: 3, class: "svg-tick" }, "Pareto frontier"));
    leg.appendChild(svgEl("circle", { cx: 105, cy: 0, r: 3, fill: "var(--success)", opacity: "0.45" }));
    leg.appendChild(svgEl("text", { x: 113, y: 3, class: "svg-tick" }, "Feasible sample"));
    leg.appendChild(svgEl("circle", { cx: 215, cy: 0, r: 3, fill: "var(--muted)", opacity: "0.3" }));
    leg.appendChild(svgEl("text", { x: 223, y: 3, class: "svg-tick" }, "Infeasible"));
    svg.appendChild(leg);

    // Background sampled scatter cloud
    var bgGroup = svgEl("g");
    scatter.forEach(function (pt) {
      if (!pt || !pt.scores) return;
      var vx = pt.scores[idX];
      var vy = pt.scores[idY];
      if (typeof vx !== "number" || typeof vy !== "number") return;
      var c = svgEl("circle", {
        cx: sx(vx).toFixed(1),
        cy: sy(vy).toFixed(1),
        r: pt.feasible ? 2.8 : 2.2,
        fill: pt.feasible ? "var(--success)" : "var(--muted)",
        opacity: pt.feasible ? "0.35" : "0.22",
        class: "svg-interactive",
      });
      var tip = svgEl("title", null, "Scenario #" + getScenarioIndex(pt) + " · " + ruleX.label + ": " + fmtNum(vx) + " · " + ruleY.label + ": " + fmtNum(vy));
      c.appendChild(tip);
      c.addEventListener("click", function () {
        if (onSelectScenario) onSelectScenario(pt);
      });
      bgGroup.appendChild(c);
    });
    svg.appendChild(bgGroup);

    // Frontier polyline sorted by X
    var sortedFrontier = frontier.slice().sort(function (a, b) {
      return (a.scores[idX] || 0) - (b.scores[idX] || 0);
    });
    if (sortedFrontier.length > 1) {
      var ptsStr = sortedFrontier.map(function (pt) {
        return sx(pt.scores[idX]).toFixed(1) + "," + sy(pt.scores[idY]).toFixed(1);
      }).join(" ");
      svg.appendChild(svgEl("polyline", {
        points: ptsStr,
        fill: "none",
        stroke: "var(--primary)",
        "stroke-width": "2.2",
        "stroke-linejoin": "round",
      }));
    }

    // Interactive Frontier Dots
    var fgGroup = svgEl("g");
    sortedFrontier.forEach(function (pt) {
      var idx = getScenarioIndex(pt);
      var isSel = idx === selectedScenarioIndex;
      var cx = sx(pt.scores[idX]).toFixed(1);
      var cy = sy(pt.scores[idY]).toFixed(1);

      if (isSel) {
        fgGroup.appendChild(svgEl("circle", {
          cx: cx,
          cy: cy,
          r: 10,
          fill: "none",
          stroke: "var(--warning)",
          "stroke-width": "2.5",
        }));
      }

      var dot = svgEl("circle", {
        cx: cx,
        cy: cy,
        r: isSel ? 6.5 : 5,
        fill: isSel ? "var(--warning)" : "var(--primary)",
        stroke: "var(--panel)",
        "stroke-width": "1.6",
        class: "svg-interactive",
        tabindex: "0",
        role: "button",
        "aria-label": "Inspect Pareto scenario " + idx,
      });
      dot.appendChild(svgEl("title", null,
        "Pareto Scenario #" + idx + "\n" +
        ruleX.label + ": " + fmtNum(pt.scores[idX]) + " " + (ruleX.unit || "") + "\n" +
        ruleY.label + ": " + fmtNum(pt.scores[idY]) + " " + (ruleY.unit || "")
      ));
      dot.addEventListener("click", function () {
        if (onSelectScenario) onSelectScenario(pt);
      });
      dot.addEventListener("keydown", function (e) {
        if (e.key === "Enter" || e.key === " ") {
          e.preventDefault();
          if (onSelectScenario) onSelectScenario(pt);
        }
      });
      fgGroup.appendChild(dot);
    });
    svg.appendChild(fgGroup);

    container.appendChild(svg);
  }

  /**
   * Stage 5b: 2D Pivot Heatmap SVG
   */
  function renderHeatmapChart(container, graph, spec, selectedScenarioIndex, onSelectScenario) {
    if (!container) return;
    clearEl(container);

    var hm = graph && graph.heatmapSlice;
    if (!hm) {
      container.appendChild(htmlEl("p", "metric-sub", "No 2D heatmap slice present in ResultGraph v1."));
      return;
    }

    var ids = getPrimaryRuleIds(graph, spec);
    var primaryRule = findRule(spec, hm.metricId || ids[0]);
    var minimize = primaryRule.goal === "minimize";

    // Normalize both JS contract (rows, cols, cells) and Python contract (yLabels, xLabels, values)
    var rowLabels = hm.rows || hm.yLabels || [];
    var colLabels = hm.cols || hm.xLabels || [];
    var rowLabel = hm.rowLabel || hm.yWheelLabel || hm.rowWheelId || hm.yWheelId || "Row";
    var colLabel = hm.colLabel || hm.xWheelLabel || hm.colWheelId || hm.xWheelId || "Column";

    var cells = [];
    if (Array.isArray(hm.cells)) {
      cells = hm.cells;
    } else if (Array.isArray(hm.values)) {
      for (var ry = 0; ry < hm.values.length; ry++) {
        for (var cx = 0; cx < (hm.values[ry] || []).length; cx++) {
          var v = hm.values[ry][cx];
          cells.push({
            r: ry,
            c: cx,
            count: v === null ? 0 : 1,
            feasibleCount: v === null ? 0 : 1,
            meanPrimary: v,
            bestPrimary: v,
            bestScenarioIndex: null,
          });
        }
      }
    }

    var nR = rowLabels.length;
    var nC = colLabels.length;
    if (nR === 0 || nC === 0) {
      container.appendChild(htmlEl("p", "metric-sub", "Heatmap requires at least two wheel axes."));
      return;
    }

    var minV = Infinity, maxV = -Infinity;
    cells.forEach(function (cell) {
      var val = cell.bestPrimary !== undefined && cell.bestPrimary !== null ? cell.bestPrimary : cell.meanPrimary;
      if (typeof val === "number" && isFinite(val)) {
        if (val < minV) minV = val;
        if (val > maxV) maxV = val;
      }
    });
    if (!isFinite(minV)) { minV = 0; maxV = 1; }
    if (minV === maxV) maxV = minV + 1;

    var W = 540;
    var leftPad = 112;
    var topPad = 46;
    var rightPad = 14;
    var bottomPad = 24;
    var cellW = Math.max(36, (W - leftPad - rightPad) / nC);
    var cellH = Math.max(30, Math.min(44, 215 / nR));
    var H = topPad + nR * cellH + bottomPad;

    var svg = svgEl("svg", {
      viewBox: "0 0 " + W + " " + H,
      role: "img",
      "aria-label": "2D heatmap of " + primaryRule.label + " by " + rowLabel + " and " + colLabel,
    });

    // Axis titles
    svg.appendChild(svgEl("text", {
      x: leftPad + (nC * cellW) / 2,
      y: 14,
      "text-anchor": "middle",
      class: "svg-axis-label",
    }, colLabel));

    svg.appendChild(svgEl("text", {
      x: 8,
      y: topPad - 10,
      "text-anchor": "start",
      class: "svg-axis-label",
    }, rowLabel));

    // Column labels
    for (var ci = 0; ci < nC; ci++) {
      var cl = String(colLabels[ci]);
      if (cl.length > 12) cl = cl.slice(0, 11) + "…";
      svg.appendChild(svgEl("text", {
        x: leftPad + ci * cellW + cellW / 2,
        y: topPad - 10,
        "text-anchor": "middle",
        class: "svg-tick",
      }, cl));
    }

    // Row labels
    for (var ri = 0; ri < nR; ri++) {
      var rl = String(rowLabels[ri]);
      if (rl.length > 15) rl = rl.slice(0, 14) + "…";
      svg.appendChild(svgEl("text", {
        x: leftPad - 8,
        y: topPad + ri * cellH + cellH / 2 + 4,
        "text-anchor": "end",
        class: "svg-tick",
      }, rl));
    }

    // Draw cells
    cells.forEach(function (cell) {
      var x = leftPad + cell.c * cellW;
      var y = topPad + cell.r * cellH;
      var val = cell.bestPrimary !== undefined && cell.bestPrimary !== null ? cell.bestPrimary : cell.meanPrimary;
      var hasVal = typeof val === "number" && isFinite(val);
      var feas = cell.feasibleCount === undefined ? true : cell.feasibleCount > 0;
      var isSel = cell.bestScenarioIndex !== null && cell.bestScenarioIndex !== undefined && cell.bestScenarioIndex === selectedScenarioIndex;

      var fill = "var(--panel-soft)";
      if (hasVal) {
        var norm = (val - minV) / (maxV - minV);
        if (minimize) norm = 1 - norm;
        var alpha = (0.12 + Math.max(0, Math.min(1, norm)) * 0.52).toFixed(2);
        fill = feas ? ("rgba(8, 125, 184, " + alpha + ")") : ("rgba(168, 121, 47, " + alpha + ")");
      }

      var g = svgEl("g", {
        class: "svg-interactive",
        tabindex: "0",
        role: "button",
        "aria-label": rowLabels[cell.r] + " by " + colLabels[cell.c] + ": " + (hasVal ? fmtNum(val) : "empty"),
      });

      g.appendChild(svgEl("rect", {
        x: x + 1.5,
        y: y + 1.5,
        width: Math.max(8, cellW - 3),
        height: Math.max(8, cellH - 3),
        rx: 4,
        fill: fill,
        stroke: isSel ? "var(--warning)" : "var(--border)",
        "stroke-width": isSel ? "2.4" : "0.9",
      }));

      g.appendChild(svgEl("text", {
        x: x + cellW / 2,
        y: y + cellH / 2 + 4,
        "text-anchor": "middle",
        fill: "var(--text-dark)",
        "font-family": "var(--font-mono)",
        "font-size": cellW < 48 ? "9.5" : "10.5",
        "font-weight": "700",
      }, hasVal ? fmtNum(val, Math.abs(val) >= 100 ? 0 : 1) : "—"));

      var tipLines = [
        rowLabel + ": " + rowLabels[cell.r],
        colLabel + ": " + colLabels[cell.c],
        "Best " + primaryRule.label + ": " + (hasVal ? fmtNum(val) + " " + (primaryRule.unit || "") : "None"),
      ];
      if (cell.feasibleCount !== undefined && cell.count !== undefined) {
        tipLines.push("Feasible: " + cell.feasibleCount + " / " + cell.count);
      }
      g.appendChild(svgEl("title", null, tipLines.join("\n")));

      function trigger() {
        if (onSelectScenario) {
          onSelectScenario(cell.bestScenarioIndex, {
            rowWheelId: hm.rowWheelId || hm.yWheelId,
            colWheelId: hm.colWheelId || hm.xWheelId,
            rowVal: rowLabels[cell.r],
            colVal: colLabels[cell.c],
          });
        }
      }

      g.addEventListener("click", trigger);
      g.addEventListener("keydown", function (e) {
        if (e.key === "Enter" || e.key === " ") {
          e.preventDefault();
          trigger();
        }
      });

      svg.appendChild(g);
    });

    svg.appendChild(svgEl("text", {
      x: leftPad,
      y: H - 6,
      class: "svg-tick",
    }, "Stronger blue = better " + primaryRule.label + " (" + (minimize ? "lower" : "higher") + ") · Amber tint = no feasible row in cell"));

    container.appendChild(svg);
  }

  /**
   * Stage 5c: Wheel Sensitivity Impact Bars SVG
   */
  function renderSensitivityChart(container, graph, spec) {
    if (!container) return;
    clearEl(container);

    var raw = (graph && graph.wheelSensitivities) || [];
    if (raw.length === 0) {
      container.appendChild(htmlEl("p", "metric-sub", "No wheel sensitivity breakdown available."));
      return;
    }

    var ids = getPrimaryRuleIds(graph, spec);
    var primaryRule = findRule(spec, ids[0]);
    var unit = primaryRule.unit ? " " + primaryRule.unit : "";

    var items = raw.map(function (s) {
      var buckets = s.buckets || s.options || [];
      var best = null;
      var worst = null;
      buckets.forEach(function (b) {
        var m = b.meanPrimary !== undefined ? b.meanPrimary : b.meanPrimaryScore;
        if (typeof m !== "number" || !isFinite(m)) return;
        var lbl = b.label || b.option || String(b.value || "");
        if (!best || (primaryRule.goal === "minimize" ? m < best.val : m > best.val)) {
          best = { label: lbl, val: m };
        }
        if (!worst || (primaryRule.goal === "minimize" ? m > worst.val : m < worst.val)) {
          worst = { label: lbl, val: m };
        }
      });
      return {
        wheelId: s.wheelId,
        label: s.label || s.wheelLabel || s.wheelId,
        impact: Number(s.rangeImpact !== undefined ? s.rangeImpact : (s.impactSpread || 0)),
        best: best,
        worst: worst,
      };
    }).sort(function (a, b) { return b.impact - a.impact; });

    var maxImpact = 0;
    items.forEach(function (it) {
      if (it.impact > maxImpact) maxImpact = it.impact;
    });
    if (maxImpact <= 0) maxImpact = 1;

    var W = 920;
    var rowH = 38;
    var topPad = 12;
    var leftPad = 175;
    var rightPad = 260;
    var barMaxW = W - leftPad - rightPad;
    var H = topPad + items.length * rowH + 14;

    var svg = svgEl("svg", {
      viewBox: "0 0 " + W + " " + H,
      role: "img",
      "aria-label": "Wheel sensitivity impact on " + primaryRule.label,
    });

    items.forEach(function (it, idx) {
      var y = topPad + idx * rowH;
      var barW = Math.max(4, (it.impact / maxImpact) * barMaxW);

      svg.appendChild(svgEl("text", {
        x: leftPad - 12,
        y: y + 18,
        "text-anchor": "end",
        fill: "var(--text-dark)",
        "font-size": "12",
        "font-weight": "700",
        "font-family": "var(--font-sans)",
      }, it.label));

      // Background track
      svg.appendChild(svgEl("rect", {
        x: leftPad,
        y: y + 5,
        width: barMaxW,
        height: 18,
        rx: 4,
        fill: "var(--panel-soft)",
        stroke: "var(--border-subtle)",
        "stroke-width": "1",
      }));

      // Impact bar
      svg.appendChild(svgEl("rect", {
        x: leftPad,
        y: y + 5,
        width: barW.toFixed(1),
        height: 18,
        rx: 4,
        fill: idx === 0 ? "var(--primary)" : (idx === 1 ? "var(--violet)" : "var(--success)"),
        opacity: idx < 2 ? "0.9" : "0.72",
      }));

      var note = "Δ " + fmtNum(it.impact, 1) + unit;
      if (it.best && it.worst) {
        note += "  (" + it.best.label + " vs " + it.worst.label + ")";
      }
      svg.appendChild(svgEl("text", {
        x: leftPad + barMaxW + 12,
        y: y + 18,
        fill: "var(--text)",
        "font-size": "11",
        "font-family": "var(--font-mono)",
      }, note));
    });

    container.appendChild(svg);
  }

  global.SlabCharts = {
    renderSlabMatrixPreview: renderSlabMatrixPreview,
    renderParetoChart: renderParetoChart,
    renderHeatmapChart: renderHeatmapChart,
    renderSensitivityChart: renderSensitivityChart,
  };
})(window);
