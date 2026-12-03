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
