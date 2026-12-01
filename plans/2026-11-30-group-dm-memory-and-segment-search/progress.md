# Progress

## Checklist

- [ ] P0 Evaluation track (offline): snapshot, labels + audit, scorer (Gate S), segment variants + report (Gate E), cross-chat query subset
  - [x] `src/history/info_score.py` (heuristic v0 + linear loader) and `src/history/segments.py` per p0-contracts.md (tests: test_info_scorer.py, test_segments.py)
  - [x] `eval/chat_search/` tooling: snapshot, sample, label (gemini via bridge / claude), audit, train_scorer, dist_embed (+ embed_worker, embed_cache), simulate_segments, status (+ push to tp1 for Studio)
  - [x] snapshot (232,658 messages, 296 MiB; remote temp removed) and sample (5,000; test_days 4 → train 3,133 / test 1,264 / held-out chats 603)
  - [x] label pilot (50): gemini vs claude binary agreement 43/50 (86%); heuristic v0 vs claude 26/50
  - [x] gemini labels 5,000/5,000 (invalid 0)
  - [x] claude labels 5,000/5,000 (lean CLI resume: 36 calls, ~$2.7 equiv). Agreement with gemini: 83.2% exact, 91.2% keep/drop
  - [x] audit exported blind (data/eval/audit.csv + audit_rubric.txt; 150 random + 150 keep/drop disagreements; strata in audit_meta.jsonl)
  - [ ] **user** fills `your_label` → `python -m eval.chat_search.audit import` → train `--labels audit-best` (human labels override)
  - trial Gate S (no audit yet), hashed LR: AUC gemini 0.852 / mean 0.858 / claude 0.870 (target 0.90; labeller-vs-labeller ceiling ≈ 0.92–0.93). Claude-trained: label-3 recall 0.977 ✓, label-0 rejection 0.917 ✓, slice gap 0.096 ✗ (latin n=126, media n=51), p99 1.6 ms ✗ (was 2.8 ms; scorer now vectorised, median 0.15–0.27 ms)
  - [x] simulate E2–E7 with the provisional scorer: works (116k msgs, 12 chats, 35 days, 2.5 min); filtering cuts embedded chars 27–34%
  - [x] dist_embed: tp2 worker set up (no-sudo venv fallback, fastembed pinned), parity 1.0. Full run stopped: ~0.7 passages/s on tp2 → ~10 h for 25k passages; run once on final passages, ideally on the eGPU (not detected on the workstation 2026-12-01)
  - [ ] question set (C.3) + run_eval.py (E0–E9 metrics) + bench_tp1 — mine to write; Sonnet judge needs a quota estimate + user OK
  - [ ] dist_embed setup on tp2; parity check across workstation / tp2 / tp1
- [ ] P1 Foundations: MemoryScope split, ChatScope refactor, bot_status, chat_user_membership capture, index, prefs, provenance, per-chat-type tool filter, config skeleton, Studio membership panel
  - [x] MemoryScope read/write split (`src/memory/scope.py`), all memory call sites (test_memory_scope.py; I4 regression verified failing without the fix)
  - [x] ChatScope + validate_rows (`src/history/scope.py`), ChatSearchRepository.search(scope=), hit chat_id (test_chat_scope.py)
  - [x] chats.bot_status/_at (handlers, voluntary leave, self-heal on group message, backfill from chat_membership_events)
  - [x] chat_user_membership + service-message / chat_member capture, migrate events (test_user_membership.py)
  - [x] idx_messages_user_chat; chats.dm_share / semantic_index; user_prefs table
  - [x] memory provenance source_chat_id / first / last row (test_memory_provenance.py)
  - [x] per-chat-kind tool filter `chat_types` (test_tool_chat_types.py)
  - [x] config skeleton: memory.group_to_dm, chat_search.info_score, chat_search.semantic, lab (+ docs/configuration.md)
  - [x] lab RPCs `src/control/lab_rpcs.py`: lab_info_score (text / last N of a chat), lab_segments_preview, lab_membership, lab_eval_status, lab_scorer_info (test_lab_rpcs.py)
  - [x] NoxLabCall proto + Go passthrough (allowlist) + Studio "🔬 Search Lab" tab (agy, reviewed; SearchLabTabTests + Go lab_call_test)
  - [x] migration + idx_messages_user_chat on the prod-size snapshot: init_db 0.2 s (rerun 0.07 s); 75 groups start bot_status unknown and heal on their next message
  - [x] deployed to tp1 by the user (with reactions/automation patches), 2026-11-30
  - [x] Search Lab fix: eval progress + membership load on tab open, eval auto-refresh on by default, eval section moved to the top (status rows: labels/gemini, labels/claude, sample, snapshot)
  - [ ] soak
- [ ] P2 Shared groups pull layer (pilot): resolver, [SHARED GROUPS] hint, group_recap, search_shared_groups (lexical), /dmshare, /groupmemory, guide, Studio panel
- [ ] P3 Info score live (3a) + passive group memory recall (3b); widen pilot
- [ ] P4 Segment embedding shadow: EmbedGate alone first, then embedder + reconciler + backfill
- [ ] P5 Serve semantic: search_chat_history, search_shared_groups, segment recaps
- [ ] P6 GA + docs + tuning

## Log

- 2026-11-30: combined plan written from Group_To_DM_Memory_Plan.md (rev 3) and
  Message_Info_Score_and_Segment_Embedding_Plan.md after checking the current code and tp1 data
  (232k messages, ~13k/day; 109 group users with a DM; nothing from either plan implemented).
- 2026-11-30: plan rev 2 (user): no deadline for P0; compute = workstation + tp2 (full CPU) + tp1 (nice 19); RTX 2070 Super eGPU for training; off-box backfill (no night window); small-models track (§4.0b); Studio Search Lab; user picks the P3 pilot users.
- 2026-11-30: P0 modules and eval tooling landed (agy, reviewed; 66 contract tests pass). P1 Python side done; Studio Search Lab in progress.
- 2026-11-30: P1 complete locally: NoxChat suite 992 passed / 2 skipped; Go server tests and 206 NoxAI plugin tests pass. Not committed or deployed yet.
- 2026-11-30: P1 deployed. Claude labelling stopped at 3,250 after it used up the user's 5-hour limit; label.py made lean. Search Lab did not show eval progress without a manual Refresh (fixed; Studio needs a rebuild).
- 2026-12-01: Claude labels finished, blind audit exported, trial scorers trained (Gate S fails on AUC/latency so far), E2–E7 simulated, tp2 embed worker ready; local embedding stopped (RAM).
