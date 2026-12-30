# Files up to 2 GB down and 1 GB up; deleting unused chat VMs

Follows [the local Bot API server](../2026-12-30-local-bot-api/README.md), which made large Telegram files possible.
NoxChat (tp1) and SlideForge (tp2) still stopped at about 96 MiB, because a file entered or left a VM as one base64
JSON message of at most 128 MiB.

## Large files

- **Guest agent** (`agent.py`): `put_chunk` / `get_chunk`. An upload collects in a hidden temp file and is renamed when
  complete. VMs on an older image answer `unknown_op`, which the daemon reports as `old_image` (restart the VM).
- **nox-sandbox**: `PUT /v1/chats/{id}/files/raw?name=` and `GET …/files/raw?path=` stream one file in 8 MiB chunks.
  `sandbox.max_file_bytes` (2000 MiB), `sandbox.max_file_transfers`; refused when the host disk would pass the watermark.
  PNG/JPEG are not streamed out: they leave a VM only re-encoded.
- **Volumes**: `chat_vm.disk_gb` 2 → 8 (sparse). `nox-init` now resizes after mounting; before, `resize2fs` refused every
  volume that had been used ("run e2fsck first") and the failure was ignored, so volumes never grew.
- **Nox**: `max_download_bytes` (90 MiB) still covers features that read a file whole. Sandbox inputs, `save_file` and
  Studio inputs take up to `max_large_download_bytes`. The download runs in the background: after
  `large_file_wait_seconds` the tool returns and a task note calls Nox back (`src/telegram/large_files.py`).
  Exports over 90 MiB are streamed into the workspace; sends read from disk; `max_upload_bytes` 1 GiB.
- **SlideForge**: same limits in `files`, `output`, `studio.vm_sync_max_file_bytes`; timeouts grow with the file size.
- **Studios** (`vmexec.py`, both): files over 50 MiB are streamed between the job folder and the VM.

Not changed: pictures, PDFs shown to Nox, clips, audio, file bundles and channel transfers keep 90 MiB; a temp VM too.

## Unused VMs

`sandbox.cleanup` in NoxChat's config: `inactive_days` (no message and no VM use), `left_days` (after Nox left or was
removed), 0 = never. NoxChat picks the chats, because it knows messages and membership. The daemon (`POST …/expire`)
checks its own record of use and accepts only the configured number of days, so the bot cannot delete an active VM.
Deletions show as `cleanup` rows in MADTOM Studio's sandbox runs.

Old VM images: `sandbox.keep_images` (0 = keep all). Hourly, the daemon deletes images older than the current one, except the
newest working ones up to that number and any used by a VM or a hibernated snapshot.

## Deploy order

The daemon reads the `sandbox:` section strictly and falls back to defaults on an unknown key, so the new binary goes
first, then the image, then the config with the bot.
