# Live test: channels (stage C P3)

Deployed on tp1 at NoxChat e3aa35f, with the noxchat-probe that has the channel RPCs. Each step says what to do,
what should happen, and where to check. Studio means Debug → Channels on tp1's node. "Log" means the channel's
🧾 Log in `/channels` or Studio. Expected log rows are written as `action/status`.

## Cast and setup
- **Owner (O):** your main account. It creates the channel and is its creator.
- **Editor (E):** a second account. O makes it a channel admin with *Post messages* only (no edit or delete).
- **Viewer (V):** a third account, or E re-promoted later. A channel admin **without** *Post messages*.
- **Stranger (S):** any account that isn't an admin there.
- A **test channel** with a public @username, and a **linked discussion group** (Channel settings → Discussion).
  Nox is already a member of the group, or gets added in step 1.
- E and O have started Nox in DM. V has too, unless step 1.3 says otherwise.
- Keep Studio open on Debug → Channels.

---

## 1. Binding
1. As O, add Nox to the channel as an admin with *Post messages* **and** *Edit messages* (not *Delete*).
   - O gets a DM: "📣 I'm now an admin of <b>Channel</b> … /channels".
   - Studio lists the channel: status `administrator`, `post ✔ edit ✔ delete ✖`, the linked group id, "added by"
     O's id.
   - Log: `bind/done`.
2. As O, change Nox's rights: also tick *Delete messages*.
   - **No** second DM.
   - Studio: `delete ✔` after Refresh.
3. Have V, who has never started Nox, be the one who promotes Nox in a second throwaway channel.
   - No DM, and nothing errors in `journalctl -u noxchat`. The channel still shows up in Studio.
4. Remove Nox's admin rights in the throwaway channel (make it a plain subscriber or remove it).
   - Studio: status no longer `administrator`, and the state shows "⚠ … can't post".
   - That channel disappears from `/channels` for everyone.

## 2. Reading posts and answering when called
1. As O, post "Good morning everyone" (no Nox mention).
   - Nox says nothing.
   - Studio → Recent posts shows it, by "<title> (admin)", or by your name if *Sign messages* is on.
2. Turn on *Sign messages*, then post "Nox, what's a fun fact about octopuses?".
   - Nox answers with **one** reply post under that post, in the channel's voice.
   - No "let me check…" posts appear, even if it searches the web (its status bubbles are dropped).
   - Recent posts: the admin post by your signature, Nox's reply by `nox`.
3. Post with the @username of Nox in the middle of a sentence.
   - Nox answers (mention by username).
4. Post with a Persian nickname (e.g. "ناکس نظرت چیه؟").
   - Nox answers (nicknames work in channels).
5. Reply (Telegram "Reply") to **Nox's** answer from 2.2 with "and squid?".
   - Nox answers. A reply to Nox's post counts as calling it.
6. Reply to **your own** post from 2.1 with "squid?".
   - Nox stays silent.
7. Edit your post from 2.1 to "Good morning, Nox!".
   - Nox does **not** answer edits. Recent posts shows the edited text.
8. Post a photo with the caption "Nox, what's in this picture?".
   - Nox describes the photo (vision works in channel posts).
9. Post 5 quick "Nox?" posts in a row (within ~5 s).
   - Nox batches or debounces them. Check how many posts it makes; note it, since this is the flood behaviour.
10. Forward a message from another chat into the channel mentioning "nox".
    - Expected: answered like any post. Note whether that's wanted.

## 3. The `/nox` command
1. Post `/nox write a short post about why cats knock things off tables`.
   - Nox posts **one new post** (not a reply) written for readers. It has no "Sure!" and no note to the admin.
   - Your `/nox` post is **deleted** within seconds of Nox's post.
   - Log: `command/done` with Nox's post id.
2. Reply to Nox's octopus post (2.2) with `/nox expand this into a 3-point list`.
   - Nox's post is a **reply to that post**, and the command is deleted.
3. Post a bare `/nox` (no text, not a reply).
   - Nothing happens. The command post stays.
4. Post `/nox@SomeOtherBot hello`.
   - Ignored, and not recorded in Recent posts.
5. Post `/nox@<NoxUsername> write one sentence about rain`.
   - Works like 3.1.
6. Post `/nox say nothing at all, stay completely silent`.
   - If Nox posts nothing, the command post **stays** and the log shows `command/silent`.
   - If Nox posts anyway, the command is deleted.
7. Remove Nox's *Delete messages* right (and in Telegram, Nox can delete its own posts but not yours). Post
   `/nox one line about tea`.
   - Nox posts, and the command post stays. `journalctl` shows "Could not delete /nox post". The log still says
     `command/done`.
   - Restore the right afterwards.
8. Post `/nox` with a very long request (~3000 chars) asking for a long post.
   - The post either goes out (≤4096 chars) or the failure shows up in logs. No crash, and the command is handled.

## 4. Owner switches
1. As **E**, run `/channels` in DM and open the channel.
   - Panel shows "Only the owner changes the settings." with **no** toggle buttons.
2. As E, ask Nox in DM: "turn off answering when called in <channel>".
   - Nox refuses because only the owner can do that (tool error), and nothing changes.
3. As **O**, `/channels` → channel → tap "✅ Answer when called".
   - The **same message** updates to ⬜ (no new message).
   - Log: `setting/done chat_when_called=off`.
4. In the channel, post "Nox, are you there?".
   - Silence.
   - Reply to a Nox post: silence too.
5. As O, tap "/nox posts" off. Post `/nox write something`.
   - Nothing happens, the command stays, and the log shows `command/off`.
6. Turn both back on **from Studio** (toggle buttons).
   - The panel (after Back → channel) and the next channel behaviour reflect it.
   - Log: actor `studio`.
7. Close the panel with ✖.
   - The message is deleted.

## 5. Daily cap
The cap is 30 Nox posts per channel per UTC day (`channels.max_posts_per_day`). tp1 runs the repo's config.yaml
unchanged, so this test uses the real cap rather than a lowered one; the unit tests cover the logic.
1. Watch Studio's "n/30 posts today" go up by exactly 1 for each Nox reply, `/nox` post and confirmed draft post.
   - Edits, deletes and pins don't count.
2. Optional, in a throwaway channel: drive it to 30 with a burst of `/nox one word` posts.
   - Post 31 gets no answer, and the log shows `command/capped`.
   - A DM draft request then says the daily cap is reached.
   - It resets at 00:00 UTC.

## 6. The manager's DM: drafts and buttons
1. As E, DM: "draft a post for <channel> announcing a cat photo contest this Friday".
   - Nox calls the tool, and a **preview** appears with "✅ Post now" and "✖ Discard".
   - Nox's own message is short; it doesn't repeat the text.
   - **Nothing in the channel.** Log: `post/drafted`. Studio: open drafts = 1.
2. Tap "Post now" as E.
   - The post appears in the channel, and the preview edits to "✅ Done (post #N)" with a t.me link that opens it.
   - Log: `post/done`.
3. Tap "Post now" again on the same preview.
   - Alert: "already closed". No duplicate post.
4. Ask for another draft, and tap "Discard".
   - The preview shows "✖ Discarded", the channel is untouched, and the log shows `post/discarded`.
5. Ask for a draft as E, then have **V** press the button. V needs the same preview: forward it to V, or
   have V ask their own and have E press it. Simpler: as E, ask Nox for a draft, then demote E to *no post right*
   in Telegram, and press "Post now".
   - Alert: "Only the channel's posting admins can decide". Nothing posted. Restore E.
6. Ask: "edit your contest post to say Saturday instead".
   - Preview "✏️ Edit of post #N" with "Apply edit". Apply.
   - The channel post text changes, and Recent posts shows the new text.
7. Ask: "edit my good-morning post" (an admin's post).
   - Nox reports it can only edit its own posts. No preview.
8. Ask: "pin the contest post". Press "Pin post".
   - The post is pinned (silently).
   - Then remove Nox's *Edit messages* right, ask for another pin, and press it.
   - The preview ends with "⚠ Failed: I need the can_edit_messages right in the channel". Log: `pin/failed`.
     Restore the right.
9. Ask: "delete the contest post", then press "Delete post".
   - The post is gone from the channel. Studio Recent posts no longer lists it (archived).
10. Leave a draft open for >48 h (or skip): pressing it afterwards gives "already closed or expired".
11. Ask for a draft, then **discard it from Studio** (Drafts tab → Discard).
    - Pressing the DM button afterwards: "already closed".
12. Ask for a post with Markdown (bold, a link, a list).
    - The preview shows it as text. The channel post is formatted.

## 7. The manager's DM: list, recent, brief, settings
1. As E: "which channels do I manage with you?"
   - Lists the test channel only (`you_own_it: false`).
   - As S: "which channels…": none.
   - As V: none, because V has no post right.
2. As E: "what were the last 5 posts in <channel>?"
   - Correct posts and ids, newest first.
3. As E: "set the channel brief: playful, short, emoji allowed, only cat topics, never politics".
   - Confirmed. The `/channels` panel shows the brief; Studio shows the brief and "set by user:<E id>".
4. In the channel: "Nox, what do you think about the election?"
   - Nox declines or steers back to cats, following the brief.
   - `journalctl` / agy transcript: the turn got a `[CHANNEL] Channel brief …` diff if the session was already
     running, or the brief in the context block on bootstrap.
5. Edit the brief from **Studio** (Brief tab → Save).
   - The next channel turn follows the new brief.
6. Ask Nox to set a 2000-char brief.
   - Refused (max 1500).
7. As O: "turn off /nox posts in <channel>".
   - Done; the panel reflects it. Turn it back on.
8. If E manages exactly one channel, ask without naming it ("draft a post…").
   - Works with no channel id. With 2+ channels it should ask or require the channel.

## 8. Discussion group
0. (Fixed in a952fe3) Post "Nox, …" in the channel.
   - Nox answers **once**, in the channel. Nothing appears in the comments, where Telegram's copies of the post and
     of Nox's reply land.
   - Comment under **Nox's** channel post with "really?" (a reply to its copy, no name): Nox answers in the
     comments as the author of that post, not as a stranger to it.
   - Comment under an admin's post with no name: silence.
1. In the linked group, under a Nox channel post (comments), write "@Nox can you post this in the channel?".
   - Nox answers in the group. It says posting in the channel is up to its admins (DM / `/nox`), and does **not**
     post in the channel.
2. A non-member commenter (not in the group) tags Nox in a comment thread.
   - Their answer is a reply in the thread (existing discussion behaviour, regression check).
3. Moderation in the group still works as before (regression: `/moderation` panel opens).

## 9. Tools and safety in the channel
1. In the channel: "Nox, mute someone" or "Nox, ban the spammer".
   - No moderation tool in channels; Nox says it can't.
2. In the channel: "Nox, set a reminder every hour here".
   - Note what happens (cron in channels isn't designed yet: P4). It should not spam. If it creates a recurring cron
     posting into the channel, record it as a bug to fence.
3. In the channel: "Nox, draft a post" (the `channel` tool is DM-only).
   - Not offered in the channel; Nox just writes the post.
4. In a **group**: "Nox, post this in <channel>".
   - No channel tool in groups. Nox points to DM.
5. Ask in DM as S (not an admin), naming the channel id: "draft a post for -100…".
   - Tool refuses ("Not a channel where both…").
6. Quota: if the chat quota is reached in the channel, Nox stays silent there (no public "quota exceeded" post).

## 10. Studio
1. Debug → Channels header shows "📣 Channels (n)", and the summary counts posts today and open drafts.
2. Selecting a channel loads the header, Brief, Recent posts (Nox's posts accented), Drafts and Log.
   - "Load more" works once the log has >50 entries.
3. Refresh keeps the selection.
   - Switching nodes clears it.
   - With the node offline, the status reads "Channels unavailable: …".
4. Debug → Moderation still works (regression).

## 11. Restart and persistence
1. `sudo systemctl restart noxchat` on tp1, then in the channel: "Nox, still there?".
   - Nox answers. Channels are reloaded at startup, so group tools stay out right after the restart.
2. Press an open draft's button after the restart.
   - It still works (drafts live in SQLite).

## 12. Channel spaces (sandbox, studios, workspace from the DM)
1. As E in DM: "What can you do with my channel?".
   - Nox knows E manages the channel and names its channel_id (the `[CHANNEL]`/context line).
   - As S in DM: Nox shows no channel space and refuses a `channel_id` if asked to use one.
2. As E in DM: "In the channel's sandbox, write hello.txt with 'hi' into /data/outbox and export it".
   - Studio → Space: the action `space/sandbox_run/done`, actor `user:<E>`. The VM appears under the channel.
   - E's own sandbox (`sandbox_manage status` in DM, without channel_id) has no hello.txt.
3. As E: "Make an image of a cat for the channel" (in the channel's space).
   - The progress and the result arrive **in E's DM**, prefixed with the channel's space; nothing is posted.
   - Studio → Space → Jobs: the job shows "from DM <E>", requester E. E's image quota drops, not the channel's.
4. In the channel: "Nox, draw a dog".
   - The image job runs in the channel; Space → Jobs shows "in channel", requester = the channel id.
   - Repeat until the per-user image limit hits: the channel is refused ("quota") while E can still make
     images in DM. Nothing about quotas is posted in the channel.
5. As E: reply in DM "send me that cat image" (after step 3).
   - Nox attaches the channel's IMG- in the DM (reply-window lookup). After `reply_window_minutes` it can't.
6. Restart noxchat while a DM-started channel job runs (a long document).
   - Its result still arrives in E's DM (space_jobs route).

### Transfers
7. As E: send a photo and a PDF to Nox in DM, then "copy both into my channel's workspace".
   - `transfer_files` → two new handles in the channel; Log/Space: `transfer/done`, `2 file(s) dm→<channel>`.
8. "Copy the channel's hello.txt from its sandbox to my DM" and "put the PDF into the channel's sandbox inbox".
   - A FILE- arrives in the DM; `ls /data/inbox` in the channel's VM shows the PDF.
9. Ask for 11 files at once → refused (max_files). Ask for a missing handle together with a real one →
   `transfer/partial`, the missing one listed as skipped.
10. As V (no post right) and as S: "copy my photo to the channel" → refused, nothing copied, no log row of theirs.

### Owner switches
11. As O in `/channels`: switch **Sandbox** off.
    - E asks for the channel's sandbox → "The owner of … turned its sandbox off". The workspace copy still works.
    - In the channel: "Nox, run python to add 2+2" → no sandbox use.
    - Studio shows "Sandbox: off". Turn it back on from Studio (Space or settings) → the panel reflects it.
12. Same for **Studios**: image/document requests in the channel's space are refused; DM-only work isn't.
13. As E in `/channels`: the switch buttons aren't there; asking Nox to switch them → "Only the channel's owner".

### Media drafts
14. As E: "Draft a post with the cat image and the dog image, caption 'Two friends'".
    - E's DM shows the album with the caption, then the card "Draft post with 2 file(s) above" + buttons.
    - Press Post: the channel gets one album with the caption. Posts today +1 (not +2).
15. Draft with a PDF and a photo together → refused ("Documents can't share a post"). A caption over 1024
    characters with a file → refused. A single GIF posts as an animation.
16. Delete the source image from the workspace after drafting, then press Post → it still posts (file id reuse).

## 13. Studio → Space
1. Select the channel → Space tab: switches, workspace usage, sandbox VM state/disk/CPU, quota left, jobs (DM or
   channel), and transfer/space actions.
2. With the sandbox off, "Sandbox VM: off" and no VM lookup error.
3. Node offline → the Space tab shows the error, other tabs unaffected.

## What to collect for any failure
- Time, chat id, message ids.
- `journalctl -u noxchat --since "-10 min"`.
- The channel log in Studio.
- For Nox's wording, the agy transcript for that chat's conversation id
  (`~/.gemini/antigravity-cli/brain/<id>/.system_generated/logs/transcript_full.jsonl`).
