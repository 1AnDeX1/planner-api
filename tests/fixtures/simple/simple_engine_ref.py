#!/usr/bin/env python3
"""
Reference implementation of SimpleForecastEngine (plan 07) and generator of simple_cases.json.

This is the single source of truth for the primitive engine's behaviour. The C# engine must reproduce
every case in simple_cases.json (ints exactly, floats with abs tolerance 1e-9).

Usage:  python3 simple_engine_ref.py            -> writes simple_cases.json next to this file
        python3 simple_engine_ref.py --smoke    -> prints a quick sanity run on a synthetic project (informational)

Pure standard library. Deterministic. Do NOT change the algorithm without updating plan 07 and the C# engine.
"""
import json, math, sys, os
from datetime import datetime, timezone, timedelta

ENGINE = "simple"
MODEL_VERSION = "simple-1.0"
NOMINAL_COVERAGE = 0.70
Q_LO, Q_MID, Q_HI = 0.15, 0.50, 0.85
HINT_FACTOR = {"less": 0.5, "normal": 1.0, "more": 2.0}
FEATURES = ["type", "labels", "components", "complexity", "text"]

DEFAULT_PARAMS = {"k": 10, "nMin": 20, "wMax": 20,
                  "omega": {"type": 1, "labels": 1, "components": 1, "complexity": 1, "text": 2},
                  "riskMediumFrom": 0.3, "riskHighFrom": 0.6}
DEFAULT_SETTINGS = {"minWeight": 0.05, "highNEff": 6.0, "highMeanSimilarity": 0.6,
                    "mediumNEff": 3.0, "mediumMeanSimilarity": 0.4}


def parse_ts(s):
    return datetime.fromisoformat(s.replace("Z", "+00:00"))


def round_half_away(x):
    r = math.floor(x)
    return int(r + 1) if (x - r) >= 0.5 else int(r)


def jaccard(a, b):
    a, b = set(a), set(b)
    u = len(a | b)
    return len(a & b) / u  # caller guarantees u > 0


def distance(req, h, omega):
    """Returns (distance or None, contributions dict, deltas)"""
    delta = {}
    # type
    if req["issueType"] and h["issueType"]:
        delta["type"] = 0.0 if req["issueType"] == h["issueType"] else 1.0
    # labels / components
    for name in ("labels", "components"):
        a, b = set(req[name]), set(h[name])
        if len(a) == 0 and len(b) == 0:
            continue
        delta[name] = 1.0 - jaccard(a, b)
    # complexity
    if req["complexity"] is not None and h["complexity"] is not None:
        delta["complexity"] = abs(req["complexity"] - h["complexity"]) / 9.0
    # text
    ta, tb = set(req["tokens"]), set(h["tokens"])
    if len(ta) > 0 and len(tb) > 0:
        delta["text"] = 1.0 - jaccard(ta, tb)
    num = 0.0
    den = 0.0
    for m in FEATURES:
        w = float(omega[m])
        if m in delta and w > 0:
            num += w * delta[m]
            den += w
    if den == 0.0:
        return 1.0, {m: None for m in FEATURES}
    d = num / den
    contrib = {}
    for m in FEATURES:
        w = float(omega[m])
        contrib[m] = (w * delta[m] / den) if (m in delta and w > 0) else None
    return d, contrib


def why_similar(req, h):
    out = []
    if req["issueType"] and h["issueType"] and req["issueType"] == h["issueType"]:
        out.append({"code": "sameType"})
    for c in sorted(set(req["components"]) & set(h["components"])):
        out.append({"code": "sharedComponent", "value": c})
    for l in sorted(set(req["labels"]) & set(h["labels"])):
        out.append({"code": "sharedLabel", "value": l})
    if req["complexity"] is not None and h["complexity"] is not None and abs(req["complexity"] - h["complexity"]) <= 1:
        out.append({"code": "similarComplexity", "value": str(h["complexity"])})
    shared = sorted(set(req["tokens"]) & set(h["tokens"]))
    if len(shared) >= 2:
        out.append({"code": "sharedTerms", "value": ",".join(shared[:5])})
    return out


def rank_key(item):
    return (item["distance"], -item["completedTs"], item["key"])


def weighted_quantiles(values_ranks_weights, qs):
    """values_ranks_weights: list of (t, rank, w_normalized). Sorted by (t asc, rank asc)."""
    items = sorted(values_ranks_weights, key=lambda x: (x[0], x[1]))
    cs = []
    s = 0.0
    for t, _, w in items:
        cs.append(s + w / 2.0)
        s += w
    out = []
    for q in qs:
        if q <= cs[0]:
            out.append(float(items[0][0]))
            continue
        if q >= cs[-1]:
            out.append(float(items[-1][0]))
            continue
        for j in range(len(items) - 1):
            if cs[j] <= q < cs[j + 1]:
                t0, t1 = items[j][0], items[j + 1][0]
                out.append(t0 + (q - cs[j]) / (cs[j + 1] - cs[j]) * (t1 - t0))
                break
    return out


def run(request, history, params, settings):
    as_of = parse_ts(request["asOf"])
    omega = params["omega"]
    excluded = set(request.get("excluded", []))
    forced = set(request.get("forced", []))
    hints = request.get("hints", {})

    # 1. pool: strict "completed before asOf"
    pool = []
    for h in history:
        ts = parse_ts(h["completedAt"])
        if not (ts < as_of):
            continue
        d, contrib = distance(request, h, omega)
        pool.append({"h": h, "key": h["key"], "distance": d, "contrib": contrib, "completedTs": ts.timestamp()})
    pool.sort(key=rank_key)

    def nearest_of(items, n=5):
        out = []
        for i, it in enumerate(items[:n]):
            out.append({"key": it["key"], "rank": i + 1, "distance": it["distance"], "similarity": 1.0 - it["distance"]})
        return out

    result = {"engine": ENGINE, "modelVersion": MODEL_VERSION, "nominalCoverage": NOMINAL_COVERAGE,
              "status": None, "abstainReason": None, "p15Minutes": None, "p50Minutes": None, "p85Minutes": None,
              "confidence": None, "effectiveAnalogCount": 0.0, "risk": None, "analogs": [], "nearest": [],
              "usableIssueCount": 0}

    if len(pool) == 0:
        result.update(status="abstained", abstainReason="noHistory")
        return result

    active = [it for it in pool if it["key"] not in excluded]
    result["usableIssueCount"] = len(active)
    if len(active) < params["nMin"]:
        result.update(status="abstained", abstainReason="tooFewIssues", nearest=nearest_of(active))
        return result

    # 2. selection: top-k of active pool + forced (not excluded)
    top_active = active[: params["k"]]
    selected_keys = {it["key"] for it in top_active}
    forced_active = [it for it in active if it["key"] in forced]
    selected_keys |= {it["key"] for it in forced_active}

    # 3. output list: top-k of the whole pool (to keep excluded visible) U selected
    shown_keys = set(selected_keys) | {it["key"] for it in pool[: params["k"]]}
    shown = [it for it in pool if it["key"] in shown_keys]   # already in rank order

    # 4. weights
    raw = {}
    for it in shown:
        if it["key"] in selected_keys:
            hint = hints.get(it["key"], "normal")
            raw[it["key"]] = max(1.0 - it["distance"], settings["minWeight"]) * HINT_FACTOR[hint]
    total = 0.0
    for it in shown:
        if it["key"] in raw:
            total += raw[it["key"]]
    sum_sq = 0.0
    norm = {}
    for it in shown:
        if it["key"] in raw:
            norm[it["key"]] = raw[it["key"]] / total
            sum_sq += raw[it["key"]] * raw[it["key"]]
    n_eff = (total * total) / sum_sq

    analogs = []
    for i, it in enumerate(shown):
        k = it["key"]
        is_sel = k in selected_keys
        analogs.append({
            "key": k, "rank": i + 1, "distance": it["distance"], "similarity": 1.0 - it["distance"],
            "weight": norm[k] if is_sel else 0.0,
            "excluded": k in excluded, "addedManually": k in forced,
            "hint": hints.get(k, "normal"),
            "activeMinutes": it["h"]["activeMinutes"],
            "whySimilar": why_similar(request, it["h"]), "contribution": it["contrib"],
        })

    # 5. quantiles
    vrw = [(it["h"]["activeMinutes"], i + 1, norm[it["key"]]) for i, it in enumerate(shown) if it["key"] in norm]
    q15, q50, q85 = weighted_quantiles(vrw, [Q_LO, Q_MID, Q_HI])
    p15 = max(1, round_half_away(q15)); p50 = max(1, round_half_away(q50)); p85 = max(1, round_half_away(q85))
    if p15 > p50: p15 = p50
    if p85 < p50: p85 = p50

    if p85 / max(p15, 1) > params["wMax"]:
        result.update(status="abstained", abstainReason="spreadTooLarge", nearest=nearest_of(active))
        return result

    # 6. confidence
    mean_sim = 0.0
    for it in shown:
        if it["key"] in norm:
            mean_sim += norm[it["key"]] * (1.0 - it["distance"])
    if n_eff >= settings["highNEff"] and mean_sim >= settings["highMeanSimilarity"]:
        conf = "high"
    elif n_eff >= settings["mediumNEff"] and mean_sim >= settings["mediumMeanSimilarity"]:
        conf = "medium"
    else:
        conf = "low"

    # 7. risk
    risk = None
    est = request.get("userEstimateMinutes")
    if est is not None:
        p = 0.0
        for it in shown:
            if it["key"] in norm:
                t = it["h"]["activeMinutes"]
                p += norm[it["key"]] * (1.0 if t > est else (0.5 if t == est else 0.0))
        level = "low" if p < params["riskMediumFrom"] else ("medium" if p < params["riskHighFrom"] else "high")
        risk = {"exceedProbability": p, "level": level}

    result.update(status="ok", p15Minutes=p15, p50Minutes=p50, p85Minutes=p85, confidence=conf,
                  effectiveAnalogCount=n_eff, risk=risk, analogs=analogs, meanSimilarity=mean_sim)
    return result


# ----------------------------------------------------------------------------------------------
# Case builders
# ----------------------------------------------------------------------------------------------
BASE = datetime(2026, 9, 1, 12, 0, tzinfo=timezone.utc)
AS_OF = "2026-10-01T00:00:00Z"


def ts(days_ago, minutes=0):
    return (BASE - timedelta(days=days_ago, minutes=-minutes)).strftime("%Y-%m-%dT%H:%M:%SZ")


def issue(key, typ, comps, labels, cx, tokens, completed, minutes, est=None):
    return {"key": key, "issueType": typ, "components": sorted(comps), "labels": sorted(labels), "complexity": cx,
            "tokens": sorted(set(tokens)), "completedAt": completed, "activeMinutes": minutes, "originalEstimateMinutes": est}


def req(typ=None, comps=(), labels=(), cx=None, tokens=(), est=None, excluded=(), hints=None, forced=(), as_of=AS_OF):
    return {"issueType": typ, "components": sorted(comps), "labels": sorted(labels), "complexity": cx,
            "tokens": sorted(set(tokens)), "userEstimateMinutes": est, "asOf": as_of,
            "excluded": sorted(excluded), "hints": hints or {}, "forced": sorted(forced)}


def themed_history(n_each=14):
    """Three themes x n_each issues; durations deterministic (no RNG): base * (0.8 + 0.05*(i%9))."""
    themes = [
        ("export", "story", ["export"], ["csv", "excel"], 5, ["export", "report", "csv", "large", "files", "download"], 360),
        ("auth", "bug", ["auth"], ["login", "token"], 3, ["login", "token", "redirect", "session", "refresh", "fix"], 120),
        ("billing", "task", ["billing"], ["invoice", "tax"], 6, ["invoice", "tax", "payment", "currency", "report", "rounding"], 600),
    ]
    out = []
    n = 0
    for ti, (name, typ, comps, labels, cx, toks, base) in enumerate(themes):
        for i in range(n_each):
            n += 1
            minutes = int(round(base * (0.8 + 0.05 * (i % 9))))
            cxi = max(1, min(10, cx + (i % 3) - 1))
            tk = toks[: 3 + (i % 4)] + [f"w{ti}{i}"]
            out.append(issue(f"P-{n:03d}", typ, comps if i % 5 else comps + ["shared"], labels[: 1 + (i % 2)], cxi, tk,
                             ts(200 - n * 3), minutes, est=int(minutes * 0.8)))
    return out


def baseline_keys(request, history, params=None):
    """Keys of the output list (rank order) for the request without user actions."""
    p = json.loads(json.dumps(DEFAULT_PARAMS)); p.update(params or {})
    r = dict(request); r["excluded"] = []; r["hints"] = {}; r["forced"] = []
    return [a["key"] for a in run(r, history, p, DEFAULT_SETTINGS)["analogs"]]


def case(name, desc, request, history, params=None, settings=None):
    p = json.loads(json.dumps(DEFAULT_PARAMS)); p.update(params or {})
    if params and "omega" in params:
        p["omega"] = params["omega"]
    s = dict(DEFAULT_SETTINGS); s.update(settings or {})
    exp = run(request, history, p, s)
    return {"name": name, "description": desc, "parameters": p, "settings": s, "request": request,
            "history": history, "expected": exp}


def build_cases():
    cases = []
    H = themed_history()

    # 1 typical
    cases.append(case("ok_typical", "Request matches the 'export' theme; 42-issue history; estimate given.",
                      req("story", ["export"], ["csv"], 5, ["export", "report", "csv", "large", "files"], est=300), H))
    # 2 no history
    cases.append(case("no_history", "Empty history.", req("story", ["export"], [], 5, ["export"]), []))
    # 3 only future issues
    fut = [issue(f"F-{i}", "story", ["export"], [], 5, ["export"], "2026-10-02T00:00:00Z", 100) for i in range(30)]
    cases.append(case("no_history_only_future", "All issues completed at/after asOf -> noHistory (no future leakage).",
                      req("story", ["export"], [], 5, ["export"]), fut))
    # 4 too few
    cases.append(case("too_few_issues", "15 usable issues < nMin=20 -> abstain with 5 nearest.",
                      req("story", ["export"], ["csv"], 5, ["export", "csv"]), H[:15]))
    # 5 too few after exclusion
    H22 = H[:22]
    cases.append(case("too_few_after_exclusion", "22 issues, user excludes 3 -> 19 < nMin -> abstain.",
                      req("story", ["export"], ["csv"], 5, ["export", "csv"], excluded=["P-001", "P-002", "P-003"]), H22))
    # 6 spread too large
    wide = []
    vals = [5, 8, 12, 20, 35, 60, 110, 200, 400, 800, 1500, 3000, 5000, 7000, 9000, 40, 90, 150, 300, 600, 1200, 2400]
    for i, v in enumerate(vals):
        wide.append(issue(f"W-{i+1:02d}", "task", ["core"], ["x"], 5, ["same", "words", "here"], ts(100 - i), v))
    cases.append(case("spread_too_large", "All analogs equally similar, durations span 5..9000 -> P85/P15 > wMax=20 -> abstain.",
                      req("task", ["core"], ["x"], 5, ["same", "words", "here"]), wide))
    # 7..10 user actions, keys chosen from the real baseline ranking
    base_req = req("story", ["export"], ["csv"], 5, ["export", "report", "csv", "large", "files"], est=300)
    bk = baseline_keys(base_req, H)
    distant = "P-030"   # billing task, far from the export request, outside top-k
    assert distant not in bk
    r7 = dict(base_req); r7["excluded"] = sorted([bk[0], bk[2]])
    cases.append(case("exclusion_refill", "Exclude rank-1 and rank-3 analogs; the next nearest fill in; excluded stay visible with weight 0.", r7, H))
    r8 = dict(base_req); r8["hints"] = {bk[1]: "more", bk[3]: "less"}
    cases.append(case("hint_less_more", "Weight hints: more (x2) on rank-2 and less (x0.5) on rank-4 analogs.", r8, H))
    r9 = dict(base_req); r9["forced"] = sorted([distant, bk[1]])
    cases.append(case("forced_manual", "Force a distant issue outside top-k and one that is already in top-k (both flagged addedManually).", r9, H))
    r10 = dict(base_req); r10["excluded"] = [bk[4]]; r10["forced"] = [bk[4]]
    cases.append(case("excluded_wins_over_forced", "Same key both excluded and forced -> excluded wins (weight 0, still shown).", r10, H))
    r10b = dict(base_req); r10b["excluded"] = [bk[0]]; r10b["hints"] = {bk[0]: "more", bk[5]: "less"}
    cases.append(case("hint_on_excluded_ignored", "A hint on an excluded analog is echoed back but has no effect on weights; a hint on another analog still applies.", r10b, H))
    # 11 risk
    for nm, est in (("risk_low_high_estimate", 2000), ("risk_high_low_estimate", 60)):
        cases.append(case(nm, f"Risk with estimate={est}.", req("story", ["export"], ["csv"], 5, ["export", "report", "csv"], est=est), H))
    ties = [issue(f"T-{i:02d}", "task", ["core"], [], 5, ["t"], ts(50 - i), v) for i, v in
            enumerate([100] * 6 + [200] * 6 + [300] * 6 + [400] * 6 + [500] * 6)]
    cases.append(case("risk_ties_half_credit", "Estimate equals some analog durations -> ties count 0.5.",
                      req("task", ["core"], [], 5, ["t"], est=300), ties, params={"k": 30}))
    # 12 missing features
    mf = []
    for i in range(24):
        mf.append(issue(f"M-{i+1:02d}", "story" if i % 2 else "bug", [] if i % 3 else ["api"], [] if i % 4 else ["x"],
                        None if i % 2 else 4, ["a", "b"] if i % 5 else [], ts(80 - i), 100 + 10 * i))
    cases.append(case("missing_features", "Request without type, complexity, labels; history with null complexity and empty sets: features are skipped and distance renormalized.",
                      req(None, ["api"], [], None, ["a", "b", "zz"]), mf))
    # 13 tie-breaking in ranking
    tb = []
    for i in range(30):
        tb.append(issue(f"B-{i+1:02d}", "task", ["c"], ["l"], 5, ["same", "tokens"], ts(10 + (i % 3)), 100 + i * 7))
    cases.append(case("tie_breaking", "Identical features: rank by completedAt desc, then key asc; ties in quantile order by rank.",
                      req("task", ["c"], ["l"], 5, ["same", "tokens"]), tb))
    # 14 uniform fallback
    cases.append(case("uniform_fallback_no_features", "Request has no usable features -> all distances 1 -> equal (floor) weights -> confidence low.",
                      req(None, [], [], None, []), H))
    # 15 low similarity -> low confidence although many analogs
    far = [issue(f"L-{i+1:02d}", "task", ["zzz"], ["q"], 9, ["alpha", "beta"], ts(40 - i), 100 + 20 * i) for i in range(30)]
    cases.append(case("low_similarity_low_confidence", "30 analogs, all far from the request -> n_eff large but mean similarity small -> confidence low.",
                      req("story", ["export"], ["csv"], 1, ["export", "csv"]), far))
    # 16 small k
    cases.append(case("small_k", "k=3, nMin=5; n_eff just below mediumNEff=3 -> confidence low although similarity is high.", req("story", ["export"], ["csv"], 5, ["export", "report", "csv"]), H,
                      params={"k": 3, "nMin": 5}))
    # 17 custom omega
    cases.append(case("custom_omega_text_off", "omega text=0, labels=3: tokens ignored.",
                      req("story", ["export"], ["csv"], 5, ["export", "report", "csv"]), H,
                      params={"omega": {"type": 1, "labels": 3, "components": 1, "complexity": 1, "text": 0}}))
    # 18 future filter mixed
    mixed = H[:25] + [issue(f"X-{i}", "story", ["export"], ["csv"], 5, ["export", "report", "csv"], "2026-10-05T00:00:00Z", 1) for i in range(5)]
    cases.append(case("future_issues_ignored", "Five very similar issues completed after asOf must not appear and must not affect the result.",
                      req("story", ["export"], ["csv"], 5, ["export", "report", "csv"]), mixed))
    return cases


def smoke():
    """Informational: synthetic project, time-forward evaluation of the primitive engine vs project-median baseline."""
    state = 42
    def rnd():
        nonlocal state
        state = (state * 6364136223846793005 + 1442695040888963407) & ((1 << 64) - 1)
        return ((state >> 11) & ((1 << 53) - 1)) / float(1 << 53)
    def normal():
        u1 = max(rnd(), 1e-12); u2 = rnd()
        return math.sqrt(-2 * math.log(u1)) * math.cos(2 * math.pi * u2)
    themes = 12
    theta = [0.55 * normal() for _ in range(themes)]
    alpha = {"bug": 1.0, "story": 1.9, "task": 1.4}
    weights = [8, 14, 18, 18, 14, 10, 8, 5, 3, 2]
    issues = []
    N = 700
    for i in range(N):
        d = i / N
        typ = ["bug", "story", "task"][0 if rnd() < .3 else (1 if rnd() < .714 else 2)]
        th = int(rnd() * themes)
        u = rnd() * 100; acc = 0; cx = 1
        for j, w in enumerate(weights):
            acc += w
            if u < acc: cx = j + 1; break
        lnh = alpha[typ] + 0.45 * math.log(cx) + theta[th] + (-0.30 * d + (0.25 if d > 0.6 else 0)) + 0.6 * normal()
        t = max(20, round(60 * math.exp(lnh)))
        toks = [f"t{th}w{int(rnd()*8)}" for _ in range(5)] + [f"n{int(rnd()*40)}"]
        issues.append(issue(f"S-{i:04d}", typ, [f"c{th}"], [f"l{th}a", f"l{th}b"][: 1 + int(rnd() * 2)], cx, toks,
                            (BASE + timedelta(days=i)).strftime("%Y-%m-%dT%H:%M:%SZ"), t))
    cover = 0; n = 0; err_e = 0.0; err_b = 0.0; abst = 0
    for i in range(500, 700):
        hist = issues[:i]; tgt = issues[i]
        r = req(tgt["issueType"], tgt["components"], tgt["labels"], tgt["complexity"], tgt["tokens"],
                as_of=tgt["completedAt"])
        out = run(r, hist, DEFAULT_PARAMS, DEFAULT_SETTINGS)
        if out["status"] != "ok":
            abst += 1; continue
        n += 1
        t = tgt["activeMinutes"]
        cover += 1 if out["p15Minutes"] <= t <= out["p85Minutes"] else 0
        err_e += abs(math.log(max(out["p50Minutes"], 1)) - math.log(t))
        med = sorted(h["activeMinutes"] for h in hist)[len(hist) // 2]
        err_b += abs(math.log(med) - math.log(t))
    print(f"evaluated={n} abstained={abst} coverage[P15,P85]={cover/n:.3f} MALE_engine={err_e/n:.3f} MALE_projectMedian={err_b/n:.3f}")


if __name__ == "__main__":
    if "--smoke" in sys.argv:
        smoke(); sys.exit(0)
    cases = build_cases()
    here = os.path.dirname(os.path.abspath(__file__))
    with open(os.path.join(here, "simple_cases.json"), "w", encoding="utf-8") as f:
        json.dump({"description": "Golden cases for SimpleForecastEngine (plan 07). Generated by simple_engine_ref.py. "
                                  "Compare ints exactly, floats with abs tolerance 1e-9.",
                   "tolerance": {"abs": 1e-9}, "cases": cases}, f, ensure_ascii=False, indent=1)
    print(f"wrote {len(cases)} cases")
    for c in cases:
        e = c["expected"]
        print(f'{c["name"]:34s} {e["status"]:9s} {str(e["abstainReason"]):15s} P={e["p15Minutes"]}/{e["p50Minutes"]}/{e["p85Minutes"]} '
              f'conf={e["confidence"]} neff={e["effectiveAnalogCount"]:.3f} analogs={len(e["analogs"])} risk={e["risk"] and (round(e["risk"]["exceedProbability"],4), e["risk"]["level"])}')
