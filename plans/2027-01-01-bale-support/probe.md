# What to check with a real Bale token

NoxChat's `scripts/bale_probe.py` long-polls a **test** bot and prints payload shapes: field names, types, id sign and size.
No names, text or tokens. Put the token in a `.env`, never on the command line.

| Check | Decides |
|---|---|
| Sign and size of user, group and channel ids | the id offsets |
| Size of message ids; unique per chat or global | the message id offset |
| Plain text, a GIF and a sticker in a group: as member, then as admin | silent listening |
| Are `/sync` and `/sync@bot` delivered in groups | linking groups |
| Sticker and animation payloads | normalisation, sticker library |
| `getChatAdministrators` without being admin | the group admin check |
| `*a*b`, `snake_case`, `2 * 3 * 4`, Persian text with markers | the Markdown converter |
| `reply_to_message_id` on stickers, GIFs, albums | replies |
| 4096 characters, in Latin and in Persian | the text limit |
| 19/21 MB download, 49/51 MB upload | file limits |
| Fast messages until an error | rate limit, `retry_after` |
| `callback_query` fields, `edited_message` | buttons, edits |
| Does a GIF sent from Telegram's file keep its bytes | sha256 or fingerprint dedup |
