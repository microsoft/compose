# Built-in evidence details preserve captures with and without a contract
## scenario
```json
{
  "operation": "contract-optional-details",
  "fixtureSeed": "engine-workspace",
  "patternId": "compose:whitespace-only-change",
  "emptySearch": "no-matching-evidence-file"
}
```
## contract modes
```json
[false, true]
```
## capture
```json
{
  "captureId": "whitespace-capture",
  "executionRevision": 1,
  "source": "existing-changes",
  "status": "captured",
  "changedFileCount": 1,
  "capturedAt": "2026-05-01T12:00:00Z",
  "changes": [
    {
      "ordinal": 1,
      "path": "whitespace.cs",
      "changeType": "Modified",
      "evidenceStatus": "captured",
      "addedLineCount": 1,
      "deletedLineCount": 1
    }
  ]
}
```
## source whitespace.cs
```csharp
class Example { void Run() { Work(); } }
```
## diff whitespace.cs
```diff
diff --git a/whitespace.cs b/whitespace.cs
--- a/whitespace.cs
+++ b/whitespace.cs
@@ -1 +1 @@
-class Example { void Run() { Work( ); } }
+class Example { void Run() { Work(); } }
```
## validation observation
```json
{
  "observationId": "observed-build",
  "validationId": "build",
  "name": "build",
  "actualCommand": "dotnet build",
  "normalizedCommand": "dotnet build",
  "status": "passed",
  "exitCode": 0,
  "sourceRevision": 1,
  "completedAt": "2026-05-01T12:01:00Z"
}
```
## expected
```text
Contract=False
Catalog: Instances=1; Files=1; Locations=1
File page: Files=1; Locations=1
Details: Targets=1; Files=1; Locations=1; Diffs=1
No matches: Files=0
Observed validation: Targets=1; Status=passed
Contract=True
Catalog: Instances=1; Files=1; Locations=1
File page: Files=1; Locations=1
Details: Targets=1; Files=1; Locations=1; Diffs=1
No matches: Files=0
Observed validation: Targets=1; Status=passed
```
# Current changed-file projection remains pass-owned
## scenario
```json
{ "operation": "current-projection-ownership" }
```
## validation contract
```json
{
  "id": "build",
  "description": "Builds the projection ownership fixture.",
  "command": "dotnet build"
}
```
## file evidence captures
```json
[
  {
    "role": "pass-one-current",
    "captureId": "current-1",
    "iterationId": 1,
    "pass": 1,
    "source": "workspace-diff",
    "status": "captured",
    "changedFileCount": 1,
    "baselineChangeCount": 0,
    "finalChangeCount": 1,
    "preexistingUnchangedCount": 0,
    "capturedAt": "2026-08-18T12:01:00Z",
    "changes": [
      { "ordinal": 0, "path": "file1.cs", "changeType": "Modified", "addedLineCount": 1, "deletedLineCount": 1, "evidenceStatus": "workspace-diff-delta", "reasonCode": "scenario" }
    ]
  },
  {
    "role": "pass-two-delta",
    "captureId": "delta-2",
    "iterationId": 1,
    "pass": 2,
    "source": "workspace-diff",
    "status": "captured",
    "changedFileCount": 0,
    "baselineChangeCount": 1,
    "finalChangeCount": 1,
    "preexistingUnchangedCount": 1,
    "capturedAt": "2026-08-18T12:02:00Z",
    "changes": []
  },
  {
    "role": "pass-two-current",
    "captureId": "current-2",
    "iterationId": 1,
    "pass": 2,
    "source": "workspace-diff",
    "status": "captured",
    "changedFileCount": 1,
    "baselineChangeCount": 0,
    "finalChangeCount": 1,
    "preexistingUnchangedCount": 0,
    "capturedAt": "2026-08-18T12:02:00Z",
    "changes": [
      { "ordinal": 0, "path": "file1.cs", "changeType": "Modified", "addedLineCount": 1, "deletedLineCount": 1, "evidenceStatus": "workspace-diff-delta", "reasonCode": "scenario" }
    ]
  },
  {
    "role": "revert-current",
    "captureId": "current-3",
    "iterationId": 1,
    "pass": 3,
    "source": "workspace-diff",
    "status": "captured",
    "changedFileCount": 0,
    "baselineChangeCount": 0,
    "finalChangeCount": 0,
    "preexistingUnchangedCount": 0,
    "capturedAt": "2026-08-18T12:03:00Z",
    "changes": []
  }
]
```
## diff file1.cs
```diff
diff --git a/file1.cs b/file1.cs
```
## pass one
```json
{
  "observedAt": "2026-08-18T12:01:00Z",
  "hadChanges": true,
  "passSummary": "Pass one changed file1.cs."
}
```
## pass two
```json
{
  "observedAt": "2026-08-18T12:02:00Z",
  "hadChanges": false,
  "passSummary": "Pass two made no additional source changes."
}
```
## validation observation
```json
{
  "pass": 2,
  "sourceRevision": 1,
  "validationId": "build",
  "name": "build",
  "contractCommand": "dotnet build",
  "actualCommand": "dotnet build",
  "normalizedCommand": "dotnet build",
  "matchMethod": "exact",
  "status": "passed",
  "startedAt": "2026-08-18T12:02:10Z",
  "completedAt": "2026-08-18T12:02:11Z",
  "output": "Build succeeded.",
  "captureSource": "scenario"
}
```
## resume decision
```json
{
  "decision": 0,
  "reason": "Continue after reviewing the unchanged current diff."
}
```
## revert pass
```json
{
  "observedAt": "2026-08-18T12:03:00Z",
  "hadChanges": true,
  "passSummary": "Pass three reverted file1.cs."
}
```
## fallback pass
```json
{
  "observedAt": "2026-08-18T12:04:00Z",
  "hadChanges": true,
  "passSummary": "External executor reported fallback.cs."
}
```
## done decision
```json
{
  "decision": 3,
  "reason": "External executor completed."
}
```
## expected
```text
Pass1: Snapshot=1, Current=1, History=1, Paths=file1.cs
Pass2: Snapshot=1, Current=1, History=1, Paths=file1.cs
Validation: Snapshot=1, Current=1, History=1, Paths=file1.cs
Decision: Snapshot=1, Current=1, History=1, Paths=file1.cs
Revert: Snapshot=0, Current=0, History=0, Paths=
Fallback: Snapshot=1, Current=1, History=1, Paths=fallback.cs
FallbackDecision: Snapshot=1, Current=1, History=1, Paths=fallback.cs
```
# Transform execution captures opaque shell write
## scenario
```json
{
  "operation": "opaque-write",
  "command": "python -c \"open('file1.cs','w').write('new')\"",
  "branch": "feature/write-permission",
  "queueItemId": "queue-write-permission"
}
```
## execution coordinates
```json
{
  "iterationId": 53,
  "pass": 8,
  "queueAttempt": 1
}
```
## source final
```csharp
public class A { public void NewMethod() { } }
```
## expected
```text
HadChanges=True
ChangedFiles=1
SessionDiffCalls=0
WorkspaceDiffEvents:
  5: evidence.workspace.diff.completed Phase=final Backend=git-scoped-names-first ActualMode=git-head Reason= Changes=1 Evidence=0
    Concrete=1 Policy=0 PathSpecs=1 SkippedBroad=0
# Snapshot
ExecutionRevision=2
CompletedPassCount=1
SnapshotChangedFiles=1
  file1.cs: Type=Modified, Old=null, Capture=capture-1
# Captures
  capture-2: Iteration=null, Pass=8, Revision=2, Source=workspace-diff, Status=captured, Files=1, Baseline=0, Final=1, PreexistingUnchanged=0, Error=none, HasEvent=True
# Current diff rows
  Path=file1.cs, Old=null, Type=Modified, DiffHash=True, Lines=+1/-1, Capture=capture-1, Source=workspace-diff, Status=working
# Evidence changes
  capture-2[0]: Path=file1.cs, Old=null, Type=Modified, DiffHash=True, Hunks=True, Lines=+1/-1, FileHash=True, Size=47, Lang=cs, Ext=.cs, EvidenceStatus=workspace-diff-delta, Reason=workspace-diff-new-or-changed, Resolution=Raw=file1.cs, OldRaw=null, Root=workspaceDiff.pathRoot:., Reason=in-target-scope, OldRoot=null:null, OldReason=null
# Projection rows
  [0]: Path=file1.cs, Old=null, Type=Modified, Capture=capture-1
# Events
  debug:completed:Changed-file evidence reconciled:Reconciled 1 new changed file(s) this pass; current diff 1; preexisting unchanged 0; workspace diff 1; hook 0; synthesized 0; skipped 0.
```
# Transform execution hook synthesized file evidence capture
## scenario
```json
{
  "operation": "hook-synthesized",
  "synthesizedBranch": "feature/hook-synthesized",
  "synthesizedSession": "hook-synthesized-session",
  "synthesizedObservedAt": "2026-06-01T14:00:00Z",
  "revertedBranch": "feature/hook-reverted",
  "revertedSession": "hook-reverted-session",
  "revertedObservedAt": "2026-06-01T14:05:00Z"
}
```
## source baseline
```csharp
public class A {
    public void Stable0() { }
    public void OldMethod() { }
    public void Stable1() { }
    public void Stable2() { }
    public void Stable3() { }
    public void Stable4() { }
    public void Stable5() { }
    public void Stable6() { }
    public void Stable7() { }
    public void Stable8() { }
}
```
## source final
```csharp
public class A {
    public void Stable0() { }
    public void NewMethod() { }
    public void Stable1() { }
    public void Stable2() { }
    public void Stable3() { }
    public void Stable4() { }
    public void Stable5() { }
    public void Stable6() { }
    public void Stable7() { }
    public void AddedMethod() { }
    public void Stable8() { }
}
```
## synthesized execution coordinates
```json
{
  "iterationId": 41,
  "pass": 4
}
```
## reverted execution coordinates
```json
{
  "iterationId": 42,
  "pass": 5
}
```
## expected
```text
# Synthesized outcome
ChangedFiles=1
SynthesizedRows=1
WorkspaceDiffMissedHookFiles=1
SynthesizedLines=+2/-1
SynthesizedHunks=2
CurrentChangedFiles=1
CurrentContainsHookFile=True
TransientSnapshots=0
# Snapshot
ExecutionRevision=1
CompletedPassCount=1
SnapshotChangedFiles=1
  file1.cs: Type=Modified, Old=null, Capture=capture-1
# Captures
  capture-2: Iteration=41, Pass=4, Revision=1, Source=workspace-diff, Status=captured, Files=1, Baseline=0, Final=0, PreexistingUnchanged=0, Error=none, HasEvent=True
# Current diff rows
  Path=file1.cs, Old=null, Type=Modified, DiffHash=True, Lines=+2/-1, Capture=capture-1, Source=workspace-diff, Status=working
# Evidence changes
  capture-2[0]: Path=file1.cs, Old=null, Type=Modified, DiffHash=True, Hunks=True, Lines=+2/-1, FileHash=True, Size=354, Lang=cs, Ext=.cs, EvidenceStatus=hook-synthesized-delta, Reason=workspace-diff-blind-content-confirmed
# Projection rows
  [0]: Path=file1.cs, Old=null, Type=Modified, Capture=capture-1
# Events
  debug:completed:Changed-file evidence reconciled:Reconciled 1 new changed file(s) this pass; current diff 0; preexisting unchanged 0; workspace diff 0; hook 1; synthesized 1; skipped 0.
# Reverted outcome
ChangedFiles=0
SynthesizedRows=0
UnchangedHookFiles=1
TransientSnapshots=0
# Snapshot
ExecutionRevision=1
CompletedPassCount=1
SnapshotChangedFiles=0
# Captures
  capture-1: Iteration=42, Pass=5, Revision=1, Source=workspace-diff, Status=captured, Files=0, Baseline=0, Final=0, PreexistingUnchanged=0, Error=none, HasEvent=True
# Current diff rows
  none
# Evidence changes
  none
# Projection rows
  none
# Events
  debug:completed:Changed-file evidence reconciled:Reconciled 0 new changed file(s) this pass; current diff 0; preexisting unchanged 0; workspace diff 0; hook 1; synthesized 0; skipped 0.
```
# Transform execution read only permission skips workspace diff
## scenario
```json
{
  "operation": "readonly-skip",
  "command": "git status --short",
  "branch": "feature/no-write-skip",
  "queueItemId": "queue-no-write"
}
```
## execution coordinates
```json
{
  "iterationId": 52,
  "pass": 7,
  "queueAttempt": 1
}
```
## expected
```text
HadChanges=False
ChangedFiles=0
SessionDiffCalls=0
WorkspaceDiffEvents:
  5: evidence.workspace.diff.completed Phase=final Backend=skipped-no-write-capable-activity ActualMode=skipped-no-write-capable-activity Reason= Changes=0 Evidence=0
    Concrete=0 Policy=0 PathSpecs=0 SkippedBroad=0
# Snapshot
ExecutionRevision=2
CompletedPassCount=1
SnapshotChangedFiles=0
# Captures
  capture-1: Iteration=null, Pass=7, Revision=2, Source=workspace-diff, Status=captured, Files=0, Baseline=0, Final=0, PreexistingUnchanged=0, Error=none, HasEvent=True
# Current diff rows
  none
# Evidence changes
  none
# Projection rows
  none
# Events
  debug:completed:Changed-file evidence reconciled:Reconciled 0 new changed file(s) this pass; current diff 0; preexisting unchanged 0; workspace diff 0; hook 0; synthesized 0; skipped 0.
```
# Transform Git-backed workspace evidence sequential repository workflow
The scoped capture stage uses visible `<CR>` and `<LF>` markers to check raw Git
output, stored patches, and reused patches without adding Git commands. Local
attributes disable line-ending conversion for those two files on every platform.
## scenario
```json
{
  "operation": "git-workspace-workflow",
  "fixtureSeed": "evidence-repository"
}
```
## workflow stages
```json
[
  {
    "title": "Scoped tracked, untracked, and renamed paths",
    "id": "scoped-names-first",
    "iterationId": 51,
    "pass": 6,
    "queueAttempt": 1
  },
  { "title": "Working current diff projection", "id": "working-current-diff", "nestedWorkspace": true },
  {
    "title": "Scoped capture omits unscoped changes",
    "id": "scoped-omit",
    "iterationId": 54,
    "pass": 9,
    "queueAttempt": 1
  },
  {
    "title": "Repository-local state root exclusion",
    "id": "exclude-state-root",
    "stateUnderWorkspace": true,
    "pass": 6,
    "queueAttempt": 1
  },
  {
    "title": "Included recursive submodule changes",
    "id": "included-submodules",
    "iterationId": 56,
    "pass": 10,
    "queueAttempt": 1
  }
]
```
## source scoped attributes
```gitattributes
file1.cs -text diff
created.cs -text diff
```
## source scoped file1
```csharp
public<CR>class A { public void NewMethod() { } }  <LF>
```
## source scoped created
```csharp
public class Created { }<CR>
```
## working projection
```json
{
  "iterationId": 55,
  "firstPass": 1,
  "secondPass": 2,
  "file1": "file1.cs",
  "file2": "file2.cs"
}
```
## working projection patterns
```json
[
  {
    "id": "new-method-produced",
    "title": "New method produced",
    "description": "Observes NewMethod only in current changed regions.",
    "patternRole": "expected-pattern",
    "operation": "insert",
    "ensure": {
      "kind": "exact",
      "pattern": "NewMethod"
    }
  }
]
```
## working projection pass
```json
{
  "observedAt": "2026-07-01T12:00:00Z",
  "hadChanges": true,
  "passSummary": "Seeded current diffs for deterministic pattern classification."
}
```
## source working file1 captured
```csharp
public class A { public void NewMethod() { } }
```
## source working file2 captured
```csharp
public class B { public void NewMethod() { } }
```
## source working file1 refreshed
```csharp
public class A { public void NewerMethod() { } }
```
## source working file1 reverted
```csharp
public class A { public void OldMethod() { } }
```
## file child-source/child.txt
```text
child baseline
```
## file grandchild-source/grandchild.txt
```text
grandchild baseline
```
## source child changed
```text
child changed
```
## source grandchild changed
```text
grandchild changed
```
## expected
```text
# Scoped tracked, untracked, and renamed paths
SessionDiffCalls=0
CleanBaselineChanges=created.cs,file1.cs,file2.cs,renamed.cs
DirtyBaselineChanges=file1.cs
FinalMode=git-head
FinalChanges=3
  created.cs: Old=null, Type=created, HasDiff=True
    RawAdded=["public class Created { }\r"]
    StoredPatchMatches=True
    ReusedPatchMatches=True
  file1.cs: Old=null, Type=modified, HasDiff=True
    RawAdded=["public\rclass A { public void NewMethod() { } }  "]
    StoredPatchMatches=True
    ReusedPatchMatches=True
  renamed.cs: Old=file2.cs, Type=renamed, HasDiff=True
final-reuse: Reused=3 Generated=0
final-refresh: Reused=2 Generated=1
WorkspaceDiffEvents:
  1: evidence.workspace.diff.completed Phase=final Backend=git-scoped-names-first ActualMode=git-head Reason= Changes=3 Evidence=0
    Concrete=4 Policy=0 PathSpecs=4 SkippedBroad=0
  3: evidence.workspace.diff.completed Phase=final-reuse Backend=git-scoped-names-first ActualMode=git-head Reason= Changes=3 Evidence=0
    Concrete=4 Policy=0 PathSpecs=4 SkippedBroad=0
  4: evidence.workspace.diff.completed Phase=final-refresh Backend=git-scoped-names-first ActualMode=git-head Reason= Changes=3 Evidence=0
    Concrete=4 Policy=0 PathSpecs=4 SkippedBroad=0
# Snapshot
ExecutionRevision=1
CompletedPassCount=1
SnapshotChangedFiles=3
  created.cs: Type=Created, Old=null, Capture=capture-1
  file1.cs: Type=Modified, Old=null, Capture=capture-1
  renamed.cs: Type=Renamed, Old=file2.cs, Capture=capture-1
# Captures
  capture-1: Iteration=51, Pass=6, Revision=1, Source=workspace-diff, Status=captured, Files=3, Baseline=0, Final=3, PreexistingUnchanged=0, Error=none, HasEvent=True
# Current diff rows
  Path=created.cs, Old=null, Type=Created, DiffHash=True, Lines=+1/-0, Capture=capture-1, Source=workspace-diff, Status=working
  Path=file1.cs, Old=null, Type=Modified, DiffHash=True, Lines=+1/-1, Capture=capture-1, Source=workspace-diff, Status=working
  Path=renamed.cs, Old=file2.cs, Type=Renamed, DiffHash=True, Lines=+1/-0, Capture=capture-1, Source=workspace-diff, Status=working
# Evidence changes
  capture-1[0]: Path=file1.cs, Old=null, Type=Modified, DiffHash=True, Hunks=True, Lines=+1/-1, FileHash=True, Size=49, Lang=cs, Ext=.cs, EvidenceStatus=workspace-diff-delta, Reason=workspace-diff-new-or-changed, Resolution=Raw=file1.cs, OldRaw=null, Root=workspaceDiff.pathRoot:., Reason=in-target-scope, OldRoot=null:null, OldReason=null
  capture-1[1]: Path=renamed.cs, Old=file2.cs, Type=Renamed, DiffHash=True, Hunks=True, Lines=+1/-0, FileHash=True, Size=47, Lang=cs, Ext=.cs, EvidenceStatus=workspace-diff-delta, Reason=workspace-diff-new-or-changed, Resolution=Raw=renamed.cs, OldRaw=file2.cs, Root=workspaceDiff.pathRoot:., Reason=in-target-scope, OldRoot=workspaceDiff.pathRoot:., OldReason=in-target-scope
  capture-1[2]: Path=created.cs, Old=null, Type=Created, DiffHash=True, Hunks=True, Lines=+1/-0, FileHash=True, Size=25, Lang=cs, Ext=.cs, EvidenceStatus=workspace-diff-delta, Reason=workspace-diff-new-or-changed, Resolution=Raw=created.cs, OldRaw=null, Root=workspaceDiff.pathRoot:., Reason=in-target-scope, OldRoot=null:null, OldReason=null
# Projection rows
  [0]: Path=file1.cs, Old=null, Type=Modified, Capture=capture-1
  [1]: Path=renamed.cs, Old=file2.cs, Type=Renamed, Capture=capture-1
  [2]: Path=created.cs, Old=null, Type=Created, Capture=capture-1
# Events
  debug:completed:Changed-file evidence reconciled:Reconciled 3 new changed file(s) this pass; current diff 3; preexisting unchanged 0; workspace diff 3; hook 0; synthesized 0; skipped 0.
# Working current diff projection
StatusOnlyInstancesPreserved=True
# captured: files=2
  file1.cs: patterns=1 issues=0 correlations=1 digest=71
  file2.cs: patterns=1 issues=0 correlations=1 digest=71
# working: files=2
  file1.cs: patterns=0 issues=0 correlations=0 digest=71
  file2.cs: patterns=1 issues=0 correlations=1 digest=71
# reverted: files=1
  file2.cs: patterns=1 issues=0 correlations=1 digest=71
# Scoped capture omits unscoped changes
FinalChanges=1
  file1.cs: Type=modified
WorkspaceDiffEvents:
  1: evidence.workspace.diff.completed Phase=final Backend=git-scoped-names-first ActualMode=git-head Reason= Changes=1 Evidence=0
    Concrete=1 Policy=1 PathSpecs=1 SkippedBroad=1
# Repository-local state root exclusion
StateUnderWorkspace=True
FinalMode=git-head
FinalChanges=1
  file1.cs: Type=modified, HasDiff=True
# Included recursive submodule changes
Detected=modules/child/child.txt,modules/child/nested/grandchild/grandchild.txt
CurrentNested=modules/child/child.txt,modules/child/nested/grandchild/grandchild.txt
FinalChanges=2
  modules/child/child.txt: Type=modified, HasDiff=True
  modules/child/nested/grandchild/grandchild.txt: Type=modified, HasDiff=True
UnchangedSecondPassChanges=0
```
# Transform pattern locations use changed-region instances
## scenario
```json
{
  "operation": "evidence-locations",
  "transformName": "dashboard-pattern-locations",
  "branch": "feature/dashboard-pattern-locations",
  "fixtureSeed": "engine-workspace",
  "precisionFilePath": "precision.cs",
  "precisionPatternId": "shared-physical-occurrence",
  "precedencePatternId": "find-remains-with-ensure"
}
```
## patterns
```json
[
  {
    "id": "add-new-method",
    "title": "Add NewMethod",
    "description": "Add the new method implementation.",
    "patternRole": "expected-pattern",
    "operation": "insert",
    "globs": ["**/*.cs"],
    "ensure": {
      "kind": "exact",
      "pattern": "public class A { public void NewMethod() { } }"
    }
  },
  {
    "id": "deterministic-new-method",
    "title": "Deterministic NewMethod",
    "description": "Add the new method implementation semantically.",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "find": {
      "kind": "exact",
      "pattern": "public class A { public void OldMethod() { } }"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "public class A { public void NewMethod() { } }"
    }
  },
  {
    "id": "review-only",
    "title": "Review-only evidence",
    "description": "Accept semantic evidence without a deterministic capture.",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "find": {
      "kind": "exact",
      "pattern": "old review shape"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "current review shape"
    }
  },
  {
    "id": "shared-physical-occurrence",
    "title": "Deduplicate sibling physical occurrences",
    "description": "Share the original-code condition across forbidden matches without inflating evidence.",
    "patternRole": "forbidden-pattern",
    "globs": ["precision.cs"],
    "find": {
      "kind": "exact",
      "pattern": "Good"
    },
    "forbid": {
      "kind": "exact",
      "pattern": "Bad"
    }
  },
  {
    "id": "find-remains-with-ensure",
    "title": "Find remains when ensure is present",
    "description": "Prefer the conservative source-remains verdict when one source remains.",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "globs": ["precision.cs"],
    "find": {
      "kind": "exact",
      "pattern": "Legacy"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "Current"
    }
  }
]
```
## reported pattern ids
```json
[
  "add-new-method",
  "deterministic-new-method",
  "find-remains-with-ensure",
  "review-only",
  "shared-physical-occurrence"
]
```
## execution coordinates
```json
{
  "pass": 1
}
```
## location pattern ids
```json
[
  "add-new-method",
  "deterministic-new-method"
]
```
## source initial
```csharp
public class A { public void OldMethod() { } }
```
## source final
```csharp
public class A { public void NewMethod() { } }
```
## workspace diff
```json
{
  "requestedMode": "Unstaged",
  "mode": "Unstaged",
  "baseBranch": "main"
}
```
## diff file1.cs
```diff
diff --git a/file1.cs b/file1.cs
--- a/file1.cs
+++ b/file1.cs
@@ -1 +1 @@
-public class A { public void OldMethod() { } }
+public class A { public void NewMethod() { } }
```
## precision source initial
```text
public class Precision {
    public void Run() {
        Keep("Legacy");
        Good(); /* old old */
    }
}
```
## precision source final
```text
public class Precision {
    public void Run() {
        Keep("Legacy");
        Bad(); Bad(); /* new Current */
    }
}
```
## diff precision source
```diff
diff --git a/precision.cs b/precision.cs
--- a/precision.cs
+++ b/precision.cs
@@ -1,6 +1,6 @@
 public class Precision {
     public void Run() {
         Keep("Legacy");
-        Good(); /* old old */
+        Bad(); Bad(); /* new Current */
     }
 }
```
## evidence assessment
```json
{
  "evidenceAssessmentId": "assessment-dashboard-review",
  "requirementSetId": "requirements-dashboard-review",
  "inputHash": "dashboard-review-input",
  "executionRevision": 1,
  "createdAt": "2027-01-01T12:00:00Z",
  "requirements": [
    {
      "requirementId": "requirement-add-new-method",
      "ordinal": 0,
      "patternId": "add-new-method",
      "patternRole": "expected-pattern",
      "operation": "fix",
      "form": "ensure",
      "formRole": "desired",
      "kind": "exact",
      "expectedPresence": "present",
      "capability": "semantic-review",
      "question": "Is add-new-method satisfied?",
      "status": "satisfied",
      "basis": "review",
      "summary": "Accepted semantic evidence.",
      "reason": "accepted-review"
    },
    {
      "requirementId": "requirement-review-only",
      "ordinal": 1,
      "patternId": "review-only",
      "patternRole": "expected-pattern",
      "operation": "fix",
      "form": "ensure",
      "formRole": "desired",
      "kind": "exact",
      "expectedPresence": "present",
      "capability": "semantic-review",
      "question": "Is review-only satisfied?",
      "status": "satisfied",
      "basis": "review",
      "summary": "Accepted semantic evidence.",
      "reason": "accepted-review"
    }
  ],
  "reviewClaims": [
    {
      "claimId": "claim-add-new-method",
      "requirementId": "requirement-add-new-method",
      "requirementIds": [ "requirement-add-new-method" ],
      "status": "satisfied",
      "rationale": "Accepted duplicate and additional semantic evidence.",
      "observations": [
        {
          "observationId": "duplicate-a",
          "requirementId": "requirement-add-new-method",
          "patternId": "add-new-method",
          "filePath": "file1.cs",
          "startLineNumber": 1,
          "endLineNumber": 1,
          "quote": "add-new-method evidence"
        },
        {
          "observationId": "duplicate-b",
          "requirementId": "requirement-add-new-method",
          "patternId": "add-new-method",
          "filePath": "file1.cs",
          "startLineNumber": 1,
          "endLineNumber": 1,
          "quote": "add-new-method evidence"
        },
        {
          "observationId": "additional",
          "requirementId": "requirement-add-new-method",
          "patternId": "add-new-method",
          "filePath": "review.cs",
          "startLineNumber": 2,
          "endLineNumber": 2,
          "quote": "add-new-method evidence"
        }
      ]
    },
    {
      "claimId": "claim-review-only",
      "requirementId": "requirement-review-only",
      "requirementIds": [ "requirement-review-only" ],
      "status": "satisfied",
      "rationale": "Accepted review-only semantic evidence.",
      "observations": [
        {
          "observationId": "review-only",
          "requirementId": "requirement-review-only",
          "patternId": "review-only",
          "filePath": "semantic.cs",
          "startLineNumber": 8,
          "endLineNumber": 8,
          "quote": "review-only evidence"
        }
      ]
    }
  ]
}
```
## expected
```text
# Pattern change locations
Metrics add-new-method:instances=1 targets=1 files=1 locations=1 statuses=resolved:1 verdict=present provenance=deterministic
Metrics deterministic-new-method:instances=1 targets=1 files=1 locations=2 statuses=resolved:1 verdict=present provenance=deterministic
Metrics find-remains-with-ensure:instances=1 targets=1 files=1 locations=2 statuses=unresolved:1 verdict=present provenance=deterministic
Metrics review-only:instances=0 targets=0 files=0 locations=0 statuses= verdict=none provenance=
Metrics shared-physical-occurrence:instances=2 targets=1 files=1 locations=3 statuses=unresolved:2 verdict=present provenance=deterministic
Instance add-new-method:status=resolved reason=expected-produced occurrences=1
Instance deterministic-new-method:status=resolved reason=expected-produced occurrences=2
Instance find-remains-with-ensure:status=unresolved reason=source-remains occurrences=2
Instance shared-physical-occurrence:status=unresolved reason=forbidden-introduced occurrences=2
Instance shared-physical-occurrence:status=unresolved reason=forbidden-introduced occurrences=2
Precision shared-physical-occurrence:instances=2 persistedOccurrences=4 physicalOccurrences=3 outerMatches=3 factEdges=2
Precedence find-remains-with-ensure:statuses=unresolved:1 reasons=source-remains:1
Files=1
File=file1.cs, HasDiff=True, Change=Modified, Locations=1
  Instance=c631643cda99536585c4ced4, Status=resolved, Reason=expected-produced, Side=new, Range=1:1-1:47, Edit=fqyaYV+U8i6+xG0/c/hlSURWVx4NETSNbFMAz6fl5Hc=, Fact=25f2b3827043242a5126, Shapes=concrete:f1de196be06d,syntactic:d7c7e5d57de5
Files=1
File=file1.cs, HasDiff=True, Change=Modified, Locations=2
  Instance=c0376343aa8a0c6776e59d2e, Status=resolved, Reason=expected-produced, Side=new, Range=1:1-1:47, Edit=fqyaYV+U8i6+xG0/c/hlSURWVx4NETSNbFMAz6fl5Hc=, Fact=25f2b3827043242a5126, Shapes=concrete:f1de196be06d,syntactic:d7c7e5d57de5
  Instance=c0376343aa8a0c6776e59d2e, Status=resolved, Reason=expected-produced, Side=old, Range=1:1-1:47, Edit=fqyaYV+U8i6+xG0/c/hlSURWVx4NETSNbFMAz6fl5Hc=, Fact=25f2b3827043242a5126, Shapes=concrete:db6a9080c5bc,syntactic:d7c7e5d57de5
```
# Transform pattern target isolation preserves evidence projections
## scenario
```json
{
  "operation": "pattern-target-isolation",
  "branch": "feature/pattern-target-isolation",
  "filePath": "precision.cs",
  "patternId": "target-qualified-bad",
  "ambiguousPatternId": "unequal-cardinality",
  "ordinalPatternId": "equal-ordinal-pairing",
  "remainderPatternId": "min-find-remainder"
}
```
## goal
```text
Preserve target-qualified pattern evidence.
```
## targets
```json
{
  "targets": [
    { "id": "alpha", "path": "alpha" },
    { "id": "beta", "path": "beta" }
  ]
}
```
## patterns
```json
[
  {
    "id": "target-qualified-bad",
    "title": "Target-qualified forbidden match",
    "description": "Keep identical physical evidence isolated by target.",
    "patternRole": "forbidden-pattern",
    "globs": ["precision.cs"],
    "find": {
      "kind": "exact",
      "pattern": "Good"
    },
    "forbid": {
      "kind": "exact",
      "pattern": "Bad"
    }
  },
  {
    "id": "unequal-cardinality",
    "title": "Unequal source and ensure cardinality",
    "description": "Keep two sources ambiguous when only one ensure occurrence exists.",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "globs": ["precision.cs"],
    "find": {
      "kind": "exact",
      "pattern": "Legacy"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "Current"
    }
  },
  {
    "id": "equal-ordinal-pairing",
    "title": "Equal cardinality ordinal pairing",
    "description": "Pair two source occurrences to two ensure occurrences one-to-one.",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "globs": ["precision.cs"],
    "find": {
      "kind": "exact",
      "pattern": "PairOld"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "PairNew"
    }
  },
  {
    "id": "min-find-remainder",
    "title": "Min-count find remainder pairing",
    "description": "Mark only the paired remaining source unresolved before ensuring the residual source.",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "globs": ["precision.cs"],
    "find": {
      "kind": "exact",
      "pattern": "Remain"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "Replaced"
    }
  }
]
```
## file alpha/precision.cs
```csharp
public class Precision { public void Run() { Good(); /* Legacy Legacy | PairOld PairOld | Remain X Remain */ } }
```
## file beta/precision.cs
```csharp
public class Precision { public void Run() { Good(); /* Legacy Legacy | PairOld PairOld | Remain X Remain */ } }
```
## source final
```csharp
public class Precision { public void Run() { Bad(); /* Current | PairNew PairNew | Y Remain Replaced */ } }
```
## workspace diff
```json
{
  "requestedMode": "Unstaged",
  "mode": "Unstaged",
  "baseBranch": "main"
}
```
## diff precision source
```diff
diff --git a/precision.cs b/precision.cs
--- a/precision.cs
+++ b/precision.cs
@@ -1 +1 @@
-public class Precision { public void Run() { Good(); /* Legacy Legacy | PairOld PairOld | Remain X Remain */ } }
+public class Precision { public void Run() { Bad(); /* Current | PairNew PairNew | Y Remain Replaced */ } }
```
## expected
```text
# Pattern target evidence
CatalogTargets=2 Instances=2 Files=2 Locations=4
AmbiguousTargets=2 Instances=4 Locations=4 Statuses=unverified:4
OrdinalTargets=2 Instances=4 Locations=8 Statuses=resolved:4
RemainderTargets=2 Instances=4 Locations=4 Statuses=unverified:4
alpha:Rows=1 Files=1 Locations=2 Instances=1 Occurrences=2 Shapes=2
beta:Rows=1 Files=1 Locations=2 Instances=1 Occurrences=2 Shapes=2
DetailInstanceIdsDisjoint=True
DetailOccurrenceIdsDisjoint=True
TargetTotalsConsistent=True
```
# Transform shape store records patterns and issues
## scenario
```json
{ "operation": "shape-store" }
```
## file file1.cs
```csharp
class C { void M() { NewMethod(); } }
```
## file file2.cs
```csharp
class D {
    void M() {
        NewMethod();
    }
}
```
## patterns
```json
[
  {
    "id": "rename-oldmethod",
    "title": "Rename OldMethod",
    "description": "Replace OldMethod calls with NewMethod.",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "find": {
      "kind": "exact",
      "pattern": "OldMethod()"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "NewMethod()"
    }
  }
]
```
## issue captures
```json
[
  {
    "captureId": "issues_signature",
    "importer": "test",
    "source": "test",
    "status": "captured",
    "records": [
      {
        "rowOrdinal": 1,
        "issueId": "issue-1",
        "fingerprint": "issue-1",
        "filePath": "file1.cs",
        "startLine": 1,
        "startColumn": 22,
        "endColumn": 31,
        "sourceText": "OldMethod()",
        "code": "CS0000",
        "message": "Rename OldMethod"
      },
      {
        "rowOrdinal": 2,
        "issueId": "issue-invalid-range",
        "fingerprint": "issue-invalid-range",
        "filePath": "file1.cs",
        "startLine": 1,
        "startColumn": 999,
        "endColumn": 1000,
        "code": "CS0001",
        "message": "Invalid source range"
      },
      {
        "rowOrdinal": 3,
        "issueId": "issue-insertion-only",
        "fingerprint": "issue-insertion-only",
        "filePath": "file2.cs",
        "startLine": 2,
        "startColumn": 10,
        "endColumn": 10,
        "sourceText": "void M() { }",
        "code": "CS0002",
        "message": "Insertion-only fix"
      }
    ],
    "issues": [
      {
        "rowOrdinal": 1,
        "issueId": "issue-1",
        "fingerprint": "issue-1",
        "filePath": "file1.cs",
        "startLine": 1,
        "startColumn": 22,
        "endColumn": 31,
        "code": "CS0000",
        "message": "Rename OldMethod",
        "inScope": true
      },
      {
        "rowOrdinal": 2,
        "issueId": "issue-invalid-range",
        "fingerprint": "issue-invalid-range",
        "filePath": "file1.cs",
        "startLine": 1,
        "startColumn": 999,
        "endColumn": 1000,
        "code": "CS0001",
        "message": "Invalid source range",
        "inScope": true
      },
      {
        "rowOrdinal": 3,
        "issueId": "issue-insertion-only",
        "fingerprint": "issue-insertion-only",
        "filePath": "file2.cs",
        "startLine": 2,
        "startColumn": 10,
        "endColumn": 10,
        "code": "CS0002",
        "message": "Insertion-only fix",
        "inScope": true
      }
    ]
  }
]
```
## file evidence
```json
{
  "captureId": "file-signature",
  "source": "workspace-diff",
  "status": "captured",
  "capturedAt": "2026-06-01T12:00:00Z",
  "changes": [
    {
      "ordinal": 0,
      "path": "file1.cs",
      "changeType": "Modified"
    },
    {
      "ordinal": 1,
      "path": "file2.cs",
      "changeType": "Modified"
    }
  ]
}
```
## diff file1.cs
```diff
diff --git a/file1.cs b/file1.cs
--- a/file1.cs
+++ b/file1.cs
@@ -1,1 +1,1 @@
-class C { void M() { OldMethod(); } }
+class C { void M() { NewMethod(); } }
```
## diff file2.cs
```diff
diff --git a/file2.cs b/file2.cs
--- a/file2.cs
+++ b/file2.cs
@@ -1,4 +1,5 @@
 class D {
     void M() {
+        NewMethod();
     }
 }
```
## issue evidence
```json
{
  "captureId": "issue-evidence-signature",
  "rows": [
    {
      "ordinal": 0,
      "issueRowOrdinal": 1,
      "issueId": "issue-1",
      "fingerprint": "issue-1",
      "filePath": "file1.cs",
      "startLine": 1,
      "startColumn": 22,
      "endColumn": 31,
      "status": "unverified",
      "evidenceKind": "none",
      "certainty": "unverified"
    },
    {
      "ordinal": 1,
      "issueRowOrdinal": 2,
      "issueId": "issue-invalid-range",
      "fingerprint": "issue-invalid-range",
      "filePath": "file1.cs",
      "startLine": 1,
      "startColumn": 999,
      "endColumn": 1000,
      "status": "unverified",
      "evidenceKind": "none",
      "certainty": "unverified"
    },
    {
      "ordinal": 2,
      "issueRowOrdinal": 3,
      "issueId": "issue-insertion-only",
      "fingerprint": "issue-insertion-only",
      "filePath": "file2.cs",
      "startLine": 2,
      "startColumn": 10,
      "endColumn": 10,
      "status": "unverified",
      "evidenceKind": "none",
      "certainty": "unverified"
    }
  ]
}
```
## source changing pass
```json
{
  "observedAt": "2026-06-01T12:01:00Z",
  "hadChanges": true,
  "passSummary": "Source changed after status-only persistence."
}
```
## source changing file evidence
```json
{
  "captureId": "file-signature-cleared",
  "source": "workspace-diff",
  "status": "captured",
  "capturedAt": "2026-06-01T12:01:00Z",
  "changes": []
}
```
## expected
```text
# Shapes
IssueSourceCaseInsensitive=1/1/1
ShapeSubjects=8
ShapeRows=15
PatternFindBindings=1
PatternEnsureBindings=1
IssueLocationBindings=3
ScopedIssueBindings=0
IssueSourceTextRows=2
ChangeFactEdges=4
ChangeFactRole=issue-location
PersistedIssueMatches=2
IssuePatternSharedFacts=1 Consistent=True
IssueShapeSets=2 language=csharp names=concrete,syntactic
OriginalIssueShapePreserved=True
InsertionOnlyIssueShape=True
UnselectedIssueShape=False
StatusOnlyInstancesPreserved=True
AuthoritativeFactEdges=4
HasCoreShapes=False
SourceChangeClearsCurrentInstances=True
SourceChangeCarriesForwardInstances=False
PatternBindingsAfterClear=0
SubjectsAfterClear=3
ShapesAfterClear=5
```
# Transform validation control plane reruns missing and stale
## scenario
```json
{
  "operation": "validation-control-plane",
  "missingBranch": "validation/missing",
  "staleBranch": "validation/stale",
  "stalePath": "file1.cs",
  "fixtureSeed": "engine-workspace"
}
```
## validation contracts
```json
[
  {
    "id": "build",
    "description": "Builds the target workspace when validation evidence is missing.",
    "command": "dotnet build"
  },
  {
    "id": "build",
    "description": "Builds the target workspace when validation evidence is stale.",
    "command": "dotnet build"
  }
]
```
## validation response
```json
{
  "matchMethod": "exact",
  "status": "passed",
  "exitCode": 0,
  "startedAt": "2026-06-01T12:00:00Z",
  "completedAt": "2026-06-01T12:00:00.005Z",
  "durationMs": 5,
  "output": "scripted build passed"
}
```
## execution passes
```json
{
  "firstPass": 1,
  "secondPass": 2
}
```
## stale validation
```json
{
  "validationId": "build",
  "name": "build",
  "contractCommand": "dotnet build",
  "actualCommand": "dotnet build",
  "normalizedCommand": "dotnet build",
  "matchMethod": "exact",
  "status": "passed",
  "exitCode": 0,
  "startedAt": "2026-06-01T12:00:00Z",
  "completedAt": "2026-06-01T12:00:01Z",
  "output": "Agent validation passed before later edits.",
  "captureSource": "hook"
}
```
## source final
```csharp
public class A { public void NewMethod() { } }
```
## workspace diff
```json
{
  "requestedMode": "Unstaged",
  "mode": "Unstaged",
  "baseBranch": "main"
}
```
## diff stale
```diff
diff --git a/file1.cs b/file1.cs
--- a/file1.cs
+++ b/file1.cs
@@ -1 +1 @@
-public class A { public void OldMethod() { } }
+public class A { public void NewMethod() { } }
```
## expected
```text
# MissingRunnerCalls=build
MissingHadChanges=False
# Missing
SourceRevision=0
ProjectionCount=1
  Projection build: SourceRevision=0, Pass=1, Status=passed, Passed=True, Exit=0, Match=exact, Command=dotnet build
  Raw build: Status=passed, Exit=0, Match=exact, Source=control-plane, Pass=1, SourceRevision=0, Command=dotnet build
# StaleRunnerCalls=build
StaleHadChanges=True
# Stale
SourceRevision=1
ProjectionCount=1
  Projection build: SourceRevision=1, Pass=2, Status=passed, Passed=True, Exit=0, Match=exact, Command=dotnet build
  Raw build: Status=passed, Exit=0, Match=exact, Source=hook, Pass=null, SourceRevision=0, Command=dotnet build
  Raw build: Status=passed, Exit=0, Match=exact, Source=control-plane, Pass=2, SourceRevision=1, Command=dotnet build
```
# Transform validation evidence identity
## scenario
```json
{ "operation": "validation-identity" }
```
## validation results
```json
[
  {
    "validationId": "old-id",
    "command": "dotnet build",
    "output": "first"
  },
  {
    "validationId": "build",
    "contractCommand": "dotnet build",
    "output": "latest"
  }
]
```
## validation probes
```json
[
  { "id": "build", "command": "different" },
  { "id": "missing", "command": "dotnet build" },
  { "id": "missing", "command": "cargo test" }
]
```
## expected
```text
ById=latest
ByCommand=latest
Missing=none
```
# Transform validation freshness uses source revision
## scenario
```json
{ "operation": "validation-freshness" }
```
## validation contract
```json
{
  "id": "build",
  "description": "Builds the target workspace.",
  "command": "dotnet build"
}
```
## validation observation
```json
{
  "pass": 1,
  "sourceRevision": 1,
  "validationId": "build",
  "name": "build",
  "contractCommand": "dotnet build",
  "actualCommand": "dotnet build",
  "normalizedCommand": "dotnet build",
  "matchMethod": "exact",
  "status": "passed",
  "exitCode": 0,
  "startedAt": "2026-06-01T12:00:00Z",
  "completedAt": "2026-06-01T12:00:01Z",
  "output": "Validation completed before the pass snapshot was persisted.",
  "captureSource": "test"
}
```
## pass updates
```json
[
  {
    "observedAt": "2026-06-01T12:00:31Z",
    "hadChanges": true,
    "changedFiles": [
      { "filePath": "file1.cs", "changeType": "Modified" }
    ],
    "passSummary": "Persisted source changes after validation completed."
  },
  {
    "observedAt": "2026-06-01T12:05:01Z",
    "hadChanges": true,
    "changedFiles": [
      { "filePath": "file2.cs", "changeType": "Modified" }
    ],
    "passSummary": "Persisted a later source change."
  }
]
```
## expected
```text
# SameRevisionDecision
SourceRevision=1
RequiredValidationCount=1
CurrentValidationCount=1
FailedValidationCount=0
LastValidationPassed=True
IsValidationStale=False
ProgressBlockers=
# LaterRevisionDecision
SourceRevision=2
RequiredValidationCount=1
CurrentValidationCount=1
FailedValidationCount=0
LastValidationPassed=True
IsValidationStale=True
ProgressBlockers=validation-stale
# Persisted
SourceRevision=2
ProjectionCount=1
  Projection build: SourceRevision=1, Pass=1, Status=passed, Passed=True, Exit=0, Match=exact, Command=dotnet build
  Raw build: Status=passed, Exit=0, Match=exact, Source=test, Pass=1, SourceRevision=1, Command=dotnet build
LastChangeAfterValidation=True
```
# Transform validation process runner preserves shell quotes
## scenario
```json
{
  "operation": "validation-shell-quotes",
  "argument": "argument with spaces"
}
```
## file directory with spaces/probe.ps1
```powershell
param([string]$Value)
Write-Output "probe:$Value"
```
## validation contract
```json
{
  "id": "quoted-command",
  "description": "Runs a quoted validation command through the process runner."
}
```
## execution coordinates
```json
{
  "iterationId": 1,
  "pass": 1
}
```
## expected
```text
Status=passed
ExitCode=0
OutputContainsSpacedArgument=True
ActualCommandHasDoubleQuote=True
```
# Transform workspace diff evidence sequential repository workflow
## scenario
```json
{
  "operation": "workspace-diff-workflow",
  "fixtureSeed": "evidence-repository"
}
```
## workflow stages
```json
[
  {
    "title": "Workspace diff delta",
    "id": "workspace-diff-delta",
    "isolatedWorkspace": true,
    "stateUnderTarget": true,
    "iterationId": 1,
    "pass": 4
  },
  { "title": "Workspace diff capture", "id": "workspace-diff-capture", "nestedWorkspace": true, "isolatedWorkspace": true, "stateUnderTarget": true },
  {
    "title": "Aggregate survives final no-op",
    "id": "aggregate-final-noop",
    "isolatedWorkspace": true,
    "stateUnderTarget": true,
    "pass": 1,
    "nextPass": 3
  },
  {
    "title": "Aggregate resets for fresh run",
    "id": "aggregate-fresh-run",
    "isolatedWorkspace": true,
    "stateUnderTarget": true,
    "pass": 1
  },
  {
    "title": "Final diff failure",
    "id": "final-diff-failure",
    "isolatedWorkspace": true,
    "stateUnderTarget": true,
    "pass": 3
  },
  {
    "title": "Empty diff with observed edits",
    "id": "empty-diff-error",
    "isolatedWorkspace": true,
    "stateUnderTarget": true,
    "pass": 4
  },
  {
    "title": "Change types",
    "id": "change-types",
    "isolatedWorkspace": true,
    "stateUnderTarget": true,
    "iterationId": 1,
    "pass": 5
  },
  {
    "title": "Windows workspace metadata path",
    "id": "windows-workspace-path",
    "nestedWorkspace": true,
    "isolatedWorkspace": true,
    "stateUnderTarget": true,
    "iterationId": 1,
    "pass": 6
  }
]
```
## capture metadata
```json
{
  "windowsWorkspacePath": "C:\\copilot-workspace",
  "unixWorkspacePath": "/copilot-workspace",
  "branch": "feature/evidence",
  "filePath": "file1.cs",
  "pass": 2
}
```
## source capture file1 after
```csharp
public class A { public void NewMethod() { } }
```
## capture workspace diffs
```json
[
  { "requestedMode": "Unstaged", "mode": "Unstaged", "baseBranch": "main", "changes": [] },
  { "requestedMode": "Unstaged", "mode": "Unstaged", "baseBranch": "main" }
]
```
## capture workspace changes
```json
[
  { "path": "target/file1.cs", "changeType": "modified" },
  { "path": "target/file2.cs", "changeType": "modified" },
  { "path": "unrelated/dirty.txt", "changeType": "modified" }
]
```
## diff capture file1
```diff
diff --git a/target/file1.cs b/target/file1.cs
--- a/target/file1.cs
+++ b/target/file1.cs
@@ -1 +1 @@
-public class A { public void OldMethod() { } }
+public class A { public void NewMethod() { } }
```
## diff capture file2
```diff
diff --git a/target/file2.cs b/target/file2.cs
--- a/target/file2.cs
+++ b/target/file2.cs
@@ -1 +1 @@
-public class B { public void OldMethod() { } }
+public class B { public void StaleWorkspaceDiff() { } }
```
## diff capture unrelated
```diff
diff --git a/unrelated/dirty.txt b/unrelated/dirty.txt
--- a/unrelated/dirty.txt
+++ b/unrelated/dirty.txt
@@ -1 +1 @@
-unrelated
+unrelated workspace diff
```
## capture patterns
```json
[
  {
    "id": "capture-old-call",
    "title": "Replace old method",
    "description": "Replace OldMethod with NewMethod.",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "find": {
      "kind": "exact",
      "pattern": "public class A { public void OldMethod() { } }"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "public class A { public void NewMethod() { } }"
    }
  }
]
```
## expected
```text
# Workspace diff delta
# Snapshot
ExecutionRevision=1
CompletedPassCount=1
SnapshotChangedFiles=3
  file1.cs: Type=Modified, Old=null, Capture=capture-1
  file2.cs: Type=Modified, Old=null, Capture=capture-1
  preexisting.cs: Type=Created, Old=null, Capture=capture-1
# Captures
  capture-2: Iteration=1, Pass=4, Revision=1, Source=workspace-diff, Status=captured, Files=2, Baseline=2, Final=3, PreexistingUnchanged=1, Error=none, HasEvent=True
# Current diff rows
  Path=file1.cs, Old=null, Type=Modified, DiffHash=True, Lines=+1/-1, Capture=capture-1, Source=workspace-diff, Status=working
  Path=file2.cs, Old=null, Type=Modified, DiffHash=True, Lines=+1/-1, Capture=capture-1, Source=workspace-diff, Status=working
  Path=preexisting.cs, Old=null, Type=Created, DiffHash=True, Lines=+1/-0, Capture=capture-1, Source=workspace-diff, Status=working
# Evidence changes
  capture-2[0]: Path=file1.cs, Old=null, Type=Modified, DiffHash=True, Hunks=True, Lines=+1/-1, FileHash=True, Size=79, Lang=cs, Ext=.cs, EvidenceStatus=workspace-diff-delta, Reason=workspace-diff-new-or-changed, Resolution=Raw=file1.cs, OldRaw=null, Root=transform.workspaceRoot:., Reason=in-target-scope, OldRoot=null:null, OldReason=null
  capture-2[1]: Path=file2.cs, Old=null, Type=Modified, DiffHash=True, Hunks=True, Lines=+1/-1, FileHash=True, Size=50, Lang=cs, Ext=.cs, EvidenceStatus=workspace-diff-delta, Reason=workspace-diff-new-or-changed, Resolution=Raw=file2.cs, OldRaw=null, Root=transform.workspaceRoot:., Reason=in-target-scope, OldRoot=null:null, OldReason=null
# Projection rows
  [0]: Path=file1.cs, Old=null, Type=Modified, Capture=capture-1
  [1]: Path=file2.cs, Old=null, Type=Modified, Capture=capture-1
  [2]: Path=preexisting.cs, Old=null, Type=Created, Capture=capture-1
# Events
  debug:completed:Changed-file evidence reconciled:Reconciled 2 new changed file(s) this pass; current diff 3; preexisting unchanged 1; workspace diff 2; hook 0; synthesized 0; skipped 0.
# Workspace diff capture
# Outcome
HadChanges=True
ChangedFiles=2
Summary=Execution finished: Detected `2` currently changed file(s) (`+2` `-2`).
# Agent session events
  agent.session.started: Severity=debug, Status=started, Pass=2
  agent.session.ready: Severity=debug, Status=ready, Pass=2
# Snapshot
ExecutionRevision=2
CompletedPassCount=1
SnapshotChangedFiles=2
  target/file1.cs: Type=Modified, Old=null, Capture=capture-1
  target/file2.cs: Type=Modified, Old=null, Capture=capture-1
# Captures
  capture-2: Iteration=null, Pass=2, Revision=2, Source=workspace-diff, Status=captured, Files=2, Baseline=0, Final=3, PreexistingUnchanged=0, Error=none, HasEvent=True
# Current diff rows
  Path=target/file1.cs, Old=null, Type=Modified, DiffHash=True, Lines=+1/-1, Capture=capture-1, Source=workspace-diff, Status=working
  Path=target/file2.cs, Old=null, Type=Modified, DiffHash=True, Lines=+1/-1, Capture=capture-1, Source=workspace-diff, Status=working
# Evidence changes
  capture-2[0]: Path=target/file1.cs, Old=null, Type=Modified, DiffHash=True, Hunks=True, Lines=+1/-1, FileHash=True, Size=47, Lang=cs, Ext=.cs, EvidenceStatus=workspace-diff-delta, Reason=workspace-diff-new-or-changed, Resolution=Raw=target/file1.cs, OldRaw=null, Root=transform.workspaceRoot:., Reason=in-target-scope, OldRoot=null:null, OldReason=null
  capture-2[1]: Path=target/file2.cs, Old=null, Type=Modified, DiffHash=True, Hunks=True, Lines=+1/-1, FileHash=True, Size=47, Lang=cs, Ext=.cs, EvidenceStatus=workspace-diff-delta, Reason=workspace-diff-new-or-changed, Resolution=Raw=target/file2.cs, OldRaw=null, Root=transform.workspaceRoot:., Reason=in-target-scope, OldRoot=null:null, OldReason=null
# Projection rows
  [0]: Path=target/file1.cs, Old=null, Type=Modified, Capture=capture-1
  [1]: Path=target/file2.cs, Old=null, Type=Modified, Capture=capture-1
# Events
  debug:completed:Changed-file evidence reconciled:Reconciled 2 new changed file(s) this pass; current diff 3; preexisting unchanged 0; workspace diff 2; hook 0; synthesized 0; skipped 0.
# Snapshot
FileEvidenceStatus=captured
FileEvidenceChanges=2
FileEvidenceHealth=captured
PatternInstances=2
PatternOccurrences=2
PatternStatuses=resolved:1,unverified:1
StatusLatestEvidenceFiles=2
# Aggregate survives final no-op
# Aggregate no-op regression
# Snapshot
ExecutionRevision=4
CompletedPassCount=3
SnapshotChangedFiles=3
  created.cs: Type=Created, Old=null, Capture=capture-1
  file1.cs: Type=Modified, Old=null, Capture=capture-1
  moved-file2.cs: Type=Renamed, Old=file2.cs, Capture=capture-1
# Captures
  capture-2: Iteration=null, Pass=1, Revision=2, Source=workspace-diff, Status=captured, Files=3, Baseline=0, Final=3, PreexistingUnchanged=0, Error=none, HasEvent=True
  capture-3: Iteration=null, Pass=2, Revision=3, Source=workspace-diff, Status=captured, Files=4, Baseline=0, Final=4, PreexistingUnchanged=0, Error=none, HasEvent=True
  capture-4: Iteration=null, Pass=3, Revision=4, Source=workspace-diff, Status=captured, Files=0, Baseline=3, Final=3, PreexistingUnchanged=3, Error=none, HasEvent=True
# Current diff rows
  Path=created.cs, Old=null, Type=Created, DiffHash=True, Lines=+1/-0, Capture=capture-1, Source=workspace-diff, Status=working
  Path=file1.cs, Old=null, Type=Modified, DiffHash=True, Lines=+1/-1, Capture=capture-1, Source=workspace-diff, Status=working
  Path=moved-file2.cs, Old=file2.cs, Type=Renamed, DiffHash=True, Lines=+1/-1, Capture=capture-1, Source=workspace-diff, Status=working
# Evidence changes
  capture-2[0]: Path=file1.cs, Old=null, Type=Modified, DiffHash=True, Hunks=True, Lines=+1/-1, FileHash=True, Size=45, Lang=cs, Ext=.cs, EvidenceStatus=workspace-diff-delta, Reason=workspace-diff-new-or-changed, Resolution=Raw=file1.cs, OldRaw=null, Root=transform.workspaceRoot:., Reason=in-target-scope, OldRoot=null:null, OldReason=null
  capture-2[1]: Path=transient.cs, Old=null, Type=Created, DiffHash=True, Hunks=True, Lines=+1/-0, FileHash=True, Size=27, Lang=cs, Ext=.cs, EvidenceStatus=workspace-diff-delta, Reason=workspace-diff-new-or-changed, Resolution=Raw=transient.cs, OldRaw=null, Root=transform.workspaceRoot:., Reason=in-target-scope, OldRoot=null:null, OldReason=null
  capture-2[2]: Path=created.cs, Old=null, Type=Created, DiffHash=True, Hunks=True, Lines=+1/-0, FileHash=True, Size=51, Lang=cs, Ext=.cs, EvidenceStatus=workspace-diff-delta, Reason=workspace-diff-new-or-changed, Resolution=Raw=created.cs, OldRaw=null, Root=transform.workspaceRoot:., Reason=in-target-scope, OldRoot=null:null, OldReason=null
  capture-3[0]: Path=file1.cs, Old=null, Type=Modified, DiffHash=True, Hunks=True, Lines=+1/-1, FileHash=True, Size=45, Lang=cs, Ext=.cs, EvidenceStatus=workspace-diff-delta, Reason=workspace-diff-new-or-changed, Resolution=Raw=file1.cs, OldRaw=null, Root=transform.workspaceRoot:., Reason=in-target-scope, OldRoot=null:null, OldReason=null
  capture-3[1]: Path=transient.cs, Old=null, Type=Deleted, DiffHash=True, Hunks=True, Lines=+0/-1, FileHash=False, Size=null, Lang=cs, Ext=.cs, EvidenceStatus=workspace-diff-delta, Reason=workspace-diff-new-or-changed, Resolution=Raw=transient.cs, OldRaw=null, Root=transform.workspaceRoot:., Reason=in-target-scope, OldRoot=null:null, OldReason=null
  capture-3[2]: Path=created.cs, Old=null, Type=Created, DiffHash=True, Hunks=True, Lines=+1/-0, FileHash=True, Size=51, Lang=cs, Ext=.cs, EvidenceStatus=workspace-diff-delta, Reason=workspace-diff-new-or-changed, Resolution=Raw=created.cs, OldRaw=null, Root=transform.workspaceRoot:., Reason=in-target-scope, OldRoot=null:null, OldReason=null
  capture-3[3]: Path=moved-file2.cs, Old=file2.cs, Type=Renamed, DiffHash=True, Hunks=True, Lines=+1/-1, FileHash=True, Size=47, Lang=cs, Ext=.cs, EvidenceStatus=workspace-diff-delta, Reason=workspace-diff-new-or-changed, Resolution=Raw=moved-file2.cs, OldRaw=file2.cs, Root=transform.workspaceRoot:., Reason=in-target-scope, OldRoot=transform.workspaceRoot:., OldReason=in-target-scope
# Projection rows
  [0]: Path=file1.cs, Old=null, Type=Modified, Capture=capture-1
  [1]: Path=created.cs, Old=null, Type=Created, Capture=capture-1
  [2]: Path=moved-file2.cs, Old=file2.cs, Type=Renamed, Capture=capture-1
# Events
  debug:completed:Changed-file evidence reconciled:Reconciled 3 new changed file(s) this pass; current diff 3; preexisting unchanged 0; workspace diff 3; hook 0; synthesized 0; skipped 0.
  debug:completed:Changed-file evidence reconciled:Reconciled 4 new changed file(s) this pass; current diff 4; preexisting unchanged 0; workspace diff 4; hook 0; synthesized 0; skipped 0.
  debug:completed:Changed-file evidence reconciled:Reconciled 0 new changed file(s) this pass; current diff 3; preexisting unchanged 3; workspace diff 0; hook 0; synthesized 0; skipped 0.
# Check
ChangedFiles=3
  created.cs: Created
  file1.cs: Modified
  moved-file2.cs: Renamed
ChangesTotal=3
ChangesNotes=3 changed file(s) observed.
# Status
ChangedFileCount=3
LatestEvidenceStatus=captured
LatestEvidenceFiles=0
# Snapshot
SnapshotChangedFiles=3
SnapshotLatestEvidenceFiles=0
SnapshotLatestEvidenceChanges=7
# Dashboard current diff
SnapshotRows=3
IndexChangedFiles=3
DetailRows=2
File1PatchHasPassOne=False
File1PatchHasPassTwo=True
CreatedPatchHasPassOne=False
CreatedPatchHasPassTwo=True
ReviewGroups=0
# Aggregate resets for fresh run
# Aggregate fresh-run reset
StartChangedFiles=1
StartCompletedPassCount=0
StartDecisionKind=null
# Final snapshot
CompletedPassCount=1
SnapshotChangedFiles=1
  file2.cs: Modified
# Check
ChangedFiles=1
  file2.cs: Modified
# Final diff failure
# Outcome
Threw=True
Error=Copilot session did not return a workspace diff.
# Snapshot
ExecutionRevision=1
CompletedPassCount=0
SnapshotChangedFiles=0
# Captures
  none
# Current diff rows
  none
# Evidence changes
  none
# Projection rows
  none
# Events
  none
# Empty diff with observed edits
# Outcome
HadChanges=False
ChangedFiles=0
Summary=Execution finished: No file changes detected.
# Snapshot
ExecutionRevision=2
CompletedPassCount=1
SnapshotChangedFiles=0
# Captures
  capture-1: Iteration=null, Pass=4, Revision=2, Source=workspace-diff, Status=captured, Files=0, Baseline=0, Final=0, PreexistingUnchanged=0, Error=none, HasEvent=True
# Current diff rows
  none
# Evidence changes
  none
# Projection rows
  none
# Events
  debug:completed:Changed-file evidence reconciled:Reconciled 0 new changed file(s) this pass; current diff 0; preexisting unchanged 0; workspace diff 0; hook 0; synthesized 0; skipped 0.
# Check
SummaryStatus=passed
ChangesStatus=passed
Warnings=0
UserFacingTextMentionsProvider=False
  Note: No changed files observed.
  TargetEvidence: Status=captured, Reason=, Files=0
# Status
TargetEvidence: Status=captured, Reason=
# Change types
# Snapshot
ExecutionRevision=1
CompletedPassCount=1
SnapshotChangedFiles=3
  created.cs: Type=Created, Old=null, Capture=capture-1
  file2.cs: Type=Deleted, Old=null, Capture=capture-1
  renamed.cs: Type=Renamed, Old=file1.cs, Capture=capture-1
# Captures
  capture-1: Iteration=1, Pass=5, Revision=1, Source=workspace-diff, Status=captured, Files=3, Baseline=0, Final=3, PreexistingUnchanged=0, Error=none, HasEvent=True
# Current diff rows
  Path=created.cs, Old=null, Type=Created, DiffHash=True, Lines=+1/-0, Capture=capture-1, Source=workspace-diff, Status=working
  Path=file2.cs, Old=null, Type=Deleted, DiffHash=True, Lines=+0/-1, Capture=capture-1, Source=workspace-diff, Status=working
  Path=renamed.cs, Old=file1.cs, Type=Renamed, DiffHash=True, Lines=+1/-1, Capture=capture-1, Source=workspace-diff, Status=working
# Evidence changes
  capture-1[0]: Path=created.cs, Old=null, Type=Created, DiffHash=True, Hunks=True, Lines=+1/-0, FileHash=True, Size=25, Lang=cs, Ext=.cs, EvidenceStatus=workspace-diff-delta, Reason=workspace-diff-new-or-changed, Resolution=Raw=created.cs, OldRaw=null, Root=transform.workspaceRoot:., Reason=in-target-scope, OldRoot=null:null, OldReason=null
  capture-1[1]: Path=file2.cs, Old=null, Type=Deleted, DiffHash=True, Hunks=True, Lines=+0/-1, FileHash=False, Size=null, Lang=cs, Ext=.cs, EvidenceStatus=workspace-diff-delta, Reason=workspace-diff-new-or-changed, Resolution=Raw=file2.cs, OldRaw=null, Root=transform.workspaceRoot:., Reason=in-target-scope, OldRoot=null:null, OldReason=null
  capture-1[2]: Path=renamed.cs, Old=file1.cs, Type=Renamed, DiffHash=True, Hunks=True, Lines=+1/-1, FileHash=True, Size=47, Lang=cs, Ext=.cs, EvidenceStatus=workspace-diff-delta, Reason=workspace-diff-new-or-changed, Resolution=Raw=renamed.cs, OldRaw=file1.cs, Root=transform.workspaceRoot:., Reason=in-target-scope, OldRoot=transform.workspaceRoot:., OldReason=in-target-scope
# Projection rows
  [0]: Path=created.cs, Old=null, Type=Created, Capture=capture-1
  [1]: Path=file2.cs, Old=null, Type=Deleted, Capture=capture-1
  [2]: Path=renamed.cs, Old=file1.cs, Type=Renamed, Capture=capture-1
# Events
  debug:completed:Changed-file evidence reconciled:Reconciled 3 new changed file(s) this pass; current diff 3; preexisting unchanged 0; workspace diff 3; hook 0; synthesized 0; skipped 0.
# Windows workspace metadata path
# Snapshot
ExecutionRevision=1
CompletedPassCount=1
SnapshotChangedFiles=1
  target/file1.cs: Type=Modified, Old=null, Capture=capture-1
# Captures
  capture-1: Iteration=1, Pass=6, Revision=1, Source=workspace-diff, Status=captured, Files=1, Baseline=0, Final=1, PreexistingUnchanged=0, Error=none, HasEvent=True
# Current diff rows
  Path=target/file1.cs, Old=null, Type=Modified, DiffHash=True, Lines=+1/-1, Capture=capture-1, Source=workspace-diff, Status=working
# Evidence changes
  capture-1[0]: Path=target/file1.cs, Old=null, Type=Modified, DiffHash=True, Hunks=True, Lines=+1/-1, FileHash=True, Size=47, Lang=cs, Ext=.cs, EvidenceStatus=workspace-diff-delta, Reason=workspace-diff-new-or-changed, Resolution=Raw=target/file1.cs, OldRaw=null, Root=transform.workspaceRoot:., Reason=in-target-scope, OldRoot=null:null, OldReason=null
# Projection rows
  [0]: Path=target/file1.cs, Old=null, Type=Modified, Capture=capture-1
# Events
  debug:completed:Changed-file evidence reconciled:Reconciled 1 new changed file(s) this pass; current diff 1; preexisting unchanged 0; workspace diff 1; hook 0; synthesized 0; skipped 0.
```
