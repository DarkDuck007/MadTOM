# Implementation plans

Every implementation plan lives in a dated folder: `plans/YYYY-MM-DD-<slug>/`.

Each folder holds:

| File | Purpose |
|---|---|
| `README.md` | Context, decisions, architecture and phasing: the plan itself. |
| `progress.md` | A phase checklist plus a dated work log, updated as work lands. Delegated jobs and review results are recorded here. |
| `contracts.md` | Interfaces between components (APIs, wire protocols, config keys, DB tables), when the plan has them. |
| other `*.md` | Per-phase or per-topic notes (findings, test plans, decisions made mid-way). |

Start a plan's folder on the day the plan is approved. Later changes to it go into `progress.md` as dated entries, and `README.md` is edited in place. The older `planning/` folder holds plans written before this convention.

## Index

| Date | Plan | Status |
|---|---|---|
| 2027-01-01 | [Bale beside Telegram: NoxChat and GifSearcherBot](2027-01-01-bale-support/README.md) | in progress |
| 2026-12-30 | [Files up to 2 GB down and 1 GB up; deleting unused chat VMs](2026-12-30-large-files-vm-cleanup/README.md) | deployed |
| 2026-12-30 | [Local Telegram Bot API server for all three bots](2026-12-30-local-bot-api/README.md) | deployed |
| 2026-12-28 | [SlideForge on OpenCode instead of agy](2026-12-28-slideforge-opencode/README.md) | deployed |
| 2026-12-28 | [Speech recognition on TinyASR](2026-12-28-tinyasr-stt/README.md) | deployed |
| 2026-12-05 | [Per-user / per-chat overrides for every quota, Studio picker](2026-12-05-quota-overrides-all/README.md) | in progress |
| 2026-12-03 | [Nox moderation: forgiveness ladder + group admin (channels later)](2026-12-03-nox-admin-channels/README.md) | in progress |
| 2026-11-30 | [Group → DM memory + info score + segment search (combined rollout)](2026-11-30-group-dm-memory-and-segment-search/README.md) | proposal |
| 2026-11-28 | [Abuse bans: global, escalating, auto notice or emoji](2026-11-28-abuse-bans/README.md) | deployed |
| 2026-11-29 | [Guest mode: ignore/ban, sticker and GIF answers, media viewing, no duplicate context](2026-11-29-guest-mode-tools/README.md) | deployed |
| 2026-11-25 | [TTS rollout (nox-tts, vsock proxy, voiceover) + per-user /changequota overrides](2026-11-25-tts-rollout-and-quota-overrides/README.md) | in progress |
| 2026-11-29 | [File bundles; malformed tool calls no longer silent](2026-11-29-file-bundles/README.md) | in progress |
| 2026-11-25 | [SlideForge plugin fixes: broadcasts, previews, graphs, layout](2026-11-25-slideforge-plugin-fixes/README.md) | in progress |
| 2026-11-24 | [SlideForge monitoring: Go probe, shared auth hardening, Studio plugin](2026-11-24-slideforge-plugin/README.md) | in progress |
| 2026-11-22 | ["Studio not working": rejected native tool calls; sandbox media tools](2026-11-22-native-tool-calls/README.md) | deployed |
| 2026-11-22 | [Skip audio for GIFs and silent videos; audio only when asked](2026-11-22-silent-media/README.md) | deployed (Studio UI pending) |
| 2026-11-20 | [Nox sandbox VMs, preprocessors, scheduler](2026-11-20-nox-sandbox/README.md) | in progress |
