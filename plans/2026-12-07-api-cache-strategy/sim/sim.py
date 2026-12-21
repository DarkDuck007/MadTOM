"""
Replay Nox's real turn timeline (journal, 2026-11-19 .. 12-07) against prompt-layout strategies and a
simulated provider prefix cache. Message streams come from nox.db; prompt-part sizes from the probe spool
(Gemma-3 tokenizer). All costs in "uncached input token" units.
"""
import gzip, pickle, random, math, bisect, collections, datetime, hashlib, sys, json

S = sys.argv[1] if len(sys.argv) > 1 else "."
TD = pickle.load(open(f"{S}/tokdist.pkl", "rb"))
CALLS = pickle.load(open(f"{S}/calls.pkl", "rb"))

TOOLS_TOK = 7000
STATIC_TOK = 3000
PROTO_TOK = 400          # agy "STATEFUL SESSION PROTOCOL" note; only in diff-session layouts
CHAT1_TOK = 210          # pinned favourites + chat context (chat-specific, stable)
HEADER_TOK = 15
AMBIENT_TOK = 90
LINE_A, LINE_B = 23.9, 0.311
DYN_CHANGE_P = 0.845     # share of warm turns whose dynamic context changed (spool)
AMBIENT_P = 0.096        # turn_log ambient share
MSG_CAP = 2000
EXPLICIT_SHARED = False

# ----------------------------------------------------------------- data
def parse_ts(s):
    s = s.strip().replace(" ", "T")
    if s.endswith("Z"): s = s[:-1] + "+00:00"
    d = datetime.datetime.fromisoformat(s)
    if d.tzinfo is None: d = d.replace(tzinfo=datetime.timezone.utc)
    return d.timestamp()

MSGS = collections.defaultdict(list)    # chat -> [(ts, msg_id, tokens, is_bot)]
for line in gzip.open(f"{S}/msgs.tsv.gz", "rt"):
    p = line.rstrip("\n").split("\t")
    if len(p) < 10 or p[4] != "0": continue
    try: ts = parse_ts(p[5])
    except Exception: continue
    chars = int(p[6] or 0) + int(p[7] or 0)
    MSGS[int(p[0])].append((ts, int(p[1]), min(MSG_CAP, int(LINE_A + LINE_B * chars)), p[3] == "1"))
for v in MSGS.values(): v.sort()
MSG_TS = {c: [m[0] for m in v] for c, v in MSGS.items()}

# turns: step0 rows open a turn, step>0 rows of the same chat attach
TURNS = []
open_turn = {}
for r in CALLS:
    ts, chat, turn, step, boot, tin, cached, out = r[:8]
    if tin == 0 and cached == 0: continue
    if step == 0:
        t = {"ts": ts, "chat": chat, "outs": [out]}
        TURNS.append(t); open_turn[chat] = t
    elif chat in open_turn:
        open_turn[chat]["outs"].append(out)
rng0 = random.Random(7)
for t in TURNS:
    t["ambient"] = t["chat"] < 0 and rng0.random() < AMBIENT_P / 0.75   # groups only (~75% of turns are groups)
    t["step_add"] = [rng0.choice(TD["stepg"]) for _ in t["outs"][1:]]
    t["diff"] = rng0.choice(TD["dt"])
    t["dyn_changed"] = rng0.random() < DYN_CHANGE_P
DYN_BASE = {}
def dyn_size(chat):
    if chat not in DYN_BASE: DYN_BASE[chat] = random.Random(chat).choice(TD["dyn"])
    return DYN_BASE[chat]

def window(chat, ts, n=40):
    arr = MSGS.get(chat, []); i = bisect.bisect_right(MSG_TS.get(chat, []), ts)
    return arr[max(0, i - n):i]
def since(chat, a, b):
    arr = MSGS.get(chat, []); tsl = MSG_TS.get(chat, [])
    return arr[bisect.bisect_right(tsl, a):bisect.bisect_right(tsl, b)]
def upto(chat, ts):
    tsl = MSG_TS.get(chat, []); return bisect.bisect_right(tsl, ts)

# ----------------------------------------------------------------- provider caches
def p_miss_gemini(idle):
    # measured on agy/Gemini (config.yaml): 1% <30s, 44% at 7-10min, 82% at 15-20min, 95% beyond
    pts = [(0, .01), (30, .01), (510, .44), (1050, .82), (1500, .95), (3600, .99)]
    if idle >= pts[-1][0]: return .99
    for (a, pa), (b, pb) in zip(pts, pts[1:]):
        if idle < b: return pa + (pb - pa) * (idle - a) / (b - a)
def p_miss_openai(idle):   # in-memory retention: 5-10 min idle, at most 1 h
    if idle < 300: return .02
    if idle < 600: return .02 + .9 * (idle - 300) / 300
    return .97 if idle < 3600 else 1.0
def p_miss_anthropic(idle):  # 5-minute TTL, refreshed on every hit
    return 0.0 if idle < 300 else 1.0

PROVIDERS = {
    "gemini":    dict(read=.10, write=1.00, pmiss=p_miss_gemini,    min_tok=1024, breakpoints=None),
    "openai":    dict(read=.10, write=1.00, pmiss=p_miss_openai,    min_tok=1024, breakpoints=None),
    "anthropic": dict(read=.10, write=1.25, pmiss=p_miss_anthropic, min_tok=1024, breakpoints=4),
}

def seg_cat(sid):
    k = sid if isinstance(sid, str) else sid[0]
    return {"tools": "tools", "static": "static", "m": "history", "boot": "history", "dyn": "dynamic",
            "dynsnap": "dynamic", "sys": "dynamic", "chat1": "chat1", "hdr": "chat1", "amb": "delta",
            "u": "delta", "a": "steps", "tr": "steps", "instr": "delta"}.get(k, k)

class Cache:
    """Prefix cache over segment sequences: a node is the hash of the prefix through segment k."""
    def __init__(self, prov, seed=1):
        self.p = dict(PROVIDERS[prov]); self.last = {}; self.rng = random.Random(seed); self.attr = collections.Counter()
    def call(self, segs, now, bp_idx=None):
        """segs: [(seg_id, tokens)]. bp_idx: indices of segments that end a cache breakpoint (anthropic)."""
        h = hashlib.blake2b(digest_size=12); keys = []; cum = []; tot = 0
        for sid, tok in segs:
            h.update(repr(sid).encode()); keys.append(h.digest()); tot += tok; cum.append(tot)
        u = self.rng.random()
        def alive(key):
            lu = self.last.get(key)
            return lu is not None and u >= self.p["pmiss"](now - lu)
        hit_k = -1
        if self.p["breakpoints"] is None:
            for k, key in enumerate(keys):
                if not (alive(key) or (EXPLICIT_SHARED and k < 2 and key in self.last)): break
                hit_k = k
        else:
            bps = sorted(bp_idx or [len(segs) - 1]); last_bp = bps[-1]
            for b in bps:   # each breakpoint looks back up to 20 blocks for an earlier written entry
                for j in range(b, max(-1, b - 21), -1):
                    if alive(keys[j]):
                        hit_k = max(hit_k, j); break
        cached = cum[hit_k] if hit_k >= 0 else 0
        if cached < self.p["min_tok"]: cached = 0; hit_k = -1
        if self.attr is not None:
            lbp = (sorted(bp_idx or [len(segs) - 1])[-1]) if self.p["breakpoints"] is not None else -1
            for k, (sid, tok) in enumerate(segs):
                cat = seg_cat(sid)
                pr = self.p["read"] if k <= hit_k else (self.p["write"] if k <= lbp else 1.0)
                self.attr[cat] += tok * pr
        uncached = tot - cached
        if self.p["breakpoints"] is not None:
            write_tok = (cum[last_bp] - cached) if last_bp > hit_k else 0
            cost = cached * self.p["read"] + write_tok * self.p["write"] + (uncached - write_tok)
            for k in bps:
                self.last[keys[k]] = now
        else:
            cost = cached * self.p["read"] + uncached
            for key in keys: self.last[key] = now
        return tot, cached, cost

# ----------------------------------------------------------------- strategies
SHARED = [("tools", TOOLS_TOK), ("static", STATIC_TOK)]

def msg_segs(chat, msgs):
    return [(("m", chat, m[1]), m[2]) for m in msgs]

class Stateless:
    """Full rebuild every call. layout: 'naive' (dyn in system), 'oai_impl' (current openai mode),
    'oai_fixed' (chunk-aligned head, ambient note in tail), with chunk size C and window W."""
    def __init__(self, layout, C=16, W=40):
        self.layout, self.C, self.W = layout, C, W
        self.dynv = collections.Counter(); self.chunk = {}; self.head = {}
    def turn(self, t, prev_ts):
        chat = t["chat"]
        if t["dyn_changed"] or chat not in self.dynv: self.dynv[chat] += 1
        dyn = (("dyn", chat, self.dynv[chat]), dyn_size(chat))
        chat1 = (("chat1", chat), CHAT1_TOK)
        amb = [(("amb", chat), AMBIENT_TOK)] if t["ambient"] else []
        if self.layout == "naive":
            win = window(chat, t["ts"], self.W)
            segs = SHARED + [chat1, dyn, (("hdr", chat, t["ambient"]), HEADER_TOK + (AMBIENT_TOK if t["ambient"] else 0))] + msg_segs(chat, win)
            return [segs], [[1, 3]]
        if self.layout == "oai_impl":
            win = window(chat, t["ts"], self.W)
            frozen, unfrozen = self._partition_impl(chat, win)
            hdr = (("hdr", chat, t["ambient"]), HEADER_TOK + (AMBIENT_TOK if t["ambient"] else 0))
            segs = SHARED + [chat1, hdr] + msg_segs(chat, frozen) + [dyn] + msg_segs(chat, unfrozen)
            return [segs], [[1, 3 + len(frozen)]]
        if self.layout == "dynlast":
            return self._append_dynlast(t, chat, chat1, dyn, amb)
        if self.layout == "oai_fixed":
            arr = MSGS.get(chat, []); end = upto(chat, t["ts"])
            head = self.head.get(chat)
            if head is None or end - head > self.W + self.C or head > end:
                head = max(0, end - self.W)
                head -= head % self.C if self.C > 1 else 0
                head = max(0, min(head, end))
            while end - head > self.W + self.C - 1:
                head += self.C
            self.head[chat] = head
            hist = arr[head:end]
            nfro = (len(hist) // self.C) * self.C
            frozen, tail = hist[:nfro], hist[nfro:]
            segs = SHARED + [chat1, (("hdr", chat), HEADER_TOK)] + msg_segs(chat, frozen) + [dyn] + msg_segs(chat, tail) + amb
            return [segs], [[1, 3 + len(frozen)]]
    def _append_dynlast(self, t, chat, chat1, dyn, amb):
        arr = MSGS.get(chat, []); end = upto(chat, t["ts"])
        head = self.head.get(chat)
        if head is None or head > end:
            head = max(0, end - self.W)
        while end - head > self.W + self.C - 1:
            head += self.C
        self.head[chat] = head
        hist = arr[head:end]
        segs = SHARED + [chat1, (("hdr", chat), HEADER_TOK)] + msg_segs(chat, hist) + [dyn] + amb + [(("instr", chat, t["ts"]), 20)]
        return [segs], [[1, 2 + len(hist)]]
    def _partition_impl(self, chat, items):
        # port of SessionDeltaTracker.partition_chunked_history (head re-snaps when it leaves the window)
        C = self.C; st = self.chunk.setdefault(chat, {"head": 0, "fend": 0}); ids = [m[1] for m in items]
        if not items: return [], []
        if st["head"] == 0 or st["head"] not in ids:
            st["head"] = ids[0]
            if st["fend"] < st["head"] or st["fend"] not in ids:
                n = (len(items) // C) * C; st["fend"] = items[n - 1][1] if n > 0 else 0
        hi = next((i for i, m in enumerate(items) if m[1] >= st["head"]), 0)
        act = items[hi:]; fc = 0
        if st["fend"] > 0:
            for i, m in enumerate(act):
                if m[1] <= st["fend"]: fc = i + 1
        if len(act) - fc >= C:
            fc += ((len(act) - fc) // C) * C; st["fend"] = act[fc - 1][1]
        return act[:fc], act[fc:]

class DiffSession:
    """Append-only session (the agy idea, sent as a growing messages array). rebuild: 'auto' or int growth
    budget; cold: idle seconds after which the next turn rebuilds; fold=True keeps chunk-aligned history
    above the session log so a rebuild re-uses it (hybrid)."""
    def __init__(self, growth="auto", cold=900, fold=False, C=16, W=40, read=.1, gmin=4000, gmax=48000, extra=0):
        self.extra = extra
        self.growth, self.cold, self.fold, self.C, self.W = growth, cold, fold, C, W
        self.read, self.gmin, self.gmax = read, gmin, gmax
        self.s = {}; self.stats = collections.defaultdict(lambda: {"g": 1200.0, "n": 0}); self.head = {}
        self.rebuilds = collections.Counter(); self.grow_log = []
    def _budget(self, chat, boot_unc):
        if self.growth != "auto": return self.growth
        g = max(200.0, self.stats[chat]["g"]); k = 1.15; c_eff = .9 * self.read + .1
        best = math.sqrt(2 * boot_unc * g / (k * c_eff))
        return max(self.gmin, min(self.gmax, best))
    def turn(self, t, prev_ts):
        chat = t["chat"]; s = self.s.get(chat); now = t["ts"]
        reason = None
        if s is None: reason = "new"
        elif self.cold and now - s["last"] >= self.cold and s["log_tok"] > 0: reason = "cold"
        elif s["log_tok"] >= s["budget"]: reason = "growth"
        new = since(chat, s["upto"], now) if s else []
        if reason:
            self.rebuilds[reason] += 1
            end = upto(chat, now); arr = MSGS.get(chat, [])
            if self.fold:
                head = self.head.get(chat)
                if head is None or head > end or end - head > self.W + self.C:
                    head = max(0, end - self.W); head -= head % self.C
                while end - head > self.W + self.C - 1: head += self.C
                self.head[chat] = head
                hist = arr[head:end]
                nfro = (len(hist) // self.C) * self.C
                base = SHARED + [(("chat1", chat), CHAT1_TOK + PROTO_TOK)] + msg_segs(chat, hist[:nfro]) + \
                       [(("dynsnap", chat, now), dyn_size(chat))] + msg_segs(chat, hist[nfro:])
            else:
                win = arr[max(0, end - self.W):end]
                base = SHARED + [(("sys", chat, now), CHAT1_TOK + PROTO_TOK + dyn_size(chat))] + \
                       [(("boot", chat, now), HEADER_TOK + sum(m[2] for m in win))]
            boot_unc = sum(x[1] for x in base[2:])
            s = {"segs": base, "log_tok": 0, "upto": now, "last": now, "budget": self._budget(chat, boot_unc), "n": 0}
            self.s[chat] = s
            if t["ambient"]: s["segs"] = s["segs"] + [(("amb", chat, now), AMBIENT_TOK)]
            user = []
        else:
            add = t["diff"] + sum(m[2] for m in new if not m[3]) + (AMBIENT_TOK if t["ambient"] else 0) + 10 + self.extra
            user = [(("u", chat, now), add)]
        return self._steps(t, s, user, chat, now)
    def _steps(self, t, s, user, chat, now):
        reqs = []; segs = s["segs"] + user; grow = sum(x[1] for x in user)
        for i, out in enumerate(t["outs"]):
            reqs.append(list(segs))
            add = [(("a", chat, now, i), min(out, 1500))]
            if i < len(t["step_add"]): add.append((("tr", chat, now, i), t["step_add"][i]))
            segs = segs + add; grow += sum(x[1] for x in add)
        s["segs"] = segs; s["log_tok"] += grow; s["upto"] = now; s["last"] = now; s["n"] += 1
        self.grow_log.append(grow) if user else None
        st = self.stats[chat]; st["g"] = grow if st["n"] == 0 else st["g"] + .2 * (grow - st["g"]); st["n"] += 1
        return reqs, None

def run(strategy, prov, seed=1, read=None):
    cache = Cache(prov, seed)
    if read is not None: cache.p["read"] = read; tot = cached = cost = calls = 0; prev = {}
    out_tok = 0
    for t in TURNS:
        res = strategy.turn(t, prev.get(t["chat"]))
        if isinstance(strategy, DiffSession):
            reqs, _ = res
            for segs in reqs:
                n = len(segs); bps = [1, n - 1]
                a, b, c = cache.call(segs, t["ts"], bps); tot += a; cached += b; cost += c; calls += 1
        else:
            reqs, bps = res; segs = reqs[0]
            # tool steps: the same request plus the step's assistant/tool messages
            ext = list(segs)
            for i, out in enumerate(t["outs"]):
                a, b, c = cache.call(ext, t["ts"], [bps[0][0], bps[0][1], len(ext) - 1]); tot += a; cached += b; cost += c; calls += 1
                ext = ext + [(("a", t["chat"], t["ts"], i), min(out, 1500))]
                if i < len(t["step_add"]): ext.append((("tr", t["chat"], t["ts"], i), t["step_add"][i]))
        out_tok += sum(t["outs"])
        prev[t["chat"]] = t["ts"]
    return dict(calls=calls, prompt_per_call=tot / calls, cached_share=cached / tot, cost_per_call=cost / calls,
                out_per_call=out_tok / calls, attr={k: v / calls for k, v in cache.attr.items()})

if __name__ == "__main__":
    print("turns", len(TURNS), "chats w/ msgs", len(MSGS))
