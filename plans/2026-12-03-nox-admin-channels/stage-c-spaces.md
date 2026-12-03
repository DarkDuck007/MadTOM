# Stage C, part 3: channel spaces (sandbox, studios, workspace, file transfer)

Status: **plan, not started**. Questions answered on 2026-12-03 (see Decisions). Waiting for the go-ahead.

## Goal
- Each bound channel gets its own **space**: its own sandbox VM, workspace (IMG-/VID-/DOC-/FILE-) and studio jobs,
  all keyed by the channel's chat id. Nox uses it:
  - **inside the channel**, in channel turns, as with any chat;
  - **from the DM of any of the channel's posting admins**, working in the channel's space instead of the DM's.
- Files move between spaces: DM ↔ channel, in both directions. They can go to or from a workspace or a sandbox, so
  DM sandbox → channel sandbox works too, which isn't possible today.
- Quotas follow **who asked**. Work an admin asks for from their DM counts against that admin. Work asked for
  inside the channel counts against the channel, because a post can't be traced to one admin.
- Nox can post files in the channel through drafts with buttons (S5).

## How it works today (scan of NoxChat at a952fe3)
- Every tool gets its chat from the hidden `chat_id`, which `ToolRegistry.execute_tool` fills in from the turn
  context. That makes it the one place to swap spaces (`src/tools/registry.py:259-302`).
- Sandbox VM, workspace, studio admission (active jobs, starts per hour), storage, and the Go service's CPU, disk
  and job quotas are all **per chat_id**. Swapping chat_id therefore moves all of them to the channel.
- Studio **per-requester** limits (AI images, Pillow, documents over 1h/5h/24h windows) are per **user**, across
  all chats (`src/media/image_quota.py`, `doc_jobs.py:164-249`). Unknown users are exempt.
  - Channel posts have no user, so a studio job started **inside a channel** today has no requester limit at all.
- The **LLM turn quota** applies to the conversation, so a DM turn counts against the DM and the admin.
- Fragile points if we only swap chat_id:
  1. **Completion goes to the wrong chat.** Image and doc jobs and sandbox background jobs call
     `notify_task_result(job.chat_id)`, so a job started from the DM would wake Nox **in the channel**, which
     posts publicly. The job tables have no column for where to report back (`image_jobs.py:930-986`,
     `doc_jobs.py:1642-1760`, `sandbox/tools.py:_poll_job`).
  2. **Wrong requester and trigger.** Both studios read the turn's triggering message ids and look them up with
     `get_message(chat_id, id)`. With the channel id, a DM message number names an unrelated channel post
     (`image_jobs.py:370-388`, `doc_jobs.py:509-521`). `reply_to_message_id` has the same problem.
  3. **Attaching a channel-space file in the DM fails.** Reply tags (`<image id=…>`, `<document id=…>`) look
     handles up in the conversation's chat only (`dispatcher.py:235-295,410-467`).
  4. **`file_bundle send` posts publicly.** It sends straight to its chat_id, so in channel space it would post
     the ZIP in the channel (`bundles.py:608-617`).
  5. **Typing indicators.** Studios send "uploading…" chat actions to the job's chat.
  6. **Sticker/GIF search** writes the turn's handle map. Keep those tools out of space switching.
  7. **The DM prompt** (job board, sandbox manifest) describes only the DM's own space.

## Design

### S1. Space switch in the registry (one choke point)
- `register_tool(..., spaces=True)` marks a tool as space-aware:
  - `sandbox_run` and `sandbox_manage`
  - `create_image` and `image_jobs`
  - `create_document` and `document_job`
  - `convert_video`, `workspace`, `view_pdf_page` and `view_pdf_pages`
  - `file_bundle`
- **Not space-aware:** `save_file`, `save_image` and `save_profile_photo`, because they take DM message ids
  (moving those files is S4's job), and the sticker/GIF tools.
- In **private chats only**, `get_openai_tools` adds an optional `channel_id` integer to those tools' schemas:
  "work in this channel's space (channel list); omit for this chat".
  - Groups and channels never see the parameter.
  - The schema is the same in every DM, so the tool list stays stable.
- `execute_tool`: when a space-aware call carries `channel_id`:
  1. The chat must be private, and the requester must be its owner (`requester == chat_id`).
  2. The channel must be bound, and `service.manager(channel_id, requester)` must be true: creator, or an admin
     with *Post messages*. A short cache is fine, but the button-press paths stay fresh.
  3. Nox must still be an admin there.
  4. The context becomes `{chat_id: channel, requester_user_id: admin, origin_chat_id: dm, space_owner: channel}`.
     Tools read `origin_chat_id` only through one helper, `src/channels/spaces.py:origin(context)`.
  5. Every refusal names the reason. Each space call is logged in `channel_actions` as `space/<tool>`, with the
     actor and a short arguments preview.
- `channel_id` is removed from the arguments before validation, so the tool models stay as they are.

### S2. Jobs remember who asked and where to report back
- New nullable columns `notify_chat_id` and `origin_trigger_id` on `image_jobs` and `doc_jobs`, and
  `notify_chat_id` on `sandbox_runs`. They are filled only when `origin_chat_id` is set.
- Completion, questions and failures go to `notify_chat_id` when it's set, otherwise to `chat_id` as today. The
  turn runs in the DM, and the result text says the outputs are in channel X's space.
- Requester and trigger come from the **DM** turn (`origin_chat_id` + trace) when a space is in use.
  `reply_to_message_id` refers to the DM.
- Studio chat actions go to the notify chat.
- `file_bundle send` sends to the origin chat. To post in the channel, use S5's draft.
- Revisions (`document_job revise`) find the parent in the channel space. They inherit `notify_chat_id` from the
  revising call, not from the parent.

### S3. Sending a channel-space file in the DM reply
- When a handle in a DM reply tag isn't found in the DM, the dispatcher also looks in the spaces this turn
  **used**, recorded in the turn trace by S1, or in the `notify_chat_id` job's space for task-result turns.
  - It never looks in an arbitrary channel the admin manages. Handles are UUID-based, so lookups can't collide.
- The file is uploaded to the DM from the channel's store, without copying it into DM storage.

### S4. File transfer: a new tool, `transfer_files` (DM only)
- Parameters:
  - `refs`, up to `channels.transfer.max_files`. Accepted kinds:
    - message ids of attachments in the source chat;
    - IMG-/VID-/DOC-/FILE-/BUNDLE- handles;
    - sandbox paths such as `/data/out/report.pdf`.
  - `from`: `"dm"` or a channel_id.
  - `to`: `"dm"` or a channel_id.
  - `into`: `"workspace"` (default) or `"sandbox"`, which puts the files in `/data/inbox/` of the destination VM.
- Same authorization as S1, applied to every channel involved. The DM involved is always the requester's own.
- Copying:
  - Workspace to workspace goes through the stores' `save_path` / `save_file` / `save_bytes`. Motion, kind and the
    deck companion PDF are kept, and the source archive too when there is one.
  - The destination's storage caps apply, and each item gets a **new** handle.
  - A sandbox path is exported from the source VM with the export checks (extensions, byte caps); an export is how
    a file leaves a sandbox.
  - Into a sandbox goes through the existing inputs path, with a no-op run and `max_input_bytes`.
- Caps go in config.yaml, `channels.transfer`: `max_files: 10` and `max_bytes: 50 MiB` per call.
- The result maps each source to its destination handle or path, or gives a reason it was skipped.
- Logged as `transfer/done|partial|failed` with the totals.
- Studio ↔ sandbox inside one space already works (sandbox exports → FILE-; `studio_sources`; FILE- as studio
  inputs). With S1, the same works in the channel's space.

### S5. (Q2) Media drafts: posting files in the channel
- `channel draft` gets `files` (up to 10 handles in the channel space; a DM handle is copied there first, as S4).
  The text becomes the caption, limited to 1024 characters when there are files.
- The preview in the DM shows the media (an album for several files) and the buttons. *Post now* sends the same
  media to the channel, and the cap counts 1 post.
- `edit` stays text or caption only. Replacing media is out of scope.

### S6. Quotas: who asked pays
- **From an admin's DM** (S1 space calls, S4 transfers, S5 media drafts): every quota with a user dimension counts
  against **the admin**, as it would for work in their own DM. That covers:
  - studio per-requester limits (requester = the admin, as S2 already sets);
  - the LLM turn quota (the DM conversation);
  - the admin's exemptions (exempt or configured admins stay exempt).
- **Inside the channel** (channel turns: replies, `/nox`, task results): the requester is **the channel**. Studio
  per-requester limits are counted on the channel id with the **same limits as one user** from config.yaml, so no
  new keys. That closes the gap where channel turns had no requester limit at all. Exemptions never apply to the
  channel key.
- **Space capacity stays with the space**, since it's the channel's storage and VM, whoever fills it:
  - workspace storage cap;
  - VM disk;
  - the Go service's per-VM daily CPU;
  - per-chat studio concurrency and starts per hour.
  These are capacity guards, not personal allowances. To make them per admin, they would need a requester
  dimension in the Go service (not planned).
- Channel turns started by studio or sandbox results go through the same daily post cap as any channel post.

### S7. Inside the channel
- Sandbox and studio tools are already offered in channel turns (sandbox `chats: all`).
- Changes:
  - A new `channels.sandbox` (true) and `channels.studios` (true) let the owner allow or block each one per
    channel. They are new per-channel columns, shown as owner toggles in the panel, the tool and Studio.
  - With a toggle off, the channel's space can't be used from DMs either.
  - A job's completion in a channel turn posts the result as a channel post (final-only bubbles, counted in the
    cap). A job started from a DM reports back to the DM (S2).

### S8. Prompt
- A DM whose owner manages channels gets one context line, through the same `[CHANNEL]` diff mechanism:
  "You can work in <channel>'s space: pass channel_id=… to sandbox/studio/workspace tools; `transfer_files` moves
  files between this chat and it."
- The line is built only when the requester manages at least one bound channel, from a cached `managed_channels`.
- The channel's own context block gets one sentence about its space.

### S9. Studio and monitoring
- New `channels_space` RPC (probe pass-through), shown as a **Space** sub-tab in Debug → Channels:
  - sandbox status (VM state, disk, CPU used today);
  - workspace usage against the cap;
  - active and recent studio jobs and sandbox runs;
  - the channel's studio quota windows;
  - transfers and space calls, taken from the action log.
- Owner toggles for sandbox and studios.

## Order and ownership
1. S1 + S2 + S3, the core and its fragile parts. Ownership: me; tests: me.
2. S4 transfers. Ownership: codex sol, against my contract and tests.
3. S6 quotas + S7 toggles + S8 prompt. Ownership: me.
4. S5 media drafts, if Q2 is yes. Ownership: me.
5. S9: proto + probe by codex sol; C# tab by agy; VM tests by me.
6. Full suite locally and on tp1, deploy, and extend live-test.md with the space and transfer sections below.

## Tests (mine)
- Registry:
  - `channel_id` is offered only in private chats;
  - refused for a non-manager, an admin without *Post messages*, a channel without Nox, or a toggle that is off;
  - the context is swapped, and model-supplied `chat_id` / `origin_chat_id` are ignored.
- Jobs:
  - an image or doc job started in a channel space from a DM: `notify_task_result` is called with the DM;
  - the requester is the admin and the trigger is the DM message;
  - nothing reaches the channel's coordinator.
- Sandbox background job in a channel space: the notification goes to the DM, and exports are saved in the
  channel's workspace.
- `file_bundle send` in a channel space sends to the DM.
- Reply tags:
  - a DM reply with a channel-space IMG- that this turn used is sent;
  - a channel handle the turn didn't touch isn't sent.
- Transfers:
  - every kind and both directions, from message ids, handles and sandbox paths;
  - into a sandbox;
  - caps, storage full, and partial results;
  - unauthorized `from`/`to`.
- Quotas:
  - a DM-started channel-space job counts against the admin, not the channel;
  - an in-channel job counts against the channel key with the per-user limits;
  - exempt admins aren't exempt for the channel key.
- Regression:
  - DM and group tool calls without `channel_id` are unchanged;
  - guest turns don't get space tools.

## Live test additions (to add to live-test.md once built)
- From E's DM:
  - "make an image for <channel>" → the job runs in the channel's space; the result arrives in **the DM**, and
    nothing is posted in the channel;
  - Studio shows the job under the channel.
- From E's DM:
  - "copy this PDF to <channel>'s sandbox and make a chart from it";
  - transfer the chart back to the DM;
  - transfer a file from E's own sandbox into the channel's sandbox.
- E makes an image for the channel from the DM: **E's** studio count goes up, and the channel's doesn't.
- In the channel, `/nox` makes an image: **the channel's** count goes up. At one user's limit, the next in-channel
  image is refused, while E can still make one from the DM.
- In the channel: "Nox, make an image of a cat in a hat" → it posts the image there, and it counts once in the cap.
- With sandbox or studios toggled off: refused both in the channel and from the DM.
- V (no post right) and S try `channel_id` and are refused.

## Decisions (user, 2026-12-03)
- **LLM turn quota:** DM turns stay charged to the DM and admin.
- **Media drafts (S5):** included in this round.
- **Studio and other quotas:** everything asked for from the DM counts against the **admin**. Anything inside the
  channel counts against **the channel**, with the same limits as one user (config defaults). This replaces the
  first draft's "the channel pays for DM work".
