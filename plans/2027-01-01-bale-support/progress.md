# Progress

- [x] Bale API docs read, code surveyed, plan written
- [x] Decisions confirmed by the user
- [x] 1. Bale session, ids, conversions, fake server, `scripts/bale_probe.py`
- [x] 2. GifSearcherBot
- [x] 3. NoxChat, unlinked
- [x] 4. `/sync`, people, memory, files, VM
- [x] 5. Merged conversation
- [x] 6. MADTOM Studio
- [ ] Probe with a real token
- [ ] Live: test bot, GifSearcherBot, NoxChat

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
