# Progress: per-user / per-chat overrides for every quota

- [x] Contract: README key registry; proto messages + RPCs (ListQuotaSubjects, GetQuotaLimits, SetQuotaLimit); Go pb regenerated (protoc 3.21.12, protoc-gen-go 1.36.10, -grpc 1.6.1)
- [x] Tests (mine): NoxChat `tests/test_quota_limits.py`, Go `pkg/noxsandbox/manager/limits_test.go`, Studio `UserQuotaLimitsTests.cs`
- [x] Go: probe pass-through + nox-sandbox `GET/PUT /v1/limits`, `limits.json`, effective limits in exec/jobs/pre-run/TTS/snapshot/ChatInfo (codex gpt-6.2-sol, 4 min; 4/4 of my tests first run)
- [x] Studio: Limits & overrides picker in User Quotas (agy neon-medium, 4 min; 11/11 of my tests first run, 0 warnings)
- [x] NoxChat: `src/quota/limits.py`, enforcement wiring, RPCs, sandbox push (codex gpt-6.2-sol, 17 min; 22/22 of my tests first run). Review fix (mine): `user_exempt` honours each feature's `exempt_admins` again
- [x] Deploy tp1 2026-12-05 07:38: NoxChat 4605d77 (on main after the user's `config` commit), nox-sandbox + noxchat-probe binaries (.prev kept), restarts with no jobs active. Startup `PUT /v1/limits` 200. RPC smoke on a private DB copy: subjects 11-16 ms, limits 20-64 ms

## Log
- 2026-12-05: started. Not covered: TTS per-chat limits (nox-tts daemon reads its own config copy).
- tp1 suite: 1163 passed, 3 failed (test_audio passive_spoken_trigger_and_clear, reply_attribution_and_no_song_trigger; test_audio_integration duplicate_messages_and_ready_text_are_merged). The same 3 fail at 32a2e2a (before this change).
- Not yet checked: the Studio UI against live tp1 (needs the desktop app).
