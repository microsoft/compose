# Create and load transform
## scenario
```json
{ "operation": "create-load" }
```
## create input
```json
{ "instructions": "Replace all occurrences of foo with bar." }
```
## target catalog
```json
{
  "targets": [
    { "id": "test-target", "path": ".", "project": "target.json" }
  ]
}
```
## filter settings
```json
{
  "included_patterns": ["**/*.cs", "**/*.h"],
  "excluded_patterns": ["**/test/**"]
}
```
## expected
```text
# After Create
IdIsGuid: True
ContractPersisted: True
ProjectPath: <workspace>/target.json
RootIncludedPatterns: **/*.cs,**/*.h
RootExcludedPatternsCount: 1
ProjectIncludedPatterns: 
ProjectExcludedPatternsCount: 0
Status: Ready
DatabaseExists: True
# After Status = Ready
Status: Ready
# After Status = Pending
Status: Pending
# After Save and Load
IdPreserved: True
ContractPreserved: True
StatusPreserved: True
# DB runtime materialization
TargetStatusLoaded: True
```
# Save allows missing optional authoring sections
## scenario
```json
{ "operation": "optional-authoring-sections" }
```
## target catalog
```json
{
  "targets": [
    { "id": "default", "path": "workspace" }
  ]
}
```
## saved contract
```json
{
  "name": "Optional Authoring Sections",
  "goal": "Verify optional authoring sections do not block saving.",
  "scope": { "authority": "Search" }
}
```
## expected
```text
SaveOk=True
DiagnosticCount=0
Diagnostics=none
```
# Transform canonical pattern metadata
## scenario
```json
{ "operation": "canonical-pattern-metadata" }
```
## canonical patterns
```json
[
  {
    "id": "qualified-api-replacement",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Use new qualified API",
    "description": "Replace the old qualified API with the new qualified API.",
    "find": {
      "kind": "exact",
      "pattern": "Find old API imports."
    },
    "ensure": {
      "kind": "exact",
      "pattern": "Find new API imports."
    }
  },
  {
    "id": "placeholder-api-replacement",
    "patternRole": "expected-pattern",
    "operation": "delete",
    "title": "Use placeholder API",
    "description": "Compile placeholder tokens into valid regex forms.",
    "find": {
      "kind": "regex",
      "pattern": "(?:[A-Za-z_][A-Za-z0-9_]*)\\(value\\);",
      "example": "OldApi(value);",
      "placeholders": ["OldApi"]
    }
  }
]
```
## expected
```text
PatternId=qualified-api-replacement
PatternRole=expected-pattern
PatternOperation=replace
PatternTitle=Use new qualified API
PatternDescription=Replace the old qualified API with the new qualified API.
FindRuntimeKind=exact
FindRuntimePattern=Find old API imports.
FindRuntimeExample=none
FindRuntimePlaceholders=none
PatternRuntimeGlobs=none
FixRuntimeKind=exact
FixRuntimePattern=Find new API imports.
FixRuntimeExample=none
FixRuntimePlaceholders=none
PlaceholderId=placeholder-api-replacement
PlaceholderPatternRole=expected-pattern
PlaceholderOperation=delete
PlaceholderTitle=Use placeholder API
PlaceholderDescription=Compile placeholder tokens into valid regex forms.
PlaceholderRuntimeKind=regex
PlaceholderRuntimePattern=(?:[A-Za-z_][A-Za-z0-9_]*)\(value\);
PlaceholderRuntimeExample=OldApi(value);
PlaceholderRuntimePlaceholders=OldApi
PlaceholderRuntimeGlobs=none
PlaceholderRuntimeMatches=True
```
# Transform contract fixture authorities
## scenario
```json
{ "operation": "fixture-authorities" }
```
## contract 3b5aa7a6-8d3c-4f76-b1f7-8a7ec0ff1001
```json
{
  "name": "fix-imported-diagnostics",
  "goal": "Fix the imported diagnostics without broad search discovery.",
  "scope": {
    "authority": "issue",
    "issues": {
      "imports": [
        {
          "id": "invalid-token-diagnostics",
          "importer": "csv",
          "path": "diagnostics.csv",
          "columns": {
            "file": "File",
            "startLine": "Line",
            "code": "Code",
            "message": "Message"
          }
        }
      ]
    },
    "include": [],
    "exclude": [],
    "includeNestedRepos": false,
    "includeTemp": false
  },
  "requirements": [
    {
      "id": "diagnostics-fixed",
      "description": "Every imported diagnostic is fixed or explicitly blocked."
    }
  ],
  "expectedPatterns": [
    {
      "id": "invalid-token-guard",
      "title": "Replace invalid token guard",
      "description": "Replace old invalid token handling at the imported diagnostic locations.",
      "find": {
        "snippet": "return STATUS_INVALID_TOKEN;"
      },
      "ensure": {
        "snippet": "return STATUS_AUTHENTICATION_FAILED;"
      }
    }
  ],
  "validationCommands": [
    {
      "id": "build",
      "description": "Builds the changed target after diagnostic fixes.",
      "command": "build.cmd"
    }
  ]
}
```
## contract 6b657c33-ed7a-4aa4-8fb7-da2f32c0884c
```json
{
  "name": "migrate-api-endpoints",
  "goal": "Migrate all API endpoint controllers from the old routing pattern to the new attribute-based\nrouting. Update request/response models to use the new DTO conventions, and ensure all integration\ntests pass with the updated endpoints.",
  "scope": {
    "authority": "search",
    "include": [],
    "exclude": [],
    "includeNestedRepos": false,
    "includeTemp": false
  },
  "requirements": [
    {
      "id": "patterns-addressed",
      "description": "All approved transform patterns are addressed in the selected project scope."
    },
    {
      "id": "validations-pass",
      "description": "Validation commands pass after execution."
    }
  ],
  "expectedPatterns": [
    {
      "id": "attribute-route-controllers",
      "title": "Decorate controllers with attribute routes",
      "description": "Old controller actions should expose explicit route attributes and route prefixes instead of relying on conventional routing only.",
      "find": {
        "snippet": "public class UserController"
      },
      "ensure": {
        "snippet": "[Route(\"api/users\")]"
      }
    },
    {
      "id": "typed-dto-action-results",
      "title": "Return typed DTO action results",
      "description": "Endpoint actions should advertise DTO response shapes explicitly so controller code and tests align with the shared model contracts.",
      "find": {
        "snippet": "public IActionResult GetUser(int id)"
      },
      "ensure": {
        "snippet": "public ActionResult<UserDto> GetUser(int id)"
      }
    }
  ],
  "validationCommands": [
    {
      "id": "dotnet-test",
      "description": "Runs the ASP.NET Core test suite after controller migration.",
      "command": "dotnet test"
    },
    {
      "id": "dotnet-build",
      "description": "Builds the ASP.NET Core workspace after controller migration.",
      "command": "dotnet build"
    }
  ]
}
```
## contract 9af7fb13-19e8-434e-a436-400f4b73d65a
```json
{
  "name": "format-codebase",
  "goal": "Apply consistent code formatting across the Rust codebase using rustfmt conventions. Normalize\nindentation, brace placement, and import ordering. Ensure cargo build passes after formatting\nchanges.",
  "scope": {
    "authority": "search",
    "include": [],
    "exclude": [],
    "includeNestedRepos": false,
    "includeTemp": false
  },
  "requirements": [
    {
      "id": "patterns-addressed",
      "description": "All approved transform patterns are addressed in the selected project scope."
    },
    {
      "id": "validations-pass",
      "description": "Validation commands pass after execution."
    }
  ],
  "expectedPatterns": [
    {
      "id": "rustfmt-entrypoint-layout",
      "title": "Normalize entrypoint formatting to rustfmt layout",
      "description": "Keep main entrypoints, helper functions, and test modules aligned with rustfmt indentation and brace placement conventions.",
      "find": {
        "snippet": "fn main(){"
      },
      "ensure": {
        "snippet": "fn main() {"
      }
    }
  ],
  "validationCommands": [
    {
      "id": "cargo-build",
      "description": "Builds the Rust workspace after entrypoint layout changes.",
      "command": "cargo build"
    }
  ]
}
```
## contract cbc0b2e5-3d5a-446f-8d02-17627bc7aa0c
```json
{
  "name": "refactor-authentication",
  "goal": "Refactor the authentication system to use JWT-based token authentication. Replace the custom token\nprovider with a standards-compliant JWT implementation, update middleware to validate JWT tokens,\nand ensure all auth tests pass.",
  "scope": {
    "authority": "search",
    "include": [],
    "exclude": [],
    "includeNestedRepos": false,
    "includeTemp": false
  },
  "requirements": [
    {
      "id": "patterns-addressed",
      "description": "All approved transform patterns are addressed in the selected project scope."
    },
    {
      "id": "validations-pass",
      "description": "Validation commands pass after execution."
    }
  ],
  "expectedPatterns": [
    {
      "id": "jwt-token-encoding",
      "title": "Replace custom token encoding with JWT issuance",
      "description": "Swap the handcrafted base64 token provider for JWT issuance and validation so auth flows use claims-aware tokens across services and tests.",
      "find": {
        "snippet": "Convert.ToBase64String"
      },
      "ensure": {
        "snippet": "new JwtSecurityToken"
      }
    },
    {
      "id": "role-aware-auth-middleware",
      "title": "Validate JWT claims before authorizing requests",
      "description": "Middleware should decode JWT principals and enforce the requested role instead of only checking for a non-empty token.",
      "find": {
        "snippet": "return true;"
      },
      "ensure": {
        "snippet": "principal?.IsInRole(requiredRole) == true"
      }
    }
  ],
  "validationCommands": [
    {
      "id": "dotnet-test",
      "description": "Runs the authentication test suite after JWT and role middleware changes.",
      "command": "dotnet test"
    }
  ]
}
```
## contract e16e2e10-12a7-43c5-91f5-aec6897155f5
```json
{
  "name": "update-logging-framework",
  "goal": "Update the logging framework from the old console-based logger to the new structured logging\nlibrary. Replace all direct console.log calls with the structured logger API, update log levels, and\nensure telemetry integration works correctly.",
  "scope": {
    "authority": "search",
    "include": [],
    "exclude": [],
    "includeNestedRepos": false,
    "includeTemp": false
  },
  "requirements": [
    {
      "id": "patterns-addressed",
      "description": "All approved transform patterns are addressed in the selected project scope."
    },
    {
      "id": "validations-pass",
      "description": "Validation commands pass after execution."
    }
  ],
  "expectedPatterns": [
    {
      "id": "structured-logger-calls",
      "title": "Replace console logging with structured logger writes",
      "description": "Move from direct console writes to structured logger calls that preserve level, message, and timestamp metadata.",
      "find": {
        "snippet": "console.log(this.formatter.format(level, message));"
      },
      "ensure": {
        "snippet": "this.sink.write({ level, message, timestamp: new Date().toISOString() });"
      }
    },
    {
      "id": "telemetry-span-enrichment",
      "title": "Attach structured telemetry data to spans and metrics",
      "description": "Telemetry helpers should emit structured attributes alongside counters so the new logging pipeline can correlate traces and metrics.",
      "find": {
        "snippet": "this.spans.push({ name, start: Date.now() });"
      },
      "ensure": {
        "snippet": "this.spans.push({ name, start: Date.now(), attributes });"
      }
    }
  ],
  "validationCommands": [
    {
      "id": "npm-test",
      "description": "Runs the project test suite after structured logging migration.",
      "command": "npm test"
    }
  ]
}
```
## contract efec331a-1b1a-40f0-8a57-9d64fd01ead6
```json
{
  "name": "upgrade-database-layer",
  "goal": "Upgrade the database layer from Entity Framework Core 6 to EF Core 9. Migrate all repository classes\nto use the new DbContext pooling API, replace raw LINQ queries with compiled queries where\napplicable, and update all migration scripts to use the new schema builder syntax. Ensure all\nservices handle nullable reference types correctly after the upgrade.",
  "scope": {
    "authority": "search",
    "include": [],
    "exclude": [],
    "includeNestedRepos": false,
    "includeTemp": false
  },
  "requirements": [
    {
      "id": "patterns-addressed",
      "description": "All approved transform patterns are addressed in the selected project scope."
    },
    {
      "id": "validations-pass",
      "description": "Validation commands pass after execution."
    }
  ],
  "expectedPatterns": [
    {
      "id": "async-ef-query-pattern",
      "title": "Convert synchronous EF queries to async data access",
      "description": "Repository and service methods should use async EF Core query and save APIs so controllers stop blocking threads during database work.",
      "find": {
        "snippet": "_context.SaveChanges();"
      },
      "ensure": {
        "snippet": "await _context.SaveChangesAsync();"
      }
    },
    {
      "id": "db-context-options-registration",
      "title": "Inject DbContext options instead of configuring inline",
      "description": "Move connection setup into startup registration so the shared AppDbContext can be configured consistently for migrations, services, and tests.",
      "find": {
        "snippet": "protected override void OnConfiguring"
      },
      "ensure": {
        "snippet": "DbContextOptions<AppDbContext> options"
      }
    }
  ],
  "validationCommands": [
    {
      "id": "dotnet-restore",
      "description": "Restores packages after the Entity Framework Core migration.",
      "command": "dotnet restore"
    },
    {
      "id": "directory-packages-props",
      "description": "Confirms centralized package management remains available for EF Core dependencies.",
      "command": "Directory.Packages.props"
    },
    {
      "id": "dotnet-build-no-restore",
      "description": "Builds the workspace without restore after package migration.",
      "command": "dotnet build --no-restore"
    },
    {
      "id": "dotnet-build",
      "description": "Builds the workspace after Entity Framework Core migration.",
      "command": "dotnet build"
    },
    {
      "id": "microsoft-entityframeworkcore",
      "description": "Checks that migrated data access uses Microsoft.EntityFrameworkCore.",
      "command": "Microsoft.EntityFrameworkCore"
    },
    {
      "id": "usenpgsql",
      "description": "Checks that PostgreSQL registration uses UseNpgsql.",
      "command": "UseNpgsql"
    },
    {
      "id": "dbcontext",
      "description": "Checks that migrated data access is backed by DbContext.",
      "command": "DbContext"
    },
    {
      "id": "dotnet-test-no-build-verbosity-normal",
      "description": "Runs tests without rebuilding after the EF Core migration.",
      "command": "dotnet test --no-build --verbosity normal"
    }
  ]
}
```
## expected
```text
3b5aa7a6-8d3c-4f76-b1f7-8a7ec0ff1001: authority=issue, issueImports=1
6b657c33-ed7a-4aa4-8fb7-da2f32c0884c: authority=search, issueImports=0
9af7fb13-19e8-434e-a436-400f4b73d65a: authority=search, issueImports=0
cbc0b2e5-3d5a-446f-8d02-17627bc7aa0c: authority=search, issueImports=0
e16e2e10-12a7-43c5-91f5-aec6897155f5: authority=search, issueImports=0
efec331a-1b1a-40f0-8a57-9d64fd01ead6: authority=search, issueImports=0
IssueAuthorityFixtures=1
```
# Transform contract reserved Compose pattern IDs
## scenario
```json
{ "operation": "reserved-pattern-ids" }
```
## reserved contract expected
```json
{
  "name": "Reserved Expected Pattern",
  "goal": "Reject reserved expected pattern ids.",
  "scope": { "authority": "Search" },
  "expectedPatterns": [
    {
      "id": "compose:whitespace-only-change",
      "title": "Reserved pattern",
      "description": "Reserved expected pattern.",
      "find": { "snippet": "old" }
    }
  ]
}
```
## reserved contract forbidden
```json
{
  "name": "Reserved Forbidden Pattern",
  "goal": "Reject reserved forbidden pattern ids.",
  "scope": { "authority": "Search" },
  "forbiddenPatterns": [
    {
      "id": "compose:whitespace-only-change",
      "title": "Reserved pattern",
      "description": "Reserved forbidden pattern.",
      "forbid": { "snippet": "old" }
    }
  ]
}
```
## expected
```text
expected: Transform contract pattern id `compose:whitespace-only-change` uses the reserved `compose:` prefix.
forbidden: Transform contract pattern id `compose:whitespace-only-change` uses the reserved `compose:` prefix.
```
# Transform contract scope authority validation
## scenario
```json
{ "operation": "scope-authority-validation" }
```
## search authority contract
```json
{
  "name": "Search Authority Contract",
  "goal": "Run a broad search-scoped transform.",
  "scope": { "authority": "Search" }
}
```
## issue authority contract
```json
{
  "name": "Issue Authority Contract",
  "goal": "Fix imported diagnostics.",
  "scope": {
    "authority": "Issue",
    "issues": {
      "imports": [
        {
          "id": "diagnostics",
          "importer": "csv",
          "path": "diagnostics.csv",
          "columns": { "file": "File", "startLine": "Line" }
        }
      ]
    }
  }
}
```
## missing authority contract
```json
{
  "name": "Missing Authority",
  "goal": "No authority.",
  "scope": {}
}
```
## invalid authority contract
```json
{
  "name": "Invalid Authority",
  "goal": "Bad authority.",
  "scope": { "authority": "inventory" }
}
```
## issue without imports contract
```json
{
  "name": "Issue Without Imports",
  "goal": "Issue authority needs selectors.",
  "scope": { "authority": "Issue" }
}
```
## expected
```text
RequiredFields=name,goal,scope.authority
AuthorityEnum=search,issue
SearchAuthority=search
IssueAuthority=issue
# MissingAuthority
Exception=InvalidDataException
Message=Transform contract must specify `scope.authority`.
# InvalidAuthority
Exception=InvalidDataException
Message=Transform contract `scope.authority` must be one of: search, issue.
# IssueWithoutImports
Exception=InvalidDataException
Message=Transform contract `scope.authority` value `issue` requires `scope.issues.imports`.
# SearchWithIssues
Exception=InvalidDataException
Message=Transform contract `scope.authority` value `search` must not specify `scope.issues`; use `issue` authority for issue-driven fixes.
```
# Transform iteration guidance and review feedback
## scenario
```json
{
  "operation": "iteration-guidance",
  "fixtureSeed": "service-contract-unblocked"
}
```
## diff review-guidance
```diff
diff --git a/alpha.cs b/alpha.cs
--- a/alpha.cs
+++ b/alpha.cs
@@ -1,1 +1,1 @@
-public class Alpha { void M() { OldCall(); } }
+public class Alpha { void M() { NewCall(); } }
```
## file evidence
```json
{
  "captureId": "review-guidance-file-capture",
  "source": "workspace-diff",
  "status": "captured",
  "capturedAt": "2026-07-31T12:00:00Z",
  "changes": [
    {
      "ordinal": 0,
      "path": "alpha.cs",
      "changeType": "Modified",
      "hunksJson": "[{\"oldStart\":1,\"oldCount\":1,\"newStart\":1,\"newCount\":1}]"
    }
  ]
}
```
## review pass
```json
{
  "observedAt": "2026-07-31T12:00:01Z",
  "hadChanges": true,
  "passSummary": "Captured review guidance edit."
}
```
## validation observation
```json
{
  "validationId": "test",
  "name": "dotnet test",
  "contractCommand": "dotnet test",
  "actualCommand": "dotnet test",
  "normalizedCommand": "dotnet test",
  "matchMethod": "exact",
  "status": "failed",
  "exitCode": 1,
  "startedAt": "2026-07-31T12:00:02Z",
  "completedAt": "2026-07-31T12:00:03Z",
  "durationMs": 1000,
  "output": "Service contract tests failed.",
  "captureSource": "test"
}
```
## scripted guidance pass
```json
{
  "observedAt": "2026-07-31T11:59:59Z",
  "hadChanges": false,
  "passSummary": "Scripted guidance pass completed."
}
```
## scripted guidance decision
```json
{
  "decision": 3,
  "reason": "Scripted guidance execution completed."
}
```
## review feedback
```json
{
  "nested": "Preserve the typed event name while removing the compatibility shim.",
  "parent": "Reassess this cluster and fix only remaining contract gaps.",
  "validation": "Fix the failing test command across every affected target.",
  "validationTarget": "For alpha, preserve the service-specific test setup.",
  "followUp": "Address the remaining alpha follow-up.",
  "queue": "Verify the remaining alpha location before completing the queued iteration.",
  "initialSelector": "name:alpha-api",
  "targetId": "alpha-api",
  "emptySelector": "label:not-present",
  "invalidRegexSelector": "regex:[",
  "unknownTarget": "unknown-target",
  "omittedTargetSelector": "name:beta-worker",
  "guidance": "Prefer the smallest safe follow-up and do not redo satisfied work.",
  "model": "gpt-5.5",
  "reasoningEffort": "Medium"
}
```
## expected
```text
InitialIteration=1
ApprovalDecisionFiles=0
# Stale decision revision
Exception: TransformReviewConflictException
Code: review_decision_revision_conflict
Message: Review decision version conflict: expected `0`, current `1`.
InferredReviewScope=group,ScopeMatch=True
# Missing explicit decision
Exception: InvalidOperationException
Message: Review has no persisted decisions.
ReviewDecisionAncestors=group,change,change-file
ReviewDecisionFiles=1:alpha-api:alpha.cs
# Conflicting parent feedback
Exception: TransformReviewConflictException
Code: review_child_feedback_lock
Message: Review scope `rv1.WyIxIiwiZ3JvdXAiLCJzeXN0ZW06dW5jbGFzc2lmaWVkLWNoYW5nZXMiXQ` has requested child feedback. Clear child feedback first.
# Redundant child approval
Exception: TransformReviewConflictException
Code: review_parent_approval_coverage
Message: Review scope `rv1.WyIxIiwibG9jYXRpb24iLCJhbHBoYS1hcGkiLCJYOHR4Q2hxRWdyS05Ha1F4RzdHT0lNSDN4c2tpeFhKbDYyQS9JYjFYZXRBPSJd` is already covered by parent approval.
ReviewTransitions=approved:1/v1,cleared:True,nested:1/v1,parent-approved:2/v2,parent:1/v4
ReviewDecisionSummary=0/1/1
ReviewDecisionList=1:Unclassified changes:1
ReviewScopeSummary=Unclassified changes:1
ReviewReadDecisions=1
ReviewReadFeedback=Reassess this cluster and fix only remaining contract gaps.
CachedReviewOmitsDecisions=True
# Locked descendant
Exception: TransformReviewConflictException
Code: review_parent_feedback_lock
Message: Review scope `rv1.WyIxIiwibG9jYXRpb24iLCJhbHBoYS1hcGkiLCJYOHR4Q2hxRWdyS05Ha1F4RzdHT0lNSDN4c2tpeFhKbDYyQS9JYjFYZXRBPSJd` is locked by parent requested feedback. Clear parent feedback first.
ClearedAllReview=True
ValidationFeedbackScope=validation
# Locked validation target feedback
Exception: TransformReviewConflictException
Code: review_parent_feedback_lock
Message: Review scope `rv1.WyIxIiwidmFsaWRhdGlvbi10YXJnZXQiLCJ0ZXN0IiwiYWxwaGEtYXBpIl0` is locked by parent requested feedback. Clear parent feedback first.
# Conflicting validation parent feedback
Exception: TransformReviewConflictException
Code: review_child_feedback_lock
Message: Review scope `rv1.WyIxIiwidmFsaWRhdGlvbiIsImJ1aWxkIl0` has requested child feedback. Clear child feedback first.
ValidationFeedback=1,DecisionTargets=alpha-api,Targets=alpha-api,Locations=0
CodeFeedbackScope=group
SelectedFeedback=2,Targets=alpha-api,Locations=1
EmptyReviewSelector=0
# Invalid review regex
Exception: TransformReviewRequestException
Code: review_target_selector_invalid_regex
Message: Target regex selector is invalid: Invalid pattern '[' at offset 1. Unterminated [] set. (Parameter 'targetSelector')
# Unknown feedback package
Exception: ArgumentException
Message: Review feedback scope(s) were not found: `rv1.WyIxIiwidmFsaWRhdGlvbiIsInVua25vd24iXQ`. (Parameter 'selectedScopeKeys')
# Stale feedback package selection
Exception: TransformReviewConflictException
Code: review_selection_changed
Message: Review feedback changed while preparing the next iteration. Please reload the page.
# Unknown feedback target
Exception: ArgumentException
Message: Review feedback target(s) were not found: `unknown-target`. (Parameter 'request')
# Omitted review target
Exception: InvalidOperationException
Message: Transform iteration readiness check failed: Selected targets omit review feedback target(s): `alpha-api`.
IterationAfterRejectedRun=1
DurableStartAcknowledged=True
PublishedReviewRestartRetained=True
# Guided follow-up
Ok=True, DryRun=False, Selector=, Pattern=all, Iteration=2, AcceptedCriteria=True, Diagnostics=0, Selected=1, Accepted=1, Skipped=0, Parallelism=1, Guidance=True, ReviewFeedback=2
  alpha-api: WouldRun=True, Accepted=True, Started=True, Previous=Completed, Decision=Done, Reason=Scripted guidance execution completed.
  Next: compose transform review service-contract --json
  Next: compose transform inspect service-contract --json
  Next: compose transform inspect service-contract --target-groups --json
  Next: compose transform inspect service-contract --section all --json
GuidedSelection=Mode:exact,Selector:none,Selected:1,Catalog:3
InitialContext=issue-findings,pattern-findings,validation-results
ReviewConsumedBy=2
LatestAgentSelection=gpt-5.5/medium
ActiveReviewDecisionsAfterCarry=2
ConsumedReviewSummary=0
AlphaGuidance=run,review,review
BetaGuidance=run
ReviewGuidanceFeedback=Address the remaining alpha follow-up.
ReviewGuidanceTargetLocations=1/1
ReviewGuidanceOmitsOtherTargets=True
ValidationTargetGuidanceFeedback=Address the remaining alpha follow-up.
ValidationTargetGuidanceHasApplication=True
StartingPromptStartsFocus=True
StartingPromptHasTask=True
StartingPromptHasFocus=True
StartingPromptHasGuidance=True
StartingPromptReferencesReviewFeedback=True
StartingPromptHasValidation=True
StartingPromptReferencesValidation=True
ValidationSpillHasPriorFailure=True
ReviewFeedbackFile:
# Review feedback

## Request 1

Address the remaining alpha follow-up.

### Applies to

- `alpha.cs:1`
- Validation `build` on target `alpha-api`
  - Status: missing
  - Expected command: dotnet build

ReviewFeedbackFileOmitsGuidance=True
ReviewFeedbackFileOmitsMetadata=True
PromptHasGuidancePrecedence=True
StartingPromptArtifacts=Review feedback,Pattern findings,Validation results
PromptIsInline=True
PromptHasFocus=True
PromptFocusPrecedesReviewFeedback=True
PromptReferencesReviewFeedback=True
PromptUsesRetainedContext=True
PromptKeepsFeedbackOutOfLine=True
ContinuedPromptArtifacts=Review feedback,Pattern findings
GuidanceOnlyHasConflictRule=False
ObservedGuidedTargets=1
# Consumed review immutable
Exception: TransformReviewConflictException
Code: review_consumed
Message: Review feedback was already consumed by iteration `2`.
CarriedFeedback=Code:1,Findings:1,Text:Address the remaining alpha follow-up.
NextIteration=3,Guidance=True,Observed=1
CarriedReview=1/1/v1
QueueReview=v2,Iteration=4,ConsumedBy=4,Guidance=review,review,Ok=True
CarriedValidationGuidance=1
ActiveIterationReviewDecisions=0
QueueReviewFeedback=Verify the remaining alpha location before completing the queued iteration.
QueueReviewApplication=- `alpha.cs:1`
DeletedGuidedTransform=True
```
# Transform iteration owns current catalog selection
## scenario
```json
{ "operation": "iteration-selection" }
```
## file workspace/alpha/alpha.cs
```csharp
OldCall();
```
## file workspace/beta/beta.cs
```csharp
OldCall();
```
## file workspace/gamma/gamma.cs
```csharp
OldCall();
```
## file workspace/conflicting-beta/beta.cs
```csharp
OldCall();
```
## iteration selection
```json
{
  "revisedGoal": "Exercise changing target catalogs while preserving history.",
  "zeroMatchSelector": "regex:^not-present$"
}
```
## initial catalog
```json
{
  "targets": [
    { "id": "alpha", "path": "workspace/alpha", "labels": ["wave"] }
  ]
}
```
## second catalog
```json
{
  "targets": [
    { "id": "beta", "path": "workspace/beta", "labels": ["wave"] }
  ]
}
```
## conflicting catalog
```json
{
  "targets": [
    { "id": "beta", "path": "workspace/conflicting-beta", "labels": ["wave"] }
  ]
}
```
## multiple catalog
```json
{
  "targets": [
    { "id": "beta", "path": "workspace/beta", "labels": ["wave"] },
    { "id": "gamma", "path": "workspace/gamma", "labels": ["wave"] }
  ]
}
```
## iteration contract
```json
{
  "name": "Iteration catalog ownership",
  "goal": "Exercise changing target catalogs across iterations.",
  "scope": {
    "authority": "search"
  },
  "requirements": [
    {
      "id": "catalog-history",
      "description": "Historical target execution remains durable."
    }
  ],
  "expectedPatterns": [
    {
      "id": "old-call",
      "title": "Replace old call",
      "description": "Replace OldCall with NewCall.",
      "find": { "snippet": "OldCall();" },
      "ensure": { "snippet": "NewCall();" }
    }
  ],
  "validationCommands": [
    {
      "id": "build",
      "description": "Builds the selected target.",
      "command": "dotnet build"
    }
  ]
}
```
## expected
```text
TargetsAfterAuthoring=0
Iteration1=1,Selector=name:alpha,Mode=implicit,Targets=alpha
Iteration2=2,Selector=name:beta,Mode=implicit,Targets=beta
LastUsedRevision=1,HistoricalTargets=alpha,beta
History=1:name:alpha:implicit:1/1:["issue-findings","pattern-findings","validation-results"]:alpha
History=2:name:beta:implicit:1/1:["issue-findings","pattern-findings","validation-results"]:beta
IdentityConflict=False:target-identity-conflict
MissingSelector=False:target-selector-required
ZeroMatch=False:no-targets-matched
FinalIterationCount=2
```
# Transform review finding hierarchy and detail
## scenario
```json
{ "operation": "review-finding" }
```
## validation failures
```json
[
  {
    "targetId": "target-04",
    "validationId": "build",
    "name": "Build validation",
    "contractCommand": "dotnet build",
    "actualCommand": "dotnet build --target target-04",
    "normalizedCommand": "dotnet build",
    "matchMethod": "exact",
    "status": "failed",
    "exitCode": 4,
    "startedAt": "2026-08-06T12:04:00Z",
    "completedAt": "2026-08-06T12:04:01Z",
    "durationMs": 1000,
    "output": "Selected target four validation output.",
    "captureSource": "test"
  },
  {
    "targetId": "target-05",
    "validationId": "build",
    "name": "Build validation",
    "contractCommand": "dotnet build",
    "actualCommand": "dotnet build --target target-05",
    "normalizedCommand": "dotnet build",
    "matchMethod": "exact",
    "status": "failed",
    "exitCode": 5,
    "startedAt": "2026-08-06T12:05:00Z",
    "completedAt": "2026-08-06T12:05:01Z",
    "durationMs": 1000,
    "output": "Unselected target five validation output.",
    "captureSource": "test"
  }
]
```
## review finding paging
```json
{
  "page": 2,
  "limit": 4,
  "target": "TARGET-04",
  "filteredPage": 99,
  "filteredLimit": 7,
  "oversizedLimit": 1001,
  "feedback": "Re-run the build for target five."
}
```
## expected
```text
# Given
Fixture: QueueService5
Targets: 5
Target target-04:
  Validation build: failed, exit=4
Target target-05:
  Validation build: failed, exit=5
# When
Read review finding hierarchy and selected target details
# Observed
CapturedOutputArtifacts=2
Index=review.findings,Count=1,Kind=validation,Scope=validation,Title=build,Status=failed,Affected=5,Failed=2,Missing=3,Groups=3
ResultGroups=Validation failed with exit code 4: The validation command failed with process exit code 4 for these targets. | Validation failed with exit code 5: The validation command failed with process exit code 5 for these targets. | Validation result missing: The validation command has no current result for these targets.
Decoded=validation/build,CompactOutputBodies=0
CompactPayload=Target:True,Command:False,OutputPath:False,Artifacts:2
Page=review.children,Size=2,Total=3,Items=1,Next=False,Kinds=validation-target,Outputs=0,Artifacts=2
Filtered=ScopeMatch:True,Affected:1,Size:7,Total:1,Kind:validation-target,Scope:validation-target,Target:target-04,Contract:dotnet build,Executed:dotnet build --target target-04,Exit:4,Output:Selected target four validation output.,OverlayOutput:Selected target four validation output.,Artifacts:2
ProjectionLoads=Children:0,Detail:build/1
## Oversized child page
Exception: ArgumentOutOfRangeException
Message: Review child page size must be between 1 and 1000. (Parameter 'limit')
Exact=Scope:validation-target,ScopeMatch:True,Target:target-05,Exit:5,Output:Unselected target five validation output.,Artifacts:2
## Stale findings revision
Exception: TransformReviewConflictException
Code: review_findings_projection_changed
Message: Validation findings changed. Reload review before saving feedback.
GroupFeedback=Targets:3,Cleared:True
TargetSelection=Feedback:1,Targets:target-05,AllAffected:5
```
# Transform service authoring API contract
## scenario
```json
{ "operation": "authoring-api" }
```
## file workspace/.compose.project.json
```json
{}
```
## file second/.compose.project.json
```json
{}
```
## file skill-catalog/available-skill/SKILL.md
```markdown
# Available skill
```
## authoring input
```json
{
  "contractPreviewName": "contract-authoring-preview",
  "runSelector": "name:default",
  "requestedSkills": ["available-skill", "missing-skill"],
  "availableSkills": ["available-skill"],
  "selectedSkill": "available-skill",
  "selectedSkillPath": "skill-catalog/available-skill/SKILL.md",
  "requestedSubagents": ["build-fixer"],
  "requestedMcpServers": ["source-index", "missing-server"],
  "availableMcpServers": ["source-index"],
  "allowedSkills": ["migrate-files", "build-plugin:migrate-files"],
  "allowedSubagents": ["build-plugin:build-fixer"],
  "allowedSkill": "migrate-files",
  "deniedSkill": "other-skill",
  "allowedQualifiedSkill": "build-plugin:migrate-files",
  "allowedSubagent": "build-plugin:build-fixer",
  "deniedSubagent": "build-fixer",
  "rootSession": "root-session",
  "childSession": "child-session",
  "excludedSkill": "migrate-files",
  "excludedSubagent": "build-fixer"
}
```
## target catalog
```json
{
  "targets": [
    { "id": "default", "path": "workspace" },
    { "id": "second", "path": "second" }
  ]
}
```
## csv diagnostics
```csv
File,Line,Code,Message
src/sample.cs,1,OLD001,OldCall remains
```
## authoring contract
```json
{
  "name": "Contract Authoring Contract",
  "goal": "Replace OldCall with NewCall using a contract.",
  "scope": {
    "authority": "Issue",
    "workspaceRoot": ".",
    "issues": {
      "imports": [
        {
          "id": "authoring-diagnostics",
          "importer": "csv",
          "path": "diagnostics.csv",
          "columns": { "file": "File", "startLine": "Line", "code": "Code", "message": "Message" }
        }
      ]
    }
  },
  "requirements": [
    { "id": "no-unrelated-calls", "description": "Do not change unrelated calls." },
    { "id": "old-calls-replaced", "description": "OldCall references are replaced." }
  ],
  "expectedPatterns": [
    {
      "id": "contract-call",
      "title": "Replace contract call",
      "description": "Replace OldCall with NewCall.",
      "find": { "snippet": "OldCall();" },
      "ensure": { "snippet": "NewCall is used instead of OldCall." }
    }
  ],
  "validationCommands": [
    { "id": "build", "description": "Builds the workspace after replacing the contract call.", "command": "dotnet build" }
  ],
  "execution": {
    "skills": [" migrate-files "],
    "subagents": ["build-fixer", "build-tester"],
    "mcpServers": ["source-index"]
  }
}
```
## revised contract
```json
{
  "name": "contract-authoring-contract",
  "goal": "Replace OldCall with NewCall using a contract.",
  "scope": {
    "authority": "Issue",
    "workspaceRoot": ".",
    "issues": {
      "imports": [
        {
          "id": "authoring-diagnostics",
          "importer": "csv",
          "path": "diagnostics.csv",
          "columns": { "file": "File", "startLine": "Line", "code": "Code", "message": "Message" }
        }
      ]
    }
  },
  "requirements": [
    { "id": "no-unrelated-calls", "description": "Do not change unrelated calls." },
    { "id": "old-calls-replaced", "description": "OldCall references are replaced." }
  ],
  "expectedPatterns": [
    {
      "id": "contract-call",
      "title": "Replace contract call",
      "description": "Replace OldCall with NewCall.",
      "find": { "snippet": "OldCall();" },
      "ensure": { "snippet": "NewCall is used instead of OldCall." }
    }
  ],
  "validationCommands": [
    { "id": "build", "description": "Builds the workspace after replacing the contract call.", "command": "dotnet build" },
    { "id": "test", "description": "Runs the test suite after revising the contract.", "command": "dotnet test" }
  ],
  "execution": {
    "skills": ["migrate-files"],
    "subagents": ["build-fixer", "build-tester"],
    "mcpServers": ["source-index"]
  }
}
```
## preview revised contract
```json
{
  "name": "contract-authoring-contract",
  "goal": "Replace OldCall with NewCall using a contract.",
  "scope": {
    "authority": "Issue",
    "workspaceRoot": ".",
    "issues": {
      "imports": [
        {
          "id": "authoring-diagnostics",
          "importer": "csv",
          "path": "diagnostics.csv",
          "columns": { "file": "File", "startLine": "Line", "code": "Code", "message": "Message" }
        }
      ]
    }
  },
  "requirements": [
    { "id": "no-unrelated-calls", "description": "Do not change unrelated calls." },
    { "id": "old-calls-replaced", "description": "OldCall references are replaced." },
    { "id": "dry-run-preview", "description": "Dry-run preview does not modify saved requirements." }
  ],
  "expectedPatterns": [
    {
      "id": "contract-call",
      "title": "Replace contract call",
      "description": "Replace OldCall with NewCall.",
      "find": { "snippet": "OldCall();" },
      "ensure": { "snippet": "NewCall is used instead of OldCall." }
    }
  ],
  "validationCommands": [
    { "id": "build", "description": "Builds the workspace after replacing the contract call.", "command": "dotnet build" },
    { "id": "test", "description": "Runs the test suite after revising the contract.", "command": "dotnet test" }
  ],
  "execution": {
    "skills": ["migrate-files"],
    "subagents": ["build-fixer", "build-tester"],
    "mcpServers": ["source-index"]
  }
}
```
## weak contract
```json
{
  "name": "Weak Contract",
  "goal": "Apply a transform that still needs concrete criteria.",
  "scope": { "authority": "Search" }
}
```
## saved contract
```json
{
  "name": "Saved Revision Contract",
  "goal": "Persist immutable revisions without running the transform.",
  "scope": { "authority": "Search", "workspaceRoot": "." }
}
```
## saved revised contract
```json
{
  "name": "saved-revision-contract",
  "goal": "Persist immutable revisions without running the transform.",
  "scope": { "authority": "Search", "workspaceRoot": "." },
  "requirements": [
    { "id": "no-unrelated-calls", "description": "Do not change unrelated calls." },
    { "id": "old-calls-replaced", "description": "OldCall references are replaced." }
  ],
  "expectedPatterns": [
    {
      "id": "contract-call",
      "title": "Replace contract call",
      "description": "Replace OldCall with NewCall.",
      "find": { "snippet": "OldCall();" },
      "ensure": { "snippet": "NewCall is used instead of OldCall." }
    }
  ],
  "validationCommands": [
    { "id": "build", "description": "Builds the workspace after replacing the contract call.", "command": "dotnet build" }
  ],
  "execution": {
    "skills": ["migrate-files"],
    "subagents": ["build-fixer", "build-tester"],
    "mcpServers": ["source-index"]
  }
}
```
## missing capabilities
```json
{ "succeeded": true }
```
## ambiguous capabilities
```json
{
  "succeeded": true,
  "skills": [
    { "name": "migrate-files", "invocationName": "plugin-a:migrate-files" },
    { "name": "migrate-files", "invocationName": "plugin-b:migrate-files" }
  ],
  "mcpServers": [
    { "name": "source-index", "invocationName": "source-index" }
  ],
  "subagents": [
    { "name": "build-fixer", "invocationName": "plugin-a:build-fixer" },
    { "name": "build-fixer", "invocationName": "plugin-b:build-fixer" },
    { "name": "build-tester", "invocationName": "plugin-a:build-tester" }
  ]
}
```
## available capabilities
```json
{
  "succeeded": true,
  "skills": [
    { "name": "migrate-files", "invocationName": "build-plugin:migrate-files" }
  ],
  "mcpServers": [
    { "name": "source-index", "invocationName": "source-index" }
  ],
  "mcpServerConfigs": {
    "source-index": { "type": "http", "url": "https://mcp.example.test" }
  },
  "subagents": [
    { "name": "build-fixer", "invocationName": "build-plugin:build-fixer" },
    { "name": "build-tester", "invocationName": "build-plugin:build-tester" }
  ]
}
```
## invalid contract UnsupportedContract
```json
{ "name": "unsupported-contract", "goal": "Unsupported contract.", "unknownContractField": true }
```
## invalid contract StaleScopeTargets
```json
{ "name": "stale-scope-targets", "goal": "Reject removed contract target selection.", "scope": { "authority": "search", "targets": ["all"] } }
```
## invalid contract StaleIssueFocusTargets
```json
{ "name": "stale-issue-focus-targets", "goal": "Reject removed issue target focus.", "scope": { "authority": "issue", "issues": { "selectors": [{ "importer": "csv", "path": "issues.csv", "columns": { "file": "file" } }], "focus": { "targets": ["api"] } } } }
```
## invalid contract EmptyExecution
```json
{ "name": "empty-execution", "goal": "Execution must approve at least one asset.", "execution": {} }
```
## invalid contract DuplicateExecutionSkill
```json
{ "name": "duplicate-execution-skill", "goal": "Execution skill names must be unique.", "execution": { "skills": ["migrate-code", "MIGRATE-CODE"] } }
```
## invalid contract WildcardExecutionSubagent
```json
{ "name": "wildcard-execution-subagent", "goal": "Execution subagents must be explicit.", "execution": { "subagents": ["*"] } }
```
## invalid contract WildcardExecutionMcpServer
```json
{ "name": "wildcard-execution-mcp-server", "goal": "Execution MCP servers must be explicit.", "execution": { "mcpServers": ["*"] } }
```
## invalid contract MissingForbidden
```json
{ "name": "missing-forbidden", "goal": "Unsupported forbidden pattern.", "forbiddenPatterns": [{ "id": "no-workaround", "title": "No workaround", "description": "Do not add the workaround." }] }
```
## invalid contract MissingRequirementDescription
```json
{ "name": "missing-requirement-description", "goal": "Missing requirement description.", "requirements": [{ "id": "missing-description" }] }
```
## invalid contract DuplicateRequirementId
```json
{ "name": "duplicate-requirement-id", "goal": "Duplicate requirement ids.", "requirements": [{ "id": "same-id", "description": "First requirement." }, { "id": "same-id", "description": "Second requirement." }] }
```
## invalid contract UnsupportedConstraints
```json
{ "name": "unsupported-constraints", "goal": "Unsupported constraints.", "constraints": [] }
```
## invalid contract UnsupportedAcceptanceCriteria
```json
{ "name": "unsupported-acceptance-criteria", "goal": "Unsupported acceptance criteria.", "acceptanceCriteria": [] }
```
## invalid contract DuplicatePatternId
```json
{ "name": "duplicate-pattern-id", "goal": "Duplicate ids.", "expectedPatterns": [{ "id": "same-id", "title": "Change", "description": "Change something.", "find": { "snippet": "Old" }, "ensure": { "snippet": "New" } }], "forbiddenPatterns": [{ "id": "same-id", "title": "Anti", "description": "Do not add Anti.", "forbid": { "snippet": "Anti" } }] }
```
## invalid contract ExpectedPatternMissingForms
```json
{ "name": "expected-pattern-missing-forms", "goal": "Expected pattern with no forms.", "expectedPatterns": [{ "id": "empty-pattern", "title": "Empty", "description": "No find or ensure form." }] }
```
## invalid contract PlaceholderNotInFindSnippet
```json
{ "name": "placeholder-not-in-find-snippet", "goal": "Placeholder must be a token in the find snippet.", "expectedPatterns": [{ "id": "placeholder-form", "title": "Placeholder", "description": "Placeholder not a token in the snippet.", "find": { "snippet": "OldCall(value);", "placeholders": ["missing"] } }] }
```
## invalid contract PlaceholderNotInEnsureSnippet
```json
{ "name": "placeholder-not-in-ensure-snippet", "goal": "Placeholder must be a token in the ensure snippet.", "expectedPatterns": [{ "id": "placeholder-form", "title": "Placeholder", "description": "Placeholder not a token in the ensure snippet.", "find": { "snippet": "OldCall(value);" }, "ensure": { "snippet": "NewCall(value);", "placeholders": ["missing"] } }] }
```
## invalid contract UnsupportedPreferred
```json
{ "name": "unsupported-preferred", "goal": "Unsupported preferred field.", "forbiddenPatterns": [{ "id": "no-workaround", "title": "No workaround", "description": "Do not add the workaround.", "preferred": { "description": "Fix the shared helper." }, "forbid": { "snippet": "Workaround" } }] }
```
## expected
```text
# Contract Create
create: Name=contract-authoring-contract, IdIsGuid=True, Ok=True, DryRun=False, Target=none, LastUsedContractRevision=none, HasContractDigest=True, Diagnostics=0, Patterns=1, Validations=1
  Next: compose transform inspect contract-authoring-contract --json
  Next: compose transform inspect contract-authoring-contract --section all --json
  Next: compose transform run contract-authoring-contract --dry-run --json
  Next: compose transform run contract-authoring-contract --accept-criteria --json
# Contract Create Preview
create: Name=contract-authoring-preview, IdIsGuid=False, Ok=True, DryRun=True, Target=none, LastUsedContractRevision=none, HasContractDigest=False, Diagnostics=0, Patterns=1, Validations=1
  Next: compose transform create --contract-file <path|-> --json
contract-authoring-contract: Diagnostics=0, Patterns=1, Validations=1, Targets=0
Instructions: # Goal Replace OldCall with NewCall using a contract. # Access - Allow external reads: true # Scope - Authority: issue - Workspace root: . - Issue imports: authoring-diagnostics (csv, path:diagnostics.csv) - Include nested repos: False - Include temp: False # Requirements - no-unrelated-calls: Do not change unrelated calls. - old-calls-replaced: OldCall references are replaced. # Expected Patterns - contract-call: Replace contract call - Replace OldCall with NewCall. # Validations - build: Builds the workspace after replacing the contract call. - dotnet build
  Pattern contract-call: Replace contract call
  Validation 1: Builds the workspace after replacing the contract call. => dotnet build
ContractName=contract-authoring-contract, ContractValidations=1
ContractHasIssues=True, Requirements=2
ContractExecutionSkills=migrate-files, Subagents=build-fixer,build-tester
# Contract Revise
revise: Name=contract-authoring-contract, IdIsGuid=True, Ok=True, DryRun=False, Target=contract, LastUsedContractRevision=none, HasContractDigest=True, Diagnostics=0, Patterns=1, Validations=2
  Next: compose transform inspect contract-authoring-contract --json
  Next: compose transform inspect contract-authoring-contract --section all --json
  Next: compose transform run contract-authoring-contract --dry-run --json
  Next: compose transform run contract-authoring-contract --accept-criteria --json
RevisedTargets=
ContractRevisions=LastUsed:0,Rows:0
# Contract Revise Preview
revise: Name=contract-authoring-contract, IdIsGuid=True, Ok=True, DryRun=True, Target=contract, LastUsedContractRevision=none, HasContractDigest=True, Diagnostics=0, Patterns=1, Validations=2
  Next: compose transform revise contract-authoring-contract --expected-digest <digest> --contract-file <path|-> --json
contract-authoring-contract: Diagnostics=0, Patterns=1, Validations=2, Targets=0
Instructions: # Goal Replace OldCall with NewCall using a contract. # Access - Allow external reads: true # Scope - Authority: issue - Workspace root: . - Issue imports: authoring-diagnostics (csv, path:diagnostics.csv) - Include nested repos: False - Include temp: False # Requirements - no-unrelated-calls: Do not change unrelated calls. - old-calls-replaced: OldCall references are replaced. # Expected Patterns - contract-call: Replace contract call - Replace OldCall with NewCall. # Validations - build: Builds the workspace after replacing the contract call. - dotnet build - test: Runs the test suite after revising the contract. - dotnet test
  Pattern contract-call: Replace contract call
  Validation 1: Builds the workspace after replacing the contract call. => dotnet build
  Validation 2: Runs the test suite after revising the contract. => dotnet test
# Weak Contract Create
create: Name=weak-contract, IdIsGuid=True, Ok=True, DryRun=False, Target=none, LastUsedContractRevision=none, HasContractDigest=True, Diagnostics=0, Patterns=0, Validations=0
  Next: compose transform inspect weak-contract --json
  Next: compose transform inspect weak-contract --section all --json
  Next: compose transform run weak-contract --dry-run --json
  Next: compose transform run weak-contract --accept-criteria --json
weak-contract: Diagnostics=0, Patterns=0, Validations=0, Targets=0
Instructions: # Goal Apply a transform that still needs concrete criteria. # Access - Allow external reads: true # Scope - Authority: search - Include nested repos: False - Include temp: False
# Saved Create
create: Name=saved-revision-contract, IdIsGuid=True, Ok=True, DryRun=False, Target=none, LastUsedContractRevision=none, HasContractDigest=True, Diagnostics=0, Patterns=0, Validations=0
  Next: compose transform inspect saved-revision-contract --json
  Next: compose transform inspect saved-revision-contract --section all --json
  Next: compose transform run saved-revision-contract --dry-run --json
  Next: compose transform run saved-revision-contract --accept-criteria --json
ContractRows=LastUsed:0,Rows:0
saved-revision-contract: IdIsGuid=True, CurrentStatus=Planned, Targets=0, Progress=0, Planned=0, Completed=0, Blocked=0, Readiness=ready, ReadyToRun=True, TargetStatus=0, LatestQueue=0
# Saved Revise
revise: Name=saved-revision-contract, IdIsGuid=True, Ok=True, DryRun=False, Target=contract, LastUsedContractRevision=none, HasContractDigest=True, Diagnostics=0, Patterns=1, Validations=1
  Next: compose transform inspect saved-revision-contract --json
  Next: compose transform inspect saved-revision-contract --section all --json
  Next: compose transform run saved-revision-contract --dry-run --json
  Next: compose transform run saved-revision-contract --accept-criteria --json
ContractRowsAfterRevise=LastUsed:0,Rows:0
# Revise Conflict
Exception: InvalidOperationException
Message: Contract changed. Inspect the current contract and reconcile your edit before saving.
# Preview Revision Conflict
Exception: InvalidOperationException
Message: Contract changed. Inspect the current contract and reconcile your edit before saving.
# Run Requires Confirmation
Message: Criteria must be acknowledged before running. Inspect readiness with `compose transform inspect <id> --json`, preview with `compose transform run <id> [--targets <selector>] --dry-run --json`, then rerun with `--accept-criteria`.
# Run Preview Missing Capabilities
Ok=True, DryRun=True, Selector=name:default, Pattern=all, Iteration=none, AcceptedCriteria=False, Diagnostics=4, Selected=1, Accepted=0, Skipped=1, Parallelism=1, Guidance=False, ReviewFeedback=0
  Diagnostic error: execution-skill-not-discoverable
  Diagnostic error: execution-subagent-not-discoverable
  Diagnostic error: execution-subagent-not-discoverable
  Diagnostic error: execution-mcp-server-not-discoverable
  default: WouldRun=True, Accepted=False, Started=False, Previous=Planned, Decision=none, Reason=Dry run: preflight diagnostics block execution.
  Next: compose transform inspect saved-revision-contract --json
  Next: compose transform revise saved-revision-contract --expected-digest <sha256> --contract-file <path|-> --dry-run --json
  Next: compose transform revise saved-revision-contract --expected-digest <sha256> --contract-file <path|-> --json
  execution-skill-not-discoverable: Skill `migrate-files` is selected by the contract but is not discoverable by the configured Copilot host. Suggestion=Check the skill name or configure skillDirectories or pluginDirectories in `.compose.settings.json`, then retry.
  execution-subagent-not-discoverable: Subagent `build-fixer` is selected by the contract but is not discoverable by the configured Copilot host. Suggestion=Check the subagent name or configure pluginDirectories in `.compose.settings.json`, then retry.
  execution-subagent-not-discoverable: Subagent `build-tester` is selected by the contract but is not discoverable by the configured Copilot host. Suggestion=Check the subagent name or configure pluginDirectories in `.compose.settings.json`, then retry.
  execution-mcp-server-not-discoverable: MCP server `source-index` is selected by the contract but is not discoverable by the configured Copilot host. Suggestion=Check the MCP server name in Copilot CLI or configure its plugin directory, then retry.
# Run Preview Ambiguous Capabilities
Ok=True, DryRun=True, Selector=name:default, Pattern=all, Iteration=none, AcceptedCriteria=False, Diagnostics=2, Selected=1, Accepted=0, Skipped=1, Parallelism=1, Guidance=False, ReviewFeedback=0
  Diagnostic error: execution-skill-ambiguous
  Diagnostic error: execution-subagent-ambiguous
  default: WouldRun=True, Accepted=False, Started=False, Previous=Planned, Decision=none, Reason=Dry run: preflight diagnostics block execution.
  Next: compose transform inspect saved-revision-contract --json
  Next: compose transform revise saved-revision-contract --expected-digest <sha256> --contract-file <path|-> --dry-run --json
  Next: compose transform revise saved-revision-contract --expected-digest <sha256> --contract-file <path|-> --json
  execution-skill-ambiguous: Skill `migrate-files` matches multiple configured plugins: `plugin-a:migrate-files`, `plugin-b:migrate-files`. Suggestion=Revise the contract to select one exact plugin-qualified skill name.
  execution-subagent-ambiguous: Subagent `build-fixer` matches multiple configured plugins: `plugin-a:build-fixer`, `plugin-b:build-fixer`. Suggestion=Revise the contract to select one exact plugin-qualified subagent name.
# Run Preview Available Capabilities
Ok=True, DryRun=True, Selector=name:default, Pattern=all, Iteration=none, AcceptedCriteria=False, Diagnostics=0, Selected=1, Accepted=1, Skipped=0, Parallelism=1, Guidance=False, ReviewFeedback=0
  default: WouldRun=True, Accepted=True, Started=False, Previous=Planned, Decision=none, Reason=Dry run: target would run.
  Next: compose transform inspect saved-revision-contract --json
  Next: compose transform run saved-revision-contract --targets name:default --accept-criteria --json
RunWithMissingCapabilities=InvalidOperationException: Transform iteration readiness check failed: Skill `migrate-files` is selected by the contract but is not discoverable by the configured Copilot host.
RunQueueIdAfterCapabilityBlock=none
ContractRowsAfterPreviews=LastUsed:0,Rows:0
saved-revision-contract: IdIsGuid=True, CurrentStatus=Planned, Targets=0, Progress=0, Planned=0, Completed=0, Blocked=0, Readiness=ready, ReadyToRun=True, TargetStatus=0, LatestQueue=0
DashboardLastUsedRevision=
# Contract Schema
Required=name,goal,scope.authority, ExecutionFields=access.allowExternalReads,access.deny,scope.authority,scope.issues,requirements,expectedPatterns,forbiddenPatterns,validationCommands,execution.skills,execution.subagents,execution.mcpServers
RequirementDescriptionField=Required user-approved rule, boundary, invariant, or done-state statement. Write each requirement once.
ValidationDescriptionField=Required explanation of what this validation checks or protects.
ExecutionSkillsField=Skill names approved for the root execution agent. Use a plugin-qualified name when run preflight reports a conflict. Empty or omitted disables custom skills.
ExecutionSubagentsField=Subagent names approved for delegation. Use a plugin-qualified name when run preflight reports a conflict. Empty or omitted disables subagents.
ExecutionMcpServersField=MCP server names approved for use. Empty or omitted disables MCP servers.
IssueImporters=csv
ExpectedPatternFindField=Current/source matcher to find. Shape depends on snippet and optional placeholders. Omit for insert-only patterns.
ExpectedPatternEnsureField=Final-state matcher that defines what concrete code, config, or text must be present after the transform. Shape depends on snippet and optional placeholders. Omit only for pure delete patterns.
ForbiddenPatternDescriptionField=Required explanation of the forbidden workaround and preferred guidance. Do not add a separate preferred field.
ForbiddenPatternForbidField=Required anti-pattern that must not be introduced where the optional find condition matches. Shape depends on snippet and optional placeholders.
Skeleton=short-kebab-case-name, HasIssues=False, HasExecution=False, Requirements=0, Patterns=0, ForbiddenPatterns=0, Validations=0
Example=short-kebab-case-name, HasIssues=False, Skills=2, Subagents=2, McpServers=1, Requirements=2, Patterns=3, ForbiddenPatterns=1, Validations=1, ValidationDescription=Builds the selected workspace to confirm the migrated code compiles.
ParsedExample=short-kebab-case-name, Skills=2, Subagents=2, McpServers=1, Patterns=3, ForbiddenPatterns=1
ExecutionSkillDiscovery=available-skill:True,missing-skill:False
ExecutionSkillCatalog=skill-catalog
ExecutionSubagentDiscovery=build-fixer:unknown
ExecutionMcpDiscovery=source-index:True,missing-server:False
CapabilityHooks=SkillAllowed:allow,QualifiedSkillAllowed:allow,SkillDenied:deny,SubagentAllowed:allow,ShortSubagentDenied:deny
RootOnlyTool=Root:allow,Child:deny
ExcludedTools=None:write_agent,skill,task,read_agent,list_agents,task_complete;Skills:write_agent,task,read_agent,list_agents,task_complete;Subagents:write_agent,skill;Both:write_agent
  Next: compose transform create --contract-file - --json
  Next: compose transform revise <id-or-name> --expected-digest <sha256> --contract-file - --json
  Next: compose transform inspect <id-or-name> --json
  Next: compose transform inspect <id-or-name> --section all --json
UnsupportedContract=Transform contract JSON is invalid: The JSON property 'unknownContractField' could not be mapped to any .NET member contained in type 'Compose.Transforms.TransformContract'.
StaleScopeTargets=Transform contract JSON is invalid: The JSON property 'targets' could not be mapped to any .NET member contained in type 'Compose.Transforms.TransformContractScope'.
StaleIssueFocusTargets=Transform contract JSON is invalid: The JSON property 'selectors' could not be mapped to any .NET member contained in type 'Compose.Transforms.TransformContractScope+TransformContractIssueScope'.
EmptyExecution=Transform contract `execution` must specify at least one skill, subagent, or MCP server.
DuplicateExecutionSkill=Transform contract `execution.skills` name `MIGRATE-CODE` is duplicated.
WildcardExecutionSubagent=Transform contract `execution.subagents` requires explicit names and does not support `*`.
WildcardExecutionMcpServer=Transform contract `execution.mcpServers` requires explicit names and does not support `*`.
MissingForbidden=Transform contract forbidden pattern `no-workaround` must specify `forbid`.
MissingRequirementDescription=Transform contract requirement 1 must specify `description`.
DuplicateRequirementId=Transform contract requirement id `same-id` is duplicated.
UnsupportedConstraints=Transform contract JSON is invalid: The JSON property 'constraints' could not be mapped to any .NET member contained in type 'Compose.Transforms.TransformContract'.
UnsupportedAcceptanceCriteria=Transform contract JSON is invalid: The JSON property 'acceptanceCriteria' could not be mapped to any .NET member contained in type 'Compose.Transforms.TransformContract'.
DuplicatePatternId=Transform contract pattern id `same-id` is duplicated.
ExpectedPatternMissingForms=Transform contract pattern `empty-pattern` must specify `find`, `ensure`, or both.
PlaceholderNotInFindSnippet=Transform contract pattern `placeholder-form` form `find` placeholder `missing` must occur as an identifier or literal in the snippet.
PlaceholderNotInEnsureSnippet=Transform contract pattern `placeholder-form` form `ensure` placeholder `missing` must occur as an identifier or literal in the snippet.
UnsupportedPreferred=Transform contract JSON is invalid: The JSON property 'preferred' could not be mapped to any .NET member contained in type 'Compose.Transforms.TransformContractForbiddenPattern'.
```
# Transform service database backed authoring
## scenario
```json
{ "operation": "database-authoring" }
```
## file workspace/.compose.project.json
```json
{}
```
## file workspace/Program.cs
```csharp
OldCall();
```
## database catalog
```json
{
  "targets": [
    {
      "id": "default",
      "path": "workspace"
    }
  ]
}
```
## database contract
```json
{
  "name": "Database Backed Contract",
  "goal": "Persist new transform state in SQLite.",
  "scope": {
    "authority": "search",
    "workspaceRoot": "."
  },
  "expectedPatterns": [
    {
      "id": "db-backed-call",
      "title": "Replace DB-backed call",
      "description": "Replace OldCall with NewCall.",
      "find": {
        "snippet": "OldCall();"
      },
      "ensure": {
        "snippet": "NewCall is used instead of OldCall."
      }
    }
  ],
  "validationCommands": [
    {
      "id": "build",
      "description": "Builds the workspace after persisting the transform in SQLite.",
      "command": "dotnet build"
    }
  ],
  "requirements": [
    {
      "id": "state-stored",
      "description": "Newly authored transform state is stored in SQLite."
    }
  ]
}
```
## contract edited goal
```text
Keep the next operation separate from the running contract.
```
## concurrent contract goals
```json
[
  "Save the first concurrent edit without changing the used snapshots.",
  "Save the second concurrent edit without changing the used snapshots."
]
```
## database runtime
```json
{
  "workerId": "target-runtime-test",
  "failureReason": "Target enrollment completed with manual review required.",
  "blocked": true,
  "timelineStartedAt": "2025-01-02T03:00:00Z"
}
```
## database pass
```json
{
  "observedAt": "2025-01-02T03:04:05Z",
  "hadChanges": true,
  "passSummary": "Applied DB-backed target change."
}
```
## source database current
```csharp
NewCall();
```
## database file evidence
```json
{
  "captureId": "database-current-diff",
  "source": "workspace-diff",
  "status": "captured",
  "changedFileCount": 1,
  "finalChangeCount": 1,
  "capturedAt": "2025-01-02T03:04:05Z",
  "changes": [
    {
      "ordinal": 0,
      "path": "Program.cs",
      "changeType": "Modified",
      "diff": "diff --git a/Program.cs b/Program.cs\n--- a/Program.cs\n+++ b/Program.cs\n@@ -1 +1 @@\n-OldCall();\n+NewCall();\n",
      "addedLineCount": 1,
      "deletedLineCount": 1,
      "evidenceStatus": "workspace-diff-delta"
    }
  ]
}
```
## database validation
```json
{
  "validationId": "build",
  "name": "dotnet build",
  "contractCommand": "dotnet build",
  "actualCommand": "dotnet build",
  "normalizedCommand": "dotnet build",
  "matchMethod": "exact",
  "status": "failed",
  "exitCode": 1,
  "startedAt": "2025-01-02T03:04:05Z",
  "completedAt": "2025-01-02T03:04:05Z",
  "durationMs": 0,
  "output": "Build failed.",
  "captureSource": "test"
}
```
## database decision
```json
{
  "decision": 1,
  "reason": "Needs manual review.",
  "tags": ["manual-review"]
}
```
## expected
```text
# DB-backed Create
create: Name=database-backed-contract, IdIsGuid=True, Ok=True, DryRun=False, Target=none, LastUsedContractRevision=none, HasContractDigest=True, Diagnostics=0, Patterns=1, Validations=1
  Next: compose transform inspect database-backed-contract --json
  Next: compose transform inspect database-backed-contract --section all --json
  Next: compose transform run database-backed-contract --dry-run --json
  Next: compose transform run database-backed-contract --accept-criteria --json
database-backed-contract: IdIsGuid=True, CurrentStatus=Planned, Targets=0, Progress=0, Planned=0, Completed=0, Blocked=0, Readiness=ready, ReadyToRun=True, TargetStatus=0, LatestQueue=0
DatabaseExists=True
LoadedContractName=database-backed-contract
LoadedHasIssues=False, Requirements=1
LoadedValidations=1
LoadedValidationDescription=Builds the workspace after persisting the transform in SQLite.
DatabaseContractHasDescription=True
DatabaseContractHasRequirements=True
SnapshotsBeforeUse=LastUsed:0,Rows:0
SnapshotOnFirstUse=1
EditDuringClaimKeepsRevision=1
RunningContractUnchanged=True
SavedContractChanged=True
# DB-backed Target Runtime
database-backed-contract: IdIsGuid=True, CurrentStatus=Blocked, Targets=1, Progress=0, Planned=0, Completed=0, Blocked=1, Readiness=blocked, ReadyToRun=False, TargetStatus=1, LatestQueue=3
  ReadinessBlocker transform-execution-needs-attention
default: Status=Blocked, Decision=Blocked, Passes=1, Changes=1, FailedValidations=1, Tags=manual-review
ReloadedAgentSession=none
ReloadedPasses=1
ReloadedSourceRevision=1
ReloadedChangedFiles=1
ReloadedValidations=1
ReloadedPatternInstances=1
ReloadedPatternOccurrences=1
ReloadedPatternStatuses=unresolved
RejectedStartup=InvalidOperationException:Contract changed while preparing the operation. Preview it again before starting.
SnapshotsAfterRejectedStartup=LastUsed:1,Rows:1
RejectedStartup=TransformReviewPublishedSnapshotChangedException:Published review snapshot no longer matches the completed queue iteration.
SnapshotsAfterRejectedStartup=LastUsed:1,Rows:1
SnapshotAfterEdit=2
UnchangedSnapshotReused=True
UsedSnapshots=LastUsed:2,Rows:2
FirstSnapshotUnchanged=True
ConcurrentSaves=Saved:1,Rejected:1
ConcurrentSaveRejected=Contract changed. Inspect the current contract and reconcile your edit before saving.
ConcurrentWinnerPersisted=True
SnapshotsAfterConcurrentSaves=LastUsed:2,Rows:2
```
# Transform service delete API contract
## scenario
```json
{
  "operation": "delete-api",
  "fixtureSeed": "service-contract-unblocked"
}
```
## delete input
```json
{
  "dryRun": true,
  "missingConfirmation": false,
  "confirmed": true
}
```
## expected
```text
# Delete preview
DryRun=True, Deleted=False, WouldDelete=True, CurrentStatus=Completed, Targets=3, ChangedFiles=3, Warning=This deletes saved Compose transform state only. It does not revert source file changes.
  Next: compose transform delete service-contract --yes --json
  Next: compose transform list --json
ExistsAfterPreview=True
# Missing confirmation
Exception: InvalidOperationException
Message: Deleting transform state requires --yes. Use --dry-run first to preview what would be deleted.
# Delete confirmed
DryRun=False, Deleted=True, WouldDelete=True, CurrentStatus=Completed, Targets=3, ChangedFiles=3, Warning=This deletes saved Compose transform state only. It does not revert source file changes.
  Next: compose transform list --json
ExistsAfterDelete=False
# Deleted transform lookup
Exception: FileNotFoundException
```
# Transform service read API contract
## scenario
```json
{
  "operation": "read-api",
  "eventKind": "agent.activity.changed",
  "targetId": "alpha-api",
  "fixtureSeed": "service-contract-blocked"
}
```
## activity event
```json
{
  "iterationId": 1,
  "targetId": "alpha-api",
  "summary": "Running focused validation."
}
```
## expected
```text
# List
service-contract: IdIsGuid=True, CurrentStatus=Blocked, Targets=3, Progress=66.67, Planned=0, Completed=2, Blocked=1, Readiness=blocked, ReadyToRun=False, TargetStatus=3, LatestQueue=0
  ReadinessBlocker transform-execution-needs-attention
# Status
service-contract: IdIsGuid=True, CurrentStatus=Blocked, Targets=3, Progress=66.67, Planned=0, Completed=2, Blocked=1, Readiness=blocked, ReadyToRun=False, TargetStatus=3, LatestQueue=0
  ReadinessBlocker transform-execution-needs-attention
LastEventMatches=True
# Targets
alpha-api: Status=Blocked, Decision=Blocked, CanResume=True, Changes=1, FailedValidations=1, Activity=Running focused validation
beta-worker: Status=Completed, Decision=Done, CanResume=False, Changes=1, FailedValidations=0, Activity=none
gamma-api: Status=Completed, Decision=Done, CanResume=False, Changes=1, FailedValidations=0, Activity=none
# Target Groups
1: Id=v1:decision:tag:package-map-28754858ffff, Selector=target-group:v1:decision:tag:package-map-28754858ffff, Title=Package Map, Basis=Execution decision `Blocked` includes tag `package-map`, TargetCount=1, Targets=alpha-api
# Observe
Operation=status, IdMatches=True, Targets=3, Groups=1, Events=4, LastSequence=4
Status=Blocked, Readiness=blocked
TargetStatuses=alpha-api:Blocked,beta-worker:Completed,gamma-api:Completed
TargetGroups=1:1:target-group:v1:decision:tag:package-map-28754858ffff
Event#1:evidence.validation.completed:alpha-api:dotnet test
Event#2:evidence.validation.completed:beta-worker:dotnet test
Event#3:evidence.validation.completed:gamma-api:dotnet test
Event#4:agent.activity.changed:alpha-api:Running focused validation
# Observe Target
Target=alpha-api, Status=Blocked, Decision=Blocked, ExecutionRevision=3, Events=2, LastSequence=4
TargetStatus=blocked, Changes=1, Validations=1
TargetEvent#1:evidence.validation.completed:dotnet test
TargetEvent#4:agent.activity.changed:Running focused validation
```
# Transform service run API contract
## scenario
```json
{
  "operation": "run-api",
  "fixtureSeed": "service-contract-unblocked"
}
```
## run selectors
```json
{
  "statusSelector": "status:completed",
  "nameSelector": "name:alpha-api",
  "patternSelector": "old-call",
  "regexSelector": "regex:.*-api$",
  "guidance": "Retry only safe targets.",
  "labelSelector": "label:canary",
  "unknownTargetGroupSelector": "target-group:v1:not-real:not-real:not-real-deadbeef0000",
  "badStatusSelector": "status:waiting",
  "badRegexSelector": "regex:(",
  "badPatternSelector": "missing-pattern"
}
```
## expected
```text
# Dry-iteration selector
Ok=True, DryRun=True, Selector=status:completed, Pattern=all, Iteration=none, AcceptedCriteria=False, Diagnostics=0, Selected=3, Accepted=3, Skipped=0, Parallelism=1, Guidance=False, ReviewFeedback=0
  alpha-api: WouldRun=True, Accepted=True, Started=False, Previous=Completed, Decision=Done, Reason=Dry run: target would run.
  beta-worker: WouldRun=True, Accepted=True, Started=False, Previous=Completed, Decision=Done, Reason=Dry run: target would run.
  gamma-api: WouldRun=True, Accepted=True, Started=False, Previous=Completed, Decision=Done, Reason=Dry run: target would run.
  Next: compose transform inspect service-contract --json
  Next: compose transform run service-contract --targets status:completed --accept-criteria --json
# Missing acceptance
Exception: InvalidOperationException
Message: Criteria must be acknowledged before running. Inspect readiness with `compose transform inspect <id> --json`, preview with `compose transform run <id> [--targets <selector>] --dry-run --json`, then rerun with `--accept-criteria`.
# Status selector
Ok=True, DryRun=False, Selector=status:completed, Pattern=all, Iteration=1, AcceptedCriteria=True, Diagnostics=0, Selected=3, Accepted=3, Skipped=0, Parallelism=1, Guidance=False, ReviewFeedback=0
  alpha-api: WouldRun=True, Accepted=True, Started=True, Previous=Completed, Decision=Done, Reason=Scripted contract fixture execution completed.
  beta-worker: WouldRun=True, Accepted=True, Started=True, Previous=Completed, Decision=Done, Reason=Scripted contract fixture execution completed.
  gamma-api: WouldRun=True, Accepted=True, Started=True, Previous=Completed, Decision=Done, Reason=Scripted contract fixture execution completed.
  Next: compose transform review service-contract --json
  Next: compose transform inspect service-contract --json
  Next: compose transform inspect service-contract --target-groups --json
  Next: compose transform inspect service-contract --section all --json
# Name selector
Ok=True, DryRun=True, Selector=name:alpha-api, Pattern=old-call, Iteration=none, AcceptedCriteria=False, Diagnostics=0, Selected=1, Accepted=1, Skipped=0, Parallelism=1, Guidance=False, ReviewFeedback=0
  alpha-api: WouldRun=True, Accepted=True, Started=False, Previous=Completed, Decision=Done, Reason=Dry run: target would run.
  Next: compose transform inspect service-contract --json
  Next: compose transform run service-contract --targets name:alpha-api --accept-criteria --json
# Regex selector
Ok=True, DryRun=True, Selector=regex:.*-api$, Pattern=all, Iteration=none, AcceptedCriteria=False, Diagnostics=0, Selected=2, Accepted=2, Skipped=0, Parallelism=1, Guidance=True, ReviewFeedback=0
  alpha-api: WouldRun=True, Accepted=True, Started=False, Previous=Completed, Decision=Done, Reason=Dry run: target would run.
  gamma-api: WouldRun=True, Accepted=True, Started=False, Previous=Completed, Decision=Done, Reason=Dry run: target would run.
  Next: compose transform inspect service-contract --json
  Next: compose transform run service-contract --targets regex:.*-api$ --accept-criteria --json
# Label selector
Ok=True, DryRun=True, Selector=label:canary, Pattern=all, Iteration=none, AcceptedCriteria=False, Diagnostics=0, Selected=2, Accepted=2, Skipped=0, Parallelism=1, Guidance=False, ReviewFeedback=0
  alpha-api: WouldRun=True, Accepted=True, Started=False, Previous=Completed, Decision=Done, Reason=Dry run: target would run.
  beta-worker: WouldRun=True, Accepted=True, Started=False, Previous=Completed, Decision=Done, Reason=Dry run: target would run.
  Next: compose transform inspect service-contract --json
  Next: compose transform run service-contract --targets label:canary --accept-criteria --json
# Target group selector
Ok=True, DryRun=True, Selector=target-group:v1:decision:tag:package-map-28754858ffff, Pattern=all, Iteration=none, AcceptedCriteria=False, Diagnostics=0, Selected=1, Accepted=1, Skipped=0, Parallelism=1, Guidance=False, ReviewFeedback=0
  alpha-api: WouldRun=True, Accepted=True, Started=False, Previous=Blocked, Decision=Blocked, Reason=Dry run: target would run.
  Next: compose transform inspect service-contract --json
  Next: compose transform run service-contract --targets target-group:v1:decision:tag:package-map-28754858ffff --accept-criteria --json
# Raw target group id selector
Ok=False, DryRun=True, Selector=v1:decision:tag:package-map-28754858ffff, Pattern=all, Iteration=none, AcceptedCriteria=False, Diagnostics=1, Selected=0, Accepted=0, Skipped=0, Parallelism=0, Guidance=False, ReviewFeedback=0
  Diagnostic error: invalid-target-selector
  Next: compose targets validate --json
  Next: compose targets list --json
  Next: compose transform run service-contract --targets <selector> --dry-run --json
# Unknown target group selector
Ok=False, DryRun=True, Selector=target-group:v1:not-real:not-real:not-real-deadbeef0000, Pattern=all, Iteration=none, AcceptedCriteria=False, Diagnostics=1, Selected=0, Accepted=0, Skipped=0, Parallelism=0, Guidance=False, ReviewFeedback=0
  Diagnostic error: unknown-target-group-selector
  Next: compose transform inspect service-contract --target-groups --json
# Bad status selector
Ok=False, DryRun=False, Selector=status:waiting, Pattern=all, Iteration=none, AcceptedCriteria=True, Diagnostics=1, Selected=0, Accepted=0, Skipped=0, Parallelism=0, Guidance=False, ReviewFeedback=0
  Diagnostic error: invalid-target-selector
  Next: compose targets validate --json
  Next: compose targets list --json
  Next: compose transform run service-contract --targets <selector> --dry-run --json
# Bad regex selector
Ok=False, DryRun=False, Selector=regex:(, Pattern=all, Iteration=none, AcceptedCriteria=True, Diagnostics=1, Selected=0, Accepted=0, Skipped=0, Parallelism=0, Guidance=False, ReviewFeedback=0
  Diagnostic error: invalid-target-selector
  Next: compose targets validate --json
  Next: compose targets list --json
  Next: compose transform run service-contract --targets <selector> --dry-run --json
# Bad pattern selector
Exception: InvalidOperationException
Message: Transform iteration readiness check failed: Pattern `missing-pattern` was not found in transform `service-contract`.
```
# Transform service run preflight patterns
## scenario
```json
{
  "operation": "run-preflight-patterns",
  "fixtureSeed": "service-contract-blocked"
}
```
## preflight input
```json
{ "targetSelector": "name:alpha-api" }
```
## delete patterns
```json
[
  {
    "id": "remove-old-hook",
    "title": "Remove old hook",
    "description": "Delete obsolete OldHook calls.",
    "find": {
      "snippet": "OldHook();"
    }
  }
]
```
## invalid replace patterns
```json
[
  {
    "id": "bad-replace",
    "title": "Bad replace",
    "description": "Invalid replacement with an empty ensure snippet.",
    "find": {
      "snippet": "OldHook();"
    },
    "ensure": {}
  }
]
```
## expected
```text
# Delete pattern dry run
Ok=True, DryRun=True, Selector=name:alpha-api, Pattern=all, Iteration=none, AcceptedCriteria=False, Diagnostics=0, Selected=1, Accepted=1, Skipped=0, Parallelism=1, Guidance=False, ReviewFeedback=0
  alpha-api: WouldRun=True, Accepted=True, Started=False, Previous=Blocked, Decision=Blocked, Reason=Dry run: target would run.
  Next: compose transform inspect service-contract --json
  Next: compose transform run service-contract --targets name:alpha-api --accept-criteria --json
DeleteOperation=delete
DeleteHasEnsureRuntimeForm=False
# Invalid replace contract
Exception: InvalidDataException
Message: Transform contract pattern `bad-replace` form `ensure` must specify `snippet`.
```
