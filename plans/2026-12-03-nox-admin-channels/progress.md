# Progress

## Checklist
- [x] A: abuse_log + ladder gate + forgive + DM/global ladder + `[warned]` tag + prompt line + config
- [x] A: `preprocess.notify_ignore_rules` (+ expose notify keys in config.yaml)
- [x] B: rights tracking from my_chat_member + promotion notice
- [x] B: policy/rules store, default rules, proposals with admin buttons
- [x] B: `moderation` tool + `perform()` gate + autonomy + notices/undo
- [x] B: `/moderation` panel, `/modlog` char-paged
- [x] B: preprocessor actions warn/delete/mute/review + event fields + filters (unmute stays tool/button-only: no
      message event to hang it on)
- [x] B: review batch worker (disabled: `moderation.review.enabled: false`)
- [x] B: chat-context line + guide + base prompt
- [x] Studio RPCs (Python) — contracts.md
- [x] proto + Go probe (codex sol, job be57011d)
- [x] Studio Debug → Moderation tab (agy gemini-4-neon-medium, job afb3b5e4)
- [x] Tests (mine) green; docs/configuration.md
- [x] Deploy tp1 (NoxChat aa63b77 + noxchat-probe; previous probe kept as /usr/local/bin/noxchat-probe.prev)
- [x] Stage C P3 (channels): scope and data in stage-c.md, contract in contracts.md. On the `channels` branches; not
      deployed to tp1.
  - [x] Binding on my_chat_member + DM notice to the adder; `chat_kind` "channel"
  - [x] Channel posts recorded; replies when tagged/named/replied to (`chat_when_called`); `/nox <request>` posts
        (`command_posts`), command post removed after; daily cap; final-answer-only turns
  - [x] `/channels` DM panel (owner toggles, log), `channel` tool (drafts/edit/delete/pin with buttons, brief,
        settings), `channel_actions` audit
  - [x] Prompt: channel block + brief, `[CHANNEL]` diff, discussion-group line
  - [x] Studio RPCs (Python) + proto/Go (codex sol, job 3499f0d9) + Debug → Channels tab (agy, job 1bdbd4e5)
  - [x] Tests (mine): `tests/test_channels.py` (14), `ChannelsTabTests.cs` (6)
  - [x] Deploy tp1 (NoxChat e3aa35f + noxchat-probe; previous probe kept as noxchat-probe.prev)
  - [ ] Live test in a real channel: live-test.md
- [ ] Stage C part 3, channel spaces (sandbox, studios, workspace, transfers, media drafts): stage-c-spaces.md
  - [x] Plan and decisions (quotas follow who asked)
  - [x] S1-S3 space switch and job delivery (NoxChat 7df1efa) · [x] S4 transfer_files · [x] S5 media drafts · [x] S6-S8 quotas, toggles, prompt · [x] S9 Studio (NoxChat 6fa4569, 02753dd) · [x] tp1 deploy (NoxChat 02753dd + probe; old probe kept as .prev) · [ ] live test (live-test.md §12-13)
  - [x] Tests (mine): test_channel_spaces.py (19 tests), test_channel_transfer.py (12 tests); ChannelsTabTests.cs (+3, agy; 9 in all) ·
    S4 implemented by codex gpt-6.2-sol against my tests; proto/Go by codex gpt-6.2-sol; Studio Space tab by agy
- [ ] Stage C P4: cron/series posting, comment-thread replies, insights

## Log
- 2026-12-03: proposal approved with decisions (README). astra mapped the Studio RPC path (job 1ffb04a2): typed proto in MADTOM_GOLANG/proto/madtom/v1/noxchat.proto, Go pass-through in pkg/noxchat/server/server.go, Python routed in src/control/rpc_handlers.py like DEV_NOTE_RPCS.
- 2026-12-03: A + B implemented.
  - NoxChat: `src/moderation/{warnings,rights,policy,log,service,tool,telegram,review,rpc}.py`; engine/store/tools
    changes for moderation actions, link/forward/media/flood fields and filters, admin-only static preprocessors.
  - Ladder semantics: ignores/bans consume live warnings; renewing an active ignore keeps its expiry (it used to
    become permanent); Nox can only shorten the ladder's length. Old ignore tests run with
    `warnings_before_ignore: 0`; the ladder has its own tests.
  - Moderation preprocessors run only while their last editor is a chat admin; only chat admins can change them.
  - Automated warnings (preprocessor/review/approved suggestion) are posted by the gate; Nox's own are said by Nox.
  - Tests: `tests/test_moderation.py` (26) and `MadTOM.Tests/Plugins/NoxAI/ModerationTabTests.cs` (6); NoxAI
    plugin suite 231/231; Go build + tests pass. Local NoxChat suite: everything passes except tests that fail on
    clean HEAD in the scratch venv too (audio runtime KeyError: 123), to be confirmed on tp1.
  - tp1 suite: 1070 passed, 3 failed. The 3 (`test_audio.py` x2, `test_audio_integration.py` x1) also fail at
    18fcbae, before this work: they come from the force_bot_start DM gate (98152c2/18fcbae), not moderation.
  - Live after deploy: no moderated chats yet. A group appears once Nox is promoted again or someone opens
    `/moderation` there (the panel looks up Nox's rights live and stores them).
- 2026-12-03: live test in the test group (NoxChat 5613ce6).
  - Changes didn't reach Nox: its moderation line was frozen when the session started (01:52, before moderation
    was on). Nox kept going by an old `status` result, so it said mute/unmute were off and `can_restrict_members`
    was missing after the admin had fixed both. Now a `[MODERATION]` context-diff entry carries the state (rule
    ids per action, rights Nox lacks) whenever it changes.
  - Nox used archived rule #2 and the mute rule #4 for unmute; refusals now list the active rule ids.
  - Rights cache: dropped on the person's chat_member update; refusals from the cache are checked live.
  - Panel: Rules/Log/Back edit the panel message; Close deletes it (no new messages under it).
- 2026-12-03: deployed 5613ce6 (tp1 suite 1073 passed, same 3 audio failures).
- 2026-12-03: expired preprocessors and fired one-shot crons still showed as enabled in Studio (Automation and
  Moderation). They were still in the DB: expiry was only checked at run time, and a fired one-shot cron's
  `cron:<name>` preprocessor stayed `enabled=1`. Nox's context already left them out. NoxChat 5fcfce7 deletes
  finished crons after their last delivery (`cron.delete_finished`), sweeps expired preprocessors on every scheduler
  pass, and tells Nox when a cron-only preprocessor of its own has no cron left. On tp1 before the fix: 8 fired
  one-shot crons, 8 orphaned `cron:*` preprocessors, 13 expired preprocessors.
  - Deployed 5fcfce7. tp1 suite: 1076 passed; the 3 known audio failures, plus `test_workspace` "doc job did not
    settle", which is timing-flaky (passes on rerun at both 5613ce6 and 5fcfce7). The sweep removed 29 rows on startup.
- 2026-12-03: Stage C P3 built on the `channels` branches (NoxChat e3aa35f; MADTOM). Not deployed to tp1, as asked.
  - In a channel Nox reads every post. It answers only when called (tag, name, reply to its post) or asked
    with `/nox`. Both are owner switches, on by default. Status bubbles are dropped there (tool status mode
    `final`) because every message would be a public post; quota notices aren't posted there either.
  - From a DM, nothing reaches a channel until a manager presses a preview button. Managers are admins with
    `can_post_messages`, checked live; the owner (creator) alone changes settings.
  - Local NoxChat suite: 1091 passed, plus the 3 known audio failures. NoxAI plugin suite: 235/237; the 2 failures
    are the live-probe lifecycle tests (they need a reachable node). Go build/test pass; `go vet` flags an
    existing lock copy in memory_merge_test.go (same on HEAD).
- 2026-12-03: deployed Stage C P3 on tp1, at the user's request. `main` was fast-forwarded to `channels` in both repos.
  - tp1 suite: 1091 passed; the same 3 audio failures.
  - noxchat restarted; noxchat-probe replaced with the old one kept as `.prev`; both active. Polling now
    includes channel_post/edited_channel_post.
  - No channel bound yet. A channel binds when Nox becomes its admin, or on the first post in a channel where it
    already is one.
  - Live test plan: live-test.md.
- 2026-12-03, live finding: calling Nox in a channel with a linked group got a second, unrelated answer in the
  comments. Telegram copies every channel post (Nox's replies too) into the group as an automatic forward
  from 777000, and the group side treated the copy as a new call (Infected: post 4720 → group 42610/42612).
  - Fix (NoxChat a952fe3): copies from a channel Nox runs never trigger the group. Copies of Nox's own posts are
    labelled "YOUR OWN channel post". A comment replying to one counts as a reply to Nox. The group context line
    says the channel side has already answered.
  - tp1: 1093 passed. Failures were the 3 known audio tests plus test_workspace, which passed 14/14 when its
    file ran alone. Restarted.
- 2026-12-03: Stage C part 3 (channel spaces) built: DM `channel_id` on sandbox/studio/workspace tools, DM job
  routing (space_jobs), transfer_files, media drafts (an album counts once), owner sandbox/studios switches,
  DM `[CHANNEL]` line, Studio → Channels → Space (GetChannelSpace). Local: 1139 passed, the 3 known audio fails.
  - tp1: 1140 passed, the 3 known audio fails. Migrations applied (channels.sandbox/studios, channel_drafts.files,
    space_jobs). noxchat and noxchat-probe restarted.
