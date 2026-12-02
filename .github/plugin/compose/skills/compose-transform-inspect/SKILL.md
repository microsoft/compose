---
name: compose-transform-inspect
description: Inspect transform state, readiness, targets, evidence, evidence assessments, findings, and target groups without mutating state.
---

# Inspect Transform State

Use this skill for saved status, readiness, target groups, and evidence. Use review for change-set
assessment, explain for focused causes, the dashboard for live progress, and trace for chronology.
Execution requires `compose-transform-run`.

## Workspace anchoring

Reuse the workspace and transform ID. Add `--workspace <workspace-root>` when cwd differs, is
uncertain, or commands run in subprocesses/background tasks. Never use a database or JSON file
as the workspace.

## Workflow

1. Use `compose-install` if no verified executable is established or setup changed.
   Its resolved path is the `compose` executable in all examples below; do not assume PATH.
   Setup only resolves an existing executable; it does not install or update the CLI.
   Run `compose transform list --json` only if the transform is unknown.

2. **Start with lifecycle only.** Run the default inspection and read lifecycle, readiness, cumulative target state,
   latest queue state, and `nextActions`.

   ```bash
   compose transform inspect <id-or-name> --json
   ```

   Stop here when this answers the user's status/readiness question.

3. **Choose the smallest evidence read that answers the question.**

   | User question | Inspection |
   | --- | --- |
   | Is the complete persisted evidence assessment sufficient? | `--section all` |
   | What files changed? | `--section changes` |
   | What happened to one/all patterns? | `--section patterns`, optionally `--pattern <id>` |
   | Did one/all validations pass? | `--section validations`, optionally `--validation <id>` |
   | What is one target's state? | `--target <id>` with no section |
   | What is one target's complete evidence assessment? | `--target <id> --section all` |

   Add `--target <id>` to a focused evidence read when the question is target-specific. Do not request `all` when a
   pattern, validation, changes, or lifecycle read is sufficient.

4. **Resolve target groups only when grouping is part of the question.**
   - Run `compose transform inspect <id-or-name> --target-groups --json`.
   - Copy the returned `targetSelector` exactly.
   - Inspect that selector with the smallest relevant section:

   ```bash
   compose transform inspect <id-or-name> --targets <targetSelector> --section <all|patterns|validations|changes> --json
   ```

   If `evidenceClustersTruncated` is true and the full breakdown is needed, rerun with
   `--evidence-clusters all`. Otherwise qualify the result as partial; do not claim complete coverage.

5. Stop when the evidence answers the question; do not collect every section defensively.

## Operating rules

- Inspect is read-only: no evidence recomputation, validations, agents, queue claims, or source edits.
- Always use `--json`; do not parse human-readable output.
- Treat `targetState` as cumulative transform progress across runs and queue executions.
- Treat `queueState` as the current or latest queue execution only; do not infer transform-wide completion from a
  small latest queue.
- Preserve returned group `targetSelector` values; do not reconstruct them or use raw group IDs.
- Treat direct evidence that introduced code matches a forbidden pattern as a violation. Semantic-only forbidden
  entries are review guidance unless backed by direct matching evidence.
- Treat missing or unverified evidence as an evidence gap, not as a finding that the source is wrong.
- Follow `nextActions` from JSON responses when selecting the next valid command.

## Response style

Lead with the authoritative state and relevant counts/IDs only. Separate source violations from
missing or unverified evidence. Use explain for focused diagnosis rather than direct database reads.
