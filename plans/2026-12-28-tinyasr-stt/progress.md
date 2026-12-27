# Progress

- [x] Benchmark on public and local clips; speed measured in a throwaway VM on tp1
- [x] `nox-stt` daemon, pinned provisioning, systemd unit, tests (all 18 real models load and run)
- [x] NoxChat routing, fallback, config, docs, tests
- [x] Commit and push
- [x] Deploy: full suite on tp1, install `nox-stt`, restart noxchat when no jobs run
- [ ] Check a week of real use: languages, speed, fallbacks

## Log

- 2026-12-28: built and tested on the dev machine. The full suite fails in the same places as HEAD there (missing
  packages in the local environment), so the tp1 run decides.
- 2026-12-28: deployed (NoxChat 9ce125e). On tp1 3 tests fail, the same 3 as on the previous commit. Clips of 10.6 s and
  17 s took 0.6 s and 0.9 s, model loading included.
