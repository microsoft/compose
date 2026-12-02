# Classification staleness preserves matching work
## scenario
```json
{
  "fixture": "queue-service",
  "targetCount": 2,
  "parallelDegree": 2,
  "steps": [
    { "id": "race", "action": "classification-staleness-integration" }
  ],
  "observe": ["steps"]
}
```
## expected
```text
# Steps
race: queue=pending completed=1 requested=2
persisted=partial classifications=1 hierarchyHash=none
events=completedPartial:1,failed:0
nextGeneration=2
```
# Classification staleness requires a newer generation
## scenario
```json
{
  "fixture": "queue-service",
  "steps": [
    { "id": "newer-missing", "action": "classification-staleness", "claimedGeneration": 2, "requestedGeneration": 3, "missingClassificationCount": 1 },
    { "id": "newer-changed", "action": "classification-staleness", "claimedGeneration": 2, "requestedGeneration": 3, "inputsChanged": true },
    { "id": "current-missing", "action": "classification-staleness", "claimedGeneration": 2, "requestedGeneration": 2, "missingClassificationCount": 1 },
    { "id": "newer-complete", "action": "classification-staleness", "claimedGeneration": 2, "requestedGeneration": 3 }
  ],
  "observe": ["steps"]
}
```
## expected
```text
# Steps
newer-missing: retryable=True
newer-changed: retryable=True
current-missing: retryable=False
newer-complete: retryable=False
```
# Competing claim storm
## scenario
```json
{
  "fixture": "queue-service",
  "targetCount": 5,
  "parallelDegree": 3,
  "skip": {
    "platforms": ["azure-devops"],
    "reason": "Transform queue concurrency stress is local-only."
  },
  "steps": [
    { "id": "initialize", "action": "initialize", "selector": "all" },
    { "id": "claim-storm", "action": "claim-storm", "workers": 5 }
  ],
  "observe": ["steps", "queue", "rows"]
}
```
## expected
```text
# Steps
initialize: ok=True, state=running, parallel=3, active=0, available=3, pending=5, claimed=0, done=2, failed=0, blocked=0, target=none
claim-storm: workers=5, errors=0, claimed=3, unique=3, items=item_alpha-api,item_beta-worker,item_gamma-api
# Queue
State=running, Total=7, Pending=2, Claimed=3, Done=2, Failed=0, Blocked=0
# Rows
alpha-api: status=claimed, attempt=1, version=2
beta-worker: status=claimed, attempt=1, version=2
gamma-api: status=claimed, attempt=1, version=2
target-04: status=pending, attempt=0, version=1
target-05: status=pending, attempt=0, version=1
```
# Coordinated queue API transitions
## scenario
```json
{
  "fixture": "queue-service",
  "fixtureSeed": "queue-service",
  "targetCount": 3,
  "parallelDegree": 2,
  "steps": [
    { "id": "unknown-group", "action": "initialize", "selector": "target-group:v1:not-real:not-real:not-real-deadbeef0000" },
    { "id": "initialize", "action": "initialize", "selector": "all" },
    { "id": "claim-alpha", "action": "claim", "worker": "worker-a", "saveAs": "alpha" },
    { "id": "claim-beta", "action": "claim", "worker": "worker-b", "saveAs": "beta" },
    { "id": "capacity-exhausted", "action": "claim", "worker": "worker-c" },
    { "id": "complete-alpha", "action": "complete", "claim": "alpha", "submissionId": "sub-alpha-1", "summary": "Alpha migrated.", "changedFile": "alpha.cs", "validationPassed": true },
    { "id": "complete-alpha-again", "action": "complete", "claim": "alpha", "submissionId": "sub-alpha-1", "summary": "Alpha migrated.", "changedFile": "alpha.cs", "validationPassed": true },
    { "id": "block-beta", "action": "fail", "claim": "beta", "summary": "SDK mapping is ambiguous.", "blocked": true },
    { "id": "subset-init", "action": "initialize", "selector": "name:alpha-api", "parallelDegree": 1 }
  ],
  "observe": ["steps", "queue", "summary", "rows", "target-groups", "state"]
}
```
## expected
```text
# Steps
unknown-group: ok=False, state=idle, parallel=0, active=0, available=0, pending=0, claimed=0, done=0, failed=0, blocked=0, target=none
initialize: ok=True, state=running, parallel=2, active=0, available=2, pending=3, claimed=0, done=2, failed=0, blocked=0, target=none
claim-alpha: ok=True, state=running, parallel=2, active=1, available=1, pending=2, claimed=1, done=2, failed=0, blocked=0, target=alpha-api
claim-beta: ok=True, state=running, parallel=2, active=2, available=0, pending=1, claimed=2, done=2, failed=0, blocked=0, target=beta-worker
capacity-exhausted: ok=True, state=running, parallel=2, active=2, available=0, pending=1, claimed=2, done=2, failed=0, blocked=0, target=none
complete-alpha: ok=True, state=running, parallel=2, active=1, available=1, pending=1, claimed=1, done=3, failed=0, blocked=0, target=alpha-api
complete-alpha-again: ok=True, state=running, parallel=2, active=1, available=1, pending=1, claimed=1, done=3, failed=0, blocked=0, target=alpha-api
block-beta: ok=True, state=running, parallel=2, active=0, available=1, pending=1, claimed=0, done=3, failed=0, blocked=1, target=beta-worker
subset-init: ok=False, state=running, parallel=2, active=0, available=1, pending=1, claimed=0, done=3, failed=0, blocked=1, target=none
# Queue
State=running, Total=5, Pending=1, Claimed=0, Done=3, Failed=0, Blocked=1
# Summary
Targets=3, Completed=1, Failed=0, Queued=1
QueueTotal=5, Done=3, Failed=0, Pending=1
# Rows
alpha-api: status=done, attempt=1, version=3
beta-worker: status=blocked, attempt=1, version=3
gamma-api: status=pending, attempt=0, version=1
# Target groups
target-group:v1:decision:tag:blocked-df606bde346c
# State
HasQueueState=True
HasTargetStatus=True
```
# Final target completion requests hierarchy generation
## scenario
```json
{
  "fixture": "queue-service",
  "targetCount": 3,
  "parallelDegree": 3,
  "steps": [
    { "id": "initialize", "action": "initialize", "selector": "all" },
    { "id": "claim-alpha", "action": "claim", "worker": "worker-a", "saveAs": "alpha" },
    { "id": "claim-beta", "action": "claim", "worker": "worker-b", "saveAs": "beta" },
    { "id": "claim-gamma", "action": "claim", "worker": "worker-c", "saveAs": "gamma" },
    { "id": "complete-alpha", "action": "complete", "claim": "alpha", "requestFinalClassification": true },
    { "id": "after-alpha", "action": "classification-state" },
    { "id": "terminal-after-alpha", "action": "targets-terminal" },
    { "id": "complete-beta", "action": "complete", "claim": "beta", "requestFinalClassification": true },
    { "id": "after-beta", "action": "classification-state" },
    { "id": "complete-gamma", "action": "complete", "claim": "gamma", "requestFinalClassification": true },
    { "id": "after-gamma", "action": "classification-state" },
    { "id": "terminal-after-gamma", "action": "targets-terminal" },
    { "id": "fail-classification", "action": "fail-classification", "summary": "Hierarchy infrastructure failed." }
  ],
  "observe": ["steps", "queue", "classification", "target-groups", "rows"]
}
```
## expected
```text
# Steps
initialize: ok=True, state=running, parallel=3, active=0, available=3, pending=3, claimed=0, done=2, failed=0, blocked=0, target=none
claim-alpha: ok=True, state=running, parallel=3, active=1, available=2, pending=2, claimed=1, done=2, failed=0, blocked=0, target=alpha-api
claim-beta: ok=True, state=running, parallel=3, active=2, available=1, pending=1, claimed=2, done=2, failed=0, blocked=0, target=beta-worker
claim-gamma: ok=True, state=running, parallel=3, active=3, available=0, pending=0, claimed=3, done=2, failed=0, blocked=0, target=gamma-api
complete-alpha: ok=True, state=running, parallel=3, active=2, available=0, pending=0, claimed=2, done=3, failed=0, blocked=0, target=alpha-api
after-alpha: status=done, requested=0, completed=0
terminal-after-alpha: terminal=False
complete-beta: ok=True, state=running, parallel=3, active=1, available=0, pending=0, claimed=1, done=4, failed=0, blocked=0, target=beta-worker
after-beta: status=done, requested=0, completed=0
complete-gamma: ok=True, state=running, parallel=3, active=0, available=0, pending=1, claimed=0, done=4, failed=0, blocked=0, target=gamma-api
after-gamma: status=pending, requested=1, completed=0
terminal-after-gamma: terminal=True
fail-classification: status=failed, requested=1, completed=0
# Queue
State=failed, Total=5, Pending=0, Claimed=0, Done=4, Failed=1, Blocked=0
# Classification
Status=failed, Requested=1, Claimed=none, Completed=0
# Target groups
# Rows
alpha-api: status=done, attempt=1, version=3
beta-worker: status=done, attempt=1, version=3
gamma-api: status=done, attempt=1, version=3
```
# Many target queue drain
## scenario
```json
{
  "fixture": "queue-service",
  "targetCount": 12,
  "parallelDegree": 6,
  "skip": {
    "platforms": ["azure-devops"],
    "reason": "Transform queue concurrency stress is local-only."
  },
  "steps": [
    { "id": "initialize", "action": "initialize", "selector": "all" },
    { "id": "drain", "action": "drain", "workers": 8 }
  ],
  "observe": ["steps", "queue", "rows"]
}
```
## expected
```text
# Steps
initialize: ok=True, state=running, parallel=6, active=0, available=6, pending=12, claimed=0, done=2, failed=0, blocked=0, target=none
drain: workers=8, rows=12, versionsMonotonic=True
# Queue
State=completed, Total=14, Pending=0, Claimed=0, Done=14, Failed=0, Blocked=0
# Rows
alpha-api: status=done, attempt=1, version=3
beta-worker: status=done, attempt=1, version=3
gamma-api: status=done, attempt=1, version=3
target-04: status=done, attempt=1, version=3
target-05: status=done, attempt=1, version=3
target-06: status=done, attempt=1, version=3
target-07: status=done, attempt=1, version=3
target-08: status=done, attempt=1, version=3
target-09: status=done, attempt=1, version=3
target-10: status=done, attempt=1, version=3
target-11: status=done, attempt=1, version=3
target-12: status=done, attempt=1, version=3
```
# Queue initialization with completed targets
## scenario
```json
{
  "fixture": "queue-service",
  "fixtureSeed": "queue-service",
  "targetCount": 3,
  "parallelDegree": 2,
  "steps": [
    { "id": "mark-complete", "action": "mark-all-done" },
    { "id": "initialize", "action": "initialize", "selector": "all" }
  ],
  "observe": ["steps", "queue", "rows"]
}
```
## expected
```text
# Steps
mark-complete: targets=3, decision=done
initialize: ok=True, state=running, parallel=2, active=0, available=2, pending=3, claimed=0, done=2, failed=0, blocked=0, target=none
# Queue
State=running, Total=5, Pending=3, Claimed=0, Done=2, Failed=0, Blocked=0
# Rows
alpha-api: status=pending, attempt=0, version=1
beta-worker: status=pending, attempt=0, version=1
gamma-api: status=pending, attempt=0, version=1
```
# Queued target cancellation bypasses busy worker capacity
## scenario
```json
{
  "operation": "queued-cancellation",
  "fixtureSeed": "queue-service"
}
```
## queued request
```json
{ "targetIds": ["gamma-api"], "skipReview": false }
```
## expected
```text
QueuedDecision=Canceled
QueuedTags=user-stopped
QueuedPasses=0
QueuedStatus=canceled
BusyStatus=claimed
AnotherClaim=False
RemainingContainsCanceled=False
CanceledEvents=1
ClaimedStatusAfterRequest=claimed
ClaimedRequest=ReviewChanges
WholeIterationPending=0
WholeIterationRequest=SkipReview
```
# Transform dashboard event watcher invalidates review decisions
## scenario
```json
{ "operation": "watcher-review-invalidation" }
```
## watcher
```json
{
  "transform": "review-transform",
  "databasePath": "transform.db",
  "afterSequence": 0,
  "initialContent": "",
  "initialReviewDecisionRevision": 0,
  "projectionSequence": 42,
  "projectionRevision": 0,
  "reviewSourceIterationId": 3,
  "finalReviewDecisionRevision": 7,
  "appendedContent": "review",
  "timeoutSeconds": 5
}
```
## expected
```text
InitialReadCompleted=True
ReadFailure=none
Kind=review.decisions.updated
Sequence=42
ReviewSourceIteration=3
ReviewDecisionRevision=7
Resources=review
```
# Transform dashboard event watcher tolerates missing directory
## scenario
```json
{ "operation": "watcher-missing-directory" }
```
## watcher
```json
{
  "transform": "deleted-transform",
  "databasePath": "deleted-transform/transform.db",
  "afterSequence": 0
}
```
## expected
```text
StateCount=1
Subscribers=1
WatcherGeneration=0
```
# Transform database dashboard agent kind groups
## scenario
```json
{
  "operation": "dashboard-agent-groups",
  "fixtureSeed": "event-sink"
}
```
## group events
```json
[
  { "kind": "agent.assistant.turn.started", "options": { "summary": "assistant" } },
  { "kind": "agent.input.user.requested", "options": { "summary": "input" } },
  { "kind": "agent.permission.completed", "options": { "summary": "permission" } },
  { "kind": "agent.hook.completed", "options": { "summary": "hook" } },
  { "kind": "agent.model.failure", "options": { "summary": "model" } },
  { "kind": "agent.session.health", "options": { "summary": "session" } },
  { "kind": "agent.subagent.completed", "options": { "summary": "subagent" } },
  { "kind": "agent.environment.skills.loaded", "options": { "summary": "environment" } },
  { "kind": "agent.workspace.file.changed", "options": { "summary": "workspace" } },
  { "kind": "agent.external.mcp.server.status", "options": { "summary": "mcp" } },
  { "kind": "agent.tool.started", "options": { "summary": "tool" } },
  { "kind": "agent.tool.edit.started", "options": { "summary": "edit" } },
  { "kind": "review.plan.completed", "options": { "summary": "review plan" } },
  { "kind": "review.batch.completed", "options": { "summary": "review batch" } },
  { "kind": "review.completed", "options": { "summary": "review completed" } },
  { "kind": "target.started", "options": { "summary": "target started" } },
  { "kind": "target.pass.completed", "options": { "summary": "target pass" } }
]
```
## group queries
```json
[
  "review",
  "assistant",
  "input",
  "permission",
  "hook",
  "model",
  "session",
  "subagent",
  "environment",
  "workspace",
  "mcp",
  "tool",
  "edit",
  "target"
]
```
## expected
```text
review: review plan, review batch, review completed
assistant: assistant
input: input
permission: permission
hook: hook
model: model
session: session
subagent: subagent
environment: environment
workspace: workspace
mcp: mcp
tool: tool
edit: edit
target: target started, target pass
```
# Transform database event insights projection
## scenario
```json
{
  "operation": "event-insights",
  "fixtureSeed": "event-sink"
}
```
## event insights
```json
{
  "firstIterationId": 1,
  "secondIterationId": 2,
  "staleIntervalCompletedMs": 99,
  "timelineStart": "2026-07-22T12:00:00Z",
  "timelineTransformId": "timeline",
  "timelineCompletedMs": 100,
  "timelineWallClockMs": 100
}
```
## iteration one start
```json
{
  "timestamp": "2025-01-01T12:00:00Z",
  "kind": "iteration.started",
  "iterationId": 1,
  "status": "running",
  "summary": "Run one started."
}
```
## first insight events
```json
[
  { "kind": "agent.assistant.turn.completed", "options": { "iterationId": 1, "status": "completed", "summary": "Assistant turn completed." } },
  { "kind": "agent.prompt.sent", "options": { "iterationId": 1, "sessionId": "session-gpt", "status": "sent", "summary": "Target prompt sent.", "attributes": { "promptKind": "target", "model": "auto" } } },
  { "kind": "agent.model.resolved", "options": { "iterationId": 1, "sessionId": "session-gpt", "status": "resolved", "summary": "Automatic model selection resolved.", "attributes": { "chosenModel": "gpt-5.5", "reasoningBucket": "medium" } } },
  { "kind": "agent.model.resolved", "options": { "iterationId": 1, "sessionId": "session-gpt", "agentId": "subagent-1", "status": "resolved", "summary": "Automatic model selection resolved.", "attributes": { "chosenModel": "gpt-5.5", "reasoningBucket": "high" } } },
  { "kind": "agent.assistant.usage", "options": { "iterationId": 1, "sessionId": "session-gpt", "status": "completed", "summary": "Assistant usage.", "attributes": { "model": "gpt-5.5", "durationMs": 625, "inputTokens": 400, "outputTokens": 100, "totalNanoAiu": 750000000 } } },
  { "kind": "agent.assistant.usage", "options": { "iterationId": 1, "sessionId": "session-gpt", "agentId": "subagent-1", "status": "completed", "summary": "Assistant usage.", "attributes": { "model": "gpt-5.5", "durationMs": 625, "inputTokens": 400, "outputTokens": 100, "totalNanoAiu": 750000000 } } },
  { "kind": "agent.tool.started", "options": { "iterationId": 1, "status": "started", "summary": "Tool started." } },
  { "kind": "agent.tool.skill.started", "options": { "iterationId": 1, "status": "started", "summary": "Skill invocation started." } },
  { "kind": "agent.tool.mcp.started", "options": { "iterationId": 1, "status": "started", "summary": "MCP tool invocation started." } },
  { "kind": "agent.tool.subagent.started", "options": { "iterationId": 1, "status": "started", "summary": "Subagent launch started." } },
  { "kind": "agent.subagent.started", "options": { "iterationId": 1, "status": "started", "summary": "Subagent started." } },
  { "kind": "agent.skill.invoked", "options": { "iterationId": 1, "status": "started", "summary": "Skill invoked." } },
  { "kind": "agent.tool.edit.file", "options": { "iterationId": 1, "status": "completed", "summary": "File edited." } }
]
```
## first insight intervals
```json
[
  { "iterationId": 1, "phase": "execution", "startMs": 0, "completedMs": 10 },
  { "iterationId": 1, "phase": "classification", "startMs": 5, "completedMs": 25 },
  { "iterationId": 1, "phase": "review", "startMs": 20, "completedMs": 50 }
]
```
## completed insight events
```json
[
  { "kind": "agent.assistant.usage", "options": { "iterationId": 1, "sessionId": "session-without-reasoning", "status": "completed", "summary": "Assistant usage.", "attributes": { "model": "claude-sonnet-4.6", "durationMs": 500, "inputTokens": 400, "outputTokens": 100, "totalNanoAiu": 250000000 } } },
  { "kind": "evidence.validation.completed", "options": { "iterationId": 1, "status": "completed", "severity": "debug", "summary": "Validation completed." } },
  { "kind": "classification.mechanical.completed", "options": { "iterationId": 1, "status": "completed", "severity": "debug", "summary": "Classification completed.", "attributes": { "fileCount": 2, "diffCount": 3, "addedLineCount": 14, "deletedLineCount": 5, "editCount": 4, "editGroupCount": 5, "signatureCount": 6, "signatureBindingCount": 7, "edgeCount": 8, "matchedIssueCount": 9, "unmatchedIssueCount": 10 } } },
  { "kind": "classification.semantic.completed", "options": { "iterationId": 1, "status": "completed", "severity": "debug", "summary": "Semantic classification completed." } },
  { "kind": "review.batch.completed", "options": { "iterationId": 1, "status": "completed", "severity": "debug", "summary": "Review batch completed.", "attributes": { "repairCount": 1, "exceptionCount": 2 } } },
  { "kind": "review.completed", "options": { "iterationId": 1, "status": "completed", "summary": "Review completed.", "attributes": { "resolvedIssueCount": 11, "unresolvedIssueCount": 12, "unverifiedIssueCount": 13 } } },
  { "kind": "iteration.completed", "options": { "iterationId": 1, "status": "passed", "summary": "Run one completed." } }
]
```
## completed insight intervals
```json
[
  { "iterationId": 1, "phase": "execution", "startMs": 50, "completedMs": 51 },
  { "iterationId": 1, "phase": "classification", "startMs": 50, "completedMs": 52 },
  { "iterationId": 1, "phase": "review", "startMs": 50, "completedMs": 53 }
]
```
## review insight query
```json
{ "category": "review", "limit": 1 }
```
## missing insight query
```json
{ "search": "not-present", "limit": 1 }
```
## iteration two start
```json
{
  "timestamp": "2025-01-01T12:01:00Z",
  "kind": "iteration.started",
  "iterationId": 2,
  "status": "running",
  "summary": "Run two started."
}
```
## second insight events
```json
[
  { "kind": "agent.prompt.sent", "options": { "iterationId": 2, "status": "sent", "summary": "Target prompt sent.", "attributes": { "promptKind": "target", "model": "auto" } } },
  { "kind": "target.started", "options": { "iterationId": 2, "severity": "warning", "status": "running", "summary": "Run two target started." } }
]
```
## second insight intervals
```json
[
  { "iterationId": 2, "phase": "execution", "startMs": 0, "completedMs": 5 },
  { "iterationId": 2, "phase": "classification", "startMs": 2, "completedMs": 8 },
  { "iterationId": 2, "phase": "review", "startMs": 8, "completedMs": 15 }
]
```
## second classification event
```json
{
  "kind": "classification.mechanical.completed",
  "options": {
    "iterationId": 2,
    "status": "completed",
    "severity": "debug",
    "summary": "Run two classification completed.",
    "attributes": {
      "fileCount": 7,
      "diffCount": 8,
      "addedLineCount": 9,
      "deletedLineCount": 10,
      "editGroupCount": 11,
      "edgeCount": 12,
      "matchedIssueCount": 13,
      "unmatchedIssueCount": 14
    }
  }
}
```
## timeline insight intervals
```json
[
  { "iterationId": 1, "phase": "execution", "startMs": 0, "completedMs": 60 },
  { "iterationId": 1, "phase": "classification", "startMs": 40, "completedMs": 80 },
  { "iterationId": 1, "phase": "review", "startMs": 75, "completedMs": 90 }
]
```
## expected
```text
first checkpoint: iteration=1, iterations=1, executions=0, passes=0, latestMsNonNegative=True, through=14, events=14, classificationEvents=0, warnings=0, errors=0, turns=1, prompts=1, models=2, modelMs=1250, tokens=1000, tools=4, subagents=1, skills=1, mcpTools=1, edits=1, validations=0, phases=10/45, otherNonNegative=True, requested=auto/none, models=[gpt-5.5:high:1:625:500:0.75;gpt-5.5:medium:1:625:500:0.75], classification=0/0/+0/-0/0/0/0/0, issues=0/0/0
second checkpoint: iteration=1, iterations=1, executions=0, passes=0, latestMsNonNegative=True, through=21, events=21, classificationEvents=2, warnings=0, errors=0, turns=1, prompts=1, models=3, modelMs=1750, tokens=1500, tools=4, subagents=1, skills=1, mcpTools=1, edits=1, validations=1, phases=11/48, otherNonNegative=True, requested=auto/none, models=[claude-sonnet-4.6:unknown:1:500:500:0.25;gpt-5.5:high:1:625:500:0.75;gpt-5.5:medium:1:625:500:0.75], classification=2/3/+14/-5/5/8/9/10, issues=11/12/13
review-filter window: iteration=1, iterations=1, executions=0, passes=0, latestMsNonNegative=True, through=21, events=21, classificationEvents=2, warnings=0, errors=0, turns=1, prompts=1, models=3, modelMs=1750, tokens=1500, tools=4, subagents=1, skills=1, mcpTools=1, edits=1, validations=1, phases=11/48, otherNonNegative=True, requested=auto/none, models=[claude-sonnet-4.6:unknown:1:500:500:0.25;gpt-5.5:high:1:625:500:0.75;gpt-5.5:medium:1:625:500:0.75], classification=2/3/+14/-5/5/8/9/10, issues=11/12/13
empty-search window: iteration=1, iterations=1, executions=0, passes=0, latestMsNonNegative=True, through=21, events=21, classificationEvents=2, warnings=0, errors=0, turns=1, prompts=1, models=3, modelMs=1750, tokens=1500, tools=4, subagents=1, skills=1, mcpTools=1, edits=1, validations=1, phases=11/48, otherNonNegative=True, requested=auto/none, models=[claude-sonnet-4.6:unknown:1:500:500:0.25;gpt-5.5:high:1:625:500:0.75;gpt-5.5:medium:1:625:500:0.75], classification=2/3/+14/-5/5/8/9/10, issues=11/12/13
new run aggregate: iteration=2, iterations=2, executions=1, passes=0, latestMsNonNegative=True, through=24, events=24, classificationEvents=2, warnings=1, errors=0, turns=1, prompts=2, models=3, modelMs=1750, tokens=1500, tools=4, subagents=1, skills=1, mcpTools=1, edits=1, validations=1, phases=16/61, otherNonNegative=True, requested=auto/none, models=[claude-sonnet-4.6:unknown:1:500:500:0.25;gpt-5.5:high:1:625:500:0.75;gpt-5.5:medium:1:625:500:0.75], classification=0/0/+0/-0/0/0/0/0, issues=0/0/0
reloaded aggregate: iteration=2, iterations=2, executions=1, passes=0, latestMsNonNegative=True, through=24, events=24, classificationEvents=2, warnings=1, errors=0, turns=1, prompts=2, models=3, modelMs=1750, tokens=1500, tools=4, subagents=1, skills=1, mcpTools=1, edits=1, validations=1, phases=16/61, otherNonNegative=True, requested=auto/none, models=[claude-sonnet-4.6:unknown:1:500:500:0.25;gpt-5.5:high:1:625:500:0.75;gpt-5.5:medium:1:625:500:0.75], classification=0/0/+0/-0/0/0/0/0, issues=0/0/0
stale run aggregate: iteration=2, iterations=2, executions=1, passes=0, latestMsNonNegative=True, through=24, events=24, classificationEvents=2, warnings=1, errors=0, turns=1, prompts=2, models=3, modelMs=1750, tokens=1500, tools=4, subagents=1, skills=1, mcpTools=1, edits=1, validations=1, phases=16/61, otherNonNegative=True, requested=auto/none, models=[claude-sonnet-4.6:unknown:1:500:500:0.25;gpt-5.5:high:1:625:500:0.75;gpt-5.5:medium:1:625:500:0.75], classification=0/0/+0/-0/0/0/0/0, issues=0/0/0
stale projection ignored: True
current projection revision advanced: True
prior model contexts pruned: True
overlap union: phases=60/50/10
```
# Transform database event timeline filters
## scenario
```json
{
  "operation": "event-timeline-filters",
  "fixtureSeed": "event-sink"
}
```
## timeline events
```json
[
  {
    "kind": "iteration.started",
    "options": { "iterationId": 1, "summary": "Run A started.", "attributes": { "selected": 2 } }
  },
  {
    "kind": "target.started",
    "options": {
      "iterationId": 1,
      "targetId": "alpha-api",
      "queueItemId": "item_alpha-api",
      "queueAttempt": 1,
      "pass": 1,
      "status": "running",
      "summary": "Alpha started."
    }
  },
  {
    "kind": "target.completed",
    "options": {
      "iterationId": 2,
      "targetId": "beta-worker",
      "queueItemId": "item_beta-worker",
      "queueAttempt": 1,
      "status": "completed",
      "summary": "Beta completed."
    }
  },
  {
    "kind": "evidence.validation.failed",
    "options": {
      "iterationId": 1,
      "targetId": "alpha-api",
      "pass": 1,
      "severity": "warning",
      "status": "failed",
      "summary": "Alpha validation warning.",
      "reason": "RetryToken warning reason."
    }
  },
  {
    "kind": "agent.detail",
    "options": {
      "iterationId": 1,
      "targetId": "alpha-api",
      "pass": 2,
      "severity": "warning",
      "status": "failed",
      "summary": "Long detail event.",
      "reason": "longReasonNeedle\n{repeat}"
    },
    "repeatCount": 9000,
    "repeatCharacter": "x"
  },
  {
    "kind": "agent.summary-only",
    "options": {
      "iterationId": 2,
      "targetId": "beta-worker",
      "summary": "Long summary-only event {repeat} summaryOnlyContentNeedle"
    },
    "repeatCount": 260,
    "repeatCharacter": "x"
  },
  {
    "kind": "file.changed",
    "options": {
      "iterationId": 2,
      "targetId": "beta-worker",
      "summary": "Beta file changed.",
      "attributes": { "attributeNeedle": 1 }
    }
  },
  {
    "kind": "custom.notice",
    "options": {
      "iterationId": 2,
      "targetId": "beta-worker",
      "summary": "Uncategorized event defaults to unknown."
    }
  },
  {
    "kind": "agent.policy.filtered",
    "options": {
      "iterationId": 2,
      "targetId": "beta-worker",
      "severity": "warning",
      "summary": "Filtered 'glob' output.",
      "reason": "Tool result filtered by policy rules."
    }
  },
  {
    "kind": "agent.prompt.sent",
    "options": {
      "iterationId": 2,
      "targetId": "beta-worker",
      "pass": 3,
      "severity": "debug",
      "status": "sent",
      "summary": "Sent target prompt: 42 chars."
    }
  },
  {
    "kind": "agent.content",
    "options": {
      "iterationId": 2,
      "targetId": "beta-worker",
      "summary": "Explicit content event.",
      "reason": "explicit detail available",
      "content": "Full detail heading\ncontentSearchNeedle"
    }
  },
  {
    "kind": "iteration.completed",
    "options": {
      "iterationId": 2,
      "severity": "error",
      "status": "failed",
      "summary": "Run B failed."
    }
  }
]
```
## timeline pass event
```json
{
  "kind": "target.pass.completed",
  "options": {
    "iterationId": 1,
    "targetId": "alpha-api",
    "pass": 1,
    "status": "completed",
    "summary": "Alpha pass completed."
  }
}
```
## timeline kind events
```json
[
  { "kind": "agent.tool.started", "options": { "summary": "Generic tool started." } },
  { "kind": "agent.tool.edit.started", "options": { "summary": "Edit tool started." } },
  { "kind": "agent.skill.invoked", "options": { "summary": "Skill invoked." } },
  { "kind": "agent.tool.skill.started", "options": { "summary": "Skill tool started." } },
  { "kind": "agent.external.mcp.server.status", "options": { "summary": "MCP server status." } },
  { "kind": "agent.tool.mcp.started", "options": { "summary": "MCP tool started." } },
  { "kind": "agent.subagent.started", "options": { "summary": "Subagent started." } },
  { "kind": "agent.tool.subagent.started", "options": { "summary": "Subagent tool started." } }
]
```
## timeline queries
```json
{
  "iterationId": 1,
  "alphaTarget": "alpha-api",
  "afterLimit": 2,
  "betaAfterLimit": 10,
  "betaTarget": "beta-worker",
  "recentLimit": 2,
  "windows": {
    "before-last": { "limit": 2 },
    "debug": { "severity": "debug", "limit": 20 },
    "debug-plus": { "severity": "debug+", "limit": 20 },
    "info": { "severity": "info", "limit": 20 },
    "info-plus": { "severity": "info+", "limit": 20 },
    "warning": { "severity": "warning", "limit": 20 },
    "warning-plus": { "severity": "warning+", "limit": 20 },
    "execution": { "category": "execution", "limit": 10 },
    "target-kind": { "kind": "target", "limit": 10 },
    "evidence": { "category": "evidence", "limit": 10 },
    "governance": { "category": "governance", "limit": 10 },
    "unknown": { "category": "unknown", "limit": 10 },
    "prompt-kind": { "kind": "prompt", "limit": 10 },
    "validation-kind": { "kind": "evidence.validation.failed", "limit": 10 },
    "validation-evidence": { "category": "evidence", "kind": "evidence.validation.failed", "limit": 10 },
    "search": { "search": "attributeNeedle", "limit": 10 },
    "content-search": { "search": "contentSearchNeedle", "limit": 10 },
    "summary-search": { "search": "summaryOnlyContentNeedle", "limit": 10 },
    "clamped-small": { "limit": 0 },
    "clamped-large": { "limit": 5000 },
    "execution-kind": { "kind": "execution", "limit": 10 },
    "pass-kind": { "kind": "pass", "limit": 10 },
    "tool-kind": { "kind": "tool", "limit": 10 },
    "skill-kind": { "kind": "skill", "limit": 10 },
    "mcp-kind": { "kind": "mcp", "limit": 10 },
    "subagent-kind": { "kind": "subagent", "limit": 10 }
  }
}
```
## expected
```text
[all events]
1. iteration.started category=execution seq=1 iteration=1
2. target.started category=execution seq=2 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 pass=1 status=running
3. target.completed category=execution seq=3 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=completed
4. evidence.validation.failed category=evidence severity=error seq=4 iteration=1 target=alpha-api pass=1 status=failed
5. agent.detail category=unknown severity=error seq=5 iteration=1 target=alpha-api pass=2 status=failed reasonLength=8192 contentLength=8192 contentTruncated=True contentHasNewline=True
6. agent.summary-only category=unknown seq=6 iteration=2 target=beta-worker
7. file.changed category=unknown seq=7 iteration=2 target=beta-worker
8. custom.notice category=unknown seq=8 iteration=2 target=beta-worker
9. agent.policy.filtered category=governance severity=warning seq=9 iteration=2 target=beta-worker
10. agent.prompt.sent category=agents severity=debug seq=10 iteration=2 target=beta-worker pass=3 status=sent
11. agent.content category=unknown seq=11 iteration=2 target=beta-worker reasonLength=25 contentLength=39 contentTruncated=False contentHasNewline=True
12. iteration.completed category=execution severity=error seq=12 iteration=2 status=failed
count=12
[run 1 events]
1. iteration.started category=execution seq=1 iteration=1
2. target.started category=execution seq=2 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 pass=1 status=running
3. evidence.validation.failed category=evidence severity=error seq=4 iteration=1 target=alpha-api pass=1 status=failed
4. agent.detail category=unknown severity=error seq=5 iteration=1 target=alpha-api pass=2 status=failed reasonLength=8192 contentLength=8192 contentTruncated=True contentHasNewline=True
count=4
[alpha events]
1. target.started category=execution seq=2 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 pass=1 status=running
2. evidence.validation.failed category=evidence severity=error seq=4 iteration=1 target=alpha-api pass=1 status=failed
3. agent.detail category=unknown severity=error seq=5 iteration=1 target=alpha-api pass=2 status=failed reasonLength=8192 contentLength=8192 contentTruncated=True contentHasNewline=True
count=3
[after first limit 2 events]
1. target.started category=execution seq=2 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 pass=1 status=running
2. target.completed category=execution seq=3 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=completed
count=2
[after first beta events]
1. target.completed category=execution seq=3 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=completed
2. agent.summary-only category=unknown seq=6 iteration=2 target=beta-worker
3. file.changed category=unknown seq=7 iteration=2 target=beta-worker
4. custom.notice category=unknown seq=8 iteration=2 target=beta-worker
5. agent.policy.filtered category=governance severity=warning seq=9 iteration=2 target=beta-worker
6. agent.prompt.sent category=agents severity=debug seq=10 iteration=2 target=beta-worker pass=3 status=sent
7. agent.content category=unknown seq=11 iteration=2 target=beta-worker reasonLength=25 contentLength=39 contentTruncated=False contentHasNewline=True
count=7
[recent two events]
1. agent.content category=unknown seq=11 iteration=2 target=beta-worker reasonLength=25 contentLength=39 contentTruncated=False contentHasNewline=True
2. iteration.completed category=execution severity=error seq=12 iteration=2 status=failed
count=2
[before last limit 2 window]
1. agent.prompt.sent category=agents severity=debug seq=10 iteration=2 target=beta-worker pass=3 status=sent
2. agent.content category=unknown seq=11 iteration=2 target=beta-worker reasonLength=25 contentLength=39 contentTruncated=False contentHasNewline=True
count=2
hasOlder=True
hasNewer=True
firstSequence=10
lastSequence=11
[debug window]
1. agent.prompt.sent category=agents severity=debug seq=10 iteration=2 target=beta-worker pass=3 status=sent
count=1
hasOlder=False
hasNewer=False
firstSequence=10
lastSequence=10
[debug plus window]
1. iteration.started category=execution seq=1 iteration=1
2. target.started category=execution seq=2 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 pass=1 status=running
3. target.completed category=execution seq=3 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=completed
4. evidence.validation.failed category=evidence severity=error seq=4 iteration=1 target=alpha-api pass=1 status=failed
5. agent.detail category=unknown severity=error seq=5 iteration=1 target=alpha-api pass=2 status=failed reasonLength=8192 contentLength=8192 contentTruncated=True contentHasNewline=True
6. agent.summary-only category=unknown seq=6 iteration=2 target=beta-worker
7. file.changed category=unknown seq=7 iteration=2 target=beta-worker
8. custom.notice category=unknown seq=8 iteration=2 target=beta-worker
9. agent.policy.filtered category=governance severity=warning seq=9 iteration=2 target=beta-worker
10. agent.prompt.sent category=agents severity=debug seq=10 iteration=2 target=beta-worker pass=3 status=sent
11. agent.content category=unknown seq=11 iteration=2 target=beta-worker reasonLength=25 contentLength=39 contentTruncated=False contentHasNewline=True
12. iteration.completed category=execution severity=error seq=12 iteration=2 status=failed
count=12
hasOlder=False
hasNewer=False
firstSequence=1
lastSequence=12
[info window]
1. iteration.started category=execution seq=1 iteration=1
2. target.started category=execution seq=2 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 pass=1 status=running
3. target.completed category=execution seq=3 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=completed
4. agent.summary-only category=unknown seq=6 iteration=2 target=beta-worker
5. file.changed category=unknown seq=7 iteration=2 target=beta-worker
6. custom.notice category=unknown seq=8 iteration=2 target=beta-worker
7. agent.content category=unknown seq=11 iteration=2 target=beta-worker reasonLength=25 contentLength=39 contentTruncated=False contentHasNewline=True
count=7
hasOlder=False
hasNewer=False
firstSequence=1
lastSequence=11
[info plus window]
1. iteration.started category=execution seq=1 iteration=1
2. target.started category=execution seq=2 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 pass=1 status=running
3. target.completed category=execution seq=3 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=completed
4. evidence.validation.failed category=evidence severity=error seq=4 iteration=1 target=alpha-api pass=1 status=failed
5. agent.detail category=unknown severity=error seq=5 iteration=1 target=alpha-api pass=2 status=failed reasonLength=8192 contentLength=8192 contentTruncated=True contentHasNewline=True
6. agent.summary-only category=unknown seq=6 iteration=2 target=beta-worker
7. file.changed category=unknown seq=7 iteration=2 target=beta-worker
8. custom.notice category=unknown seq=8 iteration=2 target=beta-worker
9. agent.policy.filtered category=governance severity=warning seq=9 iteration=2 target=beta-worker
10. agent.content category=unknown seq=11 iteration=2 target=beta-worker reasonLength=25 contentLength=39 contentTruncated=False contentHasNewline=True
11. iteration.completed category=execution severity=error seq=12 iteration=2 status=failed
count=11
hasOlder=False
hasNewer=False
firstSequence=1
lastSequence=12
[warning window]
1. agent.policy.filtered category=governance severity=warning seq=9 iteration=2 target=beta-worker
count=1
hasOlder=False
hasNewer=False
firstSequence=9
lastSequence=9
[warning plus window]
1. evidence.validation.failed category=evidence severity=error seq=4 iteration=1 target=alpha-api pass=1 status=failed
2. agent.detail category=unknown severity=error seq=5 iteration=1 target=alpha-api pass=2 status=failed reasonLength=8192 contentLength=8192 contentTruncated=True contentHasNewline=True
3. agent.policy.filtered category=governance severity=warning seq=9 iteration=2 target=beta-worker
4. iteration.completed category=execution severity=error seq=12 iteration=2 status=failed
count=4
hasOlder=False
hasNewer=False
firstSequence=4
lastSequence=12
[execution window]
1. iteration.started category=execution seq=1 iteration=1
2. target.started category=execution seq=2 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 pass=1 status=running
3. target.completed category=execution seq=3 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=completed
4. iteration.completed category=execution severity=error seq=12 iteration=2 status=failed
count=4
hasOlder=False
hasNewer=False
firstSequence=1
lastSequence=12
[target kind window]
1. target.started category=execution seq=2 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 pass=1 status=running
2. target.completed category=execution seq=3 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=completed
count=2
hasOlder=False
hasNewer=False
firstSequence=2
lastSequence=3
[evidence window]
1. evidence.validation.failed category=evidence severity=error seq=4 iteration=1 target=alpha-api pass=1 status=failed
count=1
hasOlder=False
hasNewer=False
firstSequence=4
lastSequence=4
[governance window]
1. agent.policy.filtered category=governance severity=warning seq=9 iteration=2 target=beta-worker
count=1
hasOlder=False
hasNewer=False
firstSequence=9
lastSequence=9
[unknown window]
1. agent.detail category=unknown severity=error seq=5 iteration=1 target=alpha-api pass=2 status=failed reasonLength=8192 contentLength=8192 contentTruncated=True contentHasNewline=True
2. agent.summary-only category=unknown seq=6 iteration=2 target=beta-worker
3. file.changed category=unknown seq=7 iteration=2 target=beta-worker
4. custom.notice category=unknown seq=8 iteration=2 target=beta-worker
5. agent.content category=unknown seq=11 iteration=2 target=beta-worker reasonLength=25 contentLength=39 contentTruncated=False contentHasNewline=True
count=5
hasOlder=False
hasNewer=False
firstSequence=5
lastSequence=11
[prompt kind window]
1. agent.prompt.sent category=agents severity=debug seq=10 iteration=2 target=beta-worker pass=3 status=sent
count=1
hasOlder=False
hasNewer=False
firstSequence=10
lastSequence=10
[validation kind window]
1. evidence.validation.failed category=evidence severity=error seq=4 iteration=1 target=alpha-api pass=1 status=failed
count=1
hasOlder=False
hasNewer=False
firstSequence=4
lastSequence=4
[validation evidence kind window]
1. evidence.validation.failed category=evidence severity=error seq=4 iteration=1 target=alpha-api pass=1 status=failed
count=1
hasOlder=False
hasNewer=False
firstSequence=4
lastSequence=4
[search window]
1. file.changed category=unknown seq=7 iteration=2 target=beta-worker
count=1
hasOlder=False
hasNewer=False
firstSequence=7
lastSequence=7
[content search window]
1. agent.content category=unknown seq=11 iteration=2 target=beta-worker reasonLength=25 contentLength=39 contentTruncated=False contentHasNewline=True
count=1
hasOlder=False
hasNewer=False
firstSequence=11
lastSequence=11
[summary-only content search window]
count=0
hasOlder=False
hasNewer=False
firstSequence=0
lastSequence=0
[clamped small window]
1. iteration.completed category=execution severity=error seq=12 iteration=2 status=failed
count=1
hasOlder=True
hasNewer=False
firstSequence=12
lastSequence=12
[clamped large window]
1. iteration.started category=execution seq=1 iteration=1
2. target.started category=execution seq=2 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 pass=1 status=running
3. target.completed category=execution seq=3 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=completed
4. evidence.validation.failed category=evidence severity=error seq=4 iteration=1 target=alpha-api pass=1 status=failed
5. agent.detail category=unknown severity=error seq=5 iteration=1 target=alpha-api pass=2 status=failed reasonLength=8192 contentLength=8192 contentTruncated=True contentHasNewline=True
6. agent.summary-only category=unknown seq=6 iteration=2 target=beta-worker
7. file.changed category=unknown seq=7 iteration=2 target=beta-worker
8. custom.notice category=unknown seq=8 iteration=2 target=beta-worker
9. agent.policy.filtered category=governance severity=warning seq=9 iteration=2 target=beta-worker
10. agent.prompt.sent category=agents severity=debug seq=10 iteration=2 target=beta-worker pass=3 status=sent
11. agent.content category=unknown seq=11 iteration=2 target=beta-worker reasonLength=25 contentLength=39 contentTruncated=False contentHasNewline=True
12. iteration.completed category=execution severity=error seq=12 iteration=2 status=failed
count=12
hasOlder=False
hasNewer=False
firstSequence=1
lastSequence=12
[execution kind window]
1. target.started category=execution seq=2 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 pass=1 status=running
count=1
hasOlder=False
hasNewer=False
firstSequence=2
lastSequence=2
[pass kind window]
1. target.pass.completed category=execution seq=13 iteration=1 target=alpha-api pass=1 status=completed
count=1
hasOlder=False
hasNewer=False
firstSequence=13
lastSequence=13
[tool kind window]
1. agent.tool.started category=agents seq=14
count=1
hasOlder=False
hasNewer=False
firstSequence=14
lastSequence=14
[skill kind window]
1. agent.skill.invoked category=agents seq=16
2. agent.tool.skill.started category=agents seq=17
count=2
hasOlder=False
hasNewer=False
firstSequence=16
lastSequence=17
[mcp kind window]
1. agent.external.mcp.server.status category=agents seq=18
2. agent.tool.mcp.started category=agents seq=19
count=2
hasOlder=False
hasNewer=False
firstSequence=18
lastSequence=19
[subagent kind window]
1. agent.subagent.started category=agents seq=20
2. agent.tool.subagent.started category=agents seq=21
count=2
hasOlder=False
hasNewer=False
firstSequence=20
lastSequence=21
```
# Transform event sink compact events filter
## scenario
```json
{
  "operation": "compact-event-filter",
  "fixtureSeed": "event-sink"
}
```
## compact events
```json
[
  { "kind": "agent.permission.requested", "options": { "status": "requested", "severity": "debug", "summary": "permission requested" } },
  { "kind": "agent.permission.completed", "options": { "status": "completed", "severity": "debug", "summary": "permission approved" } },
  { "kind": "agent.permission.completed", "options": { "status": "denied", "severity": "warning", "summary": "permission denied" } },
  { "kind": "agent.hook.started", "options": { "status": "started", "severity": "debug", "summary": "hook started" } },
  { "kind": "agent.hook.progress", "options": { "status": "progress", "severity": "debug", "summary": "hook progress" } },
  { "kind": "agent.hook.completed", "options": { "status": "completed", "severity": "debug", "summary": "hook completed" } },
  { "kind": "agent.hook.completed", "options": { "status": "failed", "severity": "warning", "summary": "hook failed" } },
  { "kind": "agent.assistant.turn.started", "options": { "status": "started", "severity": "debug", "summary": "assistant turn started" } },
  { "kind": "agent.assistant.turn.completed", "options": { "status": "completed", "severity": "debug", "summary": "assistant turn completed" } },
  { "kind": "agent.assistant.turn.retried", "options": { "status": "retried", "severity": "warning", "summary": "assistant turn retried" } },
  { "kind": "agent.assistant.turn.aborted", "options": { "status": "aborted", "severity": "warning", "summary": "assistant turn aborted" } },
  { "kind": "agent.assistant.intent", "options": { "status": "intent", "severity": "debug", "summary": "assistant intent" } },
  { "kind": "agent.assistant.server.tool.progress", "options": { "status": "searching", "severity": "debug", "summary": "server tool progress" } },
  { "kind": "agent.session.health", "options": { "status": "usage", "severity": "debug", "summary": "session usage" } },
  { "kind": "agent.session.info", "options": { "status": "info", "severity": "debug", "summary": "session info" } },
  { "kind": "agent.session.snapshot.rewound", "options": { "status": "rewound", "severity": "warning", "summary": "session snapshot rewound" } },
  { "kind": "agent.session.usage.checkpoint", "options": { "status": "checkpointed", "severity": "debug", "summary": "usage checkpoint" } },
  { "kind": "agent.session.context.changed", "options": { "status": "changed", "severity": "debug", "summary": "session context changed" } },
  { "kind": "agent.session.task.completed", "options": { "status": "completed", "severity": "info", "summary": "session task completed" } },
  { "kind": "agent.model.started", "options": { "status": "started", "severity": "debug", "summary": "model started" } },
  { "kind": "agent.model.changed", "options": { "status": "changed", "severity": "debug", "summary": "model changed" } },
  { "kind": "agent.model.resolved", "options": { "status": "resolved", "severity": "debug", "summary": "model resolved" } },
  { "kind": "agent.environment.tools.updated", "options": { "status": "updated", "severity": "debug", "summary": "tools updated" } },
  { "kind": "agent.environment.permissions.changed", "options": { "status": "changed", "severity": "debug", "summary": "permissions changed" } },
  { "kind": "agent.environment.skills.loaded", "options": { "status": "loaded", "severity": "debug", "summary": "skills loaded" } },
  { "kind": "agent.environment.extensions.loaded", "options": { "status": "loaded", "severity": "debug", "summary": "extensions loaded" } },
  { "kind": "agent.skill.invoked", "options": { "status": "invoked", "severity": "info", "summary": "skill invoked" } },
  { "kind": "agent.workspace.file.changed", "options": { "status": "updated", "severity": "debug", "summary": "workspace file changed" } },
  { "kind": "agent.external.mcp.oauth", "options": { "status": "completed", "severity": "debug", "summary": "mcp oauth completed" } },
  { "kind": "agent.external.mcp.oauth", "options": { "status": "required", "severity": "warning", "summary": "mcp oauth required" } },
  { "kind": "agent.external.mcp.servers.loaded", "options": { "status": "loaded", "severity": "debug", "summary": "mcp servers loaded" } },
  { "kind": "agent.external.mcp.server.status", "options": { "status": "running", "severity": "debug", "summary": "mcp server running" } },
  { "kind": "agent.external.mcp.server.status", "options": { "status": "failed", "severity": "warning", "summary": "mcp server failed" } },
  { "kind": "agent.tool.started", "options": { "status": "started", "severity": "debug", "summary": "tool started" } },
  { "kind": "agent.tool.completed", "options": { "status": "completed", "severity": "debug", "summary": "tool completed" } },
  { "kind": "agent.tool.skill.started", "options": { "status": "started", "severity": "debug", "summary": "skill invocation started" } },
  { "kind": "agent.tool.skill.completed", "options": { "status": "completed", "severity": "debug", "summary": "skill invoked" } },
  { "kind": "agent.tool.mcp.started", "options": { "status": "started", "severity": "debug", "summary": "mcp tool invocation started" } },
  { "kind": "agent.tool.mcp.completed", "options": { "status": "completed", "severity": "debug", "summary": "mcp tool completed" } },
  { "kind": "agent.tool.subagent.started", "options": { "status": "started", "severity": "debug", "summary": "subagent launch started" } },
  { "kind": "agent.tool.subagent.completed", "options": { "status": "completed", "severity": "debug", "summary": "subagent launch completed" } },
  { "kind": "agent.tool.search.activated", "options": { "status": "activated", "severity": "debug", "summary": "tool search activated" } },
  { "kind": "agent.subagent.selected", "options": { "status": "selected", "severity": "debug", "summary": "subagent selected" } },
  { "kind": "agent.subagent.deselected", "options": { "status": "deselected", "severity": "debug", "summary": "subagent deselected" } },
  { "kind": "agent.subagent.started", "options": { "status": "started", "severity": "info", "summary": "subagent started" } },
  { "kind": "agent.subagent.completed", "options": { "status": "completed", "severity": "info", "summary": "subagent completed" } },
  { "kind": "agent.external.mcp.tool.completed", "options": { "status": "completed", "severity": "debug", "summary": "mcp tool completed" } },
  { "kind": "agent.model.failure", "options": { "status": "failed", "severity": "error", "summary": "model failed" } },
  { "kind": "agent.input.user.requested", "options": { "status": "requested", "severity": "debug", "summary": "input requested" } },
  { "kind": "agent.prompt.sent", "options": { "status": "sent", "severity": "info", "summary": "prompt sent" } },
  { "kind": "target.started", "options": { "status": "running", "severity": "info", "summary": "target started" } }
]
```
## expected
```text
Default:
agent.permission.requested|requested|debug|permission requested
agent.permission.completed|completed|debug|permission approved
agent.permission.completed|denied|warning|permission denied
agent.hook.started|started|debug|hook started
agent.hook.progress|progress|debug|hook progress
agent.hook.completed|completed|debug|hook completed
agent.hook.completed|failed|error|hook failed
agent.assistant.turn.started|started|debug|assistant turn started
agent.assistant.turn.completed|completed|debug|assistant turn completed
agent.assistant.turn.retried|retried|warning|assistant turn retried
agent.assistant.turn.aborted|aborted|warning|assistant turn aborted
agent.assistant.intent|intent|debug|assistant intent
agent.assistant.server.tool.progress|searching|debug|server tool progress
agent.session.health|usage|debug|session usage
agent.session.info|info|debug|session info
agent.session.snapshot.rewound|rewound|warning|session snapshot rewound
agent.session.usage.checkpoint|checkpointed|debug|usage checkpoint
agent.session.context.changed|changed|debug|session context changed
agent.session.task.completed|completed|info|session task completed
agent.model.started|started|debug|model started
agent.model.changed|changed|debug|model changed
agent.model.resolved|resolved|debug|model resolved
agent.environment.tools.updated|updated|debug|tools updated
agent.environment.permissions.changed|changed|debug|permissions changed
agent.environment.skills.loaded|loaded|debug|skills loaded
agent.environment.extensions.loaded|loaded|debug|extensions loaded
agent.skill.invoked|invoked|info|skill invoked
agent.workspace.file.changed|updated|debug|workspace file changed
agent.external.mcp.oauth|completed|debug|mcp oauth completed
agent.external.mcp.oauth|required|warning|mcp oauth required
agent.external.mcp.servers.loaded|loaded|debug|mcp servers loaded
agent.external.mcp.server.status|running|debug|mcp server running
agent.external.mcp.server.status|failed|error|mcp server failed
agent.tool.started|started|debug|tool started
agent.tool.completed|completed|debug|tool completed
agent.tool.skill.started|started|debug|skill invocation started
agent.tool.skill.completed|completed|debug|skill invoked
agent.tool.mcp.started|started|debug|mcp tool invocation started
agent.tool.mcp.completed|completed|debug|mcp tool completed
agent.tool.subagent.started|started|debug|subagent launch started
agent.tool.subagent.completed|completed|debug|subagent launch completed
agent.tool.search.activated|activated|debug|tool search activated
agent.subagent.selected|selected|debug|subagent selected
agent.subagent.deselected|deselected|debug|subagent deselected
agent.subagent.started|started|info|subagent started
agent.subagent.completed|completed|info|subagent completed
agent.external.mcp.tool.completed|completed|debug|mcp tool completed
agent.model.failure|failed|error|model failed
agent.input.user.requested|requested|debug|input requested
agent.prompt.sent|sent|info|prompt sent
target.started|running|info|target started
Compact:
agent.permission.completed|denied|warning|permission denied
agent.hook.completed|failed|error|hook failed
agent.assistant.turn.retried|retried|warning|assistant turn retried
agent.assistant.turn.aborted|aborted|warning|assistant turn aborted
agent.session.snapshot.rewound|rewound|warning|session snapshot rewound
agent.session.task.completed|completed|info|session task completed
agent.skill.invoked|invoked|info|skill invoked
agent.external.mcp.oauth|required|warning|mcp oauth required
agent.external.mcp.server.status|failed|error|mcp server failed
agent.tool.started|started|debug|tool started
agent.tool.completed|completed|debug|tool completed
agent.tool.skill.started|started|debug|skill invocation started
agent.tool.skill.completed|completed|debug|skill invoked
agent.tool.mcp.started|started|debug|mcp tool invocation started
agent.tool.mcp.completed|completed|debug|mcp tool completed
agent.tool.subagent.started|started|debug|subagent launch started
agent.tool.subagent.completed|completed|debug|subagent launch completed
agent.subagent.selected|selected|debug|subagent selected
agent.subagent.deselected|deselected|debug|subagent deselected
agent.subagent.started|started|info|subagent started
agent.subagent.completed|completed|info|subagent completed
agent.external.mcp.tool.completed|completed|debug|mcp tool completed
agent.model.failure|failed|error|model failed
agent.input.user.requested|requested|debug|input requested
agent.prompt.sent|sent|info|prompt sent
target.started|running|info|target started
```
# Transform event sink live stream
## scenario
```json
{
  "operation": "event-live-stream",
  "fixtureSeed": "event-sink"
}
```
## live events
```json
{
  "kind": "target.pass.completed",
  "events": [
    { "iterationId": 1, "pass": 1, "summary": "event-01" },
    { "iterationId": 1, "pass": 2, "summary": "event-02" },
    { "iterationId": 1, "pass": 3, "summary": "event-03" },
    { "iterationId": 1, "pass": 4, "summary": "event-04" },
    { "iterationId": 1, "pass": 5, "summary": "event-05" },
    { "iterationId": 1, "pass": 6, "summary": "event-06" },
    { "iterationId": 1, "pass": 7, "summary": "event-07" },
    { "iterationId": 1, "pass": 8, "summary": "event-08" },
    { "iterationId": 1, "pass": 9, "summary": "event-09" },
    { "iterationId": 1, "pass": 10, "summary": "event-10" },
    { "iterationId": 1, "pass": 11, "summary": "event-11" },
    { "iterationId": 1, "pass": 12, "summary": "event-12" },
    { "iterationId": 1, "pass": 13, "summary": "event-13" },
    { "iterationId": 1, "pass": 14, "summary": "event-14" },
    { "iterationId": 1, "pass": 15, "summary": "event-15" },
    { "iterationId": 1, "pass": 16, "summary": "event-16" },
    { "iterationId": 1, "pass": 17, "summary": "event-17" },
    { "iterationId": 1, "pass": 18, "summary": "event-18" },
    { "iterationId": 1, "pass": 19, "summary": "event-19" },
    { "iterationId": 1, "pass": 20, "summary": "event-20" },
    { "iterationId": 1, "pass": 21, "summary": "event-21" },
    { "iterationId": 1, "pass": 22, "summary": "event-22" },
    { "iterationId": 1, "pass": 23, "summary": "event-23" },
    { "iterationId": 1, "pass": 24, "summary": "event-24" }
  ],
  "failureEvent": { "summary": "boom" }
}
```
## expected
```text
emitted=24
liveLineCount=24
invalidJsonlLines=0
flushCount=24
flushPerRecord=True
liveOrderMatchesEmission=True
durableCount=24
durableOrderMatchesEmission=True
writerFailureIgnored=True
```
# Transform service auto parallelism cap
## scenario
```json
{ "operation": "auto-parallelism" }
```
## parallelism
```json
{
  "autoCap": 4,
  "targetCount": 6,
  "explicitParallelism": 5,
  "selector": "all"
}
```
## expected
```text
DefaultIterationMatchesAutoCap=True
DefaultQueueMatchesAutoCap=True
ExplicitIterationCanExceedAutoCap=True
ExplicitQueueCanExceedAutoCap=True
```
# Transform service database backed queue API
## scenario
```json
{ "operation": "database-api" }
```
## queue api
```json
{
  "workspacePath": "workspace",
  "selector": "all",
  "parallelDegree": 1,
  "workerA": "worker-a",
  "workerB": "worker-b",
  "staleFailure": "Late failure should not overwrite completion.",
  "blockedFailure": "Needs product guidance.",
  "blocked": true
}
```
## target catalog
```json
{
  "targets": [
    { "id": "alpha-api", "path": "workspace/alpha" },
    { "id": "beta-worker", "path": "workspace/beta" },
    { "id": "gamma-api", "path": "workspace/gamma" }
  ]
}
```
## queue contract
```json
{
  "name": "Database Queue Runtime",
  "goal": "Persist queue transitions in SQLite.",
  "scope": { "authority": "search" },
  "expectedPatterns": [
    {
      "id": "db-queue-call",
      "title": "Replace DB queue call",
      "description": "Replace OldCall with NewCall.",
      "find": { "snippet": "OldCall();" },
      "ensure": { "snippet": "NewCall is used instead of OldCall." }
    }
  ],
  "validationCommands": [
    {
      "id": "build",
      "description": "Builds the workspace before queue processing.",
      "command": "dotnet build"
    }
  ],
  "requirements": [
    {
      "id": "queue-transitions-stored",
      "description": "Queue transitions are stored in SQLite."
    }
  ]
}
```
## alpha submission
```json
{
  "submissionId": "sub-alpha-db-1",
  "summary": "Alpha migrated.",
  "changedFiles": [{ "path": "alpha.cs", "changeType": "Modified" }],
  "validation": { "passed": true, "summary": "Alpha validation passed." }
}
```
## file workspace/alpha/.compose.project.json
```json
{}
```
## file workspace/alpha/alpha.cs
```csharp
OldCall();
```
## file workspace/beta/.compose.project.json
```json
{}
```
## file workspace/beta/beta.cs
```csharp
OldCall();
```
## file workspace/gamma/.compose.project.json
```json
{}
```
## file workspace/gamma/gamma.cs
```csharp
OldCall();
```
## expected
```text
# DB-backed Queue
# Init
Ok=True, Operation=init, State=running, Version=1, Parallelism=1, Active=0, Available=1, Pending=3, Claimed=0, Done=2, Failed=0, Blocked=0, ClaimHealth=Active:0,Stale:0,Persisted:0
# Claim alpha
Ok=True, Operation=claim, State=running, Version=2, Parallelism=1, Active=1, Available=0, Pending=2, Claimed=1, Done=2, Failed=0, Blocked=0, ClaimHealth=Active:1,Stale:0,Persisted:1
  Claim: Target=alpha-api, ItemId=item_alpha-api, HasToken=True, Attempt=1
# Capacity exhausted
Ok=True, Operation=claim, State=running, Version=2, Parallelism=1, Active=1, Available=0, Pending=2, Claimed=1, Done=2, Failed=0, Blocked=0, ClaimHealth=Active:1,Stale:0,Persisted:1
# Complete alpha
Ok=True, Operation=complete, State=running, Version=3, Parallelism=1, Active=0, Available=1, Pending=2, Claimed=0, Done=3, Failed=0, Blocked=0, ClaimHealth=Active:0,Stale:0,Persisted:0
  Target=alpha-api, ItemId=item_alpha-api, Submission=sub-alpha-db-1
  Changed: alpha.cs
# Stale alpha token
  Exception=UnauthorizedAccessException
  Message=Claim token does not match queue item `item_alpha-api`.
# Claim beta
Ok=True, Operation=claim, State=running, Version=4, Parallelism=1, Active=1, Available=0, Pending=1, Claimed=1, Done=3, Failed=0, Blocked=0, ClaimHealth=Active:1,Stale:0,Persisted:1
  Claim: Target=beta-worker, ItemId=item_beta-worker, HasToken=True, Attempt=1
# Block beta
Ok=True, Operation=fail, State=running, Version=5, Parallelism=1, Active=0, Available=1, Pending=1, Claimed=0, Done=3, Failed=0, Blocked=1, ClaimHealth=Active:0,Stale:0,Persisted:0
  Target=beta-worker, ItemId=item_beta-worker, Submission=none
  Reason: Needs product guidance.
# Status
Ok=True, Operation=status, State=running, Version=5, Parallelism=1, Active=0, Available=1, Pending=1, Claimed=0, Done=3, Failed=0, Blocked=1, ClaimHealth=Active:0,Stale:0,Persisted:0
QueueState=running, Version=5, Items=5
QueueCounts=Done:3,Blocked:1,Pending:1
TargetCounts=Completed:1,Blocked:1,Queued:1
# Rows
alpha-api: status=done, attempt=1, version=3
beta-worker: status=blocked, attempt=1, version=3
gamma-api: status=pending, attempt=0, version=1
```
# Transform service durable event export contract
## scenario
```json
{ "operation": "durable-event-export" }
```
## durable export
```json
{
  "firstSelector": "name:alpha-api",
  "secondSelector": "name:beta-worker",
  "firstTargetId": "alpha-api",
  "secondTargetId": "beta-worker",
  "eventLimit": 1000,
  "search": "Iteration"
}
```
## expected
```text
# Dry run
Ok=True, DryRun=True, Selector=name:alpha-api, Pattern=all, Iteration=none, AcceptedCriteria=False, Diagnostics=0, Selected=1, Accepted=1, Skipped=0, Parallelism=1, Guidance=False, ReviewFeedback=0
  alpha-api: WouldRun=True, Accepted=True, Started=False, Previous=Planned, Decision=none, Reason=Dry run: target would run.
  Next: compose transform inspect queue-contract --json
  Next: compose transform run queue-contract --targets name:alpha-api --accept-criteria --json
# First iteration
Ok=True, DryRun=False, Selector=name:alpha-api, Pattern=all, Iteration=1, AcceptedCriteria=True, Diagnostics=0, Selected=1, Accepted=1, Skipped=0, Parallelism=1, Guidance=False, ReviewFeedback=0
  alpha-api: WouldRun=True, Accepted=True, Started=True, Previous=Planned, Decision=none, Reason=Execution drained cleanly.
  Next: compose transform review queue-contract --json
  Next: compose transform inspect queue-contract --json
  Next: compose transform inspect queue-contract --target-groups --json
  Next: compose transform inspect queue-contract --section all --json
# Second iteration
Ok=True, DryRun=False, Selector=name:beta-worker, Pattern=all, Iteration=2, AcceptedCriteria=True, Diagnostics=0, Selected=1, Accepted=1, Skipped=0, Parallelism=1, Guidance=False, ReviewFeedback=0
  beta-worker: WouldRun=True, Accepted=True, Started=True, Previous=Planned, Decision=none, Reason=Execution drained cleanly.
  Next: compose transform review queue-contract --json
  Next: compose transform inspect queue-contract --json
  Next: compose transform inspect queue-contract --target-groups --json
  Next: compose transform inspect queue-contract --section all --json
# Third iteration
Ok=True, DryRun=False, Selector=name:alpha-api, Pattern=all, Iteration=3, AcceptedCriteria=True, Diagnostics=0, Selected=1, Accepted=1, Skipped=0, Parallelism=1, Guidance=False, ReviewFeedback=0
  alpha-api: WouldRun=True, Accepted=True, Started=True, Previous=Completed, Decision=Done, Reason=Execution drained cleanly.
  Next: compose transform review queue-contract --json
  Next: compose transform inspect queue-contract --json
  Next: compose transform inspect queue-contract --target-groups --json
  Next: compose transform inspect queue-contract --section all --json
After first: alpha=iteration1/passes1, beta=iterationnone/passes0
After second: alpha=iteration1/passes1, beta=iteration2/passes1
After third: alpha=iteration3/passes1, beta=iteration2/passes1
Current diffs before pass: alpha-api-v1:0, beta-worker-v1:0, alpha-api-v2:1
Current diffs: alpha-api=iteration3:alpha-api-v2, beta-worker=iteration2:beta-worker-v1
Transform insights: iterations=3, passes=3, events=30, files=2, diffs=2, lines=+2/-2
[all durable events]
1. iteration.started category=execution seq=1 iteration=1
2. queue.initialized category=execution seq=2 iteration=1 status=running pending=1 claimed=0 completed=2 blocked=0 failed=0
3. queue.item.claimed category=execution seq=3 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 status=claimed pending=0 claimed=1 completed=2 blocked=0 failed=0
4. target.started category=execution seq=4 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 status=Running
5. evidence.diff.reconcile.completed category=evidence severity=debug seq=5 iteration=1 target=alpha-api pass=1 status=completed
6. target.pass.completed category=execution seq=6 iteration=1 target=alpha-api pass=1 status=completed
7. target.completed category=execution seq=7 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 decision=Done status=Completed
8. agent.activity.changed category=agents seq=8 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 summary=Awaiting review
9. queue.item.completed category=execution seq=9 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 status=done contentLength=26 contentTruncated=False contentHasNewline=False pending=0 claimed=0 completed=3 blocked=0 failed=0
10. iteration.completed category=execution seq=10 iteration=1 status=passed completed=1 blocked=0 failed=0
11. iteration.started category=execution seq=11 iteration=2
12. queue.initialized category=execution seq=12 iteration=2 status=running pending=1 claimed=0 completed=2 blocked=0 failed=0
13. queue.item.claimed category=execution seq=13 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=claimed pending=0 claimed=1 completed=2 blocked=0 failed=0
14. target.started category=execution seq=14 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=Running
15. evidence.diff.reconcile.completed category=evidence severity=debug seq=15 iteration=2 target=beta-worker pass=1 status=completed
16. target.pass.completed category=execution seq=16 iteration=2 target=beta-worker pass=1 status=completed
17. target.completed category=execution seq=17 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 decision=Done status=Completed
18. agent.activity.changed category=agents seq=18 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 summary=Awaiting review
19. queue.item.completed category=execution seq=19 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=done contentLength=26 contentTruncated=False contentHasNewline=False pending=0 claimed=0 completed=3 blocked=0 failed=0
20. iteration.completed category=execution seq=20 iteration=2 status=passed completed=1 blocked=0 failed=0
21. iteration.started category=execution seq=21 iteration=3
22. queue.initialized category=execution seq=22 iteration=3 status=running pending=1 claimed=0 completed=2 blocked=0 failed=0
23. queue.item.claimed category=execution seq=23 iteration=3 target=alpha-api item=item_alpha-api queueAttempt=1 status=claimed pending=0 claimed=1 completed=2 blocked=0 failed=0
24. target.started category=execution seq=24 iteration=3 target=alpha-api item=item_alpha-api queueAttempt=1 status=Running
25. evidence.diff.reconcile.completed category=evidence severity=debug seq=25 iteration=3 target=alpha-api pass=1 status=completed
26. target.pass.completed category=execution seq=26 iteration=3 target=alpha-api pass=1 status=completed
27. target.completed category=execution seq=27 iteration=3 target=alpha-api item=item_alpha-api queueAttempt=1 decision=Done status=Completed
28. agent.activity.changed category=agents seq=28 iteration=3 target=alpha-api item=item_alpha-api queueAttempt=1 summary=Awaiting review
29. queue.item.completed category=execution seq=29 iteration=3 target=alpha-api item=item_alpha-api queueAttempt=1 status=done contentLength=26 contentTruncated=False contentHasNewline=False pending=0 claimed=0 completed=3 blocked=0 failed=0
30. iteration.completed category=execution seq=30 iteration=3 status=passed completed=1 blocked=0 failed=0
count=30
hasOlder=False
hasNewer=False
firstSequence=1
lastSequence=30
[first iteration events]
1. iteration.started category=execution seq=1 iteration=1
2. queue.initialized category=execution seq=2 iteration=1 status=running pending=1 claimed=0 completed=2 blocked=0 failed=0
3. queue.item.claimed category=execution seq=3 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 status=claimed pending=0 claimed=1 completed=2 blocked=0 failed=0
4. target.started category=execution seq=4 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 status=Running
5. evidence.diff.reconcile.completed category=evidence severity=debug seq=5 iteration=1 target=alpha-api pass=1 status=completed
6. target.pass.completed category=execution seq=6 iteration=1 target=alpha-api pass=1 status=completed
7. target.completed category=execution seq=7 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 decision=Done status=Completed
8. agent.activity.changed category=agents seq=8 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 summary=Awaiting review
9. queue.item.completed category=execution seq=9 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 status=done contentLength=26 contentTruncated=False contentHasNewline=False pending=0 claimed=0 completed=3 blocked=0 failed=0
10. iteration.completed category=execution seq=10 iteration=1 status=passed completed=1 blocked=0 failed=0
count=10
hasOlder=False
hasNewer=False
firstSequence=1
lastSequence=10
[second iteration events]
1. iteration.started category=execution seq=11 iteration=2
2. queue.initialized category=execution seq=12 iteration=2 status=running pending=1 claimed=0 completed=2 blocked=0 failed=0
3. queue.item.claimed category=execution seq=13 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=claimed pending=0 claimed=1 completed=2 blocked=0 failed=0
4. target.started category=execution seq=14 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=Running
5. evidence.diff.reconcile.completed category=evidence severity=debug seq=15 iteration=2 target=beta-worker pass=1 status=completed
6. target.pass.completed category=execution seq=16 iteration=2 target=beta-worker pass=1 status=completed
7. target.completed category=execution seq=17 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 decision=Done status=Completed
8. agent.activity.changed category=agents seq=18 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 summary=Awaiting review
9. queue.item.completed category=execution seq=19 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=done contentLength=26 contentTruncated=False contentHasNewline=False pending=0 claimed=0 completed=3 blocked=0 failed=0
10. iteration.completed category=execution seq=20 iteration=2 status=passed completed=1 blocked=0 failed=0
count=10
hasOlder=False
hasNewer=False
firstSequence=11
lastSequence=20
[after first iteration events]
1. iteration.started category=execution seq=11 iteration=2
2. queue.initialized category=execution seq=12 iteration=2 status=running pending=1 claimed=0 completed=2 blocked=0 failed=0
3. queue.item.claimed category=execution seq=13 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=claimed pending=0 claimed=1 completed=2 blocked=0 failed=0
4. target.started category=execution seq=14 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=Running
5. evidence.diff.reconcile.completed category=evidence severity=debug seq=15 iteration=2 target=beta-worker pass=1 status=completed
6. target.pass.completed category=execution seq=16 iteration=2 target=beta-worker pass=1 status=completed
7. target.completed category=execution seq=17 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 decision=Done status=Completed
8. agent.activity.changed category=agents seq=18 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 summary=Awaiting review
9. queue.item.completed category=execution seq=19 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=done contentLength=26 contentTruncated=False contentHasNewline=False pending=0 claimed=0 completed=3 blocked=0 failed=0
10. iteration.completed category=execution seq=20 iteration=2 status=passed completed=1 blocked=0 failed=0
11. iteration.started category=execution seq=21 iteration=3
12. queue.initialized category=execution seq=22 iteration=3 status=running pending=1 claimed=0 completed=2 blocked=0 failed=0
13. queue.item.claimed category=execution seq=23 iteration=3 target=alpha-api item=item_alpha-api queueAttempt=1 status=claimed pending=0 claimed=1 completed=2 blocked=0 failed=0
14. target.started category=execution seq=24 iteration=3 target=alpha-api item=item_alpha-api queueAttempt=1 status=Running
15. evidence.diff.reconcile.completed category=evidence severity=debug seq=25 iteration=3 target=alpha-api pass=1 status=completed
16. target.pass.completed category=execution seq=26 iteration=3 target=alpha-api pass=1 status=completed
17. target.completed category=execution seq=27 iteration=3 target=alpha-api item=item_alpha-api queueAttempt=1 decision=Done status=Completed
18. agent.activity.changed category=agents seq=28 iteration=3 target=alpha-api item=item_alpha-api queueAttempt=1 summary=Awaiting review
19. queue.item.completed category=execution seq=29 iteration=3 target=alpha-api item=item_alpha-api queueAttempt=1 status=done contentLength=26 contentTruncated=False contentHasNewline=False pending=0 claimed=0 completed=3 blocked=0 failed=0
20. iteration.completed category=execution seq=30 iteration=3 status=passed completed=1 blocked=0 failed=0
count=20
hasOlder=True
hasNewer=False
firstSequence=11
lastSequence=30
[second iteration beta target events]
1. queue.item.claimed category=execution seq=13 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=claimed pending=0 claimed=1 completed=2 blocked=0 failed=0
2. target.started category=execution seq=14 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=Running
3. evidence.diff.reconcile.completed category=evidence severity=debug seq=15 iteration=2 target=beta-worker pass=1 status=completed
4. target.pass.completed category=execution seq=16 iteration=2 target=beta-worker pass=1 status=completed
5. target.completed category=execution seq=17 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 decision=Done status=Completed
6. agent.activity.changed category=agents seq=18 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 summary=Awaiting review
7. queue.item.completed category=execution seq=19 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=done contentLength=26 contentTruncated=False contentHasNewline=False pending=0 claimed=0 completed=3 blocked=0 failed=0
count=7
hasOlder=False
hasNewer=False
firstSequence=13
lastSequence=19
[search iteration events]
1. iteration.started category=execution seq=1 iteration=1
2. iteration.completed category=execution seq=10 iteration=1 status=passed completed=1 blocked=0 failed=0
3. iteration.started category=execution seq=11 iteration=2
4. iteration.completed category=execution seq=20 iteration=2 status=passed completed=1 blocked=0 failed=0
5. iteration.started category=execution seq=21 iteration=3
6. iteration.completed category=execution seq=30 iteration=3 status=passed completed=1 blocked=0 failed=0
count=6
hasOlder=False
hasNewer=False
firstSequence=1
lastSequence=30
```
# Transform service event stream contract
## scenario
```json
{
  "operation": "event-stream",
  "fixtureSeed": "queue-service"
}
```
## event stream
```json
{
  "queueSelector": "all",
  "runSelector": "name:alpha-api",
  "durableSelector": "name:alpha-api",
  "parallelDegree": 1,
  "workerId": "worker-a",
  "executorSessionId": "executor-session",
  "passSummary": "Executor completed an pass.",
  "decisionReason": "Execution drained cleanly."
}
```
## event submission
```json
{
  "submissionId": "sub-alpha-1",
  "summary": "Alpha migrated.",
  "changedFiles": [{ "path": "alpha.cs", "changeType": "Modified" }],
  "validation": { "passed": true, "summary": "Alpha validation passed." }
}
```
## expected
```text
QueueInitSuccess=True
[queue durable]
1. queue.initialized category=execution seq=1 iteration=1 status=running pending=3 claimed=0 completed=2 blocked=0 failed=0
2. queue.item.claimed category=execution seq=2 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 status=claimed pending=2 claimed=1 completed=2 blocked=0 failed=0
3. queue.item.completed category=execution seq=3 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 status=done contentLength=15 contentTruncated=False contentHasNewline=False pending=2 claimed=0 completed=3 blocked=0 failed=0
count=3
[queue stream]
1. queue.initialized category=execution seq=1 iteration=1 status=running pending=3 claimed=0 completed=2 blocked=0 failed=0
2. queue.item.claimed category=execution seq=2 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 status=claimed pending=2 claimed=1 completed=2 blocked=0 failed=0
3. queue.item.completed category=execution seq=3 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 status=done contentLength=15 contentTruncated=False contentHasNewline=False pending=2 claimed=0 completed=3 blocked=0 failed=0
count=3
[run durable]
1. iteration.started category=execution seq=1 iteration=1
2. queue.initialized category=execution seq=2 iteration=1 status=running pending=1 claimed=0 completed=2 blocked=0 failed=0
3. queue.item.claimed category=execution seq=3 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 status=claimed pending=0 claimed=1 completed=2 blocked=0 failed=0
4. target.started category=execution seq=4 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 status=Running
5. target.completed category=execution seq=5 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 decision=Done status=Completed
6. agent.activity.changed category=agents seq=6 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 summary=Awaiting review
7. queue.item.completed category=execution seq=7 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 status=done contentLength=26 contentTruncated=False contentHasNewline=False pending=0 claimed=0 completed=3 blocked=0 failed=0
8. iteration.completed category=execution seq=8 iteration=1 status=passed completed=1 blocked=0 failed=0
count=8
[run stream]
1. iteration.started category=execution seq=1 iteration=1
2. queue.initialized category=execution seq=2 iteration=1 status=running pending=1 claimed=0 completed=2 blocked=0 failed=0
3. queue.item.claimed category=execution seq=3 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 status=claimed pending=0 claimed=1 completed=2 blocked=0 failed=0
4. target.started category=execution seq=4 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 status=Running
5. target.completed category=execution seq=5 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 decision=Done status=Completed
6. agent.activity.changed category=agents seq=6 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 summary=Awaiting review
7. queue.item.completed category=execution seq=7 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 status=done contentLength=26 contentTruncated=False contentHasNewline=False pending=0 claimed=0 completed=3 blocked=0 failed=0
8. iteration.completed category=execution seq=8 iteration=1 status=passed completed=1 blocked=0 failed=0
count=8
[durable only]
1. queue.initialized category=execution seq=1 iteration=1 status=running pending=1 claimed=0 completed=2 blocked=0 failed=0
count=1
```
# Transform service queue DB snapshot preserves claims across stale saves
## scenario
```json
{
  "operation": "stale-save-claims",
  "fixtureSeed": "queue-service"
}
```
## stale saves
```json
{
  "parallelDegree": 1,
  "selector": "all",
  "workerA": "worker-a",
  "workerB": "worker-b",
  "alphaTargetId": "alpha-api",
  "staleTargetSummary": "Stale target save after alpha claim."
}
```
## alpha stale submission
```json
{
  "submissionId": "sub-alpha-after-stale-target",
  "summary": "Alpha completed after stale target save.",
  "changedFiles": [{ "path": "alpha.cs", "changeType": "Modified" }],
  "validation": { "passed": true, "summary": "Alpha validation passed." }
}
```
## beta stale submission
```json
{
  "submissionId": "sub-beta-after-stale-root",
  "summary": "Beta completed after stale root save.",
  "changedFiles": [{ "path": "beta.cs", "changeType": "Modified" }],
  "validation": { "passed": true, "summary": "Beta validation passed." }
}
```
## expected
```text
# DB snapshot claim preservation
# Init
Ok=True, Operation=init, State=running, Version=1, Parallelism=1, Active=0, Available=1, Pending=3, Claimed=0, Done=2, Failed=0, Blocked=0, ClaimHealth=Active:0,Stale:0,Persisted:0
# Claim alpha
Ok=True, Operation=claim, State=running, Version=2, Parallelism=1, Active=1, Available=0, Pending=2, Claimed=1, Done=2, Failed=0, Blocked=0, ClaimHealth=Active:1,Stale:0,Persisted:1
  Claim: Target=alpha-api, ItemId=item_alpha-api, HasToken=True, Attempt=1
# Status after stale target save
Ok=True, Operation=status, State=running, Version=2, Parallelism=1, Active=1, Available=0, Pending=2, Claimed=1, Done=2, Failed=0, Blocked=0, ClaimHealth=Active:1,Stale:0,Persisted:1
# Complete alpha after stale target save
Ok=True, Operation=complete, State=running, Version=3, Parallelism=1, Active=0, Available=1, Pending=2, Claimed=0, Done=3, Failed=0, Blocked=0, ClaimHealth=Active:0,Stale:0,Persisted:0
  Target=alpha-api, ItemId=item_alpha-api, Submission=sub-alpha-after-stale-target
  Changed: alpha.cs
# Claim beta
Ok=True, Operation=claim, State=running, Version=4, Parallelism=1, Active=1, Available=0, Pending=1, Claimed=1, Done=3, Failed=0, Blocked=0, ClaimHealth=Active:1,Stale:0,Persisted:1
  Claim: Target=beta-worker, ItemId=item_beta-worker, HasToken=True, Attempt=1
# Status after stale root save
Ok=True, Operation=status, State=running, Version=4, Parallelism=1, Active=1, Available=0, Pending=1, Claimed=1, Done=3, Failed=0, Blocked=0, ClaimHealth=Active:1,Stale:0,Persisted:1
# Complete beta after stale root save
Ok=True, Operation=complete, State=running, Version=5, Parallelism=1, Active=0, Available=1, Pending=1, Claimed=0, Done=4, Failed=0, Blocked=0, ClaimHealth=Active:0,Stale:0,Persisted:0
  Target=beta-worker, ItemId=item_beta-worker, Submission=sub-beta-after-stale-root
  Changed: beta.cs
FinalQueue=State:running, Version:5, Done:4, Claimed:0, Pending:1
FinalTargets=Completed:2, Queued:1, Total:3
```
# Transform service run continues after failed target
## scenario
```json
{
  "operation": "run-continues-after-failure",
  "fixtureSeed": "queue-service"
}
```
## run failure
```json
{
  "waitingTarget": "alpha-api",
  "failingTarget": "beta-worker",
  "refillTarget": "gamma-api",
  "timeoutSeconds": 3,
  "waitingSummary": "Alpha finished after gamma started.",
  "failure": "Intentional beta failure.",
  "refillSummary": "Gamma finished after beta failed.",
  "parallelDegree": 2,
  "selector": "all"
}
```
## expected
```text
AlphaObservedGamma=True
# Run
Ok=False, DryRun=False, Selector=all, Pattern=all, Iteration=1, AcceptedCriteria=True, Diagnostics=0, Selected=3, Accepted=3, Skipped=0, Parallelism=2, Guidance=False, ReviewFeedback=0
  alpha-api: WouldRun=True, Accepted=True, Started=True, Previous=Planned, Decision=none, Reason=Execution drained cleanly.
  beta-worker: WouldRun=True, Accepted=True, Started=True, Previous=Planned, Decision=none, Reason=Intentional beta failure.
  gamma-api: WouldRun=True, Accepted=True, Started=True, Previous=Planned, Decision=none, Reason=Execution drained cleanly.
  Next: compose transform review queue-contract --json
  Next: compose transform inspect queue-contract --json
  Next: compose transform inspect queue-contract --target-groups --json
  Next: compose transform inspect queue-contract --section all --json
# Queue
Ok=True, Operation=summary, State=failed, Version=7, Parallelism=2, Active=0, Available=0, Pending=0, Claimed=0, Done=4, Failed=1, Blocked=0
```
# Transform service run recovers expired queue lease
## scenario
```json
{
  "operation": "run-recovers-lease",
  "fixtureSeed": "queue-service"
}
```
## lease recovery
```json
{
  "parallelDegree": 1,
  "selector": "all",
  "workerId": "worker-dead",
  "staleIterationId": 41,
  "leaseExpiresAt": "2025-01-01T00:05:00Z",
  "lastHeartbeatAt": "2025-01-01T00:00:00Z",
  "targetId": "alpha-api",
  "staleWriteObservedAt": "2025-01-01T00:10:00Z",
  "staleWriteSummary": "Expired worker returned after the recovery run.",
  "eventLimit": 1000
}
```
## expected
```text
# Init
Ok=True, Operation=init, State=running, Version=1, Parallelism=1, Active=0, Available=1, Pending=3, Claimed=0, Done=2, Failed=0, Blocked=0, ClaimHealth=Active:0,Stale:0,Persisted:0
# Claim alpha
Ok=True, Operation=claim, State=running, Version=2, Parallelism=1, Active=1, Available=0, Pending=2, Claimed=1, Done=2, Failed=0, Blocked=0, ClaimHealth=Active:1,Stale:0,Persisted:1
  Claim: Target=alpha-api, ItemId=item_alpha-api, HasToken=True, Attempt=1
# Fresh status
Ok=True, Operation=fresh status, State=running, Version=2, Parallelism=1, Active=1, Available=0, Pending=2, Claimed=1, Done=2, Failed=0, Blocked=0, ClaimHealth=Active:1,Stale:0,Persisted:1
BeforeExpiryWaits=True
ExtendedLeaseRescheduled=True
# Expired read-only status
Ok=True, Operation=expired status, State=running, Version=2, Parallelism=1, Active=0, Available=1, Pending=2, Claimed=1, Done=2, Failed=0, Blocked=0, ClaimHealth=Active:0,Stale:1,Persisted:1
  Diagnostic: warning:stale-claims
DurableRecoveryAwaitedPublication=True
UnpublishedRecoveryBlocksNextIteration=True
RecoveryLeaseProvenanceRetained=True
RecoveryPublicationIdempotent=True
# Run after recovery
Ok=True, DryRun=False, Selector=all, Pattern=all, Iteration=2, AcceptedCriteria=True, Diagnostics=0, Selected=3, Accepted=3, Skipped=0, Parallelism=1, Guidance=False, ReviewFeedback=0
  alpha-api: WouldRun=True, Accepted=True, Started=True, Previous=Failed, Decision=Failed, Reason=Execution drained cleanly.
  beta-worker: WouldRun=True, Accepted=True, Started=True, Previous=Failed, Decision=Failed, Reason=Execution drained cleanly.
  gamma-api: WouldRun=True, Accepted=True, Started=True, Previous=Failed, Decision=Failed, Reason=Execution drained cleanly.
  Next: compose transform review queue-contract --json
  Next: compose transform inspect queue-contract --json
  Next: compose transform inspect queue-contract --target-groups --json
  Next: compose transform inspect queue-contract --section all --json
ExpiredWorkerWriteRejected=True
ExpiredWorkerClassificationRejected=True
ExpiredWorkerSemanticRequestRejected=True
PendingQueueWaits=True
PendingQueueFaultsAfterInactivity=True
MissingLeaseFaultsAfterInactivity=True
# Final status
Ok=True, Operation=final status, State=completed, Version=10, Parallelism=1, Active=0, Available=0, Pending=0, Claimed=0, Done=5, Failed=0, Blocked=0, ClaimHealth=Active:0,Stale:0,Persisted:0
[lease recovery events]
1. queue.initialized category=execution seq=1 iteration=1 status=running pending=3 claimed=0 completed=2 blocked=0 failed=0
2. queue.item.claimed category=execution seq=2 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 status=claimed pending=2 claimed=1 completed=2 blocked=0 failed=0
3. queue.item.lease.expired category=execution severity=warning seq=3 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 status=expired
4. queue.item.failed category=execution severity=error seq=4 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 status=failed pending=0 claimed=0 completed=2 blocked=0 failed=3
5. target.failed category=execution severity=error seq=5 iteration=1 target=alpha-api item=item_alpha-api queueAttempt=1 decision=Failed status=Failed
6. queue.item.failed category=execution severity=error seq=6 iteration=1 target=beta-worker item=item_beta-worker queueAttempt=0 status=failed pending=0 claimed=0 completed=2 blocked=0 failed=3
7. target.failed category=execution severity=error seq=7 iteration=1 target=beta-worker item=item_beta-worker queueAttempt=0 decision=Failed status=Failed
8. queue.item.failed category=execution severity=error seq=8 iteration=1 target=gamma-api item=item_gamma-api queueAttempt=0 status=failed pending=0 claimed=0 completed=2 blocked=0 failed=3
9. target.failed category=execution severity=error seq=9 iteration=1 target=gamma-api item=item_gamma-api queueAttempt=0 decision=Failed status=Failed
10. iteration.failed category=execution severity=error seq=10 iteration=1 status=failed completed=2 blocked=0 failed=3
11. iteration.started category=execution seq=11 iteration=2
12. queue.initialized category=execution seq=12 iteration=2 status=running pending=3 claimed=0 completed=2 blocked=0 failed=0
13. queue.item.claimed category=execution seq=13 iteration=2 target=alpha-api item=item_alpha-api queueAttempt=1 status=claimed pending=2 claimed=1 completed=2 blocked=0 failed=0
14. target.started category=execution seq=14 iteration=2 target=alpha-api item=item_alpha-api queueAttempt=1 status=Running
15. target.pass.completed category=execution seq=15 iteration=2 target=alpha-api pass=1 status=completed
16. target.completed category=execution seq=16 iteration=2 target=alpha-api item=item_alpha-api queueAttempt=1 decision=Done status=Completed
17. agent.activity.changed category=agents seq=17 iteration=2 target=alpha-api item=item_alpha-api queueAttempt=1 summary=Awaiting review
18. queue.item.completed category=execution seq=18 iteration=2 target=alpha-api item=item_alpha-api queueAttempt=1 status=done contentLength=26 contentTruncated=False contentHasNewline=False pending=2 claimed=0 completed=3 blocked=0 failed=0
19. queue.item.claimed category=execution seq=19 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=claimed pending=1 claimed=1 completed=3 blocked=0 failed=0
20. target.started category=execution seq=20 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=Running
21. target.pass.completed category=execution seq=21 iteration=2 target=beta-worker pass=1 status=completed
22. target.completed category=execution seq=22 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 decision=Done status=Completed
23. agent.activity.changed category=agents seq=23 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 summary=Awaiting review
24. queue.item.completed category=execution seq=24 iteration=2 target=beta-worker item=item_beta-worker queueAttempt=1 status=done contentLength=26 contentTruncated=False contentHasNewline=False pending=1 claimed=0 completed=4 blocked=0 failed=0
25. queue.item.claimed category=execution seq=25 iteration=2 target=gamma-api item=item_gamma-api queueAttempt=1 status=claimed pending=0 claimed=1 completed=4 blocked=0 failed=0
26. target.started category=execution seq=26 iteration=2 target=gamma-api item=item_gamma-api queueAttempt=1 status=Running
27. target.pass.completed category=execution seq=27 iteration=2 target=gamma-api pass=1 status=completed
28. target.completed category=execution seq=28 iteration=2 target=gamma-api item=item_gamma-api queueAttempt=1 decision=Done status=Completed
29. agent.activity.changed category=agents seq=29 iteration=2 target=gamma-api item=item_gamma-api queueAttempt=1 summary=Awaiting review
30. queue.item.completed category=execution seq=30 iteration=2 target=gamma-api item=item_gamma-api queueAttempt=1 status=done contentLength=26 contentTruncated=False contentHasNewline=False pending=0 claimed=0 completed=5 blocked=0 failed=0
31. iteration.completed category=execution seq=31 iteration=2 status=passed completed=3 blocked=0 failed=0
count=31
hasOlder=False
hasNewer=False
firstSequence=1
lastSequence=31
```
# Transform service run rejects active queue
## scenario
```json
{
  "operation": "run-rejects-active",
  "fixtureSeed": "queue-service"
}
```
## active run
```json
{
  "parallelDegree": 1,
  "initialSelector": "name:alpha-api",
  "runSelector": "name:beta-worker"
}
```
## expected
```text
Initialized=True
InitialIterationId=1
# Rejected run
Ok=False, DryRun=False, Selector=name:beta-worker, Pattern=all, Iteration=none, AcceptedCriteria=True, Diagnostics=1, Selected=1, Accepted=0, Skipped=1, Parallelism=0, Guidance=False, ReviewFeedback=0
  Diagnostic error: queue-active-iteration
  beta-worker: WouldRun=True, Accepted=False, Started=False, Previous=Planned, Decision=none, Reason=Queue is `running` and cannot be replaced by a follow-up iteration.
  Next: compose transform review queue-contract --json
  Next: compose transform inspect queue-contract --json
  Next: compose transform inspect queue-contract --target-groups --json
  Next: compose transform inspect queue-contract --section all --json
ExecutorCalls=0
IterationIdPreserved=True
# Final queue
Ok=True, Operation=final status, State=running, Version=1, Parallelism=1, Active=0, Available=1, Pending=1, Claimed=0, Done=2, Failed=0, Blocked=0, ClaimHealth=Active:0,Stale:0,Persisted:0
```
