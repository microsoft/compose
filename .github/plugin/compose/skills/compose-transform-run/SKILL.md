---
name: compose-transform-run
description: Preview and run existing source code transforms in a background task.
---

# Preview and Run Transforms

Use this skill to preview, execute, or continue an existing transform. Preview in the main conversation;
execute in one background task. For an already-running operation, observe the dashboard rather than
launching another run. Use inspect for saved state and trace for chronology/headless fallback.

Existing-change analysis belongs to `compose-transform-review`. Feedback editing can run without a
contract; if a contract exists, include and follow it in full. Never invent one merely to enable
execution. A completed Review is not permission to edit.

## Workspace anchoring

Reuse the workspace and transform ID. Add `--workspace <workspace-root>` when cwd differs, is
uncertain, or commands run in subprocesses/background tasks. Never use a database or JSON file
as the workspace.
Use JSON output. Use `compose-install` if no verified executable is established or setup changed.
Its resolved path is the `compose` executable in all examples below; do not assume PATH.
Setup only resolves an existing executable; it does not install or update the CLI.

## Workflow

1. Inspect the current transform:

   ```bash
   compose transform inspect <id-or-name> --json
   ```

   Read readiness, cumulative target state, and `nextActions`. Use `compose targets status` or a
   focused `inspect --target` only when needed. Inspect failure evidence before suggesting guidance.

2. Resolve broad, ambiguous, label-based, or multi-target scope with `compose-transform-targets`.
   For groups, read `inspect --target-groups --json` and copy the returned `targetSelector`, never
   a title or raw group ID. Refresh an `unknown-target-group-selector` rather than reconstructing it.
   Omit `--targets` only for an implicit workspace or single catalog target. Status selectors use
   cumulative target state, not just the latest queue. Empty matches with no diagnostics are valid.
   Known catalog-validation errors require a fix or explicit risk acceptance; a clean dry-run
   does not clear them.

3. Select the requested model/effort, otherwise inherit the nearest workspace/ancestor
   `.compose.settings.json`.
   Unset model or `auto` means Auto; never infer it from this chat. Run-only overrides use
   `--model <model-id|auto>` and `--reasoning-effort <low|medium|high|xhigh|default>`, not settings
   edits. `default`, or explicit Auto without effort, clears configured effort; non-default effort
   requires an explicit flag/settings model.

4. Preview the exact options:

   ```bash
   compose transform run <id-or-name> --targets <selector> --dry-run --json
   ```

   Read `targetSelector`, `targetSelectionMode`, diagnostics, `nextActions`, and each target's
   `wouldRun`, `accepted`, and reason. Dry-run invokes no execution agent and edits nothing.
   Add optional `--pattern <pattern-id|all>`, `--guidance "<text>"`, and model flags identically
   to preview and execution.
   Guidance applies only to this run and cannot override the contract.

5. Run only when readiness allows execution or this continuation exception applies: the user
   explicitly requests a non-completed subset such as `status:planned`, dry-run has no diagnostics,
   every selected target is accepted, and `nextActions` offers a run action. Explain skipped
   failed/needs-review targets. Otherwise follow `nextActions` to resolve blockers; do not request
   execution confirmation for errors or unaccepted targets. Discuss warnings when readiness allows
   execution, but warning acceptance alone must not bypass blocked readiness.

6. Summarize identity, scope, model/effort, current contract content/digest if present, and relevant
   failures or forbidden matches. Ask for explicit confirmation of this exact run; saved/ready
   state is not consent. Include model choices in the same question, without reasking an already
   supplied choice. Re-preview if scope, contract, or options change.

7. Launch the confirmed command once in the background, never inline. Give the task the resolved
   executable path and absolute workspace, so it does not switch to another CLI on PATH:

   ```bash
   compose transform run <id-or-name> --targets <selector> --accept-criteria --events --json
   ```

   Preserve omitted targets only for `targetSelectionMode: implicit`. Use `--parallel <N>` only
   for a requested override: `0` is auto, `1` sequential, positive values cap target workers.
   Final results go to stdout; `--events` streams persisted events as stderr JSONL. Compose owns
   queue leases/heartbeats; do not ask agents to send them. Preserve returned contract provenance.

8. Attach or reuse the dashboard:

   Follow `compose-install`'s dashboard procedure with the current transform's route.
   Do not restart the transform because dashboard attachment failed; supervise through
   events and inspect/trace instead.

## Operating rules

- Never edit transform state directly.
- Repeated runs preserve history and continue from current source. Selected completed targets can
  reopen; unselected targets remain unchanged. Stale reviewed source must be resolved before editing.
- Introduced forbidden matches must be removed before `Done`; include concrete evidence in guidance.
- A target failure does not prevent Review of safely captured changes or become success after Review.
  Use `compose-transform-review` for the returned review action and explain for verdict questions.
- Long-running command warnings are advisory, not proof of a hang or permission to kill/retry.
