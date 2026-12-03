# Nox: forgiveness ladder, group moderation, channels — proposal

Status: proposal (2026-12-03). Nothing implemented yet.

## What exists today (relevant pieces)

| Piece | Where | Notes |
|---|---|---|
| `ignore_user` (chat scope) | `NoxChat/src/preprocess/tools.py:177` | Static `ignore:<uid>` preprocessor (react + drop). No warning step, no default expiry. Only bot admins exempt. |
| Global bans | `NoxChat/src/moderation/bans.py` | Escalating 7/14/28 d, evidence, per-chat daily cap. Considered balanced; leave alone. |
| Bully rule | `NoxChat/personas/_base.yaml:33` | Already says "not banter/1 joke… ≤1 comeback, then ignore_user, prefer expires_in_hours". Prompt-only, so the model still over-fires. |
| Preprocessor engine | `NoxChat/src/preprocess/engine.py` | Actions: pass/stop/drop/say/react/invoke/cron. `drop` skips chat admins. No moderation actions. |
| Discussion groups | `NoxChat/src/telegram/discussion.py` | Linked-channel detection, non-member comment threading, visibility fix. |
| Bot membership | `NoxChat/src/telegram/handlers.py:81` | `my_chat_member` persists present/left/kicked. Doesn't record **admin rights**. No `channel_post` handling. |
| Delete/edit | `NoxChat/src/telegram/message_tools.py` | Own messages only. |

---

## A. Forgiveness ladder (replace "one joke → ignored")

Problem: the "don't ignore over jokes" rule lives only in the prompt, so the model can ignore someone on the first message. Enforce it in the server and give Nox a cheaper option than ignoring.

### Design
1. **New `warn` action on `ignore_user`** (no new tool, so the tool list stays the same size): `ignore_user(action="warn", user_id, reason, evidence_message_ids)`.
   - Records a strike in a new `user_warnings` table `(chat_id, user_id, kind='abuse', at, reason, evidence, actor)`.
   - Nox writes the warning in its own voice (in character, not a form letter). The tool result returns `{"warning": 2, "of": 3}` so Nox can say "last warning".
2. **Server-side gate on chat-scope ignore**: `action="ignore"` is refused with a hint ("warn first: 1/2 warnings given") unless
   - the person has ≥ `warnings_before_ignore` live warnings in this chat, **or**
   - `severity="severe"` with evidence (threats, slurs, doxxing, sexual harassment, flooding). This bypass is logged, and Studio flags it.
3. **Decay and forgiveness**:
   - Warnings expire after `warning_decay_days` (default 7).
   - A sincere apology or a vouch from an admin can clear them: `action="forgive"` clears warnings and lifts the ignore.
   - **The first ignore is always timed**: default 6 h, capped at `first_ignore_max_hours`. Later ignores escalate 6 h → 24 h → 72 h → open-ended. Today an ignore with no `expires_in_hours` lasts forever.
4. **Transcript tag**: lines from a warned person carry `[warned 1/2]`, the same way `[banned]` works, so Nox remembers it already warned them across turns and coalescing.
5. **Prompt rewrite (terse)**, `_base.yaml:33`:
   > Teasing/roasting/jokes at you ≠ abuse — banter back. Real abuse (cursing at you, family insults, harassment): warn via ignore_user(action=warn), in your voice. After 2 warnings → timed ignore. Severe (threats, slurs, doxxing) may skip warnings. Apology → forgive.
6. **DMs**: in a DM, an ignore is a ban. Run the same ladder before a DM ban (except severe abuse). Global bans keep their own escalation; a ban needs the warnings to have run out (or severity), so the 7-day ban stops being the first response in DMs.

Config (`config.yaml` → `telegram.abuse_warnings`): `enabled`, `warnings_before_ignore: 2`, `warning_decay_days: 7`, `first_ignore_max_hours: 6`, `ignore_ladder_hours: [6, 24, 72]`, `apply_in_dms: true`. Studio: a warnings and ignores panel per chat, with severe bypasses highlighted.

Effort: small. One table, a tool branch, a gate, a transcript tag and a prompt line. Ship first.

---

## B. Group moderation (opt-in, rulebook-driven)

Principle: **Nox never moderates a group until that group's human admins switch it on and write the rules.** Nox runs the rules; it doesn't make them.

### B1. Rights awareness
- Extend `handle_my_chat_member` so that when Nox's status is `administrator`, it stores the rights it was given: `can_delete_messages`, `can_restrict_members`, `can_pin_messages`, `can_invite_users`, `can_manage_topics`, and for channels `can_post_messages` / `can_edit_messages`. They go in a new `chat_bot_rights` row and are refreshed on every promotion or demotion.
- If Nox is promoted but moderation is off, post one short message in the group: "I have admin rights here but moderation is off. Admins: `/moderation` to set it up."

### B2. Consent and the rulebook
- `/moderation` (or "Nox, enable moderation") works **only for chat admins who hold the matching right themselves**. The check is a live `get_chat_member` call; Nox's opinion of who is an admin doesn't count. An admin without `can_restrict_members` can't grant Nox mute powers.
- New table `chat_mod_policy (chat_id, enabled, autonomy, allowed_actions, max_mute_hours, rules_text, updated_by, updated_at, version)` and `chat_mod_rules (chat_id, id, category, rule_text, action, created_by, approved_by)`.
- **Rules** are short, admin-authored statements in the categories Nox understands, each mapped to an allowed action:
  - `spam`: ads, crypto, "DM me" from new members → delete (+ mute 24 h on repeat)
  - `links`: links from members who joined < 24 h ago → delete
  - `flood`: > 5 messages in 10 s → mute 10 min
  - `language`: only English and Persian → warn, then delete
  - `nsfw`, `politics`, `off-topic`, `custom`
- **Nox can draft rules but not approve them**:
  - An admin says "Nox, delete crypto ads". Nox calls `moderation(action="propose_rule", …)`. The rule shows in chat with an **Approve / Reject** inline button. The button checks that whoever presses it is a chat admin.
  - If an admin dictates a rule directly ("Nox, set rule: …") and the requester is a verified admin, it applies at once (still announced).
- **Autonomy levels** per chat:
  1. `suggest`: Nox only reports ("This looks like spam, admins?" + buttons Delete / Mute / Ignore).
  2. `act_and_notify` (recommended default once enabled): acts, then posts a short note with an Undo button.
  3. `act_silently`: acts, and logs to `/modlog` only.

### B3. The `moderation` tool (exists only in chats where moderation is enabled)
- Actions: `delete(message_ids, rule_id)`, `mute(user_id, minutes, rule_id)`, `unmute`, `warn(user_id, rule_id)`, `propose_rule`, `list_rules`, `log`.
  - `warn` shares the `user_warnings` table with section A, with `kind='rule'`, so one person's chat-rule warnings and abuse warnings are counted separately.
  - Kick and ban from the group: phase 2, off unless an admin explicitly allows them.
- **Rule-gated, as you asked**:
  - The tool's description and its `tool_guide('moderation')` text get this chat's rulebook appended. Nox sees the rules exactly when it is about to moderate, not in every prompt.
  - Every call must name a `rule_id`. An action the rule doesn't allow is refused by the server.
- **Server-side hard limits**:
  - Never act on the chat creator or admins, or on `ADMIN_USER_IDS`.
  - Mutes are capped at `max_mute_hours`.
  - Per-chat hourly caps on deletes and mutes. If the cap is hit, Nox switches to `suggest` and pings admins.
  - Evidence is required.
- **Audit**:
  - `mod_actions` table stores the actor (Nox, a preprocessor rule, or an admin via a button), the rule, the target, and **the deleted text and media handle**, so admins can review a delete even though it can't be undone.
  - `/modlog` in chat, a Moderation tab in Studio, and an Undo button for mutes.
- **Admin notification**: optional per chat. Admins who have started a DM with Nox can opt in to a DM digest of actions.

### B4. Preprocessors do the routine work, so no LLM call is needed for every message
Nox isn't woken by every message, so the cheap path has to be preprocessors:
- **New preprocessor actions `delete`, `mute`, `warn`**. Each is allowed only if moderation is enabled, the action is in `allowed_actions`, and Nox holds the right. Each must carry a `rule_id`, so the audit log and limits apply the same way. Chat admins stay immune, as with `drop`.
- **Richer message events** so static rules can be written without code:
  - `has_link`, `link_domains`, `forward_origin` (user, channel or hidden), `is_new_member` / `member_since`, `user_msg_count_in_chat`, `mentions`, `has_media`, `media_kind`, `lang_guess`
  - Rate fields for flood rules: `user_msgs_last_10s`
- **Built-in templates**, with no sandbox grant needed: `preprocessor(action="create", template="antispam_new_member_links" | "flood" | "forwarded_channel_spam" | "lang_only", params={…})`. They compile to static rules with filters. Code preprocessors are still available for chats that have a sandbox grant.
- **New `review` action**, a middle ground: a message the rule finds suspicious but unclear gets queued. Up to N queued messages, or T seconds' worth, get batch-classified by a cheap model against the rulebook, and only clear verdicts trigger actions. This avoids waking full Nox per message, and spam waves get handled in one call.
- **Guide nudges**:
  - `tool_guide('moderation')` says: "If you deleted the same kind of thing twice, propose a preprocessor template instead."
  - After N similar manual deletes, the tool result itself returns that hint, the same way `ignore_user` hints at global bans today.

### B5. Join events (phase 2)
`chat_member` updates (needs admin + `allowed_updates`) enable "new member" rules: a link-free probation window, optional welcome text via a static `say`, and an optional button captcha. This feeds `is_new_member` in B4.

---

## C. Channels

### What Telegram allows (this shapes the design)
- A bot can post only if it is a channel **admin** with `can_post_messages`. Posts appear **as the channel**, not as Nox.
- Bots receive `channel_post` / `edited_channel_post` for channels where they are admin. Those posts have **no user identity** (`sender_chat` = the channel; at most an `author_signature` string). Everyone who can post in a channel is an admin anyway, but you can't tell *which* admin.
- A channel's comments live in its **linked discussion group**, which Nox already handles well (threading, member visibility).
- A bot can't read channel history from before it joined, and can't list subscribers.

### Recommendation: the channel is a publication, the manager's DM is the control room, the discussion group is where Nox talks

Three places, each with one job:

| Place | What Nox does there |
|---|---|
| **Manager DM** (primary control) | Drafts, previews, approval, scheduling, editorial brief, comment-reaction summaries. |
| **Channel** | Only publishes (posts, edits, pins). Never chats. |
| **Linked discussion group** | Converses with commenters as today, moderated by section B if enabled. Knows it is "the voice behind this channel". |

Why DM rather than "the same way as always":
- In the channel itself, no person can be identified as the author of a message, so there's no reliable way to check who is invoking Nox, and replies would land as public channel posts.
- The DM gives a verified user id, private drafting, and room to iterate.
- Optional secondary trigger: a channel post starting with `/nox …` is accepted, since only admins can post. Nox deletes the command post and replies in the managers' DMs with a draft. It's convenient, but the DM stays the main way in.

### C1. Binding
- `my_chat_member` with `chat.type == "channel"` and admin status: record the channel and its rights. The `from_user` of that event is the person who added Nox, and becomes the first **manager**.
- If they've started a DM, Nox DMs them: "I was added to **X** with post rights. Manage it from here?" → `channel_bindings (channel_id, linked_group_id, managers[], autonomy, brief, created_at)`.
- Every action re-verifies the requester with a live `get_chat_member(channel, user)` check: still an admin, with `can_post_messages`. Being added as a manager can't escalate anyone's rights.
- Multiple managers: any channel admin can claim manager status from their DM ("/channels", which lists channels where both they and Nox are admins).

### C2. The `channel` tool (only in DMs of verified managers, and optionally in the linked group for channel admins)
- `draft(channel, text/media/doc)`: preview in DM with buttons **Post now / Schedule / Edit / Discard**. Media and docs come from the existing studios, and the manager's quota pays for them.
- `post`, `schedule(at|cron)`, `edit(post_id)`, `delete(post_id)`, `pin`, `list(recent)`, `brief(get|set)`.
  - By default Nox only edits or deletes posts it made itself.
- **Editorial brief** per channel: voice, language, format rules, topics, hashtags, signature line, posting cadence, no-go topics. It's appended to the tool guide when the channel tool is in play, the same pattern as the moderation rulebook.
- **Autonomy** per channel:
  1. `draft_only` (default): nothing is posted without a button press.
  2. `approved_series`: a manager approves a *series* once (e.g. "daily 9:00 tech digest"). Each run posts directly, with an undo window, and drafts go to the DM if confidence is low or a no-go topic is hit.
  3. `autonomous`: Nox may post within the brief and caps. Off unless an admin turns it on.
- Hard caps: posts per day, edits per post, and a quiet-hours window. Everything goes to `channel_actions` for audit.

### C3. Scheduling and series
Reuse the cron infra:
- New cron target `channel_post`. Its origin chat is the manager DM, so quota and notices go there.
- A series cron `invoke`s a Nox turn in the manager-DM context with the channel brief plus recent posts, and the output becomes a draft (or a post, depending on autonomy).
- This is the same nested-cron and limits machinery that already exists, with no new scheduler.

### C4. Keeping channel ↔ discussion ↔ DM coherent
- **Record channel posts**: handle `channel_post` / `edited_channel_post` into `messages` under the channel's chat_id, whoever posted them, so Nox knows what the channel has published (including posts by humans).
- **Discussion-group context**: extend `chat_context_lines` with "You also publish this channel's posts (autonomy: draft_only). Post-publishing requests go through managers." This stops commenters from asking Nox to post, or makes Nox send those requests to the managers.
- **Manager-DM context**: when a manager talks about a channel, inject a compact cross-chat block: last N posts, and a summary of comment activity per post (counts, sentiment, top questions). This builds on the Group→DM memory work (`2026-11-30-group-dm-memory-and-segment-search`) rather than adding a separate path.
- **Insights**: `channel(action="insights", post_id|range)` summarizes the discussion under posts, which is useful for "what did people think of yesterday's post?"
- **Per-post comment threads**: Nox replies in the thread of the post it's about (already supported by `thread_followups`).

---

## Phasing

| Phase | Scope | Size |
|---|---|---|
| **P0** | A. Forgiveness ladder (warn action, gate, decay, timed first ignore, `[warned]` tag, prompt line, config, Studio panel) | S |
| **P1** | B1–B3. Rights tracking, `/moderation` consent, rulebook + proposal buttons, `moderation` tool, hard limits, `mod_actions` audit, `/modlog` | M |
| **P2** | B4–B5. Preprocessor `delete`/`mute`/`warn`, richer events, templates, `review` batch classifier, join events | M |
| **P3** | C1–C2. Channel binding, manager DM control, `channel` tool, drafts + approval, brief, record `channel_post` | M–L |
| **P4** | C3–C4. Series/scheduling via cron, cross-chat context, insights, autonomy levels beyond draft_only, Studio channel views | M |

Following existing conventions:
- Every cap goes in `config.yaml` with Studio monitoring.
- The MADTOM Studio side (moderation and channel tabs) goes to a delegate after each phase.

## Open decisions
1. Warnings before ignore: **2** (third offence → ignore) or 3?
2. Should the ladder also gate DM bans (recommended yes, except severe abuse)?
3. Who can enable moderation: any admin with the matching right (recommended), or only the creator?
4. Default moderation autonomy once enabled: `act_and_notify` (recommended) or `suggest`?
5. Channel default autonomy: `draft_only` (recommended). Should `/nox` command posts inside the channel be supported at all?
