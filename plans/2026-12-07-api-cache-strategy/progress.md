# Progress: API-mode context caching

## Checklist
- [x] Simulation on tp1 stats (README)
- [x] NoxChat `api_session` (D): transcript store, warm turn = transcript + diff, missing transcript → rebuild ("expired"), size estimate when usage is missing
- [x] NoxChat `api_window` (F): fixed-head window (`select_window`), frozen lines + edit detection, budget chunk drops, layout system | header + history | live | this turn
- [x] Dispatcher: no `agy_session` extra_body outside agy; transcript passed to `commit_session_turn`; `in=` logs uncached tokens
- [x] Client: `stream_options.include_usage` in API modes; tool-call `extra_content` (Gemini thought signatures) sent back
- [x] Runtime loads `working_dialogue_turns + 2*history_chunk_size` messages in api_window
- [x] Config: modes, `openai` alias, `history_max_tokens`; config.yaml comments; docs (configuration, architecture, tips)
- [x] Proto: `NoxApiWindow`, `NoxApiWindowCounters`, settings `history_chunk_size`/`history_max_tokens`; RPC adds window chat titles
- [x] MADTOM: Go pb regen (codex sol), Studio LLM Sessions window table/mode text (agy Neon); tests written by me
- [ ] Live test each mode on the real API (user), compare `LLM call … in= cached=` per mode
- [x] Deployed to tp1 (NoxChat 6811b09): vsllm.cc `gemini-4-neon`, `history-mode: api_window`

## Log
### 2026-12-07
- Delegates: codex `gpt-6.2-sol` regenerated `noxchat.pb.go` (protoc 3.21.12 / protoc-gen-go 1.36.10; HEAD schema reproduces byte-for-byte). agy `gemini-4-neon-medium` added `ApiWindowRow`, `Windows`, `IsWindowMode`/`IsSessionMode`, `ModeDescription`, `WindowSummary`, `BuildWindowSettingsSummary` and the windows table. Reviewed: matches the brief, 0 warnings.
- Tests: NoxChat `tests/test_api_history_modes.py` (14), reactions test rewritten for api_window, RPC windows test, agy dispatcher test pinned to agy mode; Go `TestAgySessionsReplyDecodesApiWindows`; Studio `AgySessionsTabTests` +4. Full NoxChat suite: same failures as HEAD (httpx2 env).
- Known limits: api_session transcripts are in memory (restart = bootstrap); images stay in the transcript until the next rebuild. api_window history lines keep sender marks as first rendered; reactions and edits go to LIVE CONTEXT.
- Deploy: the user committed the work as aae8983 and pulled on tp1 over a local endpoint edit; tp1 was clean afterwards (no merge, no markers). 6811b09 commits that endpoint/model with `api_window` plus `tests/test_api_history_modes.py`. tp1 suite at aae8983: 1170 passed, only the 3 known audio failures. Started noxchat 05:52 JST; first call `in=12486 cached=0 out=47` (usage reported). The startup backlog (Nox had been stopped 3.5 h) gave ~190 `database is locked` errors in the first ~90 s (reaction/membership writes), then none.
- Low cache hit on vsllm.cc (first ~45 min: 170k cached of 3.74M input, 18/284 requests hit): the prompt is fine. 232/235 consecutive same-chat requests had byte-identical tools + system, median 65% of the user message identical too. The provider is the cause: resending one recorded 14.2k-token request 3× back to back gave cached 0, 0 (≈17 s later), then 12,138; non-stream right after also 12,138. Response headers show a relay (Cloudflare → one-api / CLIProxyAPI "x-cpa-*"), which likely spreads calls over upstream accounts whose implicit caches are separate and best-effort. `max_tokens` was ignored (1,070 out incl. 1,007 reasoning on a 16-token cap). Next: test sticky routing (`prompt_cache_key` / `user`) or ask the provider.
