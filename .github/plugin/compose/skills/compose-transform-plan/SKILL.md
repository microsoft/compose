---
name: compose-transform-plan
description: Create or revise transform plans for migrations, upgrades, refactors, and other large-scale source code changes.
---

# Create or Revise Transform Plans

Use this skill to plan migrations, upgrades, and bulk source changes. Creation and revision save a
contract; they do not edit repository source or authorize execution. Existing-change analysis belongs
to `compose-transform-review`.

## Workspace anchoring

Reuse the established workspace and transform ID. Add `--workspace <workspace-root>` when cwd differs,
is uncertain, or commands run in subprocesses/background tasks. Never use a database or JSON file as
the workspace. Use JSON command output.

## Workflow

1. Use `compose-install` if no verified executable is established or setup changed.
   Its resolved path is the `compose` executable in all examples below; do not assume PATH.
   Setup only resolves an existing executable; it does not install or update the CLI.

2. Read the schema rather than guessing fields:

   ```bash
   compose transform schema --json
   ```

   Start from `skeleton`, leaving irrelevant optional fields empty or omitted. `example` illustrates
   the shape, not values to copy. Add `execution` only for explicitly requested skills, subagents,
   or MCP servers; preserve their exact names. If preflight reports a name conflict, revise the
   contract using the selected plugin-qualified name, asking the user if the selection is unclear.

3. Inspect the repository and resolve questions that materially affect scope or intent. Keep the
   contract in memory with at least `name` and `goal`; author populated sections using the rules below.

4. Once the name and goal are stable, prefer a dry-run preview before saving. Preview the
   same contract and, for revision, the same expected digest that will be used for the save:

   ```bash
   compose transform create --contract-file - --dry-run --json
   compose transform revise <id-or-name> --expected-digest <sha256> --contract-file - --dry-run --json
   ```

   Read preview diagnostics and resolve errors before saving. A preview is not a saved plan,
   and this preference does not introduce another approval gate or replace execution confirmation.
   Create only when this conversation has no transform ID:

   ```bash
   compose transform create --contract-file - --json
   ```

   Retain `transformId` and `contractDigest`. For meaningful updates, revise using the latest digest:

   ```bash
   compose transform revise <id-or-name> --expected-digest <sha256> --contract-file - --json
   ```

   Replace the stored digest with the returned one. On conflict, read
   `compose transform inspect <id-or-name> --section contract --json`. Use its `contract` and `contractDigest`
   together and reconcile intended changes; do not retry an old payload with a newer digest.

5. After saving, inspect readiness and diagnostics:

   ```bash
   compose transform inspect <id-or-name> --json
   ```

   Follow `nextActions`; explain blockers and warning tradeoffs. Schema validity does not establish that
   the plan captures the user's intent. Resolve blocking questions before recommending execution.

6. Follow `compose-install`'s dashboard procedure with the saved transform's route.
   Dashboard failure does not undo a saved plan.

7. Show the saved proposal as `Transform Plan`, with a compact name/count summary, goal, scope, and
   populated requirements, pattern cards, validations, and execution capabilities. Put unresolved
   details near the top. Lead revisions with `What changed`; ask one useful question at a time.
   Use public terms, not JSON field names, in the prose.

8. Hand execution requests to `compose-transform-run` for preview and explicit confirmation.
   Do not run transforms, edit persisted state directly, or create separate planning-state files.

## Contract authoring

- Put approved rules, procedures, boundaries, invariants, and done-state statements once in
  `requirements`. Do not invent patterns or validation commands to fill optional lists.
- Expected patterns describe source changes: `find` + `ensure` for replacement, `find` only for
  removal, `ensure` only for addition. Do not invent empty after-examples or put requirements,
  scope, or validations into patterns.
- Forms use concrete `snippet` values and minimal `placeholders` for same-kind varying tokens;
  other tokens stay fixed.
  Compose derives exact/regex matching; do not author a matcher kind. Preserve user examples,
  sanitizing sensitive literals where needed. Put rationale and edge cases outside snippets.
- Optional `globs` belong on the containing pattern, not its forms. They filter target-relative
  scan candidates; they are not write boundaries.
- Add `forbiddenPatterns` only for user-approved bad workarounds or forbidden results. `forbid`
  is required; optional `find` is a condition on original code in the same edit, not context.
  Omit `find` for an unconditional prohibition within scope. Put alternatives in descriptions,
  expected patterns, requirements, or validations; no `preferred` field.
- Omit `scope.issues` for open-ended migrations. Issue-focused transforms use
  `scope.issues.imports`, not prose-only CSV references: `importer: csv`, exactly one of `env`
  or `path`, and canonical `columns` such as `file`, `startLine`, `endLine`, `code`, `message`,
  `severity`, and `target`. Imports focus execution on issue spans; `scope.issues.focus` filters them.
- Keep discoveries out of the saved contract unless the user asks to incorporate them.

## Plan presentation

Use cards headed `P1`/`F1` with Description, Change where applicable, Find/Ensure/Forbid,
Match guidance, and optional Do not change. Show every populated pattern, including forbidden
conditions. Use language-tagged fences for multiline or long snippets; inline snippets only for
short substitutions. Avoid wide tables and never put fenced code in tables.

Show requirements as a list and validations as a numbered list with fenced commands. Omit empty
sections. Explain that saving is not execution consent; do not add a second acceptance step beyond
the run skill's confirmation. Introduced forbidden matches must be fixed before `Done`.

Compact presentation example; substitute the approved plan's content, not these illustrative values:

````markdown
## Transform Plan
**<name>** · <pattern and validation counts>
### Goal
<approved intent>
### Access
<denied read/write paths and external-read restrictions, if any>
### Scope
<included and excluded write paths>
### Expected patterns
#### P1 · <title>
**Description:** <what changes and why>
**Find**
```csharp
OldCall();
```
**Ensure**
```csharp
NewCall();
```
**Match guidance:** <applicable cases and exclusions>
### Validation commands
1. <validation name>
   ```bash
   <approved command>
   ```
This plan is saved; execution requires separate confirmation.
````

Add Requirements, Forbidden patterns, Skills, Subagents, and MCP servers sections when populated.
