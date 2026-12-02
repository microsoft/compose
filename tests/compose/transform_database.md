# Built in whitespace evidence persists and skips semantic review
## scenario
```json
{
  "operation": "whitespace-evidence",
  "fixtureSeed": "engine-workspace"
}
```
## file file1.cs
```csharp
public class A {
  public   void OldMethod() { }
  // stable context
  public   void OtherMethod() { }
}
```
## file file2.cs
```csharp
public class B {
  public void OldMethod() { }
  public void AddedMethod() { Log(value); }
}
```
## diff file1.cs
```diff
diff --git a/file1.cs b/file1.cs
--- a/file1.cs
+++ b/file1.cs
@@ -1,5 +1,5 @@
 public class A {
-  public void OldMethod() { }
+  public   void OldMethod() { }
   // stable context
-  public void OtherMethod() { }
+  public   void OtherMethod() { }
 }
```
## diff file2.cs
```diff
diff --git a/file2.cs b/file2.cs
--- a/file2.cs
+++ b/file2.cs
@@ -1,3 +1,4 @@
 public class B {
   public void OldMethod() { }
+  public void AddedMethod() { Log(value); }
 }
```
## file evidence
```json
{
  "captureId": "mechanical-file-capture",
  "source": "workspace-diff",
  "status": "captured",
  "capturedAt": "2026-06-18T12:00:00Z",
  "changes": [
    { "ordinal": 0, "path": "file1.cs", "changeType": "Modified" },
    { "ordinal": 1, "path": "file2.cs", "changeType": "Modified" }
  ]
}
```
## hunk anchors
```json
{
  "file1.cs": [
    { "oldStart": 1, "oldCount": 5, "newStart": 1, "newCount": 5 }
  ],
  "file2.cs": [
    { "oldStart": 1, "oldCount": 3, "newStart": 1, "newCount": 4 }
  ]
}
```
## pass update
```json
{
  "observedAt": "2026-06-18T12:00:01Z",
  "hadChanges": true,
  "passSummary": "Captured whitespace-only and semantic edits."
}
```
## zero match event
```json
{
  "kind": "classification.mechanical.completed",
  "status": "completed",
  "summary": "Mechanical classification completed with no matching edits."
}
```
## expected
```text
EditGroups=2 Edges=2 SemanticInputs=1
File1DiffStructure=1:2>2:s1>s1,2:4>4:s2>s2
File1ShapeSets=2 ShapePairs=s1>s1:1,s2>s2:1
File1RegionsWithoutShapes=1:2>2:none>none,2:4>4:none>none ShapeSets=0
# Edit groups
  file=file1.cs removed=(none) added=(none) edits=2 builtInEdges=2 regions=1:2,1>2,1,1:4,1>4,1
  file=file2.cs removed=(none) added=method_declaration(modifier(public),returns=predefined_type,name=identifier,parameters=parameter_list((,)),body=block({,expression_statement(invocation_expression(function=identifier,arguments=argument_list((,argument(identifier),))),;),})) edits=1 builtInEdges=0 regions=1:2,0>3,1
# Evidence edges
  edit=FZKjq/tgfD4K1YIe41iEl2XYDgjtTJ6IHXv70sy7hzM= file=file1.cs evidence=pattern:compose:whitespace-only-change:builtin side=both method=builtin-classifier status=none instance=none
  edit=r2KblLKbgKkQRasIgvqb6lRwctyMnwzqy3KcjLaUkgw= file=file1.cs evidence=pattern:compose:whitespace-only-change:builtin side=both method=builtin-classifier status=none instance=none
# Evidence patterns
  compose:whitespace-only-change title=whitespace-only changes role=builtin instances=2 statuses=resolved:2 files=1 locations=2 provenance=deterministic description=Source code edits that change only whitespace without affecting semantics. preview=value  =  Compute( );->value = Compute();
BuiltInProjection=patterns:0 edges:2 instanceLinks:0
# Review descriptors
  compose:whitespace-only-change:whitespace-only changes:resolved
  compose:whitespace-only-change:whitespace-only changes:resolved
# Semantic inputs
  beforeShape=(none) afterShape=method_declaration(modifier(public),returns=predefined_type,name=identifier,parameters=parameter_list((,)),body=block({,expression_statement(invocation_expression(function=identifier,arguments=argument_list((,argument(identifier),))),;),})) edits=1 representatives=1
# Static built-in descriptor
  compose:whitespace-only-change role=builtin instances=0 statuses= verdict=none provenance= description=Source code edits that change only whitespace without affecting semantics. preview=value  =  Compute( );->value = Compute();
  selected=compose:whitespace-only-change preview=value  =  Compute( );->value = Compute(); reviewGroups=0 reviewChanges=0
# Completed zero-match built-in scan
  compose:whitespace-only-change role=builtin instances=0 statuses= verdict=none targets=0 files=0 locations=0 provenance=deterministic
  selected=compose:whitespace-only-change instances=0 locations=0
```
# Compose catalog compatibility probe caching
## scenario
```json
{ "operation": "compatibility-caching" }
```
## workspace name
```json
"workspace-compatibility-cache"
```
## target catalog
```json
{"targets":[{"id":"src","path":"src"}]}
```
## catalog settings
```json
{"parallelDegree":1}
```
## source file name
```json
"App.cs"
```
## catalog source
```csharp
class App { void M() { OldCall(); } }
```
## contract
```json
{
  "name": "Compatibility cache transform",
  "goal": "Replace OldCall with NewCall.",
  "scope": { "authority": "Search" },
  "validations": [],
  "requirements": []
}
```
## compatibility responses
```json
[
  "Transient compatibility access failure.",
  "Transient compatibility I/O failure.",
  "Transient compatibility database failure."
]
```
## expected
```text
TransientUnavailable=True
TransientRetried=True|recovered=True|compatibleCached=True
IncompatibleCached=True|first=True|second=True
```
# Compose catalog compatibility probe projection
## scenario
```json
{ "operation": "compatibility-projection" }
```
## workspace name
```json
"workspace-compatibility-probes"
```
## target catalog
```json
{"targets":[{"id":"src","path":"src"}]}
```
## catalog settings
```json
{"parallelDegree":1}
```
## source file name
```json
"App.cs"
```
## catalog source
```csharp
class App { void M() { OldCall(); } }
```
## contracts
```json
[
{
  "name": "Compatible catalog transform",
  "goal": "Replace OldCall with NewCall.",
  "scope": { "authority": "Search" },
  "validations": [],
  "requirements": []
},
{
  "name": "Incompatible catalog transform",
  "goal": "Replace OldCall with NewCall.",
  "scope": { "authority": "Search" },
  "validations": [],
  "requirements": []
},
{
  "name": "Missing catalog transform",
  "goal": "Replace OldCall with NewCall.",
  "scope": { "authority": "Search" },
  "validations": [],
  "requirements": []
}
]
```
## expected
```text
BeforeCompatible=True
Compatible=False|ready|none
Incompatible=True|incompatible|Incompatible database|hasReason=True
Missing=True|incompatible=False|unavailable|Unavailable transform|hasReason=True
MissingWorkspace=True
MissingWorkspaceStatusPreserved=True
RestoredWorkspace=True
MissingVisible=True
MissingDeleted=True|result=True
```
# Compose catalog delete removes dashboard transform
## scenario
```json
{ "operation": "catalog-delete" }
```
## workspace name
```json
"workspace-delete"
```
## target catalog
```json
{"targets":[{"id":"src","path":"src"}]}
```
## catalog settings
```json
{"parallelDegree":1}
```
## source file name
```json
"App.cs"
```
## catalog source
```csharp
class App { void M() { OldCall(); } }
```
## contract
```json
{
  "name": "Duplicate Friendly Name",
  "goal": "Replace OldCall with NewCall.",
  "scope": { "authority": "Search" },
  "validations": [],
  "requirements": []
}
```
## expected
```text
# Before delete
CatalogContainsTransform=True
StateDirectoryExists=True
DatabaseFileExists=True
# Delete confirmed
DryRun=False, Deleted=True, WouldDelete=True, CurrentStatus=Planned, Targets=0, ChangedFiles=0, Warning=This deletes saved Compose transform state only. It does not revert source file changes.
  Next: compose transform list --json
# After delete
CatalogContainsTransform=False
StateDirectoryExists=False
DatabaseFileExists=False
WorkspaceCount=1
TransformCount=0
ServiceListContainsTransform=False
```
# Compose catalog lists incompatible transform for cleanup
## scenario
```json
{ "operation": "catalog-incompatible" }
```
## workspace name
```json
"workspace-incompatible"
```
## target catalog
```json
{"targets":[{"id":"src","path":"src"}]}
```
## catalog settings
```json
{"parallelDegree":1}
```
## source file name
```json
"App.cs"
```
## catalog source
```csharp
class App { void M() { OldCall(); } }
```
## contract
```json
{
  "name": "Incompatible Friendly Name",
  "goal": "Replace OldCall with NewCall.",
  "scope": { "authority": "Search" },
  "validations": [],
  "requirements": []
}
```
## expected
```text
# Incompatible list
SummaryCount=3
IsIncompatible=True
Presentation=incompatible|Incompatible database|warning
ReadyToRun=False
Blocker=incompatible-transform-database
ForeignUnavailableIgnored=True
DirectIdError=TransformDatabaseSchemaIncompatibleException:Transform database `%DB%` uses an incompatible schema. Missing required table `issue_evidence_row_groundings`. Delete and recreate the transform state.
DirectNameError=TransformDatabaseSchemaIncompatibleException:Transform database `%DB%` uses an incompatible schema. Missing required table `issue_evidence_row_groundings`. Delete and recreate the transform state.
PrefixError=InvalidOperationException:Transform id prefix `<PREFIX>` is ambiguous.
DuplicateNameError=TransformNameConflictException:Transform `incompatible-friendly-name` already exists.
StrictLoadError=TransformStateIncompatibleException:Transform database `%DB%` uses an incompatible schema. Missing required table `issue_evidence_row_groundings`. Delete and recreate the transform state.
# Delete incompatible
DryRun=False, Deleted=True, WouldDelete=True, CurrentStatus=Planned, Targets=0, ChangedFiles=0, Warning=This deletes incompatible saved Compose transform state only. It does not revert source file changes.
  Next: compose transform list --json
# After delete
CatalogContainsTransform=False
StateDirectoryExists=False
DatabaseFileExists=False
```
# Compose catalog pending delete cleans sessions and retries failures
## scenario
```json
{ "operation": "pending-delete" }
```
## workspace name
```json
"workspace-pending-delete"
```
## target catalog
```json
{"targets":[{"id":"src","path":"src"}]}
```
## catalog settings
```json
{"parallelDegree":1}
```
## source file name
```json
"App.cs"
```
## catalog source
```csharp
class App { void M() { OldCall(); } }
```
## contract
```json
{
  "name": "Duplicate Friendly Name",
  "goal": "Replace OldCall with NewCall.",
  "scope": { "authority": "Search" },
  "validations": [],
  "requirements": []
}
```
## expected
```text
# Before cleanup
CatalogContainsTransform=False
PendingDeleteCount=1
PendingSessionCount=3
SessionConfigPreserved=True
StateDirectoryExists=True
DatabaseFileExists=True
# After failed cleanup
CatalogContainsTransform=False
PendingDeleteCount=1
PendingSessionCount=1
RetainedSession=session-retry|attempts=1|error=The session store is temporarily locked.
DeleteCalls=session-deleted,session-missing,session-retry
StateDirectoryExists=True
# After retry
CatalogContainsTransform=False
PendingDeleteCount=0
DeleteCalls=session-retry
StateDirectoryExists=False
DatabaseFileExists=False
ServiceListContainsTransform=False
```
# Compose catalog reconciles with transform state
## scenario
```json
{ "operation": "catalog-reconcile" }
```
## workspace name
```json
"workspace-reconcile"
```
## target catalog
```json
{"targets":[{"id":"src","path":"src"}]}
```
## catalog settings
```json
{"parallelDegree":1}
```
## source file name
```json
"App.cs"
```
## catalog source
```csharp
class App { void M() { OldCall(); } }
```
## contracts
```json
[
{
  "name": "Rehydrate catalog row",
  "goal": "Replace OldCall with NewCall.",
  "scope": { "authority": "Search" },
  "validations": [],
  "requirements": []
},
{
  "name": "Prune catalog row",
  "goal": "Replace OldCall with NewCall.",
  "scope": { "authority": "Search" },
  "validations": [],
  "requirements": []
}
]
```
## expected
```text
# Before reconcile
RehydrateCatalogRow=False
PruneCatalogRow=True
RehydrateStateExists=True
PruneStateExists=False
# After reconcile
RehydrateCatalogRow=True
PruneCatalogRow=False
SummaryContainsRehydrated=True
SummaryContainsPruned=False
TransformCount=1
```
# Compose catalog refreshes after transform run
## scenario
```json
{ "operation": "catalog-refresh" }
```
## workspace name
```json
"workspace-run-refresh"
```
## target catalog
```json
{"targets":[{"id":"src","path":"src"}]}
```
## catalog settings
```json
{"parallelDegree":1}
```
## source file name
```json
"App.cs"
```
## catalog source
```csharp
class App { void M() { OldCall(); } }
```
## contract
```json
{
  "name": "Catalog run refresh",
  "goal": "Replace OldCall with NewCall.",
  "scope": { "authority": "Search" },
  "validations": [],
  "requirements": []
}
```
## run responses
```json
{
  "fault":"Catalog refresh fault.",
  "passSummary":"Catalog refresh target completed.",
  "decisionReason":"Execution drained cleanly."
}
```
## selector
```json
"all"
```
## expected
```text
Before=Planned|completed=0/0|changed=0
DryRunUnchanged=True
After=Completed|completed=1/1|changed=0
TimestampsAdvanced=True
PreStartFailureUnchanged=True
Fault=Failed|ok=False|completed=0/1
```
# Compose catalog storage projection
## scenario
```json
{
  "operation": "catalog-storage",
  "preferenceKey": "dashboard.test",
  "preferenceValue": "true"
}
```
## contract
```json
{
  "name": "Duplicate Friendly Name",
  "goal": "Replace OldCall with NewCall.",
  "scope": {
    "authority": "Search"
  },
  "validations": [],
  "requirements": []
}
```
## legacy catalog sql
```sql
CREATE TABLE performance_runs (id TEXT PRIMARY KEY, started_at TEXT, last_measured_at TEXT);
CREATE TABLE performance_measurements (run_id TEXT, operation TEXT, measurement TEXT, unit TEXT, latest_value REAL, total_value REAL, maximum_value REAL, sample_count INTEGER, measured_at TEXT);
INSERT INTO performance_runs VALUES ('old-run', '2026-08-16T10:00:00Z', '2026-08-16T11:00:00Z');
INSERT INTO performance_measurements VALUES ('old-run', 'GET /test', 'Total', 'milliseconds', 20, 30, 20, 2, '2026-08-16T11:00:00Z');
```
## legacy catalog assertion
```sql
SELECT COUNT(*) FROM performance_measurements m JOIN performance_runs r ON r.id = m.run_id
WHERE m.latest_value = 20 AND m.total_value = 30 AND m.sample_count = 2 AND r.id = 'old-run';
```
## workspace names
```json
["workspace-a","workspace-b"]
```
## target catalog
```json
{"targets":[{"id":"src","path":"src"}]}
```
## catalog settings
```json
{"parallelDegree":1}
```
## source file name
```json
"App.cs"
```
## catalog source
```csharp
class App { void M() { OldCall(); } }
```
## expected
```text
# Root database schema
StorageMetadata=storage_product=compose,storage_version=1
Tables=storage_metadata,transform_sessions,transforms,user_preferences,workspaces
storage_metadata=key:TEXT,value:TEXT
workspaces=id:TEXT,workspace_root:TEXT,git_root:TEXT,git_common_directory:TEXT,branch:TEXT,head_commit:TEXT,default_branch:TEXT,primary_remote_name:TEXT,primary_remote_url:TEXT,display_name:TEXT,created_at:TEXT,updated_at:TEXT,last_seen_at:TEXT
transforms=id:TEXT,workspace_id:TEXT,name:TEXT,state_directory:TEXT,database_path:TEXT,current_status:TEXT,status_label:TEXT,status_tone:TEXT,target_count:INTEGER,completed_target_count:INTEGER,changed_file_count:INTEGER,created_at:TEXT,updated_at:TEXT,last_opened_at:TEXT,delete_pending_at:TEXT
transform_sessions=transform_id:TEXT,session_id:TEXT,config_directory:TEXT,created_at:TEXT,delete_pending_at:TEXT,delete_attempt_count:INTEGER,last_delete_error:TEXT
user_preferences=key:TEXT,value_json:TEXT,updated_at:TEXT
UserPreference=true
# Transform metadata
StorageMetadata=storage_product=compose,storage_version=1
TransformAIdVersion=7
TransformBIdVersion=7
IdsDistinct=True
NamesMatch=True
TransformAFlatPath=<data-root>/transforms/<transform-id>/transform.db
TransformBFlatPath=<data-root>/transforms/<transform-id>/transform.db
# Catalog rows
WorkspaceCount=2
TransformCount=2
Workspace=workspace-a|workspace-a|16
Workspace=workspace-b|workspace-b|16
Transform=duplicate-friendly-name|v7|workspace=16|db=<data-root>/transforms/<transform-id>/transform.db|status=Planned
Transform=duplicate-friendly-name|v7|workspace=16|db=<data-root>/transforms/<transform-id>/transform.db|status=Planned
LegacyCatalogCompatible=True
LegacyRowsPreserved=True
RemovedCatalogColumn=InvalidDataException:Compose root database `%ROOT-DB%` does not match Compose storage version `1`. Table `transforms` is missing required column(s): `delete_pending_at`. Recreate the Compose data root before using this build.
```
# Dashboard read snapshot and notifications
## scenario
```json
{
  "operation": "dashboard-snapshot",
  "fixtureSeed": "engine-workspace"
}
```
## events
```json
[
  {
    "kind": "dashboard.baseline",
    "agentId": "agent-dashboard-alpha",
    "summary": "Baseline projection event."
  },
  {
    "kind": "dashboard.race",
    "summary": "Committed after the projection read."
  },
  {
    "kind": "dashboard.notified",
    "summary": "Live append notification."
  },
  {
    "kind": "iteration.started",
    "iterationId": 77,
    "summary": "Insight projection is committed with its event."
  }
]
```
## facet template
```json
{
  "kind": "dashboard.facet",
  "targetId": "target",
  "category": "category",
  "severity": "severity",
  "summary": "Facet"
}
```
## page template
```json
{
  "kind": "dashboard.page",
  "summary": "Page event"
}
```
## invalidation events
```json
[
  {
    "sequence": 100,
    "kind": "contract.updated",
    "category": "contract"
  },
  {
    "sequence": 101,
    "kind": "iteration.started",
    "category": "execution"
  },
  {
    "sequence": 101,
    "kind": "iteration.completed",
    "category": "execution"
  },
  {
    "sequence": 101,
    "kind": "iteration.failed",
    "category": "execution"
  },
  {
    "sequence": 101,
    "kind": "iteration.issue.workset.completed",
    "category": "execution"
  }
]
```
## dashboard limits
```json
{"catchUp":1,"eventFacetValues":57,"pageEvents":120}
```
## event window query
```json
{"limit":25,"pageIndex":1}
```
## expected
```text
Baseline=1
BaselineAgent=agent-dashboard-alpha
Projection=1
SnapshotThrough=1
CommittedThrough=60
Atomic=True
CatchUpCount=1 CatchUpSequence=2
Notification=True
KindFacetCount=60
KindOtherCount=0
KindsTruncated=False
TargetFacetCount=57 Other=0 Truncated=False
CategoryFacetCount=1 Other=0 Truncated=False
SeverityFacetCount=1 Other=0 Truncated=False
ContractResources=contract,event-facets,events,evidence,health,status
InsightAtomic=True
ContainingPage=5 Contains=True
iteration.startedCatalog=True Review=True
iteration.completedCatalog=True Review=True
iteration.failedCatalog=True Review=True
iteration.issue.workset.completedCatalog=False Review=False
```
# Issue correlation dense scope measures true upper bound
## scenario
```json
{
  "operation": "issue-correlation-dense",
  "itemCount": 200,
  "broadIssueScope": true,
  "capturedAt": "2026-08-22T12:00:00Z"
}
```
## expected
```text
Mode=dense
Issues=200 Edits=200
PossiblePairs=40000
IndexedCandidates=40000
PersistedMatches=0
AmbiguousIssues=200
PersistedAmbiguities=200
PersistedCandidateCount=200
ProjectedRows=200
ProjectedStatus=ambiguous
StatusOnlySavePreservedAmbiguities=True
StaleAmbiguities=0
CandidateReduction=1x
AllIssuesAccountedFor=True
```
# Issue correlation range index scales without pair persistence
## scenario
```json
{
  "operation": "issue-correlation-scale",
  "itemCount": 200,
  "broadIssueScope": false,
  "capturedAt": "2026-08-22T12:00:00Z"
}
```
## expected
```text
Mode=sparse
Issues=200 Edits=200
PossiblePairs=40000
IndexedCandidates=200
PersistedMatches=200
AmbiguousIssues=0
PersistedAmbiguities=0
PersistedCandidateCount=none
ProjectedRows=200
ProjectedStatus=resolved
StaleAmbiguities=0
CandidateReduction=200x
AllIssuesAccountedFor=True
```
# Pattern evidence omits shared ambiguous target links
## scenario
```json
{
  "operation": "pattern-precision",
  "transformName": "pattern-precision",
  "branch": "feature/pattern-precision",
  "filePath": "precision.cs",
  "precisionPatternId": "shared-physical-occurrence",
  "precedencePatternId": "find-remains-with-ensure",
  "fixtureSeed": "engine-workspace"
}
```
## patterns
```json
[
  {
    "id": "shared-physical-occurrence",
    "title": "Do not persist ambiguous target links",
    "description": "Keep sibling sources unverified without associating the shared target to either source.",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "find": {
      "kind": "exact",
      "pattern": "old"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "new"
    }
  },
  {
    "id": "find-remains-with-ensure",
    "title": "Find remains when ensure is present",
    "description": "Prefer the conservative source-remains verdict when one source remains.",
    "patternRole": "expected-pattern",
    "operation": "replace",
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
## source initial
```csharp
public class Precision { public void Run() { /* old old Legacy */ } }
```
## source final
```csharp
public class Precision { public void Run() { /* new Legacy Current */ } }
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
-public class Precision { public void Run() { /* old old Legacy */ } }
+public class Precision { public void Run() { /* new Legacy Current */ } }
```
## expected
```text
# Pattern precision
Instances=2
Statuses=unverified:2
Reasons=ambiguous-attribution:2
PersistedOccurrences=2
PhysicalOccurrences=2
CanonicalOccurrenceIds=2
SharedOccurrenceIds=0
SharedInstanceLinks=0
DuplicateInstanceLinks=0
OuterMatches=2
FactEdges=2
Precedence=find-remains-with-ensure statuses=unverified:1 reasons=ambiguous-attribution:1
```
# Pattern target isolation preserves occurrence and read models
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
# Pattern target isolation
Targets=alpha,beta
Instances=alpha:1,beta:1
PhysicalFactsIdentical=True
OccurrenceIdsDisjoint=True
ShapeTargets=alpha,beta
ShapeBindings=alpha:2,beta:2
ShapeBindingsIsolated=True
SnapshotInstances=alpha:7,beta:7
OutcomeInstances=alpha:7,beta:7
SnapshotsConsistent=True
OutcomesConsistent=True
Ambiguous=instances=2 statuses=unverified:2 reasons=ambiguous-attribution:2 occurrences=2 physical=2 edges=2 outerAllTargets=4 sharedOccurrenceIds=0 duplicateInstanceLinks=0 occurrenceIdsCanonical=True canonicalTargetIdsUnique=True factEdgesDeduplicated=True
Ordinal=instances=2 statuses=resolved:2 reasons=expected-produced:2 occurrences=4 physical=4 edges=4 outerAllTargets=8 sharedOccurrenceIds=0 duplicateInstanceLinks=0 occurrenceIdsCanonical=True canonicalTargetIdsUnique=True factEdgesDeduplicated=True
Remainder=instances=2 statuses=unverified:2 reasons=ambiguous-attribution:2 occurrences=2 physical=2 edges=1 outerAllTargets=4 sharedOccurrenceIds=0 duplicateInstanceLinks=0 occurrenceIdsCanonical=True canonicalTargetIdsUnique=True factEdgesDeduplicated=True
```
# Precise issue correlation uses normalized change facts
## scenario
```json
{
  "operation": "issue-correlation-precision",
  "pivIssueId": "piv-token-paste",
  "pivToken": "##",
  "pivWorkspaceContextLine": 2
}
```
## file evidence
```json
{
  "captureId": "precision-file-capture",
  "source": "workspace-diff",
  "status": "captured",
  "capturedAt": "2026-08-21T12:00:00Z"
}
```
## issue evidence
```json
{
  "captureId": "precision-issue-capture",
  "issueCaptureId": "precision-issues",
  "source": "test",
  "status": "captured",
  "rows": [
    {
      "ordinal": 0,
      "issueCaptureId": "precision-issues",
      "issueRowOrdinal": 0,
      "issueId": "macro-boundary",
      "fingerprint": "fingerprint-macro-boundary",
      "filePath": "macro.c",
      "startLine": 1,
      "startColumn": 50,
      "endLine": 1,
      "endColumn": 52,
      "code": "TEST",
      "status": "resolved",
      "evidenceKind": "diff",
      "certainty": "verified",
      "reason": "precision correlation regression"
    },
    {
      "ordinal": 1,
      "issueCaptureId": "precision-issues",
      "issueRowOrdinal": 1,
      "issueId": "split-macro-boundary",
      "fingerprint": "fingerprint-split-macro-boundary",
      "filePath": "split-macro.c",
      "startLine": 2,
      "startColumn": 20,
      "endLine": 2,
      "endColumn": 22,
      "code": "TEST",
      "status": "resolved",
      "evidenceKind": "diff",
      "certainty": "verified",
      "reason": "precision correlation regression"
    },
    {
      "ordinal": 2,
      "issueCaptureId": "precision-issues",
      "issueRowOrdinal": 2,
      "issueId": "blank-distance",
      "fingerprint": "fingerprint-blank-distance",
      "filePath": "blank.c",
      "startLine": 3,
      "startColumn": 9,
      "endLine": 3,
      "endColumn": 13,
      "code": "TEST",
      "status": "resolved",
      "evidenceKind": "diff",
      "certainty": "verified",
      "reason": "precision correlation regression"
    },
    {
      "ordinal": 3,
      "issueCaptureId": "precision-issues",
      "issueRowOrdinal": 3,
      "issueId": "match-arm",
      "fingerprint": "fingerprint-match-arm",
      "filePath": "match.rs",
      "startLine": 8,
      "startColumn": 15,
      "endLine": 8,
      "code": "TEST",
      "status": "resolved",
      "evidenceKind": "diff",
      "certainty": "verified",
      "reason": "precision correlation regression"
    },
    {
      "ordinal": 4,
      "issueCaptureId": "precision-issues",
      "issueRowOrdinal": 4,
      "issueId": "opaque-insertion",
      "fingerprint": "fingerprint-opaque-insertion",
      "filePath": "opaque-insertion.c",
      "startLine": 2,
      "startColumn": 10,
      "endLine": 2,
      "code": "TEST",
      "status": "resolved",
      "evidenceKind": "diff",
      "certainty": "verified",
      "reason": "precision correlation regression"
    },
    {
      "ordinal": 5,
      "issueCaptureId": "precision-issues",
      "issueRowOrdinal": 5,
      "issueId": "same-line",
      "fingerprint": "fingerprint-same-line",
      "filePath": "same-line.cs",
      "startLine": 5,
      "startColumn": 20,
      "endLine": 5,
      "endColumn": 27,
      "code": "TEST",
      "status": "resolved",
      "evidenceKind": "diff",
      "certainty": "verified",
      "reason": "precision correlation regression"
    },
    {
      "ordinal": 6,
      "issueCaptureId": "precision-issues",
      "issueRowOrdinal": 6,
      "issueId": "inline-insertion",
      "fingerprint": "fingerprint-inline-insertion",
      "filePath": "inline.cs",
      "startLine": 5,
      "startColumn": 9,
      "endLine": 5,
      "endColumn": 12,
      "code": "TEST",
      "status": "resolved",
      "evidenceKind": "diff",
      "certainty": "verified",
      "reason": "precision correlation regression"
    },
    {
      "ordinal": 7,
      "issueCaptureId": "precision-issues",
      "issueRowOrdinal": 7,
      "issueId": "unsupported",
      "fingerprint": "fingerprint-unsupported",
      "filePath": "unsupported.unknown",
      "startLine": 1,
      "startColumn": 1,
      "endLine": 1,
      "endColumn": 4,
      "code": "TEST",
      "status": "resolved",
      "evidenceKind": "diff",
      "certainty": "verified",
      "reason": "precision correlation regression"
    },
    {
      "ordinal": 8,
      "issueCaptureId": "precision-issues",
      "issueRowOrdinal": 8,
      "issueId": "piv-token-paste",
      "fingerprint": "fingerprint-piv-token-paste",
      "filePath": "piv-reconstruction.cpp",
      "startLine": 1,
      "startColumn": 43,
      "endLine": 1,
      "endColumn": 45,
      "code": "TEST",
      "status": "resolved",
      "evidenceKind": "diff",
      "certainty": "verified",
      "reason": "PIV reconstruction with mismatched context whitespace"
    }
  ]
}
```
## before macro.c
```c
#define LOG_FORMAT(Message, ...) printf(Message, ## __VA_ARGS__)
```
## file macro.c
```c
#define LOG_FORMAT(Message, ...) printf(Message, __VA_ARGS__)
```
## diff macro.c
```diff
diff --git a/macro.c b/macro.c
--- a/macro.c
+++ b/macro.c
@@ -1 +1 @@
-#define LOG_FORMAT(Message, ...) printf(Message, ## __VA_ARGS__)
+#define LOG_FORMAT(Message, ...) printf(Message, __VA_ARGS__)
```
## before split-macro.c
```c
#define LOG_BOTH(Message, ...) \
    first(Message, ## __VA_ARGS__); \
    keep(); \
    second(Message, ## __VA_ARGS__)
```
## file split-macro.c
```c
#define LOG_BOTH(Message, ...) \
    first(Message, __VA_ARGS__); \
    keep(); \
    second(Message, __VA_ARGS__)
```
## diff split-macro.c
```diff
diff --git a/split-macro.c b/split-macro.c
--- a/split-macro.c
+++ b/split-macro.c
@@ -1,4 +1,4 @@
 #define LOG_BOTH(Message, ...) \
-    first(Message, ## __VA_ARGS__); \
+    first(Message, __VA_ARGS__); \
     keep(); \
-    second(Message, ## __VA_ARGS__)
+    second(Message, __VA_ARGS__)
```
## before blank.c
```c
#define DRIVER() \
    do { \
        work(); \
    } while (0)

int tail;
```
## file blank.c
```c
#define DRIVER() \
    do { \
        work(); \
    } while (0)
int tail;
```
## diff blank.c
```diff
diff --git a/blank.c b/blank.c
--- a/blank.c
+++ b/blank.c
@@ -1,6 +1,5 @@
 #define DRIVER() \
     do { \
         work(); \
     } while (0)
-
 int tail;
```
## before match.rs
```rust
enum EventLevel {
    Error,
    Critical,
}

impl EventLevel {
    fn as_str(&self) -> &'static str {
        match self {
            EventLevel::Error => "error",
        }
    }
}
```
## file match.rs
```rust
enum EventLevel {
    Error,
    Critical,
}

impl EventLevel {
    fn as_str(&self) -> &'static str {
        match self {
            EventLevel::Error => "error",
            EventLevel::Critical => "critical",
        }
    }
}
```
## diff match.rs
```diff
diff --git a/match.rs b/match.rs
--- a/match.rs
+++ b/match.rs
@@ -7,6 +7,7 @@
     fn as_str(&self) -> &'static str {
         match self {
             EventLevel::Error => "error",
+            EventLevel::Critical => "critical",
         }
     }
 }
```
## before opaque-insertion.c
```c
#define WRAP_BOTH(first, second) \
    emit(_T(first)); \
    keep(); \
    emit(_T(second))
```
## file opaque-insertion.c
```c
#define WRAP_BOTH(first, second) \
    emit(_T("" first)); \
    keep(); \
    emit(_T("" second))
```
## diff opaque-insertion.c
```diff
diff --git a/opaque-insertion.c b/opaque-insertion.c
--- a/opaque-insertion.c
+++ b/opaque-insertion.c
@@ -1,4 +1,4 @@
 #define WRAP_BOTH(first, second) \
-    emit(_T(first)); \
+    emit(_T("" first)); \
     keep(); \
-    emit(_T(second))
+    emit(_T("" second))
```
## before same-line.cs
```csharp
class Sample
{
    void Apply()
    {
        var left = OldCall(); var right = Keep();
    }
}
```
## file same-line.cs
```csharp
class Sample
{
    void Apply()
    {
        var left = OldCall(); var right = Changed();
    }
}
```
## diff same-line.cs
```diff
diff --git a/same-line.cs b/same-line.cs
--- a/same-line.cs
+++ b/same-line.cs
@@ -3,5 +3,5 @@
     void Apply()
     {
-        var left = OldCall(); var right = Keep();
+        var left = OldCall(); var right = Changed();
     }
 }
```
## before inline.cs
```csharp
class Sample
{
    void Apply()
    {
        Run(value);
    }
}
```
## file inline.cs
```csharp
class Sample
{
    void Apply()
    {
        Run(prefix, value, context);
    }
}
```
## diff inline.cs
```diff
diff --git a/inline.cs b/inline.cs
--- a/inline.cs
+++ b/inline.cs
@@ -3,5 +3,5 @@
     void Apply()
     {
-        Run(value);
+        Run(prefix, value, context);
     }
 }
```
## before unsupported.unknown
```text
old
```
## file unsupported.unknown
```text
new
```
## diff unsupported.unknown
```diff
diff --git a/unsupported.unknown b/unsupported.unknown
--- a/unsupported.unknown
+++ b/unsupported.unknown
@@ -1 +1 @@
-old
+new
```
## before piv-reconstruction.cpp
```cpp
#define TRACE_LINE(Message) Trace(Message ## "Line %d")
#define KEEP_CONTEXT() KeepContext()
```
## file piv-reconstruction.cpp
```cpp
#define TRACE_LINE(Message) Trace(Message "Line %d")
#define KEEP_CONTEXT() KeepContext()
```
## piv current context suffix
```json
"\u0020\u0020"
```
## diff piv-reconstruction.cpp
```diff
diff --git a/piv-reconstruction.cpp b/piv-reconstruction.cpp
--- a/piv-reconstruction.cpp
+++ b/piv-reconstruction.cpp
@@ -1,2 +1,2 @@
-#define TRACE_LINE(Message) Trace(Message ## "Line %d")
+#define TRACE_LINE(Message) Trace(Message "Line %d")
 #define KEEP_CONTEXT() KeepContext()
```
## next capture
```json
{
  "captureId":"precision-file-capture-next",
  "capturedAt":"2026-08-21T12:01:00Z"
}
```
## pass updates
```json
[
  {
    "observedAt": "2026-08-21T12:00:01Z",
    "hadChanges": true,
    "passSummary": "Captured precise issue-correlation cases."
  },
  {
    "observedAt": "2026-08-21T12:01:01Z",
    "hadChanges": true,
    "passSummary": "Captured a newer diff revision before reclassification."
  }
]
```
## expected
```text
inline.cs: issue=inline-insertion state=overlap method=change-fact-correlation selected=yes fact=insert:identifier:syntactic
macro.c: issue=macro-boundary state=overlap method=change-fact-correlation selected=yes fact=delete:operator:lexical
match.rs: issue=match-arm state=overlap method=change-fact-correlation selected=yes fact=insert:identifier:syntactic
opaque-insertion.c: issue=opaque-insertion state=overlap method=change-fact-correlation selected=yes fact=insert:literal:lexical
split-macro.c: issue=split-macro-boundary state=overlap method=change-fact-correlation selected=yes fact=delete:operator:lexical
# Change facts
  inline.cs:0 insert:whitespace:lexical old=none new=5:20..5:21 anchor=5:1 owner=none>none
  inline.cs:1 insert:whitespace:lexical old=none new=5:27..5:28 anchor=5:1 owner=none>none
  inline.cs:2 insert:identifier:syntactic old=none new=5:13..5:19 anchor=5:13 owner=none>argument
  inline.cs:3 insert:delimiter:syntactic old=none new=5:19..5:20 anchor=5:13 owner=none>argument_list
  inline.cs:4 insert:delimiter:syntactic old=none new=5:26..5:27 anchor=5:18 owner=none>argument_list
  inline.cs:5 insert:identifier:syntactic old=none new=5:28..5:35 anchor=5:18 owner=none>argument
  macro.c:0 delete:operator:lexical old=1:50..1:52 new=none anchor=none owner=preproc_arg>none
  macro.c:1 delete:whitespace:lexical old=1:52..1:53 new=none anchor=none owner=none>none
  match.rs:0 insert:identifier:syntactic old=none new=10:13..10:23 anchor=10:1 owner=none>scoped_identifier
  match.rs:1 insert:operator:syntactic old=none new=10:23..10:25 anchor=10:1 owner=none>scoped_identifier
  match.rs:2 insert:identifier:syntactic old=none new=10:25..10:33 anchor=10:1 owner=none>scoped_identifier
  match.rs:3 insert:operator:syntactic old=none new=10:34..10:36 anchor=10:1 owner=none>match_arm
  match.rs:4 insert:literal:syntactic old=none new=10:38..10:46 anchor=10:1 owner=none>string_literal
  match.rs:5 insert:delimiter:syntactic old=none new=10:47..10:48 anchor=10:1 owner=none>match_arm
  opaque-insertion.c:0 insert:whitespace:lexical old=none new=2:15..2:16 anchor=2:1 owner=none>none
  opaque-insertion.c:1 insert:literal:lexical old=none new=2:13..2:15 anchor=2:13 owner=none>preproc_arg
  opaque-insertion.c:0 insert:whitespace:lexical old=none new=4:15..4:16 anchor=4:1 owner=none>none
  opaque-insertion.c:1 insert:literal:lexical old=none new=4:13..4:15 anchor=4:13 owner=none>preproc_arg
  same-line.cs:0 replace:identifier:syntactic old=5:43..5:47 new=5:43..5:50 anchor=none owner=invocation_expression>invocation_expression
  split-macro.c:0 delete:operator:lexical old=2:20..2:22 new=none anchor=none owner=preproc_arg>none
  split-macro.c:1 delete:whitespace:lexical old=2:22..2:23 new=none anchor=none owner=none>none
  split-macro.c:0 delete:operator:lexical old=4:21..4:23 new=none anchor=none owner=preproc_arg>none
  split-macro.c:1 delete:whitespace:lexical old=4:23..4:24 new=none anchor=none owner=none>none
  unsupported.unknown:0 replace:identifier:diff old=1:1..1:4 new=1:1..1:4 anchor=none owner=none>none
# Shape roles
  macro.c: diff-after,diff-before
  split-macro.c: diff-after,diff-before
  blank.c: none
  match.rs: diff-after
  opaque-insertion.c: diff-after,diff-before
  same-line.cs: diff-after,diff-before
  inline.cs: diff-after,diff-before
  unsupported.unknown: diff-after,diff-before
NonAuthoritativeMethodIssueEdges=0
# Change fact API
  index=24 detail=6 correlations=0 evidence=18
# Positive issue edges
  inline.cs: issue=inline-insertion side=new method=change-fact-correlation fact=insert:identifier:syntactic
  macro.c: issue=macro-boundary side=old method=change-fact-correlation fact=delete:operator:lexical
  match.rs: issue=match-arm side=new method=change-fact-correlation fact=insert:identifier:syntactic
  opaque-insertion.c: issue=opaque-insertion side=new method=change-fact-correlation fact=insert:literal:lexical
  split-macro.c: issue=split-macro-boundary side=old method=change-fact-correlation fact=delete:operator:lexical
# PIV reconstruction regression
  materialized=True shapes=diff-after,diff-before deleteOperatorFacts=1 token=## oldIssueEdges=1 passed=True
# Stale fact projection
  index=0 detail=0 evidence=0 edges=0
```
# Transform correlation uses normalized source of truth
## scenario
```json
{ "operation": "correlation-source-truth" }
```
## goal
```json
"Confirm manually persisted shape bindings do not create correlation rows."
```
## target catalog
```json
{"targets":[{"id":"target","path":"target"}]}
```
## patterns
```json
[
  {"id":"pattern-a","patternRole":"expected-pattern","operation":"replace","title":"Pattern A","description":"Pattern A.","find":{"kind":"exact","pattern":"OldCall();"},"ensure":{"kind":"exact","pattern":"NewCall();"}},
  {"id":"pattern-b","patternRole":"expected-pattern","operation":"delete","title":"Pattern B","description":"Pattern B.","find":{"kind":"exact","pattern":"OtherCall();"}}
]
```
## issue captures
```json
[{
  "captureId":"issue-capture","issueImportId":"issues","importer":"csv",
  "source":"issues.csv","sourceDigest":"digest","status":"captured",
  "capturedAt":"2026-06-18T11:59:59Z"
}]
```
## target pass
```json
{"observedAt":"2026-06-18T12:00:00Z","changedFiles":[],"hadChanges":false,"passSummary":"Prepared source-of-truth audit state."}
```
## code shape subjects
```json
[
  {"subjectHash":"hash-issue-a","language":"csharp"},
  {"subjectHash":"hash-pattern-a","language":"csharp"},
  {"subjectHash":"hash-pattern-b","language":"csharp"},
  {"subjectHash":"hash-pattern-ensure","language":"csharp"},
  {"subjectHash":"hash-diff-a","language":"csharp"},
  {"subjectHash":"hash-diff-b","language":"csharp"},
  {"subjectHash":"hash-diff-after","language":"csharp"}
]
```
## code shape rows
```json
[
  {"subjectHash":"hash-issue-a","name":"concrete","key":"concrete-a","representation":"OldCall ( ) ;"},
  {"subjectHash":"hash-pattern-a","name":"concrete","key":"concrete-a","representation":"OldCall ( ) ;"},
  {"subjectHash":"hash-pattern-b","name":"concrete","key":"concrete-b","representation":"OtherCall ( ) ;"},
  {"subjectHash":"hash-pattern-ensure","name":"concrete","key":"concrete-new","representation":"NewCall ( ) ;"},
  {"subjectHash":"hash-diff-a","name":"concrete","key":"concrete-a","representation":"OldCall ( ) ;"},
  {"subjectHash":"hash-diff-b","name":"concrete","key":"concrete-c","representation":"ThirdCall ( ) ;"},
  {"subjectHash":"hash-diff-after","name":"concrete","key":"concrete-new","representation":"NewCall ( ) ;"}
]
```
## code shape bindings
```json
[
  {"role":"issue-location","sourceId":"issue-capture","sourceOrdinal":1,"scope":null,"subjectHash":"hash-issue-a"},
  {"role":"pattern-find","sourceId":"pattern-a","sourceOrdinal":0,"scope":null,"subjectHash":"hash-pattern-a"},
  {"role":"pattern-find","sourceId":"pattern-b","sourceOrdinal":0,"scope":null,"subjectHash":"hash-pattern-b"},
  {"role":"pattern-ensure","sourceId":"pattern-a","sourceOrdinal":0,"scope":null,"subjectHash":"hash-pattern-ensure"},
  {"role":"diff-before","sourceId":"runtime","sourceOrdinal":1,"scope":null,"subjectHash":"hash-diff-a"},
  {"role":"diff-before","sourceId":"runtime","sourceOrdinal":2,"scope":null,"subjectHash":"hash-diff-b"},
  {"role":"diff-after","sourceId":"runtime","sourceOrdinal":1,"scope":null,"subjectHash":"hash-diff-after"}
]
```
## expected
```text
PersistedSubjects=7
PersistedBindings=7
CorrelationEdges=0
DerivedRelations=0
```
# Transform database decision tags and batched snapshots
## scenario
```json
{
  "operation": "decision-tags",
  "fixtureSeed": "service-contract-blocked"
}
```
## decision updates
```json
[
  {
    "decision": 3,
    "reason": "Execution drained cleanly.",
    "tags": ["should-clear"]
  },
  {
    "decision": 1,
    "reason": "Need package mapping.",
    "tags": ["package-map", "manual-review"]
  }
]
```
## validation observations
```json
[
  {
    "validationId": "historical-check",
    "name": "Historical validation",
    "contractCommand": "dotnet historical",
    "actualCommand": "dotnet historical --target alpha",
    "normalizedCommand": "dotnet historical",
    "matchMethod": "normalized",
    "status": "failed",
    "exitCode": 7,
    "startedAt": "2026-08-06T12:00:00Z",
    "completedAt": "2026-08-06T12:00:01Z",
    "durationMs": 1000,
    "outputPath": "validation-output/historical-check.log",
    "captureSource": "test"
  },
  {
    "validationId": "observed-check",
    "name": "Observed validation",
    "contractCommand": "dotnet observed",
    "actualCommand": "dotnet observed --target alpha",
    "normalizedCommand": "dotnet observed",
    "matchMethod": "exact",
    "status": "passed",
    "exitCode": 0,
    "startedAt": "2026-08-06T12:02:00Z",
    "completedAt": "2026-08-06T12:02:01Z",
    "durationMs": 1000,
    "output": "Observed validation passed.",
    "captureSource": "test"
  },
  {
    "validationId": "observed-review",
    "name": "Observed review validation",
    "contractCommand": "dotnet observed review",
    "actualCommand": "dotnet observed review --target alpha",
    "normalizedCommand": "dotnet observed review",
    "matchMethod": "exact",
    "status": "failed",
    "exitCode": 23,
    "startedAt": "2026-08-06T12:03:00Z",
    "completedAt": "2026-08-06T12:03:01Z",
    "durationMs": 1000,
    "output": "Observed review validation failed.",
    "captureSource": "test"
  }
]
```
## target pass
```json
{
  "observedAt": "2026-08-06T12:01:00Z",
  "hadChanges": true,
  "passSummary": "Advanced the target source revision."
}
```
## validation index
```json
{
  "sourceRevision": 3,
  "summaryValidationId": "build",
  "results": [
    { "sourceRevision": 2, "validationId": "stale-only", "contractCommand": "dotnet test", "command": "stale" },
    { "sourceRevision": 3, "validationId": "build", "contractCommand": "id-contract", "command": "id-command" },
    { "sourceRevision": 3, "validationId": "middle", "contractCommand": "DOTNET TEST", "command": "middle-command" },
    { "sourceRevision": 3, "validationId": "zzz-command", "contractCommand": "command-contract", "command": "dotnet test" },
    { "sourceRevision": 3, "validationId": null, "contractCommand": "null-id-contract", "command": "null-id-command" },
    { "sourceRevision": 3, "validationId": "null-contract", "contractCommand": null, "command": "null-contract-command" },
    { "sourceRevision": 3, "validationId": "null-command", "contractCommand": "null-command-contract", "command": null },
    { "sourceRevision": 3, "validationId": "", "contractCommand": "empty-id-contract", "command": "empty-id-command" },
    { "sourceRevision": 3, "validationId": "empty-contract", "contractCommand": "", "command": "empty-contract-command" }
  ],
  "queries": [
    { "validationId": "BUILD", "command": "dotnet test" },
    { "validationId": "build", "command": "unmatched" },
    { "validationId": "missing", "command": "DOTNET TEST" },
    { "validationId": null, "command": null },
    { "validationId": "missing", "command": null },
    { "validationId": "", "command": "unmatched" },
    { "validationId": "missing", "command": "" },
    { "validationId": "stale-only", "command": "stale" },
    { "validationId": "missing", "command": "missing" }
  ]
}
```
## expected
```text
# Decision tags
InitialBlocked=Status:Blocked,Decision:Blocked,CompletedAt:no
AfterDone=Status:Completed,Decision:Done,CompletedAt:no
AfterBlockedAgain=Status:Blocked,Decision:Blocked,CompletedAt:no
# Batched snapshots
alpha-api=Batch:Status:Blocked,Decision:Blocked,Changes:1,Validations:1 Single:Status:Blocked,Decision:Blocked,Changes:1,Validations:1 Match:True
beta-worker=Batch:Status:Completed,Decision:Done,Changes:1,Validations:1 Single:Status:Completed,Decision:Done,Changes:1,Validations:1 Match:True
gamma-api=Batch:Status:Completed,Decision:Done,Changes:1,Validations:1 Single:Status:Completed,Decision:Done,Changes:1,Validations:1 Match:True
ValidationProjection[alpha-api]=Execution:True,Source:True,Results:True
ValidationProjection[beta-worker]=Execution:True,Source:True,Results:True
ValidationProjection[gamma-api]=Execution:True,Source:True,Results:True
ValidationHistory=Historical:True,Observed:True
FocusedValidation=Count:1,MatchesBatch:True
CurrentValidationIndex=BUILD/dotnet test:True,build/unmatched:True,missing/DOTNET TEST:True,<null>/<null>:True,missing/<null>:True,/unmatched:True,missing/:True,stale-only/stale:True,missing/missing:True;SerializedCurrentResultHidden:True
ReviewFindingMetadata=Contract:dotnet observed review,Executed:dotnet observed review --target alpha,Exit:23,OutputPreserved:True
ReviewValidationDetail=Operation:review.node,Targets:1,Results:1,Preview:Observed review validation failed.
ReviewFindingMissingOutput=Unavailable:True,Path:none,RevisionChanged:True,Recreated:False
```
# Transform database hybrid claim health
## scenario
```json
{
  "operation": "hybrid-claim",
  "fixtureSeed": "queue-service"
}
```
## claim configuration
```json
{"parallelDegree":"2","selector":"all","terminalTargetCount":"2","terminalFailureReason":"Terminal failure before stale detection.","statusWorker":"status"}
```
## workers
```json
["worker-a","worker-b","worker-after-stale","terminal-worker","terminal-second"]
```
## expired completion submission
```json
{"submissionId":"expired","summary":"Expired should not complete.","validation":{"passed":true,"summary":"Should not run."}}
```
## expected
```text
# Claim health
First=Run:1,Status:claimed,Attempt:1,Version:2,ClaimedBy:worker-a,HasToken:True,HasLease:True,HasHeartbeat:True
Second=Run:1,Status:claimed,Attempt:1,Version:2,ClaimedBy:worker-b,HasToken:True,HasLease:True,HasHeartbeat:True
BeforeStale=Active:2,Stale:0,Persisted:2
AfterStale=Active:1,Stale:1,Persisted:2
ClaimAfterStale=Ok:True,State:running,Version:4,Available:0,Pending:0,Claimed:3,Done:2,Blocked:0,Failed:0,Active:2,Stale:1,Target:gamma-api,Claim:item_gamma-api,Diagnostics:stale-claims
TerminalStaleQueue=Ok:True,State:running,Version:4,Available:1,Pending:1,Claimed:1,Done:2,Blocked:0,Failed:1,Active:0,Stale:1,Target:none,Claim:none,Diagnostics:stale-claims
TerminalTransformStatus=State:running,Failed:1,Claimed:1,Stale:1,Active:0
CompleteExpiredClaim=UnauthorizedAccessException:Queue item `item_beta-worker` claim lease has expired.
```
# Transform database normalized rows drive read models
## scenario
```json
{
  "operation": "normalized-read-models",
  "fixtureSeed": "queue-service"
}
```
## normalized configuration
```json
{
  "parallelDegree":"1","selector":"all","worker":"normalized-worker","statusWorker":"status",
  "stateTarget":"beta-worker","evidenceTarget":"gamma-api","changedFile":"gamma.cs"
}
```
## target status row
```json
{"status":"Blocked","decision":"Blocked"}
```
## target status tags
```json
["normalized-row"]
```
## target pass
```json
{"observedAt":"2026-05-23T12:00:00Z","hadChanges":true,"passSummary":"Normalized evidence pass."}
```
## validation observation
```json
{
  "name":"dotnet test","actualCommand":"dotnet test","normalizedCommand":"dotnet test","matchMethod":"exact",
  "status":"passed","exitCode":0,"startedAt":"2026-05-23T12:00:00Z","completedAt":"2026-05-23T12:00:00Z",
  "durationMs":0,"output":"Passed","captureSource":"test"
}
```
## pattern instances
```json
[
  {
    "instanceId":"normalized-resolved",
    "patternId":"old-call",
    "status":"resolved",
    "reason":"expected-produced",
    "filePath":"gamma.cs",
    "editKey":null,
    "occurrences":[
      {
        "occurrenceId":"normalized-resolved-target",
        "patternId":"old-call",
        "formName":"ensure",
        "formRole":"target",
        "side":"new",
        "filePath":"gamma.cs",
        "startLine":1,
        "startColumn":1,
        "endLine":1,
        "endColumn":10,
        "editKey":null,
        "selectedFactId":null
      }
    ]
  },
  {
    "instanceId":"normalized-unresolved",
    "patternId":"old-call",
    "status":"unresolved",
    "reason":"expected-missing",
    "filePath":"gamma.cs",
    "editKey":null,
    "occurrences":[]
  }
]
```
## pattern occurrence shapes
```json
{
  "normalized-resolved-target": {
    "language": "csharp",
    "shapes": [
      {
        "name": "concrete",
        "key": "new-call",
        "representation": "NewCall()"
      }
    ]
  }
}
```
## issue evidence capture
```json
{
  "captureId":"target-outcome-issue-evidence","issueCaptureId":"target-outcome-issues","source":"test","status":"captured","capturedAt":"2026-05-23T12:00:01Z",
  "rows":[
    {"ordinal":0,"issueCaptureId":"target-outcome-issues","issueRowOrdinal":0,"fingerprint":"shared-fingerprint","filePath":"gamma.cs","startLine":1,"endLine":1,"message":"Resolved message","status":"resolved","evidenceKind":"diff","certainty":"verified","reason":"resolved"},
    {"ordinal":1,"issueCaptureId":"target-outcome-issues","issueRowOrdinal":1,"fingerprint":"shared-fingerprint","filePath":"gamma.cs","startLine":1,"endLine":1,"message":"Unresolved message","status":"unresolved","evidenceKind":"none","certainty":"unverified","reason":"unresolved"}
  ]
}
```
## expected
```text
# Normalized rows drive read models
LoadedQueuePending=2
LoadedQueueClaimed=1
LoadedClaimAttempt=1
QueueStatusClaimed=1
TargetRow=blocked:Blocked:["normalized-row"]
TargetStatus=Blocked
TargetDecision=Blocked
TargetTags=normalized-row
EvidencePassSummary=Normalized evidence pass.
EvidenceChangedFiles=1
EvidenceValidations=1
EvidencePatternInstances=2
EvidencePatternStatuses=resolved:1,unresolved:1
PatternReadModelsEquivalent=True
OutcomeEquivalent=True
OutcomeValidationOutputLoaded=False
OutcomeIssues=1/1/0
EvidenceLatestRevision=2
EvidenceHistoryRows=2
```
# Transform database queue claim ownership
## scenario
```json
{
  "operation": "queue-claim",
  "fixtureSeed": "queue-service"
}
```
## queue configuration
```json
{"parallelDegree":"1","selector":"all","worker":"worker-a","target":"alpha-api","renamedTransform":"queue-contract-renamed"}
```
## stale target pass
```json
{"observedAt":"2026-08-06T12:00:00Z","passSummary":"Stale target write should preserve renamed root metadata."}
```
## completion submission
```json
{
  "submissionId":"ownership-alpha","summary":"Alpha completed after stale root save.",
  "changedFiles":[{"path":"alpha.cs","changeType":"Modified"}],
  "validation":{"passed":true,"summary":"Alpha validation passed."}
}
```
## expected
```text
# Queue ownership
Before=Run:1,Status:claimed,Attempt:1,Version:2,ClaimedBy:worker-a,HasToken:True,HasLease:True,HasHeartbeat:True
RootNameAfterStaleWrites=queue-contract-renamed
AfterRootSave=Run:1,Status:claimed,Attempt:1,Version:2,ClaimedBy:worker-a,HasToken:True,HasLease:True,HasHeartbeat:True
AfterComplete=Run:1,Status:done,Attempt:1,Version:3,ClaimedBy:none,HasToken:False,HasLease:False,HasHeartbeat:False
Summary=Done:3,Claimed:0,Pending:2
```
# Transform database queue contention and command rejections
## scenario
```json
{
  "operation": "queue-contention"
}
```
## goal
```json
"Replace OldCall with NewCall through overlapping queue boundaries."
```
## file alpha-api/alpha.cs
```csharp
public class Alpha { void M() { OldCall(); } }
```
## file alpha-api/nested-beta/beta.cs
```csharp
public class Beta { void M() { OldCall(); } }
```
## target catalog
```json
{"targets":[
  {"id":"alpha-api","path":"alpha-api","writeBoundary":"src/**"},
  {"id":"beta-worker","path":"alpha-api/nested-beta"}
]}
```
## patterns
```json
[{"id":"old-call","patternRole":"expected-pattern","operation":"replace","title":"Replace OldCall invocations","description":"Replace OldCall() with NewCall().","find":{"kind":"regex","pattern":"OldCall\\s*\\(","example":"OldCall();"},"ensure":{"kind":"exact","pattern":"NewCall();"}}]
```
## contract
```json
{
  "name":"queue-boundary-contract","goal":"Replace OldCall with NewCall through overlapping queue boundaries.","scope":{"authority":"Search"},
  "validations":[{"id":"build","description":"Builds the workspace before queue boundary processing.","command":"dotnet build"}],
  "requirements":[{"id":"old-calls-replaced","description":"OldCall invocations are replaced with NewCall."}]
}
```
## settings
```json
{"parallelDegree":2}
```
## queue configuration
```json
{"parallelDegree":"2","selector":"all","transformName":"queue-boundary-contract","wrongToken":"wrong-token","alphaTarget":"alpha-api","doneFailureReason":"Should not fail after done."}
```
## workers
```json
["worker-alpha","worker-beta"]
```
## completion submissions
```json
[
  {"submissionId":"boundary-alpha-outside","summary":"Should reject changed file outside write boundary.","changedFiles":[{"path":"alpha.cs","changeType":"Modified"}],"validation":{"passed":true,"summary":"Should not be accepted."}},
  {"submissionId":"boundary-alpha-complete","summary":"Alpha completed before beta claim.","changedFiles":[{"path":"src/alpha.cs","changeType":"Modified"}],"validation":{"passed":true,"summary":"Alpha validation passed."}},
  {"submissionId":"boundary-alpha-complete","summary":"Duplicate completion should be idempotent.","validation":{"passed":true,"summary":"Duplicate."}},
  {"submissionId":"boundary-alpha-stale","summary":"Should not complete.","validation":{"passed":true,"summary":"Should not run."}}
]
```
## expected
```text
# Overlapping queue boundaries
Init=Ok:True,State:running,Version:1,Available:2,Pending:2,Claimed:0,Done:2,Blocked:0,Failed:0,Active:0,Stale:0,Target:none,Claim:none,Diagnostics:
ClaimAlpha=Ok:True,State:running,Version:2,Available:1,Pending:1,Claimed:1,Done:2,Blocked:0,Failed:0,Active:1,Stale:0,Target:alpha-api,Claim:item_alpha-api,Diagnostics:
BlockedByBoundary=Ok:True,State:running,Version:3,Available:0,Pending:0,Claimed:2,Done:2,Blocked:0,Failed:0,Active:2,Stale:0,Target:beta-worker,Claim:item_beta-worker,Diagnostics:
CompleteOutsideBoundary=UnauthorizedAccessException:Changed file `alpha.cs` is outside the permitted queue write boundary.
ClaimBetaAfterAlpha=Ok:True,State:running,Version:4,Available:0,Pending:0,Claimed:1,Done:3,Blocked:0,Failed:0,Active:1,Stale:0,Target:none,Claim:none,Diagnostics:
InitWithActiveClaim=Ok:False,State:running,Version:4,Available:0,Pending:0,Claimed:1,Done:3,Blocked:0,Failed:0,Active:1,Stale:0,Target:none,Claim:none,Diagnostics:queue-active-claims
ReviseWithActiveClaim=none
DuplicateAlphaCompletion=Ok:True,State:running,Version:4,Available:0,Pending:0,Claimed:1,Done:3,Blocked:0,Failed:0,Active:1,Stale:0,Target:alpha-api,Claim:none,Diagnostics:
DuplicateAlphaEvidence=Passes:1,Changes:1,Decision:Done
# Stale command rejection
CompleteAlphaAgainWrongToken=UnauthorizedAccessException:Claim token does not match queue item `item_alpha-api`.
FailAlphaAfterDone=UnauthorizedAccessException:Claim token does not match queue item `item_alpha-api`.
```
# Transform database read write stress
## scenario
```json
{
  "workflow": "queue",
  "fixture": "queue-service",
  "targetCount": 4,
  "parallelDegree": 2,
  "steps": [
    {
      "id": "initialize",
      "action": "initialize",
      "selector": "all"
    },
    {
      "id": "read-write",
      "action": "read-write-stress",
      "readerCount": 2,
      "writerCount": 2,
      "readPassCount": 4,
      "serviceParallelDegree": 1
    }
  ],
  "observe": ["read-write-stress"],
  "skip": {
    "platforms": [ "azure-devops" ],
    "reason": "Transform queue concurrency stress is local-only."
  }
}
```
## expected
```text
# Read-write stress
ReadIterations=8
ReaderErrors=0
WriterErrors=0
FinalRows=Pending:0,Claimed:0,Done:6
ReaderErrorTypes=
WriterErrorTypes=
```
# Transform database root metadata churn during queue execution
## scenario
```json
{ "operation": "root-metadata-churn" }
```
## root churn configuration
```json
{"parallelDegree":"2","target":"alpha-api","selector":"all","worker":"churn-worker","renamedTransform":"queue-contract-renamed"}
```
## decision update
```json
{"decision":1,"reason":"Baseline target tag before root churn.","tags":["baseline-tag"]}
```
## expected
```text
# Root metadata churn during queue execution
LoadedName=queue-contract
QueueRows=5
QueueDone=2
QueueClaimed=1
QueuePending=2
ClaimedRowTarget=alpha-api
TargetMetadataCount=3
AlphaWorkspacePreserved=True
AlphaKindFromCatalog=
AlphaLabelsFromCatalog=canary
AlphaWriteBoundaryFromCatalog=
AlphaSnapshot=Status:Running,Decision:none,CompletedAt:no
```
# Transform database schema gate and foreign keys
## scenario
```json
{ "operation": "schema-gate" }
```
## schema gate values
```json
{
  "schemaHeader":"# Schema gate","productKey":"storage_product","wrongProduct":"other","wrongProductLabel":"WrongProduct",
  "versionKey":"storage_version","newerVersion":"99","newerStorageLabel":"NewerStorage",
  "contractTable":"contracts","obsoleteContractColumn":"obsolete_column","obsoleteContractDefinition":"INTEGER NOT NULL DEFAULT 1","removedContractLabel":"RemovedContractColumn",
  "eventInsightsTable":"event_insights","executionColumn":"execution_ms","governanceColumn":"governance_ms","phaseColumnDefinition":"INTEGER NOT NULL DEFAULT 0","removedPhaseLabel":"RemovedEventInsightsPhaseColumns",
  "indexName":"idx_events_kind","missingIndexLabel":"MissingIndex",
  "reviewDecisionTable":"transform_review_decisions","reviewConstraintToken":"'validation-group', ","oldReviewSchemaLabel":"OldReviewSchema",
  "foreignKeyHeader":"# Target foreign keys",
  "orphanTargetLabel":"OrphanTargetStatus","orphanQueueLabel":"OrphanQueueItem","orphanIntegrityLabel":"OrphanIntegrity",
  "singletonHeader":"# Singleton invariant","multipleRootsLabel":"MultipleRootRows"
}
```
## expected
```text
# Schema gate
WrongProduct=InvalidDataException:Transform database `%DB%` is not a Compose storage database.
NewerStorage=InvalidDataException:Transform database `%DB%` uses unsupported Compose storage version `99`; expected `1`.
RemovedContractColumn=TransformDatabaseSchemaIncompatibleException:Transform database `%DB%` uses an incompatible schema. Table `contracts` contains unexpected column(s): `obsolete_column`. Delete and recreate the transform state.
RemovedEventInsightsPhaseColumns=TransformDatabaseSchemaIncompatibleException:Transform database `%DB%` uses an incompatible schema. Table `event_insights` contains unexpected column(s): `execution_ms`, `governance_ms`. Delete and recreate the transform state.
MissingIndex=TransformDatabaseSchemaIncompatibleException:Transform database `%DB%` uses an incompatible schema. Table `events` is missing index `idx_events_kind`. Delete and recreate the transform state.
OldReviewSchema=TransformDatabaseSchemaIncompatibleException:Transform database `%DB%` uses an incompatible schema. Table `transform_review_decisions` has incompatible definition. Delete and recreate the transform state.
# Target foreign keys
OrphanTargetStatus=SqliteException:SQLite Error 19: 'FOREIGN KEY constraint failed'.
OrphanQueueItem=SqliteException:SQLite Error 19: 'NOT NULL constraint failed: queue_items.iteration_id'.
ForeignKeyCheck=0
OrphanIntegrity=InvalidDataException:Transform database `%DB%` failed foreign key integrity checks. Recreate the transform before using it.
# Singleton invariant
MultipleRootRows=InvalidDataException:Transform database `%DB%` contains multiple root transform rows. A transform database must contain exactly one transform root.
```
# Transform database schema projection contract
## scenario
```json
{
  "operation": "schema-projection",
  "fixtureSeed": "service-contract-blocked"
}
```
## queue configuration
```json
{"selector":"all","parallelDegree":"2","worker":"worker-a"}
```
## completion submission
```json
{
  "submissionId":"schema-projection-alpha",
  "summary":"Alpha completed for schema projection.",
  "changedFiles":[{"path":"alpha.cs","changeType":"Modified"}],
  "validation":{"passed":true,"summary":"Alpha validation passed."}
}
```
## schema selections
```json
{
  "columnTables": [
    "storage_metadata",
    "transforms",
    "contracts",
    "events",
    "transform_iterations",
    "transform_reviews",
    "transform_review_decisions",
    "transform_iteration_guidance",
    "queue_items",
    "queue_item_changed_files",
    "review_refinement_inputs",
    "review_refinement_targets",
    "review_refinement_groups",
    "review_refinement_memberships",
    "review_refinement_observations",
    "validations",
    "target_execution_state",
    "target_status",
    "pattern_change_instance",
    "pattern_change_occurrence",
    "edit_evidence"
  ],
  "foreignKeyTables": [
    "events",
    "contracts",
    "transform_reviews",
    "transform_review_decisions",
    "transform_iteration_guidance",
    "queue_items",
    "review_refinement_inputs",
    "review_refinement_targets",
    "review_refinement_groups",
    "review_refinement_memberships",
    "review_refinement_observations",
    "validations",
    "target_execution_state",
    "target_status",
    "pattern_change_instance",
    "pattern_change_occurrence",
    "edit_evidence"
  ],
  "normalizedTables": [
    "pattern_change_instance",
    "pattern_change_occurrence"
  ],
  "occurrenceTable": "pattern_change_occurrence",
  "editTable": "edit",
  "editKeyColumn": "edit_key",
  "integrityForeignKeyColumns": [
    "transform_id",
    "target_id",
    "edit_key"
  ],
  "snapshotTargetId": "alpha-api"
}
```
## empty refinement inputs
```json
[
  { "includeCurrentGrouping": true, "includeCurrentObservations": true },
  { "includeCurrentGrouping": false, "includeCurrentObservations": false }
]
```
## refinement context
```text
Keep the captured review intent.
```
## refinement instructions
```text
Reconsider these changes.
Preserve the source evidence.
```
## schema pattern instances
```json
[
  {
    "instanceId":"schema-resolved",
    "patternId":"schema-pattern",
    "status":"resolved",
    "reason":"expected-produced",
    "filePath":"alpha.cs",
    "editKey":null,
    "occurrences":[]
  },
  {
    "instanceId":"schema-unresolved",
    "patternId":"schema-pattern",
    "status":"unresolved",
    "reason":"expected-missing",
    "filePath":"alpha.cs",
    "editKey":null,
    "occurrences":[]
  },
  {
    "instanceId":"schema-unverified",
    "patternId":"schema-pattern",
    "status":"unverified",
    "reason":"fact-unavailable",
    "filePath":"alpha.cs",
    "editKey":null,
    "occurrences":[]
  }
]
```
## expected
```text
# Schema
StorageMetadata=storage_product=compose,storage_version=1
Tables=changed_files,code_shape_bindings,code_shape_subjects,code_shapes,contracts,edit,edit_code_fact,edit_evidence,edit_group,edit_snapshots,event_facets,event_insight_phase_intervals,event_insights,event_model_contexts,event_model_usage,events,evidence_assessment_requirements,evidence_assessment_results,evidence_assessments,file_evidence_captures,file_evidence_changes,issue_captures,issue_change_attribution,issue_evidence_captures,issue_evidence_row_groundings,issue_evidence_rows,issue_review_attempts,issue_review_claim_locations,issue_review_claim_row_groundings,issue_review_claim_rows,issue_review_claims,issue_review_group_rows,issue_review_groups,issues,pattern_change_instance,pattern_change_occurrence,pattern_definition_analysis,pattern_review_claim_requirements,pattern_review_claims,pattern_review_observation_anchors,pattern_review_observations,pattern_review_requests,pattern_review_scope_items,pattern_review_scopes,queue_item_changed_files,queue_items,review_refinement_groups,review_refinement_inputs,review_refinement_memberships,review_refinement_observations,review_refinement_targets,semantic_classification_state,semantic_classifications,semantic_groups,storage_metadata,target_execution_history,target_execution_state,target_issue_files,target_issues,target_status,target_validations,targets,transform_iteration_guidance,transform_iterations,transform_review_decisions,transform_review_published_changes,transform_review_published_groups,transform_review_published_indexes,transform_review_published_issues,transform_review_published_locations,transform_review_published_patterns,transform_review_published_regions,transform_review_published_summaries,transform_review_published_summary_observation_scopes,transform_review_published_summary_observations,transform_review_published_validation_groups,transform_review_published_validation_targets,transform_review_published_validations,transform_review_summaries,transform_review_summary_observation_scopes,transform_review_summary_observations,transform_reviews,transform_workspace,transform_workspace_observations,transforms,validations
Views=v_latest_transform_iterations,v_queue_summary
storage_metadata=key:TEXT,value:TEXT
transforms=id:TEXT,name:TEXT,status:TEXT,created_at:TEXT,updated_at:TEXT,contract_json:TEXT,contract_revision:INTEGER,root_revision:INTEGER,queue_revision:INTEGER,target_index_revision:INTEGER
contracts=transform_id:TEXT,revision:INTEGER,contract_json:TEXT,created_at:TEXT
events=transform_id:TEXT,sequence:INTEGER,event_id:TEXT,iteration_id:INTEGER,target_id:TEXT,queue_item_id:TEXT,queue_attempt:INTEGER,pass:INTEGER,agent_id:TEXT,session_id:TEXT,kind:TEXT,category:TEXT,severity:TEXT,timestamp:TEXT,status:TEXT,decision:TEXT,summary:TEXT,reason:TEXT,content:TEXT,content_truncated:INTEGER,attributes_json:TEXT
transform_iterations=transform_id:TEXT,iteration_id:INTEGER,contract_revision:INTEGER,startup_json:TEXT,state_version:INTEGER,state:TEXT,cancellation:TEXT,target_selector:TEXT,target_selection_mode:TEXT,selected_target_count:INTEGER,catalog_target_count:INTEGER,initial_context_kinds_json:TEXT,pattern_selector:TEXT,configured_parallelism:INTEGER,resolved_parallelism:INTEGER,started_at:TEXT,completed_at:TEXT,updated_at:TEXT
transform_reviews=transform_id:TEXT,source_iteration_id:INTEGER,review_revision:TEXT,decision_revision:INTEGER,consumed_by_iteration_id:INTEGER,created_at:TEXT,updated_at:TEXT
transform_review_decisions=transform_id:TEXT,source_iteration_id:INTEGER,scope_kind:TEXT,scope_key:TEXT,scope_revision:TEXT,decision:TEXT,feedback:TEXT,created_at:TEXT,updated_at:TEXT
transform_iteration_guidance=transform_id:TEXT,iteration_id:INTEGER,ordinal:INTEGER,source:TEXT,target_id:TEXT,content:TEXT,review_context:TEXT,source_iteration_id:INTEGER,review_revision:TEXT,review_scope_kind:TEXT,review_scope_key:TEXT,created_at:TEXT
queue_items=transform_id:TEXT,iteration_id:INTEGER,item_id:TEXT,item_kind:TEXT,target_id:TEXT,status:TEXT,attempt:INTEGER,requested_generation:INTEGER,claimed_generation:INTEGER,completed_generation:INTEGER,row_version:INTEGER,claim_token_hash:TEXT,claimed_by:TEXT,claimed_at:TEXT,lease_expires_at:TEXT,last_heartbeat_at:TEXT,completed_at:TEXT,failed_at:TEXT,submission_id:TEXT,summary:TEXT,failure_reason:TEXT,cancellation:TEXT,updated_at:TEXT
queue_item_changed_files=transform_id:TEXT,iteration_id:INTEGER,item_id:TEXT,ordinal:INTEGER,path:TEXT
review_refinement_inputs=transform_id:TEXT,iteration_id:INTEGER,analysis_context:TEXT,instructions:TEXT,include_grouping:INTEGER,include_observations:INTEGER
review_refinement_targets=transform_id:TEXT,iteration_id:INTEGER,scope:TEXT,ordinal:INTEGER,target_id:TEXT
review_refinement_groups=transform_id:TEXT,iteration_id:INTEGER,id:TEXT,ordinal:INTEGER,parent_id:TEXT,label:TEXT,description:TEXT
review_refinement_memberships=transform_id:TEXT,iteration_id:INTEGER,edit_group_id:TEXT,ordinal:INTEGER,input_hash:TEXT,semantic_group_id:TEXT,change_label:TEXT,rationale:TEXT
review_refinement_observations=transform_id:TEXT,iteration_id:INTEGER,ordinal:INTEGER,text:TEXT
validations=transform_id:TEXT,observation_id:TEXT,started_event_sequence:INTEGER,started_event_id:TEXT,completed_event_sequence:INTEGER,completed_event_id:TEXT,iteration_id:INTEGER,target_id:TEXT,pass:INTEGER,source_revision:INTEGER,validation_id:TEXT,name:TEXT,contract_revision:INTEGER,contract_command:TEXT,actual_command:TEXT,normalized_command:TEXT,working_directory:TEXT,match_method:TEXT,status:TEXT,exit_code:INTEGER,started_at:TEXT,completed_at:TEXT,duration_ms:INTEGER,output:TEXT,output_path:TEXT,tool_name:TEXT,tool_call_id:TEXT,capture_source:TEXT,attributes_json:TEXT,created_at:TEXT
target_execution_state=transform_id:TEXT,target_id:TEXT,execution_revision:INTEGER,iteration_id:INTEGER,agent_session_id:TEXT,decision_kind:TEXT,decision_outcome:TEXT,decision_tags_json:TEXT,completed_pass_count:INTEGER,source_revision:INTEGER,last_activity_at:TEXT,last_change_at:TEXT,last_pass_summary:TEXT,last_validation_at:TEXT,last_validation_passed:INTEGER,last_validation_summary:TEXT,decision_progress_signature:TEXT,no_progress_pass_count:INTEGER,decision_progress_blockers_json:TEXT,last_progress_signature_at:TEXT,started_at:TEXT,completed_at:TEXT,updated_at:TEXT
target_status=transform_id:TEXT,target_id:TEXT,status:TEXT,decision_kind:TEXT,tags_json:TEXT,updated_at:TEXT
pattern_change_instance=transform_id:TEXT,target_id:TEXT,instance_id:TEXT,pattern_id:TEXT,edit_key:TEXT,source_revision:INTEGER,status:TEXT,reason_code:TEXT,file:TEXT
pattern_change_occurrence=transform_id:TEXT,target_id:TEXT,instance_id:TEXT,occurrence_id:TEXT,pattern_id:TEXT,form_name:TEXT,form_role:TEXT,diff_side:TEXT,file:TEXT,start_line:INTEGER,start_column:INTEGER,end_line:INTEGER,end_column:INTEGER,edit_key:TEXT,fact_id:TEXT
edit_evidence=transform_id:TEXT,target_id:TEXT,edge_id:INTEGER,edit_key:TEXT,evidence_kind:TEXT,evidence_id:TEXT,evidence_instance_id:TEXT,evidence_role:TEXT,fact_id:TEXT,diff_side:TEXT,capture_id:TEXT,post_fix_line:INTEGER,method:TEXT
events.fk=transforms:transform_id->id
contracts.fk=transforms:transform_id->id
transform_reviews.fk=transform_iterations:consumed_by_iteration_id->iteration_id,transform_iterations:source_iteration_id->iteration_id,transform_iterations:transform_id->transform_id,transform_iterations:transform_id->transform_id
transform_review_decisions.fk=transform_reviews:source_iteration_id->source_iteration_id,transform_reviews:transform_id->transform_id
transform_iteration_guidance.fk=targets:target_id->target_id,targets:transform_id->transform_id,transform_iterations:iteration_id->iteration_id,transform_iterations:transform_id->transform_id,transform_reviews:review_revision->review_revision,transform_reviews:source_iteration_id->source_iteration_id,transform_reviews:transform_id->transform_id
queue_items.fk=targets:target_id->target_id,targets:transform_id->transform_id,transforms:transform_id->id,transform_iterations:iteration_id->iteration_id,transform_iterations:transform_id->transform_id
review_refinement_inputs.fk=transform_iterations:iteration_id->iteration_id,transform_iterations:transform_id->transform_id
review_refinement_targets.fk=review_refinement_inputs:iteration_id->iteration_id,review_refinement_inputs:transform_id->transform_id,targets:target_id->target_id,targets:transform_id->transform_id
review_refinement_groups.fk=review_refinement_groups:iteration_id->iteration_id,review_refinement_groups:parent_id->id,review_refinement_groups:transform_id->transform_id,review_refinement_inputs:iteration_id->iteration_id,review_refinement_inputs:transform_id->transform_id
review_refinement_memberships.fk=review_refinement_groups:iteration_id->iteration_id,review_refinement_groups:semantic_group_id->id,review_refinement_groups:transform_id->transform_id,review_refinement_inputs:iteration_id->iteration_id,review_refinement_inputs:transform_id->transform_id
review_refinement_observations.fk=review_refinement_inputs:iteration_id->iteration_id,review_refinement_inputs:transform_id->transform_id
validations.fk=events:completed_event_sequence->sequence,events:started_event_sequence->sequence,events:transform_id->transform_id,events:transform_id->transform_id,targets:target_id->target_id,targets:transform_id->transform_id,transforms:transform_id->id
target_execution_state.fk=targets:target_id->target_id,targets:transform_id->transform_id,transforms:transform_id->id
target_status.fk=targets:target_id->target_id,targets:transform_id->transform_id,transforms:transform_id->id
pattern_change_instance.fk=edit:edit_key->edit_key,edit:target_id->target_id,edit:transform_id->transform_id
pattern_change_occurrence.fk=edit:edit_key->edit_key,edit:target_id->target_id,edit:transform_id->transform_id,edit_code_fact:edit_key->edit_key,edit_code_fact:fact_id->fact_id,edit_code_fact:target_id->target_id,edit_code_fact:transform_id->transform_id,pattern_change_instance:instance_id->instance_id,pattern_change_instance:target_id->target_id,pattern_change_instance:transform_id->transform_id
edit_evidence.fk=edit:edit_key->edit_key,edit:target_id->target_id,edit:transform_id->transform_id,edit_code_fact:edit_key->edit_key,edit_code_fact:fact_id->fact_id,edit_code_fact:target_id->target_id,edit_code_fact:transform_id->transform_id
# Pattern source of truth
NormalizedTables=True
OccurrenceEditIntegrityForeignKey=True
OccurrenceEditKeyNullable=True
InstanceStatuses=resolved,unresolved,unverified
InstanceStatusesMatchAuthored=True
# Read models
v_queue_summary=transform_id=guid;total=5;pending=2;claimed=0;done=3;failed=0;canceled=0;blocked=0;stale=0
target_status=target_id=alpha-api;status=completed;decision_kind=Done | target_id=beta-worker;status=queued;decision_kind=null | target_id=gamma-api;status=queued;decision_kind=null
# Target execution snapshot
SnapshotTarget=alpha-api
SnapshotStatus=completed
SnapshotChangedFiles=1
SnapshotValidations=0
# Database projections
DatabaseTargetCount=3
DatabaseValidationRows=0
DatabaseChangedFiles=3
# Empty refinement inputs
GroupingIncluded=True; EmptyGroups=True; ObservationsIncluded=True; EmptyObservations=True; ScalarsPreserved=True
TargetSelectionMissingBefore=True; TargetSelectionEmpty=True; TargetSelectionMissingAfter=True
GroupingIncluded=False; EmptyGroups=False; ObservationsIncluded=False; EmptyObservations=False; ScalarsPreserved=True
TargetSelectionMissingBefore=True; TargetSelectionEmpty=True; TargetSelectionMissingAfter=True
```
# Transform database semantic classification persistence
## scenario
```json
{ "operation": "semantic-classification" }
```
## classification states
```json
[
  {
    "status": "completed",
    "iterationId": 7,
    "inputHash": "set-a",
    "hierarchyInputHash": "hierarchy-a",
    "editGroupCount": 2,
    "classifiedEditGroupCount": 2,
    "semanticGroupCount": 3,
    "startedAt": "1970-01-01T00:00:00Z",
    "completedAt": "1970-01-01T00:00:00Z"
  },
  {
    "status": "partial",
    "iterationId": 8,
    "inputHash": "set-b",
    "hierarchyInputHash": "hierarchy-a",
    "editGroupCount": 3,
    "classifiedEditGroupCount": 2,
    "semanticGroupCount": 3,
    "reason": "Classifier output remained incomplete.",
    "startedAt": "1970-01-01T00:00:00Z",
    "completedAt": "1970-01-01T00:00:00Z"
  }
]
```
## semantic groups
```json
[
  {
    "id": "semantic-group:macro-modernization",
    "label": "Modernize macro construction",
    "description": "Keep generated macro calls current and structurally valid."
  },
  {
    "id": "semantic-group:normalize-macro-arguments",
    "parentId": "semantic-group:macro-modernization",
    "label": "Normalize macro arguments",
    "description": "Keep generated macro arguments structurally valid."
  },
  {
    "id": "semantic-group:adopt-current-api",
    "parentId": "semantic-group:macro-modernization",
    "label": "Adopt the current macro API",
    "description": "Replace obsolete macro calls with the current API."
  },
  {
    "id": "semantic-group:obsolete",
    "label": "Obsolete semantic group",
    "description": "A stale group removed by the next complete publication."
  }
]
```
## removed semantic group
```json
"semantic-group:obsolete"
```
## semantic classifications
```json
[
  {
    "editGroupId": "edit-group-a",
    "inputHash": "edit-group-input-a",
    "semanticGroupId": "semantic-group:normalize-macro-arguments",
    "changeLabel": "Added the required macro argument value",
    "rationale": "The edit supplies the missing value."
  },
  {
    "editGroupId": "edit-group-b",
    "inputHash": "edit-group-input-b",
    "semanticGroupId": "semantic-group:adopt-current-api",
    "changeLabel": "Updated the obsolete macro API call",
    "rationale": "The edit uses the current macro API."
  }
]
```
## expected
```text
completed: state=completed iteration=7 hierarchyHash=hierarchy-a editGroups=2/2 semanticGroups=3 reason=none
  groups=semantic-group:adopt-current-api:semantic-group:macro-modernization:Adopt the current macro API;semantic-group:macro-modernization:root:Modernize macro construction;semantic-group:normalize-macro-arguments:semantic-group:macro-modernization:Normalize macro arguments;semantic-group:obsolete:root:Obsolete semantic group
  classifications=edit-group-a:edit-group-input-a:semantic-group:normalize-macro-arguments:Added the required macro argument value;edit-group-b:edit-group-input-b:semantic-group:adopt-current-api:Updated the obsolete macro API call
partial: state=partial iteration=8 hierarchyHash=hierarchy-a editGroups=2/3 semanticGroups=3 reason=Classifier output remained incomplete.
  groups=semantic-group:adopt-current-api:semantic-group:macro-modernization:Adopt the current macro API;semantic-group:macro-modernization:root:Modernize macro construction;semantic-group:normalize-macro-arguments:semantic-group:macro-modernization:Normalize macro arguments
  classifications=edit-group-a:edit-group-input-a:semantic-group:normalize-macro-arguments:Added the required macro argument value;edit-group-b:edit-group-input-b:semantic-group:adopt-current-api:Updated the obsolete macro API call
after delete: state=0 groups=0 classifications=0
```
# Transform database target metadata and status precedence
## scenario
```json
{ "operation": "target-metadata" }
```
## goal
```json
"Exercise DB target metadata reload."
```
## target catalog
```json
{"targets":[{"id":"alpha-db","kind":"repo","path":"alpha","labels":["primary","shared"],"writeBoundary":"src/**"}]}
```
## status configuration
```json
{"metadataTarget":"alpha-db","parallelDegree":"1","selector":"name:alpha-api","worker":"worker-a","executionTarget":"alpha-api"}
```
## decision update
```json
{"decision":3,"reason":"Execution drained cleanly."}
```
## completion timestamp
```json
"2026-08-06T12:00:00Z"
```
## expected
```text
# Target metadata reload
KindPreserved=repo
WorkspacePreserved=True
LabelsPreserved=primary,shared
WriteBoundaryPreserved=src/**
# Target status precedence
AfterClaim=Status:Running,Decision:none,CompletedAt:no
AfterStaleRootSave=Status:Running,Decision:none,CompletedAt:no
AfterDoneDecisionWithoutCompletion=Status:Running,Decision:Done,CompletedAt:no
AfterCompletionTimeline=Status:Running,Decision:Done,CompletedAt:yes
AfterCompletionTimelineInMemory=Running:Done
RebuildMatchesPersisted=True
Rebuilt=alpha-api:running:Done:,beta-worker:planned:none:,gamma-api:planned:none:
Persisted=alpha-api:running:Done:,beta-worker:planned:none:,gamma-api:planned:none:
```
# Transform database terminal completion and ownership
## scenario
```json
{
  "operation": "terminal-ownership",
  "fixtureSeed": "queue-service"
}
```
## terminal configuration
```json
{"selector":"all","failureReason":"Explicit failure clears ownership.","blockReason":"Explicit block clears ownership."}
```
## workers
```json
["validation-worker","explicit-fail-worker","explicit-block-worker"]
```
## completion submissions
```json
[
  {"submissionId":"validation-failed","summary":"Validation failed terminally.","validation":{"passed":false,"summary":"Validation failed."}},
  {"submissionId":"validation-failed","summary":"Duplicate completion should use persisted failure.","validation":{"passed":true,"summary":"Incoming duplicate says passed."}}
]
```
## expected
```text
# Validation failed terminal state
ValidationFailed=Ok:False,State:running,Version:3,Available:1,Pending:2,Claimed:0,Done:2,Blocked:0,Failed:1,Active:0,Stale:0,Target:alpha-api,Claim:none,Diagnostics:
ValidationFailedAgain=Ok:False,State:running,Version:3,Available:1,Pending:2,Claimed:0,Done:2,Blocked:0,Failed:1,Active:0,Stale:0,Target:alpha-api,Claim:none,Diagnostics:
AfterValidationFailed=Run:1,Status:failed,Attempt:1,Version:3,ClaimedBy:none,HasToken:False,HasLease:False,HasHeartbeat:False
# Explicit fail/block terminal ownership
AfterExplicitFail=Run:1,Status:failed,Attempt:1,Version:3,ClaimedBy:none,HasToken:False,HasLease:False,HasHeartbeat:False
AfterExplicitBlock=Run:1,Status:blocked,Attempt:1,Version:3,ClaimedBy:none,HasToken:False,HasLease:False,HasHeartbeat:False
```
# Transform database write boundary overlap matrix
## scenario
```json
{ "operation": "write-boundary" }
```
## goal
```json
"Exercise write-boundary overlap matrix."
```
## target catalog
```json
{"targets":[
  {"id":"aa-same-a","path":"shared","writeBoundary":"src/a/**"},
  {"id":"ab-same-b","path":"shared","writeBoundary":"src/b/**"},
  {"id":"zz-child","path":"shared/child","writeBoundary":"src/a/nested/**"},
  {"id":"sibling-a","path":"sibling-a"},{"id":"sibling-b","path":"sibling-b"},
  {"id":"empty-boundary","path":"empty-boundary","writeBoundary":""}
]}
```
## patterns
```json
[{"id":"old-call","patternRole":"expected-pattern","operation":"replace","title":"Replace OldCall invocations","description":"Replace OldCall() with NewCall().","find":{"kind":"regex","pattern":"OldCall\\s*\\(","example":"OldCall();"},"ensure":{"kind":"exact","pattern":"NewCall();"}}]
```
## contract
```json
{
  "name":"boundary-matrix","goal":"Exercise write-boundary overlap matrix.","scope":{"authority":"Search"},
  "validations":[{"id":"build","description":"Builds the workspace before boundary matrix processing.","command":"dotnet build"}],
  "requirements":[{"id":"old-calls-replaced","description":"OldCall invocations are replaced with NewCall."}]
}
```
## settings
```json
{"parallelDegree":6}
```
## boundary configuration
```json
{
  "transformName":"boundary-matrix","parallelDegree":"6","selector":"all","claimCount":"6","workerPrefix":"boundary-worker-",
  "sameA":"aa-same-a","sameB":"ab-same-b","child":"zz-child","siblingA":"sibling-a","siblingB":"sibling-b","emptyBoundary":"empty-boundary"
}
```
## expected
```text
# Write-boundary overlap matrix
ClaimedTargets=aa-same-a,ab-same-b,empty-boundary,sibling-a,sibling-b
ClaimedCount=5
CustomSameDirectoryDisjointConcurrent=True
CustomParentChildConcurrent=False
SiblingsConcurrent=True
EmptyBoundaryClaimed=True
Rows=Pending:1,Claimed:5
```
# Transform pattern evidence anchors
## scenario
```json
{ "operation": "pattern-anchors" }
```
## goal
```text
Project explicit pattern evidence.
```
## file target/src/App.config
```xml
<Project>
  <Item>2</Item>
  <Item>3</Item>
  <Item>4</Item>
  <Item>5</Item>
  <Item>6</Item>
  <Item>7</Item>
  <Item>8</Item>
  <Item>9</Item>
  <Item>10</Item>
  <Item>11</Item>
  <TargetFramework>net10.0</TargetFramework>
  <Item>13</Item>
  <Item>14</Item>
  <Item>15</Item>
  <Item>16</Item>
  <Item>17</Item>
  <InvoiceCurrency>USD</InvoiceCurrency>
  <Item>19</Item>
  <Item>20</Item>
  <Item>21</Item>
  <ConfigurationFile>appsettings.json</ConfigurationFile>
</Project>
```
## file target/src/Secondary.config
```xml
<Project>
  <Item>2</Item>
  <Item>3</Item>
  <Item>4</Item>
  <Item>5</Item>
  <Item>6</Item>
  <Item>7</Item>
  <Item>8</Item>
  <Item>9</Item>
  <Item>10</Item>
  <Item>11</Item>
  <TargetFramework>net10.0</TargetFramework>
</Project>
```
## file target/src/Unverified.config
```xml
<Project />
```
## validation contract
```json
{
  "id": "build",
  "description": "Build the migrated target.",
  "command": "dotnet build"
}
```
## patterns
```json
[
  {
    "id": "retarget-framework",
    "title": "Retarget framework",
    "description": "Retargets the framework.",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "globs": ["src/App.config","src/Secondary.config"],
    "find": { "kind": "exact", "pattern": "<TargetFramework>net472</TargetFramework>" },
    "ensure": { "kind": "exact", "pattern": "<TargetFramework>net10.0</TargetFramework>" }
  },
  {
    "id": "remove-system-web",
    "title": "Remove System.Web",
    "description": "Removes System.Web references.",
    "patternRole": "expected-pattern",
    "operation": "delete",
    "globs": ["src/App.config"],
    "find": { "kind": "exact", "pattern": "<Reference Include=\"System.Web\" />" }
  },
  {
    "id": "reject-hardcoded-currency",
    "title": "Reject hardcoded currency",
    "description": "Rejects newly introduced hardcoded currency.",
    "patternRole": "forbidden-pattern",
    "globs": ["src/App.config"],
    "forbid": { "kind": "exact", "pattern": "<InvoiceCurrency>USD</InvoiceCurrency>" }
  },
  {
    "id": "missing-framework-target",
    "title": "Missing framework target",
    "description": "Observes a source replacement whose expected target is missing.",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "globs": ["src/App.config","src/Secondary.config"],
    "find": { "kind": "exact", "pattern": "<TargetFramework>net472</TargetFramework>" },
    "ensure": { "kind": "exact", "pattern": "<TargetFramework>net11.0</TargetFramework>" }
  },
  {
    "id": "no-changed-region-match",
    "title": "No changed region match",
    "description": "Remains in the catalog without an observed verdict.",
    "patternRole": "expected-pattern",
    "operation": "insert",
    "globs": ["src/Secondary.config"],
    "ensure": { "kind": "exact", "pattern": "<NeverProduced />" }
  },
  {
    "id": "unverified-source",
    "title": "Unavailable source",
    "description": "Uses an authored changed region whose source cannot be reconstructed.",
    "patternRole": "expected-pattern",
    "operation": "delete",
    "globs": ["src/Unverified.config"],
    "find": { "kind": "exact", "pattern": "<Legacy />" }
  }
]
```
## hunk anchors
```json
{
  "src/App.config": [
    { "oldStart": 1, "oldCount": 23, "newStart": 1, "newCount": 23 }
  ],
  "src/Secondary.config": [
    { "oldStart": 12, "oldCount": 1, "newStart": 12, "newCount": 1 }
  ],
  "src/Unverified.config": [
    { "oldStart": 12, "oldCount": 1, "newStart": 12, "newCount": 1 }
  ]
}
```
## file evidence
```json
{
  "captureId": "file-capture-anchors",
  "source": "workspace-diff",
  "status": "captured",
  "capturedAt": "2026-06-18T12:00:00Z",
  "changes": [
    { "ordinal": 0, "path": "src/App.config", "changeType": "Modified" },
    { "ordinal": 1, "path": "src/Secondary.config", "changeType": "Modified" },
    { "ordinal": 2, "path": "src/Unverified.config", "changeType": "Modified" }
  ]
}
```
## diff src/App.config
```diff
diff --git a/src/App.config b/src/App.config
--- a/src/App.config
+++ b/src/App.config
@@ -1,23 +1,23 @@
 <Project>
   <Item>2</Item>
   <Item>3</Item>
   <Item>4</Item>
   <Item>5</Item>
   <Item>6</Item>
-<Reference Include="System.Web" />
+  <Item>7</Item>
   <Item>8</Item>
   <Item>9</Item>
   <Item>10</Item>
   <Item>11</Item>
-  <TargetFramework>net472</TargetFramework>
+  <TargetFramework>net10.0</TargetFramework>
   <Item>13</Item>
   <Item>14</Item>
   <Item>15</Item>
   <Item>16</Item>
   <Item>17</Item>
-  <InvoiceCurrency>EUR</InvoiceCurrency>
+  <InvoiceCurrency>USD</InvoiceCurrency>
   <Item>19</Item>
   <Item>20</Item>
   <Item>21</Item>
   <ConfigurationFile>appsettings.json</ConfigurationFile>
 </Project>
```
## diff src/Secondary.config
```diff
diff --git a/src/Secondary.config b/src/Secondary.config
--- a/src/Secondary.config
+++ b/src/Secondary.config
@@ -12,1 +12,1 @@
-  <TargetFramework>net472</TargetFramework>
+  <TargetFramework>net10.0</TargetFramework>
```
## diff src/Unverified.config
```diff
diff --git a/src/Unverified.config b/src/Unverified.config
--- a/src/Unverified.config
+++ b/src/Unverified.config
@@ -12,1 +12,1 @@
-<Legacy />
+<Current />
```
## pass update
```json
{
  "observedAt": "2026-06-18T12:00:02Z",
  "changedFiles": [
    { "filePath": "src/App.config", "changeType": "Modified" },
    { "filePath": "src/Secondary.config", "changeType": "Modified" },
    { "filePath": "src/Unverified.config", "changeType": "Modified" }
  ],
  "hadChanges": true,
  "passSummary": "Projected explicit evidence anchors."
}
```
## issue evidence captures
```json
[
  {
    "captureId": "issue-evidence-initial",
    "issueCaptureId": "issues",
    "source": "test",
    "status": "captured",
    "capturedAt": "2026-06-18T12:00:03Z",
    "rows": [
      { "ordinal": 0, "issueRowOrdinal": 1, "issueId": "issue-system-web", "fingerprint": "fingerprint-system-web", "filePath": "src/App.config", "startLine": 7, "endLine": 7, "code": "OLD001", "status": "unverified", "evidenceKind": "review", "certainty": "unverified", "reason": "pending-review" },
      { "ordinal": 1, "issueRowOrdinal": 2, "issueId": "issue-system-web", "fingerprint": "fingerprint-system-web-duplicate", "filePath": "src/App.config", "startLine": 7, "endLine": 7, "code": "OLD001", "status": "unverified", "evidenceKind": "review", "certainty": "unverified", "reason": "duplicate-source-row" },
      { "ordinal": 2, "issueRowOrdinal": 3, "issueId": "issue-framework", "fingerprint": "fingerprint-framework", "filePath": "src/App.config", "startLine": 12, "endLine": 12, "code": "OLD002", "status": "unverified", "evidenceKind": "review", "certainty": "unverified", "reason": "pending-review" }
    ]
  },
  {
    "captureId": "issue-evidence-unrelated",
    "issueCaptureId": "issues",
    "source": "unrelated-history",
    "status": "captured",
    "capturedAt": "2026-06-18T12:00:03.500Z",
    "rows": [
      { "ordinal": 0, "issueRowOrdinal": 1, "issueId": "issue-system-web", "fingerprint": "fingerprint-system-web", "filePath": "src/App.config", "startLine": 7, "endLine": 7, "code": "UNRELATED", "status": "unresolved", "evidenceKind": "review", "certainty": "verified", "reason": "unreferenced historical capture" }
    ]
  },
  {
    "captureId": "issue-evidence-current",
    "issueCaptureId": "issues",
    "source": "semantic-review",
    "status": "captured",
    "capturedAt": "2026-06-18T12:00:04Z",
    "rows": [
      { "ordinal": 0, "issueRowOrdinal": 1, "issueId": "issue-system-web", "fingerprint": "fingerprint-system-web", "filePath": "src/App.config", "startLine": 7, "endLine": 7, "code": "OLD001", "status": "resolved", "evidenceKind": "review", "certainty": "verified", "reason": "resolved" },
      { "ordinal": 1, "issueRowOrdinal": 3, "issueId": "issue-framework", "fingerprint": "fingerprint-framework", "filePath": "src/App.config", "startLine": 12, "endLine": 12, "code": "OLD002", "status": "resolved", "evidenceKind": "review", "certainty": "verified", "reason": "resolved" }
    ]
  }
]
```
## weighted cache
```json
{
  "budget": 10,
  "first": { "key": "a", "value": "a", "weight": 4 },
  "second": { "key": "b", "value": "b", "weight": 4 },
  "third": { "key": "c", "value": "c", "weight": 4 },
  "oversized": { "key": "oversized", "value": "oversized", "weight": 11 }
}
```
## review events
```json
[
  { "kind": "classification.semantic.completed", "summary": "Classification completed without changing review content." },
  { "kind": "classification.semantic.completed", "summary": "Classification changed during a targeted review read." }
]
```
## review mutations
```json
[
  { "oldValue": "net10.0", "newValue": "net11.0", "digest": "sha256:changed-review-diff" },
  { "oldValue": "net11.0", "newValue": "net12.0", "digest": "sha256:retry-review-diff" },
  { "oldValue": "net12.0", "newValue": "net13.0", "digest": "sha256:first-changing-review-diff" },
  { "oldValue": "net13.0", "newValue": "net14.0", "digest": "sha256:second-changing-review-diff" }
]
```
## mixed target review
```json
{
  "changes": {
    "mixed-target-change": {
      "key": "mixed-target-change",
      "editGroupId": "mixed-target-group",
      "removed": "fallback removed line",
      "added": "fallback added line",
      "locationKeys": ["target-a-location", "target-b-location"]
    }
  },
  "locations": {
    "target-a-location": {
      "key": "target-a-location",
      "editGroupId": "mixed-target-group",
      "targetId": "target-a",
      "file": "src/a.cs",
      "oldStart": 10,
      "oldCount": 0,
      "newStart": 10,
      "newCount": 0
    },
    "target-b-location": {
      "key": "target-b-location",
      "editGroupId": "mixed-target-group",
      "targetId": "target-b",
      "file": "src/b.cs",
      "oldStart": 20,
      "oldCount": 3,
      "newStart": 20,
      "newCount": 2
    }
  }
}
```
## expected
```text
# Correlation captures:unrelatedExcluded=True scopedMatches=True
# Issue detail:key=OLD001 rows=1 indexSourceText=omitted detailSourceText=none shapeStatus=unavailable
# Validation detail:key=build status=missing target=target
# missing-framework-target:src/App.config:hasDiff=True
  instance=4669c287ac9d78ebb9142f2d status=unresolved reason=expected-missing side=old range=12:3-12:44 edit=4fOpgx0gxsrZBBQELDx4rnXwmsIBClh0Y64krlZf03Q= fact=abb794c8bab1904cecec shapes=concrete:c861e740442a,syntactic:ef16a7f3e829
# missing-framework-target:src/Secondary.config:hasDiff=True
  instance=0fa7605166320686a02622f1 status=unresolved reason=expected-missing side=old range=12:3-12:44 edit=3+rXo2J8r/+bEwQLBlj2+3PRTLUgTZXT+5NvuEicRTY= fact=a7b9878a149e86d5d931 shapes=concrete:c861e740442a,syntactic:ef16a7f3e829
# reject-hardcoded-currency:src/App.config:hasDiff=True
  instance=17bdc1c02bd623448a682a7a status=unresolved reason=forbidden-introduced side=new range=18:3-18:41 edit=ZCrE0Ue7fBrUSHd3G+GKHgVsvnXuBXBZLKgW4BEEkFg= fact=4bb88eb88d1fb870b2b4 shapes=concrete:b56212104201,syntactic:ef16a7f3e829
# remove-system-web:src/App.config:hasDiff=True
  instance=bba8b9baecc1d6ec633d62ee status=resolved reason=source-removed side=old range=7:1-7:35 edit=88DkAmMg8k172LTDkzabsXSZ2DRTD6kgljorY8/qc5s= fact=38d1ed49d2cbdec2e5d6 shapes=concrete:2fcd6a146983,syntactic:ca484c504202
# retarget-framework:src/App.config:hasDiff=True
  instance=9a9ebb8b412b530671b14654 status=resolved reason=expected-produced side=old range=12:3-12:44 edit=4fOpgx0gxsrZBBQELDx4rnXwmsIBClh0Y64krlZf03Q= fact=abb794c8bab1904cecec shapes=concrete:c861e740442a,syntactic:ef16a7f3e829
  instance=9a9ebb8b412b530671b14654 status=resolved reason=expected-produced side=new range=12:3-12:45 edit=4fOpgx0gxsrZBBQELDx4rnXwmsIBClh0Y64krlZf03Q= fact=abb794c8bab1904cecec shapes=concrete:04ae29a9e14f,syntactic:ef16a7f3e829
# retarget-framework:src/Secondary.config:hasDiff=True
  instance=e7f3925a708707ce507746f3 status=resolved reason=expected-produced side=old range=12:3-12:44 edit=3+rXo2J8r/+bEwQLBlj2+3PRTLUgTZXT+5NvuEicRTY= fact=a7b9878a149e86d5d931 shapes=concrete:c861e740442a,syntactic:ef16a7f3e829
  instance=e7f3925a708707ce507746f3 status=resolved reason=expected-produced side=new range=12:3-12:45 edit=3+rXo2J8r/+bEwQLBlj2+3PRTLUgTZXT+5NvuEicRTY= fact=a7b9878a149e86d5d931 shapes=concrete:04ae29a9e14f,syntactic:ef16a7f3e829
# unverified-source:src/Unverified.config:hasDiff=True
  instance=2cc9d4c921d69c27d6cf92dd status=unverified reason=source-unavailable side=none range=none edit=3LCf0Ty9xVE/eo/19KyC+ZN4GvOViTDIPRg4ybI3Qhg= fact=none shapes=none
# Pattern fact edges
  pattern=missing-framework-target instance=0fa7605166320686a02622f1 fact=a7b9878a149e86d5d931 side=old line=12 edit=3+rXo2J8r/+bEwQLBlj2+3PRTLUgTZXT+5NvuEicRTY=
  pattern=missing-framework-target instance=4669c287ac9d78ebb9142f2d fact=abb794c8bab1904cecec side=old line=12 edit=4fOpgx0gxsrZBBQELDx4rnXwmsIBClh0Y64krlZf03Q=
  pattern=reject-hardcoded-currency instance=17bdc1c02bd623448a682a7a fact=4bb88eb88d1fb870b2b4 side=new line=18 edit=ZCrE0Ue7fBrUSHd3G+GKHgVsvnXuBXBZLKgW4BEEkFg=
  pattern=remove-system-web instance=bba8b9baecc1d6ec633d62ee fact=38d1ed49d2cbdec2e5d6 side=old line=7 edit=88DkAmMg8k172LTDkzabsXSZ2DRTD6kgljorY8/qc5s=
  pattern=retarget-framework instance=9a9ebb8b412b530671b14654 fact=abb794c8bab1904cecec side=new line=12 edit=4fOpgx0gxsrZBBQELDx4rnXwmsIBClh0Y64krlZf03Q=
  pattern=retarget-framework instance=9a9ebb8b412b530671b14654 fact=abb794c8bab1904cecec side=old line=12 edit=4fOpgx0gxsrZBBQELDx4rnXwmsIBClh0Y64krlZf03Q=
  pattern=retarget-framework instance=e7f3925a708707ce507746f3 fact=a7b9878a149e86d5d931 side=new line=12 edit=3+rXo2J8r/+bEwQLBlj2+3PRTLUgTZXT+5NvuEicRTY=
  pattern=retarget-framework instance=e7f3925a708707ce507746f3 fact=a7b9878a149e86d5d931 side=old line=12 edit=3+rXo2J8r/+bEwQLBlj2+3PRTLUgTZXT+5NvuEicRTY=
ReviewPage=Operation:review.page,RevisionMatch:True,SequenceMatch:True,SourceMatch:True
# Review index:roots=1 groups=1 changes=5 locations=5 locationRefs=5 distinctLocationRefs=5
  status=partial reason=none changes=5 edits=5 files=3
    group=system:unclassified-changes:Unclassified changes:system edits=5 children=0 changes=5 refs=True key=system:unclassified-changes safe=True
      change=266e07e61c75 edits=1 issues=0 patterns=3 regions=1 refs=True key=system:unclassified-changes:266e07e61c75 safe=True
        next=compose transform review "project-explicit-pattern-evidence." --scope "rv1.WyIxIiwiY2hhbmdlIiwic3lzdGVtOnVuY2xhc3NpZmllZC1jaGFuZ2VzIiwiMjY2ZTA3ZTYxYzc1Il0" --json
      change=3ea220095373 edits=1 issues=0 patterns=0 regions=1 refs=True key=system:unclassified-changes:3ea220095373 safe=True
        next=compose transform review "project-explicit-pattern-evidence." --scope "rv1.WyIxIiwiY2hhbmdlIiwic3lzdGVtOnVuY2xhc3NpZmllZC1jaGFuZ2VzIiwiM2VhMjIwMDk1MzczIl0" --json
      change=529bc01280f2 edits=1 issues=1 patterns=1 regions=1 refs=True key=system:unclassified-changes:529bc01280f2 safe=True
        next=compose transform review "project-explicit-pattern-evidence." --scope "rv1.WyIxIiwiY2hhbmdlIiwic3lzdGVtOnVuY2xhc3NpZmllZC1jaGFuZ2VzIiwiNTI5YmMwMTI4MGYyIl0" --json
      change=cb8a06dfaa41 edits=1 issues=0 patterns=1 regions=1 refs=True key=system:unclassified-changes:cb8a06dfaa41 safe=True
        next=compose transform review "project-explicit-pattern-evidence." --scope "rv1.WyIxIiwiY2hhbmdlIiwic3lzdGVtOnVuY2xhc3NpZmllZC1jaGFuZ2VzIiwiY2I4YTA2ZGZhYTQxIl0" --json
      change=f8cc459828a0 edits=1 issues=1 patterns=3 regions=1 refs=True key=system:unclassified-changes:f8cc459828a0 safe=True
        next=compose transform review "project-explicit-pattern-evidence." --scope "rv1.WyIxIiwiY2hhbmdlIiwic3lzdGVtOnVuY2xhc3NpZmllZC1jaGFuZ2VzIiwiZjhjYzQ1OTgyOGEwIl0" --json
    detail=266e07e61c75 locations=1 refs=True through=1
      location=target:3+rXo2J8r/+bEwQLBlj2+3PRTLUgTZXT+5NvuEicRTY=:src/Secondary.config key=target:3+rXo2J8r/+bEwQLBlj2+3PRTLUgTZXT+5NvuEicRTY= regionDiff=true safe=True next=compose transform review "project-explicit-pattern-evidence." --scope "rv1.WyIxIiwibG9jYXRpb24iLCJ0YXJnZXQiLCIzXHUwMDJCclhvMko4ci9cdTAwMkJiRXdRTEJsajJcdTAwMkIzUFJUTFVnVFpYVFx1MDAyQjVOdnVFaWNSVFk9Il0" --json
      location=target:3+rXo2J8r/+bEwQLBlj2+3PRTLUgTZXT+5NvuEicRTY=:src/Secondary.config key=target:3+rXo2J8r/+bEwQLBlj2+3PRTLUgTZXT+5NvuEicRTY= regionDiff=true safe=True next=compose transform review "project-explicit-pattern-evidence." --scope "rv1.WyIxIiwibG9jYXRpb24iLCJ0YXJnZXQiLCIzXHUwMDJCclhvMko4ci9cdTAwMkJiRXdRTEJsajJcdTAwMkIzUFJUTFVnVFpYVFx1MDAyQjVOdnVFaWNSVFk9Il0" --json
# Invalid review change rejected:True
# Persisted hunk count:3
# Changes index:files=3
  src/App.config:patterns=5 issues=2 correlations=7 facts=18 search=30
  src/Secondary.config:patterns=3 issues=0 correlations=3 facts=1 search=16
  src/Unverified.config:patterns=1 issues=0 correlations=0 facts=0 search=6
# Change fact detail:all=18 selected=0
# Edit group members
  266e07e61c75:target:3+rXo2J8r/+bEwQLBlj2+3PRTLUgTZXT+5NvuEicRTY=:src/Secondary.config:12
  3ea220095373:target:3LCf0Ty9xVE/eo/19KyC+ZN4GvOViTDIPRg4ybI3Qhg=:src/Unverified.config:12
  529bc01280f2:target:88DkAmMg8k172LTDkzabsXSZ2DRTD6kgljorY8/qc5s=:src/App.config:7
  cb8a06dfaa41:target:ZCrE0Ue7fBrUSHd3G+GKHgVsvnXuBXBZLKgW4BEEkFg=:src/App.config:18
  f8cc459828a0:target:4fOpgx0gxsrZBBQELDx4rnXwmsIBClh0Y64krlZf03Q=:src/App.config:12
# Correlation edges
  edit=88DkAmMg8k172LTDkzabsXSZ2DRTD6kgljorY8/qc5s= editGroup=529bc01280f2 evidence=issue:issue-system-web:issue-location side=old method=change-fact-correlation fact=delete:operator:syntactic line=7 status=resolved
  edit=88DkAmMg8k172LTDkzabsXSZ2DRTD6kgljorY8/qc5s= editGroup=529bc01280f2 evidence=pattern:remove-system-web:find side=old method=change-fact-correlation fact=delete:operator:syntactic line=7 status=resolved
  edit=4fOpgx0gxsrZBBQELDx4rnXwmsIBClh0Y64krlZf03Q= editGroup=f8cc459828a0 evidence=issue:issue-framework:issue-location side=both method=change-fact-correlation fact=replace:literal:syntactic line=12 status=resolved
  edit=4fOpgx0gxsrZBBQELDx4rnXwmsIBClh0Y64krlZf03Q= editGroup=f8cc459828a0 evidence=pattern:missing-framework-target:find side=old method=change-fact-correlation fact=replace:literal:syntactic line=12 status=unresolved
  edit=4fOpgx0gxsrZBBQELDx4rnXwmsIBClh0Y64krlZf03Q= editGroup=f8cc459828a0 evidence=pattern:retarget-framework:ensure side=new method=change-fact-correlation fact=replace:literal:syntactic line=12 status=resolved
  edit=4fOpgx0gxsrZBBQELDx4rnXwmsIBClh0Y64krlZf03Q= editGroup=f8cc459828a0 evidence=pattern:retarget-framework:find side=old method=change-fact-correlation fact=replace:literal:syntactic line=12 status=resolved
  edit=ZCrE0Ue7fBrUSHd3G+GKHgVsvnXuBXBZLKgW4BEEkFg= editGroup=cb8a06dfaa41 evidence=pattern:reject-hardcoded-currency:forbid side=new method=change-fact-correlation fact=replace:literal:syntactic line=18 status=unresolved
  edit=3+rXo2J8r/+bEwQLBlj2+3PRTLUgTZXT+5NvuEicRTY= editGroup=266e07e61c75 evidence=pattern:missing-framework-target:find side=old method=change-fact-correlation fact=replace:literal:syntactic line=12 status=unresolved
  edit=3+rXo2J8r/+bEwQLBlj2+3PRTLUgTZXT+5NvuEicRTY= editGroup=266e07e61c75 evidence=pattern:retarget-framework:ensure side=new method=change-fact-correlation fact=replace:literal:syntactic line=12 status=resolved
  edit=3+rXo2J8r/+bEwQLBlj2+3PRTLUgTZXT+5NvuEicRTY= editGroup=266e07e61c75 evidence=pattern:retarget-framework:find side=old method=change-fact-correlation fact=replace:literal:syntactic line=12 status=resolved
# Derived relations
  pattern-edit-group:pattern:missing-framework-target->edit-group:266e07e61c75 edit=3+rXo2J8r/+bEwQLBlj2+3PRTLUgTZXT+5NvuEicRTY= editGroup=266e07e61c75
  pattern-edit-group:pattern:retarget-framework->edit-group:266e07e61c75 edit=3+rXo2J8r/+bEwQLBlj2+3PRTLUgTZXT+5NvuEicRTY= editGroup=266e07e61c75
  issue-edit-group:issue:issue-framework->edit-group:f8cc459828a0 edit=4fOpgx0gxsrZBBQELDx4rnXwmsIBClh0Y64krlZf03Q= editGroup=f8cc459828a0
  issue-pattern:issue:issue-framework->pattern:missing-framework-target edit=4fOpgx0gxsrZBBQELDx4rnXwmsIBClh0Y64krlZf03Q= editGroup=f8cc459828a0
  issue-pattern:issue:issue-framework->pattern:retarget-framework edit=4fOpgx0gxsrZBBQELDx4rnXwmsIBClh0Y64krlZf03Q= editGroup=f8cc459828a0
  pattern-edit-group:pattern:missing-framework-target->edit-group:f8cc459828a0 edit=4fOpgx0gxsrZBBQELDx4rnXwmsIBClh0Y64krlZf03Q= editGroup=f8cc459828a0
  pattern-edit-group:pattern:retarget-framework->edit-group:f8cc459828a0 edit=4fOpgx0gxsrZBBQELDx4rnXwmsIBClh0Y64krlZf03Q= editGroup=f8cc459828a0
  issue-edit-group:issue:issue-system-web->edit-group:529bc01280f2 edit=88DkAmMg8k172LTDkzabsXSZ2DRTD6kgljorY8/qc5s= editGroup=529bc01280f2
  issue-pattern:issue:issue-system-web->pattern:remove-system-web edit=88DkAmMg8k172LTDkzabsXSZ2DRTD6kgljorY8/qc5s= editGroup=529bc01280f2
  pattern-edit-group:pattern:remove-system-web->edit-group:529bc01280f2 edit=88DkAmMg8k172LTDkzabsXSZ2DRTD6kgljorY8/qc5s= editGroup=529bc01280f2
  pattern-edit-group:pattern:reject-hardcoded-currency->edit-group:cb8a06dfaa41 edit=ZCrE0Ue7fBrUSHd3G+GKHgVsvnXuBXBZLKgW4BEEkFg= editGroup=cb8a06dfaa41
# Review compact projection:summary=True aggregate=True targets=True
# Review mixed target lines: targets=target-a,target-b added=0,2 deleted=0,3
# Review structural facts:nextActionCommands=True compactReused=True pairBatchedFiles=True compactExpandedDiffs=True jsonTopLevelFields=False jsonChangesNormalized=True compactJsonOmitsDiffs=True expandedJsonIncludesDiffs=True groupNextActionsUseKeys=True groupJsonOmitsDictionaries=True compactRejectsDiffExpansion=True diffJsonUsesGroupTree=True groupFactsResolve=False uniqueLocationKeys=True locationKeyRoundTrip=True autoRegionFactsExact=True regions=5/5
# Review detail facts:expandedChangeDetailDiffs=True pagedChangeDetail=True locationDetailDiffMatch=True staleLocationKeysRejected=True selectedDiffExpansion=True
# Review cache:weighted=True pageSeeds=True pageEquivalent=True warmReuse=True exactDatabaseHit=True stampReload=True appendInvalidates=True materializationInvalidates=True hydrationIsolated=True targetedStable=True runningRetained=True runningFirstEmpty=True emptyContractFree=True
# Review revision:classificationStable=True detailsMatch=True diffAndHunkAdvance=True retry=True retryReject=True
```
# Transform queue classification generation lifecycle
## scenario
```json
{
  "operation": "queue-classification",
  "fixtureSeed": "queue-service"
}
```
## classification states
```json
[
  {
    "status": "completed",
    "inputHash": "published-generation-1",
    "startedAt": "1970-01-01T00:00:00Z",
    "completedAt": "1970-01-01T00:00:00Z"
  },
  {
    "status": "completed",
    "inputHash": "must-not-publish",
    "startedAt": "1970-01-01T00:00:00Z",
    "completedAt": "1970-01-01T00:00:00Z"
  },
  {
    "status": "completed",
    "inputHash": "published-generation-4",
    "startedAt": "1970-01-01T00:00:00Z",
    "completedAt": "1970-01-01T00:00:00Z"
  }
]
```
## completion submissions
```json
[
  {
    "submissionId": "classification-lifecycle-target",
    "summary": "Target complete.",
    "validation": {
      "passed": true,
      "summary": "Target validation passed."
    }
  },
  {
    "submissionId": "classification-failure-target",
    "summary": "Target complete.",
    "validation": {
      "passed": true,
      "summary": "Target validation passed."
    }
  }
]
```
## classification configuration
```json
{
  "parallelDegree":"1",
  "targetSelector":"name:alpha-api",
  "targetWorker":"target-worker",
  "classificationWorker":"classification-worker",
  "racedGeneration":"3",
  "classificationFailureReason":"Storage integrity failed.",
  "leaseFailureReason":"Classification lease expired."
}
```
## expected
```text
# Classification queue generations
InitialRequest=1
IndependentClaims=Target:target/1,Classification:classification/1
FirstClaim=Generation:1,Requested:3
FirstComplete=Status:pending,Completed:1,Requested:3
CoalescedClaimGeneration=3
RacedComplete=Status:pending,Completed:3,Requested:4
PublicationAfterRace=published-generation-1
LatestClaimGeneration=4
FinalClassification=Status:done,Completed:4,Requested:4
Root=State:completed,Pending:0,Done:3
FinalPublication=published-generation-4
Catastrophic=Root:failed,Item:failed,Requested:2,Reason:Storage integrity failed.,Target:completed
ExpiredClassification=Status:failed,Generation:0/1,Reason:Queue item claim lease expired after its worker stopped heart-beating.
```
# Transform user data root persists workspace metadata
## scenario
```json
{ "operation": "user-data-root" }
```
## file src/App.cs
```csharp
class App { void M() { OldCall(); } }
```
## contract
```json
{
  "name": "User data root metadata",
  "goal": "Replace OldCall with NewCall.",
  "scope": {
    "authority": "search"
  },
  "validations": [],
  "requirements": []
}
```
## target catalog
```json
{"targets":[{"id":"src","path":"src"}]}
```
## settings
```json
{"parallelDegree":1}
```
## expected
```text
# State
ServiceStateUnderDataRoot=True
ServiceStateUnderWorkspace=False
TransformStateUnderServiceState=True
WorkspaceJsonExists=False
DefaultDataRootIsHiddenCompose=True
DefaultDataRootUnderHome=True
SettingsDataRootUnderHome=True
RootContainmentWorks=True
# Metadata
WorkspaceKeyMatches=True
WorkspaceRootMatches=True
TransformWorkspaceRootMatches=True
TransformIdVersion=7
TargetsBeforeFirstIteration=0
```
