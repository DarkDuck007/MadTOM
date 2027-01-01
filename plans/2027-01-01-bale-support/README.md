# Bale beside Telegram: NoxChat and GifSearcherBot

**Goal:** both bots run on Telegram and Bale at the same time, or on whichever has a token. In NoxChat a person or a
group can link its two sides, so Nox has one memory and one VM for them and, by default, one conversation.

Details: [contracts.md](contracts.md) (ids, tables, config, conversions, tools). What a real token must confirm:
[probe.md](probe.md). Status: [progress.md](progress.md).

## What Bale gives us
Its Bot API copies Telegram's (`https://tapi.bale.ai/bot<token>/METHOD`), so aiogram can drive it. tp1 and tp2 reach it
(about 1.3 s for a new connection). The differences that matter:

| Bale lacks | Result |
|---|---|
| Inline mode (no `inline_query`, no `answerInlineQuery`) | GifSearcherBot on Bale: DM search, `/gif`, `/grid` only |
| Reactions (the app has them, the bot API doesn't), message effects, rich messages, quotes | Nox gets an error, or the plain form is used |
| `parse_mode`: all text is light Markdown (`*bold*`, `_italic_`, links, code blocks) | our HTML is converted |
| `getStickerSet`, sticker set name and emoji | no pack analysis; Bale stickers are saved one at a time |
| A caption on GIFs | the caption follows as its own message |
| `channel_post`, `chat_member`, mute | channels stay Telegram-only; muting returns an error |
| Files over 20 MB down / 50 MB up | the error names the limit; no local Bot API server exists for Bale |

Not in the docs: the sign of group ids, and whether a bot sees every group message. Silent listening in groups
depends on the second one.

## Decisions
1. **One process, one database.** `TELEGRAM_BOT_TOKEN` and `BALE_BOT_TOKEN` are both optional; with neither, the bot
   exits. One messenger being down never stops the other, also at startup.
2. **Differences live at the API boundary.** A Bale session translates ids, payloads and text both ways. Bale ids get
   their own number range, so an id alone says which messenger it belongs to, and the existing `chat_id > 0` = DM rule
   holds. Existing data needs no migration.
3. **Nothing is dropped silently.** Whatever Bale can't do raises an error that says so, and Nox sees it in the tool
   result.
4. **Unlinked chats keep today's context.** Telegram chats get the same prompt as now, byte for byte (tested). A Bale
   chat gets one extra line about what Bale renders.
5. **Linking shares, it doesn't move.** Memories, files and history stay stored under the chat they came from; a linked
   chat reads both. Unlinking therefore needs no data split. Only the VM needs one home.
6. **Nox names the side.** In a linked chat every message tool requires `on: telegram | bale`. Writing to the other side
   on request is fine; nothing is mirrored automatically. Quotas limit abuse.

## Linking (`/sync`)
| Command | Effect |
|---|---|
| `/sync` | unlinked: a one-time code, valid 10 min. Linked: the state and the options |
| `/sync CODE`, or just the code | redeems it on the other messenger |
| `/sync merge` / `/sync isolate` | one conversation (default) / separate conversations |
| `/sync off` | unlink |

- A DM code works only in a DM, a group code only in a group, and only across messengers. One link per chat.
- **Confirmation** only where the code is redeemed: whom it links with, what gets shared, a warning, Confirm / Cancel.
  The code message itself warns not to give the code to anyone. After linking, the issuing side gets a notice.
- **Groups:** only group admins may create, redeem, switch or unlink.
- Codes are stored hashed, single use, with an attempt limit. A bare code is looked at only while one is live, so normal
  messages never trigger it.

### What is shared
| | merge | isolate |
|---|---|---|
| Long-term memory, VM, files | shared | shared |
| History, hot memory, Nox's turn | one | separate |
| `/clear` | both sides | own side |

- **VM:** if only one side has a VM, it becomes the shared one. If both do, the user chooses with a button after
  confirming:
  - *Keep Telegram's* or *Keep Bale's*: the other VM is left alone and goes in the normal 7-day cleanup.
  - *Let Nox merge them*: Telegram's is the home; Nox gets the temporary tool `vm_merge` (list, copy, finish) to bring
    over what matters from the other one. The tool disappears after `finish`. The other VM is not cleaned up before.
- **Unlink:** the shared VM stays with its home side; the confirmation says so. Each side keeps the memories said there.
- **Isolate:** two turns may run at once, but only one agent-mode session per VM; the other side gets a "busy" error.

### A linked person
A linked DM makes the two accounts one person everywhere: memory subject, bans and warnings,
"has started Nox". Quotas stay per messenger, so a busy Telegram side can't use up Bale's. Unlinking is refused during a ban. Admin rights are **not** inherited: Bale admins are
listed in `BALE_ADMIN_USER_IDS`.

### Nox can start it
When someone asks whether Nox remembers them from the other messenger and the chat isn't linked, Nox says so and can post
the code itself (`sync_chat`, offered only while both messengers run). Nox may see the code. Confirming stays with the user.

## What Nox sees in a linked chat
```
• Linked chat: Telegram + Bale. People on one side don't see the other side.
  Message tools need `on`.
• Same person on both: Ali (@ali_t)
[#812 Ali (@ali_t) on telegram]: I'll finish this from my phone
[#10000000044 Ali (@ali_t) on bale]: ok, continue
```
- `on telegram` / `on bale` appears only in linked chats. In `isolate` only the "same person" line is added, in groups.
- A linked person has the same name on both sides. The "same person" line lists only people in the current window, and
  separates them from two people who share a name.
- Merged history is ordered by time and has the same size limits as today: it is one window, not two.
- Both sides feed one scheduler entry, so there is one Nox per merged chat, also in agent mode. Its timing settings are
  those of the side that wrote.

## Stickers and GIFs
- **GIFs: one library.** A GIF is sent by file_id where that messenger has one; otherwise the disk copy is uploaded and
  the new file_id is remembered per messenger. GIFs without a disk copy are fetched from their own messenger first.
- **Stickers: one library per messenger.** Suggestions and pins come only from the side being answered.
  `search_stickers` takes a required `messenger` in linked chats and hides it elsewhere.
- A sticker on the wrong side: `S3 is a Telegram sticker; this chat is on Bale. search_stickers(messenger="bale")`.
  Such an error no longer marks the sticker dead, which today's code does on any send failure.
- The Bale library starts empty and grows from stickers people send there.

## GifSearcherBot
- Same Bale session module. One GIF database for both; no linking.
- Duplicates across messengers: `file_unique_id` can't match, but the existing sha256 and fingerprint checks can. Each
  GIF keeps one file_id per messenger. `update_file_id` overwrites the id on all aliases today, so it must become
  per-messenger before Bale is switched on.
- DM replies, groups listen silently, on both. Bale's `/start` explains `/gif` and `/grid` instead of inline mode.
- Turning a grid page on Bale sends the new grid, then deletes the old one (there is no `editMessageMedia`).

## Phases
Each phase ships alone; without a Bale token nothing changes for users.

| # | Content | Needs a token |
|---|---|---|
| 1 | Bale session, ids, conversions, a fake Bale server for tests | no |
| 2 | GifSearcherBot on both (the smaller bot proves the session first) | live test only |
| 3 | NoxChat on both, unlinked: routing, per-messenger identity, errors, GIFs, stickers | live test only |
| 4 | `/sync`, linked people, shared memory, files and VM (`isolate` behaviour) | live test only |
| 5 | `merge`: one history, one turn, labels, `on`; then it becomes the default | live test only |
| 6 | MADTOM Studio: messenger badge, links list with unlink, Bale status (Debug → Links) | no |

Before the first live switch-on: run [probe.md](probe.md) and fix the constants that depend on it. Roll-out: a test bot
first, then GifSearcherBot (tp2), then NoxChat (tp1). Rollback: remove `BALE_BOT_TOKEN` and restart.

## Risks
- **Bale may not deliver ordinary group messages.** Then Nox and GifSearcherBot can't listen silently there, only answer
  commands and mentions. Making the bot a group admin may change that; the probe tests both.
- **Merged history touches the most sensitive code** (`api_window` windows, which assume ascending message ids). That is
  why it comes last, behind the byte-for-byte test for unlinked chats.
- **Privacy:** linking in a DM lets Nox see in linked groups that two accounts are one person. The confirmation says so.
- **Rate limits** on Bale are interaction-based and undocumented; `retry_after` is honoured when present.
