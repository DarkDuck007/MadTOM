# API-mode context caching: simulation (2026-12-07)

Question: with Nox moving from agy to a real API, is diff-based context (agy idea) or chunked history
(current `history_mode: openai`) the best way to keep dynamic context without breaking the prompt cache?

## Data (tp1, Nox offline)
- 22,130 main-agent calls from the journal (`LLM call chat=… in= cached= out=`), 2026-11-19 → 12-07, 219 chats.
- 1,888 unique raw requests from the probe spool (12-05 → 12-07), used for prompt composition.
- 252k messages (nox.db, 60 days): per-chat timing and length; turn_log ambient share 9.6%.
- agy's own `Session …` stats: growth/turn median 1,305 (p90 3,680), calls/turn 1.04, boot_hit 0.
- Token counts use the Gemma-3 tokenizer (same family as Gemini).

## Prompt composition (tokens)
| part | median | changes |
|---|---|---|
| tool schemas (34 tools) | 6.8–7.2k | never, same for every chat |
| static persona/protocol | 3.0k | never, same for every chat |
| dynamic snapshot | 740 (p90 1.2k) | 84% of warm turns |
| history, 40 msgs | 3.1k | per turn |
| per message line | 24 + 0.31×chars | header ≈ 24 tok vs median text 7 tok |
| warm diff / new msgs | 112 / 301 mean | |
Idle gap before a turn: 50% < 60 s, 75% < 5 min, 18% > 15 min.

## Strategies (Gemini implicit cache, cached = 0.1×, measured idle-miss curve; cost per call in uncached-token units)
| strategy | prompt | cached | cost | vs B |
|---|---|---|---|---|
| A naive rebuild, dynamic in system | 13.5k | 76% | 4261 | −1% |
| **B openai mode as implemented** | 13.5k | 76% | **4288** | — |
| C openai mode, head fixed (C16) | 13.9k | 81% | 3710 | −13% |
| D diff session (agy port), auto G, cold 300 s | 15.3k | 86% | 3408 | −21% |
| D same, growth like agy's (+850/turn) | 16.1k | 83% | 4038 | −6% |
| E diff session + chunk-folded history | 15.9k | 87% | 3517 | −18% |
| **F stateless, append-only history, dynamic last (W40 C16)** | 13.9k | 83% | **3572** | −17% |
At cached = 0.25×, F beats D (5301 vs 5386). With Anthropic (explicit breakpoints, 1.25× write), D 3650, F 4154.
Seed noise ±15.

Levers on top (Gemini, 0.1×): F 3580 → tools 7k→4k: 3156; message header 24→12 tok: 3345;
explicit shared-prefix cache: 3166; all three: 2630 (−27%). D with all three: 2523.
Output: 332 tok/call, roughly the same money as the whole input at typical output prices.

## Defects in current `history_mode: openai`
1. `partition_chunked_history`: the window is always the last 40 messages, so `head_msg_id` leaves the window
   and re-snaps on nearly every turn; the frozen history's first line changes and the whole frozen block misses.
2. `chat_context_header` (with the `[Ambient Check …]` paragraph on ambient turns) is placed before the frozen history.
3. The dynamic block sits between frozen and unfrozen history, so the unfrozen tail (0..15 msgs) is never cached.
4. Mutable data inside history lines: `[member]`/`[banned]`/warning marks on sender labels, edits re-rendered in place.

## Recommendation: layout F
```
[tools][static persona]                 shared by all chats (explicit cache if the provider offers one)
[chat-stable: pinned favourites, chat type/title, nicknames]
[history: immutable lines, append-only; head drops 16 msgs at once when > 40+16]
[dynamic: full, fresh snapshot every call: media RAG, profiles, memories, hot, reactions, edits, jobs, tips, moderation]
[turn: ambient note, batch ids, current request]
```
No session state, survives restarts, provider-agnostic, dynamic context always complete (no turn_new caps, no stale
slots, no diff protocol). D is ≤5% cheaper only when per-turn growth stays small and cached reads are 0.1×.
Next levers by size: tool-schema trim, shorter message headers, guaranteed shared-prefix cache, output/thinking length.

## Caveats
Gemma tokenizer as proxy; cache-miss curve measured through agy; dynamic change and ambient turns sampled at the
observed rates; images ignored; composition from 27 h of spool. Scripts in `sim/` (data stays off-repo; export
commands are in the session notes: journal grep, spool dump via a throwaway Go reader, sqlite read-only queries).

## Implementation (2026-12-07)
Both layouts ship as `llm.history-mode` values so they can be compared live:
- `api_session` = D: the agy diff protocol; NoxChat keeps each chat's transcript (in memory) and resends it.
- `api_window` = F (`openai` is now an alias): fixed-head window, lines frozen as first rendered, edits/reactions in
  LIVE CONTEXT, ambient note in THIS TURN. `context_budget.history_max_tokens` (24000) caps history.
Studio → LLM Sessions shows windows (api_window) or sessions (agy/api_session). Details in `progress.md`.
