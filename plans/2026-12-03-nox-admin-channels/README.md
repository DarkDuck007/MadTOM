# Nox: forgiveness ladder (A) + group moderation (B); channels later (C)

Status: **in progress** (approved 2026-12-03). The original proposal is in [proposal.md](proposal.md). Progress is tracked in [progress.md](progress.md), and the interfaces are in [contracts.md](contracts.md).

## Decisions (user, 2026-12-03)

### A. Forgiveness ladder
1. **2 warnings, then an ignore.** Set in `telegram.abuse_warnings.warnings_before_ignore` in config.yaml.
2. **The ladder gates DM bans too.** There is no "severe" bypass flag. For severe abuse, Nox calls `ignore_user` warn, warn, ignore back to back, so the person is banned on the third call.
3. **`forgive` is a dedicated action.** It clears live warnings, removes the chat ignore, and lifts a ban when used in a DM or with scope=global. Nox no longer deletes the ignore preprocessor by hand.
4. **Preprocessor change notices can be switched off in config.yaml.** The keys are `preprocess.notify_chat_on_change` and `notify_on_create`, plus a new `notify_ignore_rules` (default false) that covers ignore, warn and forgive.

### B. Group moderation
1. **Who can enable it:** a chat admin who holds the same Telegram right (the creator always qualifies). This is a live `get_chat_member` check.
2. **Autonomy once enabled:** `act_and_notify`. The other options are `suggest` and `act_silently`.
3. **Every action starts disabled.** The actions are `warn`, `delete`, `mute`, `unmute` and `pin`; `unmute` is a separate action from `mute`. An admin enables each action individually.
   - Each action has a brief, general default rule.
   - Nox proposes more specific rules and asks admins for details.
4. **Rulebook edits work only when the requester is a chat admin.** The requester is the last human sender in the turn.
   - Nox may propose rules at any time. A proposed rule posts **Approve / Reject** buttons that only admins can use.
5. **`/modlog` keeps everything moderation does**, including rule and policy edits.
   - It is paged with ◀ ▶ buttons.
   - A page is capped by message length, not by entry count.
6. **Preprocessors get `warn`, `delete`, `mute`, `unmute` and `review` actions.**
   - These go through the same gate as the tool: policy, rule, rights, limits and audit.
   - `review` (a batch classifier) is implemented but **disabled** in config.yaml until a cheap model exists.
7. **Studio:** a new Debug → **Moderation** sub-tab.
   - It shows moderated chats, their policy and rights, rules, warnings and ignores, moderation preprocessors, and the paged log.
   - Studio can also disable moderation for a chat, change its autonomy, archive a rule, and clear a person's warnings.

### C. Channels (later stage, not in this step)
- Nox also chats inside channels by default when it is tagged or called by name. The channel owner can configure this.
- `/nox` command posts are supported.
- The rest is as in proposal.md §C.

### Delegation for this step
| Work | Who |
|---|---|
| NoxChat Python | me |
| Investigation | codex `gpt-6.2-astra` |
| proto + Go probe | codex `gpt-6.2-sol` |
| Studio UI | agy (Gemini) |
| Tests and tp1 deploy | me only |

## Architecture (A + B)

### Modules
| Module | Contents |
|---|---|
| `src/moderation/warnings.py` | `abuse_log` table (warn / ignore / forgive / ban events per chat and person), live-warning counts, the ignore ladder, `[warned n/N]` tags |
| `src/moderation/rights.py` | Nox's own admin rights per chat (`chat_bot_rights`), written from `my_chat_member`; live chat-admin checks |
| `src/moderation/policy.py` | `chat_mod_policy` and `chat_mod_rules`: enable/disable, actions, autonomy, rules, proposals |
| `src/moderation/service.py` | `perform()`: the single gate for every acting path (tool, preprocessor, review, button) |
| `src/moderation/log.py` | `mod_actions` audit table; char-capped pages for `/modlog` |
| `src/moderation/review.py` | Batch queue for the preprocessor `review` action (off by default) |
| `src/moderation/tool.py` | The `moderation` tool (group chats, deferred) |
| `src/moderation/telegram.py` | `/moderation`, `/modlog`, and callback buttons (`mod:` prefix) |
| `src/moderation/rpc.py` | Studio RPCs |

### What `perform()` checks, in order
1. Moderation is enabled globally and for this chat.
2. The action is enabled in this chat.
3. Nox holds the Telegram right the action needs.
4. The rule exists, is active, and belongs to this action.
5. The target is not the chat creator, a chat admin, a bot admin (`ADMIN_USER_IDS`), or Nox itself.
6. The message ids are in this chat and come from the target.
7. The mute length is within the chat's maximum, which is itself within the global cap.
8. The per-chat hourly cap for this action is not exceeded. When it is, Nox falls back to suggesting the action instead.

Then, by autonomy:
- `suggest`: a message with Do it / Dismiss buttons.
- Otherwise: the action runs, and under `act_and_notify` a short notice follows (mutes get an Undo button).

Every outcome is written to `mod_actions`.
