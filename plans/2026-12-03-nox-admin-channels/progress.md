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
- [ ] Stage C (channels: `/nox` posts, tag/name replies, owner config) — later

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
