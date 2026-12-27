# Progress

**2026-12-28: deployed to tp2** (SlideForge `015b2e3`), bot running again.

- Tests on tp2: bot 324, bridge 86, tools 80 (19 skipped), sandbox image 18.
- Live on model `auto`, on a staging bridge on tp2 before the deploy: a 3-slide deck in 308 s; after a bridge restart, a title change in the same session in 71 s.
- Not checked: a full job through Telegram.
- Seen live: the API answered "too many requests" twice; OpenCode retried and went on.

- The old agy state on tp2 (1.1 GB) is deleted.
- MADTOM plugin: 94 tests pass.

Open:
- The test chat 990000001 still has a small VM disk on tp2 (wipe needs root).
