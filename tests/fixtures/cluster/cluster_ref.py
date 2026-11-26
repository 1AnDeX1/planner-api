#!/usr/bin/env python3
"""
Reference implementation of the cluster forecast (plan 14, docs/forecasting.md) and the generator of cluster_cases.json.

It is written independently of the C# engine from the specification only: the same method, the same SplitMix64 generator and the same
order of the random draws, but plain Python and no shared code. The C# test ClusterEngineGoldenTests reads cluster_cases.json and compares
the engine with these numbers (integers exactly, doubles within 1e-9).

    python cluster_ref.py            # rewrites cluster_cases.json next to this file

The data of the scenarios comes from Python's own `random` with fixed seeds; it is written into the JSON, so the C# side never needs it.
"""
import json
import math
import os
import random

MASK = (1 << 64) - 1
AS_OF = "2026-10-01T00:00:00Z"
CONCEPT_COVERAGE = 0.95
SAMPLE_LIMIT = 1000


# ---------------------------------------------------------------- generator (SplitMix64)
class Rng:
    def __init__(self, seed):
        self.s = seed & MASK

    def u64(self):
        self.s = (self.s + 0x9E3779B97F4A7C15) & MASK
        z = self.s
        z = ((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9) & MASK
        z = ((z ^ (z >> 27)) * 0x94D049BB133111EB) & MASK
        return z ^ (z >> 31)

    def double(self):
        return (self.u64() >> 11) * (1.0 / 9007199254740992.0)

    def int(self, bound):
        return self.u64() % bound


def derive(seed, name, salt):
    h = 14695981039346656037
    for b in name.encode("utf-8"):
        h = ((h ^ b) * 1099511628211) & MASK
    return (seed ^ h ^ (((salt & 0xFFFFFFFF) * 0x9E3779B97F4A7C15) & MASK)) & MASK


# ---------------------------------------------------------------- sparse vectors: {index: value}
def dot(a, b):
    total = 0.0
    for i in sorted(a):
        if i in b:
            total += a[i] * b[i]
    return total


def norm(a):
    total = 0.0
    for i in sorted(a):
        total += a[i] * a[i]
    return math.sqrt(total)


def scaled(a, f):
    if f == 0.0:
        return {}
    return {i: v * f for i, v in a.items()}


def normalized(a):
    n = norm(a)
    return {} if n == 0.0 else scaled(a, 1.0 / n)


def dense_dot(a, dense):
    total = 0.0
    for i in sorted(a):
        total += a[i] * dense[i]
    return total


def clamp01(x):
    return min(1.0, max(0.0, x))


# ---------------------------------------------------------------- blocks
def area_prefixes(areas):
    out = set()
    for area in areas:
        if not area.strip():
            continue
        cur = ""
        for seg in area.split("\\"):
            seg = seg.strip()
            if not seg:
                continue
            cur = seg if not cur else cur + "\\" + seg
            out.add(cur)
    return out


def text_block(terms, vocab, idf):
    freq = {}
    for t in terms:
        if t in vocab:
            freq[vocab[t]] = freq.get(vocab[t], 0) + 1
    return normalized({i: (1.0 + math.log(f)) * idf[i] for i, f in freq.items()})


def set_block(items, vocab):
    return normalized({vocab[x]: 1.0 for x in set(items) if x in vocab})


def combine(text, labels, area, tdim, ldim, at, al, aa):
    out = {}
    for i, v in scaled(text, math.sqrt(at)).items():
        out[i] = v
    for i, v in scaled(labels, math.sqrt(al)).items():
        out[i + tdim] = v
    for i, v in scaled(area, math.sqrt(aa)).items():
        out[i + tdim + ldim] = v
    return normalized(out)


class Model:
    def __init__(self, history, p, as_of_days, requested):
        # history: list of dicts; "ago" is days before the moment of the forecast (> 0 means completed before it)
        usable = [h for h in history if h["ago"] > 0 and h["minutes"] > 0]
        usable.sort(key=lambda h: h["key"])
        self.p = p
        with_concepts = sum(1 for h in usable if h.get("concepts"))
        self.mode, self.fallback = "words", None
        if requested == "claude":
            if len(usable) > 0 and with_concepts >= CONCEPT_COVERAGE * len(usable):
                self.mode = "claude"
            else:
                self.fallback = "indexIncomplete"

        def terms_of(h):
            return (h.get("concepts") or []) if self.mode == "claude" else h["tokens"]

        df = {}
        for h in usable:
            for t in set(terms_of(h)):
                df[t] = df.get(t, 0) + 1
        terms = sorted(df)
        self.tvocab = {t: i for i, t in enumerate(terms)}
        self.idf = [math.log((len(usable) + 1.0) / (df[t] + 1.0)) + 1.0 for t in terms]
        self.lvocab = {t: i for i, t in enumerate(sorted({x for h in usable for x in h["labels"]}))}
        self.avocab = {t: i for i, t in enumerate(sorted({x for h in usable for x in area_prefixes(h["components"])}))}
        self.dim = len(self.tvocab) + len(self.lvocab) + len(self.avocab)
        self.newest = max((h["ago"] for h in usable), default=None)

        self.types = {}
        for h in usable:
            if h["type"]:
                self.types.setdefault(h["type"], []).append(h)
        self.type_models = {}
        for t in sorted(self.types):
            items = []
            for h in self.types[t]:
                blocks, z = self.vectorize(h["tokens"], h.get("concepts"), h["labels"], h["components"], issue=True)
                items.append({"h": h, "blocks": blocks, "z": z})
            self.type_models[t] = self.build_type(t, items)

    def vectorize(self, tokens, concepts, labels, components, issue=False):
        if self.mode == "claude":
            terms = list(dict.fromkeys(concepts or [])) if (concepts is not None or issue) else None
            if terms is None:
                raise ValueError("concepts required")
        else:
            if concepts is not None and not issue:
                raise ValueError("concepts not allowed")
            terms = tokens
        blocks = (
            text_block(terms, self.tvocab, self.idf),
            set_block(labels, self.lvocab),
            set_block(area_prefixes(components), self.avocab),
        )
        z = combine(blocks[0], blocks[1], blocks[2], len(self.tvocab), len(self.lvocab), self.p["alphaText"], self.p["alphaLabels"], self.p["alphaArea"])
        return blocks, z

    def build_type(self, t, items):
        p = self.p
        clusterable = [i for i, it in enumerate(items) if it["z"]]
        vectors = [items[i]["z"] for i in clusterable]
        n = len(vectors)
        if n == 0:
            return {"items": items, "clusters": [], "k": 0}
        max_k = int(math.floor(math.sqrt(n / 2.0)))
        if n < p["nCl"] or max_k < 2:
            s = [0.0] * self.dim
            for v in vectors:
                for i, x in v.items():
                    s[i] += x
            center = normalized({i: x for i, x in enumerate(s) if x != 0.0})
            return {"items": items, "clusters": [{"center": center, "members": list(clusterable)}], "k": 1}

        seed = p["seed"] & MASK
        if n <= SAMPLE_LIMIT:
            sample_idx = list(range(n))
        else:
            rng = Rng(derive(seed, t, 0))
            allidx = list(range(n))
            for i in range(SAMPLE_LIMIT):
                j = i + rng.int(n - i)
                allidx[i], allidx[j] = allidx[j], allidx[i]
            sample_idx = sorted(allidx[:SAMPLE_LIMIT])
        sample = [vectors[i] for i in sample_idx]
        matrix = similarity_matrix(sample)
        best_k, best_score = 2, -math.inf
        for k in range(2, min(max_k, len(sample)) + 1):
            assign, _ = spherical_kmeans(sample, self.dim, k, Rng(derive(seed, t, k)))
            score = mean_silhouette(matrix, assign, k)
            if score > best_score:
                best_score, best_k = score, k
        assign, centers = spherical_kmeans(vectors, self.dim, best_k, Rng(derive(seed, t, 1000000 + best_k)))
        clusters = []
        for c in range(best_k):
            clusters.append({"center": centers[c], "members": [clusterable[i] for i in range(n) if assign[i] == c]})
        return {"items": items, "clusters": clusters, "k": best_k}


def similarity_matrix(points):
    n = len(points)
    m = [[0.0] * n for _ in range(n)]
    for i in range(n):
        m[i][i] = 1.0
        for j in range(i + 1, n):
            s = dot(points[i], points[j])
            m[i][j] = s
            m[j][i] = s
    return m


def mean_silhouette(sim, labels, k):
    n = len(labels)
    if n == 0 or k < 2:
        return 0.0
    sizes = [0] * k
    for l in labels:
        sizes[l] += 1
    total = 0.0
    for i in range(n):
        if sizes[labels[i]] <= 1:
            continue
        sums = [0.0] * k
        for j in range(n):
            if j != i:
                sums[labels[j]] += 1.0 - sim[i][j]
        own = labels[i]
        a = sums[own] / (sizes[own] - 1)
        b = math.inf
        for c in range(k):
            if c != own and sizes[c] > 0:
                b = min(b, sums[c] / sizes[c])
        scale = max(a, b)
        if not math.isinf(b) and scale > 0.0:
            total += (b - a) / scale
    return total / n


def spherical_kmeans(points, dim, k, rng, max_iter=50):
    n = len(points)
    chosen = [rng.int(n)]
    nearest = [dot(points[i], points[chosen[0]]) for i in range(n)]
    while len(chosen) < k:
        weights = []
        total = 0.0
        for i in range(n):
            gap = max(0.0, 1.0 - nearest[i])
            weights.append(gap * gap)
            total += gap * gap
        if total <= 0.0:
            nxt = next(i for i in range(n) if i not in chosen)
        else:
            target = rng.double() * total
            cumulative = 0.0
            nxt = -1
            for i in range(n):
                cumulative += weights[i]
                if weights[i] > 0.0 and cumulative > target:
                    nxt = i
                    break
            if nxt < 0:
                nxt = max(i for i in range(n) if weights[i] > 0.0)
        chosen.append(nxt)
        for i in range(n):
            nearest[i] = max(nearest[i], dot(points[i], points[nxt]))
    centers = []
    for c in range(k):
        d = [0.0] * dim
        for i, v in points[chosen[c]].items():
            d[i] += v
        centers.append(d)

    assign = [-1] * n
    sims = [0.0] * n
    for _ in range(max_iter):
        changed = False
        for i in range(n):
            best, best_sim = 0, dense_dot(points[i], centers[0])
            for c in range(1, k):
                s = dense_dot(points[i], centers[c])
                if s > best_sim:
                    best, best_sim = c, s
            if assign[i] != best:
                assign[i] = best
                changed = True
            sims[i] = best_sim
        if not changed:
            break
        counts = [0] * k
        for c in assign:
            counts[c] += 1
        for c in range(k):
            if counts[c] != 0:
                continue
            far = -1
            for i in range(n):
                if counts[assign[i]] > 1 and (far < 0 or sims[i] < sims[far]):
                    far = i
            counts[assign[far]] -= 1
            assign[far] = c
            counts[c] += 1
            sims[far] = 1.0
        for d in centers:
            for x in range(dim):
                d[x] = 0.0
        for i in range(n):
            for x, v in points[i].items():
                centers[assign[i]][x] += v
        for d in centers:
            s = 0.0
            for x in range(dim):
                s += d[x] * d[x]
            nrm = math.sqrt(s)
            if nrm > 0.0:
                for x in range(dim):
                    d[x] /= nrm
    return assign, [{i: v for i, v in enumerate(d) if v != 0.0} for d in centers]


# ---------------------------------------------------------------- percentile and engine
def percentile(sorted_vals, q):
    n = len(sorted_vals)
    h = (n - 1) * q + 1.0
    f = int(math.floor(h))
    if f >= n:
        return float(sorted_vals[n - 1])
    return sorted_vals[f - 1] + (h - f) * (sorted_vals[f] - sorted_vals[f - 1])


def round_half_up(x):
    f = math.floor(x)
    return int(f + 1 if x - f >= 0.5 else f)


def rank_key(c):
    # similarity descending, newest first (smaller "ago"), key ascending
    return (-c["sim"], c["h"]["ago"], c["h"]["key"])


def block_cos(a, b):
    return clamp01(dot(a, b)) if a and b else 0.0


def run(model, req, p):
    base = {"textMode": model.mode, "fallback": model.fallback}

    def abstain(reason, count, nearest):
        return dict(base, status="abstained", abstain=reason, analogCount=count, nearest=nearest)

    tm = model.type_models.get(req["type"])
    if not req["type"].strip() or tm is None or not tm["items"]:
        return abstain("noHistory", 0, [])
    blocks, z = model.vectorize(req["tokens"], req.get("concepts"), req["labels"], req["components"])
    if not z or not tm["clusters"]:
        return abstain("noSimilar", 0, [])
    scored = sorted(((clamp01(dot(z, c["center"])), idx) for idx, c in enumerate(tm["clusters"])), key=lambda t: (-t[0], t[1]))
    s1 = scored[0][0]
    if s1 < p["sMin"]:
        return abstain("noSimilar", 0, [])
    merged = len(scored) > 1 and s1 - scored[1][0] < p["epsBorder"]
    members = list(tm["clusters"][scored[0][1]]["members"])
    if merged:
        members += tm["clusters"][scored[1][1]]["members"]
    size = len(members)

    items = tm["items"]
    cands = [items[i] for i in members if items[i]["h"]["ago"] > 0]
    inside = {it["h"]["key"] for it in cands}
    by_key = {it["h"]["key"]: it for it in items}
    for key in sorted(req["forced"]):
        it = by_key.get(key)
        if key not in inside and it is not None and it["h"]["ago"] > 0:
            cands.append(it)
            inside.add(key)

    ranked = sorted(({"it": it, "h": it["h"], "sim": clamp01(dot(z, it["z"]))} for it in cands), key=rank_key)
    excluded = set(req["excluded"])
    active = [c for c in ranked if c["h"]["key"] not in excluded]
    n = len(active)

    def nearest_list():
        pool = sorted(
            ({"it": it, "h": it["h"], "sim": clamp01(dot(z, it["z"]))} for it in items if it["h"]["ago"] > 0 and it["h"]["key"] not in excluded),
            key=rank_key,
        )
        return [{"key": c["h"]["key"], "rank": i + 1, "similarity": c["sim"]} for i, c in enumerate(pool[:5])]

    if n < p["nMin"]:
        return abstain("tooFewIssues", n, nearest_list())
    times = sorted(c["h"]["minutes"] for c in active)
    p15 = max(1, round_half_up(percentile(times, 0.15)))
    p50 = max(1, round_half_up(percentile(times, 0.50)))
    p85 = max(1, round_half_up(percentile(times, 0.85)))
    p15 = min(p15, p50)
    p85 = max(p85, p50)
    ratio = p85 / max(p15, 1)
    if ratio > p["wMax"]:
        return abstain("spreadTooLarge", n, nearest_list())
    if n >= p["trustHighN"] and ratio <= p["trustHighRatio"]:
        conf = "high"
    elif n >= p["trustMediumN"] and ratio <= p["trustMediumRatio"]:
        conf = "medium"
    else:
        conf = "low"
    risk = None
    if req.get("estimate") is not None:
        e = req["estimate"]
        prob = sum(1 for t in times if t > e) / n
        level = "low" if prob < p["riskMediumFrom"] else "medium" if prob < p["riskHighFrom"] else "high"
        risk = {"probability": prob, "level": level}

    shown = {c["h"]["key"] for c in active[: p["analogsShown"]]}
    shown |= {c["h"]["key"] for c in ranked[: p["analogsShown"]]}
    shown |= {k for k in req["forced"] if any(c["h"]["key"] == k for c in ranked)}
    analogs = []
    for c in [c for c in ranked if c["h"]["key"] in shown]:
        analogs.append(
            {
                "key": c["h"]["key"],
                "rank": len(analogs) + 1,
                "similarity": c["sim"],
                "text": block_cos(blocks[0], c["it"]["blocks"][0]),
                "labels": block_cos(blocks[1], c["it"]["blocks"][1]),
                "area": block_cos(blocks[2], c["it"]["blocks"][2]),
                "excluded": c["h"]["key"] in excluded,
                "addedManually": c["h"]["key"] in req["forced"],
            }
        )
    return dict(
        base,
        status="ok",
        p15=p15,
        p50=p50,
        p85=p85,
        confidence=conf,
        risk=risk,
        analogCount=n,
        cluster={"size": size, "similarity": s1, "merged": merged},
        analogs=analogs,
    )


# ---------------------------------------------------------------- scenarios
DEFAULTS = dict(
    alphaText=0.6, alphaLabels=0.2, alphaArea=0.2, nMin=5, sMin=0.2, wMax=10, epsBorder=0.05, nCl=10, analogsShown=10,
    riskMediumFrom=0.3, riskHighFrom=0.6, trustHighN=15, trustHighRatio=3, trustMediumN=8, trustMediumRatio=5, seed=42,
)


def issue(key, type_="story", tokens=(), labels=(), components=(), concepts=None, ago=10, minutes=100, estimate=None):
    return dict(key=key, type=type_, tokens=list(tokens), labels=list(labels), components=list(components), concepts=concepts, ago=ago, minutes=minutes, estimate=estimate)


def request(type_="story", tokens=(), labels=(), components=(), concepts=None, estimate=None, excluded=(), forced=()):
    return dict(type=type_, tokens=list(tokens), labels=list(labels), components=list(components), concepts=concepts, estimate=estimate, excluded=list(excluded), forced=list(forced))


def scenario(name, history, req, mode="words", **params):
    p = dict(DEFAULTS, **params)
    model = Model(history, p, 0, mode)
    expected = run(model, req, p)
    expected["ks"] = {t: tm["k"] for t, tm in sorted(model.type_models.items())}
    return dict(name=name, mode=mode, parameters=p, asOf=AS_OF, history=history, request=req, expected=expected)


def topic_issues(rng, prefix, count, topics, type_="story", labels_pool=(), components_pool=(), minutes_of=None, ago_base=1, words_per_topic=8):
    out = []
    for i in range(count):
        t = rng.randrange(topics)
        toks = [f"t{t}w{rng.randrange(words_per_topic)}" for _ in range(rng.randint(3, 6))] + [f"n{rng.randrange(40)}" for _ in range(rng.randint(0, 2))]
        labels = rng.sample(list(labels_pool), k=min(len(labels_pool), rng.randint(0, 2))) if labels_pool else []
        comps = [components_pool[t % len(components_pool)]] if components_pool and rng.random() < 0.8 else []
        base = (minutes_of or (lambda topic: 60 * (topic + 1)))(t)
        out.append(issue(f"{prefix}-{i:04d}", type_, toks, labels, comps, ago=ago_base + rng.randrange(300), minutes=max(10, int(base * (0.5 + rng.random())))))
    return out


def build():
    cases = []
    words0 = ["g0w0", "g0w1", "g0w3", "common"]

    def one_cluster(times, type_="story"):
        return [issue(f"K-{i:03d}", type_, words0, ago=1 + i, minutes=m) for i, m in enumerate(times)]

    nine = [45, 60, 75, 90, 90, 120, 150, 180, 360]
    cases.append(scenario("nine_times_single_cluster", one_cluster(nine), request(tokens=words0, estimate=120)))
    cases.append(scenario("nine_times_estimate_60", one_cluster(nine), request(tokens=words0, estimate=60)))
    cases.append(scenario("no_history_other_type", one_cluster(nine), request(type_="bug", tokens=words0)))
    cases.append(scenario("no_similar_unknown_words", one_cluster(nine), request(tokens=["zz1", "zz2"])))
    cases.append(scenario("no_similar_below_smin", one_cluster(nine), request(tokens=["g0w0", "x1", "x2", "x3"]), sMin=0.5000001))
    cases.append(scenario("too_few_issues", one_cluster([100, 100, 100, 100]), request(tokens=words0)))
    cases.append(scenario("spread_too_large", one_cluster([100] * 8 + [1001] * 7), request(tokens=words0)))
    cases.append(scenario("spread_at_the_limit", one_cluster([100] * 8 + [1000] * 7), request(tokens=words0)))
    ex = one_cluster(nine)
    cases.append(scenario("excluded_analogs", ex, request(tokens=words0, estimate=120, excluded=["K-006", "K-007", "K-008"])))
    cases.append(scenario("excluded_everything", ex, request(tokens=words0, excluded=[i["key"] for i in ex])))

    # three separated groups
    def group(g, count, minutes, labels=(), components=()):
        return [issue(f"G{g}-{i:04d}", "story", [f"g{g}w{i % 8}", f"g{g}w{(i + 1) % 8}", f"g{g}w{(i + 3) % 8}", "common"], labels, components, ago=1 + (i % 300), minutes=minutes + (i % 5)) for i in range(count)]

    groups = group(0, 12, 60) + group(1, 12, 160) + group(2, 12, 260)
    cases.append(scenario("three_groups", groups, request(tokens=["g1w0", "g1w1", "g1w3"], estimate=200)))
    cases.append(scenario("border_merge", group(0, 12, 60) + group(1, 12, 300), request(tokens=["g0w0", "g0w1", "g1w0", "g1w1"])))
    cases.append(scenario("border_not_merged_eps_zero", group(0, 12, 60) + group(1, 12, 300), request(tokens=["g0w0", "g0w1", "g1w0", "g1w1"]), epsBorder=0.0))
    forced = group(0, 12, 60) + group(1, 12, 300)
    cases.append(scenario("forced_from_another_cluster", forced, request(tokens=["g0w0", "g0w1", "g0w3"], forced=["G1-0000"])))
    cases.append(scenario("excluded_and_forced", forced, request(tokens=["g0w0", "g0w1", "g0w3"], forced=["G1-0000", "G0-0001"], excluded=["G0-0001", "G0-0002"])))

    # all three blocks: labels and Area Paths
    rng = random.Random(101)
    area = ["Planner\\Backend\\API", "Planner\\Backend\\DB", "Planner\\Frontend\\Reports", "Planner\\Frontend\\Charts"]
    labelled = topic_issues(rng, "L", 90, 4, labels_pool=["backend", "ui", "perf", "security"], components_pool=area)
    cases.append(scenario("three_blocks", labelled, request(tokens=["t1w0", "t1w1", "t1w2", "n4"], labels=["backend", "perf"], components=[area[1]], estimate=150)))
    cases.append(scenario("three_blocks_text_only", labelled, request(tokens=["t2w0", "t2w1"], labels=["ui"], components=[area[2]]), alphaText=1.0, alphaLabels=0.0, alphaArea=0.0))
    cases.append(scenario("three_blocks_other_weights", labelled, request(tokens=["t3w3", "t3w4"], labels=["security"], components=[area[3]], estimate=300), alphaText=0.3, alphaLabels=0.3, alphaArea=0.4, seed=7))

    # two types, a hundred and fifty issues each
    rng = random.Random(202)
    big = topic_issues(rng, "S", 150, 5, "story", labels_pool=["a", "b", "c"], components_pool=["checkout", "search", "profile"]) + topic_issues(rng, "B", 120, 4, "bug", labels_pool=["a", "b"], components_pool=["checkout", "search"])
    cases.append(scenario("two_types_story", big, request("story", tokens=["t2w1", "t2w5", "t2w2"], labels=["a"], components=["search"], estimate=200)))
    cases.append(scenario("two_types_bug", big, request("bug", tokens=["t0w0", "t0w3"], components=["checkout"], estimate=90), seed=99))
    cases.append(scenario("two_types_other_nCl", big, request("story", tokens=["t4w2", "t4w3", "t4w4"]), nCl=40, nMin=8, seed=5))

    # a model of concepts, and the fallback to words
    rng = random.Random(303)
    con = []
    for i in range(60):
        t = rng.randrange(3)
        cs = [f"concept{t}a", f"concept{t}b"] + ([f"concept{rng.randrange(3)}x"] if rng.random() < 0.5 else [])
        con.append(issue(f"C-{i:03d}", "story", [f"word{rng.randrange(30)}"], concepts=cs, ago=1 + i, minutes=50 * (t + 1) + rng.randrange(40)))
    cases.append(scenario("concepts_mode", con, request("story", tokens=["whatever"], concepts=["concept1a", "concept1b"], estimate=120), mode="claude"))
    partial = [dict(i, concepts=None) if n % 4 == 0 else i for n, i in enumerate(con)]
    cases.append(scenario("concepts_fallback_to_words", partial, request("story", tokens=["word3", "word7"]), mode="claude"))

    # the future must not matter
    future = one_cluster(nine) + [issue("F-1", "story", ["g0w0", "extra"], ago=0, minutes=5000), issue("F-2", "story", ["g0w1"], ago=-3, minutes=7000)]
    cases.append(scenario("future_issues_ignored", future, request(tokens=words0, estimate=100)))

    # more than a thousand issues of one type: the number of clusters is chosen on a sample
    rng = random.Random(404)
    huge = topic_issues(rng, "H", 1100, 6, "story", labels_pool=["x", "y"], components_pool=["m1", "m2", "m3"], words_per_topic=6)
    cases.append(scenario("sample_beyond_one_thousand", huge, request("story", tokens=["t3w0", "t3w2"], labels=["x"], components=["m1"], estimate=150)))
    return cases


if __name__ == "__main__":
    out = os.path.join(os.path.dirname(os.path.abspath(__file__)), "cluster_cases.json")
    cases = build()
    with open(out, "w", encoding="utf-8") as f:
        json.dump(cases, f, indent=1, ensure_ascii=False)
    print(f"{len(cases)} scenarios -> {out}")
    for c in cases:
        e = c["expected"]
        print(f"  {c['name']:34s} {e['status']:9s} {e.get('abstain') or ''} {e.get('p15','')}/{e.get('p50','')}/{e.get('p85','')} n={e['analogCount']} ks={e['ks']}")
