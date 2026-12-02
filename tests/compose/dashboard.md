# CatalogCompatibilityRowsRemainRecognizableAndDeletable
## scenario
```json
{
  "operation": "catalog-compatibility-options",
  "workspace": "workspace-a",
  "transforms": [
    {
      "id": "compatible",
      "name": "Compatible transform",
      "statusPresentation": {
        "state": "planned",
        "tone": "neutral"
      }
    },
    {
      "id": "incompatible",
      "name": "Incompatible transform",
      "isIncompatible": true,
      "statusPresentation": {
        "state": "incompatible"
      }
    },
    {
      "id": "missing",
      "name": "Missing transform",
      "statusPresentation": {
        "state": "unavailable",
        "reason": "The workspace directory does not exist."
      }
    },
    {
      "id": "missing-storage",
      "name": "Unavailable saved state",
      "isUnavailable": true,
      "unavailabilityReason": "The transform database was not found.",
      "statusPresentation": {
        "state": "running",
        "tone": "info"
      }
    }
  ]
}
```
## expected
```text
compatible:group=Workspaces|disabled=false|incompatible=false|unavailable=false|blocked=false|status=planned|tone=neutral|diagnostic=false|deletable=true
missing:group=Unavailable|disabled=false|incompatible=false|unavailable=true|blocked=true|status=unavailable|tone=warning|diagnostic=true|deletable=true
missing-storage:group=Unavailable|disabled=false|incompatible=false|unavailable=true|blocked=true|status=unavailable|tone=warning|diagnostic=true|deletable=true
incompatible:group=Incompatible|disabled=false|incompatible=true|unavailable=false|blocked=true|status=incompatible|tone=warning|diagnostic=true|deletable=true
```
# ChangeFactHighlightsUseExactRangesAndPreserveEvidenceScope
## scenario
```json
{
  "operation": "change-fact-highlights",
  "items": [
    {
      "factId": "delete-left",
      "editKey": "edit-1",
      "ordinal": 0,
      "kind": "delete",
      "atomKind": "operator",
      "extractionMethod": "syntactic",
      "beforeRange": { "startLine": 7, "startColumn": 1, "endLine": 7, "endColumn": 3 },
      "beforeOwner": {
        "kind": "preproc_arg",
        "range": { "startLine": 7, "startColumn": 1, "endLine": 7, "endColumn": 9 }
      }
    },
    {
      "factId": "delete-right",
      "editKey": "edit-1",
      "ordinal": 1,
      "kind": "delete",
      "atomKind": "operator",
      "extractionMethod": "lexical",
      "beforeRange": { "startLine": 7, "startColumn": 7, "endLine": 7, "endColumn": 9 },
      "beforeOwner": {
        "kind": "preproc_arg",
        "range": { "startLine": 7, "startColumn": 1, "endLine": 7, "endColumn": 9 }
      }
    },
    {
      "factId": "insert-literal",
      "editKey": "edit-2",
      "ordinal": 0,
      "kind": "insert",
      "atomKind": "literal",
      "extractionMethod": "lexical",
      "afterRange": { "startLine": 12, "startColumn": 4, "endLine": 12, "endColumn": 6 },
      "afterOwner": {
        "kind": "preproc_arg",
        "range": { "startLine": 12, "startColumn": 1, "endLine": 12, "endColumn": 11 }
      }
    }
  ],
  "file": {
    "correlatedChangeFacts": [
      {
        "factId": "delete-left",
        "editKey": "edit-1",
        "ordinal": 0,
        "kind": "delete",
        "atomKind": "operator",
        "extractionMethod": "lexical"
      }
    ]
  },
  "options": {
    "detail": {
      "file": {
        "changeFacts": [
          { "factId": "delete-left" },
          { "factId": "delete-right" },
          { "factId": "insert-literal" }
        ]
      }
    }
  }
}
```
## diff rows
```json
[
  { "kind": "removed", "oldLine": 7, "newLine": "", "text": "## #x ##" },
  { "kind": "added", "oldLine": "", "newLine": 7, "text": "#x" },
  { "kind": "added", "oldLine": "", "newLine": 12, "text": "_T(\"\") str" }
]
```
## expected
```text
old:7:0-2:deleted operator · syntactic match in preproc arg
old:7:6-8:deleted operator · lexical match in preproc arg
new:12:3-5:inserted literal · lexical match in preproc arg
mergedAll=delete-left,delete-right,insert-literal
mergedCorrelated=delete-left
emptyScope=0
```
# ChangeFactRenderingKeepsSemanticAtomsWhole
## scenario
```json
{
  "operation": "change-fact-rendering"
}
```
## fact rendering
```json
{
  "lines": [
    {
      "row": {
        "kind": "removed",
        "oldLine": 6,
        "newLine": "",
        "text": "        LegacyTelemetry::Track(event.name, event.fields);"
      },
      "facts": [
        {
          "factId": "legacy",
          "kind": "delete",
          "atomKind": "identifier",
          "extractionMethod": "syntactic",
          "beforeRange": {
            "startLine": 6,
            "startColumn": 9,
            "endLine": 6,
            "endColumn": 24
          }
        },
        {
          "factId": "scope",
          "kind": "delete",
          "atomKind": "operator",
          "extractionMethod": "syntactic",
          "beforeRange": {
            "startLine": 6,
            "startColumn": 24,
            "endLine": 6,
            "endColumn": 26
          }
        },
        {
          "factId": "track",
          "kind": "delete",
          "atomKind": "identifier",
          "extractionMethod": "syntactic",
          "beforeRange": {
            "startLine": 6,
            "startColumn": 26,
            "endLine": 6,
            "endColumn": 31
          }
        }
      ]
    },
    {
      "row": {
        "kind": "added",
        "oldLine": "",
        "newLine": 6,
        "text": "        batch.Emit(event.name, event.fields);"
      },
      "facts": [
        {
          "factId": "batch",
          "kind": "insert",
          "atomKind": "identifier",
          "extractionMethod": "syntactic",
          "afterRange": {
            "startLine": 6,
            "startColumn": 9,
            "endLine": 6,
            "endColumn": 14
          }
        },
        {
          "factId": "dot",
          "kind": "insert",
          "atomKind": "operator",
          "extractionMethod": "syntactic",
          "afterRange": {
            "startLine": 6,
            "startColumn": 14,
            "endLine": 6,
            "endColumn": 15
          }
        },
        {
          "factId": "emit",
          "kind": "insert",
          "atomKind": "identifier",
          "extractionMethod": "syntactic",
          "afterRange": {
            "startLine": 6,
            "startColumn": 15,
            "endLine": 6,
            "endColumn": 19
          }
        }
      ]
    },
    {
      "row": {
        "kind": "removed",
        "oldLine": 7,
        "newLine": "",
        "text": "opaque"
      },
      "facts": [
        {
          "factId": "fallback",
          "kind": "delete",
          "atomKind": "other",
          "extractionMethod": "diff",
          "beforeRange": {
            "startLine": 7,
            "startColumn": 1,
            "endLine": 7,
            "endColumn": 7
          }
        }
      ]
    }
  ]
}
```
## expected
```text
removed:text=        LegacyTelemetry::Track(event.name, event.fields);
removed:legacy=LegacyTelemetry:changed=true
removed:scope=:::changed=true
removed:track=Track:changed=true
removed:fragments=legacy:1,scope:1,track:1
added:text=        batch.Emit(event.name, event.fields);
added:batch=batch:changed=true
added:dot=.:changed=true
added:emit=Emit:changed=true
added:fragments=batch:1,dot:1,emit:1
removed:text=opaque
removed:fallback=opaque:changed=true
removed:fragments=fallback:1
```
# ChangesCompactPatternInstancesProjectExactRailsAndReasons
## scenario
```json
{
  "operation": "changes-pattern-index"
}
```
## changes index evidence
```json
{
  "workspace": "workspace-a",
  "transform": "transform-a",
  "file": {
    "targetId": "target-a",
    "filePath": "src/service.cs",
    "patternInstances": [
      {
        "instanceId": "replace-old-api:resolved",
        "patternId": "replace-old-api",
        "status": "resolved",
        "reason": "expected-produced",
        "side": "new",
        "lineNumber": 18
      },
      {
        "instanceId": "remove-legacy-api:unresolved",
        "patternId": "remove-legacy-api",
        "status": "unresolved",
        "reason": "source-remains",
        "side": "old",
        "lineNumber": 12
      }
    ],
    "issueEvidence": [],
    "correlations": []
  },
  "rails": [
    { "kind": "removed", "oldLine": 12, "newLine": "" },
    { "kind": "added", "oldLine": "", "newLine": 18 }
  ]
}
```
## expected
```text
instances=remove-legacy-api:unresolved:unresolved:source-remains:old:12|replace-old-api:resolved:resolved:expected-produced:new:18
rails=removed:12:expected · unresolved|warning|remove-legacy-api · unresolved · source-remains;added:18:expected · resolved|success|replace-old-api · resolved · expected-produced
```
# CompactReviewWireKeysReconstructExactRuntimeIdentitiesAndTotals
## scenario
```json
{
  "operation": "review-wire-normalization"
}
```
## review index
```json
{
  "operation": "review.changes",
  "transformId": "transform",
  "transformName": "sample",
  "lastEventSequence": 12,
  "sourceIterationId": 7,
  "reviewRevision": "revision",
  "status": "ready",
  "rootGroupKeys": ["group/a"],
  "groups": {
    "group/a": {
      "groupId": "semantic-group:a",
      "label": "Group",
      "childGroupKeys": [],
      "changeKeys": ["change/a"],
      "editCount": 2,
      "stats": { "locationCount": 2, "fileCount": 2, "addedLineCount": 5, "deletedLineCount": 3 }
    }
  },
  "changeCount": 1,
  "editCount": 2,
  "fileCount": 2,
  "changes": {
    "change/a": {
      "editGroupId": "group/a",
      "label": "Change",
      "isUnclassified": false,
      "fileKeys": ["target/a\u001fsrc/a.cs", "target/b\u001fsrc/b.cs"],
      "targetIds": ["target/a", "target/b"],
      "stats": { "locationCount": 2, "fileCount": 2, "addedLineCount": 5, "deletedLineCount": 3 },
      "targetLocationCounts": [1, 1],
      "targetFileCounts": [1, 1],
      "targetAddedLineCounts": [3, 2],
      "targetDeletedLineCounts": [2, 1],
      "searchText": "group/a change src/a.cs src/b.cs target/a target/b"
    }
  },
  "diffSummary": { "changedFileCount": 2, "addedLineCount": 5, "deletedLineCount": 3 }
}
```
## review hydration
```json
{
  "change": {
    "key": "change/a", "editGroupId": "group/a", "shapeName": "syntactic",
    "label": "Change", "isUnclassified": false,
    "locationKeys": ["location/a", "location/b"], "issueKeys": [], "patternKeys": []
  },
  "locations": {
    "location/a": { "key": "location/a", "targetId": "target/a", "file": "src/a.cs", "line": 10, "oldStart": 10, "oldCount": 2, "newStart": 10, "newCount": 3 },
    "location/b": { "key": "location/b", "targetId": "target/b", "file": "src/b.cs", "line": 20, "oldStart": 20, "oldCount": 1, "newStart": 20, "newCount": 2 }
  },
  "issues": {},
  "patterns": {}
}
```
## fallback file
```json
{
  "targetId": "target",
  "filePath": "src/a.cs",
  "rawPatch": "@@ -1 +1,2 @@\n-old\n+new\n+newer",
  "editRegions": [{ "oldStart": 1, "oldCount": 1, "newStart": 1, "newCount": 2 }]
}
```
## review normalization
```json
{
  "changeKey": "change/a",
  "targetId": "target/a",
  "persistedCounts": { "newCount": 3, "oldCount": 2 },
  "fallbackCounts": { "newCount": 0, "oldCount": 2 }
}
```
## expected
```text
groupKey=group/a
groupFiles=2
changeKey=change/a
locationKeys=location/a,location/b
lines=10,20
totals=+5 -3 files=2 changes=2
targetA=1/3/2
rootLocations=0
rootLoaded=false
persistedTotals=+3 -2 loadedPatch=false
fallbackTotals=+2 -2
```
# ContractExecutionCapabilitiesPreserveDiscoveryStates
## scenario
```json
{
  "operation": "contract-execution-discovery",
  "items": [
    "available-skill",
    "missing-skill",
    "unknown-skill"
  ],
  "snapshot": {
    "resources": [
      {
        "name": "AVAILABLE-SKILL",
        "discoverable": true
      },
      {
        "name": "missing-skill",
        "discoverable": false
      }
    ]
  }
}
```
## expected
```text
available-skill:available
missing-skill:unavailable
unknown-skill:unknown
```
# ContractOptionalSectionsRenderOnlyWhenPopulated
## scenario
```json
{
  "operation": "contract-section-visibility",
  "items": [
    {
      "label": "empty",
      "contract": {}
    },
    {
      "label": "semantic",
      "contract": {
        "requirements": [
          {
            "id": "required"
          }
        ],
        "expectedPatterns": [
          {
            "id": "expected"
          }
        ],
        "validationCommands": [
          {
            "id": "build"
          }
        ]
      }
    },
    {
      "label": "skills-only",
      "contract": {
        "execution": {
          "skills": [
            "migrate-code"
          ]
        }
      }
    },
    {
      "label": "subagents-only",
      "contract": {
        "execution": {
          "subagents": [
            "build-fixer"
          ]
        }
      }
    },
    {
      "label": "mcp-only",
      "contract": {
        "execution": {
          "mcpServers": [
            "source-index"
          ]
        }
      }
    }
  ]
}
```
## expected
```text
empty:none
semantic:requirements,patterns,validations
skills-only:execution
subagents-only:execution
mcp-only:execution
```
# DashboardAPIMutationsPreserveActionContractsAndStructuredErrors
## scenario
```json
{
  "operation": "dashboard-api"
}
```
## api script
```json
{
  "requests": [
    { "kind": "put", "path": "/put", "action": "save", "body": { "value": 1 } },
    { "kind": "delete", "path": "/delete-empty", "action": "clear" },
    { "kind": "delete", "path": "/delete-body", "action": "clear", "body": { "value": 2 } },
    { "kind": "post", "path": "/post", "action": "run", "body": { "value": 3 } }
  ],
  "errors": {
    "/json-error": { "type": "json", "status": 409, "statusText": "Conflict", "error": "review_conflict", "message": "Review changed" },
    "/text-error": { "type": "text", "status": 503, "statusText": "Unavailable", "message": "unavailable" }
  }
}
```
## expected
```text
PUT:/put:save:application/json:{"value":1}
DELETE:/delete-empty:clear:<none>:<none>
DELETE:/delete-body:clear:application/json:{"value":2}
POST:/post:run:application/json:{"value":3}
jsonError=409:review_conflict:409 Conflict: Review changed
textError=503:<none>:503 Unavailable
```
# Dashboard abandoned iteration monitor scheduling
## scenario
```json
{ "operation": "abandoned-monitor-schedule" }
```
## monitor schedule
```json
{
  "now": "2026-09-01T12:00:00Z",
  "nextDiscoveryAt": "2026-09-01T12:00:30Z",
  "nextSafetySweepAt": "2026-09-01T12:30:00Z",
  "candidateChecks": [
    "2026-09-01T12:00:10Z",
    "2026-09-01T12:00:45Z"
  ],
  "pastCheck": "2026-09-01T11:59:59Z",
  "statuses": [
    "Running",
    "Queued",
    "Completed",
    "Blocked",
    "Failed",
    "Idle",
    "Planned"
  ],
  "sourceGuards": {
    "monitorMethod": "private async Task MonitorAbandonedIterationsAsync(CancellationToken cancellationToken)",
    "runMethod": "internal async Task RunAsync(CancellationToken cancellationToken)",
    "monitorRequired": [
      "DashboardManager.ListRecoveryCatalog(safetySweepDue)",
      "DashboardManager.CreateRecoveryService(",
      "CalculateAbandonedIterationMonitorDelay("
    ],
    "monitorForbidden": [
      "DashboardManager.List()",
      "DashboardManager.CreateService("
    ],
    "runRequired": [
      "var abandonedIterationMonitor = Task.CompletedTask;",
      "linkedCts.Cancel();",
      "await abandonedIterationMonitor;"
    ]
  }
}
```
## expected
```text
Candidates=Running,Queued
EarliestDelayMs=10000
MinimumDelayMs=250
DiscoveryDelayMs=30000
LightweightDiscovery=True
LifecycleOwned=True
```
# DashboardBundleContainsDiffRuntimeHelpers
## scenario
```json
{
  "operation": "dashboard-bundle-symbols",
  "options": {
    "requiredSymbols": [
      "function selectDiffFile(",
      "function replaceDiffRouteIfChanged(",
      "function diffEvidenceContext(",
      "function diffEvidenceLineChipGroups(",
      "function diffEvidenceLocationAnchors(",
      "function statusPresentationTitle(",
      "function activePageModel(",
      "function loadActivePage(",
      "function stopTransformLifecycle(",
      "function handleInvalidation(",
      "function renderProgress(",
      "function renderProgressTargets(",
      "function progressTargetBadges(",
      "function renderProgressTargetProgress(",
      "function loadProgressTargetPage(",
      "function targetApiQuery(",
      "function normalizeDashboardFactValue(",
      "target-progress-bar",
      "target-status-badges",
      "target-page-select",
      "target-window-size",
      "function renderReviewGroup(",
      "review-group-summary",
      "function renderTargetExpansionControls(",
      "function collapseExpandedTargets(",
      "function alignSideBySideDiffRows(",
      "function renderSideBySideDiffRows(",
      "function linkSideBySideHorizontalScroll(",
      "function installDiffHorizontalScrollState(",
      "function diffIndicatorTypes(",
      "function diffChangeFactsForLine(",
      "function codeShapeDetails(",
      "Code shapes",
      "function installDiffHorizontalScrollState(",
      "function clearDashboardAvailabilityControlTooltips(",
      "function diffLayoutToggleOption(",
      "function showUnavailableTransformDialog(",
      "function handleSelectedTransformUnavailable(",
      "function deselectUnavailableTransform(",
      "function unavailableTransformReason(",
      "function unavailableTransformPresentation(",
      "dashboard-unavailable-transform-message",
      "Unable to open transform",
      "expandedTargetIds",
      "targetDetails",
      "target-collapse-expanded"
    ],
    "forbiddenSymbols": [
      "Needs attention",
      "need attention",
      "selectedTargetDetail",
      "DashboardSnapshot",
      "eventOptionEvents",
      "eventInvalidatesSnapshot",
      "refreshSnapshot",
      "scopedApiPath(\"summary\")",
      "setInterval(",
      "contract-footnote",
      "function renderReviewEditGroupDelta(",
      "diffAutoExpandedFileKey",
      "diffAutoExpandSuppressedFileKey",
      "function autoExpandSelectedDiffFile(",
      "function diffEvidenceLocationIntersectsLine(",
      "function renderStatus(",
      "function renderStatusOverviewMetrics(",
      "createStatusPage",
      "renderCachedEventResources",
      "status-overview-metrics",
      "target-mix",
      "renderActivePageAvailability(\"error\", \"The selected transform is unavailable.\")",
      "setView(\"transform\")"
    ],
    "requiredStyles": [
      "grid-template-columns: var(--dashboard-row-leading-column) 42px 20px minmax(70px, 96px) minmax(120px, 1fr) 68px;",
      ".diff-hunk.diff-side-by-side {",
      ".diff-hunk.diff-side-by-side.diff-single-sided {",
      ".diff-line-gutter {",
      ".diff-code-scrolled .diff-line-gutter {",
      ".diff-change-fact {",
      ".dashboard-unavailable-transform-message {",
      ".review-group-summary {",
      ".code-shape-details {"
    ]
  }
}
```
## expected
```text
required:function selectDiffFile(=present
required:function replaceDiffRouteIfChanged(=present
required:function diffEvidenceContext(=present
required:function diffEvidenceLineChipGroups(=present
required:function diffEvidenceLocationAnchors(=present
required:function statusPresentationTitle(=present
required:function activePageModel(=present
required:function loadActivePage(=present
required:function stopTransformLifecycle(=present
required:function handleInvalidation(=present
required:function renderProgress(=present
required:function renderProgressTargets(=present
required:function progressTargetBadges(=present
required:function renderProgressTargetProgress(=present
required:function loadProgressTargetPage(=present
required:function targetApiQuery(=present
required:function normalizeDashboardFactValue(=present
required:target-progress-bar=present
required:target-status-badges=present
required:target-page-select=present
required:target-window-size=present
required:function renderReviewGroup(=present
required:review-group-summary=present
required:function renderTargetExpansionControls(=present
required:function collapseExpandedTargets(=present
required:function alignSideBySideDiffRows(=present
required:function renderSideBySideDiffRows(=present
required:function linkSideBySideHorizontalScroll(=present
required:function installDiffHorizontalScrollState(=present
required:function diffIndicatorTypes(=present
required:function diffChangeFactsForLine(=present
required:function codeShapeDetails(=present
required:Code shapes=present
required:function installDiffHorizontalScrollState(=present
required:function clearDashboardAvailabilityControlTooltips(=present
required:function diffLayoutToggleOption(=present
required:function showUnavailableTransformDialog(=present
required:function handleSelectedTransformUnavailable(=present
required:function deselectUnavailableTransform(=present
required:function unavailableTransformReason(=present
required:function unavailableTransformPresentation(=present
required:dashboard-unavailable-transform-message=present
required:Unable to open transform=present
required:expandedTargetIds=present
required:targetDetails=present
required:target-collapse-expanded=present
forbidden:Needs attention=absent
forbidden:need attention=absent
forbidden:selectedTargetDetail=absent
forbidden:DashboardSnapshot=absent
forbidden:eventOptionEvents=absent
forbidden:eventInvalidatesSnapshot=absent
forbidden:refreshSnapshot=absent
forbidden:scopedApiPath("summary")=absent
forbidden:setInterval(=absent
forbidden:contract-footnote=absent
forbidden:function renderReviewEditGroupDelta(=absent
forbidden:diffAutoExpandedFileKey=absent
forbidden:diffAutoExpandSuppressedFileKey=absent
forbidden:function autoExpandSelectedDiffFile(=absent
forbidden:function diffEvidenceLocationIntersectsLine(=absent
forbidden:function renderStatus(=absent
forbidden:function renderStatusOverviewMetrics(=absent
forbidden:createStatusPage=absent
forbidden:renderCachedEventResources=absent
forbidden:status-overview-metrics=absent
forbidden:target-mix=absent
forbidden:renderActivePageAvailability("error", "The selected transform is unavailable.")=absent
forbidden:setView("transform")=absent
required-style:grid-template-columns: var(--dashboard-row-leading-column) 42px 20px minmax(70px, 96px) minmax(120px, 1fr) 68px;=present
required-style:.diff-hunk.diff-side-by-side {=present
required-style:.diff-hunk.diff-side-by-side.diff-single-sided {=present
required-style:.diff-line-gutter {=present
required-style:.diff-code-scrolled .diff-line-gutter {=present
required-style:.diff-change-fact {=present
required-style:.dashboard-unavailable-transform-message {=present
required-style:.review-group-summary {=present
required-style:.code-shape-details {=present
```
# DashboardPreferencesSerializeWritesAndRecoverAuthoritativeState
## scenario
```json
{
  "operation": "dashboard-preferences"
}
```
## preference script
```json
{
  "initial": {
    "showReviewContext": false,
    "showMultipleCompactExamples": true,
    "diffLayout": "inline",
    "showDiffWhitespace": false,
    "showDiffEditRegions": false,
    "showDiffEvidence": true,
    "showPerTargetOutcomes": false
  },
  "patches": [
    { "showDiffWhitespace": true },
    { "showDiffEvidence": false, "showPerTargetOutcomes": true },
    { "showDiffEditRegions": true }
  ],
  "responses": [
    {
      "showReviewContext": false, "showMultipleCompactExamples": true, "diffLayout": "inline", "showDiffWhitespace": true,
      "showDiffEditRegions": false, "showDiffEvidence": true, "showPerTargetOutcomes": false
    },
    {
      "showReviewContext": false, "showMultipleCompactExamples": true, "diffLayout": "inline", "showDiffWhitespace": true,
      "showDiffEditRegions": false, "showDiffEvidence": false, "showPerTargetOutcomes": true
    }
  ],
  "failure": { "error": "save_failed", "message": "save failed", "status": 500 }
}
```
## expected
```text
writes={"showDiffWhitespace":true}|{"showDiffEvidence":false,"showPerTargetOutcomes":true}|{"showDiffEditRegions":true}
applied=010010>011010|011010>011001|011001>011101|011101>010010
orderedState=011001
recoveredState=010010
```
# Dashboard transform service reuse
## scenario
```json
{ "operation": "service-reuse" }
```
## service catalog
```json
{
  "observedAt": "2024-01-01T01:00:00Z",
  "concurrentRequests": 8,
  "firstFactoryFailure": "Transient factory failure.",
  "movedDatabaseFile": "alpha-one-moved.db",
  "sourceGuards": {
    "routeMethod": "private async Task HandleWorkspaceRouteAsync(HttpListenerContext context, CancellationToken cancellationToken)",
    "serviceMethod": "internal static TransformService CreateService(",
    "serviceFactoryMethod": "private static TransformService CreateServiceFromIdentity(",
    "directDatabasePath": ["new TransformService(settings, databasePath: identity.DatabasePath)"],
    "resourceRouteRequired": ["workspace.Transforms.FirstOrDefault", "DashboardManager.CreateService(workspace.Workspace, transform)"],
    "resourceRouteForbidden": ["DashboardManager.GetWorkspace(workspaceId)", "CreateService(workspace)"],
    "catalogListRequired": ["DashboardManager.GetWorkspaceWithTransforms(workspaceId).Transforms"],
    "threadSafeServiceRequired": ["transformServices.TryGetValue", "LazyThreadSafetyMode.ExecutionAndPublication"],
    "threadSafeFactoryRequired": ["settings.Load()"]
  },
  "transformIds": {
    "primary": "alpha-one",
    "secondary": "alpha-two",
    "beta": "beta-one",
    "retry": "retry-one"
  },
  "paths": {
    "firstDataRoot": "compose-data-1",
    "secondDataRoot": "compose-data-2",
    "alphaWorkspace": "workspace-alpha",
    "betaWorkspace": "workspace-beta",
    "movedAlphaWorkspace": "workspace-alpha-moved",
    "retryWorkspace": "workspace-retry"
  },
  "workspaces": [
    { "key": "alpha", "displayName": "Alpha" },
    { "key": "beta", "displayName": "Beta" },
    { "key": "retry", "displayName": "Retry" }
  ],
  "transforms": [
    { "id": "alpha-one", "workspace": "alpha", "name": "Alpha one", "currentStatus": "Planned", "statusLabel": "Ready", "statusTone": "neutral", "targetCount": 1 },
    { "id": "alpha-two", "workspace": "alpha", "name": "Alpha two", "currentStatus": "Planned", "statusLabel": "Ready", "statusTone": "neutral", "targetCount": 1 },
    { "id": "beta-one", "workspace": "beta", "name": "Beta one", "currentStatus": "Planned", "statusLabel": "Ready", "statusTone": "neutral", "targetCount": 1 },
    { "id": "retry-one", "workspace": "retry", "name": "Retry one", "currentStatus": "Planned", "statusLabel": "Ready", "statusTone": "neutral", "targetCount": 1 }
  ]
}
```
## expected
```text
sameTransform=true
concurrentSingleLazy=true
directDatabasePath=true
differentTransforms=true
factoryFailureRetry=true
databasePathChange=true
dataRootChange=true
workspaceIdentityChange=true
deletionPrunes=true
resourceRouteDirect=true
catalogListNoServices=true
threadSafeLazy=true
```
# Dashboard transport compression
## scenario
```json
{ "operation": "transport-compression" }
```
## transport matrix
```json
{
  "largePayload": { "character": "a", "length": 8192 },
  "smallPayload": { "character": "b", "length": 4095 },
  "acceptEncoding": {
    "gzip": "br;q=0.8, GZiP; q=0.5",
    "plain": "br, deflate;q=0.5",
    "disabled": "br;q=0.5, GZIP; q=0",
    "wildcard": "br;q=0.8, *;q=0.2",
    "wildcardOverride": "*;q=1, gzip;q=0",
    "identityDisabled": "identity;q=0, *;q=0.5",
    "invalidOverride": "*;q=1, gzip;q=invalid",
    "small": "gzip"
  }
}
```
## expected
```text
large-gzip compressed=true roundTrip=true smaller=true
large-plain compressed=false unchanged=true
q0 compressed=false unchanged=true
wildcard compressed=true
gzip-override compressed=false
identity-q0 compressed=true
invalid-gzip-override compressed=false
small compressed=false unchanged=true
vary=Accept-Encoding contentLength=true
```
# Dashboard workspace catalog projection
## scenario
```json
{ "operation": "catalog-projection" }
```
## workspace catalog
```json
{
  "dataRoot": "compose-data",
  "alphaWorkspace": "workspace-alpha",
  "zuluWorkspace": "workspace-zulu",
  "createdAt": "2024-01-01T01:00:00Z",
  "sourceGuards": {
    "routeMethod": "internal static DashboardWorkspaceListResult BuildWorkspaceList()",
    "catalogMethod": "internal static DashboardListResult List()",
    "catalogOnlyRouteRequired": ["DashboardManager.List()"],
    "catalogOnlyCatalogRequired": ["OpenCatalogService().GetSnapshot()"],
    "noTransformServicesRouteForbidden": ["CreateService("],
    "noTransformServicesCatalogForbidden": ["CreateService(", "new TransformService"],
    "noFullReadModelsRouteForbidden": ["GetTransformDashboard"],
    "noFullReadModelsCatalogForbidden": ["GetTransformDashboard", "CreateTransformReadModelContext"]
  },
  "workspaces": [
    { "role": "zulu", "id": "workspace-zulu", "displayName": "Zulu workspace", "lastSeenHourOffset": 2 },
    { "role": "alpha", "id": "workspace-alpha", "displayName": "Alpha workspace", "lastSeenHourOffset": 1 }
  ],
  "transforms": [
    {
      "id": "transform-2", "workspaceId": "workspace-alpha", "name": "Able transform",
      "database": "missing-transform.db", "currentStatus": "Planned",
      "statusLabel": "Transform ready", "statusTone": "info",
      "targetCount": 4, "completedTargetCount": 1, "changedFileCount": 2,
      "createdHourOffset": 0, "updatedHourOffset": 48, "lastOpenedMinuteOffset": 2882
    },
    {
      "id": "transform-1", "workspaceId": "workspace-alpha", "name": "Zed transform",
      "database": "invalid", "currentStatus": "Completed",
      "statusLabel": "Transform needs review", "statusTone": "warning",
      "targetCount": 7, "completedTargetCount": 6, "changedFileCount": 5,
      "createdHourOffset": 1, "updatedHourOffset": 48, "lastOpenedMinuteOffset": 2881
    },
    {
      "id": "transform-3", "workspaceId": "workspace-zulu", "name": "Running transform",
      "database": "missing-transform.db", "currentStatus": "Running",
      "statusLabel": "Transform in progress", "statusTone": "info",
      "targetCount": 3, "completedTargetCount": 1, "changedFileCount": 4,
      "createdHourOffset": 2, "updatedHourOffset": 24, "lastOpenedMinuteOffset": 2883
    }
  ]
}
```
## malformed workspace settings
```json
{ invalid workspace settings
```
## malformed transform database
```text
not a sqlite database
```
## expected
```text
# Route projection
WorkspaceOrder=Alpha workspace,Zulu workspace
PoisonedWorkspaceSettingsIgnored=true
InvalidDatabaseVisible=true
MissingDatabaseVisible=true
TransformCount=3
RecoveryCatalog=active:transform-3 safety:transform-1,transform-2,transform-3
# workspace-alpha
Workspace=Alpha workspace|<root>/workspace-alpha|2024-01-01T02:00:00+00:00
Transform=transform-1|workspace=workspace-alpha|name=Zed transform|status=Completed|presentation=incompatible/Incompatible database/warning/Incompatible|compatibility=True/True|availability=False/False|counts=6/7/5|state=<root>/compose-data/transforms/alpha|db=<root>/compose-data/transforms/alpha/invalid-transform.db|times=2024-01-01T02:00:00Z/2024-01-03T01:00:00Z/2024-01-03T01:01:00Z
Transform=transform-2|workspace=workspace-alpha|name=Able transform|status=Planned|presentation=unavailable/Unavailable transform/warning/Unavailable|compatibility=False/False|availability=True/True|counts=1/4/2|state=<root>/compose-data/transforms/alpha|db=<root>/compose-data/transforms/alpha/missing-transform.db|times=2024-01-01T01:00:00Z/2024-01-03T01:00:00Z/2024-01-03T01:02:00Z
# workspace-zulu
Workspace=Zulu workspace|<root>/workspace-zulu|2024-01-01T03:00:00+00:00
Transform=transform-3|workspace=workspace-zulu|name=Running transform|status=Running|presentation=unavailable/Unavailable transform/warning/Unavailable|compatibility=False/False|availability=True/True|counts=1/3/4|state=<root>/compose-data/transforms/zulu|db=<root>/compose-data/transforms/zulu/missing-transform.db|times=2024-01-01T03:00:00Z/2024-01-02T01:00:00Z/2024-01-03T01:03:00Z
# Source guard
CatalogOnly=True
NoTransformServices=True
NoFullReadModels=True
```
# DiffEvidenceAddedRowIgnoresRemovedLineSameNumber
## scenario
```json
{
  "operation": "diff-evidence-line-chips"
}
```
## pattern rail
```json
{
  "line": {
    "kind": "added",
    "oldLine": "",
    "newLine": 12
  },
  "items": [
    {
      "patternId": "retarget-framework",
      "role": "expected",
      "title": "Retarget framework",
      "locations": [
        {
          "key": "old-12",
          "instanceId": "retarget-framework:old",
          "status": "resolved",
          "reason": "source-removed",
          "snippet": "<TargetFramework>net472</TargetFramework>",
          "anchors": [
            {
              "side": "old",
              "rowKind": "removed",
              "startLineNumber": 12,
              "snippet": "<TargetFramework>net472</TargetFramework>"
            }
          ]
        }
      ]
    }
  ]
}
```
## expected
```text
<empty>
```
# DiffEvidenceDuplicateChipsAggregate
## scenario
```json
{
  "operation": "diff-evidence-line-chips"
}
```
## pattern rail
```json
{
  "line": {
    "kind": "removed",
    "oldLine": 7,
    "newLine": ""
  },
  "items": [
    {
      "patternId": "remove-system-web",
      "role": "expected",
      "title": "Remove System.Web reference",
      "locations": [
        {
          "key": "system-web-reference-a",
          "instanceId": "remove-system-web:old",
          "status": "resolved",
          "reason": "source-removed",
          "snippet": "<Reference Include=\"System.Web\" />",
          "anchors": [
            {
              "side": "old",
              "rowKind": "removed",
              "startLineNumber": 7,
              "snippet": "<Reference Include=\"System.Web\" />"
            }
          ]
        }
      ]
    },
    {
      "patternId": "remove-request-context",
      "role": "expected",
      "title": "System.Web request context removal",
      "locations": [
        {
          "key": "system-web-reference-b",
          "instanceId": "remove-request-context:old",
          "status": "unresolved",
          "reason": "source-remains",
          "snippet": "<Reference Include=\"System.Web\" />",
          "anchors": [
            {
              "side": "old",
              "rowKind": "removed",
              "startLineNumber": 7,
              "snippet": "<Reference Include=\"System.Web\" />"
            }
          ]
        }
      ]
    }
  ]
}
```
## expected
```text
pattern evidence ×2 tone=warning count=2 title=mixed (2x) — expected · resolved; expected · unresolved; Remove System.Web reference; System.Web request context removal; <Reference Include="System.Web" /> tooltip=remove-system-web · resolved · source-removed; remove-request-context · unresolved · source-remains
```
# DiffEvidenceForbiddenAddedRowIsWarning
## scenario
```json
{
  "operation": "diff-evidence-line-chips"
}
```
## pattern rail
```json
{
  "line": {
    "kind": "added",
    "oldLine": "",
    "newLine": 18
  },
  "items": [
    {
      "patternId": "hardcoded-currency",
      "role": "forbidden",
      "title": "Hardcoded configuration values",
      "locations": [
        {
          "key": "currency-18",
          "instanceId": "hardcoded-currency:new",
          "status": "unresolved",
          "reason": "forbidden-introduced",
          "snippet": "\"InvoiceCurrency\": \"USD\",",
          "anchors": [
            {
              "side": "new",
              "rowKind": "added",
              "startLineNumber": 18,
              "snippet": "\"InvoiceCurrency\": \"USD\","
            }
          ]
        }
      ]
    }
  ]
}
```
## expected
```text
forbidden · unresolved tone=warning count=1 title=Hardcoded configuration values: "InvoiceCurrency": "USD", tooltip=hardcoded-currency · unresolved · forbidden-introduced
```
# DiffEvidenceRemovedRowIgnoresAddedLineSameNumber
## scenario
```json
{
  "operation": "diff-evidence-line-chips"
}
```
## pattern rail
```json
{
  "line": {
    "kind": "removed",
    "oldLine": 12,
    "newLine": ""
  },
  "items": [
    {
      "patternId": "retarget-framework",
      "role": "expected",
      "title": "Retarget framework",
      "locations": [
        {
          "key": "new-12",
          "instanceId": "retarget-framework:new",
          "status": "unverified",
          "reason": "fact-unavailable",
          "snippet": "<TargetFramework>net10.0</TargetFramework>",
          "anchors": [
            {
              "side": "new",
              "rowKind": "added",
              "startLineNumber": 12,
              "snippet": "<TargetFramework>net10.0</TargetFramework>"
            }
          ]
        }
      ]
    }
  ]
}
```
## expected
```text
<empty>
```
# DiffEvidenceWorkspaceScanHasNoInlineChip
## scenario
```json
{
  "operation": "diff-evidence-line-chips"
}
```
## pattern rail
```json
{
  "line": {
    "kind": "added",
    "oldLine": "",
    "newLine": 22
  },
  "items": [
    {
      "patternId": "current-only-config",
      "role": "expected",
      "title": "Current only configuration",
      "locations": [
        {
          "key": "current-only-config:current",
          "instanceId": "current-only-config:current",
          "status": "unverified",
          "reason": "source-unavailable",
          "snippet": "builder.Configuration.AddJsonFile(\"appsettings.json\");",
          "anchors": []
        }
      ]
    }
  ]
}
```
## expected
```text
<empty>
```
# DiffRouteDeepLinkPreservesEvidenceReturnContext
## scenario
```json
{
  "operation": "diff-route",
  "workspace": "workspace-1",
  "transform": "transform-1",
  "overrides": {
    "target": "dotnet-modernization",
    "file": {
      "targetId": "dotnet-modernization",
      "filePath": "src/Old.Payments.Core/App.config"
    },
    "returnTo": "evidence-pattern",
    "returnTarget": "dotnet-modernization",
    "returnPattern": "remove-old-config-files"
  }
}
```
## expected
```text
#diff?target=dotnet-modernization&fileTarget=dotnet-modernization&file=src%2FOld.Payments.Core%2FApp.config&from=evidence-pattern&returnTarget=dotnet-modernization&returnPattern=remove-old-config-files&workspace=workspace-1&transform=transform-1
```
# DiffRouteIgnoresSelectedStateWithoutExplicitFileOverride
## scenario
```json
{
  "operation": "diff-route",
  "workspace": "workspace-1",
  "transform": "transform-1",
  "initial": {
    "diffTargetFilter": "dotnet-modernization"
  },
  "selectedFile": {
    "targetId": "dotnet-modernization",
    "filePath": "src/Old.Payments.Core/App.config"
  }
}
```
## expected
```text
#diff?target=dotnet-modernization&workspace=workspace-1&transform=transform-1
```
# DiffShapePresentationUsesServerAggregation
## scenario
```json
{
  "operation": "diff-shape-presentation",
  "file": {
    "diffStructure": {
      "shapeSets": [
        {
          "id": "s1",
          "language": "json",
          "shapes": [
            { "name": "concrete", "key": "c1", "representation": "string[\"value\"]" }
          ]
        },
        {
          "id": "s2",
          "language": "csharp",
          "shapes": [
            { "name": "syntactic", "key": "s2", "representation": "identifier" }
          ]
        }
      ],
      "editRegions": [
        {
          "index": 1,
          "oldStart": 10,
          "oldCount": 1,
          "newStart": 10,
          "newCount": 1,
          "beforeShapeSetId": "s1",
          "afterShapeSetId": "s1"
        },
        {
          "index": 2,
          "oldStart": 20,
          "oldCount": 0,
          "newStart": 20,
          "newCount": 1,
          "afterShapeSetId": "s2"
        }
      ],
      "shapePairs": [
        {
          "beforeShapeSetId": "s1",
          "afterShapeSetId": "s1",
          "occurrenceCount": 3
        },
        {
          "afterShapeSetId": "s2",
          "occurrenceCount": 1
        }
      ]
    }
  },
  "location": {
    "raw": {
      "evidenceStartLine": 20,
      "evidenceEndLine": 20
    }
  }
}
```
## expected
```text
json>json:3
none>csharp:1
scoped=none>csharp:1
```
# DirectionalViewportHydrationAnticipatesAndBoundsMaterialization
## scenario
```json
{
  "operation": "directional-viewport-hydration"
}
```
## viewport inputs
```json
{
  "viewportHeight": 200,
  "itemCount": 10,
  "itemHeight": 100,
  "scrollTop": 400,
  "focusKey": "9",
  "suppressKey": "4",
  "options": {
    "marginPixels": 50,
    "prefetchAheadViewports": 3,
    "maxPrefetchAheadViewports": 8,
    "prefetchBehindViewports": 1,
    "lookaheadMilliseconds": 500,
    "retentionViewports": 2,
    "maxMaterialized": 4,
    "concurrency": 2
  }
}
```
## expected
```text
initialPrefetched=0,1,2,3,4
initialMaterialized=0,1,2
forwardDirection=1
forwardAhead=8
forwardPrefetched=0,1,2,3,4,5,6,7,8,9
forwardMaterialized=3,4,5,6
evicted=0,1,2
focusedMaterialized=4,5,6,9
focusedCount=4
afterSuppression=5,6,9,3
disabledMaterialized=0
rematerialized=3,5,6
prefetchOrder=0,1,2,3,4,5,6,7,8,9
```
# DisplayFilteringAppliesExactDebugSeverity
## scenario
```json
{
  "operation": "display-filter",
  "initial": {
    "eventSeverityFilter": "debug",
    "eventWindowLimit": 250
  },
  "events": [
    {
      "sequence": 1,
      "severity": "debug",
      "category": "agents",
      "kind": "agent.tool.started",
      "summary": "Tool started"
    },
    {
      "sequence": 2,
      "severity": "info",
      "category": "governance",
      "kind": "decision.evidence",
      "summary": "Decision evidence collected"
    },
    {
      "sequence": 3,
      "severity": "warning",
      "category": "review",
      "kind": "review.claim.rejected",
      "summary": "Claim rejected"
    },
    {
      "sequence": 4,
      "severity": "error",
      "category": "execution",
      "kind": "target.failed",
      "summary": "Target failed"
    }
  ]
}
```
## expected
```text
1:debug:agent.tool.started:Tool started
```
# DisplayFilteringAppliesToCurrentServerWindow
## scenario
```json
{
  "operation": "display-filter",
  "initial": {
    "eventSeverityFilter": "info+",
    "eventWindowLimit": 250
  },
  "events": [
    {
      "sequence": 1,
      "severity": "debug",
      "category": "agents",
      "kind": "agent.tool.started",
      "summary": "Tool started"
    },
    {
      "sequence": 2,
      "severity": "info",
      "category": "governance",
      "kind": "decision.evidence",
      "summary": "Decision evidence collected"
    },
    {
      "sequence": 3,
      "severity": "warning",
      "category": "review",
      "kind": "review.claim.rejected",
      "summary": "Claim rejected"
    },
    {
      "sequence": 4,
      "severity": "error",
      "category": "execution",
      "kind": "target.failed",
      "summary": "Target failed"
    }
  ]
}
```
## expected
```text
2:info:decision.evidence:Decision evidence collected
3:warning:review.claim.rejected:Claim rejected
4:error:target.failed:Target failed
```
# DropdownLayoutClampsWideMenuToPanel
## scenario
```json
{
  "operation": "dropdown-layout",
  "hostRect": {
    "left": 700,
    "width": 120
  },
  "bounds": {
    "left": 100,
    "right": 760
  },
  "measuredWidth": 300
}
```
## expected
```text
left=-240px
width=300px
minWidth=120px
maxWidth=660px
```
# DurationFormattingUsesCompactUnits
## scenario
```json
{
  "operation": "duration-format",
  "items": [
    0,
    0.000001,
    0.000999,
    0.001,
    0.125,
    0.999999,
    1,
    5,
    70,
    746.3,
    999,
    1000,
    9999,
    10000,
    59949,
    59999,
    60000,
    105000,
    3599499,
    3599999,
    3600000,
    5275000,
    14685000
  ]
}
```
## expected
```text
0=0ns
0.000001=1ns
0.000999=999ns
0.001=1µs
0.125=125µs
0.999999=1000µs
1=1ms
5=5ms
70=70ms
746.3=746.3ms
999=999ms
1000=1s
9999=10s
10000=10s
59949=59.9s
59999=1m 0s
60000=1m 0s
105000=1m 45s
3599499=59m 59s
3599999=1h 0m
3600000=1h 0m
5275000=1h 27m
14685000=4h 4m
```
# EventApiQueryEncodesFilters
## scenario
```json
{
  "operation": "event-api-query",
  "initial": {
    "eventTargetFilter": "dotnet-modernization",
    "eventCategoryFilter": "agents",
    "eventSeverityFilter": "info+",
    "eventKindFilter": "tool",
    "eventWindowLimit": 250,
    "eventPageIndex": 3,
    "eventSearch": "Tool Started"
  }
}
```
## expected
```text
limit=250&page=3&targetId=dotnet-modernization&category=agents&severity=info%2B&kind=tool&q=tool+started
```
# EventDetailFactsKeepGenericEdgesStable
## scenario
```json
{
  "operation": "event-detail-fact-order",
  "events": [
    {
      "sequence": 160,
      "kind": "agent.tool.completed",
      "category": "agents",
      "targetId": "default",
      "iterationId": 1,
      "pass": 1,
      "status": "failed",
      "decision": "resume",
      "timestamp": "2026-08-26T03:14:30Z",
      "attributesJson": "{\"toolName\":\"view\",\"toolFamily\":\"read\"}"
    }
  ]
}
```
## expected
```text
Sequence > Kind > Category > Target > Iteration > Pass > Tool > Family > Outcome > Status > Timestamp
```
# EventInsightsKeepZeroPhaseTimingUnallocated
## scenario
```json
{
  "operation": "event-insights",
  "insights": {
    "iterationId": 1,
    "iterationCount": 1,
    "latestIterationWallClockMs": 0,
    "latestIterationModelDurationMs": 0,
    "wallClockMs": 0,
    "executionMs": 0,
    "reviewMs": 0,
    "otherMs": 0,
    "eventCount": 0,
    "modelUsage": []
  }
}
```
## expected
```text
Alerts=none
Total runtime=0ns (0ns model time)
Slowest phase=N/A (No timing yet)
Phases=Execution:0ns:0.0%|Review:0ns:0.0%|Other:0ns:0.0%
ModelMeta=Requested:auto
Models=none
Activity=Iterations:1
TargetActivity=none
```
# EventInsightsSummarizeTheTransformAndLatestRunIndependentlyOfFilters
## scenario
```json
{
  "operation": "event-insights",
  "insights": {
    "iterationId": 42,
    "iterationCount": 42,
    "latestSelectedTargetCount": 3,
    "latestCatalogTargetCount": 12,
    "targetExecutionCount": 3,
    "latestIterationWallClockMs": 48000,
    "latestIterationModelDurationMs": 12000,
    "requestedModel": "auto",
    "modelUsage": [
      {
        "model": "claude-sonnet-4.6",
        "reasoningEffort": "medium",
        "callCount": 10,
        "durationMs": 70000,
        "inputTokens": 80000,
        "outputTokens": 10000,
        "aiCredits": 1.25
      },
      {
        "model": "gpt-5.5",
        "reasoningEffort": "medium",
        "callCount": 1,
        "durationMs": 100,
        "inputTokens": 1000,
        "outputTokens": 100,
        "aiCredits": 0.1
      },
      {
        "model": "gpt-5.5",
        "reasoningEffort": "high",
        "callCount": 2,
        "durationMs": 10900,
        "inputTokens": 12800,
        "outputTokens": 2400,
        "aiCredits": 0.3
      }
    ],
    "passCount": 4,
    "wallClockMs": 196000,
    "executionMs": 77000,
    "reviewMs": 93670,
    "otherMs": 25330,
    "eventCount": 728,
    "assistantTurnCount": 18,
    "promptCount": 3,
    "modelCallCount": 13,
    "modelDurationMs": 81000,
    "inputTokens": 93800,
    "outputTokens": 12500,
    "toolCallCount": 74,
    "subagentCount": 7,
    "skillInvocationCount": 19,
    "mcpToolCallCount": 1,
    "editCount": 9,
    "classifiedFileCount": 6,
    "diffCount": 9,
    "addedLineCount": 120,
    "deletedLineCount": 30,
    "validationCount": 6,
    "warningCount": 10,
    "errorCount": 2
  }
}
```
## expected
```text
Alerts=warning:10 warnings|error:2 errors
Total runtime=3m 16s (1m 21s model time)
Latest iteration=48s (12s model time)
Slowest phase=Review (1m 34s)
Phases=Execution:1m 17s:39.3%|Review:1m 34s:47.8%|Other:25.3s:12.9%
ModelMeta=Requested:auto|Assistant turns:18|Prompts sent:3|Subagents launched:7|Skills invoked:19|Tools called:74|MCP tools called:1
Models=claude-sonnet-4.6:medium:10:1m 10s:90K:1|gpt-5.5:high:2:10.9s:15.2K:0|gpt-5.5:medium:1:100ms:1,100:0
Activity=Iterations:42|Files changed:6:+120:−30
TargetActivity=Selected:3 of 12|Executions:3|Passes:4|Validations:6
```
# EventJSONPayloadKeepsTheEnvelopeAndDecodesAttributes
## scenario
```json
{
  "operation": "event-json-payload",
  "events": [
    {
      "eventId": "evt-attributed",
      "sequence": 10,
      "iterationId": 2,
      "targetId": "target-a",
      "kind": "agent.tool.completed",
      "status": "completed",
      "summary": "Tool completed.",
      "attributesJson": "{\"toolName\":\"compose\",\"durationMs\":25}"
    },
    {
      "eventId": "evt-plain",
      "sequence": 11,
      "iterationId": 2,
      "targetId": "target-a",
      "kind": "target.completed",
      "status": "Completed",
      "decision": "Done",
      "summary": "Target `target-a` execution completed"
    },
    {
      "eventId": "evt-malformed",
      "sequence": 12,
      "kind": "agent.session.info",
      "summary": "Malformed attributes retained.",
      "attributesJson": "{not-json}"
    }
  ]
}
```
## expected
```text
{
  "eventId": "evt-attributed",
  "sequence": 10,
  "iterationId": 2,
  "targetId": "target-a",
  "kind": "agent.tool.completed",
  "status": "completed",
  "summary": "Tool completed.",
  "attributes": {
    "toolName": "compose",
    "durationMs": 25
  }
}
---
{
  "eventId": "evt-plain",
  "sequence": 11,
  "iterationId": 2,
  "targetId": "target-a",
  "kind": "target.completed",
  "status": "Completed",
  "decision": "Done",
  "summary": "Target `target-a` execution completed"
}
---
{
  "eventId": "evt-malformed",
  "sequence": 12,
  "kind": "agent.session.info",
  "summary": "Malformed attributes retained.",
  "attributes": "{not-json}"
}
```
# EventModelCallMetricsPresentAssistantUsage
## scenario
```json
{
  "operation": "assistant-usage-metrics",
  "snapshot": {
    "model": "gpt-5.5",
    "durationMs": 728000,
    "timeToFirstTokenMs": 726500,
    "interTokenLatencyMs": 136.4,
    "inputTokens": 5200,
    "outputTokens": 11,
    "reasoningTokens": 7,
    "cacheReadTokens": 4900,
    "cacheWriteTokens": 100,
    "reasoningEffort": "medium",
    "finishReason": "tool_calls"
  }
}
```
## expected
```text
# Token breakdown
Input=5,200
Output=11
Cached input=4,900 (94.2%)
Cache write=100 (1.9%)
# Metrics
Duration=12m 8s
First token=12m 7s
Token interval=136.4ms
Finish reason=Tool calls
```
# EventRouteKeepsPlusEncodedAndContextMerged
## scenario
```json
{
  "operation": "events-route",
  "workspace": "workspace-1",
  "transform": "transform-1",
  "overrides": {
    "severity": "debug+",
    "page": 3,
    "show": 250,
    "kind": "tool",
    "event": 8
  }
}
```
## expected
```text
#progress?severity=debug%2B&event=8&workspace=workspace-1&transform=transform-1
```
# EventRouteParamsHydrateFilterState
## scenario
```json
{
  "operation": "route-state",
  "params": "severity=debug%2B&kind=tool&page=3&event=8&q=Tool"
}
```
## expected
```text
target=all category=all severity=debug+ kind=all show=250 page=1 search=<empty>
event=8
selected=<none>
scroll=8
expanded=<none>
```
# EventSessionUsagePresentsContextMetrics
## scenario
```json
{
  "operation": "session-usage-metrics",
  "snapshot": {
    "currentTokens": 5500,
    "tokenLimit": 272000,
    "messagesLength": 4,
    "conversationTokens": 4000,
    "systemTokens": 900,
    "toolDefinitionsTokens": 600
  }
}
```
## expected
```text
# Context window
Used=5,500
Limit=272,000
Utilization=2%
Messages=4
# Token breakdown
Conversation=4,000
System=900
Tools=600
```
# EventTonesUsePersistedSeverity
## scenario
```json
{
  "operation": "event-tone",
  "events": [
    {
      "sequence": 1,
      "category": "governance",
      "severity": "info",
      "kind": "decision.decided",
      "status": "Resume",
      "decision": "Resume",
      "summary": "Decision resumes."
    },
    {
      "sequence": 2,
      "category": "governance",
      "severity": "info",
      "kind": "decision.decided",
      "status": "Done",
      "decision": "Done",
      "summary": "Decision passed."
    },
    {
      "sequence": 3,
      "category": "governance",
      "severity": "info",
      "kind": "decision.decided",
      "status": "Blocked",
      "decision": "Blocked",
      "summary": "Decision blocked."
    },
    {
      "sequence": 4,
      "category": "governance",
      "severity": "info",
      "kind": "decision.decided",
      "status": "Failed",
      "decision": "Failed",
      "summary": "Decision failed."
    },
    {
      "sequence": 5,
      "category": "governance",
      "severity": "info",
      "kind": "decision.evidence",
      "status": "evidence",
      "summary": "Decision evidence collected."
    },
    {
      "sequence": 6,
      "category": "review",
      "severity": "info",
      "kind": "review.completed",
      "status": "completed",
      "summary": "Review completed."
    },
    {
      "sequence": 8,
      "category": "evidence",
      "severity": "info",
      "kind": "evidence.workspace.diff.completed",
      "status": "completed",
      "summary": "Workspace diff completed."
    },
    {
      "sequence": 9,
      "category": "evidence",
      "severity": "debug",
      "kind": "evidence.diff.reconcile.completed",
      "status": "completed",
      "summary": "Changed-file evidence reconciled."
    },
    {
      "sequence": 10,
      "category": "agents",
      "severity": "debug",
      "kind": "agent.tool.started",
      "summary": "Tool started."
    },
    {
      "sequence": 11,
      "category": "agents",
      "severity": "debug",
      "kind": "agent.assistant.turn.started",
      "status": "started",
      "summary": "Assistant turn started."
    },
    {
      "sequence": 12,
      "category": "agents",
      "severity": "debug",
      "kind": "agent.input.user.requested",
      "status": "requested",
      "summary": "User input requested."
    },
    {
      "sequence": 13,
      "category": "agents",
      "severity": "debug",
      "kind": "agent.permission.completed",
      "status": "completed",
      "summary": "Permission completed."
    },
    {
      "sequence": 14,
      "category": "agents",
      "severity": "debug",
      "kind": "agent.hook.completed",
      "status": "completed",
      "summary": "Hook completed."
    },
    {
      "sequence": 15,
      "category": "agents",
      "severity": "error",
      "kind": "agent.model.failure",
      "status": "failed",
      "summary": "Model call failed."
    },
    {
      "sequence": 16,
      "category": "agents",
      "severity": "debug",
      "kind": "agent.session.health",
      "status": "usage",
      "summary": "Session usage updated."
    },
    {
      "sequence": 17,
      "category": "agents",
      "severity": "info",
      "kind": "agent.subagent.completed",
      "status": "completed",
      "summary": "Subagent completed."
    },
    {
      "sequence": 18,
      "category": "agents",
      "severity": "debug",
      "kind": "agent.environment.skills.loaded",
      "status": "loaded",
      "summary": "Session skills loaded."
    },
    {
      "sequence": 19,
      "category": "agents",
      "severity": "debug",
      "kind": "agent.workspace.file.changed",
      "status": "Updated",
      "summary": "Workspace file changed."
    },
    {
      "sequence": 20,
      "category": "agents",
      "severity": "debug",
      "kind": "agent.external.mcp.server.status",
      "status": "running",
      "summary": "MCP server status changed."
    },
    {
      "sequence": 21,
      "category": "agents",
      "severity": "debug",
      "kind": "agent.tool.started",
      "status": "started",
      "summary": "Tool `compose` started",
      "attributes": {
        "toolName": "compose",
        "toolFamily": "compose",
        "sdkEventSource": "externalTool"
      }
    },
    {
      "sequence": 22,
      "category": "agents",
      "severity": "debug",
      "kind": "agent.tool.skill.completed",
      "status": "completed",
      "summary": "Skill `migration-helper` invoked",
      "attributes": {
        "toolName": "skill",
        "toolFamily": "skill",
        "skillName": "migration-helper"
      }
    },
    {
      "sequence": 23,
      "category": "agents",
      "severity": "info",
      "kind": "agent.skill.invoked",
      "status": "invoked",
      "summary": "Skill `migration-helper` invoked",
      "attributes": {
        "name": "migration-helper"
      }
    },
    {
      "sequence": 24,
      "category": "agents",
      "severity": "debug",
      "kind": "agent.tool.mcp.completed",
      "status": "completed",
      "summary": "MCP tool `source-index/find_symbol` completed",
      "attributes": {
        "toolName": "source-index-find_symbol",
        "toolFamily": "mcp",
        "mcpServerName": "source-index",
        "mcpToolName": "find_symbol"
      }
    },
    {
      "sequence": 25,
      "category": "agents",
      "severity": "warning",
      "kind": "agent.tool.subagent.completed",
      "status": "denied",
      "reason": "denied",
      "summary": "Subagent `build-fixer` launch denied",
      "attributes": {
        "toolName": "task",
        "toolFamily": "subagent",
        "subagentType": "build-fixer",
        "subagentName": "fix-build",
        "subagentMode": "background",
        "errorCode": "denied",
        "errorMessage": "Subagent launch was denied."
      }
    },
    {
      "sequence": 26,
      "category": "execution",
      "severity": "info",
      "kind": "target.pass.completed",
      "status": "completed",
      "summary": "Target pass completed."
    },
    {
      "sequence": 27,
      "category": "classification",
      "severity": "debug",
      "kind": "classification.mechanical.completed",
      "status": "completed",
      "summary": "Mechanical classification completed."
    },
    {
      "sequence": 28,
      "category": "evidence",
      "severity": "debug",
      "kind": "evidence.validation.completed",
      "status": "completed",
      "summary": "Validation completed."
    }
  ]
}
```
## expected
```text
1 decision.decided filter=decision label=Decision iconName=decision-diamond status=Resume decision=Resume severityTone=info rail=info icon=info
2 decision.decided filter=decision label=Decision iconName=decision-diamond status=Done decision=Done severityTone=info rail=info icon=info
3 decision.decided filter=decision label=Decision iconName=decision-diamond status=Blocked decision=Blocked severityTone=info rail=info icon=info
4 decision.decided filter=decision label=Decision iconName=decision-diamond status=Failed decision=Failed severityTone=info rail=info icon=info
5 decision.evidence filter=decision label=Decision iconName=decision-diamond status=evidence decision=<none> severityTone=info rail=info icon=info
6 review.completed filter=review label=Review iconName=check-circle status=completed decision=<none> severityTone=info rail=info icon=info
8 evidence.workspace.diff.completed filter=diff label=Diff iconName=file-diff status=completed decision=<none> severityTone=info rail=info icon=info
9 evidence.diff.reconcile.completed filter=diff label=Diff iconName=file-diff status=completed decision=<none> severityTone=neutral rail=none icon=none
10 agent.tool.started filter=tool label=Tool iconName=wrench status=<none> decision=<none> severityTone=neutral rail=none icon=none
11 agent.assistant.turn.started filter=assistant label=Assistant iconName=bot status=started decision=<none> severityTone=neutral rail=none icon=none
12 agent.input.user.requested filter=input label=Input iconName=prompt-message status=requested decision=<none> severityTone=neutral rail=none icon=none
13 agent.permission.completed filter=permission label=Permission iconName=lock status=completed decision=<none> severityTone=neutral rail=none icon=none
14 agent.hook.completed filter=hook label=Hook iconName=hook status=completed decision=<none> severityTone=neutral rail=none icon=none
15 agent.model.failure filter=model label=Model iconName=bot status=failed decision=<none> severityTone=error rail=error icon=error
16 agent.session.health filter=session label=Session iconName=runner-ring status=usage decision=<none> severityTone=neutral rail=none icon=none
17 agent.subagent.completed filter=subagent label=Subagent iconName=bot status=completed decision=<none> severityTone=info rail=info icon=info
18 agent.environment.skills.loaded filter=environment label=Environment iconName=checklist status=loaded decision=<none> severityTone=neutral rail=none icon=none
19 agent.workspace.file.changed filter=workspace label=Workspace iconName=file-code status=Updated decision=<none> severityTone=neutral rail=none icon=none
20 agent.external.mcp.server.status filter=mcp label=MCP iconName=mcp status=running decision=<none> severityTone=neutral rail=none icon=none
21 agent.tool.started filter=tool label=Tool iconName=wrench status=started decision=<none> severityTone=neutral rail=none icon=none
22 agent.tool.skill.completed filter=skill label=Skill iconName=sparkles status=completed decision=<none> severityTone=neutral rail=none icon=none
23 agent.skill.invoked filter=skill label=Skill iconName=sparkles status=invoked decision=<none> severityTone=info rail=info icon=info
24 agent.tool.mcp.completed filter=mcp label=MCP iconName=mcp status=completed decision=<none> severityTone=neutral rail=none icon=none
25 agent.tool.subagent.completed filter=subagent label=Subagent iconName=bot status=denied decision=<none> severityTone=warning rail=warning icon=warning
26 target.pass.completed filter=pass label=Target iconName=target status=completed decision=<none> severityTone=info rail=info icon=info
27 classification.mechanical.completed filter=classification label=Classification iconName=lens status=completed decision=<none> severityTone=neutral rail=none icon=none
28 evidence.validation.completed filter=validation label=Validation iconName=terminal status=completed decision=<none> severityTone=neutral rail=none icon=none
```
# EvidenceAmbiguityUsesWarningStatusPresentation
## scenario
```json
{
  "operation": "issue-ambiguity-presentation",
  "snapshot": {
    "issueEvidenceCount": 2,
    "issueEvidenceResolvedCount": 1,
    "issueEvidenceUnresolvedCount": 0,
    "issueEvidenceUnverifiedCount": 0,
    "issueEvidenceAmbiguousCount": 1
  }
}
```
## ambiguity presentation
```json
{
  "rows": [{ "status": "ambiguous" }, { "status": "resolved" }],
  "toneStatus": "ambiguous",
  "filterStatus": "ambiguous",
  "description": "compiler issue",
  "fileLabel": "src/example.cs",
  "locations": [
    {
      "key": "second",
      "startLineNumber": 20,
      "message": "compiler issue",
      "status": "resolved",
      "raw": {}
    },
    {
      "key": "first",
      "startLineNumber": 10,
      "message": "compiler issue",
      "status": "resolved",
      "raw": {}
    }
  ]
}
```
## expected
```text
summary=1/2 ambiguous=1
detail=1 ambiguous
tone=warning
rows=1/2 ambiguous=1
filter=true
presentation=description=p.dashboard-layered-description.evidence-issue-ledger-description>[span.evidence-location-diff-marker=↳,span.evidence-issue-ledger-description-text=compiler issue] titles=span.dashboard-leaf-strip-title=Issue location #1|span.dashboard-leaf-strip-title=Issue location #2
```
# EvidenceLedgerUsesSupportedSources
## scenario
```json
{
  "operation": "evidence-ledger-sources"
}
```
## evidence catalog
```json
{
  "evidence": {
    "validations": [
      {
        "validationId": "build",
        "status": "passed"
      }
    ],
    "issues": [
      {
        "targetIds": ["dotnet-modernization"],
        "code": "-Winvalid-token-paste",
        "status": "unverified",
        "issueLocationCount": 2
      }
    ],
    "patterns": [
      {
        "patternId": "configuration-manager-to-configuration",
        "instanceCount": 1,
        "locationCount": 2,
        "fileCount": 1,
        "instanceStatuses": [
          { "value": "resolved", "count": 1 },
          { "value": "unresolved", "count": 1 }
        ]
      },
      {
        "patternId": "compose:whitespace-only-change",
        "patternRole": "builtin",
        "instanceCount": 0,
        "locationCount": 0,
        "fileCount": 0,
        "instanceStatuses": []
      },
      {
        "patternId": "call-site-alias-workarounds",
        "patternRole": "forbidden-pattern",
        "instanceCount": 0,
        "locationCount": 0,
        "fileCount": 0,
        "instanceStatuses": [],
        "provenance": ["deterministic"]
      }
    ]
  }
}
```
## expected
```text
issue:all:-Winvalid-token-paste:unverified:2
validation:all:build
pattern:all:configuration-manager-to-configuration:matches=1 match:tone=neutral:verdict=<none>
pattern:all:compose:whitespace-only-change:matches=0 matches:tone=neutral:verdict=<none>
pattern:all:call-site-alias-workarounds:matches=0 matches:tone=success:verdict=<none>
```
# EvidencePatternFilesGroupMatchesIntoSharedDiffViewers
## scenario
```json
{
  "operation": "pattern-evidence-presentation"
}
```
## pattern instances
```json
[
  {
    "instanceId": "instance/resolved",
    "status": "resolved",
    "reason": "expected-produced"
  },
  {
    "instanceId": "instance/unresolved",
    "status": "unresolved",
    "reason": "expected-missing"
  },
  {
    "instanceId": "instance/unverified",
    "status": "unverified",
    "reason": "ambiguous-attribution"
  }
]
```
## pattern rail
```json
{
  "line": {
    "kind": "added",
    "oldLine": "",
    "newLine": 14
  },
  "items": [
    {
      "family": "pattern",
      "patternId": "replace-old-api",
      "role": "expected",
      "locations": [
        {
          "key": "replace-old-api:new",
          "instanceId": "instance/resolved",
          "status": "resolved",
          "reason": "expected-produced",
          "anchors": [
            { "side": "new", "rowKind": "added", "startLineNumber": 14 }
          ]
        }
      ]
    },
    {
      "family": "pattern",
      "patternId": "missing-new-api",
      "role": "expected",
      "locations": [
        {
          "key": "missing-new-api:new",
          "instanceId": "instance/unresolved",
          "status": "unresolved",
          "reason": "expected-missing",
          "anchors": [
            { "side": "new", "rowKind": "added", "startLineNumber": 14 }
          ]
        }
      ]
    },
    {
      "family": "pattern",
      "patternId": "ambiguous-old-api",
      "role": "expected",
      "locations": [
        {
          "key": "ambiguous-old-api:new",
          "instanceId": "instance/unverified",
          "status": "unverified",
          "reason": "ambiguous-attribution",
          "anchors": [
            { "side": "new", "rowKind": "added", "startLineNumber": 14 }
          ]
        }
      ]
    }
  ]
}
```
## pattern locations
```json
{
  "pattern": { "patternId": "replace-old-api" },
  "snapshot": {},
  "targetDetail": {
    "targetId": "target-a",
    "currentFileDiffs": [
      {
        "targetId": "target-a",
        "filePath": "src/service.cs",
        "diffStructure": {
          "shapeSets": [
            {
              "id": "before",
              "language": "C#",
              "shapes": [
                {
                  "name": "syntactic",
                  "key": "syntax:old-api",
                  "representation": "OldApi()"
                }
              ]
            },
            {
              "id": "after",
              "language": "C#",
              "shapes": [
                {
                  "name": "concrete",
                  "key": "source:new-api",
                  "representation": "NewApi()"
                }
              ]
            }
          ],
          "editRegions": [
            {
              "index": 0,
              "oldStart": 14,
              "oldCount": 1,
              "newStart": 14,
              "newCount": 1,
              "beforeShapeSetId": "before",
              "afterShapeSetId": "after"
            }
          ]
        }
      }
    ],
    "patternEvidenceLocations": [
      {
        "targetId": "target-a",
        "patternId": "replace-old-api",
        "filePath": "src/service.cs",
        "locations": [
          {
            "key": "occurrence/old-api",
            "instanceId": "instance/resolved",
            "status": "resolved",
            "reason": "expected-produced",
            "anchors": [{ "side": "old", "startLineNumber": 14 }]
          },
          {
            "key": "occurrence/new-api",
            "instanceId": "instance/resolved",
            "status": "resolved",
            "reason": "expected-produced",
            "anchors": [{ "side": "new", "startLineNumber": 14 }]
          },
          {
            "key": "occurrence/missing-old-api",
            "instanceId": "instance/unresolved",
            "status": "unresolved",
            "reason": "expected-missing",
            "anchors": [{ "side": "old", "startLineNumber": 15 }]
          },
          {
            "key": "occurrence/missing-new-api",
            "instanceId": "instance/unresolved",
            "status": "unresolved",
            "reason": "expected-missing",
            "anchors": [{ "side": "new", "startLineNumber": 15 }]
          }
        ]
      }
    ]
  }
}
```
## expected
```text
instances=instance/resolved:resolved:expected-produced|instance/unresolved:unresolved:expected-missing|instance/unverified:unverified:ambiguous-attribution
expectedFilters=resolved,unresolved,unverified
forbiddenFilters=resolved,unresolved,unverified
filtered=resolved:instance/resolved|unresolved:instance/unresolved|unverified:instance/unverified
rail=replace-old-api · resolved · expected-produced; missing-new-api · unresolved · expected-missing; ambiguous-old-api · unverified · ambiguous-attribution
filePresentation=rows=1 matches=2 viewers=2 statuses=resolved,unresolved titles=span.dashboard-leaf-strip-title=Pattern location #1|span.dashboard-leaf-strip-title=Pattern location #2 reasonBlocks=0
diffShapes=details.dashboard-disclosure.evidence-code-shape-disclosure.evidence-pattern-code-shapes>[summary.dashboard-disclosure-summary>[span.dashboard-disclosure-chevron,span.dashboard-disclosure-label=Code shapes],div.dashboard-disclosure-body.evidence-code-shape-body>[div.code-shape-card-list>[div.panel-subsection-list.code-shape-card-region.diff-shape-region.evidence-code-shape-region.evidence-diff-shape-region>[section.code-shape-details.code-shape-details-before>[div.code-shape-key-list>[div.code-shape-key.code-shape-key-syntactic>[span.code-shape-kind=Syntactic,code.code-shape-representation=OldApi()]]],section.code-shape-details.code-shape-details-after>[div.code-shape-key-list>[div.code-shape-key.code-shape-key-concrete>[span.code-shape-kind=Concrete,code.code-shape-representation=NewApi()]]]]]]]
```
# EvidencePatternShapeCandidatesStayPairwise
## scenario
```json
{
  "operation": "pattern-shape-candidate-pairs",
  "items": [
    {
      "targetId": "target-a",
      "instanceId": "instance-a",
      "formName": "ensure",
      "formRole": "target",
      "side": "new",
      "shapes": {
        "language": "cpp",
        "shapes": [{ "name": "concrete", "key": "after-a", "representation": "after-a" }]
      }
    },
    {
      "targetId": "target-a",
      "instanceId": "instance-a",
      "formName": "find",
      "formRole": "source",
      "side": "old",
      "shapes": {
        "language": "cpp",
        "shapes": [{ "name": "concrete", "key": "before-a", "representation": "before-a" }]
      }
    },
    {
      "targetId": "target-a",
      "instanceId": "instance-b",
      "formName": "find",
      "formRole": "source",
      "side": "old",
      "shapes": {
        "language": "cpp",
        "shapes": [{ "name": "concrete", "key": "before-a", "representation": "before-a" }]
      }
    },
    {
      "targetId": "target-a",
      "instanceId": "instance-b",
      "formName": "ensure",
      "formRole": "target",
      "side": "new",
      "shapes": {
        "language": "cpp",
        "shapes": [{ "name": "concrete", "key": "after-a", "representation": "after-a" }]
      }
    },
    {
      "targetId": "target-a",
      "instanceId": "instance-c",
      "formName": "find",
      "formRole": "source",
      "side": "old",
      "shapes": {
        "language": "cpp",
        "shapes": [{ "name": "concrete", "key": "before-c", "representation": "before-c" }]
      }
    },
    {
      "targetId": "target-a",
      "instanceId": "instance-c",
      "formName": "ensure",
      "formRole": "target",
      "side": "new",
      "shapes": {
        "language": "cpp",
        "shapes": [{ "name": "concrete", "key": "after-c", "representation": "after-c" }]
      }
    }
  ]
}
```
## expected
```text
pairs=2
instance-a:source:before-a>instance-a:target:after-a
instance-c:source:before-c>instance-c:target:after-c
```
# FactlessDiffRenderingDisablesFallbackAndBoundsLinePairing
## scenario
```json
{
  "operation": "diff-line-pairing"
}
```
## diff parameters
```json
{
  "generatedCount": 56,
  "generatedNameTemplate": "System.Generated{index}.dll",
  "generatedRemovedLineTemplate": "-{prefix}{name}\",",
  "generatedAddedLineTemplate": "+{prefix}{name}\",",
  "generatedOldPrefix": "\"[DotnetPacks]/Microsoft.NETCore.App.Ref/9.0.12/ref/net9.0/",
  "generatedNewPrefix": "\"[DotnetPacks]/Microsoft.NETCore.App.Ref/10.0.9/ref/net10.0/",
  "fallbackCount": 65,
  "fallbackAnchorIndex": 32,
  "fallbackAnchor": "anchor",
  "fallbackOldPrefix": "old-",
  "fallbackNewPrefix": "new-",
  "removedLineTemplate": "-{line}",
  "addedLineTemplate": "+{line}",
  "boundedLength": 4097,
  "boundedToken": "x",
  "paddedOld": "    old();  ",
  "paddedNew": "    new();  ",
  "authoritativeRegions": [
    { "oldStart": 1, "oldCount": 1, "newStart": 1, "newCount": 1 },
    { "oldStart": 3, "oldCount": 2, "newStart": 3, "newCount": 1 },
    { "oldStart": 5, "oldCount": 1, "newStart": 4, "newCount": 1 }
  ],
  "shiftedRegions": [{ "oldStart": 1, "oldCount": 2, "newStart": 1, "newCount": 2 }],
  "paddedRegions": [{ "oldStart": 1, "oldCount": 1, "newStart": 1, "newCount": 1 }]
}
```
## patch generated block template
```diff
@@ -1,{count} +1,{count} @@
{removed}
{added}
```
## patch fallback template
```diff
@@ -1,{count} +1,{count} @@
{removed}
{added}
```
## patch bounded template
```diff
@@ -1 +1 @@
-prefix {value}
+replacement {value}
```
## patch single line template
```diff
@@ -1 +1 @@
-{old}
+{new}
```
## patch version
```diff
@@ -1 +1 @@
-Install .NET 9.0 Runtime
+Install .NET 10.0 Runtime
```
## patch path
```diff
@@ -1 +1 @@
-..\..\bin\Debug\net9.0\tree-sitter.lib
+..\..\bin\Debug\net10.0\tree-sitter.lib
```
## patch generated path
```diff
@@ -1 +1 @@
-"[DotnetPacks]/Microsoft.NETCore.App.Ref/9.0.12/ref/net9.0/System.Collections.Concurrent.dll",
+"[DotnetPacks]/Microsoft.NETCore.App.Ref/10.0.9/ref/net10.0/System.Collections.Concurrent.dll",
```
## patch long generated path
```diff
@@ -1 +1 @@
-"[Nuget]/microsoft.extensions.dependencyinjection.abstractions/9.0.7/lib/net9.0/Microsoft.Extensions.DependencyInjection.Abstractions.dll",
+"[Nuget]/microsoft.extensions.dependencyinjection.abstractions/10.0.2/lib/net10.0/Microsoft.Extensions.DependencyInjection.Abstractions.dll",
```
## patch anchored lines
```diff
@@ -1,4 +1,5 @@
-pkg/9.0/System.Net.WebSockets.Client.dll
-pkg/9.0/System.Net.WebSockets.dll
-pkg/9.0/System.Numerics.dll
-pkg/9.0/System.ObjectModel.dll
+pkg/10.0/System.Net.WebSockets.Client.dll
+pkg/10.0/System.Net.WebSockets.dll
+pkg/10.0/System.NewAssembly.dll
+pkg/10.0/System.Numerics.dll
+pkg/10.0/System.ObjectModel.dll
```
## patch multi island
```diff
@@ -1 +1 @@
-alpha1beta2gamma
+alpha2beta3gamma
```
## patch unequal
```diff
@@ -1,2 +1,3 @@
-alpha old
-beta old
+alpha new
+inserted
+beta new
```
## patch whitespace
```diff
@@ -1 +1 @@
-value  end
+value end
```
## patch note
```diff
@@ -1 +1 @@
-value old
\ No newline at end of file
+value new
\ No newline at end of file
```
## patch authoritative
```diff
@@ -1,5 +1,4 @@
-method(root)
-{
-var scopes = new Stack();
-scopes.Push(globals);
-root.State = Old;
+method(file)
+{
+var scopes = new Stack(globals);
+file.State.Set();
```
## patch shifted
```diff
@@ -1,2 +1,2 @@
-keep alpha
-moved beta
+inserted gamma
+keep alpha
```
## patch added only
```diff
@@ -0,0 +1,2 @@
+alpha
+beta
```
## patch removed only
```diff
@@ -1,2 +0,0 @@
-alpha
-beta
```
## expected
```text
# version
removed:<whole>
added:<whole>
# path
removed:<whole>
added:<whole>
# generated-path
removed:<whole>
added:<whole>
# long-generated-path
removed:<whole>
added:<whole>
generatedBlockHighlights=0
# anchored-lines
System.Net.WebSockets.Client.dll|System.Net.WebSockets.Client.dll
System.Net.WebSockets.dll|System.Net.WebSockets.dll
<blank>|System.NewAssembly.dll
System.Numerics.dll|System.Numerics.dll
System.ObjectModel.dll|System.ObjectModel.dll
# multi-island
removed:<whole>
added:<whole>
# unequal
removed:<whole>
removed:<whole>
added:<whole>
added:<whole>
added:<whole>
# whitespace
removed:<whole>
added:<whole>
whitespaceGlyphs=·→
# note
removed:<whole>
added:<whole>
# authoritative
removed:<whole>
removed:<whole>
removed:<whole>
removed:<whole>
removed:<whole>
added:<whole>
added:<whole>
added:<whole>
added:<whole>
regionRuns=removed:0:se|removed:1:s|removed:1:e|removed:2:se|added:0:se|added:1:se|added:2:se
regionMetadata=1/3:+1−1|2/3:+1−2|3/3:+1−1|1/3:+1−1|2/3:+1−2|3/3:+1−1
# shifted
removed:<whole>
removed:<whole>
added:<whole>
added:<whole>
# padding
factlessHighlights=0
# fallback
anchorPreserved=true
factlessHighlights=0
# bounded
removed:<whole>
added:<whole>
# side-by-side
alpha old | alpha new
<blank> | inserted
beta old | beta new
mixedTwoSided=true
addedOnlyTwoSided=false
removedOnlyTwoSided=false
```
# FixedDiffRowsPreserveScrollExtentWithBoundedWindows
## scenario
```json
{
  "operation": "virtual-row-window",
  "windows": [
    {
      "id": "top",
      "count": 1000,
      "viewportStart": 0,
      "viewportHeight": 100,
      "rowHeight": 20,
      "overscanPixels": 100
    },
    {
      "id": "middle",
      "count": 1000,
      "viewportStart": 1000,
      "viewportHeight": 100,
      "rowHeight": 20,
      "overscanPixels": 100
    },
    {
      "id": "end",
      "count": 1000,
      "viewportStart": 19900,
      "viewportHeight": 100,
      "rowHeight": 20,
      "overscanPixels": 100
    },
    {
      "id": "empty",
      "count": 0,
      "viewportStart": 0,
      "viewportHeight": 100,
      "rowHeight": 20,
      "overscanPixels": 100
    }
  ]
}
```
## expected
```text
top: rows=0-10 before=0 after=19800
middle: rows=45-60 before=900 after=18800
end: rows=990-1000 before=19800 after=0
empty: rows=0-0 before=0 after=0
```
# IssueEvidenceDiffsUseTheirSelectedFactScope
## scenario
```json
{
  "operation": "issue-fact-scope",
  "issueRows": [
    {
      "targetId": "target-a",
      "filePath": "src/assert.hxx",
      "evidenceFilePath": "src/assert.hxx",
      "status": "resolved",
      "startLine": 7,
      "endLine": 7,
      "message": "invalid token paste"
    }
  ],
  "scopedFiles": [
    {
      "targetId": "target-a",
      "filePath": "src/assert.hxx",
      "rawPatch": "@@ -7 +7 @@",
      "correlatedChangeFacts": [
        {
          "factId": "issue-delete-left",
          "editKey": "edit-a",
          "ordinal": 0,
          "kind": "delete",
          "atomKind": "operator",
          "extractionMethod": "lexical"
        },
        {
          "factId": "issue-delete-right",
          "editKey": "edit-a",
          "ordinal": 1,
          "kind": "delete",
          "atomKind": "operator",
          "extractionMethod": "lexical"
        }
      ]
    }
  ]
}
```
## expected
```text
rows=1
locations=1
facts=issue-delete-left,issue-delete-right
patch=true
```
# LazyDashboardSourcesEnforceActiveResourceOwnership
## scenario
```json
{
  "operation": "lazy-dashboard-sources"
}
```
## source selectors
```json
{
  "reviewPageStart": "async function loadReviewPage(",
  "reviewPageEnd": "/** Top-level review row families",
  "deletedTransformStart": "function clearDashboardTransformSelection(",
  "deletedTransformEnd": "/** Requests destructive transform confirmation",
  "transformDeleteStart": "async function deleteDashboardTransform(",
  "transformDeleteEnd": "/** Rebuilds the Compose database index",
  "workspaceCatalogStart": "internal TransformCatalogSnapshot GetSnapshot()",
  "workspaceCatalogEnd": "internal TransformCatalogWorkspace GetWorkspace(",
  "workspaceFastPathStart": "internal static DashboardWorkspaceWithTransforms GetWorkspaceWithTransforms(",
  "workspaceFastPathEnd": "internal static TransformDeleteResult DeleteTransform(",
  "evidenceDetailStart": "GetTransformEvidenceEntryBatch(",
  "evidenceDetailEnd": "private static bool MatchesIssueKey",
  "viewRenderers": ["contract", "progress_targets", "health", "review", "evidence", "changes", "progress"],
  "rendererNames": ["Contract", "ProgressTargets", "Health", "Review", "Evidence", "Diff", "Progress"],
  "assertionNeedles": {
    "bootstrapOnly": {
      "required": ["startDashboard"],
      "forbidden": ["function render"]
    },
    "oneActiveResource": {
      "required": ["activePage: PageResource"],
      "forbidden": ["snapshot:"]
    },
    "activeDomOnly": {
      "required": ["disposeDomTree(section)", "section.replaceChildren()"]
    },
    "healthDeleteCleanup": {
      "cleanupRequired": ["setView(\"home\", new URLSearchParams(), updateHistory, false)"],
      "cleanupForbidden": ["if (preserveHealth)"],
      "flowRequired": ["stopDashboardHealthRefresh()", "state.activePage?.pause()", "scheduleDashboardHealthRefresh()"],
      "flowForbidden": ["loadActivePage("]
    },
    "deletePageOwnership": {
      "flowRequired": ["if (wasSelected) clearDashboardTransformSelection(workspaceId)"],
      "cleanupRequired": ["setView(\"home\", new URLSearchParams(), updateHistory, false)"]
    },
    "emptyCatalogRefresh": {
      "required": ["function hasKnownDashboardTransforms()", "hasKnownDashboardTransforms()", ": refreshWorkspaceList()"]
    },
    "actionErrorsUseDangerPresentation": {
      "required": ["function dashboardActionErrorMessage(", "The dashboard connection was interrupted.", "iconName: \"metric-alert\"", "tone: \"danger\""]
    },
    "evidenceEntryKinds": {
      "backendRequired": ["TransformEvidenceKinds.Issue", "TransformEvidenceKinds.Pattern", "TransformEvidenceKinds.Validation"],
      "viewRequired": ["evidence/${encodeURIComponent(kind)}/${encodeURIComponent(evidenceKey)}"]
    },
    "changesCompactMetadata": {
      "required": ["searchFields", "patternEvidenceLocations", "issueEvidence", "correlations", "const files = diffVisibleFiles(filteredFiles, selectedFile)"],
      "forbidden": ["document.querySelectorAll(\"#changes-tree .changes-tree-file-row\").length"]
    },
    "pageRenderBoundaries": {
      "template": "function render{name}(",
      "forbidden": ["renderer: ("]
    },
    "compactAvailability": {
      "sharedRequired": ["renderDashboardPageAvailability"],
      "controllerRequired": ["readyEmptyPageMessages", "renderActivePageAvailability(\"loading\")", "page?.rootGroupKeys", "page?.findings?.validations", "page?.changeCount"],
      "controllerForbidden": ["page?.groupings", "candidate?.mode === \"auto\""]
    },
    "loadingUsesBusyPanelsWithoutMessages": {
      "required": ["if (tone === \"loading\") return;", "panel.setAttribute(\"aria-busy\", String(tone === \"loading\"))"]
    },
    "panelScopedAvailability": {
      "sharedRequired": ["renderDashboardPanelAvailability"],
      "controllerRequired": ["renderDashboardPanelAvailability(\"progress\", [\".event-stream-panel\"]"]
    },
    "retainedEventControlsDuringFacetRetry": {
      "required": ["\"Disabled while event filters load\""],
      "forbidden": ["selectors.push(\".event-stream-panel .dashboard-list-controls\")"]
    },
    "batchedEvidenceEntry": {
      "required": ["loadEvidenceEntryBatch(", "evidenceEntryBatchSlot(", "loadEvidencePatternFilePage(", "loadContinuationChain("],
      "forbidden": ["runBoundedRequests"]
    },
    "builtInDescriptorFallback": {
      "required": ["const descriptor = firstPage?.summary ?? row"]
    },
    "atomicReviewPage": {
      "reviewRequired": ["reviewPageRoute()"],
      "reviewForbidden": ["Promise.all"],
      "serverRequired": ["service.GetTransformReviewPage(transformId)"]
    },
    "explicitReviewOperations": {
      "decisionsRequired": ["operations: ReviewDecisionOperations"],
      "reviewRequired": ["createReviewRenderContext(projection, {"]
    },
    "coalescedReviewRender": {
      "required": ["if (reviewRenderFrame !== null) return", "reviewRenderFrame = requestAnimationFrame"],
      "forbidden": ["setTimeout(rerenderReview"]
    },
    "structuredReviewErrors": {
      "required": ["review_decision_revision_conflict"],
      "forbidden": ["/locked by parent/", "/consumed/"]
    },
    "promptContextArtifacts": {
      "viewRequired": ["eventPromptContextArtifactRows(attributes.promptContextArtifacts)"],
      "backendRequired": ["attributes[\"promptContextArtifacts\"] is JsonArray"]
    },
    "lazyArtifactPreview": {
      "progressRequired": ["previewDashboardStoredTextButton("],
      "commandViewerRequired": ["previewDashboardStoredTextButton(", "options.outputPathKind"],
      "uiRequired": ["showDashboardTextOverlay", "previewDashboardStoredTextButton", "content/read?path=", "preview.textContent = \"\""],
      "serverRequired": ["GetTransformDashboardContentArtifactText", "GetTransformDashboardValidationOutputText"]
    },
    "noViewControllerCycles": {
      "forbidden": ["app_controller"]
    },
    "lazyReviewExpansion": {
      "stateRequired": ["snapshot?.rootGroupKeys"],
      "typesRequired": ["TransformReviewIndex", "TransformReviewChildPage", "TransformReviewNodeDetail", "TransformReviewDiffSummary"],
      "viewRequired": ["review/children/", "review/nodes/", "renderReviewChangePendingBody(", "void ensureReviewChange(change.key)", "void ensureReviewChange(change.key, true)", "compact ? compactReviewExampleLimit : reviewChildPageSize", "renderReviewChildContinuation(", "reviewChildParentExpanded(", "state.activePage === resource", "flattenedReviewGroupChange(group, context)", "renderFlattenedReviewGroupChange(", "reviewGroupSupportsCompactChanges(", "renderReviewLeafListCap(", "body.dataset.reviewChangeKey = change.key", "session.expandedReviewGroupKeys.add(group.key)", "collapseReviewGroupState(canonicalGroup, context)", "session.expandedReviewGroupKeys.delete(canonical.key)", "clearReviewChildPages("],
      "serverRequired": ["service.GetTransformReviewPage(transformId)", "service.GetTransformReviewChildren(", "service.GetTransformReviewNode("]
    },
    "sharedVirtualDiffRows": {
      "diffRequired": ["renderUnifiedDiffRows(", "nearestVerticalScrollRoot(host)"],
      "changesRequired": ["renderUnifiedDiffRows("],
      "reviewRequired": ["renderUnifiedDiffRows(", "reconcileReviewDiffItem(", "disposeDomTree(detail)"],
      "evidenceRequired": ["renderUnifiedDiffRows("],
      "virtualRowsRequired": ["fixedRowWindow(", "getComputedStyle(current).overflowY", "registerDomDisposer(this.host"],
      "controllerRequired": ["disposeDomTree(section)"]
    },
    "noPerformanceCollection": {
      "healthForbidden": ["healthPerformance", "performanceOrder"],
      "backendForbidden": ["RecordTransformReviewIndexCachePerformance"],
      "serverForbidden": ["PerformanceContext", "/api/performance"]
    },
    "fastWorkspaceCatalog": {
      "fastPathRequired": ["OpenCatalogService().GetWorkspace(workspaceId)"],
      "fastPathForbidden": ["CreateService("],
      "catalogForbidden": ["new TransformService", "LoadTransforms("],
      "serviceRequired": ["compatibilityProbe(databasePath)"]
    },
    "genericBatchedEvidence": {
      "required": ["CreatePatternEvidenceFilePage(", "CreatePatternEvidenceEntryBatch(", "CreateValidationEvidenceEntryBatch(", "CreateIssueEvidenceEntryBatch(", "SelectEvidenceBatch("]
    }
  },
  "forbidden": ["DashboardSnapshot", "eventOptionEvents", "setInterval(", "localStorage", "scopedApiPath(\"summary\")", "new EventSource(\"/api/events"]
}
```
## expected
```text
bootstrapOnly=true
oneActiveResource=true
activeDomOnly=true
healthDeleteCleanup=true
deletePageOwnership=true
emptyCatalogRefresh=true
actionErrorsUseDangerPresentation=true
evidenceEntryKinds=true
changesCompactMetadata=true
pageRenderBoundaries=true
compactAvailability=true
loadingUsesBusyPanelsWithoutMessages=true
panelScopedAvailability=true
retainedEventControlsDuringFacetRetry=true
batchedEvidenceEntry=true
builtInDescriptorFallback=true
atomicReviewPage=true
explicitReviewOperations=true
coalescedReviewRender=true
structuredReviewErrors=true
promptContextArtifacts=true
lazyArtifactPreview=true
noViewControllerCycles=true
lazyReviewExpansion=true
sharedVirtualDiffRows=true
noPerformanceCollection=true
fastWorkspaceCatalog=true
genericBatchedEvidence=true
forbidden:DashboardSnapshot=absent
forbidden:eventOptionEvents=absent
forbidden:setInterval(=absent
forbidden:localStorage=absent
forbidden:scopedApiPath("summary")=absent
forbidden:new EventSource("/api/events=absent
```
# LazyDiffHydrationPreservesEvidenceSummariesAndOverlays
## scenario
```json
{
  "operation": "lazy-diff-evidence-merge"
}
```
## diff evidence hydration
```json
{
  "workspace": "workspace-a",
  "transform": "transform-a",
  "targetId": "target-a",
  "patternId": "replace-old-api",
  "issueKey": "E0308",
  "patternRail": { "kind": "added", "oldLine": "", "newLine": 10 },
  "issueRail": { "kind": "removed", "oldLine": 15, "newLine": "" },
  "compactFile": {
    "targetId": "target-a",
    "filePath": "src/config.rs",
    "patternInstances": [
      {
        "instanceId": "replace-old-api:resolved",
        "patternId": "replace-old-api",
        "status": "resolved",
        "reason": "expected-produced"
      }
    ],
    "issueEvidence": [
      {
        "key": "E0308",
        "code": "E0308",
        "status": "resolved",
        "startLine": 15
      }
    ],
    "correlations": [
      {
        "editGroupId": "edit-a",
        "evidenceKind": "issue",
        "evidenceId": "E0308",
        "status": "resolved"
      }
    ]
  },
  "detailFile": {
    "targetId": "target-a",
    "filePath": "src/config.rs",
    "rawPatch": "@@ -15,1 +10,1 @@\n-old_api()\n+new_api()",
    "diffStructure": {
      "editRegions": [
        {
          "index": 1
        }
      ]
    }
  },
  "targetDetail": {
    "targetId": "target-a",
    "patternEvidenceLocations": [
      {
        "targetId": "target-a",
        "patternId": "replace-old-api",
        "filePath": "src/config.rs",
        "locations": [
          {
            "key": "replace-old-api:new",
            "instanceId": "replace-old-api:resolved",
            "status": "resolved",
            "reason": "expected-produced",
            "anchors": [
              { "side": "new", "rowKind": "added", "startLineNumber": 10 }
            ]
          }
        ]
      }
    ]
  }
}
```
## expected
```text
hydrated=true editRegions=1
compact=patterns:1 issues:1 correlations:1
summaries=patterns:1 issues:1
patternOverlay=expected · resolved|success|1
issueOverlay=resolved|success|1
selected=pattern:true issue:true
routes=pattern:true issue:true
```
# LazyEvidenceFileDetailIsSharedAndRendersInlineHunks
## scenario
```json
{
  "operation": "lazy-evidence-file-detail"
}
```
## evidence file script
```json
{
  "workspace": "workspace-a",
  "transform": "transform-a",
  "targetId": "target-a",
  "filePath": "src/frame.rs",
  "connectedFilePath": "src/connected.rs",
  "locations": [
    { "startLineNumber": 12, "endLineNumber": 12, "anchors": [{ "side": "old", "rowKind": "removed", "startLineNumber": 12 }], "raw": {} },
    { "startLineNumber": 13, "endLineNumber": 13, "anchors": [{ "side": "old", "rowKind": "removed", "startLineNumber": 13 }], "raw": {} },
    { "startLineNumber": 22, "endLineNumber": 22, "anchors": [{ "side": "old", "rowKind": "removed", "startLineNumber": 22 }], "raw": {} }
  ],
  "connectedLocation": {
    "anchors": [
      { "side": "old", "rowKind": "removed", "startLineNumber": 1 },
      { "side": "old", "rowKind": "removed", "startLineNumber": 3 }
    ],
    "raw": {}
  },
  "issueKey": "E0277",
  "patternId": "replace-old-api",
  "firstRoute": "target=target-a&issue=E0277",
  "secondRoute": "target=target-a&issue=E0308",
  "nestedKey": "issue:E0277\u001ftarget-a\u001fsrc/frame.rs"
}
```
## patch evidence file
```diff
@@ -10,17 +10,17 @@
 intro
 setup
-old_frame()
+new_frame()
-old_next_frame()
+new_next_frame()
 context-one
 context-two
 context-three
 context-four
 context-five
 context-six
 context-seven
 context-eight
-old_later_frame()
+new_later_frame()
 tail
 <blank-context>
-old_unrelated()
+new_unrelated()
 end
```
## patch connected file
```diff
@@ -1,4 +1,4 @@
-old_first()
+new_first()
 shared
-old_second()
+new_second()
 tail
```
## expected
```text
deduplicated=true slot=file:target-a|src/frame.rs
routes=issue:true pattern:true file:true
inlineHunks=1 changedRows=2 contextRows=5
connectedHunks=1 changedRows=4 contextRows=2 sharedContext=1
flattenedChangedRows=6 contextRows=9 omittedRows=1
changedRegions=4,2 omission=… 2 unchanged lines omitted … gutter=../..
nestedExpansionPreserved=true
bounded=true
patchHydrated=true
```
# LifecycleFallbackRoutesUseTheDefaultView
## scenario
```json
{
  "operation": "route-roundtrip",
  "routes": [
    {
      "label": "events",
      "route": "#events?severity=debug%2B&kind=tool&page=3&workspace=workspace-1&transform=transform-1"
    },
    {
      "label": "status",
      "route": "#status?target=dotnet-modernization&workspace=workspace-1&transform=transform-1"
    }
  ]
}
```
## expected
```text
# events
view=transform
target=all category=all severity=info+ kind=all show=250 page=1 search=<empty>
event=<none>
selected=<none>
scroll=<none>
expanded=<none>
targetStatus=all targetShow=25 targetPage=1 targetSearch=<empty>
targetApi=limit=25&page=1
route=#progress
# status
view=transform
target=all category=all severity=info+ kind=all show=250 page=1 search=<empty>
event=<none>
selected=<none>
scroll=<none>
expanded=<none>
targetStatus=all targetShow=25 targetPage=1 targetSearch=<empty>
targetApi=limit=25&page=1
route=#progress
```
# LifecycleHiddenPagesUseOnlyConfirmedEmptyContentAcrossModes
## scenario
```json
{ "operation": "content-navigation" }
```
## navigation script
```json
{
  "steps": [
    { "label": "initial-unknown", "requested": "transform" },
    { "label": "no-contract", "content": { "transform": false, "review": true, "diff": true, "evidence": false, "progress": true }, "requested": "transform" },
    { "label": "refresh-retains-visibility", "requested": "review", "loading": "review" },
    { "label": "filtered-no-matches", "requested": "diff" },
    { "label": "failed-page-unhidden", "requested": "evidence", "errors": ["evidence"] },
    { "label": "error-survives-status-refresh", "content": { "transform": false, "review": true, "diff": true, "evidence": false, "progress": true }, "requested": "evidence", "errors": ["evidence"] },
    { "label": "recovered-empty-page", "requested": "evidence" },
    { "label": "failed-availability", "content": null, "requested": "evidence" },
    { "label": "draft-contract", "content": { "transform": true, "review": false, "diff": false, "evidence": false, "progress": false }, "requested": "transform" },
    { "label": "deep-link-empty-review", "requested": "review" },
    { "label": "loading-is-not-empty", "requested": "review", "loading": "review" },
    { "label": "new-content-no-jump", "content": { "transform": true, "review": true, "diff": true, "evidence": true, "progress": true }, "requested": "progress" },
    { "label": "empty-selected-transform", "content": { "transform": false, "review": false, "diff": false, "evidence": false, "progress": false }, "requested": "transform" },
    { "label": "visible-error-is-not-review-content", "requested": "transform", "errors": ["review"] },
    { "label": "health-always-visible", "requested": "health" },
    { "label": "switch-resets-content", "content": null, "requested": "transform" },
    { "label": "no-transform-health", "requested": "health", "transformSelected": false },
    { "label": "no-transform-opens-home", "requested": "review", "transformSelected": false }
  ]
}
```
## expected
```text
markup-order=transform,review,progress,diff,evidence,health
initial-unknown: visible=transform,review,progress,diff,evidence,health selected=transform
no-contract: visible=review,progress,diff,health selected=review
refresh-retains-visibility: visible=review,progress,diff,health selected=review
filtered-no-matches: visible=review,progress,diff,health selected=diff
failed-page-unhidden: visible=review,progress,diff,evidence,health selected=evidence
error-survives-status-refresh: visible=review,progress,diff,evidence,health selected=evidence
recovered-empty-page: visible=review,progress,diff,health selected=review
failed-availability: visible=transform,review,progress,diff,evidence,health selected=evidence
draft-contract: visible=transform,health selected=transform
deep-link-empty-review: visible=transform,health selected=transform
loading-is-not-empty: visible=transform,review,health selected=review
new-content-no-jump: visible=transform,review,progress,diff,evidence,health selected=progress
empty-selected-transform: visible=health selected=health
visible-error-is-not-review-content: visible=review,health selected=health
health-always-visible: visible=health selected=health
switch-resets-content: visible=transform,review,progress,diff,evidence,health selected=transform
no-transform-health: visible=home,health selected=health
no-transform-opens-home: visible=home,health selected=home
```
# LifecycleInvalidationsSelectExactResourcesAndHiddenPagesRetainAcceptedWork
## scenario
```json
{
  "operation": "dashboard-lifecycle"
}
```
## invalidation script
```json
{
  "resources": ["contract", "status", "evidence", "health"],
  "views": ["transform", "progress", "health", "evidence"],
  "eventResources": ["events"],
  "statusResources": ["status"],
  "catalogResources": ["catalog"],
  "sequences": [1, 2, 12, 11, 13]
}
```
## expected
```text
transform:status=true page=true targets=false catalog=false
progress:status=true page=false targets=true catalog=false
health:status=true page=true targets=false catalog=false
evidence:status=true page=true targets=false catalog=false
progressEvents:status=false page=true targets=false
progressStatus:status=true page=false targets=true
progressBoth:status=true page=true targets=true
statusOnly:status=true page=false catalog=false
catalogOnly:status=false page=false catalog=true
invalidation:older=false same=true newer=true
hidden:catalogAborted=true status=AbortError statusAborted=true statusPending=true retainedData=1 retainedDetails=1 resumed=1
switched:catalogAborted=true statusDisposed=true pageDisposed=true
```
# PageChangesPreserveSelectedPage
## scenario
```json
{
  "operation": "filter-state",
  "initial": {
    "eventSeverityFilter": "info+",
    "eventWindowLimit": 250,
    "eventPageIndex": 3
  },
  "actions": [
    {
      "name": "page",
      "value": "2"
    },
    {
      "name": "severity",
      "value": "debug+"
    },
    {
      "name": "search",
      "value": "Tool"
    }
  ]
}
```
## expected
```text
after page=2: target=all category=all severity=info+ kind=all show=250 page=2 search=<empty>
after severity=debug+: target=all category=all severity=debug+ kind=all show=250 page=1 search=<empty>
after search=Tool: target=all category=all severity=debug+ kind=all show=250 page=1 search=tool
```
# PageResourcesMapEveryViewToFinalizedRoutes
## scenario
```json
{
  "operation": "page-resource-routes"
}
```
## page routes
```json
{
  "filters": { "eventWindowLimit": 100, "eventPageIndex": 2 },
  "views": ["transform", "progress", "health", "review", "evidence", "diff"]
}
```
## expected
```text
transform=contract
progress=events?limit=100&page=2&severity=info%2B
health=health
review=review
evidence=evidence
diff=changes
```
# PageResourcesRetainContentWhileRefreshingAndCancelStaleWork
## scenario
```json
{
  "operation": "page-resource-lifecycle"
}
```
## page resource script
```json
{
  "page": "review",
  "route": "review",
  "failure": "Refresh failed.",
  "responses": [
    { "lastEventSequence": 12, "value": "current" },
    { "lastEventSequence": 11, "value": "old" },
    { "lastEventSequence": 13, "value": "focused" },
    { "lastEventSequence": 14, "value": "new" },
    { "lastEventSequence": 15, "value": "old" },
    { "lastEventSequence": 16, "value": "refreshed" },
    { "lastEventSequence": 16, "value": "retained" },
    { "lastEventSequence": 17, "value": "resumed" }
  ]
}
```
## expected
```text
superseded=AbortError signalAborted=true
current=current sequence=12
staleDetail=stale
supersededDetail=stale retained=new
refreshPendingPage=current refreshPendingDetail=new
refreshed=refreshed detailsAfterRefresh=0
failedRefresh=Error retainedAfterFailure=refreshed
pausedRefresh=AbortError pausedData=refreshed retainedDetail=retained detailAborted=true
resumed=resumed
disposedData=true disposedDetails=0 detailAborted=true
```
# ProgressRouteRoundTripsEncodedPlusAndPreservesEventFilters
## scenario
```json
{
  "operation": "route-roundtrip",
  "route": "#progress?severity=debug%2B&kind=tool&page=3&q=Tool&targetStatus=review&targetShow=50&targetPage=2&targetQ=Api&workspace=workspace-1&transform=transform-1"
}
```
## expected
```text
view=progress
target=all category=all severity=debug+ kind=tool show=250 page=3 search=tool
event=<none>
selected=<none>
scroll=<none>
expanded=<none>
targetStatus=review targetShow=50 targetPage=2 targetSearch=api
targetApi=limit=50&page=2&status=review&q=api
route=#progress?severity=debug%2B&kind=tool&page=3&q=tool&targetStatus=review&targetShow=50&targetPage=2&targetQ=api&workspace=workspace-1&transform=transform-1
```
# ProgressTargetBadgesAreOrderedAndHideZeroOrUnavailableStates
## scenario
```json
{
  "operation": "progress-target-badge",
  "items": [
    {
      "label": "all statuses",
      "snapshot": {
        "targetCount": 7,
        "targetStatusCounts": {
          "total": 7,
          "planned": 1,
          "idle": 1,
          "queued": 1,
          "running": 1,
          "completed": 1,
          "blocked": 1,
          "failed": 1
        }
      }
    },
    {
      "label": "partial progress",
      "snapshot": {
        "targetCount": 4,
        "targetStatusCounts": {
          "total": 4,
          "completed": 2
        }
      }
    },
    {
      "label": "available empty target set",
      "snapshot": {
        "targetCount": 0,
        "targetStatusCounts": {
          "total": 0,
          "completed": 0
        }
      }
    },
    {
      "label": "pending status hides badge",
      "snapshot": {
        "loadPending": true,
        "targetCount": 3,
        "targetStatusCounts": {
          "total": 3,
          "completed": 1
        }
      }
    },
    {
      "label": "unavailable status hides badge",
      "snapshot": {
        "loadUnavailable": true,
        "targetCount": 3,
        "targetStatusCounts": {
          "total": 3,
          "completed": 0
        }
      }
    },
    {
      "label": "missing snapshot hides badge",
      "eventCount": 1
    }
  ]
}
```
## expected
```text
all statuses: completed:success:Ready to review targets · 1 | review:warning:Needs review targets · 1 | failed:error:Failed targets · 1 | running:info:Running targets · 1 | queued:neutral:Queued targets · 1 | pending:neutral:Pending targets · 2; workbench=visible
partial progress: completed:success:Ready to review targets · 2; workbench=visible
available empty target set: hidden; workbench=hidden
pending status hides badge: hidden; workbench=visible
unavailable status hides badge: hidden; workbench=visible
missing snapshot hides badge: hidden; workbench=visible
```
# QueueEventsUseWorkTypeSummariesAndUserFacingItemIdentities
## scenario
```json
{
  "operation": "queue-event-presentation",
  "events": [
    {
      "kind": "queue.item.completed",
      "queueItemId": "classification",
      "summary": "Queue `classification` work item completed",
      "attributesJson": "{\"itemKind\":\"classification\",\"completedGeneration\":1}"
    },
    {
      "kind": "queue.item.claimed",
      "targetId": "invalid-token-paste",
      "queueItemId": "item_invalid-token-paste",
      "summary": "Queue `target` work item claimed",
      "attributesJson": "{\"itemKind\":\"target\"}"
    }
  ]
}
```
## expected
```text
queue.item.completed: summary=Queue `classification` work item completed item=evidence-classifier
queue.item.claimed: summary=Queue `target` work item claimed item=invalid-token-paste
```
# ReviewBulkAndIndividualExpansionUseBoundedRequests
## scenario
```json
{
  "operation": "review-detail-requests"
}
```
## review request script
```json
{
  "workspace": "workspace",
  "transform": "transform",
  "syntheticLocationKey": "location/c",
  "locations": {
    "location/a": { "key": "location/a", "targetId": "target-a", "editKey": "edit-a", "file": "src/a.cs", "hunkIndex": 1, "oldStart": 10, "oldCount": 1, "newStart": 10, "newCount": 1, "line": 10, "diff": "@@ -10 +10 @@\n-old\n+new" },
    "location/b": { "key": "location/b", "targetId": "target-a", "editKey": "edit-b", "file": "src/b.cs", "hunkIndex": 1, "oldStart": 20, "oldCount": 1, "newStart": 20, "newCount": 1, "line": 20, "diff": "@@ -20 +20 @@\n-old\n+new" }
  },
  "change": {
    "key": "change/a", "editGroupId": "group-a", "shapeName": "syntactic", "label": "Change A",
    "isUnclassified": false,
    "fileKeys": ["target-a\u001fsrc/a.cs", "target-a\u001fsrc/b.cs"],
    "targetIds": ["target-a"],
    "stats": { "locationCount": 2, "fileCount": 2, "addedLineCount": 2, "deletedLineCount": 2 },
    "targetStats": { "target-a": { "locationCount": 2, "fileCount": 2, "addedLineCount": 2, "deletedLineCount": 2 } },
    "searchText": "change a src/a.cs src/b.cs target-a",
    "detailLoaded": true,
    "issues": [],
    "patterns": []
  },
  "pageResponse": {
    "operation": "review.page", "transformId": "transform", "transformName": "Transform", "lastEventSequence": 2, "findingsRevision": "findings-a",
    "review": {
      "operation": "review.changes", "transformId": "transform", "transformName": "Transform",
      "lastEventSequence": 2, "sourceIterationId": 1, "reviewRevision": "review-a",
      "status": "ready", "rootGroupKeys": ["group/a"],
      "groups": {
        "group/a": {
          "groupId": "semantic-group:a",
          "label": "Group A",
          "childGroupKeys": [],
          "changeKeys": ["change/a"],
          "editCount": 2,
          "stats": { "locationCount": 2, "fileCount": 2, "addedLineCount": 2, "deletedLineCount": 2 }
        }
      },
      "changeCount": 1, "editCount": 2, "fileCount": 2,
      "changes": {
        "change/a": {
          "editGroupId": "group-a", "label": "Change A",
          "fileKeys": ["target-a\u001fsrc/a.cs", "target-a\u001fsrc/b.cs"], "targetIds": ["target-a"],
          "stats": { "locationCount": 2, "fileCount": 2, "addedLineCount": 2, "deletedLineCount": 2 },
          "targetLocationCounts": [2], "targetFileCounts": [2], "targetAddedLineCounts": [2], "targetDeletedLineCounts": [2],
          "searchText": "change a src/a.cs src/b.cs target-a"
        }
      },
      "diffSummary": { "changedFileCount": 2, "addedLineCount": 2, "deletedLineCount": 2 }
    },
    "decisionState": {
      "operation": "review.decisions", "transformId": "transform", "transformName": "Transform",
      "lastEventSequence": 2, "sourceIterationId": 1, "reviewRevision": "review-a", "findingsRevision": "findings-a", "decisionRevision": 0,
      "requestedChangesCount": 0, "requestedLocationCount": 0, "requestedTargetIds": [], "decisions": []
    },
    "findings": {
      "operation": "review.findings", "transformId": "transform", "transformName": "Transform",
      "lastEventSequence": 2, "sourceIterationId": 1, "findingsRevision": "findings-a", "validations": []
    }
  },
  "changeNodeResponse": {
    "operation": "review.node", "transformId": "transform", "transformName": "Transform",
    "lastEventSequence": 2, "reviewRevision": "review-a", "scopeKind": "change", "scopeKey": "change/a",
    "change": { "key": "change/a", "editGroupId": "group-a", "shapeName": "syntactic", "label": "Change A", "locationKeys": [], "issueKeys": [], "patternKeys": [] },
    "locations": {}, "issues": {}, "patterns": {}
  },
  "changeChildResponses": [
    {
      "operation": "review.children", "transformId": "transform", "transformName": "Transform",
      "lastEventSequence": 2, "reviewRevision": "review-a", "parentKind": "change", "parentKey": "change/a",
      "nextCursor": "cursor-2", "pageSize": 1, "totalCount": 2, "hasNext": true,
      "items": [
        { "kind": "location", "scopeKey": "location/a", "changeKey": "change/a", "location": { "key": "location/a", "targetId": "target-a", "editKey": "edit-a", "file": "src/a.cs", "hunkIndex": 1, "oldStart": 10, "oldCount": 1, "newStart": 10, "newCount": 1, "line": 10 } }
      ]
    },
    {
      "operation": "review.children", "transformId": "transform", "transformName": "Transform",
      "lastEventSequence": 2, "reviewRevision": "review-a", "parentKind": "change", "parentKey": "change/a",
      "cursor": "cursor-2", "pageSize": 1, "totalCount": 2, "hasNext": false,
      "items": [
        { "kind": "location", "scopeKey": "location/b", "changeKey": "change/a", "location": { "key": "location/b", "targetId": "target-a", "editKey": "edit-b", "file": "src/b.cs", "hunkIndex": 1, "oldStart": 20, "oldCount": 1, "newStart": 20, "newCount": 1, "line": 20 } }
      ]
    }
  ],
  "groupChildResponses": [
    {
      "operation": "review.children", "transformId": "transform", "transformName": "Transform",
      "lastEventSequence": 2, "reviewRevision": "review-a", "parentKind": "group", "parentKey": "group/a",
      "nextCursor": "cursor-2", "pageSize": 1, "totalCount": 2, "hasNext": true,
      "items": [
        { "kind": "location", "scopeKey": "location/a", "changeKey": "change/a",
          "location": { "key": "location/a", "targetId": "target-a", "editKey": "edit-a", "file": "src/a.cs", "hunkIndex": 1, "oldStart": 10, "oldCount": 1, "newStart": 10, "newCount": 1, "line": 10 }
        }
      ]
    },
    {
      "operation": "review.children", "transformId": "transform", "transformName": "Transform",
      "lastEventSequence": 2, "reviewRevision": "review-a", "parentKind": "group", "parentKey": "group/a",
      "cursor": "cursor-2", "pageSize": 1, "totalCount": 2, "hasNext": false,
      "items": [
        { "kind": "location", "scopeKey": "location/b", "changeKey": "change/a",
          "location": { "key": "location/b", "targetId": "target-a", "editKey": "edit-b", "file": "src/b.cs", "hunkIndex": 1, "oldStart": 20, "oldCount": 1, "newStart": 20, "newCount": 1, "line": 20 }
        }
      ]
    }
  ],
  "validationChildResponse": {
    "operation": "review.children", "transformId": "transform", "transformName": "Transform",
    "lastEventSequence": 2, "findingsRevision": "findings-a",
    "parentKind": "validation-group", "parentKey": "validation-group/a",
    "pageSize": 100, "totalCount": 0, "hasNext": false, "items": []
  },
  "locationResponse": {
    "operation": "review.node", "transformId": "transform", "transformName": "Transform",
    "lastEventSequence": 2, "reviewRevision": "review-a", "scopeKind": "location", "scopeKey": "location/a",
    "location": { "key": "location/a", "targetId": "target-a", "editKey": "edit-a", "file": "src/a.cs", "hunkIndex": 1, "oldStart": 10, "oldCount": 1, "newStart": 10, "newCount": 1, "line": 10, "diff": "@@ -10 +10 @@\n-old\n+new" },
    "diff": "@@ -10 +10 @@\n-old\n+new"
  }
}
```
## expected
```text
bulkState:intent=true materialized=true evicted=true rematerialized=true suppressed=true explicitRetained=true
bulkSnapshot:intent=1 materialized=0 suppressed=true materializedSaved=false
collapse:changed=true retainedDetails=0
change:requests=2 locations=2 cachedDetails=3
group:requests=2 changeRequests=0 locations=2 cachedDetails=2
single:changeRequests=0 locationRequests=1 inflightRequests=1 revisitRequests=1 sharedResults=true,true revisitResult=true cachedLocations=1
validation:requests=1 cachedDetails=1
```
# ReviewChangesHydrateNormalizedIssueSummaries
## scenario
```json
{
  "operation": "review-edit-group-issues",
  "snapshot": {
    "status": "ready",
    "rootGroupKeys": ["group:issues"],
    "changeCount": 2,
    "editCount": 3,
    "fileCount": 0,
    "groups": {
      "group:issues": {
        "key": "group:issues",
        "groupId": "semantic-group:issues",
        "label": "Issues",
        "childGroupKeys": [],
        "changeKeys": [
          "change:a",
          "change:b"
        ],
        "editCount": 3
      }
    },
    "changes": {
      "change:a": {
        "key": "change:a",
        "editGroupId": "edit-group-a",
        "shapeName": "",
        "label": "Change A",
        "locationKeys": [
          "location:a0",
          "location:a1"
        ],
        "issueKeys": [
          "i0",
          "i1"
        ],
        "patternKeys": [],
        "hunkKeys": []
      },
      "change:b": {
        "key": "change:b",
        "editGroupId": "edit-group-b",
        "shapeName": "",
        "label": "Change B",
        "locationKeys": [
          "location:b2"
        ],
        "issueKeys": [
          "i2"
        ],
        "patternKeys": [],
        "hunkKeys": []
      }
    },
    "issues": {
      "i0": {
        "locationKey": "location:a0",
        "issueId": "issue-1",
        "code": "E100",
        "status": "resolved"
      },
      "i1": {
        "locationKey": "location:a1",
        "issueId": "issue-1",
        "code": "E100",
        "status": "resolved"
      },
      "i2": {
        "locationKey": "location:b2",
        "issueId": "issue-2",
        "code": "E200",
        "status": "unresolved"
      }
    },
    "patterns": {},
    "hunks": {},
    "locations": {
      "location:a0": {
        "key": "location:a0",
        "targetId": "alpha",
        "editKey": "edit-a0",
        "file": "",
        "line": 0
      },
      "location:a1": {
        "key": "location:a1",
        "targetId": "alpha",
        "editKey": "edit-a1",
        "file": "",
        "line": 0
      },
      "location:b2": {
        "key": "location:b2",
        "targetId": "beta",
        "editKey": "edit-b2",
        "file": "",
        "line": 0
      }
    }
  }
}
```
## expected
```text
# edit-group-a
  issue-1:E100:resolved:alpha
  issue-1:E100:resolved:alpha
# edit-group-b
  issue-2:E200:unresolved:beta
```
# ReviewDetailRoutesPreserveServerIssuedEntryIdentities
## scenario
```json
{
  "operation": "review-detail-routes"
}
```
## review routes
```json
{
  "workspace": "workspace",
  "transform": "transform",
  "changeKey": "change/a b",
  "changePage": 2,
  "locationKey": "location/a b",
  "locationContext": 3,
  "validationKey": "validation/a b"
}
```
## expected
```text
page=/api/workspaces/workspace/transforms/transform/review/page
change=/api/workspaces/workspace/transforms/transform/review/children/change%2Fa%20b?limit=2
location=/api/workspaces/workspace/transforms/transform/review/nodes/location%2Fa%20b
locationContext=/api/workspaces/workspace/transforms/transform/review/nodes/location%2Fa%20b?context=3
validation=/api/workspaces/workspace/transforms/transform/review/children/validation%2Fa%20b?limit=100
decisions=/api/workspaces/workspace/transforms/transform/review/decisions
decision=/api/workspaces/workspace/transforms/transform/review/decisions/change%2Fa%20b
```
# ReviewDiffDetailSeparatesVirtualizationFromHunkGrid
## scenario
```json
{
  "operation": "review-diff-detail-structure"
}
```
## review location
```json
{
  "key": "location",
  "targetId": "target",
  "file": "src/Worker.cs",
  "line": 2,
  "oldStart": 2,
  "oldCount": 1,
  "newStart": 2,
  "newCount": 1
}
```
## diff location
```diff
diff --git a/src/Worker.cs b/src/Worker.cs
--- a/src/Worker.cs
+++ b/src/Worker.cs
@@ -2 +2 @@
-Old();
+New();
```
## change facts
```json
[
  {
    "factId": "rename",
    "editKey": "edit",
    "ordinal": 0,
    "kind": "replace",
    "atomKind": "identifier",
    "extractionMethod": "syntactic",
    "beforeRange": {
      "startLine": 2,
      "startColumn": 1,
      "endLine": 2,
      "endColumn": 4
    },
    "afterRange": {
      "startLine": 2,
      "startColumn": 1,
      "endLine": 2,
      "endColumn": 4
    }
  }
]
```
## expected
```text
detailClass=dashboard-leaf-detail
hunkClass=diff-hunk dashboard-leaf-diff
wrapperVirtualized=false
hunkVirtualized=false
hunkGrid=true
diffRows=2
plainHighlights=2
factOverlays=0
```
# ReviewEntryExpansionControlsAllChildRows
## scenario
```json
{
  "operation": "review-entry-expansion"
}
```
## review finding
```json
{
  "scopeKey": "validation/build",
  "validationId": "build",
  "failedTargetCount": 2,
  "missingTargetCount": 0,
  "groups": [
    { "scopeKey": "validation/build/exit-1", "parentScopeKey": "validation/build", "label": "Validation failed with exit code 1", "description": "The validation command failed with process exit code 1 for these targets.", "status": "failed", "exitCode": 1, "targetCount": 1, "failedTargetCount": 1, "missingTargetCount": 0, "targetIds": ["alpha"], "searchText": "alpha" },
    { "scopeKey": "validation/build/exit-2", "parentScopeKey": "validation/build", "label": "Validation failed with exit code 2", "description": "The validation command failed with process exit code 2 for these targets.", "status": "failed", "exitCode": 2, "targetCount": 1, "failedTargetCount": 1, "missingTargetCount": 0, "targetIds": ["beta"], "searchText": "beta" }
  ]
}
```
## expected
```text
expanded=true
outerRetained=true
childrenCollapsed=true
```
# ReviewFixBehaviorsRemainRequestOwned
## scenario
```json
{
  "operation": "review-fix-behaviors",
  "snapshot": {
    "status": "ready",
    "rootGroupKeys": ["group:auto"],
    "changeCount": 3,
    "editCount": 3,
    "fileCount": 1,
    "groups": {
      "group:auto": {
        "key": "group:auto",
        "groupId": "semantic-group:auto",
        "label": "Auto",
        "childGroupKeys": [],
        "changeKeys": [
          "change:auto",
          "change:issues",
          "change:patterns"
        ],
        "editCount": 3,
        "fileCount": 1
      }
    },
    "changes": {
      "change:auto": {
        "key": "change:auto",
        "editGroupId": "group",
        "shapeName": "",
        "label": "Change",
        "locationKeys": [
          "location:a"
        ],
        "issueKeys": [
          "i0"
        ],
        "patternKeys": [],
        "hunkKeys": []
      },
      "change:issues": {
        "key": "change:issues",
        "editGroupId": "group",
        "shapeName": "",
        "label": "Change",
        "locationKeys": [
          "location:a"
        ],
        "issueKeys": [
          "i0"
        ],
        "patternKeys": [],
        "hunkKeys": []
      },
      "change:patterns": {
        "key": "change:patterns",
        "editGroupId": "group",
        "shapeName": "",
        "label": "Change",
        "locationKeys": [
          "location:a"
        ],
        "issueKeys": [
          "i0"
        ],
        "patternKeys": [],
        "hunkKeys": []
      }
    },
    "locations": {
      "location:a": {
        "key": "location:a",
        "targetId": "target",
        "editKey": "edit-a",
        "file": "src/a.cs",
        "line": 1
      }
    },
    "issues": {
      "i0": {
        "locationKey": "location:a",
        "issueId": "issue",
        "code": "E1",
        "status": "resolved"
      }
    },
    "patterns": {},
    "hunks": {}
  }
}
```
## review controls
```json
{
  "selectedSequence": 88,
  "availableSequence": 99,
  "targetId": "target-a",
  "filePaths": ["src/first.cs", "src/second.cs"],
  "compactLocations": [
    { "key": "location:1" },
    { "key": "location:2" },
    { "key": "location:3" },
    { "key": "location:4" }
  ],
  "parentScopeKey": "group:a",
  "childScopeKey": "location:b",
  "pageIndex": 3,
  "pageCount": 9,
  "visibility": ["visible", "hidden"],
  "decisionKinds": ["approved", "changes-requested"],
  "changeKey": "change:a",
  "decisionError": "failed",
  "mutationErrorLabels": ["revision", "parent", "generic"],
  "mutationErrors": [
    { "status": 409, "code": "review_decision_revision_conflict", "message": "revision" },
    { "status": 409, "code": "review_parent_feedback_lock", "message": "parent" },
    { "status": 500, "code": "unknown", "message": "unknown" }
  ],
  "feedback": [
    { "kind": "changes-requested", "feedback": "one" },
    { "kind": "approved", "feedback": "" },
    null,
    { "kind": "changes-requested", "feedback": "two" }
  ],
  "iterationPresentations": [
    { "decisionsEnabled": false, "hasFeedback": false, "activeTargetCount": 0, "hasOpenFeedbackEditor": false, "starting": false, "clearing": false },
    { "decisionsEnabled": true, "hasFeedback": false, "activeTargetCount": 0, "hasOpenFeedbackEditor": false, "starting": false, "clearing": false },
    { "decisionsEnabled": true, "hasFeedback": true, "activeTargetCount": 0, "hasOpenFeedbackEditor": false, "starting": false, "clearing": false }
  ],
  "fallbackPatterns": [
    { "title": "First pattern", "find": { "snippet": "OldOne()" } },
    { "title": "Second pattern", "find": { "snippet": "OldTwo()" } }
  ],
  "filteredTarget": "target-a",
  "targetFilteredGroups": [
    {
      "key": "group:singleton",
      "groupId": "semantic-group:singleton",
      "label": "Singleton",
      "kind": "semantic",
      "childGroups": [],
      "editCount": 2,
      "stats": { "locationCount": 2, "fileCount": 2, "addedLineCount": 2, "deletedLineCount": 2 },
      "changes": [
        {
          "key": "change:singleton",
          "editGroupId": "singleton",
          "shapeName": "",
          "label": "Singleton change",
          "isUnclassified": false,
          "locationKeys": ["location:a", "location:b"],
          "fileKeys": ["target-a\u001fsrc/a.cs", "target-b\u001fsrc/b.cs"],
          "fileScopeKeys": ["file:a", "file:b"],
          "targetIds": ["target-a", "target-b"],
          "stats": { "locationCount": 2, "fileCount": 2, "addedLineCount": 2, "deletedLineCount": 2 },
          "targetStats": {
            "target-a": { "locationCount": 1, "fileCount": 1, "addedLineCount": 1, "deletedLineCount": 1 },
            "target-b": { "locationCount": 1, "fileCount": 1, "addedLineCount": 1, "deletedLineCount": 1 }
          },
          "searchText": "",
          "detailLoaded": true,
          "locations": [
            { "key": "location:a", "targetId": "target-a", "editKey": "edit-a", "file": "src/a.cs", "line": 1 },
            { "key": "location:b", "targetId": "target-b", "editKey": "edit-b", "file": "src/b.cs", "line": 1 }
          ],
          "files": [],
          "issues": [],
          "patterns": []
        }
      ]
    }
  ]
}
```
## expected
```text
changedFileExact=true
deepLinkPreserved=88
serverClampedPage=3
catalogRetry=true/false
reviewFactsResolve=true
reviewFactsShared=true
reviewDecisionDetail=none:true approval:true rejection:false
reviewDecisionError=none:false row:true editor:false
reviewFeedbackCount=2
reviewFeedbackActivate=parent:1 child:1 renders:1
reviewMutationErrors=revision:Review changed. Check the updated row and submit again.|parent:Changes are now requested for the parent group. Draft kept.|generic:Unable to save feedback
reviewActionsBlocked=Wait until the current iteration finishes
reviewSubmitBlocked=false:Wait until the current iteration finishes
reviewSubmitEmpty=false:No review feedback to submit
reviewSubmitReady=true:Submit feedback for the next iteration
stableFallbackPatternKey=true
singletonTargetFilter=target-a:target-a
observationScroll=change/finding
compactExamples=3/1
```
# ReviewGroupsCurrentChangesBySemanticGroupWithAnUnclassifiedTail
## scenario
```json
{
  "operation": "review-groups",
  "snapshot": {
    "status": "partial",
    "reason": "One change remained unclassified.",
    "rootGroupKeys": ["group:paste", "group:other"],
    "changeCount": 2,
    "editCount": 3,
    "fileCount": 3,
    "groups": {
      "group:paste": {
        "key": "group:paste",
        "groupId": "semantic-group:diagnostic-string-migration",
        "label": "Migrate diagnostic strings",
        "description": "Update diagnostic string construction without token pasting.",
        "kind": "semantic",
        "childGroupKeys": [],
        "changeKeys": [
          "change:paste"
        ],
        "editCount": 2
      },
      "group:other": {
        "key": "group:other",
        "groupId": "system:unclassified-changes",
        "label": "Unclassified changes",
        "description": "Changes that could not get classified.",
        "kind": "system",
        "childGroupKeys": [],
        "changeKeys": [
          "change:unclassified"
        ],
        "editCount": 1
      }
    },
    "changes": {
      "change:paste": {
        "key": "change:paste",
        "editGroupId": "edit-group-a",
        "shapeName": "syntax",
        "removed": "##",
        "label": "Removed a redundant token-paste operator",
        "rationale": "The edit removes invalid token concatenation.",
        "confidence": "high",
        "isUnclassified": false,
        "locationKeys": [
          "location:a0",
          "location:a1"
        ],
        "issueKeys": [
          "i0"
        ],
        "patternKeys": [],
        "hunkKeys": []
      },
      "change:unclassified": {
        "key": "change:unclassified",
        "editGroupId": "edit-group-b",
        "shapeName": "syntax",
        "added": "RAW_TOKEN_SEQUENCE",
        "label": "Change could not be classified",
        "isUnclassified": true,
        "locationKeys": [
          "location:b2"
        ],
        "issueKeys": [],
        "patternKeys": [],
        "hunkKeys": []
      }
    },
    "issues": {
      "i0": {
        "locationKey": "location:a0",
        "issueId": "issue-1",
        "code": "E100",
        "status": "resolved"
      }
    },
    "patterns": {},
    "hunks": {},
    "locations": {
      "location:a0": {
        "key": "location:a0",
        "targetId": "alpha",
        "editKey": "edit-a0",
        "file": "include/a.h",
        "line": 12
      },
      "location:a1": {
        "key": "location:a1",
        "targetId": "beta",
        "editKey": "edit-a1",
        "file": "include/b.h",
        "line": 20
      },
      "location:b2": {
        "key": "location:b2",
        "targetId": "beta",
        "editKey": "edit-b2",
        "file": "src/c.cpp",
        "line": 8
      }
    }
  }
}
```
## expected
```text
status=partial reason=One change remained unclassified. groups=2 changes=2 edits=3 files=3
# semantic-group:diagnostic-string-migration:Migrate diagnostic strings:2
  Removed a redundant token-paste operator edits=2 issues=1
    include/a.h:12:alpha
    include/b.h:20:beta
# system:unclassified-changes:Unclassified changes:1
  Change could not be classified edits=1 issues=0
    src/c.cpp:8:beta
```
# ReviewGroupsPreserveLocationsWithoutCorrelations
## scenario
```json
{
  "operation": "review-groups",
  "snapshot": {
    "status": "ready",
    "rootGroupKeys": ["group:unmatched"],
    "changeCount": 1,
    "editCount": 2,
    "fileCount": 2,
    "groups": {
      "group:unmatched": {
        "key": "group:unmatched",
        "groupId": "system:unmatched",
        "label": "no correlated pattern evidence",
        "description": "Changes not correlated with pattern evidence.",
        "kind": "system",
        "childGroupKeys": [],
        "changeKeys": [
          "change:unmatched"
        ],
        "editCount": 2
      }
    },
    "changes": {
      "change:unmatched": {
        "key": "change:unmatched",
        "editGroupId": "edit-group-a",
        "shapeName": "syntax",
        "label": "Update macro syntax",
        "confidence": "high",
        "locationKeys": [
          "location:matched",
          "location:unmatched"
        ],
        "issueKeys": [],
        "patternKeys": [],
        "hunkKeys": []
      }
    },
    "issues": {},
    "patterns": {},
    "hunks": {},
    "locations": {
      "location:matched": {
        "key": "location:matched",
        "targetId": "target",
        "editKey": "edit-matched",
        "file": "src/matched.h",
        "line": 10
      },
      "location:unmatched": {
        "key": "location:unmatched",
        "targetId": "target",
        "editKey": "edit-unmatched",
        "file": "src/unmatched.h",
        "line": 20
      }
    }
  }
}
```
## expected
```text
status=ready reason=none groups=1 changes=1 edits=2 files=2
# system:unmatched:no correlated pattern evidence:2
  Update macro syntax edits=2 issues=0
    src/matched.h:10:target
    src/unmatched.h:20:target
```
# ReviewGroupsPreserveSemanticSystemAndBuiltInRoots
## scenario
```json
{
  "operation": "review-presentation-groups",
  "snapshot": {
    "status": "ready",
    "rootGroupKeys": ["group:repeated", "group:other", "group:whitespace"],
    "changeCount": 6,
    "editCount": 7,
    "fileCount": 7,
    "groups": {
      "group:repeated": {
        "key": "group:repeated",
        "groupId": "semantic-group:repeated",
        "label": "Repeated migration",
        "description": "The same migration occurs twice.",
        "kind": "semantic",
        "childGroupKeys": [],
        "changeKeys": [
          "change:repeated"
        ],
        "editCount": 2
      },
      "group:other": {
        "key": "group:other",
        "groupId": "system:unclassified-changes",
        "label": "Unclassified changes",
        "description": "Changes that could not get classified.",
        "kind": "system",
        "childGroupKeys": [],
        "changeKeys": [
          "change:a",
          "change:b",
          "change:c",
          "change:unclassified"
        ],
        "editCount": 4
      },
      "group:whitespace": {
        "key": "group:whitespace",
        "groupId": "builtin:whitespace",
        "label": "Whitespace-only changes",
        "kind": "builtin",
        "childGroupKeys": [],
        "changeKeys": [
          "change:whitespace"
        ],
        "editCount": 1
      }
    },
    "changes": {
      "change:repeated": {
        "key": "change:repeated",
        "editGroupId": "edit-group-repeated",
        "shapeName": "syntactic",
        "label": "Update repeated calls",
        "isUnclassified": false,
        "locationKeys": [
          "location:repeated-1",
          "location:repeated-2"
        ],
        "stats": {
          "locationCount": 2,
          "fileCount": 2,
          "addedLineCount": 2,
          "deletedLineCount": 2
        }
      },
      "change:a": {
        "key": "change:a",
        "editGroupId": "edit-group-a",
        "shapeName": "syntactic",
        "label": "Update call A",
        "isUnclassified": true,
        "locationKeys": [
          "location:a"
        ],
        "stats": {
          "locationCount": 1,
          "fileCount": 1,
          "addedLineCount": 1,
          "deletedLineCount": 1
        }
      },
      "change:b": {
        "key": "change:b",
        "editGroupId": "edit-group-b",
        "shapeName": "syntactic",
        "label": "Update call B",
        "isUnclassified": true,
        "locationKeys": [
          "location:b"
        ],
        "stats": {
          "locationCount": 1,
          "fileCount": 1,
          "addedLineCount": 1,
          "deletedLineCount": 1
        }
      },
      "change:c": {
        "key": "change:c",
        "editGroupId": "edit-group-c",
        "shapeName": "syntactic",
        "label": "Update call C",
        "isUnclassified": true,
        "locationKeys": [
          "location:c"
        ],
        "stats": {
          "locationCount": 1,
          "fileCount": 1,
          "addedLineCount": 1,
          "deletedLineCount": 1
        }
      },
      "change:whitespace": {
        "key": "change:whitespace",
        "editGroupId": "edit-group-whitespace",
        "shapeName": "syntactic",
        "label": "Normalize whitespace",
        "isUnclassified": false,
        "locationKeys": [
          "location:whitespace"
        ],
        "stats": {
          "locationCount": 1,
          "fileCount": 1,
          "addedLineCount": 1,
          "deletedLineCount": 1
        }
      },
      "change:unclassified": {
        "key": "change:unclassified",
        "editGroupId": "edit-group-unclassified",
        "shapeName": "syntactic",
        "label": "Change could not be classified",
        "isUnclassified": true,
        "locationKeys": [
          "location:unclassified"
        ],
        "stats": {
          "locationCount": 1,
          "fileCount": 1,
          "addedLineCount": 1,
          "deletedLineCount": 1
        }
      }
    },
    "locations": {}
  }
}
```
## expected
```text
semantic-group:repeated|semantic|Repeated migration|The same migration occurs twice.|children=0|changes=change:repeated|edits=2
  change:repeated|unclassified=false
system:unclassified-changes|system|Unclassified changes|Changes that could not get classified.|children=0|changes=change:a,change:b,change:c,change:unclassified|edits=4
  change:a|unclassified=true
  change:b|unclassified=true
  change:c|unclassified=true
  change:unclassified|unclassified=true
builtin:whitespace|builtin|Whitespace-only changes|none|children=0|changes=change:whitespace|edits=1
  change:whitespace|unclassified=false
```
# ReviewGroupsRenderRecursiveChildrenAndDirectChanges
## scenario
```json
{
  "operation": "review-groups",
  "snapshot": {
    "status": "ready",
    "rootGroupKeys": ["group:parent"],
    "changeCount": 2,
    "editCount": 2,
    "fileCount": 2,
    "groups": {
      "group:parent": {
        "key": "group:parent",
        "groupId": "semantic-group:parent",
        "label": "Macro updates",
        "kind": "semantic",
        "childGroupKeys": ["group:matched", "group:unmatched"],
        "changeKeys": [],
        "editCount": 2
      },
      "group:matched": {
        "key": "group:matched",
        "groupId": "semantic-group:matched",
        "parentKey": "group:parent",
        "label": "Remove token paste",
        "description": "Changed lines correlated with the remove-paste pattern.",
        "kind": "semantic",
        "childGroupKeys": [],
        "changeKeys": [
          "change:matched"
        ],
        "editCount": 1
      },
      "group:unmatched": {
        "key": "group:unmatched",
        "groupId": "system:unmatched",
        "parentKey": "group:parent",
        "label": "no correlated pattern evidence",
        "description": "Changes not correlated with pattern evidence.",
        "kind": "system",
        "childGroupKeys": [],
        "changeKeys": [
          "change:unmatched"
        ],
        "editCount": 1
      }
    },
    "changes": {
      "change:matched": {
        "key": "change:matched",
        "editGroupId": "edit-group-a",
        "shapeName": "syntax",
        "label": "Update macro syntax",
        "confidence": "high",
        "locationKeys": [
          "location:matched"
        ],
        "issueKeys": [],
        "patternKeys": [
          "p0"
        ],
        "hunkKeys": []
      },
      "change:unmatched": {
        "key": "change:unmatched",
        "editGroupId": "edit-group-a",
        "shapeName": "syntax",
        "label": "Update macro syntax",
        "confidence": "high",
        "locationKeys": [
          "location:unmatched"
        ],
        "issueKeys": [],
        "patternKeys": [],
        "hunkKeys": []
      }
    },
    "issues": {},
    "patterns": {
      "p0": {
        "locationKey": "location:matched",
        "patternId": "remove-paste",
        "title": "Remove token paste",
        "description": "Changed lines correlated with the remove-paste pattern.",
        "role": "find"
      }
    },
    "hunks": {},
    "locations": {
      "location:matched": {
        "key": "location:matched",
        "targetId": "target",
        "editKey": "edit-matched",
        "file": "src/matched.h",
        "line": 10
      },
      "location:unmatched": {
        "key": "location:unmatched",
        "targetId": "target",
        "editKey": "edit-unmatched",
        "file": "src/unmatched.h",
        "line": 20
      }
    }
  }
}
```
## expected
```text
status=ready reason=none groups=1 changes=2 edits=2 files=2
# semantic-group:parent:Macro updates:2
  # semantic-group:matched:Remove token paste:1
    Update macro syntax edits=1 issues=0
      src/matched.h:10:target
  # system:unmatched:no correlated pattern evidence:1
    Update macro syntax edits=1 issues=0
      src/unmatched.h:20:target
```
# ReviewPendingStateFollowsTheClassificationQueueGeneration
## scenario
```json
{
  "operation": "review-groups",
  "snapshot": {
    "status": "pending",
    "rootGroupKeys": ["group:paste"],
    "changeCount": 1,
    "editCount": 1,
    "fileCount": 1,
    "groups": {
      "group:paste": {
        "key": "group:paste",
        "groupId": "semantic-group:diagnostic-string-migration",
        "label": "Migrate diagnostic strings",
        "kind": "semantic",
        "childGroupKeys": [],
        "changeKeys": [
          "change:paste"
        ],
        "editCount": 1
      }
    },
    "changes": {
      "change:paste": {
        "key": "change:paste",
        "editGroupId": "edit-group-a",
        "shapeName": "syntax",
        "label": "Removed a redundant token-paste operator",
        "confidence": "high",
        "locationKeys": [
          "location:a"
        ],
        "issueKeys": [],
        "patternKeys": [],
        "hunkKeys": []
      }
    },
    "issues": {},
    "patterns": {},
    "hunks": {},
    "locations": {
      "location:a": {
        "key": "location:a",
        "targetId": "alpha",
        "editKey": "edit-a",
        "file": "src/a.cpp",
        "line": 4
      }
    }
  }
}
```
## expected
```text
status=pending reason=none groups=1 changes=1 edits=1 files=1
# semantic-group:diagnostic-string-migration:Migrate diagnostic strings:1
  Removed a redundant token-paste operator edits=1 issues=0
    src/a.cpp:4:alpha
```
# ReviewRefinementBlocksBusyAndFeedbackStates
## scenario
```json
{ "operation": "review-refinement" }
```
## refinement states
```json
[
  { "label": "ready", "ready": true, "busy": false, "feedback": false },
  { "label": "iteration", "ready": true, "busy": true, "feedback": false },
  { "label": "review", "ready": false, "busy": true, "feedback": false },
  { "label": "pending", "ready": false, "busy": false, "feedback": false },
  { "label": "feedback", "ready": true, "busy": false, "feedback": true }
]
```
## expected
```text
ready: enabled=true; tooltip=Refine review groups and observations; fullStop=false
iteration: enabled=false; tooltip=Wait until the current operation finishes; fullStop=false
review: enabled=false; tooltip=Wait until the current operation finishes; fullStop=false
pending: enabled=false; tooltip=Wait until the review is ready; fullStop=false
feedback: enabled=false; tooltip=Unable to refine review while feedback is pending; fullStop=false
```

# ReviewShowsClassificationInfrastructureFailureAsPartial
## scenario
```json
{
  "operation": "review-groups",
  "snapshot": {
    "status": "partial",
    "reason": "Storage integrity failed.",
    "rootGroupKeys": ["group:paste"],
    "changeCount": 1,
    "editCount": 1,
    "fileCount": 1,
    "groups": {
      "group:paste": {
        "key": "group:paste",
        "groupId": "semantic-group:diagnostic-string-migration",
        "label": "Migrate diagnostic strings",
        "kind": "semantic",
        "childGroupKeys": [],
        "changeKeys": [
          "change:paste"
        ],
        "editCount": 1
      }
    },
    "changes": {
      "change:paste": {
        "key": "change:paste",
        "editGroupId": "edit-group-a",
        "shapeName": "syntax",
        "label": "Removed a redundant token-paste operator",
        "confidence": "high",
        "locationKeys": [
          "location:a"
        ],
        "issueKeys": [],
        "patternKeys": [],
        "hunkKeys": []
      }
    },
    "issues": {},
    "patterns": {},
    "hunks": {},
    "locations": {
      "location:a": {
        "key": "location:a",
        "targetId": "alpha",
        "editKey": "edit-a",
        "file": "src/a.cpp",
        "line": 4
      }
    }
  }
}
```
## expected
```text
status=partial reason=Storage integrity failed. groups=1 changes=1 edits=1 files=1
# semantic-group:diagnostic-string-migration:Migrate diagnostic strings:1
  Removed a redundant token-paste operator edits=1 issues=0
    src/a.cpp:4:alpha
```
# ScenarioAccessTrackingReportsExactPropertiesAndInputs
## scenario
```json
{
  "operation": "scenario-access-tracking",
  "mode": "exact"
}
```
## tracking input
```json
{
  "value": "consumed"
}
```
## expected
```text
value=exact:consumed
properties=mode,operation
inputs=tracking input
```
# ScenarioAccessTrackingReservedNamesRemainAuthoredAndOutOfBand
## scenario
```json
{
  "operation": "scenario-access-tracking",
  "mode": "reserved",
  "scenarioInputs": "authored-scenario-inputs",
  "consumedInputNames": "authored-consumed-inputs",
  "consumedPropertyNames": "authored-consumed-properties"
}
```
## tracking input
```json
{
  "value": "consumed"
}
```
## expected
```text
value=reserved:consumed
properties=mode,operation
inputs=tracking input
reservedBefore=mode,operation
reserved=authored-scenario-inputs|authored-consumed-inputs|authored-consumed-properties
reservedAfter=consumedInputNames,consumedPropertyNames,mode,operation,scenarioInputs
```
# SemanticClassificationMetricsExposeStructuredCounts
## scenario
```json
{
  "operation": "semantic-classification-metrics",
  "event": {
    "kind": "classification.semantic.completed",
    "status": "completed",
    "summary": "Semantic classification completed"
  },
  "snapshot": {
    "editGroupCount": 13,
    "dirtyEditGroupCount": 13,
    "carriedEditGroupCount": 0,
    "classifiedEditGroupCount": 13,
    "semanticGroupCount": 14,
    "leafSemanticGroupCount": 11,
    "parentSemanticGroupCount": 3,
    "newGroupCount": 14,
    "groupBatchCount": 1,
    "hierarchyClassified": true,
    "repairCount": 0
  }
}
```
## expected
```text
Primary=Semantic classification completed
Status=completed
Coverage=13 / 13
Updated=13
Reused=0
Created=14
Parents=3
Leaves=11
Batches=1
```
# SequencedResourcesRetainInvalidationsThroughRacesFailuresAndPauses
## scenario
```json
{
  "operation": "sequenced-resource-lifecycle"
}
```
## resource script
```json
{
  "invalidations": [10, 11, 12, 13],
  "responses": [
    { "lastEventSequence": 9, "value": "old" },
    { "lastEventSequence": 10, "value": "current" },
    { "lastEventSequence": 11, "value": "raced" },
    { "lastEventSequence": 12, "value": "caught-up" },
    { "lastEventSequence": 13, "value": "resumed" }
  ],
  "failure": "Refresh failed."
}
```
## expected
```text
stale=stale pending=true required=10
current=current acceptedPending=false
advancedDuringLoad=stale retained=current required=12
failed=Error retained=caught-up pending=true
paused=AbortError signalAborted=true pending=true
resumedSequence=13 invalidRejected=true disposed=true
```
# SeverityDebugExactExcludesHigherSeverities
## scenario
```json
{
  "operation": "severity-filter",
  "filter": "debug",
  "events": [
    {
      "sequence": 1,
      "severity": "debug",
      "kind": "agent.tool.started",
      "summary": "Tool started"
    },
    {
      "sequence": 2,
      "severity": "info",
      "kind": "decision.evidence",
      "summary": "Decision evidence collected"
    },
    {
      "sequence": 3,
      "severity": "warning",
      "kind": "review.claim.rejected",
      "summary": "Claim rejected"
    },
    {
      "sequence": 4,
      "severity": "error",
      "kind": "target.failed",
      "summary": "Target failed"
    }
  ]
}
```
## expected
```text
1:debug:agent.tool.started:Tool started
```
# SeverityInfoPlusExcludesDebug
## scenario
```json
{
  "operation": "severity-filter",
  "filter": "info+",
  "events": [
    {
      "sequence": 1,
      "severity": "debug",
      "kind": "agent.tool.started",
      "summary": "Tool started"
    },
    {
      "sequence": 2,
      "severity": "info",
      "kind": "decision.evidence",
      "summary": "Decision evidence collected"
    },
    {
      "sequence": 3,
      "severity": "warning",
      "kind": "review.claim.rejected",
      "summary": "Claim rejected"
    },
    {
      "sequence": 4,
      "severity": "error",
      "kind": "target.failed",
      "summary": "Target failed"
    }
  ]
}
```
## expected
```text
2:info:decision.evidence:Decision evidence collected
3:warning:review.claim.rejected:Claim rejected
4:error:target.failed:Target failed
```
# SharedAggregateRequestsUseBoundedConcurrency
## scenario
```json
{
  "operation": "bounded-requests"
}
```
## request limits
```json
{ "requestCount": 10 }
```
## expected
```text
maximum=4
completed=10
```
# SharedLayeredPendingRowsUseViewNeutralMarkup
## scenario
```json
{
  "operation": "layered-pending-structure"
}
```
## expected
```text
tree=div.dashboard-layered-body.dashboard-layered-card-body.dashboard-layered-pending-body>[div.dashboard-layered-row-summary.dashboard-layered-pending-row>[span.dashboard-layered-pending-line]]
reviewClasses=0
pendingRows=1
```
# StatusPresentationUsesBackendLabelsAndFallback
## scenario
```json
{
  "operation": "status-presentation",
  "items": [
    {
      "label": "backend-needs-review",
      "statusPresentation": {
        "state": "needs_review",
        "label": "Transform needs review",
        "tone": "warning",
        "icon": "alert-circle",
        "rawStatus": "Failed"
      }
    },
    {
      "label": "backend-unavailable",
      "statusPresentation": {
        "state": "unavailable",
        "label": "Status unavailable",
        "tone": "warning",
        "icon": "shield-alert",
        "rawStatus": "load-error"
      }
    },
    {
      "label": "fallback-failed"
    },
    {
      "label": "fallback-draft"
    }
  ]
}
```
## expected
```text
backend-needs-review title=Transform needs review tone=warning
backend-unavailable title=Status unavailable tone=warning
fallback-failed title=Status unavailable tone=warning
fallback-draft title=Status unavailable tone=warning
```
# SupplementalResourcesRetryAtZeroAndResumeAfterPause
## scenario
```json
{
  "operation": "supplemental-resource-lifecycle"
}
```
## supplemental script
```json
{
  "ownerId": "progress",
  "name": "test supplemental",
  "slot": "supplemental",
  "failure": "first load fails",
  "retryDelayMilliseconds": 0,
  "refreshSequences": [0, 5],
  "delays": [10, 5, 10]
}
```
## expected
```text
zeroSequenceAttempts=2 commits=0 renders=2
pausedRequests=0 resumed=5 clears=2 releases=3
```
# SynchronizedSemanticClassificationUsesCompactMetrics
## scenario
```json
{
  "operation": "semantic-classification-metrics",
  "event": {
    "kind": "classification.semantic.completed",
    "status": "synchronized",
    "summary": "Semantic classification synchronized"
  },
  "snapshot": {
    "editGroupCount": 24,
    "dirtyEditGroupCount": 0,
    "carriedEditGroupCount": 24,
    "classifiedEditGroupCount": 24,
    "semanticGroupCount": 9,
    "leafSemanticGroupCount": 8,
    "parentSemanticGroupCount": 1,
    "newGroupCount": 0,
    "groupBatchCount": 0,
    "hierarchyClassified": false,
    "repairCount": 0
  }
}
```
## expected
```text
Primary=Semantic classification synchronized
Status=synchronized
Coverage=24 / 24
Updated=0
Reused=24
Parents=1
Leaves=8
```
# TargetAndChangesStateProjectionsRemainDeterministic
## scenario
```json
{
  "operation": "dashboard-state-projections"
}
```
## state projections
```json
{
  "initialTarget": { "targetFilter": "all", "targetPageIndex": 4 },
  "targetActions": [
    { "name": "status", "value": "REVIEW" },
    { "name": "page", "value": 3 },
    { "name": "window", "value": 999 }
  ],
  "pageSizes": [25, 999],
  "acceptedPages": [[2, 7], ["bad", 7]],
  "files": [
    { "targetId": "beta", "filePath": "src/z/file.cs", "changeType": "Modified", "language": "C#", "issueEvidence": [{}] },
    { "targetId": "alpha", "filePath": "src/a/file.cs", "changeType": "Created", "correlations": [{ "evidenceKind": "pattern" }] },
    { "targetId": "alpha", "filePath": "README.md", "changeType": "Modified" }
  ],
  "filters": [
    { "search": "c#", "change": "all", "evidence": "all" },
    { "search": "", "change": "all", "evidence": "none" },
    { "search": "", "change": "created", "evidence": "all" }
  ],
  "selectedFile": { "targetId": "alpha", "filePath": "src/a/file.cs" }
}
```
## expected
```text
targetStatus=targetStatus=review targetShow=25 targetPage=1 targetSearch=<empty>
targetPage=targetStatus=review targetShow=25 targetPage=3 targetSearch=<empty>
targetWindow=targetStatus=review targetShow=25 targetPage=1 targetSearch=<empty>
targetSizes=25/25
targetAcceptedPage=2/7
treeRoots=alpha,beta
treeFirst=src/a/file.cs
treeAncestors=src|src/a
searchMatches=beta
noEvidenceMatches=README.md
createdMatches=src/a/file.cs
selected=alpha:src/a/file.cs
```
# TargetFiltersExposeTheTargetStatusBadges
## scenario
```json
{
  "operation": "target-filters"
}
```
## expected
```text
all:All statuses
failed:Failed
canceled:Canceled
review:Needs review
running:Running
queued:Queued
completed:Ready to review
pending:Pending
```
# TargetIssueCountsIncludeUnverifiedEvidence
## scenario
```json
{
  "operation": "target-issue-counts",
  "snapshot": {
    "targets": [
      {
        "targetId": "default",
        "issueEvidenceCount": 363,
        "issueEvidenceResolvedCount": 144,
        "issueEvidenceUnresolvedCount": 0,
        "issueEvidenceUnverifiedCount": 219
      },
      {
        "targetId": "secondary",
        "issueEvidenceCount": 6,
        "issueEvidenceResolvedCount": 2,
        "issueEvidenceUnresolvedCount": 1,
        "issueEvidenceUnverifiedCount": 3
      }
    ],
    "evidence": {
      "issueEvidenceCount": 369,
      "issueEvidenceResolvedCount": 146,
      "issueEvidenceUnresolvedCount": 1,
      "issueEvidenceUnverifiedCount": 222
    }
  }
}
```
## expected
```text
default=144/363 resolved=144 unresolved=0 unverified=219
secondary=2/6 resolved=2 unresolved=1 unverified=3
all=146/369 resolved=146 unresolved=1 unverified=222
```
# TransformContextUsesTransformActivityAndNewestFirstGroupOrder
## scenario
```json
{
  "operation": "transform-context-options",
  "transforms": [
    {
      "id": "repo-old",
      "name": "Old transform",
      "group": "owner/repo",
      "createdAt": "2026-07-21T11:00:00Z",
      "updatedAt": "2026-07-21T12:00:00Z"
    },
    {
      "id": "repo-new",
      "name": "New transform",
      "group": "owner/repo",
      "createdAt": "2026-07-21T11:30:00Z",
      "updatedAt": "2026-07-21T13:00:00Z",
      "lastOpenedAt": "2026-07-21T13:05:00Z"
    },
    {
      "id": "repo-created",
      "name": "Created-only transform",
      "group": "owner/repo",
      "createdAt": "2026-07-21T10:00:00Z"
    },
    {
      "id": "workspace-fallback",
      "name": "Old transform",
      "group": "Workspaces"
    }
  ]
}
```
## expected
```text
repo-old:timestamp=2026-07-21T12:00:00Z
repo-new:timestamp=2026-07-21T13:05:00Z
repo-created:timestamp=2026-07-21T10:00:00Z
workspace-fallback:timestamp=none
order=repo-new>repo-old>repo-created>workspace-fallback
```
# TransformResourceCacheCoalescesInvalidatesAndRespectsOwnership
## scenario
```json
{
  "operation": "transform-resource-cache"
}
```
## cache script
```json
{
  "first": { "workspace": "workspace-a", "transform": "transform-a", "name": "Transform", "lastEventSequence": 5 },
  "invalidation": { "resources": ["status"], "sequence": 6 },
  "staleSequence": 5,
  "second": { "workspace": "workspace-b", "transform": "transform-b", "name": "Old", "lastEventSequence": 1 },
  "foreignSequence": 99
}
```
## expected
```text
coalesced=1:true
cachedRequests=1
invalidatedRequests=2
retainedSequence=6
foreignIgnored=true
currentTransform=transform-b:1
```
# ViewportHydrationIsDeduplicatedBoundedAndGenerationSafe
## scenario
```json
{
  "operation": "bounded-viewport-hydration"
}
```
## viewport script
```json
{
  "options": {
    "marginPixels": 400,
    "prefetchAheadViewports": 3,
    "maxPrefetchAheadViewports": 8,
    "prefetchBehindViewports": 1,
    "lookaheadMilliseconds": 500,
    "retentionViewports": 2,
    "maxMaterialized": 48,
    "concurrency": 2
  },
  "focus": ["a", "a", "b", "c"],
  "resolve": ["a", "b", "c"]
}
```
## expected
```text
initial=a,b
afterFirst=a,b,c
maximum=2
committed=a
evicted=b,c
```
# WeightedLruCacheEnforcesRecencyWeightAndPinning
## scenario
```json
{
  "operation": "weighted-lru-cache"
}
```
## cache inputs
```json
{
  "maxEntries": 2,
  "maxWeight": 10,
  "entries": [
    { "key": "a", "weight": 4, "pinned": true },
    { "key": "b", "weight": 4 },
    { "key": "c", "weight": 4 },
    { "key": "a", "unpin": true },
    { "key": "d", "weight": 7 },
    { "key": "e", "weight": 12, "pinned": true }
  ]
}
```
## expected
```text
bounded=1/7/0
pinned=1/12/1
released=0/0/0
evicted=b,c,a,d,e
```
