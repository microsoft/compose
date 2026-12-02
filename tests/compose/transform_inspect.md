# Pipeline error signatures require an error marker
## scenario
```json
{ "operation": "pipeline-log-signatures" }
```
## name prefixes
```json
["one", "two"]
```
## name subjects
```json
["branch", "workflow"]
```
## outcomes
```json
["failed", "failed: timed out"]
```
## marked output
```json
["##[error] pipeline failed", "##[ERROR] pipeline timed out"]
```
## expected
```text
one+branch/failed=fallback/fallback/command-failed/unclassified-output, LowSpecificity=True
one+branch/failed: timed out=generic-environment/generic/environment-failure/timeout, LowSpecificity=True
one+workflow/failed=fallback/fallback/command-failed/unclassified-output, LowSpecificity=True
one+workflow/failed: timed out=generic-environment/generic/environment-failure/timeout, LowSpecificity=True
two+branch/failed=fallback/fallback/command-failed/unclassified-output, LowSpecificity=True
two+branch/failed: timed out=generic-environment/generic/environment-failure/timeout, LowSpecificity=True
two+workflow/failed=fallback/fallback/command-failed/unclassified-output, LowSpecificity=True
two+workflow/failed: timed out=generic-environment/generic/environment-failure/timeout, LowSpecificity=True
##[error] pipeline failed=ado-log/recognized/pipeline-error/ado-log-error, LowSpecificity=False
##[ERROR] pipeline timed out=ado-log/recognized/pipeline-error/ado-log-error, LowSpecificity=False
```
# Transform issue workset evidence ledger
## scenario
```json
{
  "operation": "issue-workset-ledger"
}
```
## fixture catalog
```json
{
  "targets": [
    { "id": "alpha-api", "path": "alpha-api" },
    { "id": "beta-worker", "path": "beta-worker" }
  ]
}
```
## fixture source alpha
```csharp
public class Alpha { public void M() { OldCall(); } }
```
## fixture source beta
```csharp
public class Beta { public void M() { OldCall(); } }
```
## fixture csv
```csv
File,Line,Code,Message
alpha-api/alpha.cs,1,OLD001,OldCall remains
alpha-api/alpha.cs,1,OLD002,Second diagnostic
beta-worker/beta.cs,1,OLD003,Beta diagnostic
```
## fixture issue scope
```json
{
  "authority": "Issue",
  "issues": {
    "imports": [
      {
        "id": "diagnostics",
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
  "include": ["**/*.cs"],
  "exclude": [],
  "includeNestedRepos": false,
  "includeTemp": false
}
```
## ledger csv
```csv
File,Line,Code,Message
alpha-api/alpha.cs,1,OLD001,OldCall remains
alpha-api/far.cs,5,OLD001,OldCall remains
alpha-api/truncated.cs,3,OLD003,Truncated seed remains
outside/missing.cs,9,OLD009,No target should not duplicate
```
## source far.cs
```csharp
public class Far { }
```
## source truncated.cs
```csharp
public class Truncated { }
```
## source extra.cs
```csharp
public class Extra { }
```
## run input
```json
{
  "firstSelector": "name:alpha-api",
  "acceptCriteria": true
}
```
## ledger pass
```json
{
  "observedAt": "2026-06-19T10:00:00Z",
  "passSummary": "Recorded seed-location file evidence."
}
```
## ledger file evidence
```json
{
  "captureId": "seed-file-evidence",
  "source": "workspace-diff",
  "status": "captured",
  "changedFileCount": 4,
  "finalChangeCount": 4,
  "capturedAt": "2026-06-19T10:00:00Z",
  "changes": [
    {
      "ordinal": 0,
      "path": "alpha.cs",
      "changeType": "Modified",
      "diffDigest": "alpha-diff",
      "hunksJson": "[{\"oldStart\":1,\"oldCount\":1,\"newStart\":1,\"newCount\":1,\"addedLineCount\":1,\"deletedLineCount\":1,\"addedLines\":[1],\"deletedLines\":[1]}]",
      "evidenceStatus": "workspace-diff-delta"
    },
    {
      "ordinal": 1,
      "path": "far.cs",
      "changeType": "Modified",
      "diffDigest": "far-diff",
      "hunksJson": "[{\"oldStart\":20,\"oldCount\":1,\"newStart\":20,\"newCount\":1,\"addedLineCount\":1,\"deletedLineCount\":1,\"addedLines\":[20],\"deletedLines\":[20]}]",
      "evidenceStatus": "workspace-diff-delta"
    },
    {
      "ordinal": 2,
      "path": "truncated.cs",
      "changeType": "Modified",
      "diffDigest": "truncated-diff",
      "evidenceStatus": "workspace-diff-delta"
    },
    {
      "ordinal": 3,
      "path": "extra.cs",
      "changeType": "Modified",
      "diff": "diff --git a/extra.cs b/extra.cs\n--- a/extra.cs\n+++ b/extra.cs\n@@ -1 +1 @@\n-public class Extra {  }\n+public class Extra { }\n",
      "diffDigest": "extra-diff",
      "hunksJson": "[{\"oldStart\":1,\"oldCount\":1,\"newStart\":1,\"newCount\":1,\"addedLineCount\":1,\"deletedLineCount\":1,\"addedLines\":[1],\"deletedLines\":[1]}]",
      "addedLineCount": 1,
      "deletedLineCount": 1,
      "evidenceStatus": "workspace-diff-delta"
    }
  ]
}
```
## ledger task context
```json
{
  "pass": 0,
  "focus": "Continue target execution."
}
```
## targetless evidence
```json
{
  "contractRevision": 1,
  "fileEvidenceCaptureId": "targetless-file-evidence",
  "executionRevision": 1
}
```
## targetless issue capture
```json
{
  "captureId": "targetless-issue-capture",
  "issueImportId": "diagnostics",
  "status": "captured",
  "issues": [
    {
      "targetId": null,
      "rowOrdinal": 99,
      "filePath": "outside/missing.cs",
      "startLine": 9,
      "endLine": 9,
      "code": "OLD009",
      "message": "No target should not duplicate",
      "inScope": false,
      "reason": "no-target-match"
    }
  ]
}
```
## ledger inspect request
```json
{ "kind": "all" }
```
## expected
```text
# evidence issues before file evidence
Rows=2, Resolved=0, Unresolved=0, Unverified=3, Attention=3
  Group=OLD001, Locations=2, Targets=1, Statuses=unverified
  Group=OLD003, Locations=1, Targets=1, Statuses=unverified
# evidence patterns before file evidence
Rows=1
  Pattern=compose:whitespace-only-change, Instances=0, Targets=0, Files=0, Locations=0, Statuses=, Provenance=
# issue evidence snapshot
Capture=captured, Target=alpha-api, Rows=3, Resolved=0, Unresolved=0, Diff=0, Review=3, Uncertain=0, Unverified=3
  Row#0: IssueRow=1, Status=unverified, Evidence=review, Certainty=unverified, File=alpha.cs, Span=1, Reason=pending-review
  Row#1: IssueRow=2, Status=unverified, Evidence=review, Certainty=unverified, File=far.cs, Span=5, Reason=pending-review
  Row#2: IssueRow=3, Status=unverified, Evidence=review, Certainty=unverified, File=truncated.cs, Span=3, Reason=pending-review
# issue evidence inspect
Capture=captured, Target=alpha-api, Rows=3, Resolved=0, Unresolved=0, Diff=0, Review=3, Uncertain=0, Unverified=3
  Row#0: IssueRow=1, Status=unverified, Evidence=review, Certainty=unverified, File=alpha.cs, Span=1, Reason=pending-review
  Row#1: IssueRow=2, Status=unverified, Evidence=review, Certainty=unverified, File=far.cs, Span=5, Reason=pending-review
  Row#2: IssueRow=3, Status=unverified, Evidence=review, Certainty=unverified, File=truncated.cs, Span=3, Reason=pending-review
EvidenceStates=unresolved:1,unverified:3
# evidence issues after file evidence
Rows=2, Resolved=0, Unresolved=0, Unverified=3, Attention=3
  Group=OLD001, Locations=2, Targets=1, Statuses=unverified
  Group=OLD003, Locations=1, Targets=1, Statuses=unverified
# evidence patterns after file evidence
Rows=1
  Pattern=compose:whitespace-only-change, Instances=1, Targets=1, Files=1, Locations=1, Statuses=resolved:1, Provenance=deterministic
PackageIssueCounts=Resolved:0, Unresolved:0, Diff:0, Review:3, Uncertain:0, Unverified:3
PackageIssueContextLines=5
PromptContainsIssueFindings=True
TargetlessIssueRows=0
```
# Transform issue workset iteration events
## scenario
```json
{
  "operation": "issue-workset-iterations"
}
```
## fixture catalog
```json
{
  "targets": [
    { "id": "alpha-api", "path": "alpha-api" },
    { "id": "beta-worker", "path": "beta-worker" }
  ]
}
```
## fixture source alpha
```csharp
public class Alpha { public void M() { OldCall(); } }
```
## fixture source beta
```csharp
public class Beta { public void M() { OldCall(); } }
```
## fixture csv
```csv
File,Line,Code,Message
alpha-api/alpha.cs,1,OLD001,OldCall remains
alpha-api/alpha.cs,1,OLD002,Second diagnostic
beta-worker/beta.cs,1,OLD003,Beta diagnostic
```
## fixture issue scope
```json
{
  "authority": "Issue",
  "issues": {
    "imports": [
      {
        "id": "diagnostics",
        "importer": "csv",
        "path": "diagnostics.csv",
        "columns": { "file": "File", "startLine": "Line", "code": "Code", "message": "Message" }
      }
    ]
  },
  "include": ["**/*.cs"]
}
```
## missing issue scope
```json
{
  "authority": "Issue",
  "issues": {
    "imports": [
      {
        "id": "diagnostics",
        "importer": "csv",
        "path": "missing.csv",
        "columns": { "file": "File", "startLine": "Line", "code": "Code", "message": "Message" }
      }
    ]
  },
  "include": ["**/*.cs"]
}
```
## scope request
```json
{ "kind": "scope" }
```
## run input
```json
{
  "firstSelector": "name:alpha-api",
  "secondSelector": "name:beta-worker",
  "failureSelector": "all",
  "acceptCriteria": true
}
```
## expected
```text
# inspect before run
Inspect: Ok=True, ScopeStatus=passed, EvidenceStateHasIssues=True:1
IssueCaptures=0, Diagnostics=issue-workset-not-materialized
IssueEvents=0
# first run
Ok=True, DryRun=False, Selector=name:alpha-api, Pattern=all, Iteration=1, AcceptedCriteria=True, Diagnostics=0, Selected=1, Accepted=1, Skipped=0, Parallelism=1, Guidance=False, ReviewFeedback=0
  alpha-api: WouldRun=True, Accepted=True, Started=True, Previous=Planned, Decision=none, Reason=none
  Next: compose transform review issue-workset-events --json
  Next: compose transform inspect issue-workset-events --json
  Next: compose transform inspect issue-workset-events --target-groups --json
  Next: compose transform inspect issue-workset-events --section all --json
# inspect after run
Inspect: Ok=True, ScopeStatus=passed, EvidenceStateHasIssues=True:3
IssueCaptures=1, Diagnostics=
  Capture diagnostics: Status=captured, Rows=3, IssueFiles=2, Issues=3, Error=none
IssueEvents=3
  iteration.issue.workset.started: Iteration=1, Category=execution, Severity=debug, Status=started, Target=, Reason=none
    Imports=, Captures=0, Locations=0, Files=0, FailedCaptures=0, FailedLocations=0, OutOfScope=0, Ambiguous=0, Unmatched=0
  iteration.issue.workset.completed: Iteration=1, Category=execution, Severity=debug, Status=passed, Target=, Reason=none
    Imports=diagnostics, Captures=1, Locations=3, Files=2, FailedCaptures=0, FailedLocations=0, OutOfScope=0, Ambiguous=0, Unmatched=0
  target.issue.workset.completed: Iteration=1, Category=execution, Severity=debug, Status=passed, Target=alpha-api, Reason=none
    Imports=diagnostics, Captures=1, Locations=2, Files=1, FailedCaptures=0, FailedLocations=0, OutOfScope=0, Ambiguous=0, Unmatched=0
# second run reuses issue workset
Ok=True, DryRun=False, Selector=name:beta-worker, Pattern=all, Iteration=2, AcceptedCriteria=True, Diagnostics=0, Selected=1, Accepted=1, Skipped=0, Parallelism=1, Guidance=False, ReviewFeedback=0
  beta-worker: WouldRun=True, Accepted=True, Started=True, Previous=Planned, Decision=none, Reason=none
  Next: compose transform review issue-workset-events --json
  Next: compose transform inspect issue-workset-events --json
  Next: compose transform inspect issue-workset-events --target-groups --json
  Next: compose transform inspect issue-workset-events --section all --json
IssueEvents=6
  iteration.issue.workset.started: Iteration=1, Category=execution, Severity=debug, Status=started, Target=, Reason=none
    Imports=, Captures=0, Locations=0, Files=0, FailedCaptures=0, FailedLocations=0, OutOfScope=0, Ambiguous=0, Unmatched=0
  iteration.issue.workset.completed: Iteration=1, Category=execution, Severity=debug, Status=passed, Target=, Reason=none
    Imports=diagnostics, Captures=1, Locations=3, Files=2, FailedCaptures=0, FailedLocations=0, OutOfScope=0, Ambiguous=0, Unmatched=0
  target.issue.workset.completed: Iteration=1, Category=execution, Severity=debug, Status=passed, Target=alpha-api, Reason=none
    Imports=diagnostics, Captures=1, Locations=2, Files=1, FailedCaptures=0, FailedLocations=0, OutOfScope=0, Ambiguous=0, Unmatched=0
  iteration.issue.workset.started: Iteration=2, Category=execution, Severity=debug, Status=started, Target=, Reason=none
    Imports=, Captures=0, Locations=0, Files=0, FailedCaptures=0, FailedLocations=0, OutOfScope=0, Ambiguous=0, Unmatched=0
  iteration.issue.workset.reused: Iteration=2, Category=execution, Severity=debug, Status=reused, Target=, Reason=none
    Imports=diagnostics, Captures=1, Locations=3, Files=2, FailedCaptures=0, FailedLocations=0, OutOfScope=0, Ambiguous=0, Unmatched=0
  target.issue.workset.completed: Iteration=2, Category=execution, Severity=debug, Status=passed, Target=beta-worker, Reason=none
    Imports=diagnostics, Captures=1, Locations=1, Files=1, FailedCaptures=0, FailedLocations=0, OutOfScope=0, Ambiguous=0, Unmatched=0
# missing issue import run
Exception=InvalidOperationException
MessageContainsPreflight=True
# missing issue import inspect
Inspect: Ok=False, ScopeStatus=passed, EvidenceStateHasIssues=True:1
IssueCaptures=1, Diagnostics=issue-import-not-found
  Capture diagnostics: Status=failed, Rows=0, IssueFiles=0, Issues=0, Error=issue-import-not-found
IssueEvents=2
  iteration.issue.workset.started: Iteration=1, Category=execution, Severity=debug, Status=started, Target=, Reason=none
    Imports=, Captures=0, Locations=0, Files=0, FailedCaptures=0, FailedLocations=0, OutOfScope=0, Ambiguous=0, Unmatched=0
  iteration.issue.workset.failed: Iteration=1, Category=execution, Severity=error, Status=failed, Target=, Reason=target-issue-workset-empty
    Imports=, Captures=0, Locations=0, Files=0, FailedCaptures=0, FailedLocations=0, OutOfScope=0, Ambiguous=0, Unmatched=0
```
# Transform review evidence surfaces stay consistent across targets
## scenario
```json
{
  "operation": "review-evidence-surfaces",
  "fixtureSeed": "service-contract-unblocked"
}
```
## surface request
```json
{ "kind": "all" }
```
## surface patterns
```json
[
  {
    "id": "old-call",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Replace OldCall invocations",
    "description": "Replace OldCall() with NewCall().",
    "globs": ["alpha.cs","beta.cs"],
    "find": {
      "kind": "regex",
      "pattern": "OldCall\\s*\\(",
      "example": "OldCall();"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "NewCall();"
    }
  },
  {
    "id": "gamma-old-call",
    "patternRole": "expected-pattern",
    "operation": "insert",
    "title": "Observe gamma OldCall",
    "description": "Exercise a changed line whose matching call has no attributable atomic fact.",
    "globs": ["gamma.cs"],
    "ensure": {
      "kind": "exact",
      "pattern": "OldCall();"
    }
  }
]
```
## source surface alpha-api
```csharp
public class Alpha { public void M() { Other(); OldCall(); } }
```
## surface file evidence alpha-api
```json
{
  "captureId": "surface-alpha",
  "source": "workspace-diff",
  "status": "captured",
  "changedFileCount": 1,
  "finalChangeCount": 1,
  "capturedAt": "2026-04-30T12:00:00Z",
  "changes": [
    {
      "ordinal": 0,
      "path": "alpha.cs",
      "changeType": "Modified",
      "diff": "diff --git a/alpha.cs b/alpha.cs\n--- a/alpha.cs\n+++ b/alpha.cs\n@@ -1 +1 @@\n-public class Alpha { public void M() { OldCall(); Other(); } }\n+public class Alpha { public void M() { Other(); OldCall(); } }\n",
      "addedLineCount": 1,
      "deletedLineCount": 1,
      "evidenceStatus": "workspace-diff-delta"
    }
  ]
}
```
## source surface beta-worker
```csharp
public class Beta { public void M() { NewCall(); } }
```
## surface file evidence beta-worker
```json
{
  "captureId": "surface-beta",
  "source": "workspace-diff",
  "status": "captured",
  "changedFileCount": 1,
  "finalChangeCount": 1,
  "capturedAt": "2026-04-30T12:00:00Z",
  "changes": [
    {
      "ordinal": 0,
      "path": "beta.cs",
      "changeType": "Modified",
      "diff": "diff --git a/beta.cs b/beta.cs\n--- a/beta.cs\n+++ b/beta.cs\n@@ -1 +1 @@\n-public class Beta { public void M() { OldCall(); } }\n+public class Beta { public void M() { NewCall(); } }\n",
      "addedLineCount": 1,
      "deletedLineCount": 1,
      "evidenceStatus": "workspace-diff-delta"
    }
  ]
}
```
## source surface gamma-api
```csharp
public class Gamma { public void M() { OldCall(); } public int Value => 2; }
```
## surface file evidence gamma-api
```json
{
  "captureId": "surface-gamma",
  "source": "workspace-diff",
  "status": "captured",
  "changedFileCount": 1,
  "finalChangeCount": 1,
  "capturedAt": "2026-04-30T12:00:00Z",
  "changes": [
    {
      "ordinal": 0,
      "path": "gamma.cs",
      "changeType": "Modified",
      "diff": "diff --git a/gamma.cs b/gamma.cs\n--- a/gamma.cs\n+++ b/gamma.cs\n@@ -1 +1 @@\n-public class Gamma { public void M() { OldCall(); } public int Value => 1; }\n+public class Gamma { public void M() { OldCall(); } public int Value => 2; }\n",
      "addedLineCount": 1,
      "deletedLineCount": 1,
      "evidenceStatus": "workspace-diff-delta"
    }
  ]
}
```
## expected
```text
# Surface counts
InspectTargets=3
StatusTargets=3
InspectSummary=Status:warning, Changes:3, FailedValidations:1, MissingValidations:3, UnresolvedPatterns:0, UnverifiedPatterns:2, ResolvedPatterns:1
# alpha-api
  Snapshot: SourceRevision=1, Changes=1, Validations=1, Failed=1, PatternInstances=1, PatternOccurrences=1
  Inspect: Status=Completed, Changes=1, Validations=2, Failed=1, Missing=1, Patterns=2, Unresolved=0, Unverified=1, Resolved=0
  Status: Status=Completed, Changes=1, Failed=1, Decision=Done
  Package: SourceRevision=1, Changes=1, Failed=1, PatternInstances=1
  InspectValidations=build:missing:unknown:exit=none; test:failed:current:exit=1
  InspectPatterns=old-call:unverified:ambiguous-attribution:occurrences=1
# beta-worker
  Snapshot: SourceRevision=1, Changes=1, Validations=1, Failed=0, PatternInstances=1, PatternOccurrences=2
  Inspect: Status=Completed, Changes=1, Validations=2, Failed=0, Missing=1, Patterns=2, Unresolved=0, Unverified=0, Resolved=1
  Status: Status=Completed, Changes=1, Failed=0, Decision=Done
  Package: SourceRevision=1, Changes=1, Failed=0, PatternInstances=1
  InspectValidations=build:missing:unknown:exit=none; test:passed:current:exit=0
  InspectPatterns=old-call:resolved:expected-produced:occurrences=2
# gamma-api
  Snapshot: SourceRevision=1, Changes=1, Validations=1, Failed=0, PatternInstances=1, PatternOccurrences=1
  Inspect: Status=Completed, Changes=1, Validations=2, Failed=0, Missing=1, Patterns=2, Unresolved=0, Unverified=1, Resolved=0
  Status: Status=Completed, Changes=1, Failed=0, Decision=Done
  Package: SourceRevision=1, Changes=1, Failed=0, PatternInstances=1
  InspectValidations=build:missing:unknown:exit=none; test:passed:current:exit=0
  InspectPatterns=gamma-old-call:unverified:fact-unavailable:occurrences=1
```
# Transform service inspect API contract
## scenario
```json
{
  "operation": "service-api",
  "fixtureSeed": "service-contract-blocked"
}
```
## inspect request
```json
{
  "targetSelector": "name:alpha-api",
  "patternSelector": "old-call"
}
```
## target group request
```json
{ "targetSelector": "$target-group" }
```
## limited target group request
```json
{
  "targetSelector": "$target-group",
  "evidenceClusterLimit": 2
}
```
## all target group request
```json
{
  "targetSelector": "$target-group",
  "evidenceClusters": "all"
}
```
## unknown target group request
```json
{ "targetSelector": "target-group:v1:not-real:not-real:not-real-deadbeef0000" }
```
## validation request
```json
{
  "targetSelector": "name:alpha-api",
  "kind": "validations"
}
```
## expected
```text
# Inspect
service-contract: Ok=True, Status=warning, Targets=1, Selector=name:alpha-api, Pattern=old-call
  Target alpha-api: Status=Blocked, Changes=1, Validations=2, Failed=1, Missing=1, Patterns=1
    Validation build: missing, Freshness=unknown
    Validation test: failed, Freshness=current
    Pattern old-call: Replace OldCall invocations, Instances=0, Unresolved=0, Unverified=0, Resolved=0
  Next: compose transform review service-contract --json
# Target group drill-down
service-contract: Ok=True, Status=warning, Targets=1, Selector=target-group:v1:decision:tag:package-map-28754858ffff, Pattern=all
  TargetGroup: Id=v1:decision:tag:package-map-28754858ffff, Title=Package Map, Count=1, Resolved=1, Coverage=complete, Homogeneity=homogeneous, Dominant=1
    Representatives=alpha-api
    EvidenceClusters: Membership=overlapping, Count=3, Truncated=False
    EvidenceClusterCoverage: Shown=3, Hidden=0, ClusteredTargets=1, ShownCovered=1, HiddenCovered=0, HiddenOnly=0
    HiddenClustersByKind=
    HiddenClustersBySpecificity=
      EvidenceCluster v2:validation-failed:10dcea9d42f0: Kind=validation-failed, Title=test validation failed: unclassified-output, Targets=1, Reps=alpha-api, Category=command-failed/unclassified-output, Specificity=medium, Rank=1, Shared=test/failed, exit 1, command-failed/unclassified-output, Recovery=inspect-validation-failure
        Signature Source=validation-output, Recognizer=fallback, Confidence=fallback, Category=command-failed, Reason=unclassified-output, Command=dotnet test, Validation=test, ExitCode=1, Fingerprint=dbf71b61f895d5e0
        SignatureSample=<n> failed validation
        SignaturePaths=alpha.cs
        Overlap NotCoveredByStronger=1, CoveredByStronger=0, Kinds=decision-outcome,validation-missing
        WhyShown=Validation evidence shared by 1 target, but the signature is less specific.
        SharedEvidence=test/failed, exit 1, command-failed/unclassified-output
        Coverage=Adds 1 target not covered by stronger evidence.
        ExplanationOverlap=Also overlaps decision-outcome, validation-missing.
        Interpretation=This cluster is based on failed-validation evidence, but the shared signature is broad.
        Validation=test/failed, ExitCode=1
        Basis=Validation `test` failed with exit code `1` and deterministic signature `command-failed/unclassified-output`.
        Output alpha-api: 1 failed validation
        Action inspect-validation-evidence: Inspect validation failure evidence, Confirm=False, Command=compose transform inspect service-contract --targets target-group:v1:decision:tag:package-map-28754858ffff --validation test --section validations --json
      EvidenceCluster v2:validation-missing:242a0f5be4c3: Kind=validation-missing, Title=Missing validation evidence: build, Targets=1, Reps=alpha-api, Category=evidence-gap/missing-validation-result, Specificity=weak, Rank=2, Shared=build/missing, Recovery=missing-evidence
        Signature Source=evidence-gap, Recognizer=fallback, Confidence=fallback, Category=evidence-gap, Reason=missing-validation-result, Command=dotnet build, Validation=build, ExitCode=none, Fingerprint=88d4cab9fb475171
        SignatureSample=missing persisted evidence
        Overlap NotCoveredByStronger=0, CoveredByStronger=1, Kinds=validation-failed,decision-outcome
        WhyShown=Missing validation evidence affects 1 target.
        SharedEvidence=build/missing
        Coverage=All targets are already covered by stronger evidence.
        ExplanationOverlap=Also overlaps validation-failed, decision-outcome.
        Interpretation=This cluster tracks missing build validation evidence; the target also appears in stronger validation-failed clusters.
        Validation=build/missing, ExitCode=none
        Basis=Validation `build` has no current persisted result.
        Action inspect-validation-evidence: Inspect validation evidence, Confirm=False, Command=compose transform inspect service-contract --targets target-group:v1:decision:tag:package-map-28754858ffff --validation build --section validations --json
      EvidenceCluster v2:decision-outcome:894e28d467bb: Kind=decision-outcome, Title=Execution decision: Blocked (decision-outcome/unclassified-outcome), Targets=1, Reps=alpha-api, Category=decision-outcome/unclassified-outcome, Specificity=weak, Rank=3, Shared=decision, decision-outcome/unclassified-outcome, Recovery=inspect-evidence
        Signature Source=decision-outcome, Recognizer=fallback, Confidence=fallback, Category=decision-outcome, Reason=unclassified-outcome, Command=none, Validation=none, ExitCode=none, Fingerprint=c5a6f921d602f467
        SignatureSample=need package mapping details.
        SignaturePaths=alpha.cs
        Overlap NotCoveredByStronger=0, CoveredByStronger=1, Kinds=validation-failed,validation-missing
        WhyShown=Decision outcome evidence shared by 1 target.
        SharedEvidence=decision, decision-outcome/unclassified-outcome
        Coverage=All targets are already covered by stronger evidence.
        ExplanationOverlap=Also overlaps validation-failed, validation-missing.
        Interpretation=This cluster tracks decision evidence; the target also appears in stronger validation-failed clusters.
        Basis=Execution decision `Blocked` includes tags `package-map` and deterministic signature `decision-outcome/unclassified-outcome`.
        Reason alpha-api: Need package mapping details.
        Files=alpha.cs
        Action inspect-evidence: Inspect representative evidence, Confirm=False, Command=compose transform inspect service-contract --targets target-group:v1:decision:tag:package-map-28754858ffff --section all --json
    Decisions=Blocked:1
    Tags=package-map:1
    Reason alpha-api: Need package mapping details.
    ValidationSummary build/missing: Targets=1, ExitCodes=, Reps=alpha-api
    ValidationSummary test/failed: Targets=1, ExitCodes=1:1, Reps=alpha-api
      Output alpha-api: 1 failed validation
    ChangedFiles: Targets=1, Files=1, Representatives=alpha.cs
    Patterns: Unresolved=0, Unverified=0, Resolved=0, Representatives=
  Target alpha-api: Status=Blocked, Changes=1, Validations=2, Failed=1, Missing=1, Patterns=1
    Validation build: missing, Freshness=unknown
    Validation test: failed, Freshness=current
    Pattern old-call: Replace OldCall invocations, Instances=0, Unresolved=0, Unverified=0, Resolved=0
  Next: compose transform review service-contract --json
# Limited target group drill-down
service-contract: Ok=True, Status=warning, Targets=1, Selector=target-group:v1:decision:tag:package-map-28754858ffff, Pattern=all
  TargetGroup: Id=v1:decision:tag:package-map-28754858ffff, Title=Package Map, Count=1, Resolved=1, Coverage=complete, Homogeneity=homogeneous, Dominant=1
    Representatives=alpha-api
    EvidenceClusters: Membership=overlapping, Count=3, Truncated=True
    EvidenceClusterCoverage: Shown=2, Hidden=1, ClusteredTargets=1, ShownCovered=1, HiddenCovered=1, HiddenOnly=0
    HiddenClustersByKind=decision-outcome:1
    HiddenClustersBySpecificity=weak:1
    HiddenRankRange=3-3
    EvidenceClusterNextAction inspect-all-evidence-clusters: Rationale=1 evidence clusters are hidden by compact output., Command=compose transform inspect service-contract --section all --targets target-group:v1:decision:tag:package-map-28754858ffff --evidence-clusters all --json
      EvidenceCluster v2:validation-failed:10dcea9d42f0: Kind=validation-failed, Title=test validation failed: unclassified-output, Targets=1, Reps=alpha-api, Category=command-failed/unclassified-output, Specificity=medium, Rank=1, Shared=test/failed, exit 1, command-failed/unclassified-output, Recovery=inspect-validation-failure
        Signature Source=validation-output, Recognizer=fallback, Confidence=fallback, Category=command-failed, Reason=unclassified-output, Command=dotnet test, Validation=test, ExitCode=1, Fingerprint=dbf71b61f895d5e0
        SignatureSample=<n> failed validation
        SignaturePaths=alpha.cs
        Overlap NotCoveredByStronger=1, CoveredByStronger=0, Kinds=decision-outcome,validation-missing
        WhyShown=Validation evidence shared by 1 target, but the signature is less specific.
        SharedEvidence=test/failed, exit 1, command-failed/unclassified-output
        Coverage=Adds 1 target not covered by stronger evidence.
        ExplanationOverlap=Also overlaps decision-outcome, validation-missing.
        Interpretation=This cluster is based on failed-validation evidence, but the shared signature is broad.
        Validation=test/failed, ExitCode=1
        Basis=Validation `test` failed with exit code `1` and deterministic signature `command-failed/unclassified-output`.
        Output alpha-api: 1 failed validation
        Action inspect-validation-evidence: Inspect validation failure evidence, Confirm=False, Command=compose transform inspect service-contract --targets target-group:v1:decision:tag:package-map-28754858ffff --validation test --section validations --json
      EvidenceCluster v2:validation-missing:242a0f5be4c3: Kind=validation-missing, Title=Missing validation evidence: build, Targets=1, Reps=alpha-api, Category=evidence-gap/missing-validation-result, Specificity=weak, Rank=2, Shared=build/missing, Recovery=missing-evidence
        Signature Source=evidence-gap, Recognizer=fallback, Confidence=fallback, Category=evidence-gap, Reason=missing-validation-result, Command=dotnet build, Validation=build, ExitCode=none, Fingerprint=88d4cab9fb475171
        SignatureSample=missing persisted evidence
        Overlap NotCoveredByStronger=0, CoveredByStronger=1, Kinds=validation-failed,decision-outcome
        WhyShown=Missing validation evidence affects 1 target.
        SharedEvidence=build/missing
        Coverage=All targets are already covered by stronger evidence.
        ExplanationOverlap=Also overlaps validation-failed, decision-outcome.
        Interpretation=This cluster tracks missing build validation evidence; the target also appears in stronger validation-failed clusters.
        Validation=build/missing, ExitCode=none
        Basis=Validation `build` has no current persisted result.
        Action inspect-validation-evidence: Inspect validation evidence, Confirm=False, Command=compose transform inspect service-contract --targets target-group:v1:decision:tag:package-map-28754858ffff --validation build --section validations --json
    Decisions=Blocked:1
    Tags=package-map:1
    Reason alpha-api: Need package mapping details.
    ValidationSummary build/missing: Targets=1, ExitCodes=, Reps=alpha-api
    ValidationSummary test/failed: Targets=1, ExitCodes=1:1, Reps=alpha-api
      Output alpha-api: 1 failed validation
    ChangedFiles: Targets=1, Files=1, Representatives=alpha.cs
    Patterns: Unresolved=0, Unverified=0, Resolved=0, Representatives=
  Target alpha-api: Status=Blocked, Changes=1, Validations=2, Failed=1, Missing=1, Patterns=1
    Validation build: missing, Freshness=unknown
    Validation test: failed, Freshness=current
    Pattern old-call: Replace OldCall invocations, Instances=0, Unresolved=0, Unverified=0, Resolved=0
  Next: compose transform review service-contract --json
# All evidence clusters target group drill-down
service-contract: Ok=True, Status=warning, Targets=1, Selector=target-group:v1:decision:tag:package-map-28754858ffff, Pattern=all
  TargetGroup: Id=v1:decision:tag:package-map-28754858ffff, Title=Package Map, Count=1, Resolved=1, Coverage=complete, Homogeneity=homogeneous, Dominant=1
    Representatives=alpha-api
    EvidenceClusters: Membership=overlapping, Count=3, Truncated=False
    EvidenceClusterCoverage: Shown=3, Hidden=0, ClusteredTargets=1, ShownCovered=1, HiddenCovered=0, HiddenOnly=0
    HiddenClustersByKind=
    HiddenClustersBySpecificity=
      EvidenceCluster v2:validation-failed:10dcea9d42f0: Kind=validation-failed, Title=test validation failed: unclassified-output, Targets=1, Reps=alpha-api, Category=command-failed/unclassified-output, Specificity=medium, Rank=1, Shared=test/failed, exit 1, command-failed/unclassified-output, Recovery=inspect-validation-failure
        Signature Source=validation-output, Recognizer=fallback, Confidence=fallback, Category=command-failed, Reason=unclassified-output, Command=dotnet test, Validation=test, ExitCode=1, Fingerprint=dbf71b61f895d5e0
        SignatureSample=<n> failed validation
        SignaturePaths=alpha.cs
        Overlap NotCoveredByStronger=1, CoveredByStronger=0, Kinds=decision-outcome,validation-missing
        WhyShown=Validation evidence shared by 1 target, but the signature is less specific.
        SharedEvidence=test/failed, exit 1, command-failed/unclassified-output
        Coverage=Adds 1 target not covered by stronger evidence.
        ExplanationOverlap=Also overlaps decision-outcome, validation-missing.
        Interpretation=This cluster is based on failed-validation evidence, but the shared signature is broad.
        Validation=test/failed, ExitCode=1
        Basis=Validation `test` failed with exit code `1` and deterministic signature `command-failed/unclassified-output`.
        Output alpha-api: 1 failed validation
        Action inspect-validation-evidence: Inspect validation failure evidence, Confirm=False, Command=compose transform inspect service-contract --targets target-group:v1:decision:tag:package-map-28754858ffff --validation test --section validations --json
      EvidenceCluster v2:validation-missing:242a0f5be4c3: Kind=validation-missing, Title=Missing validation evidence: build, Targets=1, Reps=alpha-api, Category=evidence-gap/missing-validation-result, Specificity=weak, Rank=2, Shared=build/missing, Recovery=missing-evidence
        Signature Source=evidence-gap, Recognizer=fallback, Confidence=fallback, Category=evidence-gap, Reason=missing-validation-result, Command=dotnet build, Validation=build, ExitCode=none, Fingerprint=88d4cab9fb475171
        SignatureSample=missing persisted evidence
        Overlap NotCoveredByStronger=0, CoveredByStronger=1, Kinds=validation-failed,decision-outcome
        WhyShown=Missing validation evidence affects 1 target.
        SharedEvidence=build/missing
        Coverage=All targets are already covered by stronger evidence.
        ExplanationOverlap=Also overlaps validation-failed, decision-outcome.
        Interpretation=This cluster tracks missing build validation evidence; the target also appears in stronger validation-failed clusters.
        Validation=build/missing, ExitCode=none
        Basis=Validation `build` has no current persisted result.
        Action inspect-validation-evidence: Inspect validation evidence, Confirm=False, Command=compose transform inspect service-contract --targets target-group:v1:decision:tag:package-map-28754858ffff --validation build --section validations --json
      EvidenceCluster v2:decision-outcome:894e28d467bb: Kind=decision-outcome, Title=Execution decision: Blocked (decision-outcome/unclassified-outcome), Targets=1, Reps=alpha-api, Category=decision-outcome/unclassified-outcome, Specificity=weak, Rank=3, Shared=decision, decision-outcome/unclassified-outcome, Recovery=inspect-evidence
        Signature Source=decision-outcome, Recognizer=fallback, Confidence=fallback, Category=decision-outcome, Reason=unclassified-outcome, Command=none, Validation=none, ExitCode=none, Fingerprint=c5a6f921d602f467
        SignatureSample=need package mapping details.
        SignaturePaths=alpha.cs
        Overlap NotCoveredByStronger=0, CoveredByStronger=1, Kinds=validation-failed,validation-missing
        WhyShown=Decision outcome evidence shared by 1 target.
        SharedEvidence=decision, decision-outcome/unclassified-outcome
        Coverage=All targets are already covered by stronger evidence.
        ExplanationOverlap=Also overlaps validation-failed, validation-missing.
        Interpretation=This cluster tracks decision evidence; the target also appears in stronger validation-failed clusters.
        Basis=Execution decision `Blocked` includes tags `package-map` and deterministic signature `decision-outcome/unclassified-outcome`.
        Reason alpha-api: Need package mapping details.
        Files=alpha.cs
        Action inspect-evidence: Inspect representative evidence, Confirm=False, Command=compose transform inspect service-contract --targets target-group:v1:decision:tag:package-map-28754858ffff --section all --json
    Decisions=Blocked:1
    Tags=package-map:1
    Reason alpha-api: Need package mapping details.
    ValidationSummary build/missing: Targets=1, ExitCodes=, Reps=alpha-api
    ValidationSummary test/failed: Targets=1, ExitCodes=1:1, Reps=alpha-api
      Output alpha-api: 1 failed validation
    ChangedFiles: Targets=1, Files=1, Representatives=alpha.cs
    Patterns: Unresolved=0, Unverified=0, Resolved=0, Representatives=
  Target alpha-api: Status=Blocked, Changes=1, Validations=2, Failed=1, Missing=1, Patterns=1
    Validation build: missing, Freshness=unknown
    Validation test: failed, Freshness=current
    Pattern old-call: Replace OldCall invocations, Instances=0, Unresolved=0, Unverified=0, Resolved=0
  Next: compose transform review service-contract --json
# Unknown target group selector
service-contract: Ok=False, Status=failed, Targets=0, Selector=target-group:v1:not-real:not-real:not-real-deadbeef0000, Pattern=all
  Diagnostic error: unknown-target-group-selector
  Next: compose transform inspect service-contract --target-groups --json
# Inspect validation evidence
service-contract: Ok=True, Status=warning, Targets=1, Selector=name:alpha-api, Pattern=all
  Target alpha-api: Status=Blocked, Changes=not loaded, Validations=2, Failed=1, Missing=1, Patterns=not loaded
    Validation build: missing, Freshness=unknown
    Validation test: failed, Freshness=current
  Next: compose transform review service-contract --json
ValidationJsonOmissions=Changes:True, Patterns:True, TargetChanges:True
ValidationSummaryComplete=Changes:1, Patterns:0/0/0
# Draft readiness
service-contract: IdIsGuid=True, CurrentStatus=Completed, Targets=3, Progress=100, Planned=0, Completed=3, Blocked=0, Readiness=completed, ReadyToRun=False, TargetStatus=3, LatestQueue=0
# Draft inspect remains evidence review
service-contract: Ok=True, Status=warning, Targets=1, Selector=name:alpha-api, Pattern=old-call
  Target alpha-api: Status=Completed, Changes=1, Validations=2, Failed=1, Missing=1, Patterns=1
    Validation build: missing, Freshness=unknown
    Validation test: failed, Freshness=current
    Pattern old-call: Replace OldCall invocations, Instances=0, Unresolved=0, Unverified=0, Resolved=0
  Next: compose transform review service-contract --json
```
# Transform validation inspect evidence states
## scenario
```json
{
  "operation": "validation-evidence-states"
}
```
## validation fixture
```json
{
  "goal": "Review validation evidence states.",
  "transformName": "validation-evidence-states",
  "noValidationGoal": "Review no validation contract.",
  "noValidationTransformName": "no-validation-evidence",
  "noValidationObservedAt": "2025-01-01T00:00:00Z",
  "noValidationPassSummary": "Execution finished without configured validations.",
  "passedTargetId": "passed",
  "passedFileName": "passed.cs",
  "failedTargetId": "failed",
  "failedFileName": "failed.cs",
  "missingTargetId": "missing",
  "missingFileName": "missing.cs",
  "staleTargetId": "stale",
  "staleFileName": "stale.cs",
  "validatedAfterCaptureTargetId": "validated-after-capture",
  "noValidationFileName": "no-validations.cs"
}
```
## validation catalog
```json
{
  "targets": [
    { "id": "passed", "path": "passed" },
    { "id": "failed", "path": "failed" },
    { "id": "missing", "path": "missing" },
    { "id": "stale", "path": "stale" },
    { "id": "validated-after-capture", "path": "validated-after-capture" }
  ]
}
```
## validation contract
```json
{
  "validations": [
    {
      "id": "build",
      "description": "Builds the workspace before contract checks.",
      "command": "dotnet build"
    }
  ],
  "requirements": [
    {
      "id": "validation-evidence-current",
      "description": "Validation evidence is current and successful."
    }
  ]
}
```
## validation inspect request
```json
{ "kind": "validations" }
```
## validation after capture observation
```json
{
  "sourceRevision": 1,
  "validationId": "build",
  "name": "dotnet build",
  "contractCommand": "dotnet build",
  "actualCommand": "dotnet build",
  "normalizedCommand": "dotnet build",
  "matchMethod": "exact",
  "status": "passed",
  "exitCode": 0,
  "startedAt": "2025-01-01T00:00:01Z",
  "completedAt": "2025-01-01T00:00:01Z",
  "durationMs": 0,
  "output": "Build succeeded.",
  "captureSource": "test"
}
```
## validation after capture pass
```json
{
  "observedAt": "2025-01-01T00:00:02Z",
  "hadChanges": true,
  "passSummary": "Execution finished: file evidence recorded after validation."
}
```
## validation after capture evidence
```json
{
  "captureId": "validated-after-capture-evidence",
  "source": "workspace-diff",
  "status": "captured",
  "changedFileCount": 1,
  "finalChangeCount": 1,
  "capturedAt": "2025-01-01T00:00:00Z",
  "changes": [
    {
      "ordinal": 0,
      "path": "validated-after-capture.cs",
      "changeType": "Modified",
      "evidenceStatus": "workspace-diff-delta",
      "reasonCode": "workspace-diff-new-or-changed"
    }
  ]
}
```
## no validation catalog
```json
{
  "targets": [
    { "id": "no-validations", "path": "no-validations" }
  ]
}
```
## no validation inspect request
```json
{ "kind": "validations" }
```
## expected
```text
# configured validations
Summary: Status=warning, Missing=2, Failed=1
Validations: Status=failed, Freshness=stale, Total=5, Passed=2, Failed=1, Missing=2, Authority=shell-validation
Diagnostics=
  failed: build:failed:current:exit=1
  missing: build:missing:unknown:exit=none
  passed: build:passed:current:exit=0
  stale: build:missing:stale:exit=0
  validated-after-capture: build:passed:current:exit=0
# failed
SourceRevision=1
ProjectionCount=1
  Projection build: SourceRevision=1, Pass=none, Status=failed, Passed=False, Exit=1, Match=exact, Command=dotnet build
  Raw build: Status=failed, Exit=1, Match=exact, Source=test, Pass=null, SourceRevision=1, Command=dotnet build
# missing
SourceRevision=1
ProjectionCount=0
  Raw none
# passed
SourceRevision=1
ProjectionCount=1
  Projection build: SourceRevision=1, Pass=none, Status=passed, Passed=True, Exit=0, Match=exact, Command=dotnet build
  Raw build: Status=passed, Exit=0, Match=exact, Source=test, Pass=null, SourceRevision=1, Command=dotnet build
# stale
SourceRevision=2
ProjectionCount=1
  Projection build: SourceRevision=1, Pass=none, Status=passed, Passed=True, Exit=0, Match=exact, Command=dotnet build
  Raw build: Status=passed, Exit=0, Match=exact, Source=test, Pass=null, SourceRevision=1, Command=dotnet build
# validated-after-capture
SourceRevision=1
ProjectionCount=1
  Projection build: SourceRevision=1, Pass=none, Status=passed, Passed=True, Exit=0, Match=exact, Command=dotnet build
  Raw build: Status=passed, Exit=0, Match=exact, Source=test, Pass=null, SourceRevision=1, Command=dotnet build
# no validations configured
Summary: Status=passed, Missing=0, Failed=0
Validations: Status=passed, Freshness=current, Total=0, Passed=0, Failed=0, Missing=0, Authority=derived
Diagnostics=
  no-validations: none
```
