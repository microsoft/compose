# Transform decision failure governance events
## scenario
```json
{
  "operation": "failure-governance",
  "fixtureSeed": "service-contract-unblocked"
}
```
## decision script
```json
{ "targetId": "alpha-api", "queueItemId": "queue-alpha", "attempt": 1, "patternScope": "old-call", "stage": "evaluate", "exceptionMessage": "Decision agent did not report a decision." }
```
## pattern instances
```json
{
  "targetId": "authored-target", "pass": 1, "captureId": "failure-governance-patterns",
  "executionRevision": 1, "source": "workspace-diff", "status": "captured",
  "requestedMode": "Unstaged", "actualMode": "Unstaged", "changedFileCount": 1,
  "baselineChangeCount": 0, "finalChangeCount": 1, "preexistingUnchangedCount": 0,
  "capturedAt": "2026-04-30T12:00:00Z",
  "changes": [
    {
      "ordinal": 1, "path": "alpha.cs", "changeType": "Modified",
      "diffDigest": "sha256:failure-governance-patterns",
      "hunksJson": "[{\"oldStart\":1,\"oldLines\":1,\"newStart\":1,\"newLines\":1,\"deletedLines\":[1],\"addedLines\":[1]}]",
      "addedLineCount": 1, "deletedLineCount": 1, "evidenceStatus": "captured"
    }
  ]
}
```
## diff current
```diff
diff --git a/alpha.cs b/alpha.cs
--- a/alpha.cs
+++ b/alpha.cs
@@ -1 +1 @@
-public class Alpha { void M() { OldCall(); int marker = 0; } }
+public class Alpha { void M() { OldCall(); } }
```
## expected
```text
DecisionEvents=3
decision.started: Category=governance, Severity=debug, Status=started, Decision=none, Target=alpha-api, Item=queue-alpha, Attempt=1, Pass=1, Summary=Decision evaluation started, Reason=none
  Attributes=patternScope=old-call
decision.evidence: Category=governance, Severity=debug, Status=evidence, Decision=none, Target=alpha-api, Item=queue-alpha, Attempt=1, Pass=1, Summary=Decision evidence collected, Reason=none
  Attributes=patternScope=old-call, completedPassCount=1, changedFiles=1, failedValidationCount=1, requiredValidationCount=2, currentValidationCount=1, isValidationStale=False, patternResolvedCount=0, patternUnresolvedCount=1, patternUnverifiedCount=0, allowedDecisions=[Resume], noProgressCount=0, noProgressLimit=3, iterationPassCount=1, passLimit=50, decisionTagCount=0
decision.failed: Category=governance, Severity=error, Status=failed, Decision=none, Target=alpha-api, Item=queue-alpha, Attempt=1, Pass=1, Summary=Decision evaluation failed, Reason=Decision agent did not report a decision.
  Attributes=stage=evaluate, exceptionType=InvalidOperationException
```
# Transform decision governance events
## scenario
```json
{
  "operation": "governance-events",
  "fixtureSeed": "service-contract-unblocked"
}
```
## decision script
```json
{
  "targetId": "beta-worker", "queueItemId": "queue-beta", "attempt": 2, "patternScope": "old-call",
  "decision": { "decision": "done", "reason": "Execution drained cleanly.", "tags": [] }
}
```
## pattern instances
```json
{
  "targetId": "authored-target", "pass": 1, "captureId": "decision-governance-patterns",
  "executionRevision": 1, "source": "workspace-diff", "status": "captured",
  "requestedMode": "Unstaged", "actualMode": "Unstaged", "changedFileCount": 1,
  "baselineChangeCount": 0, "finalChangeCount": 1, "preexistingUnchangedCount": 0,
  "capturedAt": "2026-04-30T12:00:00Z",
  "changes": [
    {
      "ordinal": 1, "path": "beta.cs", "changeType": "Modified",
      "diffDigest": "sha256:decision-governance-patterns",
      "hunksJson": "[{\"oldStart\":1,\"oldLines\":1,\"newStart\":1,\"newLines\":1,\"deletedLines\":[1],\"addedLines\":[1]}]",
      "addedLineCount": 1, "deletedLineCount": 1, "evidenceStatus": "captured"
    }
  ]
}
```
## diff current
```diff
diff --git a/beta.cs b/beta.cs
--- a/beta.cs
+++ b/beta.cs
@@ -1 +1 @@
-public class Beta { void M() { OldCall(); } }
+public class Beta { void M() { NewCall(); } }
```
## expected
```text
DecisionEvents=3
decision.started: Category=governance, Severity=debug, Status=started, Decision=none, Target=beta-worker, Item=queue-beta, Attempt=2, Pass=1, Summary=Decision evaluation started, Reason=none
  Attributes=patternScope=old-call
decision.evidence: Category=governance, Severity=debug, Status=evidence, Decision=none, Target=beta-worker, Item=queue-beta, Attempt=2, Pass=1, Summary=Decision evidence collected, Reason=none
  Attributes=patternScope=old-call, completedPassCount=1, changedFiles=1, failedValidationCount=0, requiredValidationCount=2, currentValidationCount=1, isValidationStale=False, patternResolvedCount=1, patternUnresolvedCount=0, patternUnverifiedCount=0, allowedDecisions=[Resume], noProgressCount=0, noProgressLimit=3, iterationPassCount=1, passLimit=50, decisionTagCount=0
decision.decided: Category=governance, Severity=info, Status=Done, Decision=Done, Target=beta-worker, Item=queue-beta, Attempt=2, Pass=1, Summary=Execution drained cleanly, Reason=Execution drained cleanly.
  Attributes=decisionTagCount=0, tags=[]
```
# Transform decision kind envelope guard
## scenario
```json
{
  "operation": "decision-envelope"
}
```
## decision script
```json
{
  "unverifiedIssueEvidenceCount": 3, "exhaustedPriorNoProgressCount": 2,
  "customPriorNoProgressCount": 3, "customNoProgressLimit": 5, "customPassLimit": 12,
  "queueItemId": "queue-alpha", "attempt": 1,
  "cleanProposal": { "decision": "resume", "reason": "Try another pass.", "tags": ["extra-pass"] },
  "failedProposal": { "decision": "done", "reason": "Looks complete.", "tags": [] },
  "retryProposal": { "decision": "resume", "reason": "Try again.", "tags": [] }
}
```
## expected
```text
Clean:
  Allowed: Done
  ProgressSignature: set
  NoProgress: 0/3
  StaleBlockers: 0/3
  MaxStaleBlockerCount: 0
  RunPasses: 2/50
  ProgressBlockers: none
  ExhaustedBlockers: none
  Tags: none
  HardBlockers: none
  Retryable: none
  NonRetryable: none
CleanSingleton: Done, Reason=All required checks passed, so the target is complete. Review any resulting changes., Tags=none
UnverifiedIssueEvidence:
  Allowed: Resume
  ProgressSignature: set
  NoProgress: 0/3
  StaleBlockers: 0/3
  MaxStaleBlockerCount: 0
  RunPasses: 2/50
  ProgressBlockers: reason:issue-evidence-unverified:score=1:stale=0
  ExhaustedBlockers: none
  Tags: issue-evidence
  HardBlockers: issue-evidence-unverified:issue-evidence
  Retryable: issue-evidence-unverified:issue-evidence
  NonRetryable: none
CleanUnsafeResume:
  Decision: Done
  Reason: Deterministic evidence is clean, so the decision is Done. Proposal requested Resume: Try another pass.
  Tags: none
FailedValidation:
  Allowed: Resume
  ProgressSignature: set
  NoProgress: 0/3
  StaleBlockers: 0/3
  MaxStaleBlockerCount: 0
  RunPasses: 2/50
  ProgressBlockers: validation:failed:latest:score=1:stale=0
  ExhaustedBlockers: none
  Tags: validation
  HardBlockers: validation-failed:validation
  Retryable: validation-failed:validation
  NonRetryable: none
FailedValidationUnsafeDone:
  Decision: Resume
  Reason: Deterministic retryable work remains, so execution can resume. Proposal requested Done: Looks complete.
  Tags: validation
NoProgressExhausted:
  Allowed: Blocked
  ProgressSignature: set
  NoProgress: 3/3
  StaleBlockers: 0/3
  MaxStaleBlockerCount: 0
  RunPasses: 2/50
  ProgressBlockers: validation:failed:latest:score=1:stale=0
  ExhaustedBlockers: none
  Tags: validation,no-progress,needs-review
  HardBlockers: validation-failed:validation
  Retryable: validation-failed:validation
  NonRetryable: no-progress:no-progress
CustomLimitsStillRetryable:
  Allowed: Resume
  ProgressSignature: set
  NoProgress: 4/5
  StaleBlockers: 0/5
  MaxStaleBlockerCount: 0
  RunPasses: 2/12
  ProgressBlockers: validation:failed:latest:score=1:stale=0
  ExhaustedBlockers: none
  Tags: validation
  HardBlockers: validation-failed:validation
  Retryable: validation-failed:validation
  NonRetryable: none
PassLimitReached:
  Allowed: Blocked
  ProgressSignature: set
  NoProgress: 0/5
  StaleBlockers: 0/5
  MaxStaleBlockerCount: 0
  RunPasses: 12/12
  ProgressBlockers: validation:failed:latest:score=1:stale=0
  ExhaustedBlockers: none
  Tags: validation,pass-limit,needs-review
  HardBlockers: validation-failed:validation
  Retryable: validation-failed:validation
  NonRetryable: pass-limit:pass-limit
PassLimitUnsafeResume:
  Decision: Blocked
  Reason: Decision envelope requires review because autonomous resume is not allowed. Proposal requested Resume: Try again.
  Tags: validation,pass-limit,needs-review
NoProgressUnsafeResume:
  Decision: Blocked
  Reason: Decision envelope requires review because autonomous resume is not allowed. Proposal requested Resume: Try again.
  Tags: validation,no-progress,needs-review
DecisionEvents=3
decision.evaluated: Category=governance, Severity=debug, Status=evaluated, Decision=none, Target=default, Item=queue-alpha, Attempt=1, Pass=2, Summary=Decision envelope allows Blocked, Reason=none
  Attributes=allowedDecisions=[Blocked], hardBlockerCount=1, retryableReasonCount=1, nonRetryableReasonCount=1, semanticProgressSignature=set, noProgressCount=3, noProgressLimit=3, staleBlockerCount=0, maxStaleBlockerCount=0, staleBlockerLimit=3, progressBlockers=[validation:failed:latest:score=1:stale=0], staleBlockers=[], iterationPassCount=2, passLimit=50, suggestedTags=[validation,no-progress,needs-review]
decision.proposed: Category=governance, Severity=debug, Status=proposed, Decision=Resume, Target=default, Item=queue-alpha, Attempt=1, Pass=2, Summary=Decision proposal is Resume, Reason=Try again.
  Attributes=allowedDecisions=[Blocked], proposedDecision=Resume, tags=[]
decision.constrained: Category=governance, Severity=warning, Status=constrained, Decision=Blocked, Target=default, Item=queue-alpha, Attempt=1, Pass=2, Summary=Decision envelope constrained Resume to Blocked, Reason=Decision envelope requires review because autonomous resume is not allowed. Proposal requested Resume: Try again.
  Attributes=allowedDecisions=[Blocked], semanticProgressSignature=set, noProgressCount=3, noProgressLimit=3, staleBlockerCount=0, maxStaleBlockerCount=0, staleBlockerLimit=3, progressBlockers=[validation:failed:latest:score=1:stale=0], staleBlockers=[], iterationPassCount=2, passLimit=50, proposedDecision=Resume, acceptedDecision=Blocked, tags=[validation,no-progress,needs-review]
```
# Transform declared block survives passed checks and resume
## scenario
```json
{
  "operation": "declared-block-workflow",
  "fixtureSeed": "execution"
}
```
## blocked reason
```text
Approved event-to-transformer and queue mappings are missing.
```
## passed validation
```json
{
  "validationId": "build",
  "name": "dotnet build",
  "contractCommand": "dotnet build",
  "actualCommand": "dotnet build",
  "normalizedCommand": "dotnet build",
  "matchMethod": "exact",
  "status": "passed",
  "exitCode": 0,
  "startedAt": "2026-05-01T12:00:00Z",
  "completedAt": "2026-05-01T12:00:00Z",
  "output": "Build succeeded.",
  "captureSource": "test"
}
```
## expected
```text
DeclaredBlock:
  ValidationPassed: True
  Decision: Blocked
  Reason: Approved event-to-transformer and queue mappings are missing.
  Tags: needs-review
  ExecutionPasses: 1
  ExecutionTurns: 1
  Captured: True
  Reviewed: True
Resumed:
  ValidationPassed: True
  Decision: Done
  Reason: All required checks passed, so the target is complete. Review any resulting changes.
  Tags: none
  ExecutionPasses: 1
  ExecutionTurns: 1
  Captured: True
  Reviewed: True
```
# Transform execution decision kinds
## scenario
```json
{
  "operation": "decision-kinds",
  "fixtureSeed": "execution"
}
```
## decision cases
```json
{
  "validationNextLabel": "ValidationNext", "validationFailedLabel": "ValidationFailed",
  "blockedLabel": "Blocked", "resumeLabel": "Resume", "failedLabel": "Failed", "doneLabel": "Done",
  "failedStartedAt": "2025-01-01T00:00:00Z", "failedCompletedAt": "2025-01-01T00:00:01Z",
  "failedDecision": { "decision": "failed", "reason": "Transform patterns file not found.", "tags": ["execution-fault"] }
}
```
## expected
```text
ValidationNext:
  Decision: Resume
  Outcome: Run validation before declaring completion.
  Tags: none
  InactiveStatus: Idle
  InactiveDescription: Run validation before declaring completion.
ValidationFailed:
  Decision: Resume
  Outcome: Execution can resume to address validation failures.
  Tags: none
  InactiveStatus: Idle
  InactiveDescription: Execution can resume to address validation failures.
Blocked:
  Decision: Blocked
  Outcome: Need package mapping details.
  Tags: package-map
  InactiveStatus: Blocked
  InactiveDescription: Waiting for package map
Resume:
  Decision: Resume
  Outcome: Execution can resume from persisted state.
  Tags: none
  InactiveStatus: Idle
  InactiveDescription: Execution can resume from persisted state.
Failed:
  Decision: Failed
  Outcome: Transform patterns file not found.
  Tags: execution-fault
  InactiveStatus: Failed
  InactiveDescription: Transform patterns file not found.
Done:
  Decision: Done
  Outcome: Execution drained cleanly.
  Tags: none
  InactiveStatus: Completed
  InactiveDescription: Execution drained cleanly.
```
# Transform execution decision package pattern instance locking
## scenario
```json
{
  "operation": "pattern-instance-locking"
}
```
## execution state
```json
{
  "transformName": "decision-pattern-locking", "observedAt": "2026-05-04T10:00:00Z",
  "passSummary": "Updated OldMethod call.",
  "validation": { "validationId": "build", "name": "build", "command": "dotnet build", "passed": true, "exitCode": 0, "output": "Build passed." }
}
```
## pattern catalog
```json
[
  {
    "id": "replace-old-method-instance", "patternRole": "expected-pattern", "operation": "replace", "title": "Replace OldMethod",
    "description": "Replace OldMethod with NewMethod.",
    "find": { "kind": "regex", "pattern": "OldMethod\\(\\d+\\)", "example": "OldMethod(1)", "placeholders": ["1"] },
    "ensure": { "kind": "exact", "pattern": "NewMethod" }
  }
]
```
## source before
```csharp
class C
{
    void M() { OldMethod(1); }
}
```
## source after
```csharp
class C
{
    void M() { OldMethod(2); }
}
```
## evidence files
```json
{
  "targetId": "authored-target", "pass": 1, "captureId": "pattern-instance-locking",
  "executionRevision": 1, "source": "workspace-diff", "status": "captured",
  "requestedMode": "Unstaged", "actualMode": "Unstaged", "changedFileCount": 1,
  "baselineChangeCount": 0, "finalChangeCount": 1, "preexistingUnchangedCount": 0,
  "capturedAt": "2026-05-04T10:00:00Z",
  "changes": [
    {
      "ordinal": 1, "path": "file1.cs", "changeType": "Modified",
      "diffDigest": "sha256:pattern-instance-locking",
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
 class C
 {
-    void M() { OldMethod(1); }
+    void M() { OldMethod(2); }
 }
```
## expected
```text
ExceptionType: None
MaterializedInstances: 1
ChangedFiles: 1
FailedValidations: 0
PatternInstanceContextLines: 4
PatternResolvedCount: 0
PatternUnresolvedCount: 1
PatternUnverifiedCount: 0
  Pattern instances: 1
  - [replace-old-method-instance] unresolved: source-remains at file1.cs (edit=wBEqOYHcGJZJfWkuqAt0O3v3kyseHFkqB47gpc8cpRQ=, instance=dbe37a3b41c39044cdaf21f0)
    - find/source new file1.cs:3:16-3:28 (fact=7247162215ebde821d49)
    - find/source old file1.cs:3:16-3:28 (fact=7247162215ebde821d49)
```
# Transform execution prompt context artifacts
## scenario
```json
{
  "operation": "context-artifacts"
}
```
## validation contract
```json
{ "id": "build", "description": "Builds the target workspace.", "command": "dotnet build" }
```
## issue scope
```json
{
  "authority": "issue",
  "issues": { "imports": [{ "id": "diagnostics", "importer": "csv", "path": "diagnostics.csv", "columns": { "file": "File", "startLine": "Line" } }] }
}
```
## search scope
```json
{ "authority": "search" }
```
## prompt workload
```json
{
  "observedAt": "2025-01-01T00:00:00Z", "validationPassSummary": "Validation failed: dotnet build",
  "focus": "Continue target execution.", "validationPassed": false, "validationExitCode": 1,
  "failedValidationCount": 1,
  "allowedDecisions": ["resume", "blocked"], "passLimit": 50, "noProgressLimit": 3,
  "validationOutput": { "count": 40, "template": "validation line {0:D2}: compiler failure details for OldMethod replacement{1}", "paddingCharacter": "x", "paddingLength": 0 },
  "changedFilesContext": { "count": 700, "template": "- Modified: file{0}.cs {1}", "paddingCharacter": "x", "paddingLength": 40 },
  "validationContext": { "count": 700, "template": "validation detail {0:D3} {1}", "paddingCharacter": "x", "paddingLength": 40 },
  "patternContext": { "count": 700, "template": "- [pattern-{0}] full pattern instance evidence {1}", "paddingCharacter": "x", "paddingLength": 40 },
  "issueContext": { "count": 700, "template": "- unresolved: issue-{0} {1}", "paddingCharacter": "x", "paddingLength": 40 },
  "evidenceAssessmentContext": { "count": 700, "template": "- requirement-{0}: unverified {1}", "paddingCharacter": "x", "paddingLength": 40 },
  "executionPatternCount": 100, "executionValidationCount": 80, "executionIssueCount": 80,
  "executionIssueCaptureId": "execution-issue-capture",
  "executionPaddingCharacter": "y", "executionPaddingLength": 120,
  "patternIdTemplate": "execution-pattern-{0:D3}", "patternTitleTemplate": "Execution pattern {0:D3}",
  "patternDescriptionTemplate": "Execution pattern {0:D3} description.",
  "patternFindExample": "OldMethod();", "patternEnsureExample": "NewMethod();", "patternRegex": "OldMethod\\s*\\(",
  "patternForm": "find", "patternFormRole": "source", "patternStatus": "unresolved", "patternReason": "source-remains", "patternSide": "new",
  "patternFileTemplate": "src/File{0:D3}{1}.cs",
  "patternLineGroups": [[1,2,3,4,5],[10,11,12,13,14],[20,21,22,23,24],[30,31,32,33,34]],
  "patternInstanceIdTemplate": "instance-{0:D3}-{1}", "patternOccurrenceIdTemplate": "occurrence-{0:D3}-{1}-{2:D2}",
  "patternEditKeyTemplate": "edit-{0:D3}-{1}", "patternFactIdTemplate": "fact-{0:D3}-{1}-{2:D2}",
  "validationIdTemplate": "validation-{0:D3}", "validationNameTemplate": "Validation {0:D3}",
  "validationCommandTemplate": "validate-{0:D3}", "validationOutputTemplate": "validation output {0:D3}",
  "executionValidationPassed": false, "executionValidationExitCode": 1,
  "issueIdTemplate": "issue-{0:D3}", "issueFileTemplate": "src/Issue{0:D3}.cs", "issueCodeTemplate": "ISSUE{0:D3}",
  "issueMessageTemplate": "issue message {0:D3}", "issueReasonTemplate": "issue reason {0:D3}",
  "issueStatus": "unresolved", "issueEvidenceKind": "review", "issueCertainty": "verified",
  "initialPass": 1, "executionPass": 2, "searchPass": 0
}
```
## expected
```text
ValidationPromptHasReference=True
ValidationPromptReferenceIsAbsolute=True
ValidationPromptHasTail=False
ValidationSpillFile=execution-validations-d5042b004993800d.md
ValidationSpillHasTail=True
ValidationPromptArtifacts=Validation results
DecisionPromptHasChangedFilesReference=True
DecisionPromptHasValidationReference=True
DecisionPromptHasPatternReference=True
DecisionPromptHasIssueReference=True
DecisionPromptHasEvidenceAssessmentReference=True
DecisionPromptReferencesAreAbsolute=True
DecisionPromptHasLastChangedFile=False
DecisionPromptHasLastValidation=False
DecisionPromptHasLastPattern=False
DecisionPromptHasLastIssue=False
DecisionPromptHasLastEvidenceAssessment=False
DecisionSpillFiles=5
DecisionPromptArtifacts=Changed files,Validation results,Pattern evidence,Issue evidence,Evidence assessment
DecisionSpillHasLastChangedFile=True
DecisionSpillHasLastValidation=True
DecisionSpillHasLastPattern=True
DecisionSpillHasLastIssue=True
DecisionSpillHasLastEvidenceAssessment=True
InitialContextHasIssue=True
InitialContextOmitsPatterns=True
InitialContextOmitsValidations=True
ExecutionPromptHasPatternReference=True
ExecutionPromptHasValidationReference=True
ExecutionPromptHasIssueReference=True
ExecutionPromptHasRemainingIssueWork=True
ExecutionPromptHasRemainingIssueReference=True
RemainingIssueSpillHasFirstIssue=True
RemainingIssueSpillHasLastIssue=True
SearchAuthorityPromptOmitsRemainingIssueWork=True
ExecutionPromptReferencesAreAbsolute=True
ExecutionPromptHasLastPattern=False
ExecutionPromptHasLastPatternLocation=False
ExecutionPromptHasLastValidation=False
ExecutionPromptHasLastIssue=False
ExecutionSpillFiles=4
ExecutionSpillHasLastPattern=True
ExecutionSpillHasLastPatternLocation=True
ExecutionSpillHasLastValidation=True
ExecutionSpillHasLastIssue=True
```
# Transform semantic no progress blockers
## scenario
```json
{
  "operation": "semantic-no-progress"
}
```
## progress script
```json
{
  "noProgressLimit": 3, "passLimit": 10, "queueItemId": "queue-semantic", "attempt": 3,
  "existingBlocker": { "key": "pattern:unresolved:old-call-source-remains", "reasonCode": "pattern-instance-unresolved", "issueTag": "pattern-evidence", "initialScore": 3 },
  "newBlocker": { "key": "pattern:unresolved:old-call-expected-missing", "reasonCode": "pattern-instance-unresolved", "issueTag": "pattern-evidence", "initialScore": 1 },
  "steps": [
    { "changedFiles": 1, "evidenceInputHash": "evidence-a", "score": 3 },
    { "changedFiles": 4, "evidenceInputHash": "evidence-b", "score": 4 },
    { "changedFiles": 8, "evidenceInputHash": "evidence-c", "score": 1 },
    { "changedFiles": 9, "evidenceInputHash": "evidence-d", "score": 1 },
    { "changedFiles": 10, "evidenceInputHash": "evidence-e", "score": 1 },
    { "changedFiles": 12, "evidenceInputHash": "evidence-f", "score": 1 }
  ],
  "retryProposal": { "decision": "resume", "reason": "Try again.", "tags": [] }
}
```
## expected
```text
InitialBlocker:
  Allowed: Resume
  ProgressSignature: set
  NoProgress: 0/3
  StaleBlockers: 0/3
  MaxStaleBlockerCount: 0
  RunPasses: 1/10
  ProgressBlockers: pattern:unresolved:old-call-source-remains:score=3:stale=0
  ExhaustedBlockers: none
  Tags: pattern-evidence
  HardBlockers: pattern-instance-unresolved:pattern-evidence
  Retryable: pattern-instance-unresolved:pattern-evidence
  NonRetryable: none
SameBlockerWorseScoreEvidenceChurn:
  Allowed: Resume
  ProgressSignature: set
  NoProgress: 1/3
  StaleBlockers: 0/3
  MaxStaleBlockerCount: 1
  RunPasses: 1/10
  ProgressBlockers: pattern:unresolved:old-call-source-remains:score=4:stale=1
  ExhaustedBlockers: none
  Tags: pattern-evidence
  HardBlockers: pattern-instance-unresolved:pattern-evidence
  Retryable: pattern-instance-unresolved:pattern-evidence
  NonRetryable: none
ScoreImproved:
  Allowed: Resume
  ProgressSignature: set
  NoProgress: 0/3
  StaleBlockers: 0/3
  MaxStaleBlockerCount: 0
  RunPasses: 1/10
  ProgressBlockers: pattern:unresolved:old-call-source-remains:score=1:stale=0
  ExhaustedBlockers: none
  Tags: pattern-evidence
  HardBlockers: pattern-instance-unresolved:pattern-evidence
  Retryable: pattern-instance-unresolved:pattern-evidence
  NonRetryable: none
PersistingBlockerWithNewBlocker:
  Allowed: Resume
  ProgressSignature: set
  NoProgress: 0/3
  StaleBlockers: 0/3
  MaxStaleBlockerCount: 1
  RunPasses: 1/10
  ProgressBlockers: pattern:unresolved:old-call-expected-missing:score=1:stale=0 | pattern:unresolved:old-call-source-remains:score=1:stale=1
  ExhaustedBlockers: none
  Tags: pattern-evidence
  HardBlockers: pattern-instance-unresolved:pattern-evidence
  Retryable: pattern-instance-unresolved:pattern-evidence
  NonRetryable: none
PersistingBlockerAfterChurn:
  Allowed: Resume
  ProgressSignature: set
  NoProgress: 0/3
  StaleBlockers: 0/3
  MaxStaleBlockerCount: 2
  RunPasses: 1/10
  ProgressBlockers: pattern:unresolved:old-call-source-remains:score=1:stale=2
  ExhaustedBlockers: none
  Tags: pattern-evidence
  HardBlockers: pattern-instance-unresolved:pattern-evidence
  Retryable: pattern-instance-unresolved:pattern-evidence
  NonRetryable: none
StaleBlockerExhausted:
  Allowed: Blocked
  ProgressSignature: set
  NoProgress: 1/3
  StaleBlockers: 1/3
  MaxStaleBlockerCount: 3
  RunPasses: 1/10
  ProgressBlockers: pattern:unresolved:old-call-source-remains:score=1:stale=3
  ExhaustedBlockers: pattern:unresolved:old-call-source-remains:score=1:stale=3
  Tags: pattern-evidence,no-progress,stale-blocker,needs-review
  HardBlockers: pattern-instance-unresolved:pattern-evidence
  Retryable: pattern-instance-unresolved:pattern-evidence
  NonRetryable: stale-blocker:no-progress
StaleBlockerUnsafeResume:
  Decision: Blocked
  Reason: Decision envelope requires review because autonomous resume is not allowed. Proposal requested Resume: Try again.
  Tags: pattern-evidence,no-progress,stale-blocker,needs-review
DecisionEvents=2
decision.evaluated: Category=governance, Severity=debug, Status=evaluated, Decision=none, Target=default, Item=queue-semantic, Attempt=3, Pass=1, Summary=Decision envelope allows Blocked, Reason=none
  Attributes=allowedDecisions=[Blocked], hardBlockerCount=1, retryableReasonCount=1, nonRetryableReasonCount=1, semanticProgressSignature=set, noProgressCount=1, noProgressLimit=3, staleBlockerCount=1, maxStaleBlockerCount=3, staleBlockerLimit=3, progressBlockers=[pattern:unresolved:old-call-source-remains:score=1:stale=3], staleBlockers=[pattern:unresolved:old-call-source-remains:score=1:stale=3], iterationPassCount=1, passLimit=10, suggestedTags=[pattern-evidence,no-progress,stale-blocker,needs-review]
decision.constrained: Category=governance, Severity=warning, Status=constrained, Decision=Blocked, Target=default, Item=queue-semantic, Attempt=3, Pass=1, Summary=Decision envelope constrained Resume to Blocked, Reason=Decision envelope requires review because autonomous resume is not allowed. Proposal requested Resume: Try again.
  Attributes=allowedDecisions=[Blocked], semanticProgressSignature=set, noProgressCount=1, noProgressLimit=3, staleBlockerCount=1, maxStaleBlockerCount=3, staleBlockerLimit=3, progressBlockers=[pattern:unresolved:old-call-source-remains:score=1:stale=3], staleBlockers=[pattern:unresolved:old-call-source-remains:score=1:stale=3], iterationPassCount=1, passLimit=10, proposedDecision=Resume, acceptedDecision=Blocked, tags=[pattern-evidence,no-progress,stale-blocker,needs-review]
```
