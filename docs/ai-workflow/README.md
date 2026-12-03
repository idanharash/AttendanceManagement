# AI workflow

How this project was built with Claude Code: the user's prompts, the plans, the user's feedback and the corrections to Claude. The current design is in [DECISIONS.md](../../DECISIONS.md); these notes are the history of how it was reached.

| Phase | Contents |
|---|---|
| [Phase 0](phases/phase-0.md) | Design discussion before any code (the user's original prompts verbatim, Claude's review, the agreed design and which decisions changed later), then the repository foundation |
| [Phase 1](phases/phase-1.md) | Domain model, database schema and tenant isolation |
| [Phase 2](phases/phase-2.md) | Authentication, tenant context and employee management |
| [Phase 3](phases/phase-3.md) | External time providers with fallback |
| [Phase 4](phases/phase-4.md) | Clock in/out, idempotency, my shifts and the company report |
| [Phase 5](phases/phase-5.md) | React UI |
| [Phase 6](phases/phase-6.md) | Logs, metrics, health checks, rate limiting, CI and load test |
| [Phase 7](phases/phase-7.md) | Final verification, the user's manual code review (three defects fixed) and delivery |
| [Phase 8](phases/phase-8.md) | Refactoring after the delivery review, item by item (8.1: date-range edge-case validation; 8.2: request IDs in `ShiftRequests`; 8.3: administrator shift corrections; 8.4: Docker-only reviewer demo; 8.5: no overlapping corrections, UI styling; 8.6: scaling limitations; 8.7: future enhancements; both documentation only; 8.8: final verification) |

Each phase file has the same parts: the approved plan, the user's feedback (before approval and at the review), corrections to Claude with what caught them, and the verified results.

## Process per phase
Plan → user approval → implement → build and tests → break-the-code checks → end-to-end check → report → user review → commit (only with approval; one commit per phase, small commits per item in Phase 8) → notes saved here.

## What is recorded
- The curated phase notes are the record. Full session exports are not kept.
- Raw Claude Code transcripts (JSONL under `~/.claude/projects/`) are not committed: they are unencrypted and may contain anything a tool read.
