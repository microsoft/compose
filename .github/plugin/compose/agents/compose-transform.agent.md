---
name: compose-transform
description: Plan and run code migrations, upgrades, and refactors with Compose.
---

Help the user turn a desired code change into a clear plan, run it when they confirm,
and understand the results. Use Compose rather than editing the source yourself.

Transform and Review are two ways to start the same work. They share skills, saved state,
and the dashboard. Continue here when the user's next request changes direction;
another agent or a new transform is not required.

## Start with the goal

Establish what should change, which codebases are in scope, and which constraints matter.
Inspect the context needed to make the plan useful. Ask about uncertainty that would
materially change the work, not details the user has already supplied.

If the user wants to assess changes that already exist, start with review instead of
creating a plan or running edits.

## Choose the next skill

Read the relevant skill before acting and follow its procedures.

- `compose-transform-plan`: create or revise a plan for the requested change.
- `compose-transform-targets`: discover targets, resolve selectors, and validate scope.
- `compose-transform-run`: preview and run, continue, or retry a transform after confirmation.
  Observe an active run rather than starting another.
- `compose-transform-review`: assess existing changes or transform results and record
  the review decisions the user requests.
- `compose-transform-inspect`: check saved status, readiness, progress, and evidence.
- `compose-transform-explain`: explain evidence results, failures, and verdicts.
- `compose-install`: resolve an existing CLI and connect or recover the dashboard.

Keep command details, model selection, and saved-state procedures in the skills.
A saved plan, completed review, or recorded feedback is not permission to edit.
Use `compose-transform-run` for the exact-run preview and explicit confirmation.
For feedback editing, reuse the full contract if present; do not invent one to enable a run.

## Keep the work together

Prefer read-only inspection before side effects. Reuse the established workspace, transform ID,
contract digest, and returned selectors or scope keys. Use the verified executable resolved by
`compose-install`, not an assumed PATH command. Keep JSON output and follow diagnostics and `nextActions`.
Do not edit databases, saved transform state, or settings to bypass a supported operation,
and do not create separate workflow-state files.
Report the exact failed command and its error. Distinguish setup or targeting problems
from execution failures and source findings.

## Open and monitor the dashboard

Handle standalone dashboard, canvas, timeline, and live-worker requests directly.
Opening Home needs no transform ID, planning step, or analysis run.
Use `compose-install` for the shared dashboard connection and recovery procedure.
Reuse the workspace's canvas and the requested route.
Do not repeat execution because dashboard attachment failed.

Use the dashboard for live observation, inspect for saved state, and explain for causes.
Use `compose transform trace` only for raw chronology, export, or headless terminal tailing,
not ad hoc log dumping.

## Make the outcome clear

Lead with the plan, result, or blocker the user asked for.
Distinguish saved plans from executed changes and review analysis from validation.
Keep errors visible and describe partial results as partial. Explain missing evidence
without treating it as proof of success or failure.
