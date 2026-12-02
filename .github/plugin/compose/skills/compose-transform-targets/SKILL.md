---
name: compose-transform-targets
description: Discover, resolve, validate, and inspect Compose target scopes before running transforms.
---

# Inspect Compose Transform Targets

Use this read-only skill to resolve target scope, particularly before broad, ambiguous, multi-target,
or safety-sensitive runs. Keep these surfaces separate:

- **Catalog targets** are shared configured scope from the target catalog: id, path, kind, labels,
  write boundary, and optional Compose project file.
- **Transform target status** is execution state for one saved transform: queued, running, completed,
  blocked, failed, changed files, validations, and checkpoint decisions.

Do not describe a target as done, failed, blocked, or running from catalog data alone. Execution
language requires `compose targets status <id-or-name> --json`.

## Workspace anchoring

Reuse the workspace. Add `--workspace <workspace-root>` when cwd differs, is uncertain, or commands
run in subprocesses/background tasks. Never use a database or JSON file. Use JSON output.

## Workflow

1. Use `compose-install` if no verified executable is established or setup changed.
   Its resolved path is the `compose` executable in all examples below; do not assume PATH.
   Setup only resolves an existing executable; it does not install or update the CLI.

2. Validate the target catalog before relying on target scope:

   ```bash
   compose targets validate --json
   ```

   Read `valid`, `targetCount`, and diagnostics. If validation fails, do not hand off to run
   until the catalog is fixed or the user explicitly accepts the risk. Run dry-run does not
   replace catalog validation; execution still requires the run skill's readiness/confirmation gates.

3. List catalog targets when the user asks what targets exist or when selector choice is unclear:

   ```bash
   compose targets list --json
   ```

   Use IDs, paths, labels, kinds, and write boundaries to choose the narrowest scope.

4. Resolve selectors before running scoped transform iterations:

   ```bash
   compose targets resolve --selector <selector> --json
   ```

   Catalog selectors include:

   - `all` or an omitted selector for all catalog targets
   - `name:<id>`
   - `label:<label>`
   - `regex:<pattern>`

   `status:<state>` is a run selector, not a catalog selector. If the user asks for failed, blocked, completed,
   or running targets, inspect transform target status and filter that result by execution state.

5. Inspect transform-scoped target status only when the user names a transform or asks about execution
   state:

   ```bash
   compose targets status <id-or-name> --json
   ```

   If the user also supplied a catalog selector, resolve the selector first, then compare the resolved
   catalog target ids with the status output. Report catalog matches with no transform state yet and
   transform status entries that no longer exist in the current catalog.

## Handoff rules

- Hand off to `compose-transform-plan` when the user wants to create or revise a target-independent transform plan.
- Hand off to `compose-transform-run` after validating the catalog. An explicit selector is required for
  multi-target catalogs; default or single-target catalogs may use implicit selection.
- Hand off to `compose-transform-inspect` for deeper transform progress, execution state, or blocked/failed
  target triage.
- Hand off to `compose-transform-explain` for focused validation failures, changed files, or evidence diagnosis.
- Do not edit catalogs, transform state, or source, or call create/revise/run from this skill.

Lead with selector, matched count, and catalog validity. Distinguish catalog facts from execution
status; warn about unexpectedly broad matches and avoid dumping long target lists.
