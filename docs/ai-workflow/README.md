# AI workflow

How this project was built with Claude Code: the prompts, plans, feedback and corrections.

| Path | Contents |
|---|---|
| [00-initial-design-discussion.md](00-initial-design-discussion.md) | Architecture discussion in Claude Chat, before any code. Verbatim export; the chat's tool calls appear only as placeholders. |
| [01-design-status.md](01-design-status.md) | Decisions agreed in Claude Code after that discussion, including the ones changed along the way. |
| `phases/phase-N.md` | Per phase: the approved plan, the user's feedback, corrections to Claude, and the verified results. |

## Process per phase
Plan → user approval → implement → build and tests → end-to-end check → report → user review → commit (only with approval) → notes saved here.

## What is recorded
- Full session exports are not kept. The curated phase notes are the record: plans, the user's feedback, corrections and test results.
- Raw Claude Code transcripts (JSONL under `~/.claude/projects/`) are not committed: they are unencrypted and may contain anything a tool read.
