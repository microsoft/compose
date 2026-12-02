---
name: compose-transform-explain
description: Explain why transform evidence matched, failed, skipped, or affected a verdict without mutating state.
---

# Explain Transform Evidence

Use this skill for focused questions about matches, failures, scope, or verdict impact. Use inspect
for overall state, review for change-set assessment, the dashboard for live progress, and trace for chronology.

## Workspace anchoring

Reuse the workspace; add `--workspace <workspace-root>` when cwd differs, is uncertain, or commands
run in subprocesses/background tasks. Never use a database or JSON file as the workspace.

## Workflow

1. Use `compose-install` if no verified executable is established or setup changed.
   Its resolved path is the `compose` executable in all examples below; do not assume PATH.
   Setup only resolves an existing executable; it does not install or update the CLI.

2. Resolve context with read-only inspection if the user did not provide exact ids:

   ```bash
   compose transform inspect <id-or-name> --json
   compose transform inspect <id-or-name> --target-groups --json
   ```

3. Explain a pattern/file/target decision:

   ```bash
   compose transform explain <id-or-name> --target <target-id> --pattern <pattern-id> --file <path> --json
   compose transform explain <id-or-name> --target <target-id> --pattern <pattern-id> --json
   compose transform explain <id-or-name> --targets <selector> --pattern <pattern-id> --file <path> --json
   ```

4. For a broader assessment, use inspect with the smallest relevant section and target scope.

## Operating rules

- Explain is read-only. It must not recompute evidence, run validations, invoke agents, claim work, or edit source.
- Use contract, target, snapshot, evidence, validation, changed-file, and review finding facts from inspect/explain.
- For pattern explanations, report the pattern id/title, form, matcher kind, contract globs, effective file scope,
  file decision, matched evidence, verdict impact, capture/source provenance, and diagnostics.
- Treat events as chronology only; use inspect/explain projections as the evidence basis.
- Use JSON output. Query the database only if public projections lack necessary information;
  report that missing field as a product gap.

## Response style

Lead with the plain-language cause. Separate effective scope from older match evidence, call out
verdict-impacting inconsistencies, and include follow-up commands only when useful.
