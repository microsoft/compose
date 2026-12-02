# Review refinement does not present an old summary after failure
## scenario
```json
{ "operation": "refinement-workflow", "fixtureSeed": "queue-service", "fileName": "alpha.cs", "targetSelector": "all", "excludeTarget": false, "failSummary": true, "checkFeedback": true, "checkLifecycle": false }
```
## source current
```csharp
public class Alpha { int Count; void M() { NewCall(); } }
```
## diff current
```diff
diff --git a/alpha.cs b/alpha.cs
--- a/alpha.cs
+++ b/alpha.cs
@@ -1 +1 @@
-public class Alpha { void M() { OldCall(); } }
+public class Alpha { int Count; void M() { NewCall(); } }
```
## requests
```json
[{ "includeCurrentGrouping": true, "includeCurrentObservations": true }]
```
## captured validations
```json
[{ "sourceRevision": 1, "validationId": "build", "name": "Captured build check", "contractCommand": "dotnet build", "command": "dotnet build", "passed": true, "exitCode": 0, "output": "Captured check passed" }]
```
## refinement instructions
```text
Focus on counters.

Keep the current observations.
```
## invalid instructions
```json
"Reject\u0000this"
```
## classification report
```json
{ "proposedGroupKey": "counter-behavior", "proposedGroupLabel": "Counter behavior", "proposedGroupDescription": "Counter changes", "changeLabel": "Added count", "rationale": "The code adds a count field" }
```
## hierarchy report
```json
[{ "semanticGroupId": "semantic-group:counter-behavior", "isRoot": true }]
```
## summary report
```json
{ "summary": "Review focuses on counters.", "observations": [] }
```
## failure text
```text
Authored summary failure
```
## changed catalog
```json
{ "targets": [] }
```
## expected
```text
SeedSessions=3; PromptInputsSeparated=True
Grouping=True; Observations=True; GroupingHints=True; ObservationHints=True
InputsRoundTripped=True; InputsRetainedAfterPublication=True
InstructionFormattingAccepted=True; UnsupportedControlsRejected=True; InstructionsPreserved=True
NewIteration=True; SemanticItems=2; TargetClaimed=False; SelectionPreserved=True; ScopePreserved=True; ContractPreserved=True; TerminalPublicationBlocked=True
Sessions=3; PromptInputsSeparated=True; PendingRecovered=False; ReplacementAccepted=False; EarlySummaryClaimed=False; ActiveRecovered=False
RevisionChanged=True; StaleChildrenRejected=True; StaleFeedbackRejected=True; SummaryInvalidated=True; SummaryPresent=False
SameIteration=False; EvidenceUnchanged=True; SourceUnchanged=True
FeedbackBlockedWithChangedCatalog=True
```

# Review refinement reconsiders captured evidence with selected context
## scenario
```json
{ "operation": "refinement-workflow", "fixtureSeed": "queue-service", "fileName": "alpha.cs", "targetSelector": "regex:^(alpha-api|beta-worker)$", "excludeTarget": true, "excludedTarget": "beta-worker", "failSummary": false, "checkFeedback": false, "checkLifecycle": true, "model": "gpt-6.1-sol", "reasoningEffort": "high" }
```
## source current
```csharp
public class Alpha { int Value; void M() { NewCall(); } }
```
## diff current
```diff
diff --git a/alpha.cs b/alpha.cs
--- a/alpha.cs
+++ b/alpha.cs
@@ -1 +1 @@
-public class Alpha { void M() { OldCall(); } }
+public class Alpha { int Value; void M() { NewCall(); } }
```
## requests
```json
[
  { "includeCurrentGrouping": true, "includeCurrentObservations": true },
  { "includeCurrentGrouping": true, "includeCurrentObservations": false },
  { "includeCurrentGrouping": false, "includeCurrentObservations": true },
  { "includeCurrentGrouping": false, "includeCurrentObservations": false }
]
```
## refinement instructions
```text
Focus on behavior.

Keep the current groups and observations where relevant.
```
## captured validations
```json
[{ "sourceRevision": 1, "validationId": "build", "name": "Captured build check", "contractCommand": "dotnet build", "command": "dotnet build", "passed": true, "exitCode": 0, "output": "Captured check passed" }]
```
## invalid instructions
```json
"Reject\u0000this"
```
## classification report
```json
{ "proposedGroupKey": "focused-behavior", "proposedGroupLabel": "Focused behavior", "proposedGroupDescription": "Behavior changes", "changeLabel": "Updated behavior", "rationale": "The code adds a field" }
```
## hierarchy report
```json
[{ "semanticGroupId": "semantic-group:focused-behavior", "isRoot": true }]
```
## summary report
```json
{ "summary": "Review focuses on behavior.", "observations": [] }
```
## changed catalog
```json
{ "targets": [] }
```
## edited goal
```text
Edited contract for the next execution, not the captured review.
```
## expected
```text
SeedSessions=3; PromptInputsSeparated=True
Grouping=True; Observations=True; GroupingHints=True; ObservationHints=True
InputsRoundTripped=True; InputsRetainedAfterPublication=True
InstructionFormattingAccepted=True; UnsupportedControlsRejected=True; InstructionsPreserved=True
NewIteration=True; SemanticItems=2; TargetClaimed=False; SelectionPreserved=True; ScopePreserved=True; ContractPreserved=True; TerminalPublicationBlocked=True
Sessions=3; PromptInputsSeparated=True; PendingRecovered=False; ReplacementAccepted=False; EarlySummaryClaimed=False; ActiveRecovered=False
RevisionChanged=True; StaleChildrenRejected=True; StaleFeedbackRejected=True; SummaryInvalidated=True; SummaryPresent=True
SameIteration=False; EvidenceUnchanged=True; SourceUnchanged=True
Grouping=True; Observations=False; GroupingHints=True; ObservationHints=False
InputsRoundTripped=True; InputsRetainedAfterPublication=True
InstructionFormattingAccepted=True; UnsupportedControlsRejected=True; InstructionsPreserved=True
NewIteration=True; SemanticItems=2; TargetClaimed=False; SelectionPreserved=True; ScopePreserved=True; ContractPreserved=True; TerminalPublicationBlocked=True
Sessions=3; PromptInputsSeparated=True; PendingRecovered=False; ReplacementAccepted=False; EarlySummaryClaimed=False; ActiveRecovered=False
RevisionChanged=True; StaleChildrenRejected=True; StaleFeedbackRejected=True; SummaryInvalidated=True; SummaryPresent=True
SameIteration=False; EvidenceUnchanged=True; SourceUnchanged=True
Grouping=False; Observations=True; GroupingHints=False; ObservationHints=True
InputsRoundTripped=True; InputsRetainedAfterPublication=True
InstructionFormattingAccepted=True; UnsupportedControlsRejected=True; InstructionsPreserved=True
NewIteration=True; SemanticItems=2; TargetClaimed=False; SelectionPreserved=True; ScopePreserved=True; ContractPreserved=True; TerminalPublicationBlocked=True
Sessions=3; PromptInputsSeparated=True; PendingRecovered=False; ReplacementAccepted=False; EarlySummaryClaimed=False; ActiveRecovered=False
RevisionChanged=True; StaleChildrenRejected=True; StaleFeedbackRejected=True; SummaryInvalidated=True; SummaryPresent=True
SameIteration=False; EvidenceUnchanged=True; SourceUnchanged=True
Grouping=False; Observations=False; GroupingHints=False; ObservationHints=False
InputsRoundTripped=True; InputsRetainedAfterPublication=True
InstructionFormattingAccepted=True; UnsupportedControlsRejected=True; InstructionsPreserved=True
NewIteration=True; SemanticItems=2; TargetClaimed=False; SelectionPreserved=True; ScopePreserved=True; ContractPreserved=True; TerminalPublicationBlocked=True
Sessions=3; PromptInputsSeparated=True; PendingRecovered=False; ReplacementAccepted=False; EarlySummaryClaimed=False; ActiveRecovered=False
RevisionChanged=True; StaleChildrenRejected=True; StaleFeedbackRejected=True; SummaryInvalidated=True; SummaryPresent=True
SameIteration=False; EvidenceUnchanged=True; SourceUnchanged=True
PublicEntryOk=True; PublicEntrySessions=3; StartedAfterQueueEvent=True; PublicEntryIteration=6; PublicEntryState=completed; ContractReused=True; ContextReused=True
IterationCount=6; SelectedTargets=2; ExecutionCountersUnchanged=True
SelectedModel=gpt-6.1-sol; SelectedReasoning=high
AbandonedRecovered=True; AbandonedState=failed; RecoveryEvidenceUnchanged=True
CanceledIteration=8; CanceledState=canceled; CancellationEvidenceUnchanged=True; QueueClaims=0
NextNormalAccepted=True; NextNormalIteration=9; TargetJobs=3; NewContractCaptured=True; ValidationStateReset=True; SourceStillUnchanged=True
```

# Transform evidence assessment deterministic status matrix
## scenario
```json
{ "operation": "assessment-status" }
```
## contract assessment run
```json
{
  "evidenceAssessmentId": "assessment_pattern_instances",
  "requirementSetId": "requirement_set_pattern_instances",
  "inputHash": "input-pattern-instances",
  "transformId": "transform-pattern-instances", "targetId": "default", "reviewBatchSize": 2
}
```
## contract patterns
```json
[
  { "id": "source-removed", "patternRole": "expected-pattern", "operation": "delete", "title": "Source removed", "description": "Old code was removed.", "find": { "kind": "regex", "pattern": "OldMethod\\s*\\(", "example": "OldMethod();" } },
  { "id": "source-remains", "patternRole": "expected-pattern", "operation": "delete", "title": "Source remains", "description": "Old code remains.", "find": { "kind": "regex", "pattern": "OldCall\\s*\\(", "example": "OldCall();" } },
  { "id": "expected-produced", "patternRole": "expected-pattern", "operation": "insert", "title": "Expected produced", "description": "New code exists.", "globs": ["**/*.cs"], "ensure": { "kind": "exact", "pattern": "NewMethod();" } },
  { "id": "expected-missing", "patternRole": "expected-pattern", "operation": "replace", "title": "Expected missing", "description": "Expected code is missing.", "globs": ["**/*.cs"], "find": { "kind": "regex", "pattern": "OldMissing\\s*\\(", "example": "OldMissing();" }, "ensure": { "kind": "exact", "pattern": "MissingMethod();" } },
  {
    "id": "forbidden-introduced", "title": "Forbidden introduced", "description": "Forbidden code was introduced.", "patternRole": "forbidden-pattern",
    "globs": ["**/*.cs"],
    "find": { "kind": "regex", "pattern": "OldCall\\s*\\(", "example": "OldCall();" },
    "forbid": { "kind": "regex", "pattern": "ForbiddenAlias", "example": "ForbiddenAlias" }
  },
  { "id": "matcher-failed", "patternRole": "expected-pattern", "operation": "delete", "title": "Matcher failed", "description": "Pattern matching failed.", "find": { "kind": "regex", "pattern": "BrokenCall\\s*\\(", "example": "BrokenCall();" } }
]
```
## pattern instances
```json
[
  {
    "instanceId": "instance-source-removed", "patternId": "source-removed", "status": "resolved", "reason": "source-removed", "filePath": "file1.cs", "editKey": "edit-source-removed",
    "occurrences": [
      { "occurrenceId": "occurrence-source-removed", "patternId": "source-removed", "formName": "find", "formRole": "source", "side": "old", "filePath": "file1.cs", "startLine": 2, "startColumn": 5, "endLine": 2, "endColumn": 16, "editKey": "edit-source-removed", "selectedFactId": "fact-source-removed" }
    ]
  },
  {
    "instanceId": "instance-source-remains", "patternId": "source-remains", "status": "unresolved", "reason": "source-remains", "filePath": "file1.cs", "editKey": "edit-source-remains",
    "occurrences": [
      { "occurrenceId": "occurrence-source-remains-old", "patternId": "source-remains", "formName": "find", "formRole": "source", "side": "old", "filePath": "file1.cs", "startLine": 3, "startColumn": 5, "endLine": 3, "endColumn": 13, "editKey": "edit-source-remains", "selectedFactId": "fact-source-remains" },
      { "occurrenceId": "occurrence-source-remains-new", "patternId": "source-remains", "formName": "find", "formRole": "source", "side": "new", "filePath": "file1.cs", "startLine": 3, "startColumn": 5, "endLine": 3, "endColumn": 13, "editKey": "edit-source-remains", "selectedFactId": "fact-source-remains" }
    ]
  },
  {
    "instanceId": "instance-expected-produced", "patternId": "expected-produced", "status": "resolved", "reason": "expected-produced", "filePath": "file1.cs", "editKey": "edit-expected-produced",
    "occurrences": [
      { "occurrenceId": "occurrence-expected-produced", "patternId": "expected-produced", "formName": "ensure", "formRole": "target", "side": "new", "filePath": "file1.cs", "startLine": 4, "startColumn": 5, "endLine": 4, "endColumn": 17, "editKey": "edit-expected-produced", "selectedFactId": "fact-expected-produced" }
    ]
  },
  {
    "instanceId": "instance-expected-missing", "patternId": "expected-missing", "status": "unresolved", "reason": "expected-missing", "filePath": "file1.cs", "editKey": "edit-expected-missing",
    "occurrences": [
      { "occurrenceId": "occurrence-expected-missing", "patternId": "expected-missing", "formName": "find", "formRole": "source", "side": "old", "filePath": "file1.cs", "startLine": 5, "startColumn": 5, "endLine": 5, "endColumn": 16, "editKey": "edit-expected-missing", "selectedFactId": "fact-expected-missing" }
    ]
  },
  {
    "instanceId": "instance-forbidden-introduced", "patternId": "forbidden-introduced", "status": "unresolved", "reason": "forbidden-introduced", "filePath": "file1.cs", "editKey": "edit-forbidden-introduced",
    "occurrences": [
      { "occurrenceId": "occurrence-forbidden-introduced", "patternId": "forbidden-introduced", "formName": "forbid", "formRole": "forbidden", "side": "new", "filePath": "file1.cs", "startLine": 6, "startColumn": 5, "endLine": 6, "endColumn": 19, "editKey": "edit-forbidden-introduced", "selectedFactId": "fact-forbidden-introduced" }
    ]
  },
  { "instanceId": "instance-matcher-failed", "patternId": "matcher-failed", "status": "unverified", "reason": "matcher-failed", "filePath": "file1.cs", "editKey": null, "occurrences": [] }
]
```
## expected
```text
EvidenceAssessment:
  EvidenceAssessmentId=assessment_<id>
  RequirementSetId=requirement_set_<id>
  InputHash=sha256:<hash>
  Status=completed
  Counts=Resolved:2, Unresolved:3, Unverified:1, Rejected:0
  Requirement 1: expected-missing/find Status=unresolved, Basis=deterministic, Reason=expected-missing, Instance=instance-expected-missing
  Requirement 2: expected-produced/ensure Status=resolved, Basis=deterministic, Reason=expected-produced, Instance=instance-expected-produced
  Requirement 3: forbidden-introduced/forbid Status=unresolved, Basis=deterministic, Reason=forbidden-introduced, Instance=instance-forbidden-introduced
  Requirement 4: matcher-failed/ Status=unverified, Basis=deterministic, Reason=matcher-failed, Instance=instance-matcher-failed
  Requirement 5: source-remains/find Status=unresolved, Basis=deterministic, Reason=source-remains, Instance=instance-source-remains
  Requirement 6: source-removed/find Status=resolved, Basis=deterministic, Reason=source-removed, Instance=instance-source-removed
  ReviewRequest=review_<id>, Count=1, Reason=explain-unverified-pattern-evidence, Status=scheduled
ScheduledReviewRequirements=1
```
# Transform evidence assessment review scheduling and claim validation
## scenario
```json
{ "operation": "assessment-scheduling" }
```
## contract assessment
```json
{
  "evidenceAssessmentId": "assessment_pattern_validation",
  "requirementSetId": "requirement_set_pattern_validation",
  "inputHash": "input-pattern-validation",
  "requirements": [
    { "requirementId": "req_source", "patternInstanceId": "instance-source", "patternId": "deterministic-source", "patternRole": "expected-pattern", "form": "find", "formRole": "source", "capability": "review", "status": "unverified", "reason": "ambiguous-attribution", "basis": "review-unverified" },
    { "requirementId": "req_target", "patternInstanceId": "instance-target", "patternId": "deterministic-source", "patternRole": "expected-pattern", "form": "ensure", "formRole": "target", "capability": "review", "status": "unverified", "reason": "fact-unavailable", "basis": "review-unverified" },
    { "requirementId": "req_forbidden", "patternInstanceId": "instance-forbidden", "patternId": "deterministic-forbidden", "patternRole": "forbidden-pattern", "form": "forbid", "formRole": "forbidden", "capability": "review", "status": "unverified", "reason": "ambiguous-attribution", "basis": "review-unverified" }
  ],
  "reviewRequests": [
    {
      "requestId": "review_pattern_validation",
      "evidenceAssessmentId": "assessment_pattern_validation",
      "inputHash": "input-pattern-validation",
      "requirementIds": ["req_forbidden", "req_source", "req_target"],
      "reason": "explain-unverified-pattern-evidence"
    }
  ]
}
```
## evidence current diff
```json
{ "filePath": "file1.cs", "changeType": "Modified", "diffDigest": "sha256:current" }
```
## contract application
```json
{ "queueItemId": "queue-review", "queueAttempt": 1, "pass": 1 }
```
## diff current
```diff
@@ -1,2 +1,3 @@
-Old pattern
-Old helper
+New helper
+Intervening context
+Forbidden workaround
```
## claims review
```json
[
  { "claimId": "valid-added", "requirementId": "req_forbidden", "status": "violated", "evidenceSpans": [{ "diffId": "$current", "anchors": ["R3"] }] },
  { "claimId": "valid-added-range", "requirementId": "req_forbidden", "status": "violated", "evidenceSpans": [{ "diffId": "$current", "anchors": ["R1", "R2", "R3"] }] },
  { "claimId": "valid-sparse-anchors", "requirementId": "req_forbidden", "status": "violated", "evidenceSpans": [{ "diffId": "$current", "anchors": ["R1", "R3"] }], "rationale": "Sparse grounding can cite separated changed-line anchors." },
  { "claimId": "valid-mixed-side-anchors", "requirementId": "req_forbidden", "status": "violated", "evidenceSpans": [{ "diffId": "$current", "anchors": ["L2", "R1"] }] },
  {
    "claimId": "valid-broad-explicit",
    "requirementIds": ["req_forbidden", "req_source", "req_target"],
    "status": "satisfied",
    "observations": [
      { "requirementId": "req_forbidden", "basis": "diff", "evidenceSpan": { "diffId": "$current", "anchors": ["L1", "R1"] } },
      { "requirementId": "req_source", "basis": "after", "evidenceSpan": { "diffId": "$current", "anchors": ["R3"] } }
    ],
    "rationale": "Explicitly enumerated semantic grounding covers all requested requirements."
  },
  { "claimId": "valid-removed-range", "requirementId": "req_forbidden", "status": "violated", "evidenceSpans": [{ "diffId": "$current", "anchors": ["L1", "L2"] }] },
  { "claimId": "bad-missing-diff-id", "requirementId": "req_forbidden", "status": "violated", "evidenceSpans": [{ "anchors": ["R3"] }] },
  { "claimId": "bad-unknown-diff-id", "requirementId": "req_forbidden", "status": "violated", "evidenceSpans": [{ "diffId": "diff:missing", "anchors": ["R3"] }] },
  { "claimId": "bad-missing-anchor", "requirementId": "req_forbidden", "status": "violated", "evidenceSpans": [{ "diffId": "$current", "anchors": [] }] },
  { "claimId": "bad-unknown-anchor", "requirementId": "req_forbidden", "status": "violated", "evidenceSpans": [{ "diffId": "$current", "anchors": ["R99"] }] },
  {
    "claimId": "bad-second-span-anchor",
    "requirementId": "req_forbidden",
    "status": "violated",
    "evidenceSpans": [
      { "diffId": "$current", "anchors": ["R3"] },
      { "diffId": "$current", "anchors": ["R99"] }
    ]
  }
]
```
## expected
```text
ReviewEvidenceAssessment:
  EvidenceAssessmentId=assessment_<id>
  RequirementSetId=requirement_set_<id>
  InputHash=sha256:<hash>
  Status=completed
  Counts=Resolved:0, Unresolved:0, Unverified:3, Rejected:5
  Requirement 1: deterministic-source/find Status=unverified, Basis=review-validated, Reason=ambiguous-attribution, Instance=instance-source
  Requirement 2: deterministic-source/ensure Status=unverified, Basis=review-validated, Reason=fact-unavailable, Instance=instance-target
  Requirement 3: deterministic-forbidden/forbid Status=unverified, Basis=review-validated, Reason=ambiguous-attribution, Instance=instance-forbidden
  ReviewRequest=review_<id>, Count=3, Reason=explain-unverified-pattern-evidence, Status=completed
Claims:
  bad-missing-anchor: Status=violated, Validation=rejected, Reason=missing-anchor, Scope=req_<id>, DiffId=diff:<id>, Anchors=, File=, Side=, Quote=, Spans=1, Observations=
  bad-missing-diff-id: Status=violated, Validation=rejected, Reason=missing-diff-id, Scope=req_<id>, DiffId=, Anchors=R3, File=, Side=, Quote=, Spans=1, Observations=
  bad-second-span-anchor: Status=violated, Validation=rejected, Reason=span-2-unknown-anchor, Scope=req_<id>, DiffId=diff:<id>, Anchors=R3,R99, File=file1.cs, Side=added, Quote=+Forbidden workaround, Spans=2, Observations=
  bad-unknown-anchor: Status=violated, Validation=rejected, Reason=unknown-anchor, Scope=req_<id>, DiffId=diff:<id>, Anchors=R99, File=, Side=, Quote=, Spans=1, Observations=
  bad-unknown-diff-id: Status=violated, Validation=rejected, Reason=unknown-diff-id, Scope=req_<id>, DiffId=diff:<id>, Anchors=R3, File=, Side=, Quote=, Spans=1, Observations=
  valid-added: Status=violated, Validation=accepted, Reason=none, Scope=req_<id>, DiffId=diff:<id>, Anchors=R3, File=file1.cs, Side=added, Quote=+Forbidden workaround, Spans=1, Observations=
  valid-added-range: Status=violated, Validation=accepted, Reason=none, Scope=req_<id>, DiffId=diff:<id>, Anchors=R1,R2,R3, File=file1.cs, Side=added, Quote=+New helper\n+Intervening context\n+Forbidden workaround, Spans=1, Observations=
  valid-broad-explicit: Status=satisfied, Validation=accepted, Reason=none, Scope=req_<id>,req_<id>,req_<id>, DiffId=diff:<id>, Anchors=L1,R1,R3, File=file1.cs, Side=mixed, Quote=-Old pattern\n+New helper, Spans=2, Observations=req_<id>:diff:file1.cs:1:-Old pattern\n+New helper;req_<id>:after:file1.cs:3:+Forbidden workaround
  valid-mixed-side-anchors: Status=violated, Validation=accepted, Reason=none, Scope=req_<id>, DiffId=diff:<id>, Anchors=L2,R1, File=file1.cs, Side=mixed, Quote=-Old helper\n+New helper, Spans=1, Observations=
  valid-removed-range: Status=violated, Validation=accepted, Reason=none, Scope=req_<id>, DiffId=diff:<id>, Anchors=L1,L2, File=file1.cs, Side=removed, Quote=-Old pattern\n-Old helper, Spans=1, Observations=
  valid-sparse-anchors: Status=violated, Validation=accepted, Reason=none, Scope=req_<id>, DiffId=diff:<id>, Anchors=R1,R3, File=file1.cs, Side=added, Quote=+New helper\n+Forbidden workaround, Spans=1, Observations=
AssessmentAndReviewEvents=5
review.claim.rejected: Category=review, Severity=warning, Status=rejected, Target=default, Summary=Rejected invalid pattern review claim, Reason=missing-diff-id
review.claim.rejected: Category=review, Severity=warning, Status=rejected, Target=default, Summary=Rejected invalid pattern review claim, Reason=unknown-diff-id
review.claim.rejected: Category=review, Severity=warning, Status=rejected, Target=default, Summary=Rejected invalid pattern review claim, Reason=missing-anchor
review.claim.rejected: Category=review, Severity=warning, Status=rejected, Target=default, Summary=Rejected invalid pattern review claim, Reason=unknown-anchor
review.claim.rejected: Category=review, Severity=warning, Status=rejected, Target=default, Summary=Rejected invalid pattern review claim, Reason=span-2-unknown-anchor
AfterRepairBudget:
  bad-missing-anchor: Status=unverified, Validation=none, Reason=none, Spans=0
  bad-missing-diff-id: Status=unverified, Validation=none, Reason=none, Spans=0
  bad-second-span-anchor: Status=unverified, Validation=none, Reason=none, Spans=0
  bad-unknown-anchor: Status=unverified, Validation=none, Reason=none, Spans=0
  bad-unknown-diff-id: Status=unverified, Validation=none, Reason=none, Spans=0
```
# Transform evidence requirement compilation matrix
## scenario
```json
{ "operation": "assessment-compilation" }
```
## contract compilation
```json
{ "assessmentId": "assessment_matrix" }
```
## contract patterns
```json
[
  {
    "id": "replace-regex",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Replace regex",
    "description": "Replace old calls.",
    "find": { "kind": "regex", "pattern": "OldCall\\s*\\(", "example": "OldCall();" },
    "ensure": { "kind": "exact", "pattern": "NewCall();", "example": "NewCall();" }
  },
  {
    "id": "delete-regex",
    "patternRole": "expected-pattern",
    "operation": "delete",
    "title": "Delete regex",
    "description": "Delete old calls.",
    "find": { "kind": "regex", "pattern": "DeleteMe\\s*\\(", "example": "DeleteMe();" }
  },
  {
    "id": "insert-regex",
    "patternRole": "expected-pattern",
    "operation": "insert",
    "title": "Insert regex",
    "description": "Insert new calls.",
    "ensure": { "kind": "exact", "pattern": "InsertedCall();", "example": "InsertedCall();" }
  },
  {
    "id": "forbidden-regex",
    "title": "Forbidden regex",
    "description": "Forbidden regex",
    "patternRole": "forbidden-pattern",
    "globs": ["**/*.cs"],
    "find": { "kind": "regex", "pattern": "OldCall\\s*\\(", "example": "OldCall();" },
    "forbid": { "kind": "regex", "pattern": "ForbiddenAlias", "example": "ForbiddenAlias" }
  }
]
```
## pattern instances
```json
[
  {
    "instanceId": "instance-replace-regex", "patternId": "replace-regex", "status": "resolved", "reason": "expected-produced", "filePath": "src/replace.cs", "editKey": "edit-replace",
    "occurrences": [
      { "occurrenceId": "occurrence-replace-old", "patternId": "replace-regex", "formName": "find", "formRole": "source", "side": "old", "filePath": "src/replace.cs", "startLine": 4, "startColumn": 5, "endLine": 4, "endColumn": 13, "editKey": "edit-replace", "selectedFactId": "fact-replace" },
      { "occurrenceId": "occurrence-replace-new", "patternId": "replace-regex", "formName": "ensure", "formRole": "target", "side": "new", "filePath": "src/replace.cs", "startLine": 4, "startColumn": 5, "endLine": 4, "endColumn": 15, "editKey": "edit-replace", "selectedFactId": "fact-replace" }
    ]
  },
  {
    "instanceId": "instance-delete-regex", "patternId": "delete-regex", "status": "resolved", "reason": "source-removed", "filePath": "src/delete.cs", "editKey": "edit-delete",
    "occurrences": [
      { "occurrenceId": "occurrence-delete", "patternId": "delete-regex", "formName": "find", "formRole": "source", "side": "old", "filePath": "src/delete.cs", "startLine": 7, "startColumn": 5, "endLine": 7, "endColumn": 14, "editKey": "edit-delete", "selectedFactId": "fact-delete" }
    ]
  },
  {
    "instanceId": "instance-insert-regex", "patternId": "insert-regex", "status": "resolved", "reason": "expected-produced", "filePath": "src/insert.cs", "editKey": "edit-insert",
    "occurrences": [
      { "occurrenceId": "occurrence-insert", "patternId": "insert-regex", "formName": "ensure", "formRole": "target", "side": "new", "filePath": "src/insert.cs", "startLine": 9, "startColumn": 5, "endLine": 9, "endColumn": 20, "editKey": "edit-insert", "selectedFactId": "fact-insert" }
    ]
  },
  {
    "instanceId": "instance-forbidden-regex", "patternId": "forbidden-regex", "status": "unresolved", "reason": "forbidden-introduced", "filePath": "src/forbidden.cs", "editKey": "edit-forbidden",
    "occurrences": [
      { "occurrenceId": "occurrence-forbidden", "patternId": "forbidden-regex", "formName": "forbid", "formRole": "forbidden", "side": "new", "filePath": "src/forbidden.cs", "startLine": 11, "startColumn": 5, "endLine": 11, "endColumn": 19, "editKey": "edit-forbidden", "selectedFactId": "fact-forbidden" }
    ]
  }
]
```
## expected
```text
Requirements=4
1: Instance=instance-delete-regex, Pattern=delete-regex, Role=expected-pattern, Form=find, FormRole=source, Expected=absent, Kind=regex, Capability=regex, Status=resolved, Question=Explain pattern instance `instance-delete-regex` for `delete-regex`.
2: Instance=instance-forbidden-regex, Pattern=forbidden-regex, Role=forbidden-pattern, Form=forbid, FormRole=forbidden, Expected=absent, Kind=regex, Capability=regex, Status=unresolved, Question=Explain pattern instance `instance-forbidden-regex` for `forbidden-regex`.
3: Instance=instance-insert-regex, Pattern=insert-regex, Role=expected-pattern, Form=ensure, FormRole=target, Expected=present, Kind=exact, Capability=regex, Status=resolved, Question=Explain pattern instance `instance-insert-regex` for `insert-regex`.
4: Instance=instance-replace-regex, Pattern=replace-regex, Role=expected-pattern, Form=find, FormRole=source, Expected=absent, Kind=regex, Capability=regex, Status=resolved, Question=Explain pattern instance `instance-replace-regex` for `replace-regex`.
```
# Transform execution pattern assessment uses complete current diff
## scenario
```json
{ "operation": "execution-pattern-assessment" }
```
## contract execution
```json
{ "branch": "feature/cumulative-pattern-assessment", "baseBranch": "main", "pass": 2, "patternId": "replace-alpha" }
```
## contract patterns
```json
[
  {
    "id": "replace-alpha",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Replace Alpha",
    "description": "Replace the Alpha method.",
    "find": { "kind": "exact", "pattern": "OldAlpha" },
    "ensure": { "kind": "exact", "pattern": "NewAlpha" }
  }
]
```
## source file1 before
```csharp
public class A { public void OldAlpha() { } }
```
## source file1 after
```csharp
public class A { public void NewAlpha() { } }
```
## source file2 before
```csharp
public class B { public void OldBeta() { } }
```
## source file2 after
```csharp
public class B { public void NewBeta() { } }
```
## expected
```text
PassDeltaFiles=file2.cs
PatternInstances=1
resolved:expected-produced:File=file1.cs,Edit=/Zs/DomurHNCk2RkrhrIZqegkpyJt8nyPygVJwvCgx0=
  find/source:old:1:30-1:38:Fact=dbdf47c0a43cdc270610
  ensure/target:new:1:30-1:38:Fact=dbdf47c0a43cdc270610
```
# Transform issue review anchor tool repair and diff sides
## scenario
```json
{ "operation": "anchor-repair" }
```
## contract review
```json
{ "evidenceCaptureId": "issue_evidence_anchor_tool", "branch": "feature/issue-review-anchors" }
```
## issues input
```json
{
  "captureId": "issues_anchor_tool",
  "issueImportId": "clang",
  "source": "test",
  "capturedAt": "2026-05-05T12:30:00Z",
  "issues": [
    { "rowOrdinal": 1, "issueId": "paste:first", "fingerprint": "fp-paste-first", "filePath": "src/macros.h", "startLine": 10, "endLine": 10, "code": "-Winvalid-token-paste", "message": "invalid token paste", "inScope": true },
    { "rowOrdinal": 2, "issueId": "paste:second", "fingerprint": "fp-paste-second", "filePath": "src/macros.h", "startLine": 11, "endLine": 11, "code": "-Winvalid-token-paste", "message": "invalid token paste", "inScope": true },
    { "rowOrdinal": 3, "issueId": "paste:third", "fingerprint": "fp-paste-third", "filePath": "src/macros.h", "startLine": 10, "endLine": 10, "code": "-Winvalid-token-paste", "message": "invalid token paste", "inScope": true }
  ]
}
```
## evidence files
```json
{
  "captureId": "file_anchor_tool",
  "capturedAt": "2026-05-05T12:30:00Z",
  "changes": [
    { "ordinal": 1, "path": "src/macros.h", "changeType": "Modified", "diffDigest": "sha256:macros", "addedLineCount": 2, "deletedLineCount": 2, "hunksJson": "[{\"oldStart\":10,\"oldLines\":2,\"newStart\":10,\"newLines\":2,\"deletedLines\":[10,11],\"addedLines\":[10,11]}]" }
  ]
}
```
## evidence current diff
```json
{ "filePath": "src/macros.h", "changeType": "Modified", "diffDigest": "sha256:macros", "addedLineCount": 2, "deletedLineCount": 2 }
```
## diff current
```diff
@@ -10,2 +10,2 @@
-#define FIRST APIHOOK_##hook##
-#define SECOND APIHOOK_##other##
+#define FIRST APIHOOK_##hook
+#define SECOND APIHOOK_##other
```
## response tool claims
```json
[
  { "rowGroundingOrdinals": [0], "verdict": "pass", "groundingLocations": [{ "diffId": "$current", "anchors": ["R999"] }], "explanation": "This cites a missing anchor." },
  { "rowGroundingOrdinals": [0, 1], "verdict": "pass", "groundingLocations": [{ "diffId": "$current", "anchors": ["R999"] }], "explanation": "This cites a missing anchor for a grouped repair." },
  { "rowGroundingOrdinals": [1], "verdict": "pass", "groundingLocations": [{ "diffId": "$current", "anchors": ["L11", "R11"] }], "explanation": "The invalid paste was removed and the replacement keeps the clean token." },
  { "rowGroundingOrdinals": [2], "verdict": "fail", "groundingLocations": [{ "diffId": "$current", "anchors": ["L10"] }], "explanation": "This wrongly treats removed code as still current." },
  { "rowGroundingOrdinals": [2], "verdict": "pass", "groundingLocations": [{ "diffId": "$current", "anchors": ["L10", "R10"] }], "explanation": "The invalid paste was removed and the replacement keeps the clean token." }
]
```
## expected
```text
DiffId=diff:d095f0274375404f
ToolResponses:
  ListChangedFiles: Issue-review changed files for request `issue_review_<id>`. | TotalMatches: 1 | Returned: 1 | NextPageToken: none | - diffId: diff:<id> |   filePath: src/macros.h |   oldPath: none |   changeType: Modified |   lines: +2/-2 |   diffDigest: sha256:macros |   hasAnchoredDiff: True
  GetAnchoredDiff: diffId: diff:<id> | snapshotId: issue_snapshot_<id> | projectionHash: yDQYi6MgzTSmG9eB0wXfaS4kmHCoN3dspcfawPPJFw4= | filePath: src/macros.h | changeType: Modified | diffDigest: sha256:macros | lineStart: 0 | lineCount: 5 | nextPageToken: none | anchoredDiff: |     @@ -10,2 +10,2 @@ | L10 -#define FIRST APIHOOK_##hook## | L11 -#define SECOND APIHOOK_##other## | R10 +#define FIRST APIHOOK_##hook | R11 +#define SECOND APIHOOK_##other
  Error: issue-review citation repair is required. Each evidenceLocation must cite a canonical diffId and one or more changed-line anchors shown in that diff projection. Do not cite file paths, context artifact paths, hashes, sides, roles, or copied quote text. Use embedded review-package anchors first; use compose-get-issue-review-anchored-diff only when the package omits the needed diff or leaves a specific row/group ambiguous. Valid diffId(s) in this request: diff:d095f0274375404f. Repair attempts by row: 0:1/2. Rejected claim(s): row(s) `0`: unknown-anchor.
  Error: issue-review citation repair is required. Each evidenceLocation must cite a canonical diffId and one or more changed-line anchors shown in that diff projection. Do not cite file paths, context artifact paths, hashes, sides, roles, or copied quote text. Use embedded review-package anchors first; use compose-get-issue-review-anchored-diff only when the package omits the needed diff or leaves a specific row/group ambiguous. Valid diffId(s) in this request: diff:d095f0274375404f. Repair attempts by row: 1:1/2. Rejected claim(s): row(s) `1`: unknown-anchor.
  Recorded 1 issue-review claim(s); remaining row(s): 2.
  Error: issue-review citation repair is required. Each evidenceLocation must cite a canonical diffId and one or more changed-line anchors shown in that diff projection. Do not cite file paths, context artifact paths, hashes, sides, roles, or copied quote text. Use embedded review-package anchors first; use compose-get-issue-review-anchored-diff only when the package omits the needed diff or leaves a specific row/group ambiguous. Valid diffId(s) in this request: diff:d095f0274375404f. Repair attempts by row: 2:1/2. Rejected claim(s): row(s) `2`: fail-claim-cites-only-removed-lines.
  Recorded 1 issue-review claim(s); all 3 row(s) have submitted claims.
RecordedClaims:
  issue_review_d260f85fd974d4b3_claim_2: Rows=0, Verdict=unknown, Validation=accepted, Reason=none, Locations=
  issue_review_d260f85fd974d4b3_claim_3: Rows=1, Verdict=pass, Validation=accepted, Reason=none, Locations=diff:d095f0274375404f:L11,R11:mixed:#define SECOND APIHOOK_##other##\n#define SECOND APIHOOK_##other
  issue_review_d260f85fd974d4b3_claim_5: Rows=2, Verdict=pass, Validation=accepted, Reason=none, Locations=diff:d095f0274375404f:L10,R10:mixed:#define FIRST APIHOOK_##hook##\n#define FIRST APIHOOK_##hook
ReviewedRows:
  0: Status=unverified, Reason=semantic-review-unknown, Evidence=none:, Quote=
  1: Status=resolved, Reason=semantic-review-resolved, Evidence=src/macros.h:11, Quote=#define SECOND APIHOOK_##other##\n#define SECOND APIHOOK_##other
  2: Status=resolved, Reason=semantic-review-resolved, Evidence=src/macros.h:10, Quote=#define FIRST APIHOOK_##hook##\n#define FIRST APIHOOK_##hook
```
# Transform issue review batch and lazy diff tools
## scenario
```json
{ "operation": "batch-lazy-tools" }
```
## contract review
```json
{
  "firstIssueOrdinal": 1,
  "issueCount": 205,
  "issueIdPrefix": "diag:",
  "fingerprintPrefix": "fp-",
  "issueFilePath": "src/lazy.c",
  "firstIssueLine": 20,
  "issueCode": "C4999",
  "issueMessage": "lazy diagnostic",
  "issueCaptureId": "issues_lazy_tools",
  "issueImportId": "compiler",
  "source": "test",
  "capturedAt": "2026-05-05T13:00:00Z",
  "evidenceCaptureId": "issue_evidence_lazy_tools",
  "modelId": "mock-review-model",
  "modelDisplayName": "Mock review model",
  "maxPromptTokens": 32000,
  "maxContextWindowTokens": 64000,
  "spillMaxInlineDiffs": 0
}
```
## evidence files
```json
{
  "captureId": "file_lazy_tools",
  "capturedAt": "2026-05-05T13:00:00Z",
  "changes": [
    { "ordinal": 1, "path": "src/lazy.c", "changeType": "Modified", "diffDigest": "sha256:lazy", "addedLineCount": 1, "deletedLineCount": 1, "hunksJson": "[{\"oldStart\":20,\"oldLines\":2,\"newStart\":20,\"newLines\":2,\"deletedLines\":[20],\"addedLines\":[20]}]" },
    { "ordinal": 2, "path": "src/other.c", "changeType": "Modified", "diffDigest": "sha256:other", "addedLineCount": 1, "deletedLineCount": 1, "hunksJson": "[{\"oldStart\":5,\"oldLines\":1,\"newStart\":5,\"newLines\":1,\"deletedLines\":[5],\"addedLines\":[5]}]" }
  ]
}
```
## evidence current diffs
```json
[
  { "filePath": "src/lazy.c", "changeType": "Modified", "diffDigest": "sha256:lazy", "addedLineCount": 1, "deletedLineCount": 1 },
  { "filePath": "src/other.c", "changeType": "Modified", "diffDigest": "sha256:other", "addedLineCount": 1, "deletedLineCount": 1 }
]
```
## diff lazy
```diff
@@ -20,2 +20,2 @@
-return old_value();
+return fixed_value();
```
## diff other
```diff
@@ -5,1 +5,1 @@
-int other = 0;
+int other = 1;
```
## expected
```text
RequestRows=200
FirstRow=0
LastRow=199
BatchIdPrefix=issue
SnapshotIdPrefix=issue
PromptHasAnchoredDiff=True
PromptMentionsLazyTools=True
PackageInlineDiffs=1
PackageAdditionalDiffs=0
PackagePromptArtifacts=Additional review diff
PackageSdkPromptLimit=32000
PromptHighBarTools=True
ListForRows:
Issue-review changed files for request `issue_review_<id>`. | TotalMatches: 1 | Returned: 1 | NextPageToken: none | - diffId: diff:<id> |   filePath: <workspace>/src/lazy.c |   oldPath: none |   changeType: Modified |   lines: +1/-1 |   diffDigest: sha256:lazy |   hasAnchoredDiff: True
AnchoredDiff:
diffId: diff:<id> | snapshotId: issue_snapshot_<id> | projectionHash: FT/M+pTzqQFAankq6BqfWXZdoNdofatsrra9a1wiGvU= | filePath: <workspace>/src/lazy.c | changeType: Modified | diffDigest: sha256:lazy | lineStart: 0 | lineCount: 3 | nextPageToken: none | anchoredDiff: |     @@ -20,2 +20,2 @@ | L20 -return old_value(); | R20 +return fixed_value();
```
# Transform issue review claim default and location exceptions
## scenario
```json
{ "operation": "issue-claim-default" }
```
## evidence capture
```json
{
  "captureId": "issue-review-default",
  "targetId": "target",
  "rows": [
    { "ordinal": 1, "targetId": "target", "issueId": "issue-pass", "fingerprint": "fp-issue-pass", "filePath": "sample.cs", "startLine": 1, "endLine": 1, "code": "E1", "message": "diagnostic issue-pass", "status": "unverified", "evidenceKind": "review", "certainty": "unverified" },
    { "ordinal": 2, "targetId": "target", "issueId": "issue-fail", "fingerprint": "fp-issue-fail", "filePath": "sample.cs", "startLine": 2, "endLine": 2, "code": "E1", "message": "diagnostic issue-fail", "status": "unverified", "evidenceKind": "review", "certainty": "unverified" },
    { "ordinal": 3, "targetId": "target", "issueId": "issue-unknown", "fingerprint": "fp-issue-unknown", "filePath": "sample.cs", "startLine": 3, "endLine": 3, "code": "E1", "message": "diagnostic issue-unknown", "status": "unverified", "evidenceKind": "review", "certainty": "unverified" }
  ]
}
```
## evidence current diff
```json
{ "targetId": "target", "filePath": "sample.cs", "changeType": "Modified" }
```
## diff current
```diff
@@ -1,3 +1,3 @@
-old one
+new one
-old two
+still bad
-old three
+uncertain
```
## claims default
```json
{
  "claimId": "default-with-exceptions",
  "verdict": "pass",
  "groundingLocations": [
    { "groundingLocationId": "pass-grounding", "anchors": ["R1"] },
    { "groundingLocationId": "fail-grounding", "anchors": ["R2"] }
  ],
  "rowGroundings": [
    { "rowOrdinal": 1, "groundingLocationIds": ["pass-grounding"], "primaryGroundingLocationId": "pass-grounding", "explanation": "The batch default applies." },
    { "rowOrdinal": 2, "verdict": "fail", "groundingLocationIds": ["fail-grounding"], "primaryGroundingLocationId": "fail-grounding", "explanation": "This location is an explicit fail exception." },
    { "rowOrdinal": 3, "verdict": "unknown", "groundingLocationIds": [], "explanation": "This location is an explicit unknown exception." }
  ],
  "explanation": "Pass is the batch default."
}
```
## expected
```text
Validation=accepted, Reason=none, UnknownRows=1
Row=1, Status=resolved, Review=semantic, Reason=semantic-review-resolved, Explanation=The batch default applies.
Row=2, Status=unresolved, Review=semantic, Reason=semantic-review-unresolved, Explanation=This location is an explicit fail exception.
Row=3, Status=unverified, Review=semantic, Reason=semantic-review-unknown, Explanation=This location is an explicit unknown exception.
```
# Transform issue review edit group budget adapts within run
## scenario
```json
{ "operation": "issue-budget" }
```
## contract budget
```json
[
  { "label": "initial", "applyBeforeSnapshot": false, "unknownClaimCount": 0, "rejectedClaimCount": 0, "contextFetchCount": 0 },
  { "label": "after-rejected", "applyBeforeSnapshot": true, "unknownClaimCount": 0, "rejectedClaimCount": 1, "contextFetchCount": 0 },
  { "label": "after-low-pressure", "applyBeforeSnapshot": true, "unknownClaimCount": 0, "rejectedClaimCount": 0, "contextFetchCount": 0 },
  { "label": "after-context-fetch", "applyBeforeSnapshot": true, "unknownClaimCount": 0, "rejectedClaimCount": 0, "contextFetchCount": 1 },
  { "label": "model-capped", "applyBeforeSnapshot": false, "unknownClaimCount": 0, "rejectedClaimCount": 0, "contextFetchCount": 0, "promptTokenLimit": 4000 }
]
```
## expected
```text
initial: Characters=32000, Locations=80
after-rejected: Characters=16000, Locations=40
after-low-pressure: Characters=24000, Locations=60
after-context-fetch: Characters=12000, Locations=40
model-capped: Characters=8000, Locations=40
```
# Transform issue review grounding and retryable rejections
## scenario
```json
{ "operation": "issue-grounding" }
```
## contract review
```json
{
  "evidenceCaptureId": "issue_evidence_seed",
  "noOpCompletedAt": "2026-05-05T12:05:00Z",
  "changedDiffDigest": "sha256:decoder-v2",
  "expandedIssueId": "E0005:event-writer",
  "expandedFingerprint": "fp-event-writer",
  "expandedMessage": "event writer still emits old payload",
  "appliedCompletedAt": "2026-05-05T12:06:00Z"
}
```
## issues input
```json
{
  "captureId": "issues_seed",
  "issueImportId": "rustc",
  "source": "test",
  "capturedAt": "2026-05-05T12:00:00Z",
  "issues": [
    {
      "rowOrdinal": 1,
      "issueId": "E0004:event-reader",
      "fingerprint": "fp-event-reader",
      "filePath": "crates/trace-core/src/event.rs",
      "startLine": 12,
      "endLine": 12,
      "code": "E0004",
      "message": "event reader still expects old payload",
      "inScope": true
    }
  ]
}
```
## evidence files
```json
{
  "captureId": "file_seed",
  "capturedAt": "2026-05-05T12:00:00Z",
  "changes": [
    {
      "ordinal": 1,
      "path": "crates/trace-core/src/decoder.rs",
      "changeType": "Modified",
      "diffDigest": "sha256:decoder",
      "hunksJson": "[{\"oldStart\":40,\"oldLines\":2,\"newStart\":40,\"newLines\":2,\"deletedLines\":[40],\"addedLines\":[40]}]"
    }
  ]
}
```
## evidence current diff
```json
{ "filePath": "crates/trace-core/src/decoder.rs", "changeType": "Modified", "diffDigest": "sha256:decoder" }
```
## diff current
```diff
@@ -40,2 +40,2 @@
-let payload = OldPayload::read(bytes);
+let payload = NewPayload::read(bytes);
```
## claims review
```json
[
  {
    "claimId": "semantic-unknown",
    "verdict": "unknown",
    "rowGroundings": [{ "rowOrdinal": 0, "verdict": "unknown", "explanation": "No grounding was available." }]
  },
  {
    "claimId": "ungrounded-path",
    "verdict": "pass",
    "groundingLocations": [{ "groundingLocationId": "missing-diff-grounding", "diffId": "diff:missing", "anchors": ["R40"] }],
    "rowGroundings": [
      { "rowOrdinal": 0, "verdict": "pass", "groundingLocationIds": ["missing-diff-grounding"], "primaryGroundingLocationId": "missing-diff-grounding", "explanation": "The reader now uses the new payload." }
    ],
    "explanation": "The reader now uses the new payload."
  },
  {
    "claimId": "grounded-pass",
    "verdict": "pass",
    "groundingLocations": [{ "groundingLocationId": "new-payload", "diffId": "$current", "anchors": ["R40"] }],
    "rowGroundings": [
      { "rowOrdinal": 0, "verdict": "pass", "groundingLocationIds": ["new-payload"], "primaryGroundingLocationId": "new-payload", "explanation": "The decoder now reads the new payload before event readers consume it." }
    ],
    "explanation": "The decoder now reads the new payload before event readers consume it."
  }
]
```
## expected
```text
Request: Rows=0, RowHashLength=44, InputHashLength=44
Attempts:
  no-op: Applied=0, Rejected=1, Unknown=1, Suppressed=True
  changed-diff: Rows=0, SameInputHash=False, Suppressed=False
  changed-diff-pass: Applied=1, SuppressedAfterApplied=False
  expanded-rows: Rows=0,2, SameRowHash=False, Suppressed=False
Rows:
  before: Status=unverified, Review=deterministic, Reason=pending-review, Evidence=none
  unknown: Status=unverified, Review=semantic, Reason=semantic-review-unknown, Evidence=none
  rejected: Status=unverified, Review=deterministic, Reason=pending-review, Evidence=none
  accepted: Status=resolved, Review=semantic, Reason=semantic-review-resolved, Evidence=crates/trace-core/src/decoder.rs:40, Quote=let payload = NewPayload::read(bytes);, Explanation=The decoder now reads the new payload before event readers consume it.
Rejected:
  ungrounded-path: Validation=rejected, Reason=unknown-diff-id
```
# Transform issue review grounding candidate references
## scenario
```json
{ "operation": "grounding-candidates" }
```
## contract review
```json
{ "evidenceCaptureId": "issue_evidence_candidate_refs" }
```
## issues input
```json
{
  "captureId": "issues_candidate_refs",
  "issueImportId": "rustc",
  "source": "test",
  "capturedAt": "2026-05-05T12:50:00Z",
  "issues": [
    { "rowOrdinal": 0, "issueId": "E0308:config", "fingerprint": "fp-config-parse", "filePath": "crates/trace-cli/src/config.rs", "startLine": 15, "endLine": 15, "code": "E0308", "message": "mismatched types: expected usize, found String", "inScope": true }
  ]
}
```
## evidence files
```json
{
  "captureId": "file_candidate_refs",
  "capturedAt": "2026-05-05T12:50:00Z",
  "changes": [
    {
      "ordinal": 0,
      "path": "crates/trace-cli/src/config.rs",
      "changeType": "Modified",
      "diffDigest": "sha256:config",
      "hunksJson": "[{\"oldStart\":12,\"oldLines\":7,\"newStart\":12,\"newLines\":10,\"deletedLines\":[14,15,16],\"addedLines\":[14,15,16]}]"
    }
  ]
}
```
## evidence current diff
```json
{ "changeType": "Modified", "diffDigest": "sha256:config" }
```
## diff current
```diff
@@ -12,7 +12,10 @@
     let max_events = args
-        .get(2)
-        .cloned()
-        .unwrap_or_else(|| "64".to_string());
+        .get(2)
+        .and_then(|value| value.parse::<usize>().ok())
+        .unwrap_or(64);
     Config { max_events }
```
## response tool claims
```json
[
  {
    "rowGroundingOrdinals": [0],
    "verdict": "pass",
    "groundingLocations": [],
    "explanation": "The changed hunk parses the optional CLI limit into the expected numeric type.",
    "groundingRefs": ["$candidate"]
  }
]
```
## expected
```text
ToolResponse=Recorded 1 issue-review claim(s); all 1 row(s) have submitted claims.
CandidateCount=1
Candidate=issue-row-0:same-file-nearby:<id>, Row=0, Relation=same-file-nearby, File=/workspace/config.rs, Lines=13-15, Side=mixed
Claim=issue_review_<id>_claim_1, Verdict=pass, Validation=accepted, Groundings=issue-row-0:same-file-nearby:<id>, Rows=0
Row=0, Status=resolved, Certainty=verified, Reason=semantic-review-resolved, Evidence=/workspace/config.rs:13-15, Groundings=issue-row-0:same-file-nearby:<id>
```
# Transform issue review grouped multi location claims
## scenario
```json
{ "operation": "grouped-locations" }
```
## contract review
```json
{ "evidenceCaptureId": "issue_evidence_grouped", "completedAt": "2026-05-05T12:25:00Z" }
```
## issues input
```json
{
  "captureId": "issues_grouped",
  "issueImportId": "rustc",
  "source": "test",
  "capturedAt": "2026-05-05T12:20:00Z",
  "issues": [
    { "rowOrdinal": 1, "issueId": "E0100:first", "fingerprint": "fp-old-payload", "filePath": "crates/trace-core/src/consumer.rs", "startLine": 10, "endLine": 10, "code": "E0100", "message": "old payload reader remains", "inScope": true },
    { "rowOrdinal": 2, "issueId": "E0100:second", "fingerprint": "fp-old-payload", "filePath": "crates/trace-core/src/consumer.rs", "startLine": 11, "endLine": 11, "code": "E0100", "message": "old payload reader remains", "inScope": true }
  ]
}
```
## evidence files
```json
{
  "captureId": "file_grouped",
  "capturedAt": "2026-05-05T12:20:00Z",
  "changes": [
    {
      "ordinal": 1,
      "path": "crates/trace-core/src/consumer.rs",
      "changeType": "Modified",
      "diffDigest": "sha256:consumer",
      "hunksJson": "[{\"oldStart\":10,\"oldLines\":2,\"newStart\":10,\"newLines\":2,\"deletedLines\":[10,11],\"addedLines\":[10,11]}]"
    }
  ]
}
```
## evidence current diff
```json
{ "filePath": "crates/trace-core/src/consumer.rs", "changeType": "Modified", "diffDigest": "sha256:consumer" }
```
## diff current
```diff
@@ -10,2 +10,2 @@
-let first = OldPayload::read(bytes);
-let second = OldPayload::read(more);
+let first = NewPayload::read(bytes);
+let second = NewPayload::read(more);
```
## claims review
```json
[
  {
    "claimId": "bad-contiguous-quote",
    "verdict": "pass",
    "groundingLocations": [{ "groundingLocationId": "bad-anchor", "diffId": "$current", "anchors": ["R999"] }],
    "rowGroundings": [
      { "rowOrdinal": 0, "verdict": "pass", "groundingLocationIds": ["bad-anchor"], "primaryGroundingLocationId": "bad-anchor", "explanation": "The old and new forms appear in the diff." }
    ],
    "explanation": "The old and new forms appear in the diff."
  },
  {
    "claimId": "grouped-multi-location-pass",
    "verdict": "pass",
    "groundingLocations": [
      { "groundingLocationId": "removed-old", "diffId": "$current", "anchors": ["L10"] },
      { "groundingLocationId": "new-payload", "diffId": "$current", "anchors": ["R10", "R11"] }
    ],
    "rowGroundings": [
      { "rowOrdinal": 0, "verdict": "pass", "groundingLocationIds": ["removed-old", "new-payload"], "primaryGroundingLocationId": "new-payload", "explanation": "Both affected reader rows now use the new payload reader." },
      { "rowOrdinal": 1, "verdict": "pass", "groundingLocationIds": ["removed-old", "new-payload"], "primaryGroundingLocationId": "new-payload", "explanation": "Both affected reader rows now use the new payload reader." }
    ],
    "explanation": "Both affected reader rows now use the new payload reader."
  }
]
```
## expected
```text
Request: Rows=0,1, Groups=1, GroupRows=0,1
InitialRows:
  0: Status=unverified, Reason=pending-review
  1: Status=unverified, Reason=pending-review
Rejected:
  bad-contiguous-quote: Validation=rejected, Reason=unknown-anchor
AcceptedRows:
  0: Status=resolved, Review=semantic, Reason=semantic-review-resolved, Evidence=crates/trace-core/src/consumer.rs:10, Quote=let first = NewPayload::read(bytes);\nlet second = NewPayload::read(more);
  1: Status=resolved, Review=semantic, Reason=semantic-review-resolved, Evidence=crates/trace-core/src/consumer.rs:10, Quote=let first = NewPayload::read(bytes);\nlet second = NewPayload::read(more);
LedgerClaims:
  bad-contiguous-quote: Verdict=pass, Validation=rejected, Reason=unknown-anchor, Rows=[0]
  grouped-multi-location-pass: Verdict=pass, Validation=accepted, Reason=none, Rows=[0,1]
LedgerGroupRows:
  issue_group_5125a73dd579e543:0
  issue_group_5125a73dd579e543:1
LedgerClaimRows:
  bad-contiguous-quote:0
  grouped-multi-location-pass:0
  grouped-multi-location-pass:1
LedgerLocations:
  bad-contiguous-quote[0]: Diff=diff:5adaac61957db78b, Anchors=["R999"], Side=none, File=none, Lines=null-null, Quote=
  grouped-multi-location-pass[0]: Diff=diff:5adaac61957db78b, Anchors=["L10"], Side=removed, File=crates/trace-core/src/consumer.rs, Lines=10-10, Quote=let first = OldPayload::read(bytes);
  grouped-multi-location-pass[1]: Diff=diff:5adaac61957db78b, Anchors=["R10","R11"], Side=added, File=crates/trace-core/src/consumer.rs, Lines=10-11, Quote=let first = NewPayload::read(bytes);\nlet second = NewPayload::read(more);
LedgerRowGroundings:
  bad-contiguous-quote:0: Verdict=pass, Groundings=["bad-anchor"], Primary=bad-anchor, Explanation=The old and new forms appear in the diff.
  grouped-multi-location-pass:0: Verdict=pass, Groundings=["removed-old","new-payload"], Primary=new-payload, Explanation=Both affected reader rows now use the new payload reader.
  grouped-multi-location-pass:1: Verdict=pass, Groundings=["removed-old","new-payload"], Primary=new-payload, Explanation=Both affected reader rows now use the new payload reader.
```
# Transform issue review plan adapter covers matched and unmatched rows
## scenario
```json
{ "operation": "issue-plan-adapter" }
```
## contract plan
```json
{ "targetId": "target", "maxCharacters": 10000, "maxLocations": 1 }
```
## evidence capture
```json
{
  "captureId": "issue-review-edit-groups",
  "rows": [
    { "ordinal": 1, "issueId": "issue-a", "fingerprint": "fp-issue-a", "filePath": "a.cs", "startLine": 10, "endLine": 10, "code": "E1", "message": "diagnostic issue-a", "status": "unverified", "evidenceKind": "review", "certainty": "unverified" },
    { "ordinal": 2, "issueId": "issue-b", "fingerprint": "fp-issue-b", "filePath": "b.cs", "startLine": 20, "endLine": 20, "code": "E1", "message": "diagnostic issue-b", "status": "unverified", "evidenceKind": "review", "certainty": "unverified" },
    { "ordinal": 3, "issueId": "issue-unmatched", "fingerprint": "fp-issue-unmatched", "filePath": "tail.cs", "startLine": 30, "endLine": 30, "code": "E1", "message": "diagnostic issue-unmatched", "status": "unverified", "evidenceKind": "review", "certainty": "unverified" },
    { "ordinal": 4, "issueId": "issue-reviewed", "fingerprint": "fp-issue-reviewed", "filePath": "done.cs", "startLine": 40, "endLine": 40, "code": "E1", "message": "diagnostic issue-reviewed", "status": "unverified", "evidenceKind": "review", "certainty": "unverified", "reviewMode": "semantic" }
  ]
}
```
## contract edit groups
```json
[
  {
    "id": "edit-group-paste", "shapeName": "syntactic", "beforeShape": "##",
    "edits": [
      { "filePath": "a.cs", "editKey": "edit-a", "hunkIndex": 1, "oldStart": 10, "oldCount": 1, "newStart": 10, "newCount": 1 },
      { "filePath": "b.cs", "editKey": "edit-b", "hunkIndex": 1, "oldStart": 20, "oldCount": 1, "newStart": 20, "newCount": 1 }
    ]
  }
]
```
## evidence correlation
```json
{
  "edges": [
    { "editKey": "edit-a", "editGroupId": "edit-group-paste", "file": "a.cs", "postFixLine": 10, "evidenceKind": "issue", "evidenceId": "issue-a", "diffSide": "old", "method": "change-fact-correlation", "factId": "fact-issue-a", "code": "E1", "status": "unverified" },
    { "editKey": "edit-b", "editGroupId": "edit-group-paste", "file": "b.cs", "postFixLine": 20, "evidenceKind": "issue", "evidenceId": "issue-b", "diffSide": "old", "method": "change-fact-correlation", "factId": "fact-issue-b", "code": "E1", "status": "unverified" },
    { "editKey": "edit-a", "editGroupId": "edit-group-paste", "file": "a.cs", "postFixLine": 10, "evidenceKind": "pattern", "evidenceId": "remove-paste", "evidenceInstanceId": "instance-remove-paste-edit-a", "evidenceRole": "find", "diffSide": "old", "method": "change-fact-correlation", "factId": "fact-remove-paste", "status": "resolved" }
  ],
  "derivedRelations": [],
  "shapeCandidates": []
}
```
## expected
```text
PendingRows=3
PlannedLocations=3
DistinctSourceRows=3
EditGroup=edit-group-paste, Locations=2, Batches=2
  Batch=0, Rows=1, SharedPatternOccurrences=1
  Batch=1, Rows=2, SharedPatternOccurrences=1
EditGroup=issue-review-unmatched, Locations=1, Batches=1
  Batch=0, Rows=3, SharedPatternOccurrences=0
PromptHasEditGroupBatch=True
PromptHasDefaultExceptions=True
PromptEditGroupOccurrences=1
```
# Transform issue review row scoped grounding bindings
## scenario
```json
{ "operation": "row-grounding-bindings" }
```
## contract review
```json
{ "evidenceCaptureId": "issue_evidence_row_groundings", "completedAt": "2026-05-05T12:45:00Z" }
```
## issues input
```json
{
  "captureId": "issues_row_groundings",
  "issueImportId": "rustc",
  "source": "test",
  "capturedAt": "2026-05-05T12:40:00Z",
  "issues": [
    { "rowOrdinal": 9, "issueId": "E0308:u16", "fingerprint": "fp-parser-u16", "filePath": "crates/trace-decode/src/parser.rs", "startLine": 20, "endLine": 20, "code": "E0308", "message": "mismatched types: expected `u16`, found `usize`", "inScope": true },
    { "rowOrdinal": 11, "issueId": "E0308:payload", "fingerprint": "fp-parser-payload", "filePath": "crates/trace-decode/src/parser.rs", "startLine": 24, "endLine": 24, "code": "E0308", "message": "mismatched types: expected `Vec<u8>`, found `u8`", "inScope": true }
  ]
}
```
## evidence files
```json
{
  "captureId": "file_row_groundings",
  "capturedAt": "2026-05-05T12:40:00Z",
  "changes": [
    {
      "ordinal": 1,
      "path": "crates/trace-decode/src/parser.rs",
      "changeType": "Modified",
      "diffDigest": "sha256:parser",
      "hunksJson": "[{\"oldStart\":17,\"oldLines\":8,\"newStart\":26,\"newLines\":12,\"deletedLines\":[20,21],\"addedLines\":[29,30,31,32]}]"
    }
  ]
}
```
## evidence current diff
```json
{ "changeType": "Modified", "diffDigest": "sha256:parser" }
```
## diff current
```diff
@@ -17,8 +26,12 @@ pub fn decode_stream(bytes: &[u8], registry: &ProviderRegistry) -> Result<Vec<De
         }
<BLANK-CONTEXT>
         validate_checksum(&chunk[..3], chunk[3])?;
-        let id: u16 = chunk[0] as usize;
+        let id: u16 = chunk[0] as u16;
+        let fallback_provider;
+        let provider = registry.lookup("kernel").unwrap_or(&fallback_provider);
-        let record = EventRecord::new(id, provider.id(), level_from_byte(chunk[1]), chunk[2]);
+        let record = EventRecord::new(id, provider.id(), level_from_byte(chunk[1]), vec![chunk[2]]);
         frames.push(DecodedFrame {
```
## claims review
```json
[
  {
    "claimId": "missing-row-grounding-ref",
    "verdict": "pass",
    "groundingLocations": [{ "groundingLocationId": "id-cast", "diffId": "$current", "anchors": ["R29"] }],
    "rowGroundings": [{ "rowOrdinal": 0, "verdict": "pass", "groundingLocationIds": ["missing-grounding"], "explanation": "This references an unknown grounding location id." }],
    "explanation": "Bad row grounding reference."
  },
  {
    "claimId": "parser-row-groundings",
    "verdict": "pass",
    "groundingLocations": [
      { "groundingLocationId": "id-cast", "diffId": "$current", "anchors": ["R29"] },
      { "groundingLocationId": "payload-vec", "diffId": "$current", "anchors": ["R32"] }
    ],
    "rowGroundings": [
      { "rowOrdinal": 0, "verdict": "pass", "groundingLocationIds": ["id-cast"], "primaryGroundingLocationId": "id-cast", "explanation": "The id cast now produces u16." },
      { "rowOrdinal": 1, "verdict": "pass", "groundingLocationIds": ["payload-vec"], "primaryGroundingLocationId": "payload-vec", "explanation": "The payload is wrapped in a Vec<u8>." }
    ],
    "explanation": "Parser type mismatch fixes are substantiated row by row."
  }
]
```
## expected
```text
Request: Rows=0,1, DiffId=diff:absolute-parser
Rejected:
  missing-row-grounding-ref: Validation=rejected, Reason=unknown-grounding-location
AcceptedRows:
  0: Status=resolved, Evidence=crates/trace-decode/src/parser.rs:29-29, Quote=        let id: u16 = chunk[0] as u16;, Explanation=The id cast now produces u16.
  1: Status=resolved, Evidence=crates/trace-decode/src/parser.rs:32-32, Quote=        let record = EventRecord::new(id, provider.id(), level_from_byte(chunk[1]), vec![chunk[2]]);, Explanation=The payload is wrapped in a Vec<u8>.
LedgerClaims:
  missing-row-grounding-ref: Verdict=pass, Validation=rejected, Reason=unknown-grounding-location, Rows=[0]
  parser-row-groundings: Verdict=pass, Validation=accepted, Reason=none, Rows=[0,1]
LedgerGroupRows:
  issue_group_6b54f7ad4dfb54dd:1
  issue_group_9287df71ce40560c:0
LedgerClaimRows:
  missing-row-grounding-ref:0
  parser-row-groundings:0
  parser-row-groundings:1
LedgerLocations:
  missing-row-grounding-ref[0]: Diff=diff:absolute-parser, Anchors=["R29"], Side=none, File=none, Lines=null-null, Quote=
  parser-row-groundings[0]: Diff=diff:absolute-parser, Anchors=["R29"], Side=added, File=crates/trace-decode/src/parser.rs, Lines=29-29, Quote=        let id: u16 = chunk[0] as u16;
  parser-row-groundings[1]: Diff=diff:absolute-parser, Anchors=["R32"], Side=added, File=crates/trace-decode/src/parser.rs, Lines=32-32, Quote=        let record = EventRecord::new(id, provider.id(), level_from_byte(chunk[1]), vec![chunk[2]]);
LedgerRowGroundings:
  missing-row-grounding-ref:0: Verdict=pass, Groundings=["missing-grounding"], Primary=none, Explanation=This references an unknown grounding location id.
  parser-row-groundings:0: Verdict=pass, Groundings=["id-cast"], Primary=id-cast, Explanation=The id cast now produces u16.
  parser-row-groundings:1: Verdict=pass, Groundings=["payload-vec"], Primary=payload-vec, Explanation=The payload is wrapped in a Vec<u8>.
```
# Transform issue review runs sequential edit group batches once
## scenario
```json
{ "operation": "issue-sequential-batches" }
```
## contract review
```json
{ "maxCharacters": 10000, "maxLocations": 2, "unknownExplanation": "The mocked reviewer cannot establish a grounded verdict." }
```
## evidence capture
```json
{
  "captureId": "issue-review-sequential",
  "rows": [
    { "ordinal": 1, "issueId": "issue-a", "fingerprint": "fp-issue-a", "filePath": "a.cs", "startLine": 10, "endLine": 10, "code": "E1", "message": "diagnostic issue-a", "status": "unverified", "evidenceKind": "review", "certainty": "unverified" },
    { "ordinal": 2, "issueId": "issue-b", "fingerprint": "fp-issue-b", "filePath": "b.cs", "startLine": 20, "endLine": 20, "code": "E1", "message": "diagnostic issue-b", "status": "unverified", "evidenceKind": "review", "certainty": "unverified" },
    { "ordinal": 3, "issueId": "issue-c", "fingerprint": "fp-issue-c", "filePath": "c.cs", "startLine": 30, "endLine": 30, "code": "E1", "message": "diagnostic issue-c", "status": "unverified", "evidenceKind": "review", "certainty": "unverified" }
  ]
}
```
## contract edit groups
```json
[
  {
    "editGroupId": "edit-group-primary", "shapeName": "syntactic", "removed": "old", "added": "new",
    "locations": [
      { "locationId": "issue-row:1", "editKey": "edit-1", "file": "a.cs", "line": 10, "context": "Issue row: 1", "evidence": [], "sourceOrdinal": 1 },
      { "locationId": "issue-row:2", "editKey": "edit-2", "file": "b.cs", "line": 20, "context": "Issue row: 2", "evidence": [], "sourceOrdinal": 2 }
    ]
  },
  {
    "editGroupId": "edit-group-secondary", "shapeName": "syntactic", "removed": "before", "added": "after",
    "locations": [
      { "locationId": "issue-row:3", "editKey": "edit-3", "file": "c.cs", "line": 30, "context": "Issue row: 3", "evidence": [], "sourceOrdinal": 3 }
    ]
  }
]
```
## expected
```text
Batch=edit-group-primary:0, Presented=1,2, Submitted=1, Covered=1,2
  Tool=Recorded 1 issue-review claim(s); remaining row(s): 2.
  FallbackClaims=1
Batch=edit-group-secondary:0, Presented=3, Submitted=3, Covered=3
  Tool=Recorded 1 issue-review claim(s); all 1 row(s) have submitted claims.
  FallbackClaims=0
Sessions=2, Presented=1,2,3, Distinct=3
Row=1, Status=unverified, Review=semantic, Reason=semantic-review-unknown
Row=2, Status=unverified, Review=semantic, Reason=semantic-review-unknown
Row=3, Status=unverified, Review=semantic, Reason=semantic-review-unknown
```
# Transform issue review runtime skips prior no op attempt
## scenario
```json
{ "operation": "skip-prior-noop" }
```
## contract runtime
```json
{
  "branch": "feature/issue-review-skip",
  "baseBranch": "main",
  "evidenceCaptureId": "issue_evidence_runtime_skip",
  "completedAt": "2026-05-05T12:11:00Z",
  "model": "mock-model",
  "queueItemId": "queue-runtime-skip",
  "queueAttempt": 1,
  "decisionPass": 2
}
```
## issues current
```json
{
  "captureId": "issues_runtime_skip",
  "issueImportId": "compiler",
  "source": "test",
  "capturedAt": "2026-05-05T12:10:00Z",
  "issues": [
    {
      "rowOrdinal": 1,
      "issueId": "CS0001:file1",
      "fingerprint": "fp-file1",
      "filePath": "target/file1.cs",
      "startLine": 1,
      "endLine": 1,
      "code": "CS0001",
      "message": "file still references old payload",
      "inScope": true
    }
  ]
}
```
## source before
```csharp
public class A { public void OldPayload() { } }
```
## source after
```csharp
public class A { public void NewPayload() { } }
```
## expected
```text
ReviewedCaptureSame=True
SkippedEventCount=0
```
# Transform issue review runtime skips stale snapshot after review
## scenario
```json
{ "operation": "skip-stale-snapshot" }
```
## contract runtime
```json
{
  "branch": "feature/issue-review-stale",
  "baseBranch": "main",
  "evidenceCaptureId": "issue_evidence_runtime_stale",
  "replacementEvidenceCaptureId": "issue_evidence_runtime_stale_replaced",
  "completedAt": "2026-05-05T12:41:00Z",
  "model": "mock-model",
  "queueItemId": "queue-runtime-stale",
  "queueAttempt": 1,
  "decisionPass": 2
}
```
## issues current
```json
{
  "captureId": "issues_runtime_stale",
  "issueImportId": "compiler",
  "source": "test",
  "capturedAt": "2026-05-05T12:40:00Z",
  "issues": [
    {
      "rowOrdinal": 1,
      "issueId": "CS0001:file1",
      "fingerprint": "fp-file1-stale",
      "filePath": "target/file1.cs",
      "startLine": 1,
      "endLine": 1,
      "code": "CS0001",
      "message": "file still references old payload",
      "inScope": true
    }
  ]
}
```
## source before
```csharp
public class A { public void OldPayload() { } }
```
## source after
```csharp
public class A { public void NewPayload() { } }
```
## response review
```json
[
  {
    "rowGroundingOrdinals": [0],
    "verdict": "unknown",
    "groundingLocations": [],
    "explanation": "The stale snapshot test only needs a completed review response."
  }
]
```
## expected
```text
ReviewedCaptureId=issue_evidence_runtime_stale_replaced
ReviewEvents:
  review.plan.completed: Status=completed, Summary=Review plan completed with 1 edit group(s), 1 location(s), and 1 batch(es), Queue=queue-runtime-stale, Attempt=1, Pass=2
  review.batch.completed: Status=stale, Summary=issue review batch completed with status `stale`, Queue=queue-runtime-stale, Attempt=1, Pass=2
```
# Transform pattern review adaptive batching
## scenario
```json
{ "operation": "pattern-adaptive-batching" }
```
## contract batching
```json
{
  "evidenceAssessmentId": "assessment-adaptive",
  "inputHash": "input-adaptive",
  "targetId": "default",
  "firstOrdinal": 1,
  "requirementCount": 175,
  "requirementIdPrefix": "requirement-",
  "patternInstanceIdPrefix": "instance-",
  "patternIdPrefix": "pattern-",
  "initialBudget": 80,
  "minimumBudget": 20,
  "maximumBudget": 200,
  "budgetStep": 20
}
```
## contract observations
```json
[
  { "label": "first", "applyBeforeRequest": false, "unknownClaimCount": 0, "hasAdditionalContext": false },
  { "label": "after-unknown", "applyBeforeRequest": true, "unknownClaimCount": 1, "hasAdditionalContext": false },
  { "label": "after-low-pressure", "applyBeforeRequest": true, "unknownClaimCount": 0, "hasAdditionalContext": false },
  { "label": "drained", "applyBeforeRequest": false, "unknownClaimCount": 0, "hasAdditionalContext": false }
]
```
## expected
```text
# Adaptive pattern review batching
first: Budget=80, Count=80, First=requirement-001, Last=requirement-080
after-unknown: Budget=40, Count=40, First=requirement-081, Last=requirement-120
after-low-pressure: Budget=60, Count=55, First=requirement-121, Last=requirement-175
drained: Budget=60, Count=0, First=none, Last=none
```
# Transform pattern review agent accumulates repeated tool calls
## scenario
```json
{ "operation": "agent-repeated-tools" }
```
## contract assessment
```json
{
  "evidenceAssessmentId": "assessment-pattern-review",
  "inputHash": "input-pattern-review",
  "requirements": [
    {
      "requirementId": "requirement-target",
      "patternInstanceId": "instance-target",
      "patternId": "new-call",
      "patternRole": "expected-pattern",
      "form": "ensure",
      "formRole": "target",
      "status": "unverified",
      "reason": "ambiguous-attribution",
      "basis": "review-unverified",
      "question": "NewCall semantic target is present."
    },
    {
      "requirementId": "requirement-forbidden",
      "patternInstanceId": "instance-forbidden",
      "patternId": "no-workaround",
      "patternRole": "forbidden-pattern",
      "form": "forbid",
      "formRole": "forbidden",
      "status": "unverified",
      "reason": "fact-unavailable",
      "basis": "review-unverified",
      "question": "Forbidden workaround is absent."
    }
  ]
}
```
## contract request
```json
{ "requestId": "review-pattern", "requirementIds": ["requirement-target", "requirement-forbidden"] }
```
## evidence current diff
```json
{ "filePath": "file1.cs", "changeType": "Modified", "diffDigest": "sha256:pattern-review" }
```
## diff current
```diff
@@ -1 +1,2 @@
-OldCall();
+NewCall();
+NoWorkaround();
```
## response tool claims
```json
[
  {
    "requirementId": "requirement-target",
    "status": "satisfied",
    "rationale": "The added call shows the semantic target.",
    "observations": [
      { "requirementId": "requirement-target", "basis": "after", "evidenceSpan": { "anchors": ["R1"] } }
    ]
  },
  {
    "requirementId": "requirement-forbidden",
    "status": "satisfied",
    "rationale": "Reviewed the changed file and found no semantic forbidden workaround.",
    "reviewedScope": {
      "complete": true,
      "files": ["file1.cs"],
      "searches": ["semantic forbidden workaround scan"],
      "rationale": "The bounded changed-file scope is complete for this review packet."
    }
  }
]
```
## expected
```text
Claims=2
review-pattern_claim_1: Requirements=requirement-target, Status=satisfied, Validation=accepted, Anchors=R1, Observations=1, ScopeComplete=none
review-pattern_claim_2: Requirements=requirement-forbidden, Status=satisfied, Validation=accepted, Anchors=, Observations=0, ScopeComplete=True
```
# Transform pattern review normalized persistence
## scenario
```json
{ "operation": "pattern-normalized" }
```
## contract persistence
```json
{ "recordedAt": "2026-07-02T10:00:00Z", "passSummary": "Seeded normalized pattern review." }
```
## contract patterns
```json
[
  {
    "id": "deterministic-new-method",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Deterministic NewMethod",
    "description": "NewMethod appears deterministically.",
    "find": { "kind": "exact", "pattern": "OldMethod();" },
    "ensure": { "kind": "exact", "pattern": "NewMethod();" }
  },
  {
    "id": "deterministic-forbidden",
    "title": "Deterministic forbidden",
    "description": "Deterministic forbidden",
    "patternRole": "forbidden-pattern",
    "globs": ["**/*.cs"],
    "find": { "kind": "regex", "pattern": "OldCall\\s*\\(", "example": "OldCall();" },
    "forbid": { "kind": "regex", "pattern": "Forbidden workaround", "example": "Forbidden workaround" }
  }
]
```
## contract assessment
```json
{
  "evidenceAssessmentId": "assessment-normalized-persistence",
  "requirementSetId": "requirement-set-normalized-persistence",
  "inputHash": "input-normalized-persistence"
}
```
## pattern instances
```json
[
  {
    "instanceId": "instance-normalized-target",
    "patternId": "deterministic-new-method",
    "status": "unverified",
    "reason": "fact-unavailable",
    "filePath": "file1.cs",
    "editKey": "edit-normalized-target",
    "occurrences": [
      {
        "occurrenceId": "occurrence-normalized-target",
        "patternId": "deterministic-new-method",
        "formName": "ensure",
        "formRole": "target",
        "side": "new",
        "filePath": "file1.cs",
        "startLine": 1,
        "startColumn": 31,
        "endLine": 1,
        "endColumn": 40,
        "editKey": "edit-normalized-target"
      }
    ]
  },
  {
    "instanceId": "instance-normalized-forbidden",
    "patternId": "deterministic-forbidden",
    "status": "unverified",
    "reason": "ambiguous-attribution",
    "filePath": "file1.cs",
    "editKey": "edit-normalized-forbidden",
    "occurrences": [
      {
        "occurrenceId": "occurrence-normalized-forbidden",
        "patternId": "deterministic-forbidden",
        "formName": "forbid",
        "formRole": "forbidden",
        "side": "new",
        "filePath": "file1.cs",
        "startLine": 2,
        "startColumn": 1,
        "endLine": 2,
        "endColumn": 29,
        "editKey": "edit-normalized-forbidden"
      }
    ]
  }
]
```
## evidence current diff
```json
{ "filePath": "file1.cs", "changeType": "Modified", "diffDigest": "sha256:normalized-review" }
```
## diff current
```diff
@@ -1 +1,2 @@
-public class A { public void OldMethod() { } }
+public class A { public void NewMethod() { } }
+public class ScopeSentinel { }
```
## claims review
```json
[
  {
    "claimId": "claim-observation",
    "requirementIds": ["$target"],
    "status": "satisfied",
    "observations": [
      { "requirementId": "$target", "basis": "after", "evidenceSpan": { "anchors": ["R1"] } }
    ],
    "rationale": "The semantic target is present."
  },
  {
    "claimId": "claim-scope",
    "requirementIds": ["$forbidden"],
    "status": "satisfied",
    "reviewedScope": {
      "complete": true,
      "files": ["file1.cs"],
      "searches": ["semantic forbidden scan"],
      "rationale": "Changed file was the complete candidate scope."
    },
    "rationale": "No semantic forbidden workaround is present in the reviewed scope."
  }
]
```
## expected
```text
# Normalized pattern review persistence
ObservationRows=1
ObservationAnchorRows=1
ScopeRows=1
ScopeItemRows=2
Claim=claim-observation, Status=satisfied, Observations=req_<id>:after:file1.cs:1:+public class A { public void NewMethod() { } }, Scope=none
Claim=claim-scope, Status=satisfied, Observations=, Scope=True:file1.cs:semantic forbidden scan
```
# Transform pattern review prompt context artifacts
## scenario
```json
{ "operation": "context-artifacts" }
```
## contract assessment
```json
{
  "evidenceAssessmentId": "assessment-1",
  "inputHash": "input-hash",
  "requirements": [
    { "requirementId": "requirement-1", "patternId": "old-call", "form": "target", "formRole": "new", "status": "unverified", "reason": "Needs semantic review." }
  ]
}
```
## contract request
```json
{ "requestId": "review-1", "evidenceAssessmentId": "assessment-1", "inputHash": "input-hash", "requirementIds": ["requirement-1"] }
```
## evidence current diff
```json
{ "filePath": "file1.cs", "changeType": "Modified", "diffDigest": "diff-hash", "addedLineCount": 400, "deletedLineCount": 0 }
```
## diff prompt projection
```diff
+diff line 000: OldMethod replacement evidence
+diff line 001: OldMethod replacement evidence
+diff line 002: OldMethod replacement evidence
+diff line 003: OldMethod replacement evidence
+diff line 004: OldMethod replacement evidence
+diff line 005: OldMethod replacement evidence
+diff line 006: OldMethod replacement evidence
+diff line 007: OldMethod replacement evidence
+diff line 008: OldMethod replacement evidence
+diff line 009: OldMethod replacement evidence
+diff line 010: OldMethod replacement evidence
+diff line 011: OldMethod replacement evidence
+diff line 012: OldMethod replacement evidence
+diff line 013: OldMethod replacement evidence
+diff line 014: OldMethod replacement evidence
+diff line 015: OldMethod replacement evidence
+diff line 016: OldMethod replacement evidence
+diff line 017: OldMethod replacement evidence
+diff line 018: OldMethod replacement evidence
+diff line 019: OldMethod replacement evidence
+diff line 020: OldMethod replacement evidence
+diff line 021: OldMethod replacement evidence
+diff line 022: OldMethod replacement evidence
+diff line 023: OldMethod replacement evidence
+diff line 024: OldMethod replacement evidence
+diff line 025: OldMethod replacement evidence
+diff line 026: OldMethod replacement evidence
+diff line 027: OldMethod replacement evidence
+diff line 028: OldMethod replacement evidence
+diff line 029: OldMethod replacement evidence
+diff line 030: OldMethod replacement evidence
+diff line 031: OldMethod replacement evidence
+diff line 032: OldMethod replacement evidence
+diff line 033: OldMethod replacement evidence
+diff line 034: OldMethod replacement evidence
+diff line 035: OldMethod replacement evidence
+diff line 036: OldMethod replacement evidence
+diff line 037: OldMethod replacement evidence
+diff line 038: OldMethod replacement evidence
+diff line 039: OldMethod replacement evidence
+diff line 040: OldMethod replacement evidence
+diff line 041: OldMethod replacement evidence
+diff line 042: OldMethod replacement evidence
+diff line 043: OldMethod replacement evidence
+diff line 044: OldMethod replacement evidence
+diff line 045: OldMethod replacement evidence
+diff line 046: OldMethod replacement evidence
+diff line 047: OldMethod replacement evidence
+diff line 048: OldMethod replacement evidence
+diff line 049: OldMethod replacement evidence
+diff line 050: OldMethod replacement evidence
+diff line 051: OldMethod replacement evidence
+diff line 052: OldMethod replacement evidence
+diff line 053: OldMethod replacement evidence
+diff line 054: OldMethod replacement evidence
+diff line 055: OldMethod replacement evidence
+diff line 056: OldMethod replacement evidence
+diff line 057: OldMethod replacement evidence
+diff line 058: OldMethod replacement evidence
+diff line 059: OldMethod replacement evidence
+diff line 060: OldMethod replacement evidence
+diff line 061: OldMethod replacement evidence
+diff line 062: OldMethod replacement evidence
+diff line 063: OldMethod replacement evidence
+diff line 064: OldMethod replacement evidence
+diff line 065: OldMethod replacement evidence
+diff line 066: OldMethod replacement evidence
+diff line 067: OldMethod replacement evidence
+diff line 068: OldMethod replacement evidence
+diff line 069: OldMethod replacement evidence
+diff line 070: OldMethod replacement evidence
+diff line 071: OldMethod replacement evidence
+diff line 072: OldMethod replacement evidence
+diff line 073: OldMethod replacement evidence
+diff line 074: OldMethod replacement evidence
+diff line 075: OldMethod replacement evidence
+diff line 076: OldMethod replacement evidence
+diff line 077: OldMethod replacement evidence
+diff line 078: OldMethod replacement evidence
+diff line 079: OldMethod replacement evidence
+diff line 080: OldMethod replacement evidence
+diff line 081: OldMethod replacement evidence
+diff line 082: OldMethod replacement evidence
+diff line 083: OldMethod replacement evidence
+diff line 084: OldMethod replacement evidence
+diff line 085: OldMethod replacement evidence
+diff line 086: OldMethod replacement evidence
+diff line 087: OldMethod replacement evidence
+diff line 088: OldMethod replacement evidence
+diff line 089: OldMethod replacement evidence
+diff line 090: OldMethod replacement evidence
+diff line 091: OldMethod replacement evidence
+diff line 092: OldMethod replacement evidence
+diff line 093: OldMethod replacement evidence
+diff line 094: OldMethod replacement evidence
+diff line 095: OldMethod replacement evidence
+diff line 096: OldMethod replacement evidence
+diff line 097: OldMethod replacement evidence
+diff line 098: OldMethod replacement evidence
+diff line 099: OldMethod replacement evidence
+diff line 100: OldMethod replacement evidence
+diff line 101: OldMethod replacement evidence
+diff line 102: OldMethod replacement evidence
+diff line 103: OldMethod replacement evidence
+diff line 104: OldMethod replacement evidence
+diff line 105: OldMethod replacement evidence
+diff line 106: OldMethod replacement evidence
+diff line 107: OldMethod replacement evidence
+diff line 108: OldMethod replacement evidence
+diff line 109: OldMethod replacement evidence
+diff line 110: OldMethod replacement evidence
+diff line 111: OldMethod replacement evidence
+diff line 112: OldMethod replacement evidence
+diff line 113: OldMethod replacement evidence
+diff line 114: OldMethod replacement evidence
+diff line 115: OldMethod replacement evidence
+diff line 116: OldMethod replacement evidence
+diff line 117: OldMethod replacement evidence
+diff line 118: OldMethod replacement evidence
+diff line 119: OldMethod replacement evidence
+diff line 120: OldMethod replacement evidence
+diff line 121: OldMethod replacement evidence
+diff line 122: OldMethod replacement evidence
+diff line 123: OldMethod replacement evidence
+diff line 124: OldMethod replacement evidence
+diff line 125: OldMethod replacement evidence
+diff line 126: OldMethod replacement evidence
+diff line 127: OldMethod replacement evidence
+diff line 128: OldMethod replacement evidence
+diff line 129: OldMethod replacement evidence
+diff line 130: OldMethod replacement evidence
+diff line 131: OldMethod replacement evidence
+diff line 132: OldMethod replacement evidence
+diff line 133: OldMethod replacement evidence
+diff line 134: OldMethod replacement evidence
+diff line 135: OldMethod replacement evidence
+diff line 136: OldMethod replacement evidence
+diff line 137: OldMethod replacement evidence
+diff line 138: OldMethod replacement evidence
+diff line 139: OldMethod replacement evidence
+diff line 140: OldMethod replacement evidence
+diff line 141: OldMethod replacement evidence
+diff line 142: OldMethod replacement evidence
+diff line 143: OldMethod replacement evidence
+diff line 144: OldMethod replacement evidence
+diff line 145: OldMethod replacement evidence
+diff line 146: OldMethod replacement evidence
+diff line 147: OldMethod replacement evidence
+diff line 148: OldMethod replacement evidence
+diff line 149: OldMethod replacement evidence
+diff line 150: OldMethod replacement evidence
+diff line 151: OldMethod replacement evidence
+diff line 152: OldMethod replacement evidence
+diff line 153: OldMethod replacement evidence
+diff line 154: OldMethod replacement evidence
+diff line 155: OldMethod replacement evidence
+diff line 156: OldMethod replacement evidence
+diff line 157: OldMethod replacement evidence
+diff line 158: OldMethod replacement evidence
+diff line 159: OldMethod replacement evidence
+diff line 160: OldMethod replacement evidence
+diff line 161: OldMethod replacement evidence
+diff line 162: OldMethod replacement evidence
+diff line 163: OldMethod replacement evidence
+diff line 164: OldMethod replacement evidence
+diff line 165: OldMethod replacement evidence
+diff line 166: OldMethod replacement evidence
+diff line 167: OldMethod replacement evidence
+diff line 168: OldMethod replacement evidence
+diff line 169: OldMethod replacement evidence
+diff line 170: OldMethod replacement evidence
+diff line 171: OldMethod replacement evidence
+diff line 172: OldMethod replacement evidence
+diff line 173: OldMethod replacement evidence
+diff line 174: OldMethod replacement evidence
+diff line 175: OldMethod replacement evidence
+diff line 176: OldMethod replacement evidence
+diff line 177: OldMethod replacement evidence
+diff line 178: OldMethod replacement evidence
+diff line 179: OldMethod replacement evidence
+diff line 180: OldMethod replacement evidence
+diff line 181: OldMethod replacement evidence
+diff line 182: OldMethod replacement evidence
+diff line 183: OldMethod replacement evidence
+diff line 184: OldMethod replacement evidence
+diff line 185: OldMethod replacement evidence
+diff line 186: OldMethod replacement evidence
+diff line 187: OldMethod replacement evidence
+diff line 188: OldMethod replacement evidence
+diff line 189: OldMethod replacement evidence
+diff line 190: OldMethod replacement evidence
+diff line 191: OldMethod replacement evidence
+diff line 192: OldMethod replacement evidence
+diff line 193: OldMethod replacement evidence
+diff line 194: OldMethod replacement evidence
+diff line 195: OldMethod replacement evidence
+diff line 196: OldMethod replacement evidence
+diff line 197: OldMethod replacement evidence
+diff line 198: OldMethod replacement evidence
+diff line 199: OldMethod replacement evidence
+diff line 200: OldMethod replacement evidence
+diff line 201: OldMethod replacement evidence
+diff line 202: OldMethod replacement evidence
+diff line 203: OldMethod replacement evidence
+diff line 204: OldMethod replacement evidence
+diff line 205: OldMethod replacement evidence
+diff line 206: OldMethod replacement evidence
+diff line 207: OldMethod replacement evidence
+diff line 208: OldMethod replacement evidence
+diff line 209: OldMethod replacement evidence
+diff line 210: OldMethod replacement evidence
+diff line 211: OldMethod replacement evidence
+diff line 212: OldMethod replacement evidence
+diff line 213: OldMethod replacement evidence
+diff line 214: OldMethod replacement evidence
+diff line 215: OldMethod replacement evidence
+diff line 216: OldMethod replacement evidence
+diff line 217: OldMethod replacement evidence
+diff line 218: OldMethod replacement evidence
+diff line 219: OldMethod replacement evidence
+diff line 220: OldMethod replacement evidence
+diff line 221: OldMethod replacement evidence
+diff line 222: OldMethod replacement evidence
+diff line 223: OldMethod replacement evidence
+diff line 224: OldMethod replacement evidence
+diff line 225: OldMethod replacement evidence
+diff line 226: OldMethod replacement evidence
+diff line 227: OldMethod replacement evidence
+diff line 228: OldMethod replacement evidence
+diff line 229: OldMethod replacement evidence
+diff line 230: OldMethod replacement evidence
+diff line 231: OldMethod replacement evidence
+diff line 232: OldMethod replacement evidence
+diff line 233: OldMethod replacement evidence
+diff line 234: OldMethod replacement evidence
+diff line 235: OldMethod replacement evidence
+diff line 236: OldMethod replacement evidence
+diff line 237: OldMethod replacement evidence
+diff line 238: OldMethod replacement evidence
+diff line 239: OldMethod replacement evidence
+diff line 240: OldMethod replacement evidence
+diff line 241: OldMethod replacement evidence
+diff line 242: OldMethod replacement evidence
+diff line 243: OldMethod replacement evidence
+diff line 244: OldMethod replacement evidence
+diff line 245: OldMethod replacement evidence
+diff line 246: OldMethod replacement evidence
+diff line 247: OldMethod replacement evidence
+diff line 248: OldMethod replacement evidence
+diff line 249: OldMethod replacement evidence
+diff line 250: OldMethod replacement evidence
+diff line 251: OldMethod replacement evidence
+diff line 252: OldMethod replacement evidence
+diff line 253: OldMethod replacement evidence
+diff line 254: OldMethod replacement evidence
+diff line 255: OldMethod replacement evidence
+diff line 256: OldMethod replacement evidence
+diff line 257: OldMethod replacement evidence
+diff line 258: OldMethod replacement evidence
+diff line 259: OldMethod replacement evidence
+diff line 260: OldMethod replacement evidence
+diff line 261: OldMethod replacement evidence
+diff line 262: OldMethod replacement evidence
+diff line 263: OldMethod replacement evidence
+diff line 264: OldMethod replacement evidence
+diff line 265: OldMethod replacement evidence
+diff line 266: OldMethod replacement evidence
+diff line 267: OldMethod replacement evidence
+diff line 268: OldMethod replacement evidence
+diff line 269: OldMethod replacement evidence
+diff line 270: OldMethod replacement evidence
+diff line 271: OldMethod replacement evidence
+diff line 272: OldMethod replacement evidence
+diff line 273: OldMethod replacement evidence
+diff line 274: OldMethod replacement evidence
+diff line 275: OldMethod replacement evidence
+diff line 276: OldMethod replacement evidence
+diff line 277: OldMethod replacement evidence
+diff line 278: OldMethod replacement evidence
+diff line 279: OldMethod replacement evidence
+diff line 280: OldMethod replacement evidence
+diff line 281: OldMethod replacement evidence
+diff line 282: OldMethod replacement evidence
+diff line 283: OldMethod replacement evidence
+diff line 284: OldMethod replacement evidence
+diff line 285: OldMethod replacement evidence
+diff line 286: OldMethod replacement evidence
+diff line 287: OldMethod replacement evidence
+diff line 288: OldMethod replacement evidence
+diff line 289: OldMethod replacement evidence
+diff line 290: OldMethod replacement evidence
+diff line 291: OldMethod replacement evidence
+diff line 292: OldMethod replacement evidence
+diff line 293: OldMethod replacement evidence
+diff line 294: OldMethod replacement evidence
+diff line 295: OldMethod replacement evidence
+diff line 296: OldMethod replacement evidence
+diff line 297: OldMethod replacement evidence
+diff line 298: OldMethod replacement evidence
+diff line 299: OldMethod replacement evidence
+diff line 300: OldMethod replacement evidence
+diff line 301: OldMethod replacement evidence
+diff line 302: OldMethod replacement evidence
+diff line 303: OldMethod replacement evidence
+diff line 304: OldMethod replacement evidence
+diff line 305: OldMethod replacement evidence
+diff line 306: OldMethod replacement evidence
+diff line 307: OldMethod replacement evidence
+diff line 308: OldMethod replacement evidence
+diff line 309: OldMethod replacement evidence
+diff line 310: OldMethod replacement evidence
+diff line 311: OldMethod replacement evidence
+diff line 312: OldMethod replacement evidence
+diff line 313: OldMethod replacement evidence
+diff line 314: OldMethod replacement evidence
+diff line 315: OldMethod replacement evidence
+diff line 316: OldMethod replacement evidence
+diff line 317: OldMethod replacement evidence
+diff line 318: OldMethod replacement evidence
+diff line 319: OldMethod replacement evidence
+diff line 320: OldMethod replacement evidence
+diff line 321: OldMethod replacement evidence
+diff line 322: OldMethod replacement evidence
+diff line 323: OldMethod replacement evidence
+diff line 324: OldMethod replacement evidence
+diff line 325: OldMethod replacement evidence
+diff line 326: OldMethod replacement evidence
+diff line 327: OldMethod replacement evidence
+diff line 328: OldMethod replacement evidence
+diff line 329: OldMethod replacement evidence
+diff line 330: OldMethod replacement evidence
+diff line 331: OldMethod replacement evidence
+diff line 332: OldMethod replacement evidence
+diff line 333: OldMethod replacement evidence
+diff line 334: OldMethod replacement evidence
+diff line 335: OldMethod replacement evidence
+diff line 336: OldMethod replacement evidence
+diff line 337: OldMethod replacement evidence
+diff line 338: OldMethod replacement evidence
+diff line 339: OldMethod replacement evidence
+diff line 340: OldMethod replacement evidence
+diff line 341: OldMethod replacement evidence
+diff line 342: OldMethod replacement evidence
+diff line 343: OldMethod replacement evidence
+diff line 344: OldMethod replacement evidence
+diff line 345: OldMethod replacement evidence
+diff line 346: OldMethod replacement evidence
+diff line 347: OldMethod replacement evidence
+diff line 348: OldMethod replacement evidence
+diff line 349: OldMethod replacement evidence
+diff line 350: OldMethod replacement evidence
+diff line 351: OldMethod replacement evidence
+diff line 352: OldMethod replacement evidence
+diff line 353: OldMethod replacement evidence
+diff line 354: OldMethod replacement evidence
+diff line 355: OldMethod replacement evidence
+diff line 356: OldMethod replacement evidence
+diff line 357: OldMethod replacement evidence
+diff line 358: OldMethod replacement evidence
+diff line 359: OldMethod replacement evidence
+diff line 360: OldMethod replacement evidence
+diff line 361: OldMethod replacement evidence
+diff line 362: OldMethod replacement evidence
+diff line 363: OldMethod replacement evidence
+diff line 364: OldMethod replacement evidence
+diff line 365: OldMethod replacement evidence
+diff line 366: OldMethod replacement evidence
+diff line 367: OldMethod replacement evidence
+diff line 368: OldMethod replacement evidence
+diff line 369: OldMethod replacement evidence
+diff line 370: OldMethod replacement evidence
+diff line 371: OldMethod replacement evidence
+diff line 372: OldMethod replacement evidence
+diff line 373: OldMethod replacement evidence
+diff line 374: OldMethod replacement evidence
+diff line 375: OldMethod replacement evidence
+diff line 376: OldMethod replacement evidence
+diff line 377: OldMethod replacement evidence
+diff line 378: OldMethod replacement evidence
+diff line 379: OldMethod replacement evidence
+diff line 380: OldMethod replacement evidence
+diff line 381: OldMethod replacement evidence
+diff line 382: OldMethod replacement evidence
+diff line 383: OldMethod replacement evidence
+diff line 384: OldMethod replacement evidence
+diff line 385: OldMethod replacement evidence
+diff line 386: OldMethod replacement evidence
+diff line 387: OldMethod replacement evidence
+diff line 388: OldMethod replacement evidence
+diff line 389: OldMethod replacement evidence
+diff line 390: OldMethod replacement evidence
+diff line 391: OldMethod replacement evidence
+diff line 392: OldMethod replacement evidence
+diff line 393: OldMethod replacement evidence
+diff line 394: OldMethod replacement evidence
+diff line 395: OldMethod replacement evidence
+diff line 396: OldMethod replacement evidence
+diff line 397: OldMethod replacement evidence
+diff line 398: OldMethod replacement evidence
+diff line 399: OldMethod replacement evidence
```
## expected
```text
DiffPromptHasReference=True
DiffPromptReferenceIsAbsolute=True
DiffPromptHasTail=False
DiffSpillFile=pattern-review-diff-projection-ff22212a45c0fd1b.patch
DiffSpillHasTail=True
DiffPromptArtifacts=Pattern review diff
```
# Transform pattern review request stays scheduled for partial claims
## scenario
```json
{ "operation": "partial-claims" }
```
## contract assessment
```json
{
  "evidenceAssessmentId": "assessment-partial-review",
  "inputHash": "input-partial-review",
  "requirements": [
    { "requirementId": "requirement-target", "patternInstanceId": "instance-target", "patternId": "new-call", "form": "ensure", "formRole": "target", "status": "unverified", "reason": "ambiguous-attribution", "basis": "review-unverified" },
    { "requirementId": "requirement-forbidden", "patternInstanceId": "instance-forbidden", "patternId": "no-workaround", "form": "forbid", "formRole": "forbidden", "status": "unverified", "reason": "fact-unavailable", "basis": "review-unverified" }
  ],
  "reviewRequests": [
    {
      "requestId": "review-partial",
      "evidenceAssessmentId": "assessment-partial-review",
      "inputHash": "input-partial-review",
      "requirementIds": ["requirement-target", "requirement-forbidden"]
    }
  ]
}
```
## evidence current diff
```json
{ "filePath": "file1.cs", "changeType": "Modified", "diffDigest": "sha256:partial-review" }
```
## diff current
```diff
@@ -1 +1,2 @@
-OldCall();
+NewCall();
+NoWorkaround();
```
## claims review
```json
[
  {
    "claimId": "claim-target",
    "requirementIds": ["requirement-target"],
    "status": "satisfied",
    "evidenceSpans": [{ "anchors": ["R1"] }],
    "rationale": "The target call is present."
  },
  {
    "claimId": "claim-forbidden",
    "requirementIds": ["requirement-forbidden"],
    "status": "violated",
    "evidenceSpans": [{ "anchors": ["R2"] }],
    "rationale": "The forbidden workaround remains."
  },
  {
    "claimId": "claim-explicit",
    "requirementIds": ["requirement-target", "requirement-forbidden"],
    "status": "satisfied",
    "evidenceSpans": [{ "anchors": ["R1", "R2"] }],
    "rationale": "One explicitly enumerated review covers both requirements."
  }
]
```
## expected
```text
AfterPartialRequestStatus=scheduled
AfterPartialClaims=1
  partial:requirement-forbidden:unverified:review-unverified
  partial:requirement-target:unverified:review-validated
AfterCompleteRequestStatus=completed
AfterCompleteClaims=2
  complete:requirement-forbidden:unverified:review-validated
  complete:requirement-target:unverified:review-validated
```
# Transform pattern review reviewed scope validation
## scenario
```json
{ "operation": "pattern-scope-validation" }
```
## contract assessment
```json
{
  "evidenceAssessmentId": "assessment-scope-validation",
  "inputHash": "input-assessment-scope-validation",
  "targetId": "default",
  "requirements": [
    {
      "requirementId": "requirement-forbidden",
      "patternInstanceId": "instance-forbidden",
      "patternId": "deterministic-forbidden",
      "patternRole": "forbidden-pattern",
      "form": "forbid",
      "formRole": "forbidden",
      "capability": "semantic",
      "status": "unverified",
      "reason": "fact-unavailable",
      "basis": "review-unverified"
    }
  ],
  "reviewRequests": [
    {
      "requestId": "review-assessment-scope-validation",
      "evidenceAssessmentId": "assessment-scope-validation",
      "inputHash": "input-assessment-scope-validation",
      "targetId": "default",
      "requirementIds": ["requirement-forbidden"]
    }
  ]
}
```
## claims scope
```json
[
  { "claimId": "missing-scope", "status": "satisfied", "rationale": "Scope-backed absence claim." },
  {
    "claimId": "incomplete-scope",
    "status": "satisfied",
    "reviewedScope": { "complete": false, "files": ["file1.cs"], "rationale": "Scope was sampled only." },
    "rationale": "Scope-backed absence claim."
  },
  {
    "claimId": "complete-empty-scope",
    "status": "satisfied",
    "reviewedScope": { "complete": true, "rationale": "Scope flag without reviewed inputs is not enough." },
    "rationale": "Scope-backed absence claim."
  },
  {
    "claimId": "complete-scope",
    "status": "satisfied",
    "reviewedScope": { "complete": true, "files": ["file1.cs"], "searches": ["forbidden workaround scan"], "rationale": "The changed file and search covered the review packet." },
    "rationale": "Scope-backed absence claim."
  }
]
```
## expected
```text
# Reviewed scope validation
complete-empty-scope: Validation=rejected, Reason=missing-evidence-span, ScopeComplete=True
complete-scope: Validation=accepted, Reason=none, ScopeComplete=True
incomplete-scope: Validation=rejected, Reason=missing-evidence-span, ScopeComplete=False
missing-scope: Validation=rejected, Reason=missing-evidence-span, ScopeComplete=none
```
# Transform review diff anchor resolver shared
## scenario
```json
{ "operation": "diff-anchor" }
```
## contract anchors
```json
{
  "validAnchors": ["L10", "R10"],
  "singleAnchor": ["R10"],
  "unknownAnchors": ["R99"],
  "unknownDiffId": "diff:missing"
}
```
## evidence current diff
```json
{ "targetId": "default", "filePath": "file1.cs", "changeType": "Modified", "diffDigest": "sha256:resolver" }
```
## diff current
```diff
@@ -10,2 +10,2 @@
-OldCall();
+NewCall();
+NoWorkaround();
```
## expected
```text
# Shared review diff anchor resolver
Valid=none
MissingDiff=missing-diff-id
UnknownDiff=unknown-diff-id
MissingAnchor=missing-anchor
UnknownAnchor=unknown-anchor
PatternQuote=-OldCall();\n+NewCall();
IssueQuote=OldCall();\nNewCall();
Side=mixed, Start=10, End=10, Hash=sha256:resolver
```
# Transform review domain helpers
## scenario
```json
{ "operation": "domain-helpers" }
```
## contract helpers
```json
{ "patch": "first\r\nsecond", "verdicts": ["PASS", "fail", "Unknown", "invalid"], "identity": "review-helper" }
```
## expected
```text
Indented=    first|    second
Verdicts=pass,fail,unknown,none
ShortHash=25848551b40ef697
```
# Transform review final event taxonomy
## scenario
```json
{ "operation": "final-event-taxonomy" }
```
## contract classification
```json
{
  "executionRevision": 3,
  "fileCount": 2,
  "diffCount": 4,
  "addedLineCount": 12,
  "deletedLineCount": 3,
  "editCount": 6,
  "editGroupCount": 2,
  "shapeCount": 8,
  "shapeBindingCount": 9,
  "diagnosticCount": 0,
  "edgeCount": 5,
  "issueEdgeCount": 3,
  "patternEdgeCount": 2,
  "matchedIssueCount": 3,
  "unmatchedIssueCount": 1,
  "derivedRelationCount": 4,
  "candidateSetCount": 2,
  "ambiguousCandidateSetCount": 1,
  "possibleIssueEditPairCount": 12,
  "candidateIssueEditPairCount": 3,
  "persistedIssueMatchCount": 2,
  "ambiguousIssueCount": 1
}
```
## contract events
```json
{
  "status": "completed",
  "severity": "info",
  "evidenceAssessmentId": "assessment-review-events",
  "issueCaptureId": "issue-review-events",
  "patternBatchCount": 1,
  "issueBatchCount": 2,
  "queueItemId": "queue-review-events",
  "queueAttempt": 1,
  "pass": 3
}
```
## expected
```text
classification.mechanical.completed: Category=classification, Severity=info, Status=completed, Summary=Mechanical classification completed with 2 edit group(s) and 5 correlation edge(s)
classification.semantic.completed: Category=classification, Severity=info, Status=completed, Summary=Semantic classification completed
classification.semantic.completed: Category=classification, Severity=info, Status=synchronized, Summary=Semantic classification synchronized
review.completed: Category=review, Severity=info, Status=completed, Summary=Review completed with status `completed`
```
# Transform review plan batches every location
## scenario
```json
{ "operation": "plan-batches-locations" }
```
## contract plan
```json
{ "targetId": "target", "maxCharacters": 180 }
```
## contract edit groups
```json
[
  {
    "editGroupId": "edit-group-small",
    "shapeName": "syntactic",
    "removed": "OLD",
    "added": "NEW",
    "locations": [
      { "locationId": "small-b", "editKey": "edit-2", "file": "b.cs", "line": 20, "context": "second context", "evidence": [] },
      { "locationId": "small-a", "editKey": "edit-1", "file": "a.cs", "line": 10, "context": "first context", "evidence": [] },
      { "locationId": "small-c", "editKey": "edit-3", "file": "c.cs", "line": 30, "context": "third context", "evidence": [] }
    ]
  },
  {
    "editGroupId": "edit-group-oversized",
    "shapeName": "syntactic",
    "added": "ADDED",
    "locations": [
      { "locationId": "large", "editKey": "edit-4", "file": "large.cs", "line": 40, "context": "xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx", "evidence": [] }
    ]
  }
]
```
## contract duplicate edit group
```json
[
  {
    "editGroupId": "edit-group-duplicate",
    "shapeName": "syntactic",
    "removed": "old",
    "added": "new",
    "locations": [
      { "locationId": "duplicate", "editKey": "edit-5", "file": "duplicate.cs", "line": 50, "context": "first context", "evidence": [] },
      { "locationId": "duplicate", "editKey": "edit-6", "file": "duplicate.cs", "line": 60, "context": "second context", "evidence": [] }
    ]
  }
]
```
## expected
```text
Target=target, Locations=4, EditGroups=2
# edit-group-small: locations=3, batches=3
  Batch=0, chars=146, oversized=False, locations=small-a, sharedOccurrences=1
  Prompt:
    Edit group: edit-group-small
    Shape: syntactic
    Removed: OLD
    Added: NEW
    Evidence: none
    
    Location: small-a
    File: a.cs:10
    Evidence: none
    first context
  Batch=1, chars=147, oversized=False, locations=small-b, sharedOccurrences=1
  Prompt:
    Edit group: edit-group-small
    Shape: syntactic
    Removed: OLD
    Added: NEW
    Evidence: none
    
    Location: small-b
    File: b.cs:20
    Evidence: none
    second context
  Batch=2, chars=146, oversized=False, locations=small-c, sharedOccurrences=1
  Prompt:
    Edit group: edit-group-small
    Shape: syntactic
    Removed: OLD
    Added: NEW
    Evidence: none
    
    Location: small-c
    File: c.cs:30
    Evidence: none
    third context
# edit-group-oversized: locations=1, batches=1
  Batch=0, chars=324, oversized=True, locations=large, sharedOccurrences=1
  Prompt:
    Edit group: edit-group-oversized
    Shape: syntactic
    Removed: (none)
    Added: ADDED
    Evidence: none
    
    Location: large
    File: large.cs:40
    Evidence: none
    xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx
DuplicateLocation=ExceptionType: InvalidOperationException
```
# Transform review plan carries evidence and pending assignments
## scenario
```json
{ "operation": "plan-evidence-assignments" }
```
## contract plan
```json
{ "targetId": "target", "maxCharacters": 1000 }
```
## contract edit groups
```json
[
  {
    "editGroupId": "edit-group-evidence",
    "shapeName": "syntactic",
    "removed": "##",
    "locations": [
      {
        "locationId": "correlated",
        "editKey": "edit-1",
        "file": "macro.h",
        "line": 12,
        "context": "before: name ## value\nafter: name value",
        "evidence": [
          { "kind": "issue", "id": "issue-1", "status": "resolved" },
          { "kind": "pattern", "id": "remove-paste", "role": "find", "status": "resolved" }
        ]
      },
      { "locationId": "pending", "editKey": "edit-2", "file": "cleanup.h", "line": 50, "context": "before: blank\nafter: none", "evidence": [] }
    ]
  }
]
```
## expected
```text
Target=target, Locations=2, EditGroups=1
# edit-group-evidence: locations=2, batches=1
  Batch=0, chars=378, oversized=False, locations=pending,correlated, sharedOccurrences=1
  Prompt:
    Edit group: edit-group-evidence
    Shape: syntactic
    Removed: ##
    Added: (none)
    Evidence: issue:issue-1:none:resolved,pattern:remove-paste:find:resolved
    
    Location: pending
    File: cleanup.h:50
    Evidence: none
    before: blank
    after: none
    
    Location: correlated
    File: macro.h:12
    Evidence: issue:issue-1:none:resolved,pattern:remove-paste:find:resolved
    before: name ## value
    after: name value
```
# Transform review projects arbitrary nested groups and one unclassified root
## scenario
```json
{ "operation": "recursive-groups" }
```
## contract grouping
```json
{ "reviewId": "other-review", "excludedGroupId": "group-repeated" }
```
## contract semantic groups
```json
[
  { "id": "semantic-group:root", "label": "Migration", "description": "All migration changes." },
  { "id": "semantic-group:updates", "parentId": "semantic-group:root", "label": "Call updates" },
  { "id": "semantic-group:repeated", "parentId": "semantic-group:root", "label": "Repeated migration", "description": "The migration occurs in more than three locations." },
  { "id": "semantic-group:a", "parentId": "semantic-group:updates", "label": "Update call A" },
  { "id": "semantic-group:b", "parentId": "semantic-group:updates", "label": "Update call B" },
  { "id": "semantic-group:c", "parentId": "semantic-group:root", "label": "Update call C" }
]
```
## contract classifications
```json
[
  { "editGroupId": "group-repeated", "semanticGroupId": "semantic-group:repeated", "changeLabel": "Update repeated calls", "rationale": "The same migration repeats across several files." },
  { "editGroupId": "group-a", "semanticGroupId": "semantic-group:a", "changeLabel": "Update call A", "rationale": "The call moves to its current form." },
  { "editGroupId": "group-b", "semanticGroupId": "semantic-group:b", "changeLabel": "Update call B", "rationale": "The call moves to its current form." },
  { "editGroupId": "group-c", "semanticGroupId": "semantic-group:c", "changeLabel": "Update call C", "rationale": "The call moves to its current form." }
]
```
## contract edit groups
```json
[
  {
    "id": "group-repeated", "shapeName": "syntactic", "beforeShape": "old", "afterShape": "new",
    "edits": [
      { "filePath": "repeated-a.cs", "scopeId": "target", "editKey": "repeated-a", "hunkIndex": 1, "oldStart": 1, "oldCount": 1, "newStart": 1, "newCount": 1 },
      { "filePath": "repeated-b.cs", "scopeId": "target", "editKey": "repeated-b", "hunkIndex": 1, "oldStart": 2, "oldCount": 1, "newStart": 2, "newCount": 1 },
      { "filePath": "repeated-c.cs", "scopeId": "target", "editKey": "repeated-c", "hunkIndex": 1, "oldStart": 3, "oldCount": 1, "newStart": 3, "newCount": 1 },
      { "filePath": "repeated-d.cs", "scopeId": "target", "editKey": "repeated-d", "hunkIndex": 1, "oldStart": 4, "oldCount": 1, "newStart": 4, "newCount": 1 }
    ]
  },
  {
    "id": "group-a", "shapeName": "syntactic", "beforeShape": "old-a", "afterShape": "new-a",
    "edits": [{ "filePath": "a.cs", "scopeId": "target", "editKey": "a", "hunkIndex": 1, "oldStart": 5, "oldCount": 1, "newStart": 5, "newCount": 1 }]
  },
  {
    "id": "group-b", "shapeName": "syntactic", "beforeShape": "old-b", "afterShape": "new-b",
    "edits": [
      { "filePath": "b-a.cs", "scopeId": "target", "editKey": "b-a", "hunkIndex": 1, "oldStart": 6, "oldCount": 1, "newStart": 6, "newCount": 1 },
      { "filePath": "b-b.cs", "scopeId": "target", "editKey": "b-b", "hunkIndex": 1, "oldStart": 7, "oldCount": 1, "newStart": 7, "newCount": 1 }
    ]
  },
  {
    "id": "group-c", "shapeName": "syntactic", "beforeShape": "old-c", "afterShape": "new-c",
    "edits": [
      { "filePath": "c-a.cs", "scopeId": "target", "editKey": "c-a", "hunkIndex": 1, "oldStart": 8, "oldCount": 1, "newStart": 8, "newCount": 1 },
      { "filePath": "c-b.cs", "scopeId": "target", "editKey": "c-b", "hunkIndex": 1, "oldStart": 9, "oldCount": 1, "newStart": 9, "newCount": 1 },
      { "filePath": "c-c.cs", "scopeId": "target", "editKey": "c-c", "hunkIndex": 1, "oldStart": 10, "oldCount": 1, "newStart": 10, "newCount": 1 }
    ]
  },
  {
    "id": "group-unclassified", "shapeName": "syntactic", "beforeShape": "old-unclassified", "afterShape": "new-unclassified",
    "edits": [{ "filePath": "unclassified.cs", "scopeId": "target", "editKey": "unclassified", "hunkIndex": 1, "oldStart": 11, "oldCount": 1, "newStart": 11, "newCount": 1 }]
  }
]
```
## expected
```text
Groups=semantic-group:root(semantic-group:repeated,semantic-group:updates(semantic-group:b,semantic-group:a),semantic-group:c) > system:unclassified-changes
Status=partial
Unclassified=Unclassified changes|Changes that could not get classified.|system|Changes=1|Edits=1|Locations=1
Scope=group:system:unclassified-changes
ChildGroups=system:unclassified-changes
UnclassifiedChanges=1:True:True
RootStats=10:10:10:10
PageSizes=3,3,3,1
PagedLocations=group-repeated:repeated-a.cs,group-repeated:repeated-b.cs,group-repeated:repeated-c.cs,group-repeated:repeated-d.cs,group-b:b-a.cs,group-b:b-b.cs,group-a:a.cs,group-c:c-a.cs,group-c:c-b.cs,group-c:c-c.cs
Representatives=target-a:shared.cs:1/1,target-b:shared.cs:1/1,target-a:diverse.cs:1/1|Total=4|Next=False
TargetRepresentatives=target-a:shared.cs:1/1,target-a:diverse.cs:1/1,target-a:shared.cs:2/1
StaleCursorRejected=True
TargetFilter=0:0:False
TargetCursorRejected=True
Safeguard=semantic-group:root(semantic-group:updates(semantic-group:b,semantic-group:a),semantic-group:c) > system:unclassified-changes
```
# Transform review scope revision uses stable identities
## scenario
```json
{ "operation": "scope-revision-stable" }
```
## contract revisions
```json
{ "locationKey": "location-key", "regionKey": "region", "shiftedNewStart": 500, "shiftedHunkIndex": 99, "ambiguousEditKey": "ambiguous:edit" }
```
## contract review index
```json
{
  "changes": {
    "change-key": { "key": "change-key", "editGroupId": "edit-group", "shapeName": "syntactic", "removed": "old", "added": "new", "locationKeys": ["location-key"] }
  },
  "locations": {
    "location-key": {
      "key": "location-key", "editGroupId": "edit-group", "targetId": "target", "editKey": "stable-edit",
      "file": "src/file.cs", "hunkIndex": 1, "oldStart": 10, "oldCount": 1, "newStart": 10, "newCount": 1
    }
  },
  "regions": {
    "region": { "locationKey": "location-key", "hunkIndex": 1, "addedLineCount": 1, "deletedLineCount": 1 }
  }
}
```
## expected
```text
PositionIndependent=True
AmbiguousPersistable=True
AmbiguousCarryForwardDisabled=True
```
# Transform review summary observations are deterministic
## scenario
```json
{
  "operation": "summary-observation-ordering",
  "summary": "The transform updates two change areas and has validation results requiring attention."
}
```
## semantic observations
```json
[
  {
    "text": "The primary API migration spans two files.",
    "scopes": [
      { "kind": "group", "key": "group:api" }
    ]
  },
  {
    "text": "One generated change has no visible source difference.",
    "scopes": [
      { "kind": "group", "key": "group:no-visible-change" }
    ]
  }
]
```
## attention group scopes
```json
[
  "group:no-visible-change"
]
```
## built-in group
```json
{
  "key": "group:whitespace",
  "groupId": "builtin:compose:whitespace-only-change",
  "label": "whitespace-only changes",
  "kind": "builtin",
  "fileCount": 3,
  "locationCount": 4
}
```
## validation finding
```json
{
  "scopeKey": "validation:build",
  "validationId": "build",
  "failedTargetIds": ["target-a", "target-b"],
  "missingTargetIds": ["target-c"]
}
```
## expected
```text
Summary=The transform updates two change areas and has validation results requiring attention. 2 validations across 2 targets are reported as failed, and 1 validation across 1 target has no current result.
1. The primary API migration spans two files. attention=False scopes=group
2. One generated change has no visible source difference. attention=True scopes=group
3. 3 files contain whitespace-only changes. Consider checking if these are intended. attention=True scopes=group
4. Validation build failed for 2 affected targets. attention=True scopes=validation
5. Validation build has no current result for 1 affected target. attention=True scopes=validation
```
# Transform semantic classification plan carries across targets
## scenario
```json
{ "operation": "semantic-plan-across-targets" }
```
## contract plan
```json
{
  "editGroupId": "edit-group-shared",
  "parallelPath": "src/parallel.cs",
  "parallelTargetId": "parallel-target",
  "parallelEditKey": "edit-parallel",
  "parallelLine": 1,
  "reviewKind": "issue",
  "reviewId": "issue-1",
  "reviewStatus": "resolved",
  "reviewExplanation": "The replacement resolves the diagnostic.",
  "changeLabel": "Applied the expected replacement",
  "rationale": "The current diff satisfies the contract pattern.",
  "confidence": "high",
  "classifiedAt": "1970-01-01T00:00:00Z",
  "changedReviewExplanation": "The semantic grounding changed.",
  "additionalPath": "src/additional.cs",
  "additionalEditKey": "edit-additional",
  "additionalLine": 2
}
```
## contract primary edit
```json
{
  "filePath": "src/shared.cs",
  "scopeId": "target",
  "editKey": "edit-shared",
  "hunkIndex": 1,
  "oldStart": 1,
  "oldCount": 1,
  "newStart": 1,
  "newCount": 1
}
```
## diff current
```diff
diff --git a/src/shared.cs b/src/shared.cs
--- a/src/shared.cs
+++ b/src/shared.cs
@@ -1 +1 @@
-OLD
+NEW
```
## expected
```text
Initial dirty=1 carried=0 targets=2 representatives=1
Unchanged dirty=0 carried=1
Changed review dirty=1 carried=0
Changed metrics dirty=1 carried=0
ExistingGroups=
```
# Transform semantic hierarchy reduction preserves every leaf
## scenario
```json
{
  "operation": "semantic-hierarchy-reduction",
  "promptTokenLimit": 500
}
```
## semantic groups
```json
[
  {
    "semanticGroupId": "semantic-group:trace-format",
    "label": "Normalize trace formatting",
    "description": "Keep trace messages consistently formatted.",
    "editGroupCount": 2,
    "editCount": 10
  },
  {
    "semanticGroupId": "semantic-group:trace-route",
    "label": "Route trace output",
    "description": "Send trace messages through the current provider.",
    "editGroupCount": 1,
    "editCount": 8
  },
  {
    "semanticGroupId": "semantic-group:diagnostic-format",
    "label": "Normalize diagnostic formatting",
    "description": "Keep diagnostic messages consistently formatted.",
    "editGroupCount": 2,
    "editCount": 7
  },
  {
    "semanticGroupId": "semantic-group:diagnostic-route",
    "label": "Route diagnostic output",
    "description": "Send diagnostics through the current provider.",
    "editGroupCount": 1,
    "editCount": 6
  }
]
```
## hierarchy reports
```json
[
  [
    {
      "semanticGroupId": "semantic-group:trace-format",
      "proposedParentKey": "runtime-output",
      "proposedParentLabel": "Modernize runtime output",
      "proposedParentDescription": "Update trace and diagnostic output together."
    },
    {
      "semanticGroupId": "semantic-group:trace-route",
      "proposedParentKey": "runtime-output",
      "proposedParentLabel": "Modernize runtime output",
      "proposedParentDescription": "Update trace and diagnostic output together."
    }
  ],
  [
    {
      "semanticGroupId": "semantic-group:diagnostic-format",
      "proposedParentKey": "runtime-output",
      "proposedParentLabel": "Modernize runtime output",
      "proposedParentDescription": "Update trace and diagnostic output together."
    },
    {
      "semanticGroupId": "semantic-group:diagnostic-route",
      "proposedParentKey": "runtime-output",
      "proposedParentLabel": "Modernize runtime output",
      "proposedParentDescription": "Update trace and diagnostic output together."
    }
  ],
  [
    {
      "semanticGroupId": "semantic-group:runtime-output",
      "isRoot": true
    }
  ]
]
```
## expected
```text
Sessions=3
Groups=semantic-group:runtime-output:Modernize runtime output
Placements=semantic-group:diagnostic-format:semantic-group:runtime-output,semantic-group:diagnostic-route:semantic-group:runtime-output,semantic-group:trace-format:semantic-group:runtime-output,semantic-group:trace-route:semantic-group:runtime-output
RemainingActions=0
```
# Transform semantic overflow splits group batches
## scenario
```json
{
  "operation": "semantic-group-overflow"
}
```
## semantic edit groups
```json
[
  {
    "editGroupId": "edit-group-a",
    "shapeName": "syntactic",
    "beforeShape": "old_call",
    "afterShape": "new_call",
    "editCount": 3,
    "fileCount": 2,
    "scopeCount": 1,
    "inputHash": "hash-a"
  },
  {
    "editGroupId": "edit-group-b",
    "shapeName": "syntactic",
    "beforeShape": "old_name",
    "afterShape": "new_name",
    "editCount": 2,
    "fileCount": 2,
    "scopeCount": 1,
    "inputHash": "hash-b"
  }
]
```
## group reports
```json
[
  [
    {
      "editGroupId": "edit-group-a",
      "proposedGroupKey": "current-call",
      "proposedGroupLabel": "Adopt the current call",
      "proposedGroupDescription": "Replace calls to an obsolete API.",
      "changeLabel": "Updated the obsolete call",
      "rationale": "The structural replacement uses the current API."
    }
  ],
  [
    {
      "editGroupId": "edit-group-b",
      "proposedGroupKey": "current-name",
      "proposedGroupLabel": "Adopt the current name",
      "proposedGroupDescription": "Replace an obsolete generated name.",
      "changeLabel": "Updated the obsolete name",
      "rationale": "The structural replacement uses the current name."
    }
  ]
]
```
## expected
```text
Sessions=2
Groups=semantic-group:current-call,semantic-group:current-name
Classifications=edit-group-a:semantic-group:current-call,edit-group-b:semantic-group:current-name
```
# Transform semantic representative diversity preserves complete context
## scenario
```json
{
  "operation": "semantic-representative-diversity",
  "representativeLimit": 4
}
```
## representative edits
```json
[
  { "scopeId": "target-a", "filePath": "src/one.cs", "line": 1, "before": "old-one", "after": "new-one" },
  { "scopeId": "target-a", "filePath": "src/two.cs", "line": 2, "before": "old-two", "after": "new-two" },
  { "scopeId": "target-b", "filePath": "src/one.cs", "line": 3, "before": "old-three", "after": "new-three" },
  { "scopeId": "target-b", "filePath": "src/three.cs", "line": 4, "before": "old-four", "after": "new-four" },
  { "scopeId": "target-a", "filePath": "src/four.cs", "line": 5, "before": "old-five", "after": "new-five" },
  { "scopeId": "target-b", "filePath": "src/five.cs", "line": 6, "before": "old-six", "after": "new-six" }
]
```
## expected
```text
Selected=target-a:src/one.cs,target-b:src/one.cs,target-a:src/two.cs,target-b:src/three.cs
Omitted=2
CompleteHasLast=True
Tools=view
Attachments=1
```
# Transform source revision invalidates pattern instances
## scenario
```json
{ "operation": "source-revision-invalidation" }
```
## contract source revision
```json
{
  "filePath": "file1.cs",
  "materializedAt": "2026-07-05T10:00:00Z", "materializedPassSummary": "Observed the current signature.",
  "invalidatedAt": "2026-07-05T10:01:00Z", "invalidatedPassSummary": "Changed source after classification."
}
```
## contract patterns
```json
[
  {
    "id": "create-context-signature",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "CreateContext signature",
    "description": "Update CreateContext signature when the old override exists.",
    "find": {
      "kind": "regex",
      "pattern": "CreateContext\\(AstFile\\s+file,\\s*GraphUnit\\s+unit\\s*=\\s*null\\)",
      "example": "public override AstContext CreateContext(AstFile file, GraphUnit unit = null)",
      "placeholders": ["null"]
    },
    "ensure": {
      "kind": "exact",
      "pattern": "public override AstContext CreateContext(CodeGraph graph, AstFile file, ProjectFile projectFile)"
    }
  }
]
```
## source after
```csharp
class Factory
{
    public override AstContext CreateContext(AstFile file, GraphUnit unit = null) => null;
}
```
## evidence files
```json
{
  "targetId": "authored-target", "pass": 1, "captureId": "source-revision-patterns",
  "executionRevision": 1, "source": "workspace-diff", "status": "captured",
  "requestedMode": "Unstaged", "actualMode": "Unstaged", "changedFileCount": 1,
  "baselineChangeCount": 0, "finalChangeCount": 1, "preexistingUnchangedCount": 0,
  "capturedAt": "2026-07-05T10:00:00Z",
  "changes": [
    {
      "ordinal": 1, "path": "file1.cs", "changeType": "Modified",
      "diffDigest": "sha256:source-revision-patterns",
      "hunksJson": "[{\"oldStart\":1,\"oldLines\":4,\"newStart\":1,\"newLines\":4,\"deletedLines\":[3],\"addedLines\":[3]}]",
      "addedLineCount": 1, "deletedLineCount": 1, "evidenceStatus": "captured"
    }
  ]
}
```
## diff current
```diff
diff --git a/file1.cs b/file1.cs
--- a/file1.cs
+++ b/file1.cs
@@ -1,4 +1,4 @@
 class Factory
 {
-    public override AstContext CreateContext(AstFile file, GraphUnit unit = default) => null;
+    public override AstContext CreateContext(AstFile file, GraphUnit unit = null) => null;
 }
```
## expected
```text
MaterializedInstances=1
MaterializedSourceRevision=1
create-context-signature: Status=unverified, Reason=ambiguous-attribution, Occurrences=1
InvalidatedSourceRevision=2
CurrentInstances=0
```
