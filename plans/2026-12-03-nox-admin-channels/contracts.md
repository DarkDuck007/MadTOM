# Contracts

## Studio RPCs (Python method ← proto RPC)

All requests carry `string node_id = 1`, which Python ignores. Python returns a dict whose keys are the proto field names in snake_case. Expected failures go in `error` and never raise. The same pattern is used by ListDevNotes / `list_dev_notes`.

| Proto RPC | Python method | Timeout |
|---|---|---|
| `ListModerationChats` | `moderation_list_chats` | 15 s |
| `GetModerationChat` | `moderation_get_chat` | 15 s |
| `ListModerationLog` | `moderation_log` | 15 s |
| `ModerationAdminAction` | `moderation_admin_action` | 15 s |

```proto
message NoxModerationChat {
  int64 chat_id = 1;
  string title = 2;
  bool enabled = 3;                 // moderation switched on by the chat's admins
  string autonomy = 4;              // suggest | act_and_notify | act_silently
  string bot_status = 5;            // administrator | member | left | kicked | unknown
  repeated string bot_rights = 6;   // e.g. can_delete_messages, can_restrict_members, can_pin_messages
  repeated string actions_enabled = 7; // subset of warn, delete, mute, unmute, pin
  uint32 rules_active = 8;
  uint32 rules_proposed = 9;
  uint32 warnings_live = 10;        // people with live warnings (abuse + rule)
  uint32 ignored_count = 11;        // active ignore:<uid> rules
  uint32 actions_24h = 12;          // mod_actions rows with status done in the last 24 h
  string last_action_at = 13;       // ISO UTC or ""
  uint32 max_mute_minutes = 14;
  string updated_at = 15;
  string updated_by = 16;           // "name (id)" of the admin who last changed policy, or ""
}

message NoxModerationRule {
  int64 id = 1;
  string action = 2;        // warn | delete | mute | unmute | pin
  string category = 3;      // spam | links | flood | language | nsfw | off_topic | abuse | general | custom
  string text = 4;
  string status = 5;        // active | proposed | rejected | archived
  bool is_default = 6;
  int64 created_by = 7;     // user id, 0 = Nox
  string created_by_name = 8;
  int64 approved_by = 9;
  string created_at = 10;
  string updated_at = 11;
}

message NoxModerationWarning {
  int64 user_id = 1;
  string user_name = 2;
  string kind = 3;          // abuse | rule
  uint32 count = 4;         // live warnings
  uint32 limit = 5;         // warnings_before_ignore for abuse, 0 for rule
  string last_at = 6;
  string last_reason = 7;
}

message NoxModerationIgnore {
  int64 user_id = 1;
  string user_name = 2;
  string expires_at = 3;    // "" = no expiry
  string created_at = 4;
  string reason = 5;
  uint32 ignores_total = 6; // ladder position (ignores of this person in this chat within reset window)
}

message NoxModerationPreprocessor {
  int64 id = 1;
  string name = 2;
  string kind = 3;          // static | code
  bool enabled = 4;
  repeated string actions = 5; // moderation action types it holds (static) or "code"
  string description = 6;
  uint32 runs = 7;
  uint32 error_count = 8;
}

message NoxModerationLogEntry {
  int64 id = 1;
  int64 chat_id = 2;
  string at = 3;
  string actor = 4;         // nox | preprocessor:<name> | review | admin:<id> | studio
  string action = 5;        // warn | delete | mute | unmute | pin | policy | rule_add | rule_edit | rule_archive | rule_propose | rule_approve | rule_reject | undo
  string status = 6;        // done | suggested | dismissed | refused | failed | undone
  int64 target_user_id = 7;
  string target_name = 8;
  repeated int64 message_ids = 9;
  int64 rule_id = 10;
  string reason = 11;
  string detail = 12;       // deleted text (truncated), rule text, policy diff
  string error = 13;
  string until = 14;        // mute end, ISO or ""
}

message NoxListModerationChatsRequest { string node_id = 1; }
message NoxListModerationChatsResponse { repeated NoxModerationChat chats = 1; string error = 2; }

message NoxGetModerationChatRequest { string node_id = 1; int64 chat_id = 2; }
message NoxGetModerationChatResponse {
  NoxModerationChat chat = 1;
  repeated NoxModerationRule rules = 2;
  repeated NoxModerationWarning warnings = 3;
  repeated NoxModerationIgnore ignores = 4;
  repeated NoxModerationPreprocessor preprocessors = 5;
  string error = 6;
}

message NoxListModerationLogRequest { string node_id = 1; int64 chat_id = 2; int64 before_id = 3; uint32 limit = 4; }
message NoxListModerationLogResponse { repeated NoxModerationLogEntry entries = 1; int64 next_before_id = 2; uint32 total = 3; string error = 4; }

message NoxModerationAdminActionRequest {
  string node_id = 1;
  int64 chat_id = 2;
  string action = 3;   // disable | enable | set_autonomy | archive_rule | clear_warnings
  string value = 4;    // autonomy for set_autonomy
  int64 rule_id = 5;
  int64 user_id = 6;
}
message NoxModerationAdminActionResponse { bool ok = 1; string error = 2; }
```

Notes:
- `chat_id = 0` in `ListModerationLog` means all chats.
- `limit` defaults to 50, with a maximum of 200.
- `next_before_id = 0` means there are no older entries.

Sample `moderation_get_chat` reply:
```json
{"chat": {"chat_id": -1001234, "title": "Test group", "enabled": true, "autonomy": "act_and_notify",
          "bot_status": "administrator", "bot_rights": ["can_delete_messages", "can_restrict_members"],
          "actions_enabled": ["delete", "mute"], "rules_active": 3, "rules_proposed": 1, "warnings_live": 2,
          "ignored_count": 1, "actions_24h": 4, "last_action_at": "2026-12-03T10:00:00Z", "max_mute_minutes": 60,
          "updated_at": "2026-12-03T09:00:00Z", "updated_by": "Alice (111)"},
 "rules": [{"id": 1, "action": "delete", "category": "general", "text": "Delete obvious spam, scams and flooding.",
            "status": "active", "is_default": true, "created_by": 0, "created_by_name": "", "approved_by": 0,
            "created_at": "2026-12-03T09:00:00Z", "updated_at": "2026-12-03T09:00:00Z"}],
 "warnings": [{"user_id": 42, "user_name": "Bob", "kind": "abuse", "count": 1, "limit": 2,
               "last_at": "2026-12-03T09:30:00Z", "last_reason": "insults"}],
 "ignores": [{"user_id": 43, "user_name": "Eve", "expires_at": "2026-12-03T16:00:00Z",
              "created_at": "2026-12-03T10:00:00Z", "reason": "kept cursing", "ignores_total": 1}],
 "preprocessors": [{"id": 9, "name": "antispam", "kind": "static", "enabled": true, "actions": ["delete"],
                    "description": "links from newcomers", "runs": 12, "error_count": 0}],
 "error": ""}
```

## Studio RPCs for channels (stage C, Debug → Channels)

Same rules as above. The Python methods live in `src/channels/rpc.py`.

| Proto RPC | Python method | Timeout |
|---|---|---|
| `ListChannels` | `channels_list` | 15 s |
| `GetChannel` | `channels_get` | 15 s |
| `ListChannelLog` | `channels_log` | 15 s |
| `ChannelAdminAction` | `channels_admin_action` | 15 s |

```proto
message NoxChannel {
  int64 channel_id = 1;
  string title = 2;
  string username = 3;              // public @username without @, or ""
  int64 linked_group_id = 4;        // discussion group, 0 = none
  int64 added_by = 5;               // user who made Nox an admin, 0 = unknown
  string bot_status = 6;            // administrator | member | left | kicked | unknown
  repeated string bot_rights = 7;   // e.g. can_post_messages, can_edit_messages, can_delete_messages
  bool chat_when_called = 8;        // answers posts that tag/name Nox or reply to its posts
  bool command_posts = 9;           // answers /nox <request> posts
  string brief = 10;
  string brief_by = 11;
  uint32 posts_today = 12;          // Nox posts this UTC day
  uint32 max_posts_per_day = 13;
  uint32 open_drafts = 14;
  string last_action_at = 15;       // ISO UTC or ""
  string created_at = 16;
  string updated_at = 17;
  string updated_by = 18;
}

message NoxChannelPost {
  int64 message_id = 1;
  string by = 2;                    // "nox", or the admin's signature / "<title> (admin)"
  string text = 3;
  string at = 4;
}

message NoxChannelDraft {
  int64 id = 1;
  int64 channel_id = 2;
  string kind = 3;                  // post | edit | delete | pin
  int64 target_message_id = 4;      // edit/delete/pin target, 0 for post
  string text = 5;
  int64 manager_id = 6;             // whose DM holds the preview
  int64 dm_chat_id = 7;
  int64 preview_message_id = 8;
  string status = 9;                // open (only open drafts are returned)
  int64 result_message_id = 10;
  string created_at = 11;
  string updated_at = 12;
}

message NoxChannelLogEntry {
  int64 id = 1;
  int64 channel_id = 2;
  string at = 3;
  string actor = 4;                 // nox | user:<id> | "<name> (<id>)" | studio | telegram
  string action = 5;                // bind | reply | command | post | edit | delete | pin | brief | setting | discard
  string status = 6;                // done | drafted | discarded | failed | capped | off | silent
  int64 message_id = 7;
  string detail = 8;
  string error = 9;
}

message NoxListChannelsRequest { string node_id = 1; }
message NoxListChannelsResponse { repeated NoxChannel channels = 1; string error = 2; }

message NoxGetChannelRequest { string node_id = 1; int64 channel_id = 2; uint32 recent = 3; } // recent: default 20, max 100
message NoxGetChannelResponse {
  NoxChannel channel = 1;
  repeated NoxChannelPost recent_posts = 2;   // newest first
  repeated NoxChannelDraft drafts = 3;        // open, newest first
  string error = 4;
}

message NoxListChannelLogRequest { string node_id = 1; int64 channel_id = 2; int64 before_id = 3; uint32 limit = 4; }
message NoxListChannelLogResponse { repeated NoxChannelLogEntry entries = 1; int64 next_before_id = 2; uint32 total = 3; string error = 4; }

message NoxChannelAdminActionRequest {
  string node_id = 1;
  int64 channel_id = 2;
  string action = 3;   // chat_when_called | command_posts (use enabled) | set_brief (use text) | discard_draft (use draft_id)
  bool enabled = 4;
  string text = 5;
  int64 draft_id = 6;
}
message NoxChannelAdminActionResponse { bool ok = 1; string error = 2; }
```

Studio can't post: posting stays with the channel's admins and their DM buttons.

### Channel spaces (stage C, S9)

`NoxChannel` gains `bool sandbox = 19; bool studios = 20;` (owner switches). `ChannelAdminAction` also takes
`action = sandbox | studios` with `enabled`.

| Proto RPC | Python method | Timeout |
|---|---|---|
| `GetChannelSpace` | `channels_space` | 15 s |

Request `{node_id, channel_id, limit}` (limit default 20, max 100). Response (snake_case JSON):

```json
{"channel_id": -1001234, "sandbox_on": true, "studios_on": true,
 "workspace": {"bytes": 1200, "image_bytes": 1200, "images": 1, "document_bytes": 0, "documents": 0,
               "file_bytes": 0, "files": 0, "limit_bytes": 1073741824},
 "sandbox": {"allowed": true, "state": "hibernated", "disk_used_bytes": 10, "disk_quota_bytes": 100,
             "last_used": "2026-12-03T10:00:00Z", "cpu_seconds_today": 1.5, "cpu_budget_seconds": 600, "error": ""},
 "quota_left": [{"kind": "image_ai", "window": "hour", "left": 2}],
 "jobs": [{"kind": "image", "job_id": "J-ab12", "requester_user_id": 702, "status": "done",
           "created_at": "…", "error": "", "from_dm": 702}],
 "actions": [{"id": 9, "at": "…", "actor": "user:702", "action": "transfer", "status": "done",
              "detail": "2 file(s) dm→-1001234 (workspace)", "error": ""}],
 "error": ""}
```

`quota_left` is the channel's own quota (its channel-turn work); `from_dm` is the DM a job reports to (0 = started
in the channel). `actions` holds `transfer` and `space/<tool>` entries only.

## Config keys (config.yaml)
`telegram.abuse_warnings`:
- `enabled`
- `warnings_before_ignore: 2`
- `warning_decay_days: 7`
- `ignore_ladder_hours: [6, 24, 72, 0]` (0 = no expiry)
- `ladder_reset_days: 90`

`preprocess`:
- `notify_chat_on_change`
- `notify_on_create`
- `notify_ignore_rules: false`

`moderation`:
- `enabled`
- `default_autonomy`
- `default_max_mute_minutes`
- `max_mute_minutes_cap`
- `hourly_caps.{warn,delete,mute,unmute,pin}`
- `max_delete_batch`
- `max_rules_per_chat`
- `max_rule_chars`
- `max_pending_proposals`
- `announce_on_promotion`
- `modlog_page_chars`
- `log_keep_per_chat`
- `deleted_text_chars`
- `admin_cache_seconds`
- `suggestion_ttl_hours`

`moderation.review`:
- `enabled: false`
- `model: ""`
- `batch_size`
- `batch_seconds`
- `max_per_hour`
- `max_queue`

`channels`:
- `enabled`
- `chat_when_called: true`
- `command_posts: true`
- `max_posts_per_day: 30`
- `max_brief_chars: 1500`
- `draft_ttl_hours: 48`
- `recent_posts: 10`
- `notify_adder: true`
