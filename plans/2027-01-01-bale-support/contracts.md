# Contracts

## Ids (`src/messengers/ids.py`, pure functions)
| | Telegram | Bale, internal |
|---|---|---|
| user / private chat | as is | `4.5e15 + id` |
| group or channel Bale gives as a positive id | | `-(4.5e15 + id)` |
| group or channel Bale gives as a negative id | as is (negative) | `-(1e14 + abs(id))` |
| message | as is | `1e10 + id` (Telegram's stay below 2^31) |
| `file_id`, `file_unique_id`, `file_path` | as is | `bale.` prefix (`.` never occurs in Telegram's ids) |

- `of_chat`, `of_message`, `of_file` → `"telegram"` / `"bale"`.
- Private or group comes from `chat.type`, never from Bale's sign. The range remembers the sign, so no extra column is needed.
- `-8e15` and below stays Telegram: NoxChat's guest sessions live there. A positive Bale group id must be below 3.5e15.
- Every internal id stays below 2^53 (JSON, Studio). Telegram's real ids are about 1e13 at most.
- All offsets are provisional until the probe; after the first live message they never change.

## Bale session (`src/messengers/bale.py`, the same module in both bots)
Subclass of `TransferSession`; API base `https://tapi.bale.ai`.

**Outgoing:** decode ids and file ids; HTML → Bale Markdown; `reply_parameters` → `reply_to_message_id`; drop
`parse_mode`, `disable_notification`, `allowed_updates`, link preview options; ASCII upload names.
A file id of the other messenger raises `WrongMessengerError`. A method Bale lacks raises
`BaleUnsupportedError("Bale has no reactions")`. Both are ordinary API errors for the callers.

**Incoming** (raw JSON, before aiogram validates): encode ids in `from`, `chat`, `sender_chat`, `forward_*`,
`new_chat_members`, `left_chat_member`, callback queries, `getMe`, `getChat*`, `getChatMember*`; old forward fields →
`forward_origin`; fill fields aiogram requires (sticker `is_animated`/`is_video`, `chat_instance`); drop `document` when
`animation` is set. An update that still doesn't validate is logged without its content and skipped; polling goes on.

**Text**
| Telegram HTML | Bale |
|---|---|
| `<b>`, headings | `*x*` |
| `<i>` | `_x_` |
| `<a>` | `[x](url)` |
| `<pre>`, tables | fenced block |
| `<code>` | plain text (Bale renders inline code only on the web) |
| `<u>`, `<s>`, spoiler, quote | plain text; quote lines start with `» ` |

- A marker that would touch a letter outside it is left out: Bale needs spaces around markers, and Persian suffixes
  attach directly. Literal `*` and `_` can't be escaped; the probe decides whether they need replacing.
- Messages over 4096 characters are split at paragraphs; the tool result lists all ids.
- LaTeX is not rendered; the Bale context line tells Nox.

## Routing (`src/messengers/router.py`)
`RoutingBot` is what the runtime, tools and control server hold as `bot`. It picks the bot by `chat_id`, else by file
id; a call with neither raises. `bot_for(chat_id)`, `self_for(chat_id)` (own id and username), `available()`.
aiogram's Dispatcher polls all bots with a token; handlers get the real bot of the update. A Bale `getMe` that fails at
start is retried in the background.

Call sites that compare `bot.id` / `bot_info`: `handlers.should_respond`, `runtime.backfill_reply_target`,
`moderation/rights`, `channels/service`.

## Tables (NoxChat)
```sql
chat_links(id PK, kind 'dm'|'group', telegram_chat_id UNIQUE, bale_chat_id UNIQUE, mode 'merge'|'isolate',
           vm_home_chat_id, created_at, created_by, confirmed_by, vm_merge_from)
link_codes(code_hash PK, kind, chat_id, user_id, created_at, expires_at, used_at, redeemed_chat_id)
media_file_ids(file_unique_id, messenger, file_id, PRIMARY KEY(file_unique_id, messenger))
```
A `dm` link is also the person link. Links are cached in memory and loaded at start.

`src/links/`: `peer(chat_id)`, `chats_for(chat_id)` (shared data), `context_key(chat_id)` (merged conversation or the
chat itself), `vm_chat(chat_id)`, `accounts(user_id)`, `person_id(user_id)` (the Telegram id).

| Uses | Changed to |
|---|---|
| `MemoryScope` | reads `chats_for`; writes the chat itself |
| new memory rows, files, hot memory | stored under the chat they came from |
| DOC-/FILE-/IMG- lookup, workspace lists | `chats_for` |
| every `SandboxClient` call, disk index, cleanup, overrides | `vm_chat` |
| `ResponseCoordinator`, history window | `context_key`; a turn runs as the chat that called Nox last |
| agent session | `vm_chat` (one per VM) |
| history, hot memory read, `/clear` | both sides when merged |
| bans, memory subjects | `accounts` / `person_id` |
| `MessageRepository.get_message` | the chat the message id belongs to (`chat_of`) |
| crons, preprocessors, moderation, warnings, `dm_started`, quotas, persona, nickname, autoreply | unchanged, per chat |

## Merged history
- Order: the row id (`links.position`); unlinked chats keep `message_id`. The window finds its head by position.
- Only with `history_mode: api_window` (`links.can_merge`); the session modes compare message ids.

## Tools
- Required `on: "telegram"|"bale"`, listed only in merged chats: `send_message`, `reply_message`, `react_message`,
  `send_sticker`, `send_gif`, `send_image`, `send_document`, `unpin_media`, `delete_message`, `edit_message`,
  `moderation`, `leave_group`. A missing `on`, or one that contradicts a message id, is an error.
- Registry tools opt in with `register_tool(one_side=True)`; the call then runs as that chat, and the requester as their
  account there (none if unknown).
- `sync_chat` starts a link (offered while the chat isn't linked and Nox is on both); `vm_merge` (list, copy, finish) is
  offered only while a VM merge is open.
- Task results, crons and Studio jobs report to the side they were started on.
- `react_message` is not listed in Bale-only chats; in merged ones a Bale target returns an error.
- `search_stickers` says which messenger each result is from. `add_sticker_to_library` takes packs on Telegram; on Bale only
  `message_id` with an optional `custom_caption`.

## Config
```yaml
bale:
  enabled: true                # and BALE_BOT_TOKEN set
  api_base: "https://tapi.bale.ai"
  transfer_timeout_seconds: 300
  min_transfer_bytes_per_second: 200000
  max_download_bytes: 20000000
  max_upload_bytes: 50000000
  max_photo_upload_bytes: 10000000
  max_message_chars: 4096
links:
  enabled: true
  code_ttl_minutes: 10
  max_wrong_codes: 5           # per person within code_ttl_minutes
  codes_per_user_per_hour: 5
  default_mode: merge
```
`.env`: `BALE_BOT_TOKEN`, `BALE_ADMIN_USER_IDS`. GifSearcherBot gets the same `bale:` block and env names.
Documented in each repo's configuration docs; NoxChat's `commands.md` gets `/sync` and the command list for Bale.

## GifSearcherBot
No new table: a GIF's file on the other messenger is an alias of the same GIF.
