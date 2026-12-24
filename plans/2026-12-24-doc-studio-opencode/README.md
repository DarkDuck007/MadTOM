# Doc Studio on OpenCode + file-sending fix (2026-12-24)

## File sending (dev notes #25, #27)
Cause: `send_document` was described as taking sandbox files but only knew `DOC-`/`FILE-` handles, and an unknown handle still answered `ok`.
- [x] `send_document` / `send_image` take a handle or a `/data/...` sandbox path (exported automatically)
- [x] A send that didn't happen is an error for Nox, with one retry in the turn
- [x] One reminder when a turn would end with exported but unsent files
- [x] Tests: `tests/test_file_sending.py`

## Doc Studio: agy -> OpenCode
- [x] `bridge/opencode_pool.py`: one `opencode acp` process, isolated home, Nox's `llm.*` API + `.env`, built-in tools denied
- [x] One `doc_tools` process per session, tied to its job; new confined `read_file`
- [x] AI images, agy agent files and gemini dirs removed from the Doc Studio (Image Studio still uses agy; `image_gen.enabled: false` since 2026-12-24)
- [x] Memory: read-only config dir (OpenCode's in-process npm install hung it and used 10+ GB), `studio_max_rss_mb` restart, stopped when idle, dies with the bridge
- [x] Real OpenCode 1.19.0 run with a scripted model: create, revise after restart, delete, expired
- [ ] Commit, push, deploy to tp1 (bridge + noxchat restart while idle)
- [ ] One real PDF job on tp1 with the real model: does `auto` see images and call tools well? If not, set `doc_gen.studio_model`
- [ ] MADTOM Studio: show `/healthz` `doc_studio.opencode` (alive, rss_mb, model)

Old agy sessions can't be resumed: they answer `expired`, and NoxChat starts a new session on the kept work.
