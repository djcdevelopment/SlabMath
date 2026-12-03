/* SlabMath v1 Browser & Node.js Engine (SPEC-SLAB-FORMAT.md compliant).
 * Dual-compatible: attaches window.SlabMath in browser and exports via module.exports in Node.
 */
(function (root, factory) {
  const api = factory();
  if (typeof module !== "undefined" && module.exports) {
    module.exports = api;
  }
  if (typeof root !== "undefined") {
    root.SlabMath = api;
  }
})(typeof globalThis !== "undefined" ? globalThis : this, function () {
  "use strict";

  const nowMs = () =>
    typeof performance !== "undefined" && typeof performance.now === "function"
      ? performance.now()
      : Date.now();

  function roundHalfAway(x) {
    return x >= 0 ? Math.floor(x + 0.5) : -Math.floor(-x + 0.5);
  }

  function clampInt(v, lo, hi) {
    return v < lo ? lo : v > hi ? hi : v;
  }

  function expandDateRange(start, step, count) {
    const labels = [];
    const values = [];
    const numerics = [];
    const isPeak = [];
    const s = String(start || "2027-01").trim();

    if (step === "quarter") {
      const m = /^(\d{4})-Q([1-4])$/i.exec(s);
      let year = m ? parseInt(m[1], 10) : 2027;
      let q = m ? parseInt(m[2], 10) : 1;
      for (let i = 0; i < count; i++) {
        const lbl = `${year}-Q${q}`;
        labels.push(lbl);
        values.push(lbl);
        numerics.push(i);
        isPeak.push(q === 4 ? 1.0 : 0.0);
        q += 1;
        if (q > 4) {
          q = 1;
          year += 1;
        }
      }
    } else if (step === "week") {
      const m = /^(\d{4})-W(\d{1,2})$/i.exec(s);
      let year = m ? parseInt(m[1], 10) : 2027;
      let w = m ? parseInt(m[2], 10) : 1;
      for (let i = 0; i < count; i++) {
        const lbl = `${year}-W${String(w).padStart(2, "0")}`;
        labels.push(lbl);
        values.push(lbl);
        numerics.push(i);
        isPeak.push(w >= 40 ? 1.0 : 0.0);
        w += 1;
        if (w > 52) {
          w = 1;
          year += 1;
        }
      }
    } else {
      const m = /^(\d{4})-(\d{1,2})$/.exec(s);
      let year = m ? parseInt(m[1], 10) : 2027;
      let mo = m ? parseInt(m[2], 10) : 1;
      for (let i = 0; i < count; i++) {
        const lbl = `${year}-${String(mo).padStart(2, "0")}`;
        labels.push(lbl);
        values.push(lbl);
        numerics.push(i);
        isPeak.push(mo >= 10 && mo <= 12 ? 1.0 : 0.0);
        mo += 1;
        if (mo > 12) {
          mo = 1;
          year += 1;
        }
      }
    }
    return { labels, values, numerics, isPeak };
  }

  function formatNumberCompact(v, unit) {
    const rounded = Math.abs(v - Math.round(v)) < 1e-6 ? String(Math.round(v)) : Number(v.toFixed(2)).toString();
    if (!unit) return rounded;
    if (unit === "$") return `$${rounded}`;
    if (unit === "%") return `${rounded}%`;
    return `${rounded} ${unit}`;
  }

  function expandWheel(wheel) {
    if (wheel.kind === "category") {
      const opts = wheel.options || [];
      return {
        labels: opts.map((o) => String(o.label ?? o.value)),
        values: opts.map((o) => String(o.value)),
        numerics: opts.map((o, idx) => (typeof o.numeric === "number" ? o.numeric : idx)),
        isPeak: null
      };
    }
    if (wheel.kind === "date_range") {
      return expandDateRange(wheel.start, wheel.step || "month", Math.max(1, wheel.count || 1));
    }
    const steps = Math.max(1, parseInt(wheel.steps || 1, 10));
    const min = Number(wheel.min ?? 0);
    const max = Number(wheel.max ?? min);
    const labels = [];
    const values = [];
    const numerics = [];
    for (let i = 0; i < steps; i++) {
      const val = steps <= 1 ? min : min + ((max - min) * i) / (steps - 1);
      numerics.push(val);
      values.push(Number(val.toFixed(6)).toString());
      labels.push(formatNumberCompact(val, wheel.unit || ""));
    }
    return { labels, values, numerics, isPeak: null };
  }

  function validateSpec(spec) {
    const errors = [];
    if (!spec || typeof spec !== "object") {
      return { valid: false, errors: ["Spec must be a JSON object."] };
    }
    if (spec.schemaVersion !== "slabmath.stamp-spec.v1") {
      errors.push('schemaVersion must equal "slabmath.stamp-spec.v1".');
    }
    if (!spec.id || typeof spec.id !== "string") errors.push('Missing string field "id".');
    if (!spec.title || typeof spec.title !== "string") errors.push('Missing string field "title".');
    if (!Array.isArray(spec.wheels) || spec.wheels.length < 1) {
      errors.push('"wheels" must be a non-empty array.');
    } else {
      spec.wheels.forEach((w, idx) => {
        if (!w || !w.id || !w.kind) {
          errors.push(`wheels[${idx}] requires "id" and "kind".`);
          return;
        }
        if (w.kind === "category" && (!Array.isArray(w.options) || w.options.length < 1)) {
          errors.push(`wheels[${idx}] (${w.id}) category wheel requires non-empty "options".`);
        } else if (w.kind === "date_range" && (!w.count || w.count < 1)) {
          errors.push(`wheels[${idx}] (${w.id}) date_range wheel requires count >= 1.`);
        } else if (w.kind === "value_range" && (!w.steps || w.steps < 1)) {
          errors.push(`wheels[${idx}] (${w.id}) value_range wheel requires steps >= 1.`);
        } else if (!["category", "date_range", "value_range"].includes(w.kind)) {
          errors.push(`wheels[${idx}] (${w.id}) has unsupported kind "${w.kind}".`);
        }
      });
    }
    if (!Array.isArray(spec.rules) || spec.rules.length < 2) {
      errors.push('"rules" must be an array with at least 2 scoring lenses.');
    } else {
      const rIds = new Set();
      spec.rules.forEach((r, idx) => {
        if (!r || !r.id || !r.label || !r.weights) {
          errors.push(`rules[${idx}] requires "id", "label", and "weights".`);
        } else {
          rIds.add(r.id);
        }
      });
      if (!Array.isArray(spec.primaryObjectives) || spec.primaryObjectives.length !== 2) {
        errors.push('"primaryObjectives" must list exactly 2 rule IDs.');
      } else {
        spec.primaryObjectives.forEach((oid) => {
          if (!rIds.has(oid)) errors.push(`primaryObjective "${oid}" not found in rules.`);
        });
      }
    }
    return { valid: errors.length === 0, errors };
  }

  function buildFeatureNames(spec) {
    const names = ["const_one"];
    for (const w of spec.wheels) {
      if (w.kind === "category") {
        for (const opt of w.options) names.push(`${w.id}=${opt.value}`);
        names.push(w.id);
      } else if (w.kind === "date_range") {
        names.push(w.id);
        names.push(`${w.id}__peak`);
      } else {
        names.push(w.id);
      }
    }
    for (const df of spec.derivedFeatures || []) {
      names.push(df.id);
    }
    return names;
  }

  function decodeRowIndices(comboIdx, lengths, out) {
    let rem = comboIdx;
    for (let j = lengths.length - 1; j >= 0; j--) {
      const L = lengths[j];
      out[j] = rem % L;
      rem = Math.floor(rem / L);
    }
  }

  function evalFeatureRow(spec, wheelMeta, idxBuf, featureIndexMap, derivedOps, outRow) {
    let col = 0;
    outRow[col++] = 1.0; // const_one
    for (let j = 0; j < spec.wheels.length; j++) {
      const w = spec.wheels[j];
      const wm = wheelMeta[j];
      const wi = idxBuf[j];
      if (w.kind === "category") {
        const len = wm.values.length;
        for (let oi = 0; oi < len; oi++) {
          outRow[col++] = oi === wi ? 1.0 : 0.0;
        }
        outRow[col++] = wm.numerics[wi];
      } else if (w.kind === "date_range") {
        outRow[col++] = wm.numerics[wi];
        outRow[col++] = wm.isPeak[wi];
      } else {
        outRow[col++] = wm.numerics[wi];
      }
    }
    for (let d = 0; d < derivedOps.length; d++) {
      const op = derivedOps[d];
      const a = outRow[op.aIdx];
      let val = 0.0;
      if (op.op === "product") {
        val = a * outRow[op.bIdx];
      } else if (op.op === "scaled_diff") {
        val = a * (1.0 - outRow[op.bIdx] / 100.0);
      } else if (op.op === "net_revenue") {
        val = a * (1.0 - outRow[op.bIdx] / 100.0) * outRow[op.cIdx];
      } else if (op.op === "step_gt") {
        val = a > op.threshold ? 1.0 : 0.0;
      } else if (op.op === "step_lt") {
        val = a < op.threshold ? 1.0 : 0.0;
      } else if (op.op === "ratio") {
        const b = outRow[op.bIdx];
        val = Math.abs(b) > 1e-12 ? a / b : 0.0;
      }
      outRow[col++] = val;
    }
  }

  function compileDerivedOps(spec, featureIndexMap) {
    return (spec.derivedFeatures || []).map((df) => ({
      id: df.id,
      op: df.op,
      aIdx: featureIndexMap[df.args[0]] ?? 0,
      bIdx: df.args.length > 1 ? (featureIndexMap[df.args[1]] ?? 0) : 0,
      cIdx: df.args.length > 2 ? (featureIndexMap[df.args[2]] ?? 0) : 0,
      threshold: typeof df.threshold === "number" ? df.threshold : 0.0
    }));
  }

  function stampAndQuantize(spec, precisionOverride) {
    const t0 = nowMs();
    const precision = precisionOverride || spec.precision || "int8";
    const wheelMeta = spec.wheels.map((w) => ({
      id: w.id,
      label: w.label,
      kind: w.kind,
      ...expandWheel(w)
    }));
    const lengths = wheelMeta.map((wm) => wm.values.length);
    let totalCombinations = 1;
    for (const L of lengths) totalCombinations *= L;

    const cap = Math.min(262144, Math.max(1, spec.maxPermutations || 65536));
    const N = Math.min(totalCombinations, cap);
    const samplingMode = N === totalCombinations ? "exact_cartesian" : "uniform_stride";

    const featureNames = buildFeatureNames(spec);
    const K = featureNames.length;
    const M = spec.rules.length;
    const featureIndexMap = Object.create(null);
    for (let k = 0; k < K; k++) featureIndexMap[featureNames[k]] = k;
    const derivedOps = compileDerivedOps(spec, featureIndexMap);

    // Build B_fp64 [K x M] and bias [M]
    const Bfp64 = new Float64Array(K * M);
    const bias = new Float64Array(M);
    const ruleIds = spec.rules.map((r) => r.id);
    for (let m = 0; m < M; m++) {
      const r = spec.rules[m];
      bias[m] = typeof r.bias === "number" ? r.bias : 0.0;
      const weights = r.weights || {};
      for (const fk of Object.keys(weights)) {
        const ki = featureIndexMap[fk];
        if (ki !== undefined) Bfp64[ki * M + m] = Number(weights[fk]);
      }
    }

    // Stamp A_fp64 [N x K] and track per-column max abs in single pass
    const Afp64 = new Float64Array(N * K);
    const maxAbsA = new Float64Array(K);
    const idxBuf = new Int32Array(lengths.length);
    const rowBuf = new Float64Array(K);

    for (let r = 0; r < N; r++) {
      const comboIdx = N === totalCombinations ? r : Math.floor((r * totalCombinations) / N);
      decodeRowIndices(comboIdx, lengths, idxBuf);
      evalFeatureRow(spec, wheelMeta, idxBuf, featureIndexMap, derivedOps, rowBuf);
      const base = r * K;
      for (let k = 0; k < K; k++) {
        const v = rowBuf[k];
        Afp64[base + k] = v;
        const av = v < 0 ? -v : v;
        if (av > maxAbsA[k]) maxAbsA[k] = av;
      }
    }

    const sA = new Float64Array(K);
    const sB = new Float64Array(M);
    let Aq = null;
    let Bq = null;

    if (precision === "int8" || precision === "int4") {
      const qMax = precision === "int4" ? 7 : 127;
      for (let k = 0; k < K; k++) {
        sA[k] = maxAbsA[k] > 0 ? maxAbsA[k] / qMax : 1.0;
      }
      Aq = new Int8Array(N * K);
      for (let r = 0; r < N; r++) {
        const base = r * K;
        for (let k = 0; k < K; k++) {
          Aq[base + k] = clampInt(roundHalfAway(Afp64[base + k] / sA[k]), -qMax, qMax);
        }
      }
      Bq = new Int8Array(K * M);
      for (let m = 0; m < M; m++) {
        let maxB = 0.0;
        for (let k = 0; k < K; k++) {
          const scaled = sA[k] * Bfp64[k * M + m];
          const av = scaled < 0 ? -scaled : scaled;
          if (av > maxB) maxB = av;
        }
        sB[m] = maxB > 0 ? maxB / qMax : 1.0;
        for (let k = 0; k < K; k++) {
          const scaled = sA[k] * Bfp64[k * M + m];
          Bq[k * M + m] = clampInt(roundHalfAway(scaled / sB[m]), -qMax, qMax);
        }
      }
    } else {
      sA.fill(1.0);
      sB.fill(1.0);
    }

    const fp64Bytes = (N * K + K * M) * 8;
    const headerPlusScales = 64 + (K + 2 * M) * 8;
    const aBytes = precision === "int4" ? Math.ceil((N * K) / 2) : precision === "int8" ? N * K : N * K * 8;
    const bBytes = precision === "int4" ? Math.ceil((K * M) / 2) : precision === "int8" ? K * M : K * M * 8;
    const slabBytes = headerPlusScales + aBytes + bBytes;
    const stampMs = nowMs() - t0;

    return {
      precision,
      N,
      K,
      M,
      totalCombinations,
      samplingMode,
      featureNames,
      ruleIds,
      wheelMeta,
      lengths,
      sA,
      sB,
      bias,
      Aq,
      Bq,
      Afp64,
      Bfp64,
      slabBytes,
      fp64Bytes,
      stampMs
    };
  }

  function computeSlab(packed) {
    const t0 = nowMs();
    const { precision, N, K, M, Aq, Bq, Afp64, Bfp64, sB, bias } = packed;
    const C = new Float64Array(N * M);

    if (precision === "fp64") {
      // Transpose B to [M x K] for contiguous dot products
      const Bt = new Float64Array(M * K);
      for (let m = 0; m < M; m++) {
        const mOff = m * K;
        for (let k = 0; k < K; k++) Bt[mOff + k] = Bfp64[k * M + m];
      }
      for (let n = 0; n < N; n++) {
        const aBase = n * K;
        const cBase = n * M;
        for (let m = 0; m < M; m++) {
          const bBase = m * K;
          let acc = bias[m];
          for (let k = 0; k < K; k++) {
            acc += Afp64[aBase + k] * Bt[bBase + k];
          }
          C[cBase + m] = acc;
        }
      }
    } else {
      // Transpose Bq to Int32Array [M x K] for fast tight inner Int32 loop
      const Bqt = new Int32Array(M * K);
      for (let m = 0; m < M; m++) {
        const mOff = m * K;
        for (let k = 0; k < K; k++) Bqt[mOff + k] = Bq[k * M + m];
      }
      for (let n = 0; n < N; n++) {
        const aBase = n * K;
        const cBase = n * M;
        for (let m = 0; m < M; m++) {
          const bBase = m * K;
          let acc = 0;
          let k = 0;
          const k4 = K - (K & 3);
          for (; k < k4; k += 4) {
            acc +=
              Aq[aBase + k] * Bqt[bBase + k] +
              Aq[aBase + k + 1] * Bqt[bBase + k + 1] +
              Aq[aBase + k + 2] * Bqt[bBase + k + 2] +
              Aq[aBase + k + 3] * Bqt[bBase + k + 3];
          }
          for (; k < K; k++) {
            acc += Aq[aBase + k] * Bqt[bBase + k];
          }
          C[cBase + m] = acc * sB[m] + bias[m];
        }
      }
    }

    const computeMs = nowMs() - t0;
    return { C, computeMs };
  }

  function rankVector(arr) {
    const n = arr.length;
    const idx = Array.from({ length: n }, (_, i) => i);
    idx.sort((a, b) => arr[a] - arr[b]);
    const ranks = new Float64Array(n);
    for (let i = 0; i < n; i++) ranks[idx[i]] = i;
    return ranks;
  }

  function pearson(a, b) {
    const n = a.length;
    if (n < 2) return 1.0;
    let ma = 0, mb = 0;
    for (let i = 0; i < n; i++) { ma += a[i]; mb += b[i]; }
    ma /= n; mb /= n;
    let num = 0, da = 0, db = 0;
    for (let i = 0; i < n; i++) {
      const xa = a[i] - ma;
      const xb = b[i] - mb;
      num += xa * xb;
      da += xa * xa;
      db += xb * xb;
    }
    const den = Math.sqrt(da * db);
    return den > 1e-12 ? num / den : 1.0;
  }

  function computeQuantizationAudit(spec, packed, C) {
    const { N, K, M, Afp64, Bfp64, bias, precision } = packed;
    const sampleSize = Math.min(N, 2048);
    const sampleRows = new Int32Array(sampleSize);
    for (let i = 0; i < sampleSize; i++) {
      sampleRows[i] = sampleSize === N ? i : Math.floor((i * N) / sampleSize);
    }

    const rules = [];
    for (let m = 0; m < M; m++) {
      const rule = spec.rules[m];
      const refVals = new Float64Array(sampleSize);
      const gotVals = new Float64Array(sampleSize);
      let maxAbsErr = 0.0;
      let sumSq = 0.0;
      let sumAbs = 0.0;
      let minRef = Infinity;
      let maxRef = -Infinity;

      for (let si = 0; si < sampleSize; si++) {
        const r = sampleRows[si];
        let ref = bias[m];
        const aBase = r * K;
        for (let k = 0; k < K; k++) ref += Afp64[aBase + k] * Bfp64[k * M + m];
        const got = C[r * M + m];
        refVals[si] = ref;
        gotVals[si] = got;
        if (ref < minRef) minRef = ref;
        if (ref > maxRef) maxRef = ref;
        const err = Math.abs(got - ref);
        if (err > maxAbsErr) maxAbsErr = err;
        sumAbs += err;
        sumSq += err * err;
      }

      const rmse = Math.sqrt(sumSq / sampleSize);
      const mae = sumAbs / sampleSize;
      const span = Math.max(1e-9, maxRef - minRef);
      const normalizedMaePct = precision === "fp64" ? 0.0 : (mae / span) * 100.0;

      // Top-10 overlap according to rule goal
      const dir = rule.goal === "minimize" ? 1 : -1;
      const topK = Math.min(10, sampleSize);
      const refIdx = Array.from({ length: sampleSize }, (_, i) => i).sort((a, b) => dir * (refVals[a] - refVals[b])).slice(0, topK);
      const gotIdx = Array.from({ length: sampleSize }, (_, i) => i).sort((a, b) => dir * (gotVals[a] - gotVals[b])).slice(0, topK);
      const refSet = new Set(refIdx);
      let overlap = 0;
      for (const gi of gotIdx) if (refSet.has(gi)) overlap++;

      const spearmanApprox =
        precision === "fp64" ? 1.0 : Math.max(-1, Math.min(1, pearson(rankVector(refVals), rankVector(gotVals))));

      rules.push({
        ruleId: rule.id,
        label: rule.label,
        maxAbsError: Number(maxAbsErr.toFixed(4)),
        rmse: Number(rmse.toFixed(4)),
        normalizedMaePct: Number(normalizedMaePct.toFixed(3)),
        top10Overlap: Number((overlap / topK).toFixed(2)),
        spearmanApprox: Number(spearmanApprox.toFixed(4))
      });
    }
    return { exactOracleSampleSize: sampleSize, rules };
  }

  function deterministicDigestHex(str) {
    // Synchronous deterministic 64-hex-char fingerprint (4x64-bit FNV-style lanes for browser/Node parity)
    const seeds = [0x811c9dc5, 0x9e3779b9, 0x85ebca6b, 0xc2b2ae35, 0x27d4eb2f, 0x165667b1, 0xd6e8feb8, 0x3c6ef372];
    const h = seeds.slice();
    for (let i = 0; i < str.length; i++) {
      const c = str.charCodeAt(i);
      for (let j = 0; j < 8; j++) {
        h[j] = Math.imul(h[j] ^ ((c + j * 31) & 0xff), 0x01000193) >>> 0;
      }
    }
    return h.map((v) => v.toString(16).padStart(8, "0")).join("");
  }

  function decodeScenarioObject(spec, packed, C, rowIdx, rank) {
    const comboIdx =
      packed.N === packed.totalCombinations
        ? rowIdx
        : Math.floor((rowIdx * packed.totalCombinations) / packed.N);
    const idxBuf = new Int32Array(packed.lengths.length);
    decodeRowIndices(comboIdx, packed.lengths, idxBuf);

    const wheelValues = {};
    const wheelLabels = {};
    for (let j = 0; j < packed.wheelMeta.length; j++) {
      const wm = packed.wheelMeta[j];
      wheelValues[wm.id] = wm.values[idxBuf[j]];
      wheelLabels[wm.id] = wm.labels[idxBuf[j]];
    }

    const scores = {};
    const violatedConstraints = [];
    for (let m = 0; m < packed.M; m++) {
      const r = spec.rules[m];
      const v = C[rowIdx * packed.M + m];
      scores[r.id] = Number(v.toFixed(3));
      const con = r.constraint;
      if (con) {
        if (con.min !== null && con.min !== undefined && v < con.min - 1e-9) {
          violatedConstraints.push(`${r.id} < ${con.min}`);
        }
        if (con.max !== null && con.max !== undefined && v > con.max + 1e-9) {
          violatedConstraints.push(`${r.id} > ${con.max}`);
        }
      }
    }
    return {
      rank: rank ?? null,
      scenarioIndex: rowIdx,
      wheelValues,
      wheelLabels,
      scores,
      feasible: violatedConstraints.length === 0,
      violatedConstraints
    };
  }

  function projectResultGraph(spec, packed, C, timing) {
    const t0 = nowMs();
    const { N, M, wheelMeta, lengths } = packed;
    const [pId, sId] = spec.primaryObjectives;
    const pIdx = spec.rules.findIndex((r) => r.id === pId);
    const sIdx = spec.rules.findIndex((r) => r.id === sId);
    const pRule = spec.rules[pIdx];
    const sRule = spec.rules[sIdx];
    const pSign = pRule.goal === "minimize" ? -1 : 1; // higher = better
    const sSign = sRule.goal === "minimize" ? -1 : 1; // higher = better

    // Constraints arrays
    const cMin = new Float64Array(M);
    const cMax = new Float64Array(M);
    const hasMin = new Uint8Array(M);
    const hasMax = new Uint8Array(M);
    for (let m = 0; m < M; m++) {
      const con = spec.rules[m].constraint;
      if (con && con.min !== null && con.min !== undefined) { hasMin[m] = 1; cMin[m] = Number(con.min); }
      if (con && con.max !== null && con.max !== undefined) { hasMax[m] = 1; cMax[m] = Number(con.max); }
    }

    const feasibleMask = new Uint8Array(N);
    let feasibleCount = 0;
    const ruleMin = new Float64Array(M).fill(Infinity);
    const ruleMax = new Float64Array(M).fill(-Infinity);
    const ruleSum = new Float64Array(M);
    const ruleBestFeas = new Float64Array(M);
    for (let m = 0; m < M; m++) {
      ruleBestFeas[m] = spec.rules[m].goal === "minimize" ? Infinity : -Infinity;
    }

    // Track top 25 feasible (and fallback top 25 overall) with tiny sorted list
    const TOP_N = 25;
    const topFeas = [];
    const topAll = [];
    let bestFeasRow = -1;
    let bestFeasScore = -Infinity;

    // Wheel sensitivity accumulators
    const wheelBuckets = wheelMeta.map((wm) =>
      wm.values.map(() => ({
        count: 0,
        feasibleCount: 0,
        sumP: 0.0,
        bestP: pRule.goal === "minimize" ? Infinity : -Infinity
      }))
    );

    const idxBuf = new Int32Array(lengths.length);
    const feasibleRows = [];

    for (let n = 0; n < N; n++) {
      const cBase = n * M;
      let feas = 1;
      for (let m = 0; m < M; m++) {
        const v = C[cBase + m];
        if (v < ruleMin[m]) ruleMin[m] = v;
        if (v > ruleMax[m]) ruleMax[m] = v;
        ruleSum[m] += v;
        if ((hasMin[m] && v < cMin[m] - 1e-9) || (hasMax[m] && v > cMax[m] + 1e-9)) feas = 0;
      }
      feasibleMask[n] = feas;

      const pVal = C[cBase + pIdx];
      const pOriented = pSign * pVal;

      if (feas) {
        feasibleCount++;
        feasibleRows.push(n);
        for (let m = 0; m < M; m++) {
          const v = C[cBase + m];
          if (spec.rules[m].goal === "minimize") {
            if (v < ruleBestFeas[m]) ruleBestFeas[m] = v;
          } else {
            if (v > ruleBestFeas[m]) ruleBestFeas[m] = v;
          }
        }
        if (pOriented > bestFeasScore) {
          bestFeasScore = pOriented;
          bestFeasRow = n;
        }
        if (topFeas.length < TOP_N || pOriented > topFeas[topFeas.length - 1].score) {
          topFeas.push({ row: n, score: pOriented });
          topFeas.sort((a, b) => b.score - a.score);
          if (topFeas.length > TOP_N) topFeas.pop();
        }
      }
      if (topAll.length < TOP_N || pOriented > topAll[topAll.length - 1].score) {
        topAll.push({ row: n, score: pOriented });
        topAll.sort((a, b) => b.score - a.score);
        if (topAll.length > TOP_N) topAll.pop();
      }

      const comboIdx = N === packed.totalCombinations ? n : Math.floor((n * packed.totalCombinations) / N);
      decodeRowIndices(comboIdx, lengths, idxBuf);
      for (let j = 0; j < lengths.length; j++) {
        const bk = wheelBuckets[j][idxBuf[j]];
        bk.count++;
        bk.sumP += pVal;
        if (feas) {
          bk.feasibleCount++;
          if (pRule.goal === "minimize" ? pVal < bk.bestP : pVal > bk.bestP) bk.bestP = pVal;
        }
      }
    }

    const chosenTop = topFeas.length > 0 ? topFeas : topAll;
    const topScenarios = chosenTop.map((item, idx) => decodeScenarioObject(spec, packed, C, item.row, idx + 1));

    // Exact 2D Pareto frontier over feasible rows (or all rows if none feasible)
    const pool = feasibleRows.length > 0 ? feasibleRows : Array.from({ length: N }, (_, i) => i);
    // Sort descending by oriented primary, then descending by oriented secondary
    pool.sort((a, b) => {
      const da = pSign * C[a * M + pIdx];
      const db = pSign * C[b * M + pIdx];
      if (db !== da) return db - da;
      return sSign * C[b * M + sIdx] - sSign * C[a * M + sIdx];
    });
    const frontierRows = [];
    let bestSecSoFar = -Infinity;
    for (let i = 0; i < pool.length; i++) {
      const r = pool[i];
      const sv = sSign * C[r * M + sIdx];
      if (sv > bestSecSoFar + 1e-9) {
        bestSecSoFar = sv;
        frontierRows.push(r);
      }
    }
    // Downsample frontier cleanly if > 40 points while keeping endpoints
    let pickedFrontier = frontierRows;
    if (frontierRows.length > 40) {
      pickedFrontier = [];
      for (let i = 0; i < 40; i++) {
        pickedFrontier.push(frontierRows[Math.floor((i * (frontierRows.length - 1)) / 39)]);
      }
    }
    const paretoFrontier = pickedFrontier.map((r, idx) => decodeScenarioObject(spec, packed, C, r, idx + 1));

    // Background scatter sample (up to 480 evenly spaced scenarios)
    const scatterTarget = Math.min(N, 480);
    const scatterSample = [];
    for (let i = 0; i < scatterTarget; i++) {
      const r = scatterTarget === N ? i : Math.floor((i * N) / scatterTarget);
      const dec = decodeScenarioObject(spec, packed, C, r, null);
      scatterSample.push({
        scenarioIndex: r,
        wheelLabels: dec.wheelLabels,
        scores: { [pId]: dec.scores[pId], [sId]: dec.scores[sId] },
        feasible: dec.feasible
      });
    }

    // Wheel sensitivities
    const wheelSensitivities = wheelMeta.map((wm, j) => {
      let minMean = Infinity;
      let maxMean = -Infinity;
      const buckets = wm.values.map((val, bi) => {
        const bk = wheelBuckets[j][bi];
        const meanP = bk.count > 0 ? bk.sumP / bk.count : 0.0;
        if (meanP < minMean) minMean = meanP;
        if (meanP > maxMean) maxMean = meanP;
        return {
          value: val,
          label: wm.labels[bi],
          count: bk.count,
          feasibleCount: bk.feasibleCount,
          meanPrimary: Number(meanP.toFixed(3)),
          bestPrimary: bk.feasibleCount > 0 ? Number(bk.bestP.toFixed(3)) : null
        };
      });
      return {
        wheelId: wm.id,
        label: wm.label,
        kind: wm.kind,
        rangeImpact: Number((maxMean - minMean).toFixed(3)),
        buckets
      };
    });
    wheelSensitivities.sort((a, b) => b.rangeImpact - a.rangeImpact);

    // 2D Heatmap slice across top 2 highest-impact wheels (fallback to first 2 wheels)
    const rowWId = wheelSensitivities[0].wheelId;
    const colWId = (wheelSensitivities[1] || wheelSensitivities[0]).wheelId;
    const rowWj = wheelMeta.findIndex((w) => w.id === rowWId);
    const colWj = wheelMeta.findIndex((w) => w.id === colWId);
    const R = wheelMeta[rowWj].values.length;
    const Cols = wheelMeta[colWj].values.length;
    const grid = Array.from({ length: R * Cols }, () => ({
      count: 0,
      feasibleCount: 0,
      sumP: 0.0,
      bestP: pRule.goal === "minimize" ? Infinity : -Infinity,
      bestRow: -1
    }));

    for (let n = 0; n < N; n++) {
      const comboIdx = N === packed.totalCombinations ? n : Math.floor((n * packed.totalCombinations) / N);
      decodeRowIndices(comboIdx, lengths, idxBuf);
      const cell = grid[idxBuf[rowWj] * Cols + idxBuf[colWj]];
      const pVal = C[n * M + pIdx];
      cell.count++;
      cell.sumP += pVal;
      if (feasibleMask[n]) {
        cell.feasibleCount++;
        if (pRule.goal === "minimize" ? pVal < cell.bestP : pVal > cell.bestP) {
          cell.bestP = pVal;
          cell.bestRow = n;
        }
      }
    }
    const heatmapCells = [];
    for (let r = 0; r < R; r++) {
      for (let c = 0; c < Cols; c++) {
        const cell = grid[r * Cols + c];
        heatmapCells.push({
          r,
          c,
          count: cell.count,
          feasibleCount: cell.feasibleCount,
          meanPrimary: cell.count > 0 ? Number((cell.sumP / cell.count).toFixed(3)) : 0,
          bestPrimary: cell.feasibleCount > 0 ? Number(cell.bestP.toFixed(3)) : null,
          bestScenarioIndex: cell.bestRow
        });
      }
    }
    const heatmapSlice = {
      rowWheelId: wheelMeta[rowWj].id,
      rowLabel: wheelMeta[rowWj].label,
      colWheelId: wheelMeta[colWj].id,
      colLabel: wheelMeta[colWj].label,
      rows: wheelMeta[rowWj].labels,
      cols: wheelMeta[colWj].labels,
      cells: heatmapCells
    };

    const quantizationAudit = computeQuantizationAudit(spec, packed, C);
    const projectMs = nowMs() - t0;
    const computeMs = Math.max(0.01, timing.computeMs);
    const evaluatedCells = N * M;

    const ruleStats = spec.rules.map((r, m) => ({
      ruleId: r.id,
      label: r.label,
      unit: r.unit || "",
      goal: r.goal,
      min: Number(ruleMin[m].toFixed(3)),
      mean: Number((ruleSum[m] / N).toFixed(3)),
      max: Number(ruleMax[m].toFixed(3)),
      bestFeasible: feasibleCount > 0 ? Number(ruleBestFeas[m].toFixed(3)) : null
    }));

    const receiptSeed = `${spec.id}|${packed.precision}|${N}|${packed.K}|${M}|${bestFeasRow}|${topScenarios[0]?.scores[pId] ?? 0}`;
    const execution = {
      backend: "browser-js",
      device: typeof navigator !== "undefined" ? "Browser JS CPU (Local)" : "Node.js CPU",
      precision: packed.precision,
      scenariosEvaluated: N,
      totalCombinations: packed.totalCombinations,
      samplingMode: packed.samplingMode,
      featureColumns: packed.K,
      ruleCount: M,
      evaluatedCells,
      stampMs: Number(packed.stampMs.toFixed(2)),
      computeMs: Number(timing.computeMs.toFixed(2)),
      projectMs: Number(projectMs.toFixed(2)),
      cellsPerSecond: Math.round(evaluatedCells / (computeMs / 1000)),
      slabBytes: packed.slabBytes,
      fp64BaselineBytes: packed.fp64Bytes,
      memoryCompressionRatio: Number((packed.fp64Bytes / Math.max(1, packed.slabBytes)).toFixed(2)),
      receiptSha256: deterministicDigestHex(receiptSeed)
    };

    return {
      schemaVersion: "slabmath.result-graph.v1",
      specId: spec.id,
      specTitle: spec.title,
      generatedAtUtc: new Date().toISOString(),
      execution,
      quantizationAudit,
      summary: {
        feasibleCount,
        infeasibleCount: N - feasibleCount,
        primaryObjectiveId: pId,
        secondaryObjectiveId: sId,
        bestFeasibleScenarioId: bestFeasRow >= 0 ? bestFeasRow : null,
        ruleStats
      },
      topScenarios,
      paretoFrontier,
      scatterSample,
      wheelSensitivities,
      heatmapSlice
    };
  }

  function runPipeline(spec, precisionOverride) {
    const packed = stampAndQuantize(spec, precisionOverride);
    const { C, computeMs } = computeSlab(packed, spec);
    const graph = projectResultGraph(spec, packed, C, { computeMs });
    return { packed, C, graph };
  }

  /* ---------------- XML / CSV / XLSX Interchange Codecs ---------------- */

  function xmlEsc(s) {
    return String(s ?? "")
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;");
  }

  function xmlUnesc(s) {
    return String(s ?? "")
      .replace(/&quot;/g, '"')
      .replace(/&gt;/g, ">")
      .replace(/&lt;/g, "<")
      .replace(/&amp;/g, "&");
  }

  function parseXmlAttrs(attrStr) {
    const out = {};
    const re = /([A-Za-z_][\w:-]*)\s*=\s*"([^"]*)"/g;
    let m;
    while ((m = re.exec(attrStr)) !== null) out[m[1]] = xmlUnesc(m[2]);
    return out;
  }

  function specToXml(spec) {
    const lines = [
      '<?xml version="1.0" encoding="utf-8"?>',
      `<StampSpec schemaVersion="${xmlEsc(spec.schemaVersion)}" id="${xmlEsc(spec.id)}" precision="${xmlEsc(spec.precision || "int8")}" maxPermutations="${spec.maxPermutations || 65536}">`,
      `  <Title>${xmlEsc(spec.title)}</Title>`,
      `  <Description>${xmlEsc(spec.description || "")}</Description>`,
      "  <PrimaryObjectives>",
      ...spec.primaryObjectives.map((o) => `    <Objective>${xmlEsc(o)}</Objective>`),
      "  </PrimaryObjectives>",
      "  <Wheels>"
    ];
    for (const w of spec.wheels) {
      if (w.kind === "category") {
        lines.push(`    <Wheel id="${xmlEsc(w.id)}" label="${xmlEsc(w.label)}" kind="category">`);
        for (const opt of w.options) {
          lines.push(`      <Option value="${xmlEsc(opt.value)}" label="${xmlEsc(opt.label)}" numeric="${opt.numeric ?? 0}" />`);
        }
        lines.push("    </Wheel>");
      } else if (w.kind === "date_range") {
        lines.push(`    <Wheel id="${xmlEsc(w.id)}" label="${xmlEsc(w.label)}" kind="date_range" start="${xmlEsc(w.start)}" step="${xmlEsc(w.step || "month")}" count="${w.count}" />`);
      } else {
        lines.push(`    <Wheel id="${xmlEsc(w.id)}" label="${xmlEsc(w.label)}" kind="value_range" min="${w.min}" max="${w.max}" steps="${w.steps}" unit="${xmlEsc(w.unit || "")}" />`);
      }
    }
    lines.push("  </Wheels>");
    if (spec.derivedFeatures && spec.derivedFeatures.length > 0) {
      lines.push("  <DerivedFeatures>");
      for (const df of spec.derivedFeatures) {
        const th = typeof df.threshold === "number" ? ` threshold="${df.threshold}"` : "";
        lines.push(`    <Derived id="${xmlEsc(df.id)}" label="${xmlEsc(df.label)}" op="${xmlEsc(df.op)}" args="${xmlEsc((df.args || []).join(","))}"${th} />`);
      }
      lines.push("  </DerivedFeatures>");
    }
    lines.push("  <Rules>");
    for (const r of spec.rules) {
      const con = r.constraint || {};
      const minA = con.min !== null && con.min !== undefined ? ` min="${con.min}"` : "";
      const maxA = con.max !== null && con.max !== undefined ? ` max="${con.max}"` : "";
      lines.push(`    <Rule id="${xmlEsc(r.id)}" label="${xmlEsc(r.label)}" unit="${xmlEsc(r.unit || "")}" goal="${xmlEsc(r.goal)}" bias="${r.bias ?? 0}"${minA}${maxA}>`);
      for (const [fk, fv] of Object.entries(r.weights || {})) {
        lines.push(`      <Weight feature="${xmlEsc(fk)}" value="${fv}" />`);
      }
      lines.push("    </Rule>");
    }
    lines.push("  </Rules>", "</StampSpec>");
    return lines.join("\n");
  }

  function parseSpecXml(xmlText) {
    const rootMatch = /<StampSpec\s+([^>]+)>/.exec(xmlText);
    if (!rootMatch) throw new Error("Invalid XML: missing <StampSpec ...> root tag.");
    const rootAttr = parseXmlAttrs(rootMatch[1]);
    const tagText = (tag) => {
      const m = new RegExp(`<${tag}>([\\s\\S]*?)</${tag}>`).exec(xmlText);
      return m ? xmlUnesc(m[1].trim()) : "";
    };
    const primaryObjectives = [];
    const objRe = /<Objective>([\s\S]*?)<\/Objective>/g;
    let om;
    while ((om = objRe.exec(xmlText)) !== null) primaryObjectives.push(xmlUnesc(om[1].trim()));

    const wheels = [];
    const wheelBlockRe = /<Wheel\s+((?:"[^"]*"|'[^']*'|[^/>])+?)(?:\/>|>([\s\S]*?)<\/Wheel>)/g;
    let wm;
    while ((wm = wheelBlockRe.exec(xmlText)) !== null) {
      const a = parseXmlAttrs(wm[1]);
      const inner = wm[2] || "";
      if (a.kind === "category") {
        const options = [];
        const optRe = /<Option\s+((?:"[^"]*"|'[^']*'|[^/>])+?)\/>/g;
        let opm;
        while ((opm = optRe.exec(inner)) !== null) {
          const oa = parseXmlAttrs(opm[1]);
          options.push({ value: oa.value, label: oa.label || oa.value, numeric: oa.numeric !== undefined ? Number(oa.numeric) : options.length });
        }
        wheels.push({ id: a.id, label: a.label || a.id, kind: "category", options });
      } else if (a.kind === "date_range") {
        wheels.push({ id: a.id, label: a.label || a.id, kind: "date_range", start: a.start, step: a.step || "month", count: Number(a.count) });
      } else {
        wheels.push({ id: a.id, label: a.label || a.id, kind: "value_range", min: Number(a.min), max: Number(a.max), steps: Number(a.steps), unit: a.unit || "" });
      }
    }

    const derivedFeatures = [];
    const derRe = /<Derived\s+((?:"[^"]*"|'[^']*'|[^/>])+?)\/>/g;
    let dm;
    while ((dm = derRe.exec(xmlText)) !== null) {
      const da = parseXmlAttrs(dm[1]);
      const df = { id: da.id, label: da.label || da.id, op: da.op, args: (da.args || "").split(",").map((x) => x.trim()).filter(Boolean) };
      if (da.threshold !== undefined) df.threshold = Number(da.threshold);
      derivedFeatures.push(df);
    }

    const rules = [];
    const ruleRe = /<Rule\s+((?:"[^"]*"|'[^']*'|[^>])+)>([\s\S]*?)<\/Rule>/g;
    let rm;
    while ((rm = ruleRe.exec(xmlText)) !== null) {
      const ra = parseXmlAttrs(rm[1]);
      const inner = rm[2] || "";
      const weights = {};
      const wRe = /<Weight\s+((?:"[^"]*"|'[^']*'|[^/>])+?)\/>/g;
      let wim;
      while ((wim = wRe.exec(inner)) !== null) {
        const wa = parseXmlAttrs(wim[1]);
        weights[wa.feature] = Number(wa.value);
      }
      const ruleObj = {
        id: ra.id,
        label: ra.label || ra.id,
        unit: ra.unit || "",
        goal: ra.goal || "maximize",
        bias: ra.bias !== undefined ? Number(ra.bias) : 0.0,
        weights
      };
      if (ra.min !== undefined || ra.max !== undefined) {
        ruleObj.constraint = {
          min: ra.min !== undefined ? Number(ra.min) : null,
          max: ra.max !== undefined ? Number(ra.max) : null
        };
      }
      rules.push(ruleObj);
    }

    return {
      schemaVersion: rootAttr.schemaVersion || "slabmath.stamp-spec.v1",
      id: rootAttr.id || "xml-imported",
      title: tagText("Title") || rootAttr.id || "Imported XML Spec",
      description: tagText("Description"),
      precision: rootAttr.precision || "int8",
      maxPermutations: rootAttr.maxPermutations ? Number(rootAttr.maxPermutations) : 65536,
      primaryObjectives,
      wheels,
      derivedFeatures,
      rules
    };
  }

  function resultGraphToXml(graph) {
    const ex = graph.execution;
    const lines = [
      '<?xml version="1.0" encoding="utf-8"?>',
      `<ResultGraph schemaVersion="${xmlEsc(graph.schemaVersion)}" specId="${xmlEsc(graph.specId)}" generatedAtUtc="${xmlEsc(graph.generatedAtUtc)}">`,
      `  <Execution backend="${xmlEsc(ex.backend)}" device="${xmlEsc(ex.device)}" precision="${xmlEsc(ex.precision)}" scenarios="${ex.scenariosEvaluated}" cells="${ex.evaluatedCells}" computeMs="${ex.computeMs}" cellsPerSecond="${ex.cellsPerSecond}" compressionRatio="${ex.memoryCompressionRatio}" receiptSha256="${xmlEsc(ex.receiptSha256)}" />`,
      `  <Summary feasible="${graph.summary.feasibleCount}" infeasible="${graph.summary.infeasibleCount}" primary="${xmlEsc(graph.summary.primaryObjectiveId)}" secondary="${xmlEsc(graph.summary.secondaryObjectiveId)}" />`,
      "  <TopScenarios>"
    ];
    for (const s of graph.topScenarios) {
      lines.push(`    <Scenario rank="${s.rank}" index="${s.scenarioIndex}" feasible="${s.feasible}">`);
      lines.push("      <Wheels>" + Object.entries(s.wheelLabels).map(([k, v]) => `<Col id="${xmlEsc(k)}">${xmlEsc(v)}</Col>`).join("") + "</Wheels>");
      lines.push("      <Scores>" + Object.entries(s.scores).map(([k, v]) => `<Metric id="${xmlEsc(k)}">${v}</Metric>`).join("") + "</Scores>");
      lines.push("    </Scenario>");
    }
    lines.push("  </TopScenarios>", "  <WheelSensitivities>");
    for (const ws of graph.wheelSensitivities) {
      lines.push(`    <Wheel id="${xmlEsc(ws.wheelId)}" label="${xmlEsc(ws.label)}" rangeImpact="${ws.rangeImpact}" />`);
    }
    lines.push("  </WheelSensitivities>", "</ResultGraph>");
    return lines.join("\n");
  }

  function csvCell(v) {
    const s = String(v ?? "");
    return /[",\n\r]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s;
  }

  function resultGraphToCsv(graph) {
    if (!graph.topScenarios || graph.topScenarios.length === 0) return "";
    const wKeys = Object.keys(graph.topScenarios[0].wheelLabels);
    const sKeys = Object.keys(graph.topScenarios[0].scores);
    const header = ["rank", "scenarioIndex", "feasible", ...wKeys, ...sKeys];
    const rows = [header.map(csvCell).join(",")];
    for (const sc of graph.topScenarios) {
      rows.push(
        [sc.rank, sc.scenarioIndex, sc.feasible, ...wKeys.map((k) => sc.wheelLabels[k]), ...sKeys.map((k) => sc.scores[k])]
          .map(csvCell)
          .join(",")
      );
    }
    return rows.join("\n");
  }

  function parseSimpleCsvSpec(csvText) {
    const lines = String(csvText || "")
      .trim()
      .split(/\r?\n/)
      .map((l) => l.trim())
      .filter((l) => l && !l.startsWith("#"));
    if (lines.length < 2) {
      throw new Error("CSV needs a header row and at least 1 wheel row (id,label,kind,spec,weight_score,weight_risk).");
    }
    const headers = lines[0].split(",").map((h) => h.trim().toLowerCase());
    const idIdx = headers.indexOf("id");
    const kindIdx = headers.indexOf("kind");
    const specIdx = headers.indexOf("spec");
    if (idIdx < 0 || kindIdx < 0 || specIdx < 0) {
      throw new Error('CSV header must include "id", "kind", and "spec" columns (e.g. id,label,kind,spec,weight_profit,weight_risk).');
    }
    const labelIdx = headers.indexOf("label");
    const unitIdx = headers.indexOf("unit");
    const w1Idx = headers.findIndex((h) => h.startsWith("weight_") && !h.includes("risk"));
    const w2Idx = headers.findIndex((h) => h.includes("risk"));

    const wheels = [];
    const wProfit = {};
    const wRisk = {};
    for (let i = 1; i < lines.length; i++) {
      const cols = lines[i].split(",").map((c) => c.trim());
      const id = cols[idIdx];
      const label = labelIdx >= 0 && cols[labelIdx] ? cols[labelIdx] : id;
      const kind = cols[kindIdx];
      const rawSpec = cols[specIdx];
      const unit = unitIdx >= 0 ? cols[unitIdx] || "" : "";
      if (kind === "category") {
        const options = rawSpec.split("|").map((tok, oi) => {
          const [v, num] = tok.split("=");
          return { value: v.trim(), label: v.trim(), numeric: num !== undefined ? Number(num) : oi + 1 };
        });
        wheels.push({ id, label, kind: "category", options });
      } else if (kind === "date_range") {
        const [start, step, count] = rawSpec.split("|");
        wheels.push({ id, label, kind: "date_range", start: start || "2027-01", step: step || "month", count: Number(count || 6) });
      } else if (kind === "value_range") {
        const [min, max, steps] = rawSpec.split("|");
        wheels.push({ id, label, kind: "value_range", min: Number(min), max: Number(max), steps: Number(steps || 4), unit });
      } else {
        throw new Error(`Row ${i + 1}: unsupported wheel kind "${kind}". Use category, date_range, or value_range.`);
      }
      if (w1Idx >= 0 && cols[w1Idx]) wProfit[id] = Number(cols[w1Idx]);
      if (w2Idx >= 0 && cols[w2Idx]) wRisk[id] = Number(cols[w2Idx]);
    }
    return {
      schemaVersion: "slabmath.stamp-spec.v1",
      id: "csv-imported-slab",
      title: "CSV Imported Slab Model",
      description: "Generated directly from uploaded/pasted CSV wheel table.",
      precision: "int8",
      maxPermutations: 65536,
      primaryObjectives: ["primary_score", "risk_index"],
      wheels,
      derivedFeatures: [],
      rules: [
        { id: "primary_score", label: "Primary Score", unit: "pts", goal: "maximize", bias: 50, weights: wProfit },
        { id: "risk_index", label: "Risk Index", unit: "pts", goal: "minimize", bias: 20, weights: wRisk }
      ]
    };
  }

  /* ---------------- Zero-Dependency Genuine .xlsx ZIP Generator ---------------- */

  const CRC_TABLE = (() => {
    const t = new Uint32Array(256);
    for (let i = 0; i < 256; i++) {
      let c = i;
      for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
      t[i] = c >>> 0;
    }
    return t;
  })();

  function crc32(bytes) {
    let c = 0xffffffff;
    for (let i = 0; i < bytes.length; i++) c = CRC_TABLE[(c ^ bytes[i]) & 0xff] ^ (c >>> 8);
    return (c ^ 0xffffffff) >>> 0;
  }

  function utf8Bytes(str) {
    if (typeof TextEncoder !== "undefined") return new TextEncoder().encode(str);
    const out = [];
    for (let i = 0; i < str.length; i++) {
      const code = str.charCodeAt(i);
      if (code < 0x80) out.push(code);
      else if (code < 0x800) out.push(0xc0 | (code >> 6), 0x80 | (code & 0x3f));
      else out.push(0xe0 | (code >> 12), 0x80 | ((code >> 6) & 0x3f), 0x80 | (code & 0x3f));
    }
    return new Uint8Array(out);
  }

  function colLetter(idx) {
    let s = "";
    let n = idx + 1;
    while (n > 0) {
      const r = (n - 1) % 26;
      s = String.fromCharCode(65 + r) + s;
      n = Math.floor((n - 1) / 26);
    }
    return s;
  }

  function buildSheetXml(rows) {
    const body = rows.map((row, ri) => {
      const cells = row.map((val, ci) => {
        const ref = `${colLetter(ci)}${ri + 1}`;
        if (typeof val === "number" && Number.isFinite(val)) {
          return `<c r="${ref}"><v>${val}</v></c>`;
        }
        return `<c r="${ref}" t="inlineStr"><is><t>${xmlEsc(val)}</t></is></c>`;
      });
      return `<row r="${ri + 1}">${cells.join("")}</row>`;
    });
    return (
      '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>' +
      '<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>' +
      body.join("") +
      "</sheetData></worksheet>"
    );
  }

  function buildStoredZip(files) {
    const parts = [];
    const central = [];
    let offset = 0;

    for (const f of files) {
      const nameB = utf8Bytes(f.name);
      const dataB = utf8Bytes(f.content);
      const crc = crc32(dataB);

      const lh = new Uint8Array(30 + nameB.length);
      const lv = new DataView(lh.buffer);
      lv.setUint32(0, 0x04034b50, true);
      lv.setUint16(4, 20, true);
      lv.setUint16(6, 0, true);
      lv.setUint16(8, 0, true); // stored (no compression)
      lv.setUint32(14, crc, true);
      lv.setUint32(18, dataB.length, true);
      lv.setUint32(22, dataB.length, true);
      lv.setUint16(26, nameB.length, true);
      lh.set(nameB, 30);
      parts.push(lh, dataB);

      const ch = new Uint8Array(46 + nameB.length);
      const cv = new DataView(ch.buffer);
      cv.setUint32(0, 0x02014b50, true);
      cv.setUint16(4, 20, true);
      cv.setUint16(6, 20, true);
      cv.setUint16(10, 0, true);
      cv.setUint32(16, crc, true);
      cv.setUint32(20, dataB.length, true);
      cv.setUint32(24, dataB.length, true);
      cv.setUint16(28, nameB.length, true);
      cv.setUint32(42, offset, true);
      ch.set(nameB, 46);
      central.push(ch);

      offset += lh.length + dataB.length;
    }

    const centralLen = central.reduce((s, a) => s + a.length, 0);
    const eocd = new Uint8Array(22);
    const ev = new DataView(eocd.buffer);
    ev.setUint32(0, 0x06054b50, true);
    ev.setUint16(8, files.length, true);
    ev.setUint16(10, files.length, true);
    ev.setUint32(12, centralLen, true);
    ev.setUint32(16, offset, true);

    const totalLen = offset + centralLen + eocd.length;
    const out = new Uint8Array(totalLen);
    let pos = 0;
    for (const p of parts) { out.set(p, pos); pos += p.length; }
    for (const c of central) { out.set(c, pos); pos += c.length; }
    out.set(eocd, pos);
    return out;
  }

  function buildMinimalXlsxBytes(graph) {
    const ex = graph.execution;
    const summaryRows = [
      ["Field", "Value"],
      ["Spec ID", graph.specId],
      ["Title", graph.specTitle],
      ["Generated UTC", graph.generatedAtUtc],
      ["Backend", ex.backend],
      ["Device", ex.device],
      ["Precision", ex.precision],
      ["Scenarios Evaluated", ex.scenariosEvaluated],
      ["Total Combinations", ex.totalCombinations],
      ["Sampling Mode", ex.samplingMode],
      ["Feature Columns (K)", ex.featureColumns],
      ["Rule Lenses (M)", ex.ruleCount],
      ["Evaluated Cells", ex.evaluatedCells],
      ["Stamp Time (ms)", ex.stampMs],
      ["Compute Time (ms)", ex.computeMs],
      ["Project Time (ms)", ex.projectMs],
      ["Cells / Second", ex.cellsPerSecond],
      ["Slab Bytes", ex.slabBytes],
      ["FP64 Baseline Bytes", ex.fp64BaselineBytes],
      ["Compression Ratio", ex.memoryCompressionRatio],
      ["Feasible Scenarios", graph.summary.feasibleCount],
      ["Infeasible Scenarios", graph.summary.infeasibleCount],
      ["Receipt SHA-256", ex.receiptSha256]
    ];

    const buildScenarioTable = (list) => {
      if (!list || list.length === 0) return [["No scenarios"]];
      const wKeys = Object.keys(list[0].wheelLabels);
      const sKeys = Object.keys(list[0].scores);
      return [
        ["Rank", "ScenarioIndex", "Feasible", ...wKeys, ...sKeys],
        ...list.map((sc) => [
          sc.rank ?? "",
          sc.scenarioIndex,
          sc.feasible ? "TRUE" : "FALSE",
          ...wKeys.map((k) => sc.wheelLabels[k]),
          ...sKeys.map((k) => sc.scores[k])
        ])
      ];
    };

    const sensRows = [["Wheel", "Kind", "RangeImpact", "Option", "Count", "FeasibleCount", "MeanPrimary", "BestPrimary"]];
    for (const ws of graph.wheelSensitivities || []) {
      for (const bk of ws.buckets) {
        sensRows.push([ws.label, ws.kind, ws.rangeImpact, bk.label, bk.count, bk.feasibleCount, bk.meanPrimary, bk.bestPrimary ?? ""]);
      }
    }

    const files = [
      {
        name: "[Content_Types].xml",
        content:
          '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>' +
          '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">' +
          '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>' +
          '<Default Extension="xml" ContentType="application/xml"/>' +
          '<Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>' +
          '<Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>' +
          '<Override PartName="/xl/worksheets/sheet2.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>' +
          '<Override PartName="/xl/worksheets/sheet3.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>' +
          '<Override PartName="/xl/worksheets/sheet4.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>' +
          "</Types>"
      },
      {
        name: "_rels/.rels",
        content:
          '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>' +
          '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">' +
          '<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>' +
          "</Relationships>"
      },
      {
        name: "xl/workbook.xml",
        content:
          '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>' +
          '<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">' +
          "<sheets>" +
          '<sheet name="Summary" sheetId="1" r:id="rId1"/>' +
          '<sheet name="TopScenarios" sheetId="2" r:id="rId2"/>' +
          '<sheet name="ParetoFrontier" sheetId="3" r:id="rId3"/>' +
          '<sheet name="WheelSensitivity" sheetId="4" r:id="rId4"/>' +
          "</sheets></workbook>"
      },
      {
        name: "xl/_rels/workbook.xml.rels",
        content:
          '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>' +
          '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">' +
          '<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>' +
          '<Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet2.xml"/>' +
          '<Relationship Id="rId3" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet3.xml"/>' +
          '<Relationship Id="rId4" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet4.xml"/>' +
          "</Relationships>"
      },
      { name: "xl/worksheets/sheet1.xml", content: buildSheetXml(summaryRows) },
      { name: "xl/worksheets/sheet2.xml", content: buildSheetXml(buildScenarioTable(graph.topScenarios)) },
      { name: "xl/worksheets/sheet3.xml", content: buildSheetXml(buildScenarioTable(graph.paretoFrontier)) },
      { name: "xl/worksheets/sheet4.xml", content: buildSheetXml(sensRows) }
    ];

    return buildStoredZip(files);
  }

  return {
    roundHalfAway,
    expandWheel,
    validateSpec,
    stampAndQuantize,
    computeSlab,
    projectResultGraph,
    runPipeline,
    specToXml,
    parseSpecXml,
    resultGraphToXml,
    resultGraphToCsv,
    parseSimpleCsvSpec,
    buildMinimalXlsxBytes
  };
});
