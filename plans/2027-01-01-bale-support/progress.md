# Progress

- [x] Bale API docs read, code surveyed, plan written
- [x] Decisions confirmed by the user
- [x] 1. Bale session, ids, conversions, fake server, `scripts/bale_probe.py`
- [x] 2. GifSearcherBot
- [x] 3. NoxChat, unlinked
- [x] 4. `/sync`, people, memory, files, VM
- [x] 5. Merged conversation
- [x] 6. MADTOM Studio
- [ ] Probe with a real token (left: `/big`)
- [x] Live: NoxChat on tp1
- [ ] Live: GifSearcherBot (needs a Bale bot of its own)
- [ ] Tried by hand on Bale: a reply, a GIF, a sticker, a voice note, `/sync` in a DM and a group

## Log
- 2027-01-01: plan written. `tapi.bale.ai` answers from the dev box, tp1 and tp2. No Bale token yet. No code changed.
- 2027-01-01: decisions: the user picks the VM (Telegram, Bale, or Nox merges); `on` is required in linked chats; one
  confirmation, where the code is redeemed; quotas per messenger; Nox may start a sync.
- 2027-01-01: phases 1-5 written in the working trees (nothing committed or deployed). NoxChat: 6 test groups, no failure
  that wasn't there before (34 old ones from library versions in the local venv). GifSearcherBot: 36 pass.
- 2027-01-01: changes to the plan: merging needs `history_mode: api_window` (production has it); `moderation` and
  `leave_group` need `on` too; quotas, warnings and "has started the bot" stay per messenger.
- 2027-01-01: fixed on the way: pinned GIFs were stored under another name than the prompt reads, so Nox never saw them.
- To check at deploy: tp1's NoxChat venv has aiogram 3.31.0 (dev and tp2: 3.34).
- 2027-01-01: phase 6: `ListChatLinks` / `ChatLinkAction` (proto, probe, `src/links/rpc.py`), Debug → Links, `BALE` badge in
  Chats. NoxAI tests: 273 pass; Go `pkg/noxchat` passes; NoxChat and GifSearcherBot as before.
- 2027-01-01: found while adding the badge: guest sessions on Telegram (ids from -8e15 down) counted as Bale. Fixed in `ids.py`.
- At deploy, Studio needs the new probe and NoxChat; an old probe answers "unimplemented" on the Links tab only.
- 2027-01-02: committed and pushed on `bale-support` in the three repos.
- 2027-01-02: first probe run. As assumed: private id = user id, group ids positive (10 digits), message ids 5 digits, `/sync` and
  `/sync@bot` arrive in groups, buttons, 4096 characters (Persian too), inline code and fences (web client). A plain member hears text, GIFs and
  stickers that don't name the bot. Different: admins are hidden (403) from a bot that isn't one; no update on promotion or
  re-adding; `file_unique_id` is empty on a GIF's `document`; `thumb` instead of `thumbnail`; `startgroup` loses its payload
  (unused); `2 * 3 * 4` turns bold and loses its asterisks. All handled but the last, which waits for `/format` samples 1-8.
- 2027-01-02: second probe run. Works: edits, photo, voice and sticker by file_id, download with exact sizes, uploaded GIFs keep their
  bytes, 40 messages in 15 s without a refusal, web and Android render alike. Different, all handled: sendAnimation refuses a
  GIF's file_id in a JSON request ("malformed request"), in a form it works, again and again (the bots send forms); voice durations in ms and `audio/ogg; codecs=opus`; voice and photo repeated as
  `audio`/`document`; markers open only after a space; literal `2 * 3 * 4` needs a word joiner. Inline code renders, so it is used now.
- 2027-01-02: the token (@duckyaibot, DuckyAI stopped) becomes Nox's. Bale allows no new bots now, so GifSearcherBot stays on Telegram only.
- 2027-01-02: GIF file ids checked with the real bot: fine in forms. `/sync` in a Bale group asks to be made an admin first. tp1: the same
  5 tests fail as on the live version; the database upgrade was rehearsed on a copy (0.6 s, three new tables, no row changed).
- 2027-01-02 00:45 JST: NoxChat cf74c8d and the probe live on tp1, polling both messengers. The first start crashed on a missing export
  (`links.load`, no test ran `main()`); fixed within a minute, and a test now checks such names.
- 2027-01-02, after the first real sync (by the owner): Nox said it had lost the Telegram channel and its crons. It looked them up
  with the Bale ids. Fixed for channels, `transfer_files`, crons, preprocessors, `ignore_user`, tips and the moderation context
  (`tests/test_merged_tools.py`). Also fixed: `getChat` with incomplete gift types, Telegram asked about Bale users, بله in Persian.
- The 17-hour channel check was not lost by this: on 2026-12-17 Nox recreated it and then deleted its preprocessor, which cancels
  the cron. The `preprocessor` tool now answers with `also_cancelled_crons`.
- 2027-01-02: no upload to Bale had ever worked from the bots (seen with a GIF in a synced group): aiogram's `attach://` form was taken
  for a web address. The probe and the fake server had hidden it: one uploads in the field itself, the other took both. The fake
  server now refuses it too. Checked with the real server: GIF (and again by its id), photo, video, voice, audio, document, 12 MB.
