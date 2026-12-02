# Structured validation shell exits
## scenario
```json
{
  "operation": "structured-exit-capture",
  "fixtureSeed": "engine-workspace"
}
```
## validation contract
```json
[
  { "id": "alpha-pass", "description": "Structured zero exit.", "command": "dotnet build" },
  { "id": "beta-nonzero", "description": "Structured nonzero exit.", "command": "dotnet test --no-restore" },
  { "id": "gamma-legacy-text", "description": "Model-facing exit prose is not authoritative.", "command": "npm run lint" },
  { "id": "delta-conflict", "description": "Conflicting structured exits fail closed.", "command": "npm run check" },
  { "id": "epsilon-tool-failure", "description": "Tool-level failure vetoes a zero process exit.", "command": "cargo check" },
  { "id": "zeta-terminal", "description": "Deprecated structured terminal content remains compatible.", "command": "make test" }
]
```
## hook script
```json
{
  "pass": 4,
  "calls": [
    { "toolName": "bash", "command": "dotnet build", "output": "Build succeeded.", "exitCode": 0 },
    { "toolName": "bash", "command": "dotnet test --no-restore", "output": "Tests failed.", "exitCode": 100 },
    { "toolName": "powershell", "command": "npm run lint", "output": "Legacy prose only.\n<exited with exit code 0>" },
    { "toolName": "bash", "command": "npm run check", "output": "Conflicting terminal records.", "exitCodes": [0, 1] },
    { "toolName": "bash", "command": "cargo check", "output": "Tool invocation failed.", "exitCode": 0, "resultType": "failure" },
    { "toolName": "powershell", "command": "make test", "output": "Legacy structured terminal result.", "exitCode": 7, "contentType": "terminal" }
  ]
}
```
## expected
```text
alpha-pass: Status=passed, Passed=True, Exit=0, Match=exact
beta-nonzero: Status=failed, Passed=False, Exit=100, Match=exact
delta-conflict: Status=unknown, Passed=False, Exit=none, Match=exact
epsilon-tool-failure: Status=failed, Passed=False, Exit=0, Match=exact
gamma-legacy-text: Status=unknown, Passed=False, Exit=none, Match=exact
zeta-terminal: Status=failed, Passed=False, Exit=7, Match=exact
```
# Tool audit hooks persist edit snapshot skip events
## scenario
```json
{
  "operation": "snapshot-skip",
  "fixtureSeed": "engine-workspace"
}
```
## file generator
```json
{ "iterationId": 44, "pass": 9, "fillCharacter": "a", "sizeBytes": 8388609 }
```
## expected
```text
SnapshotSkipEvents=1
evidence.diff.snapshot.skipped: Status=skipped, Severity=debug, Pass=9, Reason=too-large, Summary=Skipped edit snapshot for file1.cs
  Attributes=toolName=edit, operation=modified, path=file1.cs, absolutePath=file1.cs, reason=too-large, sizeBytes=8388609, limitBytes=8388608
```
# Tool audit hooks persist edit tool audit events
## scenario
```json
{
  "operation": "edit-audit",
  "fixtureSeed": "engine-workspace"
}
```
## hook script
```json
{
  "iterationId": 43,
  "pass": 8,
  "sessionId": "root-session",
  "successResult": "Success",
  "failureResult": "patch failed"
}
```
## patch edit
```diff
*** Begin Patch
*** Update File: <file1>
@@
-public class A { public void OldMethod() { } }
+public class A { public void NewMethod() { } }
*** Add File: created.cs
+public class Created { }
*** End Patch
```
## patch empty
```diff
*** Begin Patch
*** End Patch
```
## patch failed
```diff
*** Begin Patch
*** Delete File: stale.cs
*** End Patch
```
## expected
```text
ToolEvents=5
LiveDiffBatches=<workspace>/created.cs,<workspace>/file1.cs|<workspace>/file1.cs
agent.tool.edit.file: Category=agents, Status=completed, Severity=debug, Pass=8, Reason=modified, Summary=Tool `apply_patch` modified file1.cs
  Attributes=toolName=apply_patch, toolFamily=edit, parserSource=apply-patch-header, confidence=explicit-tool, ordinal=1, operation=modified, originalPath=file1.cs, path=file1.cs, absolutePath=file1.cs, isInTargetScope=True
agent.tool.edit.file: Category=agents, Status=completed, Severity=debug, Pass=8, Reason=created, Summary=Tool `apply_patch` created created.cs
  Attributes=toolName=apply_patch, toolFamily=edit, parserSource=apply-patch-header, confidence=explicit-tool, ordinal=2, operation=created, originalPath=created.cs, path=created.cs, absolutePath=created.cs, isInTargetScope=True
agent.tool.edit.file: Category=agents, Status=completed, Severity=debug, Pass=8, Reason=modified, Summary=Tool `edit` modified file1.cs
  Attributes=toolName=edit, toolFamily=edit, parserSource=tool-args, confidence=explicit-tool, ordinal=1, operation=modified, originalPath=file1.cs, path=file1.cs, absolutePath=file1.cs, isInTargetScope=True
agent.tool.edit.parse.issue: Category=agents, Status=unparsed, Severity=warning, Pass=8, Reason=no-write-targets, Summary=Tool `apply_patch` completed but no write targets were parsed
  Attributes=toolName=apply_patch, toolFamily=edit, parserSource=apply-patch-header
agent.tool.edit.file: Category=agents, Status=failed, Severity=error, Pass=8, Reason=deleted, Summary=Tool `apply_patch` deleted stale.cs
  Attributes=toolName=apply_patch, toolFamily=edit, parserSource=apply-patch-header, confidence=explicit-tool, ordinal=1, operation=deleted, originalPath=stale.cs, path=stale.cs, absolutePath=stale.cs, isInTargetScope=True
```
# Transform prompt sent event persists artifacts
## scenario
```json
{
  "operation": "prompt-artifacts",
  "fixtureSeed": "engine-workspace"
}
```
## event script
```json
{
  "targetPromptKind": "target",
  "decisionPromptKind": "decision",
  "targetSessionId": "transform_agent_test",
  "decisionSessionId": "transform_decision_test",
  "model": "test-model",
  "reasoningEffort": "medium",
  "queueItemId": "queue-item-test",
  "queueAttempt": 3,
  "targetPass": 7,
  "decisionPass": 8,
  "contextArtifacts": [
    { "label": "Review feedback", "content": "Fix the selected review scope." },
    { "label": "Issue findings", "content": "Issue finding context." }
  ],
  "subagentKind": "agent.tool.subagent.started",
  "subagentStatus": "started",
  "subagentSummary": "Subagent launch started.",
  "taskPrompt": "Fix the assigned handler.",
  "skillKind": "agent.skill.invoked",
  "skillStatus": "invoked",
  "skillSummary": "Skill invoked."
}
```
## prompt system
```text
System prompt
Stable instructions
```
## prompt target
```text
User prompt
Pass objective
```
## prompt decision
```text
Decision prompt
Execution decision
```
## expected
```text
PromptEvents=2
PromptSessions=transform_agent_test,transform_decision_test
ContentEventSessions=transform_agent_test
SystemPromptArtifactDedupe=True
CrossRoleArtifactDedupe=True
TaskPromptArtifactExists=True
PromptContextArtifacts=Review feedback,Issue findings
PromptContextArtifactsExist=True
PromptContextArtifactMetadata=True
DashboardArtifactAbsolute=True
DashboardArtifactText=Path:prompts/4b8aa95cb845cb1569f741e604179a9fa6c87174fdc0480bf4fb3cf4dd820048.md,Content:User prompt\nPass objective
DashboardArtifactTraversal=rejected
agent.prompt.sent: Category=agents, Status=sent, Severity=info, Target=default, Queue=queue-item-test, Attempt=3, Pass=7, Kind=target
  PromptPath=prompts/4b8aa95cb845cb1569f741e604179a9fa6c87174fdc0480bf4fb3cf4dd820048.md, PromptHashLen=64, PromptChars=26, PromptLines=2, PromptFileExists=True
  SystemPath=prompts/4231f3dbbbaf1c27172b7f5e43c80ce6f458dfc477b9ff137043543a95890ccd.md, SystemHashLen=64, SystemChars=33, SystemLines=2, SystemFileExists=True
agent.prompt.sent: Category=agents, Status=sent, Severity=info, Target=default, Queue=null, Attempt=null, Pass=8, Kind=decision
  PromptPath=prompts/54d4968b7465ce49dfdec122f65a1ecb754c82c66d8a8910eeb42f17d1f8e71c.md, PromptHashLen=64, PromptChars=34, PromptLines=2, PromptFileExists=True
  SystemPath=prompts/4231f3dbbbaf1c27172b7f5e43c80ce6f458dfc477b9ff137043543a95890ccd.md, SystemHashLen=64, SystemChars=33, SystemLines=2, SystemFileExists=True
ArtifactContent=User prompt\nPass objective
ArtifactContent=Decision prompt\nExecution decision
```
# Transform validation aggregate hook recovery
## scenario
```json
{
  "operation": "aggregate-recovery",
  "fixtureSeed": "engine-workspace"
}
```
## validation contract
```json
[
  { "id": "build", "description": "Builds the workspace during validation hook tracking.", "command": "dotnet build" },
  { "id": "test-suite", "description": "Runs the test suite during validation hook tracking.", "command": "dotnet test --no-restore" }
]
```
## hook script
```json
{
  "goal": "Replace OldMethod with NewMethod.",
  "ambiguousTargetId": "ambiguous",
  "recoveredPass": 1,
  "ambiguousPass": 2,
  "recoveredExitCode": 0,
  "ambiguousExitCode": 0
}
```
## script aggregate
```bash
cd . && set +e
printf "[build]\n" && dotnet build
build_exit=$?
printf "[test-suite]\n" && dotnet test --no-restore
test_suite_exit=$?
exit 0
```
## response recovered
```text
[build]
Build succeeded.
build_exit:0
[test-suite]
Test failed.
test_suite_exit:1
```
## response ambiguous
```text
[build]
Build succeeded.
[test-suite]
Test succeeded.
```
## expected
```text
# Recovered
SourceRevision=0
ProjectionCount=2
  Projection build: SourceRevision=0, Pass=1, Status=passed, Passed=True, Exit=0, Match=aggregate, Command=cd . && set +e printf "[build]\n" && dotnet build build_exit=$? printf "[test-suite]\n" && dotnet test --no-restore test_suite_exit=$? exit 0
  Projection test-suite: SourceRevision=0, Pass=1, Status=failed, Passed=False, Exit=1, Match=aggregate, Command=cd . && set +e printf "[build]\n" && dotnet build build_exit=$? printf "[test-suite]\n" && dotnet test --no-restore test_suite_exit=$? exit 0
  Raw build: Status=passed, Exit=0, Match=aggregate, Source=hook, Pass=1, SourceRevision=0, Command=cd . && set +e printf "[build]\n" && dotnet build build_exit=$? printf "[test-suite]\n" && dotnet test --no-restore test_suite_exit=$? exit 0
  Raw test-suite: Status=failed, Exit=1, Match=aggregate, Source=hook, Pass=1, SourceRevision=0, Command=cd . && set +e printf "[build]\n" && dotnet build build_exit=$? printf "[test-suite]\n" && dotnet test --no-restore test_suite_exit=$? exit 0
# Ambiguous
SourceRevision=0
ProjectionCount=2
  Projection build: SourceRevision=0, Pass=2, Status=unknown, Passed=False, Exit=none, Match=aggregate, Command=cd . && set +e printf "[build]\n" && dotnet build build_exit=$? printf "[test-suite]\n" && dotnet test --no-restore test_suite_exit=$? exit 0
  Projection test-suite: SourceRevision=0, Pass=2, Status=unknown, Passed=False, Exit=none, Match=aggregate, Command=cd . && set +e printf "[build]\n" && dotnet build build_exit=$? printf "[test-suite]\n" && dotnet test --no-restore test_suite_exit=$? exit 0
  Raw build: Status=unknown, Exit=null, Match=aggregate, Source=hook, Pass=2, SourceRevision=0, Command=cd . && set +e printf "[build]\n" && dotnet build build_exit=$? printf "[test-suite]\n" && dotnet test --no-restore test_suite_exit=$? exit 0
  Raw test-suite: Status=unknown, Exit=null, Match=aggregate, Source=hook, Pass=2, SourceRevision=0, Command=cd . && set +e printf "[build]\n" && dotnet build build_exit=$? printf "[test-suite]\n" && dotnet test --no-restore test_suite_exit=$? exit 0
```
# Transform validation hook capture
## scenario
```json
{
  "operation": "validation-capture",
  "fixtureSeed": "queue-service"
}
```
## hook script
```json
{
  "pass": 1,
  "calls": [
    { "toolName": "bash", "command": "dotnet build", "output": "Build succeeded.", "exitCode": 0 },
    { "toolName": "bash", "command": "cd . && dotnet build", "output": "Equivalent build succeeded.", "exitCode": 0 },
    { "toolName": "bash", "command": "npm test", "output": "Ignored non-contract validation-like command.", "exitCode": 1 },
    { "toolName": "bash", "command": "dotnet build || true", "output": "Masked.", "exitCode": 0 }
  ],
  "spill": {
    "toolName": "bash",
    "command": "dotnet build",
    "exitCode": 1,
    "fileName": "copilot-tool-output-1730000000000-spilla.txt",
    "appendNewline": true
  }
}
```
## response spill
```text
FULL BUILD LOG TAIL: error CS0103: name does not exist
```
## expected
```text
ValidationRows=1
dotnet build: Status=failed, Passed=False, Exit=1, Match=exact, HasSource=True, HasOutput=False, HasOutputPath=True, SpillFileExists=True
Events=
```
# Validation shell commands do not arm write activity
## scenario
```json
{
  "operation": "shell-read-activity",
  "fixtureSeed": "engine-workspace"
}
```
## validation contract
```json
[
  { "id": "build", "description": "Builds the workspace.", "command": "dotnet build" },
  { "id": "test-suite", "description": "Runs tests.", "command": "dotnet test --no-restore" }
]
```
## hook script
```json
{
  "pass": 3,
  "exactToolName": "bash",
  "exactCommand": "dotnet build",
  "exactPermission": {
    "requestedKind": "agent.permission.requested", "requestedStatus": "requested",
    "completedKind": "agent.permission.completed", "completedStatus": "approved",
    "requestId": "exact-validation"
  },
  "equivalentToolName": "powershell",
  "equivalentCommand": "cd . && dotnet test --no-restore",
  "equivalentPermission": {
    "requestedKind": "agent.permission.requested", "requestedStatus": "requested",
    "completedKind": "agent.permission.completed", "completedStatus": "approved",
    "requestId": "equivalent-validation"
  },
  "aggregateToolName": "powershell",
  "writeToolName": "bash",
  "writeCommands": ["npm test", "dotnet build || true"]
}
```
## script aggregate
```powershell
Write-Host '[build]'; dotnet build; Write-Host '[test-suite]'; dotnet test --no-restore
```
## expected
```text
ValidationOnlySawWrite=False
ValidationOnlyBaselineTriggers=0
FinalSawWrite=True
BaselineTriggers=2:unknown-write-capable-shell|unknown-write-capable-shell
```
