# Local Telegram Bot API server for all three bots

**Goal:** lift the cloud Bot API's file limits (20 MB down, 50 MB up) for NoxChat (tp1), SlideForge and GifSearcherBot
(tp2) without losing messages or file_ids.

## Setup
- One `aiogram/telegram-bot-api:10.5` container per machine, `--local`, loopback `:8081`, volume `/var/lib/telegram-bot-api`.
  - tp1: `NoxChat/services/telegram-bot-api`. tp2: SlideForge's `deploy/docker-compose.yml`, shared with GifSearcherBot.
- It runs as uid 1000, because `getFile` returns a path the bots open themselves.
- A cleaner container deletes media after 6 h, or oldest first above 4 GB (tp1 is 92% full).

## Code (same module in each bot: `bot_api.py`)
- `telegram.api_base`, `local_mode`, transfer timeout. `getFile` answers only when the server has the whole file.
- A size cap for every download. The cloud's 20 MB refusal used to be the only limit on several Nox paths.
- Download errors are redacted: local file paths contain the bot token, and Nox shows errors to the LLM.
- Nox notes files over the cap when the message arrives (`oversized_files`) and refuses them by file_id. The local server
  only knows a size after fetching the whole file.
- Nox's guest fallback posted to `api.telegram.org` directly; it now uses the bot's own server.

## Limits
| Bot | Before | After | Why |
|---|---|---|---|
| NoxChat down | 20 MB | 90 MiB | a sandbox transfer is one frame of at most 96 MiB |
| NoxChat up | 45 MB (exports 50 MB) | 85 MiB (exports 90 MiB) | same |
| SlideForge | 20 MB (configured 100 MB) | 100 MB down, 1900 MB up | already configured, blocked by the cloud |
| GifSearcherBot | 20 MB | 50 MB | GIFs |

## Transition
1. Rehearse on the idle beta bot: login, cloud file_ids, 120 MB both ways, re-download, way back.
2. Full test suites on tp1/tp2 in separate worktrees; the live checkouts stay untouched.
3. One bot at a time, least critical first: GifSearcherBot, SlideForge, NoxChat. For each: no active jobs → stop → local
   `getMe` → pull → cloud `logOut` → start. Until the `logOut`, any failure just restarts the bot on the cloud.
4. Rollback: `NoxChat/services/telegram-bot-api/README.md`.
