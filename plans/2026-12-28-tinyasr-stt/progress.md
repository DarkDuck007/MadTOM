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
- 2026-12-28: compared larger and Persian-tuned models; the user chose to keep the stock `en-fa` model because it makes
  fewer big mistakes. Word error rate on 25 FLEURS clips and time per minute of audio (dev machine, 2 threads):
  stock 10.3%, 0.9 s; Shenava v1.6 10.1%, 0.9 s; Shenava conversational 13.0%, 0.9 s; Persian Whisper turbo 10.1%, 27 s;
  Nemotron 0.6B Persian 14.7%, 7.2 s; Shenava Koochik 17.3%, 0.9 s. The Shenava v1.x files are drop-in `en-fa` replacements.
