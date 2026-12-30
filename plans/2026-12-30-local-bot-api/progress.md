# Progress

- [x] Rehearsal on the idle beta bot (tp2)
- [x] Server on tp1 and tp2, cleaner (6 h / 4 GB)
- [x] Code, limits, docs, tests in all three bots
- [x] GifSearcherBot moved
- [x] SlideForge moved
- [x] NoxChat moved
- [x] NoxChat restarted with the oversized-file guard

## Log (2026-12-30, JST)
- Beta bot: login through the local server works; the 429 of 2026-11-24 is gone. A cloud file_id worked locally. 120 MB
  up took 24 s, getFile of it 62 s, again after deleting the local copy 19 s. Cloud login was back 4 s after `logOut`.
- 17:55 GifSearcherBot moved, about 13 s offline, 0 updates pending on the cloud. Five stored file_ids downloaded.
- 17:56 NoxChat moved, 10 s offline, 0 pending. **One reply was cut off**: a DM turn had started 5 s before the stop. The
  idle check was 25 s old by then; it now runs right before the stop.
- Sticker, photo, GIF, PDF, voice and document from Nox's history downloaded. The newest video (over 700 MB) showed that
  a file known only by file_id is fetched whole before its size is known. Fixed in NoxChat 350543f.
- Suites: SlideForge and GifSearcherBot pass; NoxChat has only its 4 known failures (test_memory_deduplication x2,
  test_pack_analysis, test_stt_word_boundaries).
- 18:04 NoxChat restarted with the guard in a quiet window; replies in groups and DMs since.
- 18:13 SlideForge moved, 5 s offline, 0 pending.
- Open: oversized files that arrived before 18:04 are not listed. The first use of one still fetches it whole (up to
  300 s, then an error); the cleaner removes it.
