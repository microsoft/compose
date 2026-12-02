# Dashboard navigation content follows saved captures and saved findings without a transform run
## scenario
```json
{ "operation": "navigation-content", "fixtureSeed": "engine-workspace" }
```
## capture binary
```json
{
  "captureId": "navigation-binary",
  "executionRevision": 1,
  "source": "existing-changes",
  "status": "captured",
  "changedFileCount": 1,
  "capturedAt": "2026-05-01T12:00:00Z",
  "changes": [
    { "ordinal": 1, "path": "image.png", "changeType": "Modified", "evidenceStatus": "skipped", "reasonCode": "binary" }
  ]
}
```
## capture cleared
```json
{
  "captureId": "navigation-cleared",
  "executionRevision": 2,
  "source": "existing-changes",
  "status": "captured",
  "changedFileCount": 0,
  "capturedAt": "2026-05-01T12:01:00Z",
  "changes": []
}
```
## contract saved
```json
{ "name": "navigation-saved", "goal": "Review a saved contract with no captured changes.", "scope": { "authority": "search" } }
```
## contract validation
```json
{
  "name": "navigation-saved",
  "goal": "Review a saved contract with no captured changes.",
  "scope": { "authority": "search" },
  "validationCommands": [
    { "id": "build", "description": "Build the project.", "command": "dotnet build" }
  ]
}
```
## expected
```text
empty: Transform=False; Review=False; Changes=False; Evidence=False; Findings=0
binary-capture: Transform=False; Review=True; Changes=True; Evidence=False; Findings=0
cleared: Transform=False; Review=False; Changes=False; Evidence=False; Findings=0
saved: Transform=True; Review=False; Changes=False; Evidence=False; Findings=0
findings-without-changes: Transform=True; Review=True; Changes=False; Evidence=True; Findings=1
```
# Latest queue failure overrides completed target aggregate
## scenario
```json
{
  "operation": "queue-failure-overrides-targets",
  "fixtureSeed": "queue-service"
}
```
## expected
```text
Queue=failed
TransformCurrent=Failed; Presentation=failed
TransformSummary=The transform ended with execution failures.
Targets=alpha-api:Completed:completed,beta-worker:Completed:completed,gamma-api:Completed:completed
```
# Transform current status and terminal event outcome are separate
## scenario
```json
{
  "operation": "current-status-terminal-event",
  "fixtureSeed": "queue-service"
}
```
## terminal event input
```json
{
  "queueSelector": "all",
  "parallelDegree": 2,
  "worker": "worker-a",
  "eventKind": "target.completed",
  "targetId": "alpha-api"
}
```
## terminal event
```json
{
  "targetId": "alpha-api",
  "decision": "Done",
  "status": "Completed",
  "summary": "Alpha completed event outcome."
}
```
## target query
```json
{ "limit": 10 }
```
## event query
```json
{ "limit": 50 }
```
## expected
```text
TransformCurrent=Running; Presentation=in_progress
LatestSelection=3/3
Targets=alpha-api,beta-worker,gamma-api
AlphaCurrent=Running; AlphaPresentation=in_progress
AlphaEvents=queue.item.claimed:claimed:Queue `target` work item claimed,target.completed:Completed:Alpha completed event outcome
```
# Transform status changed files ignore live Git state
## scenario
```json
{
  "operation": "changed-files-ignore-live-git",
  "fixtureSeed": "engine-workspace"
}
```
## changed files input
```json
{
  "transformName": "db-only-changed-files",
  "targetLimit": 10
}
```
## source dirty-only
```csharp
public class A { public void DirtyOnly() { } }
```
## expected
```text
Summary.TargetCount=1
Summary.Progress=0
Targets.Count=1
Target.default.ChangedFileCount=0; PageChangedFileCount=0; Progress=0/0
DeletePreview.ChangedFileCount=0
DeletePreview.WouldDelete=True
```
# Transform status presentation mapping
## scenario
```json
{
  "operation": "presentation-mapping",
  "cases": [
    { "label": "planned", "kind": "transform", "currentStatus": "Planned", "counts": { "planned": 3 } },
    { "label": "running", "kind": "transform", "currentStatus": "Running", "counts": { "running": 2, "completed": 1 } },
    { "label": "running-validation", "kind": "transform", "currentStatus": "Running", "counts": { "running": 1, "completed": 2 }, "failedValidationCount": 1 },
    { "label": "completed", "kind": "transform", "currentStatus": "Completed", "counts": { "completed": 3 } },
    { "label": "blocked", "kind": "transform", "currentStatus": "Blocked", "counts": { "blocked": 1, "completed": 2 } },
    { "label": "failed", "kind": "transform", "currentStatus": "Failed", "counts": { "failed": 1, "completed": 2 } },
    { "label": "validation", "kind": "transform", "currentStatus": "Completed", "counts": { "completed": 3 }, "failedValidationCount": 1 },
    { "label": "unavailable", "kind": "unavailable", "diagnostic": "load-error" },
    { "label": "transform-issue-evidence", "kind": "transform", "currentStatus": "Completed", "counts": { "completed": 1 }, "issueEvidenceAttentionCount": 3 },
    { "label": "transform-file-evidence", "kind": "transform", "currentStatus": "Completed", "counts": { "completed": 1 }, "degradedFileEvidenceCount": 1 },
    { "label": "target-failed", "kind": "target", "currentStatus": "Failed", "decision": "Failed" },
    { "label": "target-validation", "kind": "target", "currentStatus": "Completed", "decision": "Done", "failedValidationCount": 1 },
    { "label": "target-issue-evidence", "kind": "target", "currentStatus": "Completed", "decision": "Done", "issueEvidenceAttentionCount": 3 },
    { "label": "target-file-evidence", "kind": "target", "currentStatus": "Completed", "decision": "Done", "fileEvidenceDegraded": true },
    { "label": "target-running-validation", "kind": "target", "currentStatus": "Running", "decision": "Resume", "failedValidationCount": 1 },
    { "label": "target-running-blocked-decision", "kind": "target", "currentStatus": "Running", "decision": "Blocked" }
  ]
}
```
## expected
```text
planned: State=ready; Label=Transform ready; Tone=info; Icon=checklist; Raw=Planned; Summary=The transform is ready to be queued or run.
running: State=in_progress; Label=Transform in progress; Tone=info; Icon=play-circle; Raw=Running; Summary=The transform is actively processing work items.
running-validation: State=in_progress; Label=Transform in progress; Tone=info; Icon=play-circle; Raw=Running; Summary=The transform is actively processing work items.
completed: State=completed; Label=Ready to review; Tone=success; Icon=check-circle; Raw=Completed; Summary=Processing finished for all selected targets. Review the changes.
blocked: State=needs_review; Label=Transform needs review; Tone=warning; Icon=alert-circle; Raw=Blocked; Summary=Review 1 target needing review before continuing.
failed: State=failed; Label=Transform failed; Tone=error; Icon=x-circle; Raw=Failed; Summary=The transform ended with execution failures.
validation: State=needs_review; Label=Transform needs review; Tone=warning; Icon=alert-circle; Raw=Completed; Summary=Review validation failures before considering the transform complete.
unavailable: State=unavailable; Label=Status unavailable; Tone=warning; Icon=shield-alert; Raw=load-error; Summary=Status data could not be loaded.
transform-issue-evidence: State=needs_review; Label=Transform needs review; Tone=warning; Icon=alert-circle; Raw=Completed; Summary=3 issue evidence rows need attention.
transform-file-evidence: State=needs_review; Label=Transform needs review; Tone=warning; Icon=alert-circle; Raw=Completed; Summary=1 target has degraded file evidence.
target-failed: State=failed; Label=failed; Tone=error; Icon=x-circle; Raw=Failed; Summary=Target execution failed.
target-validation: State=needs_review; Label=needs review; Tone=warning; Icon=alert-circle; Raw=Completed; Summary=Review validation failures for this target.
target-issue-evidence: State=needs_review; Label=needs review; Tone=warning; Icon=metric-alert; Raw=Completed; Summary=3 issue evidence rows need attention.
target-file-evidence: State=needs_review; Label=needs review; Tone=warning; Icon=alert-circle; Raw=Completed; Summary=Review degraded file evidence for this target.
target-running-validation: State=in_progress; Label=in progress; Tone=info; Icon=play-circle; Raw=Running; Summary=This target is actively processing.
target-running-blocked-decision: State=in_progress; Label=in progress; Tone=info; Icon=play-circle; Raw=Running; Summary=This target is actively processing.
```
# Transform status presentation read model
## scenario
```json
{
  "operation": "presentation-read-model",
  "fixtureSeed": "service-contract-blocked"
}
```
## status read input
```json
{
  "targetId": "alpha-api",
  "targetLimit": 10
}
```
## expected
```text
TransformRaw=Blocked
transform: State=needs_review; Label=Transform needs review; Tone=warning; Icon=alert-circle; Raw=Blocked; Summary=Review validation failures before considering the transform complete.
Target=alpha-api; Raw=Blocked; Decision=Blocked; FailedValidations=1
target:alpha-api: State=needs_review; Label=needs review; Tone=warning; Icon=alert-circle; Raw=Blocked; Summary=Review validation failures for this target.
Target=beta-worker; Raw=Completed; Decision=Done; FailedValidations=0
target:beta-worker: State=completed; Label=ready to review; Tone=success; Icon=check-circle; Raw=Completed; Summary=Processing finished for this target. Review the changes.
Target=gamma-api; Raw=Completed; Decision=Done; FailedValidations=0
target:gamma-api: State=completed; Label=ready to review; Tone=success; Icon=check-circle; Raw=Completed; Summary=Processing finished for this target. Review the changes.
SummaryCurrent=Blocked; SummaryPresentation=needs_review
TargetCount=3/3
TargetCounts=1/2/1/2
SummaryHasCurrentStatus=True
SummaryHasStatusPresentation=True
SummaryHasExecutionStatus=False
TargetHasCurrentStatus=True
TargetHasStatusPresentation=True
TargetHasRawPresentation=False
Target=alpha-api; Current=Blocked/Blocked; State=needs_review/needs_review
Target=beta-worker; Current=Completed/Completed; State=completed/completed
Target=gamma-api; Current=Completed/Completed; State=completed/completed
TargetPage=1/1; Size=10; Total=3
TargetPageOrder=alpha-api,gamma-api,beta-worker
TargetPatterns=0/0
```
# Transform target status entry tokens
## scenario
```json
{
  "operation": "target-entry-tokens",
  "timestamp": "2026-04-30T12:00:00Z",
  "cases": [
    { "label": "planned", "kind": "execution-state" },
    { "label": "idle-completed-at", "kind": "execution-state", "completedAt": true },
    { "label": "idle-completed-passes", "kind": "execution-state", "completedPassCount": 1 },
    { "label": "completed", "kind": "execution-state", "decision": "Done" },
    { "label": "blocked", "kind": "execution-state", "decision": "Blocked", "tags": [ "manual-review" ] },
    { "label": "failed", "kind": "execution-state", "decision": "Failed" },
    { "label": "queued", "kind": "queue-item", "queueStatus": "pending" },
    { "label": "running", "kind": "queue-item", "queueStatus": "claimed" },
    { "label": "queue-completed", "kind": "queue-item", "queueStatus": "done" },
    { "label": "queue-blocked", "kind": "queue-item", "queueStatus": "blocked" },
    { "label": "queue-failed", "kind": "queue-item", "queueStatus": "failed" }
  ]
}
```
## expected
```text
planned: Status=planned; Raw=Planned; Decision=none; Tags=
idle-completed-at: Status=idle; Raw=Idle; Decision=none; Tags=
idle-completed-passes: Status=idle; Raw=Idle; Decision=none; Tags=
completed: Status=completed; Raw=Completed; Decision=Done; Tags=
blocked: Status=blocked; Raw=Blocked; Decision=Blocked; Tags=manual-review
failed: Status=failed; Raw=Failed; Decision=Failed; Tags=
queued: Status=queued; Raw=Queued; Decision=none; Tags=
running: Status=running; Raw=Running; Decision=none; Tags=
queue-completed: Status=completed; Raw=Completed; Decision=Done; Tags=
queue-blocked: Status=blocked; Raw=Blocked; Decision=Blocked; Tags=
queue-failed: Status=failed; Raw=Failed; Decision=Failed; Tags=
```
