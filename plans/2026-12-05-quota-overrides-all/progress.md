# Progress: per-user / per-chat overrides for every quota

- [x] Contract: README key registry; proto messages + RPCs (ListQuotaSubjects, GetQuotaLimits, SetQuotaLimit); Go pb regenerated (protoc 3.21.12, protoc-gen-go 1.36.10, -grpc 1.6.1)
- [x] Tests (mine): NoxChat `tests/test_quota_limits.py`, Go `pkg/noxsandbox/manager/limits_test.go`, Studio `UserQuotaLimitsTests.cs`
- [x] Go: probe pass-through + nox-sandbox `GET/PUT /v1/limits`, `limits.json`, effective limits in exec/jobs/pre-run/TTS/snapshot/ChatInfo (codex gpt-6.2-sol, 4 min; 4/4 of my tests first run)
- [x] Studio: Limits & overrides picker in User Quotas (agy neon-medium, 4 min; 11/11 of my tests first run, 0 warnings)
- [ ] NoxChat: `src/quota/limits.py`, enforcement wiring, RPCs, sandbox push (codex gpt-6.2-sol)
- [ ] Deploy tp1: NoxChat (git), noxchat-probe + nox-sandbox binaries, restarts

## Log
- 2026-12-05: started. Not covered: TTS per-chat limits (nox-tts daemon reads its own config copy).
