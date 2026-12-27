# SlideForge on OpenCode

SlideForge went offline on 2026-12-21: its studio ran on `agy`, whose account is now inactive, so every job ended with `no_output`. It now runs the way Nox's Studio does ([2026-12-24-doc-studio-opencode](../2026-12-24-doc-studio-opencode/README.md)).

- **Model:** the same OpenAI-compatible API as Nox (`llm.*` in `SlideForge/config.yaml`, `LLM_API_KEY` in `.env`), so both bots share one rate limit.
- **Bridge:** one isolated `opencode acp` process on the host for all sessions (`bridge/opencode_pool.py`). OpenCode's own tools are denied; documents are still built only in the user's VM.
- **Tool server:** one process per session, bound to its job by `SF_JOB_ID` and `job-<id>.sid`. New `read_file` tool, because the agent has no other file access.
- **AI images are gone:** agy was the only generator. The wizard no longer asks about them; the studio draws in code (SVG).
- **Transcripts:** written by the bridge (`sessions/<sid>.jsonl`); agy used to.
- **MADTOM:** the overview badge "Agy" is now "Studio" (metric `studio_ok`: the bridge is up and its LLM API is configured).
- Sessions from before the change cannot be continued (`expired`). Revising an old document works: a revision is a new job that starts from the file.
