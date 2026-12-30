# Progress

- [x] Guest agent chunks, daemon streaming, both Studio syncs, volume resize
- [x] Nox: background downloads, streamed inputs/exports, limits, tests, docs
- [x] SlideForge: limits, timeouts, tests, docs
- [x] Cleanup code (daemon `expire`, `src/sandbox/cleanup.py`), tests
- [x] tp1: daemon, image, NoxChat, 1.9 GB check
- [x] tp2: daemon, image, SlideForge, 1.9 GB check
- [x] Cleanup turned on (`inactive_days: 7`, `left_days: 7`)
- [x] Old VM images deleted (`sandbox.keep_images: 2`)

## Log (2026-12-30, JST)
- Survey on tp1: 138 chat VMs. With 7/7 days, 59 would go for inactivity (51 DMs, 8 groups) and 3 because Nox left;
  2.7 GB plus 186 backup copies. Only 4 are empty. Mostly Studio job folders, inbox and outbox; 6 have notes.
- Found while checking against live data: the daemon lists finished background jobs too, so they no longer count as use.
- Suites on tp1 (4431e59): only the 4 known failures. tp2: all pass. Dev has 34 extra failures from its httpx version,
  the same without the change.
- 18:37 nox-sandbox replaced on tp1 and tp2 (`.prev` kept), all VMs idle; image rebuilds started. tp2 `host.yaml`:
  `disk_gb_per_chat` 4 → 8 (`.prev` kept).
- 18:41 NoxChat e0cbaa0 restarted; images 2026.12.30-1 on both hosts.
- 1.9 GB in and out of a VM, same bytes: tp1 31 s / 53 s, tp2 29 s / 58 s; daemon under 150 MB. A used 2 GB volume grew to
  8 GB with its data intact on both. Test VMs wiped.
- 1 GiB through Telegram with Nox's code (beta bot, tp1): up 109 s, down 196 s, same bytes. Not tested: a live Nox chat
  turn or SlideForge job with a large file.
- 18:49 **SlideForge's restart cut off a delivery** (J-b9a22c03): the job was `completed` and its file was being sent, which
  the idle check did not count, and nothing sent it again. Fixed in 9bee344 (unsent results go out at the next start,
  deploy.sh counts them as active); the file arrived at 18:50:36.
- Dry run of the cleanup code on live data: 62 VMs, 2.7 GB. Still off, waiting for the user's go-ahead.
- 19:09 (user approved both) nox-sandbox with `keep_images` and NoxChat 6faaa00 live on tp1. 14 old images and their pool
  snapshots deleted, 30 GB. First cleanup round run by hand right after: 62 VMs with their backups, 138 -> 76, about 19 GB.
  Disk 70% -> 45%. From now on hourly, both.
- tp2 (SlideForge) has neither: 51 VMs, 4 images (3 old, 8.4 GB). Its daemon predates `keep_images`; replace it before adding the key.
