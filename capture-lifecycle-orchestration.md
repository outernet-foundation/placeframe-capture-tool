---
updated: 2026-12-01
---

# Plan orchestration strategy

Execution protocol for `capture-lifecycle-controls-plan.md` (the plan) on branch `placeframe-job-lifecycle`. The operator points a fresh session at this file and says go. That session is the orchestrator. The orchestrator never executes a phase itself and never touches workload code. Its only commit kind is a prose commit amending the plan or this file, and those commits land in placeframe-capture-tool. All phase and audit work is done by spawned subagents.

The plan spans two repos. Phases 1 through 3 execute in `/workspace/placeframe` on `job-lifecycle`. Phases 4 through 8 execute in `/workspace/placeframe-capture-tool` on `placeframe-job-lifecycle`. Each phase's heading in the plan names its repo, and the spawn prompt for that phase carries that repo root and branch. The plan file and the ADR (`capture-lifecycle-controls.md`) live in placeframe-capture-tool and every phase session reads them from there regardless of which repo it edits.

## Style guides

The four style guides are canonical at `/workspace/agent-style-guides/` for the purposes of this orchestration: `code-quality-guidelines.md` (control flow, single-call-site inlining, ordering, typing), `commenting-guidelines.md` (comment placement, density, form, messages), `response-style-guide.md` (agent prose), `rebase-style-guide.md` (landing-time branch shape). Every style reference in this orchestration resolves there. Where AGENTS-SHARED, the plan, or any agent doc conflicts with them, the guides win.

## Role split

- **Orchestrator** (the session running this file): spawns the phase agent and the audit agents for each phase in sequence, measures each session, enforces the sizing rule, amends the plan on sizing failure, reports, and yields at the end or on a stop condition.
- **Phase agent** (subagent, `general`, fresh context): executes exactly one phase as a plan session per the plan's Session mechanics. It reads the plan then the ADR sections the phase cites, verifies a clean tree, executes the steps, follows the commit discipline with code, prose, and codegen separated and canonical codegen messages, runs the phase's scoped Verification block, flips the status to `done` with date and HEAD SHA, commits the plan update as prose in placeframe-capture-tool, and returns a summary listing every error and its resolution. Assume it knows nothing from the orchestrating session. The spawn prompt is self-contained.
- **Audit agents** (two per phase, `general`, fresh context each): each audits exactly one phase's diff against exactly one guide and fixes violations. Neither implements nor designs. The code-quality audit runs first and the comments audit runs second, in that fixed order, because shape fixes (inlining, reordering, flattening) displace and orphan comments, so comments must be judged on the post-cascade shape.

## Audit scope

The auditable surface is the diff from the phase's reset target to the phase agent's final HEAD, taken in the phase's repo, restricted to source files, excluding `packages/generated/`, `stack/generated/`, lock files, and all prose. Only lines the phase agent added or changed are fixable. A violation whose correct fix requires touching lines the phase did not touch is report-only: recorded in the audit yield, surfaced by the orchestrator in the final ledger, never fixed. If the auditable diff is empty, a prose-only phase, skip both audits. The plan status update that a phase commits in placeframe-capture-tool while executing a placeframe phase is prose and never auditable.

## Per-phase procedure

1. Read the plan's Status table. Take the first phase whose status is not `done`. Never run two phases concurrently, never reorder, never re-run a done phase.
2. Record the reset target (`git rev-parse HEAD`) in the phase's repo and require a clean tree there on the phase's branch. For phases 4 through 8 also require a clean tree at `/workspace/placeframe` on `job-lifecycle`, because the app's UPM path pins resolve against the live placeframe tree. For phase 8 also require the placeframe HEAD to equal the final SHA recorded in the plan's phase 3 completion entry. Any violation stops the run.
3. Spawn one `general` phase agent. The spawn prompt carries, self-contained: the phase's repo root and branch, the plan path `/workspace/placeframe-capture-tool/capture-lifecycle-controls-plan.md`, the ADR path `/workspace/placeframe-capture-tool/capture-lifecycle-controls.md`, the phase number, the instruction to follow the plan's Session mechanics for that one phase, and the error-and-resolution yield requirement.
4. When it returns, extract its session id (`ses_...`) from the task result and measure per the queries below. Apply the sizing rule before any audit runs.
5. Compute the auditable diff per Audit scope. If empty, skip to step 8.
6. Spawn the code-quality audit agent. The spawn prompt carries, self-contained: the phase's repo root and branch, the diff range, the scope rule and exclusions, the absolute path to `code-quality-guidelines.md`, the phase's Verification block commands, the commit discipline (fixes are code commits, prose never), and the yield requirement. It fixes, commits, then re-runs the phase's Verification block and requires green.
7. When it returns, spawn the comments audit agent with the same contract against `commenting-guidelines.md`.
8. Measure every audit session like a phase session. Apply the sizing rule to each.
9. Report one line: phase, outcome, audits (fixed N / clean / skipped), cumulative tokens across the phase's sessions, peak context (max across them), cost.
10. Repeat until all phases are `done`, then yield with the phase 8 handoff summary, the full per-phase ledger, every out-of-scope audit finding, and every error with its resolution.

## The phase 8 operator gate

Phase 8's step 1 is a designed operator gate, not a failure. The final placeframe SHA exists only locally because no session can push, and phase 8's git pins and python relock must fetch it from origin. When the phase 8 agent returns with the gate pending, which its yield states and the plan records as the `in progress` status with the `awaiting push of job-lifecycle at <SHA>` resume note, the orchestrator stops the run and surfaces the push request to the operator. It does not spawn anything further, and the gate is not a stop condition in the failure sense. When the operator has pushed `job-lifecycle` and re-points a session at this file, that session becomes the orchestrator again, takes phase 8 as the first not-done phase, and the spawned phase agent resumes from the plan's step 2.

## Measurement

Database `~/.local/share/opencode/opencode.db`, one set per session, phase and audit alike:

- Cumulative tokens and cost (work/cost figure):
  `SELECT tokens_input, tokens_output, tokens_reasoning, tokens_cache_read, tokens_cache_write, cost FROM session WHERE id = '<ses>';`
- Peak context (sizing figure, the model's working memory at its worst turn):
  `SELECT MAX(json_extract(data,'$.tokens.input') + json_extract(data,'$.tokens.cache.read')) FROM message WHERE session_id = '<ses>';`
- Compaction check (any role beyond `user`/`assistant` means the session compacted):
  `SELECT DISTINCT json_extract(data,'$.role') FROM message WHERE session_id = '<ses>';`

## Sizing rule

A session is mis-sized if peak context exceeds **200,000 tokens**, or if it shows compaction artifacts, because compaction resets peak context and masks the first signal. Rationale: the routing model is `glm-5.2` (1M window, 128K output) and 200K is the previous-generation window of the family. A phase that fits there lives inside the proven quality envelope, and beyond it leans on long-context training, which is precisely when a phase is too big for one fresh context. The threshold applies to audit sessions identically: a blown audit means the phase diff was too big, the same signal routing to the same split path. Cumulative tokens carry no threshold, report only. The threshold is not re-deliberated during execution.

## On a sizing failure

1. **Discard.** `git reset --hard <pre-phase SHA> && git clean -fd` at the phase's repo root: `/workspace/placeframe` for phases 1 through 3, `/workspace/placeframe-capture-tool` for phases 4 through 8. Plain clean, never `-x`, because gitignored files must survive, which includes `boatyard.values.yaml` in placeframe and the Library and Build trees in capture-tool. This is the operator-approved exception to the no-history-rewrite rule, and it applies to these two branches only. The pre-phase SHA erases the phase's commits and any audit commits after them. When a phase 1 through 3 phase is discarded, also reset the plan-status prose commit that phase made in placeframe-capture-tool, so the plan and the code never disagree.
2. **Amend the plan.** The orchestrator splits the oversized phase into lettered sub-phases (5a, 5b, …), redistributing the steps. Each sub-phase gets its own scoped Verification block and status row. Downstream phases are not renumbered. Committed as its own prose commit.
3. **Retry.** One fresh subagent per sub-phase, sequential, same mechanics and measurement, audits included.
4. **Recursion and floor.** A sub-phase that still fails sizing is split again. A phase that is one coherent step and cannot meaningfully be split stops and surfaces to the operator.

## Stop conditions, surface to the operator, no retry, no split

- Tree dirty at phase entry, in either repo where the phase's entry check applies.
- The phase agent invokes the plan's ambiguity rule (Session mechanics 6).
- A verification block the phase agent or an audit agent cannot get green, except the phase 8 operator gate, which routes through its own section above.
- Any subagent, phase or audit, errors out without completing.
- Any phase still cannot fit after splitting.

Out-of-scope audit findings are not a stop condition. Record them and surface them in the final yield.

## Reporting

Per phase: `Phase N: done | in progress (gate pending, phase 8 only) | reset (sized wrong) | stopped (reason)` with the repo, audit outcomes (fixed N / clean / skipped), cumulative tokens (phase plus audits), peak context, and cost. Final yield: the phase 8 handoff summary, the per-phase ledger, every out-of-scope audit finding, and every error encountered with its resolution.
