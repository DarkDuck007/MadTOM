# P0 contracts: `src/history/info_score.py` and `src/history/segments.py`

Tests: `NoxChat/tests/test_info_scorer.py`, `NoxChat/tests/test_segments.py` (written first; they are the contract).
Design background: SEG §A (scorer) and §B.1–B.3 (segments). Where this file is more specific, it wins.

Both modules are **pure**: stdlib + numpy only. No `asyncio`, `aiosqlite`, `qdrant`, `src.config`, `src.db`,
`sklearn` imports. They are imported by the eval scripts, by Nox's lab RPCs and (later) by the live adapters.

## info_score.py

```python
FLAGS: dict[str, int]      # NUMBER, DATETIME, URL, PHONE_EMAIL, MENTION, CODE, QUESTION, MEDIA_TEXT, FORWARD,
                           # PLACEHOLDER, LAUGH_ONLY, EMOJI_ONLY, REPEAT, HARD_RULE = 1<<0 .. 1<<13 (persisted; never reorder)
def flag_names(flags: int) -> list[str]            # in bit order
def normalize(text: str) -> str
def tokens(text: str) -> list[str]                 # re.findall(r"\w+", normalize(text)); shared with segments.py

@dataclass(frozen=True)
class MessageMeta:
    is_bot: bool = False; is_reply: bool = False; reply_target_is_question: bool = False
    is_forward: bool = False; media_kind: str | None = None; media_text: str = ""
    prev_texts: tuple[str, ...] = ()               # chat's recent messages (newest last), for novelty / REPEAT

def feature_dim(hash_bits: int = 18) -> int        # 2**hash_bits + N_DENSE
def featurize(text, meta=None, *, hash_bits=18) -> tuple[np.ndarray[int64], np.ndarray[float32]]
class ScoreResult(NamedTuple): score: float | None; flags: int
class InfoScorer:
    kind: str     # "heuristic" | "linear"
    version: int  # heuristic = 0; linear = from the file
    @classmethod heuristic(cls) -> "InfoScorer"
    @classmethod load(cls, path: str | None) -> "InfoScorer"   # missing/None/corrupt -> heuristic (log nothing; pure)
    def score(self, text, meta=None) -> ScoreResult
    def explain(self, text, meta=None) -> dict   # score, flags, flag_names, version, kind, normalized,
                                                 # top_features [{feature, weight}] (<= 12), rule (str|None)
def save_linear_model(path, *, weights, bias, calib_x, calib_y, version, meta: dict, hash_bits) -> None
```

**normalize:** `ي→ی`, `ك→ک`, ZWNJ→space, strip tatweel, Persian/Arabic-Indic digits→ASCII, NFKC, lowercase,
collapse runs of 3+ identical characters to 2, remove `<…>` markup tags (keep inner text), collapse whitespace,
strip. Only the first 2,000 chars are scored; length features use the full length.

**Hard rules (applied before and after the model, for both kinds):**
1. Placeholder → `(None, PLACEHOLDER)`. Placeholder = the whole text matches
   `^\[(Voice Note|Audio Clip|Video Note|Video message|Audio File)[^\]]*\]\s*$` or `^\[Audio processing disabled\]\s*$`
   (a header without a transcript or caption). A header followed by a transcript is not a placeholder.
2. Empty after removing emoji/punctuation/whitespace, and no `media_text` → `0.02` + HARD_RULE.
3. Laughter-only (after normalize: only `خ`, `ه`, `ha`, `he`, `lo+l`, `lmao+`, `😂`, `🤣`, spaces) → `0.03` +
   LAUGH_ONLY + HARD_RULE. Emoji-only → `0.04` + EMOJI_ONLY + HARD_RULE.
4. PHONE_EMAIL / URL / DATETIME / money-with-unit / CODE present → floor `0.6` (final = max(model, 0.6)).
5. REPEAT: normalized text equals one of `prev_texts` (normalized), or token-set Jaccard ≥ 0.9 with one of them,
   and the text has ≥ 2 tokens. REPEAT caps the score at `0.15`.

**Flags:** NUMBER (any digit run), DATETIME (clock time `\d{1,2}[:.]\d{2}`, ISO date, `ساعت <n>`, weekday or month
names fa/en, `فردا/امروز/دیروز/پس‌فردا/tomorrow/today/yesterday` + a number or time word), URL, PHONE_EMAIL
(Iranian mobile `09\d{9}` with optional spaces/dashes, `+98…`, international `+\d{8,}`, email), MENTION (`@\w{3,}`),
CODE (triple backticks or ≥ 2 lines that look like code), QUESTION (`?` or `؟`, or fa question words: `کی`, `چرا`,
`چطور`, `کجا`, `چند`, `چی`, `آیا`; en wh-words at the start), MEDIA_TEXT (`len(media_text.strip()) ≥ 20`, or a
voice/audio transcript in the text), FORWARD (`meta.is_forward`).

**Heuristic (v0):** `score = sigmoid(Σ w·dense)` with hand-set weights over: log char length, token count, distinct
token ratio, digit share, flags, `is_bot`, `media_text` length, short common Persian/Finglish/English filler words
(a small built-in list: `باشه, اوکی, آره, نه, عه, اهوم, اها, مرسی, ممنون, ok, okay, lol, bashe, mersi, aha, jk, ye, na`)
→ strongly negative when the message is only filler words. Must satisfy the test thresholds; it is a stand-in.

**Linear (trained):** features = signed hashed char n-grams (2–4, inside word boundaries ` word `) + word unigrams +
bigrams (hash = `zlib.crc32(prefix+gram)`; sign from one more bit of the same hash; prefixes `c:`, `w:`, `b:`), each
value = sign × 1/√n_grams_of_that_family; plus `N_DENSE` dense features at indices `2**hash_bits + i`. Score =
`sigmoid(w[idx]·val + bias)` then isotonic map (`np.interp(p, calib_x, calib_y)`; empty calib = identity), then hard
rules. Weights are stored as float16 in the `.npz` together with `bias`, `calib_x`, `calib_y`, `version`, `hash_bits`,
and `meta_json`.

## segments.py

```python
@dataclass(frozen=True)
class SegmentParams:
    window_base_messages=15; window_max_messages=40; max_chars=1600; gap_minutes=30; max_age_hours=6.0
    settle_seconds=300; placeholder_final_after_s=1800; keep_threshold=0.45; bot_keep_threshold=0.6
    sparse_fact_min=0.6; min_kept=3; min_info_mass=2.5; min_distinct_tokens=25; overlap=2; overlap_top=0
    oversized_chars=1000; chunk_chars=1200; chunk_overlap=150; answer_window_s=120; answer_trunc=80
    bot_trunc=300; reply_prefix_chars=60
@dataclass
class Member: row_id: int; role: str; line: str            # role "owned" | "context"
@dataclass
class Segment:
    chat_id: int; first_row_id: int; last_row_id: int; start_ts: int; end_ts: int
    kind: str          # "normal" | "sparse" | "skipped" | "oversized"
    close_reason: str  # "gate" | "chars" | "max_messages" | "gap" | "archive" | "oversized" | "max_age" | "end"
    members: list[Member]; info_mass: float; sender_ids: list[int]; is_archived: bool; text_hash: str
@dataclass
class BuildResult: segments: list[Segment]; cursor_row_id: int; pending_row_ids: list[int]
def build_segments(rows: list[dict], params: SegmentParams, *, now_ts: int, final: bool = False) -> BuildResult
def render(segment: Segment) -> str
```

Row dict keys: `id, chat_id, user_id, sender_name, text, ts (unix s), is_bot, reply_to_row_id, info_score
(float|None), info_flags, is_archived`. Rows are chronological, one chat, no status rows.

**Eligibility.** A row is eligible when `now_ts - ts ≥ settle_seconds` and it has a score, or when it is a
PLACEHOLDER/unscored row older than `placeholder_final_after_s` (then treated as score 0 with its current text).
The builder never looks past the first ineligible row: everything from there on is pending.

**Window loop** (starting after the cursor, which is 0 or the last row of the previous closed segment):
1. Add eligible rows one at a time. Before adding a row, check for a hard boundary between the previous row
   and this one: `archive` (is_archived changes), `gap` (`ts` difference > `gap_minutes*60`; 0 disables) or
   `oversized` (the row's text ≥ `oversized_chars`). On a boundary, close with that reason.
2. If adding the row would make the rendered kept text exceed `max_chars`, close before it with `chars`.
3. After adding: if the window has ≥ `window_base_messages` rows and the gate passes → close `gate`. If it has
   `window_max_messages` rows → close `max_messages`.
4. No eligible next row: if `now_ts - window_first_ts > max_age_hours*3600` → close `max_age`; else if
   `final` → close `end`; else the window stays open (its rows are pending, cursor unchanged).

**On close:** gate passes → `normal`. Otherwise (`gate_at_cap`): if a kept owned row has `info ≥ sparse_fact_min`
→ `sparse`, owning the kept rows with `info ≥ keep_threshold` plus their question/answer partners. Otherwise
`skipped`: owns every raw row in the window, renders `""`. The close reason is what ended growth, whatever the
gate outcome.

**Keep rule (contextual, A.4):** kept if `info ≥ keep_threshold` (bots: `bot_keep_threshold`); or it answers a kept
QUESTION row (`reply_to_row_id` points at it, or it's the next row by a different sender within
`answer_window_s`) and isn't LAUGH_ONLY/EMOJI_ONLY (line truncated to `answer_trunc` chars + `…`); or it has
MEDIA_TEXT. Never kept: REPEAT rows, bot rows below `bot_keep_threshold`. A kept bot line is truncated to
`bot_trunc` + `…`.

**Gate:** kept owned ≥ `min_kept`; `info_mass` (Σ info of kept owned) ≥ `min_info_mass`; distinct `tokens()` over
the owned lines ≥ `min_distinct_tokens`; at least one owned row from a human.

**Overlap:** a new window starts with the last `overlap` owned rows of the previous `normal`/`sparse` segment as
`context` members (they count for rendering and the char cap, not for the gate), unless a gap or archive boundary
separates them. With `overlap_top=k` (rev 3, user's variant EU), the next window also gets the `k` highest-scored other kept rows of the closed segment as context, in chronological order.

**Oversized rows:** become their own segments, one per chunk of ≤ `chunk_chars` on sentence or newline boundaries
with `chunk_overlap`, each `kind="oversized"`, `close_reason="gate"`, the row as the only owned member.

**Render:** one line per member, `"<sender_name>: <text>"`; `(re: «first reply_prefix_chars chars»)` before the text
when the row replies to a row that isn't a member of this segment and is present in `rows`. Text cleaning: drop
`<…>` tags, URLs → `domain/path` (no query or fragment), runs of ≥ 3 emoji → one emoji, collapse whitespace. No
dates or timestamps. `text_hash = sha1(render(seg))`. `info_mass` and `sender_ids` cover the owned members only
(for `skipped`: all raw rows).
