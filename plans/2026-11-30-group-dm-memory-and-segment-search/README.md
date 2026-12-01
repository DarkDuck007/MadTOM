# Group → DM memory + information score + segment search: one combined rollout

Date: 2026-11-30. Status: **proposal** (nothing below is implemented yet).

Combines and replaces the two proposals as the plan of record:

- [NoxChat/Group_To_DM_Memory_Plan.md](../../NoxChat/Group_To_DM_Memory_Plan.md) (rev 3, 2026-11-27), called **G2DM** below
- [NoxChat/Message_Info_Score_and_Segment_Embedding_Plan.md](../../NoxChat/Message_Info_Score_and_Segment_Embedding_Plan.md) (2026-11-19), called **SEG** below

Both documents stay as the detailed design reference: rubric, scorer pipeline, gate rules, eval experiments, tool
schemas. This plan decides **what ships in which order**, fixes where the two designs disagree or are out of date
with the code, and adds the edge cases that only appear when the two run together. If this plan and an older one
disagree, this plan wins.

---

## 1. What changed since the two plans were written (verified 2026-11-30)

| # | Finding | Effect on the plan |
|---|---|---|
| F1 | **Nothing is implemented.** No `scope.py`, `shared_groups.py`, `info_score.py`, `segments.py`, `eval/`, `embed_gate.py`, and no new columns. | Both start from zero. |
| F2 | **Name collision.** `chat_membership_events` already exists ([schema.py:630](../../NoxChat/src/db/schema.py#L630), [membership.py](../../NoxChat/src/db/membership.py)). It records *Nox's own* left/removed/added events for transcript markers, with a different schema. | User join/leave goes in a **new table `chat_user_membership`**. Nox's own status comes from the existing table plus a new `chats.bot_status` column. |
| F3 | **No join/leave data for users exists.** `is_status=1` rows (323 on tp1) are Nox's own "one moment, listening…" lines, not Telegram service messages. No handler reads `new_chat_members`, `left_chat_member` or `chat_member` updates. | G2DM §4.3 assumed a backfill from status rows, and that isn't possible. For all existing history the floor is **U's first message** in G (the fail-safe fallback). Join/leave capture starts in Phase 1, so floors get precise for new joins only. |
| F4 | **Data volume more than doubled.** 232k messages (SEG measured 106k); **~13k/day over the last 7 days** (SEG assumed 5k/day). | SEG's cost estimates are 2.5–3× low. Steady state ≈ 650 windows/day ≈ **10 CPU-min/day**, right at SEG's C.5 limit. Backfill ≈ 11–12k windows ≈ **3 h CPU**. See §7 (risk R1) and the Phase 4 backfill rules. |
| F5 | **Tools are global.** `ToolRegistry.get_openai_tools()` returns one list for every chat ([registry.py:183](../../NoxChat/src/tools/registry.py#L183)); only guest turns filter it, with an allowlist. There is no "list only in DMs". | A small **per-chat-type tool filter** in the dispatcher (stable per chat, so prompt caching is unaffected). Handlers still refuse outside real DMs. |
| F6 | Cross-chat checks: `cross_chat_memory` is read in 8 places ([dispatcher.py:1664](../../NoxChat/src/telegram/dispatcher.py#L1664), [commands.py:298](../../NoxChat/src/telegram/commands.py#L298), [hybrid_search.py:145](../../NoxChat/src/memory/hybrid_search.py#L145), [repository.py:587,635](../../NoxChat/src/db/repository.py#L587), [qdrant_store.py:121,147,176](../../NoxChat/src/memory/qdrant_store.py#L121)). The extractor's dedup (`_commit_plain`, `_commit_person_fact`, `_note_similar`) still drops whatever `search_similar` returns. | G2DM §5.1 (split read and write scope) still applies unchanged and is the first piece of work. |
| F7 | Production shape (tp1): 81 groups/supergroups, 172 DMs, 34 guest chats; **109 users are active in groups and also have a DM with Nox; at most 8 groups per user**; 106 users wrote in ≥ 2 groups in 90 days. Active memories: 612 group, 287 DM, 0 global. | `max_groups: 15` is enough. A cold resolve costs ≤ 8 `getChatMember` calls. Group memories outnumber DM memories 2:1, so the passive recall cap (`max_per_turn`) matters. |
| F8 | Guest sessions use **negative synthetic chat ids** with `chat_type` `guest_group`/`guest_private` ([guest.py](../../NoxChat/src/telegram/guest.py)). | Candidate queries must filter on `chat_type IN ('group','supergroup')`. A negative id alone doesn't identify a group. |
| F9 | Stateful sessions already diff recalled memories (`seen_memory_hashes`) and have `reset_chat(reason)` ([session_tracker.py:156](../../NoxChat/src/persona/session_tracker.py#L156)). | The G2DM context-diff design fits as written. A revoked group uses `reset_chat(reason="shared_group_revoked")`. |
| F10 | New features since the plans: file bundles, sandbox VMs, chat PDFs, deep sleep, bans, `ignore_user`, native tool calls. | New invariant **I9** (no cross-chat artifact access) and new edge cases (§5). |

---

## 2. One architecture, shared by both features

The two plans meet at one question: **which message rows may this turn see, and how is each hit checked?** Build
that once, in Phase 1, and route both lexical and semantic retrieval through it.

```
                 ┌─────────────── ChatScope ─────────────────┐
 search_chat_history ──► single(chat_id)                     │  per chat: row-id windows [from, to),
 group_recap / search_shared_groups ──► shared(U)            │  include_archived rule, is_status = 0
                 └──────────────┬────────────────────────────┘
                                │
        lexical (FTS + rank_documents)    semantic (Qdrant segments, Phase 5)
                                │                 │ filter: should[(chat_id=G ∧ end_ts ≥ floor_G)]
                                ▼                 ▼
                      validate_rows(scope, row_ids)   ◄── the only gate; drops anything outside a window
                                │
                       info_score (Phase 3): tiebreak, filler-free recap/context
```

| Shared piece | Module | Built in | Used by |
|---|---|---|---|
| `ChatScope` (list of `(chat_id, windows)`), `ChatScope.single(chat_id)`, `validate_rows()` | `src/history/scope.py` | P1 | `search_chat_history`, shared tools, segment retrieval |
| `MemoryScope` (read vs write) | `src/memory/scope.py` | P1 | recall, extractor, `<forget>`, `/memories`, consolidation, hubness |
| Membership: `is_member` cache factored out of `discussion.py`; `chats.bot_status`; `chat_user_membership` | `src/telegram/membership_check.py`, `src/db/membership.py` | P1 | eligibility (P2), discussion (unchanged behaviour) |
| `shared_groups.eligible_groups(U)` | `src/memory/shared_groups.py` | P2 | hint, tools, recall |
| `InfoScorer` (pure) | `src/history/info_score.py` | P0 (eval), live in P3 | search, recap, segmenter, hint activity |
| `build_segments` (pure) | `src/history/segments.py` | P0 (eval), live in P4 | embedder |
| `EmbedGate` | `src/memory/embed_gate.py` | P4 | every `embed_query` / `embed_passages` caller |

Cross-feature rules that neither original plan stated:

1. **Row ids are the unit of visibility.** Windows, segment members (`first_row_id`/`last_row_id`) and memory
   provenance (below) all use `messages.id`. Timestamps are only used for display and Qdrant pre-filters.
2. **Memory provenance.** From Phase 1, new memories record `source_chat_id`, `source_first_row_id` and
   `source_last_row_id` (the reflection batch they came from), so the G2DM floor check is exact for new
   memories. Old rows fall back to `updated_at ≥ floor_ts`. This also gives SEG's labelling a "led to a memory"
   signal (SEG §1.4 said one couldn't be built).
3. **One query vector per turn.** Shared-group memory recall reuses the DM recall query vector. It never embeds
   a second time.
4. **Segments are rendered for the reader, not reused as stored.** A semantic hit from a group is re-rendered
   from SQLite with only the members inside U's window (G2DM §8). A segment whose owned members are all outside
   the window is dropped. The stored text is never returned.
5. **Opt-outs filter at query time and delete nothing.** `dm_share=0`, `/groupmemory off` and
   `semantic_index=0` all act as filters. Only `semantic_index=0` additionally deletes that chat's vectors.

---

## 3. Invariants (each has a test before its phase ships)

I1–I8 exactly as in G2DM §0 (direction, both members now, U could have seen it, read-only, no enumeration,
untrusted, opt-outs win, real DMs only). Added:

| # | Invariant |
|---|---|
| I9 | **No cross-chat artifacts.** The DM can see group *text* (and media descriptions) only. File bundles, chat PDFs, sandbox files, saved images/stickers and `BUNDLE-`/PDF handles of a group are never resolvable from the DM. Recap lines show `[photo: description]`, not handles. |
| I10 | **Search parity.** With semantic search on, an exact/literal query returns the same top results in the same order as lexical-only (SEG A.6/B.8). |
| I11 | **Unscored ≠ average.** `info_score IS NULL` is never treated as a number. Filler-free paths fill from unscored rows last, and never drop them. |
| I12 | **Background never blocks a reply.** No background embedding or scoring runs on the event loop, and an interactive embed waits at most one background batch (≤ 1.5 s). |

---

## 4. Phases

Durations are soak time on tp1 after deploy, not build time. Every phase ships behind its own flags (§6), so a
bad piece is switched off in config without a revert. Each phase also adds its Studio monitoring
(config-limits rule) and documents every new key in `docs/configuration.md`.

```
P0 eval      ████████████████████████··· (offline; no deadline: "take our time" — 2026-11-30)
P1 found.    ██████████                   (no behaviour change)
P2 pull                ████████████       (pilot: Danial)
P3 score+recall        ···· after Gate S, whenever that is
P4 shadow              ···· after Gate E
P5 serve / P6 GA       ···· after P4
```

The evaluation track has no deadline (user, 2026-11-30). P1 and P2 don't wait for it; P3a and P4 start only
when their gate passes.

### 4.0 Compute (user, 2026-11-30)

| Machine | Role | Budget |
|---|---|---|
| **Workstation** (this dev box, Core Ultra 7 258V; eGPU dock with **RTX 2070 Super 8 GB** arriving this week) | Eval coordinator; embedding worker; **all training** (scorer, later small models) | Whole CPU and GPU |
| **tp2** | Embedding worker (eval variants and the P4 backfill) | Whole CPU (SlideForge runs there: the worker runs at `nice 10` so its bot stays responsive) |
| **tp1** | Production. Embedding worker only for the P4 steady state and for small top-ups | `nice 19`, 2 threads, pauses while jobs run (SEG B.7) |

Consequences:
- **Distributed embedding.** `eval/chat_search/dist_embed.py` splits passages into shards (by text hash, so
  reruns are free), ships them to workers over ssh, runs `embed_worker.py` there (same jina-v3 ONNX model, CPU
  or CUDA provider) and merges the vectors into the workstation's `vec_cache.sqlite`. Workers get the text
  only, never the database. A worker that disappears has its shards re-queued.
- **Vector parity check.** Before any GPU or remote vector is used, the worker embeds a fixed 200-passage
  probe set, and the coordinator requires cosine ≥ 0.999 against the workstation CPU vectors. Otherwise that
  worker is rejected for that model.
- **Backfill is off-box (P4).** Production renders segments, exports `(segment_id, text_hash, text)` in
  batches, the workers embed them, and tp1 imports `(segment_id, text_hash, vector)` only if the segment's
  current `text_hash` still matches (otherwise it's re-queued as stale). Nothing heavy runs on tp1, so the
  01:00–08:00 window and the 60 CPU-min/day backfill cap are dropped. tp1 handles only the steady state
  (~10 CPU-min/day) and can hand that off too if the gate latency suffers.
- **Data handling.** Snapshots and passage shards stay on the three machines and are deleted from tp2 after
  each run (`dist_embed.py --cleanup`). Nothing goes to a third party except the labelling calls (SEG A.3).

### 4.0b Small models track (workstation GPU; after Gate S, separate plan per model)

The scorer's labelling, feature and eval harness is built so the same pipeline can train more small
classifiers. Each one would replace or gate an LLM call, so each must beat "always call the LLM" on a
held-out set before it ships, and starts in shadow (logged, not acted on):

| Candidate | Replaces / improves | Labels from |
|---|---|---|
| **Ambient check gate** | Skips ambient/background-listening LLM checks that historically answered "stay silent" | `turn_log` (ambient vs. replied) + transcripts |
| **Reaction picker** | Reacts to a message without an LLM call sometimes; widens the reaction set (Nox sticks to a few) | Nox's past reactions + human reactions to the same message |
| **Nudge classifier** | Detects turns where Nox should use a tool or follow an instruction it tends to ignore, and adds a one-line nudge to that turn | Transcripts where a later correction / retry shows a missed tool call |
| **Info score v2** | A fine-tuned small transformer (e.g. multilingual MiniLM) if hashed LR misses Gate S | Same labels |

These are written down here so the P0 data (snapshot, labels, cache) is kept in reusable formats. Each one
gets its own dated plan when it starts.

### P0: Evaluation track (offline, runs in parallel with P1–P2)

SEG Part C and Phase 0a/0b, unchanged except for:

- **Fresh snapshot.** The corpus is 2.2× larger. Distributed embedding (§4.0) makes the **full 4–6 week
  window of 10–12 chats (~60–80k messages)** affordable, and E1 (per-message embedding) can run on the whole
  corpus, not only a subset.
- **Heuristic v0 scorer first.** `info_score.py` ships with a hand-weighted fallback (version 0) used when no
  trained model file exists. It lets the Studio lab score text immediately and is the E-baseline the trained
  model must beat. It is never used for Gate S.
- **Cross-chat query subset (new).** 40 questions asked "from a DM" (for example, "the game I said I was
  building") whose answer is in one of that user's shared groups. Systems are scored on a `ChatScope.shared`
  corpus. This tests the P5 use case before anything ships.
- **Cost model at 13k/day.** `bench_tp1.py` reports CPU-min/day at the current rate *and* at 2× (growth). The
  C.5 budget (< 10 CPU-min/day) must hold at the current rate. At 2× it must stay under 20, or the report
  recommends MiniLM (E8) or a higher `keep_threshold`.
- **Pure modules are the contract.** I write `tests/test_info_scorer.py` and `tests/test_segments.py` first.
  codex implements `info_score.py`/`segments.py` against them. agy writes the mechanical eval scripts. I write
  the metrics, question rules and ship-criteria check myself.
- **Monitoring and testing from Studio** (user request): a "Search Lab" tab in the NoxAI plugin
  - scores a pasted text, or the last N messages of a chat, with flags, the top contributing features and the
    model version
  - shows the segments those messages would form, with gate outcomes, using the live scorer and `segments.py`
  - shows the eval pipeline status: stage, labels done per labeller, audit progress, training metrics, and
    shards per worker (workstation/tp2/tp1) with throughput
  - shows the P1 membership capture (bot status per group, recent user join/leave events)

  It uses one generic `NoxLabCall(method, payload_json)` RPC through the probe, restricted to an allowlist of
  `lab_*` handlers, so later phases add lab views without new proto messages. Eval status is a small numbers-only
  JSON that the coordinator pushes to tp1 (`data/eval_status.json`). It never contains message text.

**Exit (two gates, used later):**
- **Gate S (scorer):** SEG A.3 acceptance met (AUC ≥ 0.90, label-3 recall ≥ 0.97 at the gate threshold, slice
  gaps ≤ 0.05, p99 < 0.3 ms on tp1). Unblocks P3's info-score part.
- **Gate E (embedding):** SEG C.5 ship criteria met, plus cross-chat subset recall@5 ≥ lexical + 15 pts.
  Unblocks P4. If Gate E fails, P4–P5 become "filtered windows without semantic serve", or are dropped. P1–P3 do
  not depend on it.

### P1: Foundations (no user-visible change) · soak 5–7 days

Everything that later phases rely on, deployed and *accumulating data* as early as possible: join events
collected now are the precise floors used in P2.

1. **Read/write memory scope split** (G2DM §5.1). `MemoryScope` replaces all 8 `cross_chat_memory` checks
   (F6). Extractor dedup, `<forget>`, consolidation proposals, hubness `record` and hot memory use
   `write_scope` only. This closes the existing hazard where a DM `<remember>` drops a group memory when
   `cross_chat_memory: true`.
2. **`ChatScope` refactor** of `ChatSearchRepository.search` (single-chat callers unchanged) plus
   `validate_rows()`.
3. **Nox's own membership persisted:** `chats.bot_status`/`bot_status_at`, written by `handle_my_chat_member`,
   `leave_group_chat` and the "already left" path. `_left_chats` becomes a cache loaded from it at startup.
   Initial backfill: the latest event per chat in the existing `chat_membership_events` (left/removed → `left`,
   added → `member`). Otherwise NULL, which means "verify lazily with `getChatMember(G, bot_id)`".
4. **User membership capture:** a new `chat_user_membership(chat_id, user_id, kind, at_row_id, at_ts, source)`
   table, filled from `new_chat_members`/`left_chat_member` service messages (a new handler; these must not
   create ledger rows or trigger replies) and from a `chat_member` handler. Registering that handler makes
   aiogram add `chat_member` to `allowed_updates`; Telegram delivers those updates only where Nox is admin.
   `migrate_to_chat_id` is recorded as an alias row for the future.
5. **Index** `messages(user_id, chat_id, id)`. On a 300 MB DB, build it in `init_db`, timed. If it takes over
   10 s, build it in a one-off script before the deploy restart.
6. **Prefs tables:** `chats.dm_share`, `chats.semantic_index`, `user_prefs(user_id, group_memory)`, all NULL =
   default. No commands yet.
7. **Memory provenance columns** (§2 rule 2), written by the extractor for new memories.
8. **Per-chat-type tool filter** in the dispatcher (F5): `ToolRegistry` gets a `chat_types` attribute per tool
   (default all), and the dispatcher filters by the current chat's type. Nothing uses it yet.
9. **Config skeleton:** `memory.group_to_dm` (G2DM §3, `enabled: false`) and `chat_search.info_score` /
   `chat_search.semantic` (SEG B.9, all disabled), parsed and validated.

**Studio:** in the Memories/RAG tab, a per-chat "membership" panel (bot status, recent user join/leave
events), so I can confirm on production that capture works.
**Tests:** the full existing suite unchanged; I4 regression (with `cross_chat_memory: true`, a DM write leaves
the group memory active); `ChatScope.single` parity with current search on `tests/test_chat_search.py`;
membership handlers (join, leave, kick, rejoin, migration) on a fake bot; `bot_status` survives a restart.
**Exit:** deployed; at least one real join/leave captured on tp1; no change in reply latency or memory counts
(compare with a `/memories` export taken before the deploy).

### P2: Shared groups, pull layer (lexical) · pilot `[Danial]` · soak 7–10 days

G2DM phase 1: what the DM can *ask for*, with nothing injected except a one-line hint.

1. `shared_groups.py` resolver (G2DM §4), using P1's `bot_status`, `chat_user_membership` and `dm_share`.
   Floors: join event if one exists, else U's first message (F3). Grace defaults to 0.
2. `[SHARED GROUPS]` hint: context diff in agy mode, a dynamic block in openai mode (G2DM §6). Revoking a group
   calls `reset_chat(reason="shared_group_revoked")`.
3. Tools `group_recap` and `search_shared_groups` (lexical, `mode` without `semantic`), `chat_types={"private"}`,
   added to `agent.deferred_tools` so they cost a one-line brief in the tool list. `include_filler` exists but
   is ignored until P3.
4. Dispatcher: `<reply to>` targets that don't exist in the current chat are rejected (I6), for every chat, not
   only DMs.
5. Commands `/dmshare on|off` (group creator/admins) and `/groupmemory on|off` (DM). `/memories` is unchanged.
6. Guide topic `shared_groups` in `personas/_guides.yaml`.

**Studio:** a "Shared groups" panel: per pilot user, the eligible groups with floor, window and last active;
cache hits and misses; `getChatMember` latency and failures; tool calls, refusals and returned chars.
Delegated to agy (UI, never codex).
**Tests:** G2DM §11 for I1–I3 and I5–I8, plus I9, the hint/context-diff tests, `group_recap` and
`search_shared_groups`.
**Exit:** a week of real pilot use; zero eligibility or leak bugs; refusal text identical across the "not a
member", "Nox not in it" and "unknown" cases (checked in the transcripts); the hint emits fewer than 1 diff per
5 warm turns on average.

### P3: Information score live + passive group memory recall · soak 7–10 days

Two independent switches deployed together (both change "what the model sees", and both are cheap to undo):

**3a. Info score in production** (SEG Phase 1, needs Gate S).
- Columns `info_score`, `info_flags`, `info_version`; one `_apply_info()` on every write path (SEG A.5);
  `InfoSweeper` backfill (232k rows, about 25 s at 0.1 ms, in batches of 500 in a thread).
- Search: info score as the last tiebreak, the RRF-tail prior, filler-free filter-only results, smarter context
  neighbours, `include_filler` (SEG A.6), and index `(chat_id, is_archived, info_score)`.
- **Applied to G2DM:** `group_recap` returns the last N substantive messages by default and back-fills from
  filler only when short. `context_of` neighbours skip `LAUGH_ONLY`/`REPEAT`. The hint's "last active" ignores
  U's messages with `info_score < 0.1` (a lone "lol" doesn't make a group look active; unscored rows count, per
  I11).
- Debug RPC `explain_message_info`.

**3b. Passive recall from shared groups** (G2DM phase 2) for the pilot: `read_scope(dm, U)` with `scope: all`,
`max_per_turn: 3`, provenance labels, read-only group ids (`<forget>` refused with a note), `/memories` and
`search_memories` showing the group label. The floor uses provenance when present, else `updated_at`.

**Studio:** an info-score histogram per chat, keep rate, sweeper backlog and the "explain" view; a recall
breakdown of DM vs group-sourced memories per turn, and DM prompt tokens before and after.
**Tests:** write-path rescoring (SEG C.6) including `ON CONFLICT` and caption-arrival nulling; I10 (exact-quote
order unchanged); I11; recall caps; `<forget>` refusal; a session holding group memories is reset when the group
is revoked.
**Exit:** DM recall token cost within +10% (G2DM); no user-visible search regressions in the pilot; filter-only
searches return < 20% filler (sampled); sweeper backlog stays near 0.

**Widen the pilot at the end of P3** to users **you choose** at that point (2026-11-30). Their eligible groups
are logged before they're enabled, for a one-time sanity check.

### P4: Segment embedding in shadow · soak ≥ 7 days (backfill included)

SEG Phase 2 (needs Gate E), with the scope requirements from G2DM built in from the start:

1. Tables `msg_segments`, `msg_segment_members`, `segment_cursor` (SEG B.4). The Qdrant payload carries
   `chat_id, segment_id, start_ts, end_ts, first_row_id, last_row_id, sender_ids, is_archived, info_mass`.
2. `EmbedGate` wraps every existing embed call site (about 20 call sites). This lands **first, alone, for 2 days**,
   because it touches every interactive recall. Then the embedder: `SegmentEmbedder` (scheduler, write
   protocol, reconciler), stale/delete/archive invalidation (SEG B.5–B.6).
3. **Backfill off-box (§4.0):** tp1 renders and exports segment text in batches; the workstation (GPU when
   present) and tp2 embed; tp1 imports vectors whose `text_hash` still matches. Order: newest first, chats
   searched recently, then chats that are eligible shared groups for any pilot user, then the rest. No night
   window and no daily CPU cap on tp1 (it only imports). `backfill_max_age_days` (default 0 = all history) is
   still available.
4. Shadow mode: `enabled: true, serve: false`. Search ignores segments, but a shadow logger runs the semantic
   path for 10% of `search_chat_history` calls and logs the would-be hits (ids only) for comparison.

**Studio:** segments by state per chat, queue lag, backfill coverage %, embed ms/segment, `EmbedGate` waits
(p50/p95), pause reasons (audio/image/doc jobs, load), reconciler drift counts.
**Tests:** SEG C.7 `test_segment_embedder.py` in full; gate fairness (I12); "background pauses during
STT/image/doc jobs".
**Exit:** SEG Phase 2 exit (interactive `embed_query` p95 added latency < 300 ms; gate outcome distribution
within ±5 pts of the simulation; no reconciler drift) **and** measured steady-state CPU ≤ 10 min/day. If the
gate exceeds 300 ms, switch to the separate nice-19 worker process (SEG B.7) before P5.

### P5: Serve semantic search (own chat + shared groups) · soak 7–10 days

1. `search_chat_history`: semantic tier per SEG B.8 (auto fallback below 3 strong hits; `mode="semantic"`
   restored; timeout returns lexical results plus a flag; LRU query cache), with `validate_rows()` as the only
   gate.
2. `search_shared_groups`: `mode=semantic|auto` with **one** query embedding and **one** Qdrant query over all
   eligible groups (a `should` filter per group with its floor), then `validate_rows(ChatScope.shared(U))`, then
   re-rendering clipped to the window (§2 rule 4).
3. `group_recap`: a `unit: "segments"` option returns whole recent segments, so a recap never starts mid-topic.
   Message count stays the default until the pilot prefers segments.
4. Tool text and `docs/memory-and-rag.md` updated (no "there is no meaning-based search").

**Tests:** forged Qdrant hits (foreign chat, before the floor, archived, a deleted segment) are dropped; a
segment that crosses U's floor renders only the members after it; I10 parity with `serve: true`; an empty index
returns an honest empty result.
**Exit:** live `run_eval.py` within 3 pts of the simulated numbers (SEG); the cross-chat subset passes window
validation 100%; history-tool p95 latency < 1.5 s.

### P6: General availability and tuning · ~1 week, then ongoing

- `group_to_dm.pilot_user_ids: []` (everyone), after a week of P5 without incidents.
- A one-time notice in each group where sharing is on, sent **only** if you approve the wording (see Q2).
- Docs: README, `docs/memory-and-rag.md`, `docs/configuration.md`, `commands.md`.
- Tuning from telemetry: thresholds, `chat_semantic_min`, per-chat percentile floors (SEG F7). MiniLM (E8) only
  if CPU is tight.
- Optional follow-ups, each behind its own flag and A/B'd separately: filler collapsing in prompt history (SEG
  F1), reflection gating on info mass (SEG F2), learning from usage (SEG F3), the query router (SEG F4).

---

## 5. Edge cases from combining the two (in addition to G2DM §9 and SEG B.6)

| Case | Handling |
|---|---|
| Segment spans U's join (or a leave/rejoin gap) | Re-render from members inside U's window. Drop the segment if no owned member is inside. Its score is used for ranking only. |
| Segment is `stale`/`pending` after an edit in the group | Retrieval validates state (`embedded`/`stale` allowed) and renders the **current** text, so a DM never sees pre-edit text. |
| Group message deleted by Nox (`message_tools`) | Membership removed; the segment is re-gated (SEG B.6). `validate_rows` also drops rows that no longer exist. |
| `/clear` in a group | Segments get `is_archived`; G2DM follows `chat_search.include_archived` (default hidden) for recap, search and segments alike. |
| Admin turns `/dmshare off` | Filters immediately in the hint, tools and recall; cache invalidated; sessions holding group memories from it get `reset_chat`. Segments are kept (the group's own search still uses them). |
| Group sets `semantic_index = 0` | Its vectors are deleted. Its own search and G2DM fall back to lexical for that group, and nothing else changes. |
| Info scorer version bump during P4 | Rescore; segments whose keep set changed become stale, and the rest are untouched (SEG). G2DM is unaffected. |
| Placeholder (voice still transcribing) in the group | Recap shows it as `[voice: transcribing]`. It is not scored (NULL), and segments wait for it. Search finds it once the transcript lands. |
| User globally banned (`user_bans`) | No hint, tools or recall in their DM (Nox doesn't reply anyway); eligibility short-circuits on the ban. |
| `ignore_user` on U in a group | No effect on G2DM. Ignoring controls replies, not what U can read. Documented. |
| Deep sleep / bot-traffic gate in a group | No effect: G2DM reads the ledger and never posts to the group. |
| Guest mode in a group (`guest_group` id) | Never a source (F8), and the real group's row isn't touched by guest turns. |
| Cron job in U's DM uses the tools | Allowed. Eligibility is re-checked at run time; the floor is the same. |
| File bundle / PDF / sandbox file in a group | Described in recap/search text; handles are never usable from the DM (I9). |
| Studio direct chat (chat 0) | No sources, tools or hint (I8). |
| Pilot user's group members not in the pilot | Their group messages are visible to the pilot user, since they can read them in the group anyway. Their own DMs never get the feature until GA. |
| Supergroup migration | Old id gets `bot_status=left` and the alias is recorded. A later follow-up can merge windows across the alias; until then, history before the migration is not shared. |
| Two Nox instances / DB restore | Caches are in-memory and rebuilt from the DB; `bot_status` NULL → lazy verify. |
| Telegram rate limits on `getChatMember` | Concurrency 4, positive *and* negative cache, fail closed; the Studio panel shows the failure rate. |

---

## 6. Flags and config (all keys documented in `docs/configuration.md`)

| Flag | Phase on | Off = |
|---|---|---|
| `memory.group_to_dm.enabled` + `pilot_user_ids` | P2 | no hint, tools or recall (tools also filtered out) |
| `memory.group_to_dm.hint.enabled`, `.recap_tool.enabled`, `.search_tool.enabled` | P2 | that piece off |
| `memory.group_to_dm.memories.enabled` (new; G2DM had none) | P3 | DM recall back to own scope |
| `chat_search.info_score.enabled` | P3 | scores still written; search and recap ignore them |
| `chat_search.semantic.enabled` / `.serve` | P4 / P5 | no embedding / lexical only |
| `chat_search.semantic.backfill_max_age_days` (new) | P4 | — |
| `chat_search.semantic.shadow_sample_rate` (new, 0.1) | P4 | — |

Every limit (counts, chars, timeouts, caches, CPU budgets) is a config key with a default (config-limits rule).
`cross_chat_memory: true` still disables `group_to_dm`, with a startup warning (G2DM §3).

---

## 7. Risks

| # | Risk | Mitigation |
|---|---|---|
| R1 | CPU budget: 13k msgs/day puts tp1's steady-state embedding at the 10 CPU-min/day limit, and growth continues. | P0 measures at 1× and 2×; steady state can also be offloaded to the workstation/tp2 workers (§4.0); MiniLM (E8) or a higher `keep_threshold` as fallbacks. |
| R2 | Floors are coarse for existing members (first message, not join). | Fail-safe direction (less history); exact for joins after P1. Optional grace exists but defaults to 0. |
| R3 | `EmbedGate` adds latency to every recall. | Lands alone in P4 for 2 days, with a p95 metric and an immediate config bypass. |
| R4 | The LLM over-uses the pull tools ("check groups" on every DM turn). | Deferred tools; a guide rule "only when the user refers to something not in this DM"; telemetry calls/turn; per-turn call cap in config. |
| R5 | Prompt injection from group text in DMs. | Quoted and labelled (I6); nothing injected without a tool call except memory facts, which already pass extraction. |
| R6 | Labelling and eval take a long time (intended: no deadline). | P1–P2 don't depend on P0; only P3a and P4 wait. |
| R7 | eGPU (Thunderbolt) driver or CUDA trouble on the workstation. | Everything runs on CPU too; the GPU only speeds things up. Vector parity check (§4.0) before GPU vectors are used. |

---

## 8. Work split (delegation preferences)

- **Mine:** all test files; `MemoryScope`, `ChatScope`/`validate_rows`, the eligibility resolver, `EmbedGate`,
  retrieval fusion, the eval metrics and ship checks; reviewing every diff; all tp1 deploys.
- **codex:** pure `info_score.py`/`segments.py` (against my tests), `SegmentEmbedder`, the repository write-path
  hooks, the membership handlers.
- **agy (Neon; argon for heavier work):** eval scripts, `group_recap`/`search_shared_groups` handlers from the
  spec, all Studio panels (UI never goes to codex), docs.

---

## 9. Open questions (with the default I'll use if you don't answer)

1. ~~Pilot list for P3 widening~~: decided, you choose the users when P3 ends.
2. **GA notice in groups** ("Nox can recall this group in members' DMs; admins can `/dmshare off`"): send it
   or not? *Default: no notice; documented in `/help` only.*
3. **Bot messages in segments** (SEG open Q2): *Default: kept, truncated, in human-led windows only.*
4. ~~Backfill hours~~: decided, not needed (backfill is off-box, §4.0).
5. **`/semanticindex off` command for group admins** (SEG open Q4): *Default: add it in P5 next to `/dmshare`,
   with the same permission rule.*
6. **Filler collapsing in prompt history** (SEG F1): *Default: deferred to P6 as an A/B on one chat.*
