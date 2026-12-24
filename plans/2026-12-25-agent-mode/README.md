# Agent mode: Nox switches between the chat and its VM (2026-12-25)

One Nox per chat, two contexts. In the **chat** it answers and runs single commands (`sandbox_run`). For interactive work in the VM it calls
`agent_mode(task)` and *switches*: the same turn goes on inside OpenCode **in the chat's VM**, with files and shell as native tools and every chat
tool over MCP. Long unattended work stays with the Studio.

## Why
Turns of one chat are already serial (tp1, 21 days: 24,537 model calls, none overlapping in a chat). What overlapped was work in the VM: background
commands, Studio jobs and follow-up turns that started without knowing what the last one was doing (max 10 steps, then a fresh turn).

## How it works
```
 chat turn (host, NoxChat)                          the chat's VM (Firecracker, no network)
 dispatch_agent_turn ─ agent_mode(task) ──────────► noxagent.py ─ opencode serve
   AgentSession  ◄──── /control, /events ─────────────┤   bash read edit write glob grep todowrite
   LLM proxy     ◄──── /llm/v1/chat/completions ──────┤   (guest 127.0.0.1 → vsock 54 → nox-sandbox → /run/noxchat/agent.sock)
   chat tools    ◄──── /mcp (nox_*) ──────────────────┘
```
- **Same Nox**: the LLM proxy puts the chat turn's own messages (persona, history, the `agent_mode` call) before OpenCode's conversation on every call. The
  persona, the API key and the chat history never enter the VM.
- **Interrupts**: while a session runs, whatever would start a turn (messages, task results, crons) goes to it as an OpenCode message. OpenCode shows it to
  the model after the running tool call (proved on 1.19.0 in a VM); one sent during the last answer keeps the session going. Nox decides: answer and go on, or
  change course. Quotas are charged as for a normal turn.
- **Back to the chat**: when Nox ends its OpenCode turn, its last text is the brief. It becomes the tool result and a timestamped `[CHAT EVENT …]` line in the
  history. No other turn of the chat runs meanwhile.
- **Trust**: anything in the VM can reach the proxy, so the host runs a chat tool only if the model really made that call in this session (name + arguments,
  once), and only while a session is open. The daemon stamps the chat id; the guest can't.
- **Limits** (`agent_mode:` in config.yaml): time, steps, sessions per chat/user (quota registry), VM CPU budget as for all VM work.
- **Resume**: OpenCode's session lives in `/data/.nox-agent`; `agent_mode(resume=true)` continues the last one. A NoxChat restart ends the session, and Nox
  is told so.
- Not in channels, guest chats or with `history-mode: agy`.

## Progress
- 2026-12-25: built, tested, deployed to tp1 (NoxChat c4e9771, MADTOM 0492bc9, image 2026.12.25-2).
  - NoxChat: `src/vmagent/` (session, socket server, tool, store), interrupts through the scheduler, prompt + guide, quotas `agent.day` / `agent.sessions_per_hour`,
    Active Jobs rows with the chat's VM budget, docs (`docs/agent-mode.md`).
  - VM image: OpenCode 1.19.0 (pinned by hash), `noxagent.py`, ripgrep. nox-sandbox: vsock port 54 → NoxChat's socket.
  - Tests: `test_agent_mode.py` (whole chat with a fake VM), `test_agent_vm.py` (real VM and OpenCode, scripted model). OpenCode's own summarising of long
    sessions checked in the VM.
  - MADTOM Studio: action-tool transcripts, API windows, channel drafts, agent-mode badge/task/new messages/events, `VM · tool` traces.
  - tp1 cleanup after the Studio merge done (old agy state, bubblewrap).
- Live check on tp1 through the new daemon with the real model: message mid-task seen after the running tool call and followed, brief and chat event written,
  `resume` remembered the work. Not yet seen: a session started by a user in Telegram. The model provider takes 3-60 s per call, so sessions feel as slow as that.

### Deploy
1. New `nox-sandbox` binary, `noxchat_socket_path: /run/noxchat/agent.sock` in `/etc/nox-sandbox/host.yaml`.
2. `RuntimeDirectory=noxchat`, `RuntimeDirectoryMode=0750` in noxchat's unit.
3. `sudo install` `services/nox-sandbox-image/{build.sh,noxagent.py}` to `/opt/nox-sandbox/image/`, rebuild, restart hibernated chat VMs.
4. Pull NoxChat, restart it, run `test_agent_vm.py` on the new image, one live session in a test chat.
