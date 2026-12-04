# Per-user / per-chat overrides for every quota (Studio picker)

Status: in progress (2026-12-05)

## Goal

Studio's User Quotas tab can override **every** per-user and per-chat limit (LLM, image
studio, document studio, audio, workspace, sandbox, stickers, channels), not just the LLM
quota. The admin picks a user or chat from a searchable list, so no typing numeric IDs.
Before this, only the LLM limits could be overridden (`/changequota`, `user_quota_overrides`).
Studio limits had only `exempt_user_ids` in config.yaml.

## Model

- Subject = `user` (Telegram user id) or `chat` (chat id; a DM chat id equals the user id).
- An override replaces the config.yaml value for that subject only. **0 = unlimited** for every
  key, including keys whose config field has `ge=1`. Flag keys take 0/1.
- Resetting removes the override; the config.yaml value applies again.
- Storage: new table `quota_limit_overrides(kind, subject_id, key, value REAL, updated_at,
  updated_by, PK(kind, subject_id, key))`. The LLM keys keep their existing storage (see below).
- NoxChat keeps all overrides in an in-memory cache (loaded at startup, updated on every write).
  The enforcement points are sync and read the cache. No DB read is added on the hot paths.

## Key registry (`src/quota/limits.py`, `KEYS`)

User keys (`kind=user`):

| key | group | default (config.yaml) | unit / window | enforced in |
|---|---|---|---|---|
| `exempt` | General | 1 if in ADMIN_USER_IDS else 0 | flag | image `is_exempt`, doc `doc_quota_exempt`, LLM `_user_exhausted`, audio `_limits_for` (requester) |
| `llm.user_5h` / `llm.user_24h` | LLM | `rate_limit.user_limit_5h/24h` | calls 5h/24h | `user_quota_overrides` scope `all_chats` |
| `llm.global_5h` / `llm.global_24h` | LLM | `rate_limit.user_global_limit_5h/24h` | calls 5h/24h | `user_quota_overrides` scope `global` |
| `image.ai.per_hour` / `per_5_hours` / `per_day` | Image studio | `image_gen.user_limits.ai.*` | jobs 1h/5h/24h | `image_quota._limits` |
| `image.pillow.per_hour` / `per_5_hours` / `per_day` | Image studio | `image_gen.user_limits.pillow.*` | jobs | `image_quota._limits` |
| `doc.hour` / `doc.five_hours` / `doc.day` | Document studio | `doc_gen.user_limits.*` | jobs (revision 0.5) | doc_jobs user quota |

Chat keys (`kind=chat`):

| key | group | default | enforced in |
|---|---|---|---|
| `llm.chat_5h` / `llm.chat_24h` | LLM | `rate_limit.dm_limit_*` (private) / `group_limit_*` | `chats.quota_5h/24h` (existing `/changequota`) |
| `image.jobs_per_hour` | Image studio | `image_gen.max_jobs_per_chat_per_hour` | image_jobs |
| `doc.jobs_per_hour` | Document studio | `doc_gen.max_jobs_per_chat_per_hour` | doc_jobs |
| `doc.active_jobs` | Document studio | `doc_gen.max_active_jobs_per_chat` | doc_jobs (3 places) |
| `audio.queued_jobs` / `audio.jobs_per_minute` / `audio.jobs_per_hour` / `audio.minutes_per_hour` | Audio | `audio.chat_limits.*` | `AudioService._limits_for` |
| `workspace.max_mb` | Workspace | `workspace.max_bytes_per_chat` / 2^20 | workspace.py quota check + usage report |
| `stickers.jobs_per_hour` | Stickers | `stickers.max_jobs_per_chat_per_hour` | media/jobs.py |
| `channels.posts_per_day` | Channels | `channels.max_posts_per_day` | channels post cap |
| `sandbox.cpu_seconds_per_day` | Sandbox | `sandbox.daily_cpu_seconds_per_chat` | nox-sandbox daemon |
| `sandbox.background_jobs` | Sandbox | `sandbox.max_background_jobs_per_chat` | nox-sandbox daemon |
| `sandbox.snapshot_mb` | Sandbox | `sandbox.snapshot_quota_mb_per_chat` | nox-sandbox daemon |

The LLM keys are pairs stored in one row (`user_quota_overrides` / `chats.quota_*`). Setting one
key writes the pair. The other half keeps its current override, or takes its config value if it
has none. Resetting either key removes the pair. `/changequota` keeps working unchanged. The
per-user-in-one-chat LLM scope (`chat`) stays in the existing LLM editor.

Not covered: TTS chat limits. The nox-tts daemon enforces them from its own copy of config.yaml.

## Sandbox daemon (nox-sandbox, Go)

- `PUT /v1/limits` with body `{"chats": {"<chat_id>": {"daily_cpu_seconds": n, "max_background_jobs": n,
  "snapshot_quota_mb": n}}}` replaces the whole set. A field that is left out uses the config value. 0 = unlimited.
  The set is persisted as `limits.json` next to `grants.json` and loaded at start.
- `GET /v1/limits` returns the same shape.
- The manager's effective per-chat limits are used everywhere the config values were used: exec
  reserve, jobs, snapshot, the TTS proxy, the control status (`cpu_budget_seconds`).
- NoxChat pushes the full set at startup and after each sandbox.* change. If the daemon is down,
  the set call still succeeds and returns a `warning`. The next push syncs the daemon.

## Control RPCs (NoxChat → probe → Studio)

| NoxChat method | gRPC | proto |
|---|---|---|
| `quota_subjects` | `ListQuotaSubjects` | `NoxQuotaSubjectsRequest/Response` |
| `quota_limits_get` | `GetQuotaLimits` | `NoxQuotaLimitsRequest/Response` |
| `quota_limit_set` | `SetQuotaLimit` | `NoxSetQuotaLimitRequest/Response` |

Payload shapes are the proto messages in `MADTOM_GOLANG/proto/madtom/v1/noxchat.proto`, using
snake_case JSON field names.

## Studio (User Quotas tab)

- The top section "Limits & overrides" has a picker on the left: a search box, a Users | Chats | Overridden
  filter and a list of subjects (name, @username / type, id, override count, EXEMPT/ADMIN badges).
- Clicking a subject loads its limits on the right, grouped by `group`, with these columns: Limit, Default, Override, Effective, Used.
  Each row has an edit box with Set and Reset. Flag rows use a checkbox.
- Clicking a Top-users row, an override row or a ban row selects that user in the picker.
- The existing LLM editor gets its user id from the picker selection.
