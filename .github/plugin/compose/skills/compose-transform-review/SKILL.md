---
name: compose-transform-review
description: Analyze existing repository changes or review a transform change set and record approvals or requested changes.
---

# Review Transform Changes

Use this skill to analyze existing changes, read saved Review content, and record decisions.
Use `compose-transform-inspect` for status/evidence, `compose-transform-explain` for focused causes,
and the dashboard for visual review.

## Workspace anchoring

Reuse the workspace and transform ID. Add `--workspace <workspace-root>` when cwd differs, is
uncertain, or commands run in subprocesses/background tasks. Never pass a database or JSON file.
Use `--json`. Use `compose-install` if no verified executable is established or setup changed.
Its resolved path is the `compose` executable in all examples below; do not assume PATH.
Setup only resolves an existing executable; it does not install or update the CLI.

## Workflow

### Starting from existing changes

Do not plan or run edits first. Confirm an unclear comparison:

| Options | Comparison |
| --- | --- |
| None | `HEAD` to working tree, including staged, unstaged, and untracked changes |
| `--from <base>` | Base commit to working tree |
| `--from <base> --to <tip>` | Commits only; excludes local changes |

Compose pins commits during capture. Creation-only `--name <name>` uses normal kebab-case
normalization and workspace uniqueness; omit it for a generated name. Use a user-supplied or
context-grounded name. It is not intent, requirements, or a saved-review rename.

Without a contract, optional `--description` supplies intent, not proof of success. Use the user's
intent or confirm an inference from relevant session/PR/commit context; omit it if unknown. Compose
does not fetch that context automatically. Do not infer requirements from edits. With a contract,
reuse it in full and omit `--description`; changes require explicit revision.

For creation/refresh, honor requested `--model <model-id|auto>` and
`--reasoning-effort <low|medium|high|xhigh|default>`. Otherwise inherit the nearest workspace/ancestor
`.compose.settings.json`; never infer the model from this chat or edit settings for a run-only
choice. Unset model means Auto.
`default`, or explicit `--model auto` without effort, clears configured effort; non-default effort
requires an explicit flag/settings model. State the choice before starting, combining any needed
comparison/intent confirmation rather than asking again about an already requested model.

Launch one background analysis command. Give the task the resolved executable path and absolute
workspace, so it does not switch to another CLI on PATH:

```bash
compose review --name <name> --description "<intended changes>" --events --json
compose review <id-or-name> --refresh --events --json
```

Add comparison/model/target flags as needed; name and description are optional. Both `compose review`
and `compose transform review` use the same pipeline. An ID alone reads saved results; only creation
or `--refresh` captures/analyzes. Saved reads/decisions reject model overrides; refresh rejects `--name`.
Refresh retains comparison choices and re-resolves references such as `HEAD`; a new `--from` resets
the endpoint to working tree unless `--to` is supplied. Multi-target catalogs need an explicit
`--targets <selector>`; this is separate from saved Review's `--scope <key>`.

Retain the returned ID. Follow `compose-install`'s dashboard procedure with the Review route.
Analysis edits nothing, runs no validations, and
creates no contract. Report target failures separately from analysis/summary failures: Review may
finish for captured changes without clearing a target's failed status. Analysis or summary failures
must not be reported as a completed Review.

### Saved Review and decisions

1. Resolve an unknown transform with `compose transform list --json`, then load the overview:

   ```bash
   compose review <id-or-name> --json
   ```

   Read `review.diffSummary`, groups, `findings.validations`, and `decisionState`. Change-groups
   can contain other groups recursively before change/location scopes; follow returned children,
   not a fixed depth. Validations page targets directly or through emitted `validation-group`
   result buckets. Do not flatten/regroup or reconstruct scope keys.

2. Read only relevant scopes/pages; add `--decisions` when decision bodies matter:

   ```bash
   compose review <id-or-name> --scope <paged-scope-key> --page 1 --limit 50 --json
   ```

   Use server-issued keys. Omit paging for location/validation-target scopes, which load exact
   diff/output details. For an explicitly exhaustive assessment, use `--expand-to children` or
   `details`, optionally with `--scope`.
   `children` traverses all child pages; `details` adds leaf content. `--limit` is per request,
   not a total limit. Do not combine expansion with `--page`, `--decisions`, or mutations.

3. Record only authorized decisions supported by the inspected scope:

   ```bash
   compose review <id-or-name> --scope <key> --approve --json
   compose review <id-or-name> --scope <key> --request-changes "<feedback>" --json
   compose review <id-or-name> --scope <key> --clear --json
   ```

   A parent decision must apply to every descendant; requested changes replace and lock descendant
   decisions. Use finer scopes for different feedback. Validation scopes allow requested changes,
   not approval. Preserve existing decisions unless deliberately changing them; clear only an
   explicit decision. Never infer approval from an absence of concerns.

## Boundaries

- Semantic grouping is presentation, not evidence. Use evidence edges, issue rows, inspect, and
  explain to support conclusions. `Unclassified changes` means incomplete classification, not
  automatic source failure; singleton groups are ordinary review groups.
- Review does not edit, validate, revise contracts, or invoke execution agents. Later feedback
  editing requires explicit authorization via `compose-transform-run`, with the full existing
  contract if present or feedback/guidance without inventing one. Resolve stale source and refresh
  before editing.

## Response style

Lead with the assessment; include counts and locations only when useful. Separate changes from
validation/pattern/issue evidence. Report recorded decision counts and that requested feedback feeds
the next authorized iteration. For saved reads, state that no execution started; for creation or
refresh, state that analysis ran without source edits or validations.
