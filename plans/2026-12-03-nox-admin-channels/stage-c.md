# Stage C: channels (P3 now, P4 next)

Built from the decisions in README.md §C and proposal.md §C. Work happens on the `channels` branch in NoxChat and
MADTOM and is **not deployed to tp1** until the user says so.

## What Telegram gives us
- `channel_post` / `edited_channel_post` reach a bot only where it is an admin. A post has no `from_user`, only the
  channel as `sender_chat` and sometimes an `author_signature`. Only channel admins can post, so anyone posting is
  an admin, but which admin is unknown.
- Nox's own posts appear as the channel. Bots get no update for their own messages, so the dispatcher's own
  `messages` rows (`is_bot=1`) under the channel id are the record of what Nox posted.
- Pinning in a channel needs `can_edit_messages`; posting needs `can_post_messages`; deleting needs
  `can_delete_messages`.

## P3 scope (this step)
1. **Binding.** `my_chat_member` for a channel where Nox is an admin creates or refreshes a `channels` row: title,
   username, linked discussion group, and who added Nox. Nox DMs the person who added it, if they have started a DM:
   "Manage it from here: /channels".
2. **In the channel.**
   - Every post is recorded in `messages` under the channel id, with the sender shown as
     "<channel title> (admin)" or the signature. Edited posts update that text.
   - **Tag or name.** A post that tags or names Nox, or replies to one of Nox's posts, gets a reply post in the
     channel. This is on by default (`chat_when_called`); the owner can turn it off.
   - **`/nox <request>`.** Nox writes a post for the request, as a new post. If the command replied to a post,
     Nox's post replies to that post. After Nox's post goes out, the command post is deleted. This is on by default
     (`command_posts`); the owner can turn it off.
   - Never ambient. No group-only tools (`moderation`): `chat_kind()` returns `channel` for known channels.
   - A daily cap on Nox posts per channel (`channels.max_posts_per_day`). Over the cap, the call is ignored and
     logged.
   - Chat context for channels: everything Nox sends is a public post as the channel; one post per request; the
     brief applies.
3. **The manager's DM.**
   - `/channels` lists the channels where the user is an admin with `can_post_messages` (checked live) and Nox is an
     admin. The panel is one message, edited in place, with Back/Close. It shows rights, settings and the brief.
   - The owner (status `creator`) toggles `chat_when_called` and `command_posts`.
   - `channel` tool (DM only, the requester verified live as a post admin):
     - `list` and `recent` (last posts).
     - `draft` (preview with **Post now / Discard**).
     - `edit` and `delete` (Nox's own posts only; preview with Apply / Cancel).
     - `pin` (preview).
     - `brief` (get/set, managers).
     - `settings` (owner only).
   - Nothing changes in the channel from the DM without a manager pressing a button (`draft_only`).
4. **Audit.** Every channel action (draft, post, edit, delete, pin, setting, brief, refusal) is written to
   `channel_actions`.
5. **Discussion group.** When the group belongs to a known channel, its context line names the channel and says
   that posting requests go to the channel's admins.
6. **Config.** A `channels:` section in config.yaml for every cap and default. Docs go in `docs/configuration.md`.
7. **Studio.** Debug → Channels sub-tab: channels, rights, settings, brief, recent posts, open drafts and the
   action log. Python RPCs are mine, proto/Go goes to codex sol, the UI goes to agy.

## P4 (next)
- Scheduling and series through cron: a `channel_post` target, and an `approved_series` autonomy level.
- Media in drafts (image/document studio handles).
- An option to answer in the post's comments instead of the channel.
- Cross-chat context in the manager DM, and comment insights per post.

## Data
| Table | Columns |
|---|---|
| `channels` | channel_id PK, title, username, linked_group_id, added_by, chat_when_called, command_posts, brief, brief_by, created_at, updated_at, updated_by |
| `channel_drafts` | id, channel_id, kind (post/edit/delete/pin), target_message_id, text, manager_id, dm_chat_id, preview_message_id, status (open/done/discarded/expired), result_message_id, created_at, updated_at |
| `channel_actions` | id, channel_id, at, actor, action, status, message_id, detail, error |
