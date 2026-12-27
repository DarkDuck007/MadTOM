# Speech recognition on TinyASR

**Why:** Nox misheard Persian: 18% of voice and video notes were tagged as neither Persian nor English, and Whisper ran
slower than real time on tp1 (1.26 s per second of audio over 7 days, 6 threads).

**Decisions (user, 2026-12-28)**
- Recordings under 3 s: Whisper large-v3-turbo with its own language detection. Longer ones: TinyASR, in every language.
- Whisper stays as the fallback (service down, or no model for the language).

**Design**
- `NoxChat/services/nox-stt`: a daemon on a Unix socket. It is a separate process because TinyASR is GPL-3.0-or-later;
  the library and models are fetched at pinned versions, never committed.
- Persian uses the `en-fa` model, English `en-ru-uk` (better at English than `en-fa`); 18 models cover the other languages.
- Persian and English are preferred; another language needs clear evidence.

**Results (small samples)**

| Word error rate | Whisper setup | TinyASR |
| --- | --- | --- |
| Persian, 25 FLEURS clips | 26% | 10% |
| English, 12 FLEURS clips | 8.7% | 12.1% |

Routing, install steps and licence rules: `NoxChat/docs/audio.md`, `NoxChat/services/nox-stt/README.md`.
