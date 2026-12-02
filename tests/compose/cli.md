# CLI exposes transform and review commands and installs only settings
## scenario
```json
{
  "operation": "command-surface"
}
```
## commands
```json
["dashboard", "install", "review", "targets", "transform"]
```
## cli invocations
```json
{
  "help": ["--help"],
  "version": ["--version"],
  "debugHelp": ["transform", "--debug", "--help"],
  "install": ["install", "--install", "<workspace>"]
}
```
## existing settings
```json
{
  "parallel_degree": 3
}
```
## branding
```json
{
  "banner": "Compose - Transform and review your code",
  "prefix": "Microsoft Compose"
}
```
## expected
```text
Help=Exit:0
Version=Exit:0,Assembly:Compose.dll
HelpBrand=Correct:True,Prefixed:False
dashboard=Listed:True
install=Listed:True
review=Listed:True
targets=Listed:True
transform=Listed:True
DebugHelp=Exit:0
Install=Exit:0,Files:.compose.settings.json,Defaults:0
Reinstall=Exit:0,Preserved:True
```

# NuGet package versions follow the release and honor overrides
## scenario
```json
{
  "operation": "package-version"
}
```
## msbuild invocations
```json
{
  "evaluate": ["src/nuget/Compose.Cli.Pack.csproj", "-nologo", "-getProperty:Version,PackageVersion"],
  "pack": ["src/nuget/Compose.Cli.Pack.csproj", "-nologo", "-target:_IntermediatePack", "-getProperty:Version,PackageVersion"],
  "reference": ["src/nuget/Compose.Cli.Pack.csproj", "-nologo", "-target:_GetProjectVersion", "-getProperty:Version,PackageVersion"],
  "override": ["src/nuget/Compose.Cli.Pack.csproj", "-nologo", "-target:_IntermediatePack", "-getProperty:Version,PackageVersion", "<package-version-override>"],
  "versionOverride": ["src/nuget/Compose.Cli.Pack.csproj", "-nologo", "-target:_IntermediatePack", "-getProperty:Version,PackageVersion", "<version-override>"],
  "defaultPackageOverride": ["src/nuget/Compose.Cli.Pack.csproj", "-nologo", "-target:_IntermediatePack", "-getProperty:Version,PackageVersion", "<default-package-version-override>"],
  "defaultVersionOverride": ["src/nuget/Compose.Cli.Pack.csproj", "-nologo", "-target:_IntermediatePack", "-getProperty:Version,PackageVersion", "<default-version-override>"]
}
```
## expected
```text
pack=Version:True,Package:True
reference=Version:True,Package:True
override=Version:True,Package:True
versionOverride=Version:True,Package:True
defaultPackageOverride=Version:True,Package:True
defaultVersionOverride=Version:True,Package:True
```

# Transform review CLI preserves scoped review contracts
## scenario
```json
{
  "operation": "transform-review",
  "fixtureSeed": "service-contract-unblocked",
  "includeBlockedProject": false,
  "targetSelector": "name:alpha-api",
  "parallelDegree": 1,
  "workerId": "cli-review-setup",
  "targetId": "alpha-api",
  "dataRootSetting": "dataRoot"
}
```
## queue completion
```json
{
  "submissionId": "cli-review-setup",
  "summary": "Prepared CLI review state."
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
  "startedAt": "2026-08-06T12:00:00Z",
  "completedAt": "2026-08-06T12:00:01Z",
  "durationMs": 1000,
  "output": "Focused CLI validation failed.",
  "captureSource": "test"
}
```
## cli invocations
```json
{
  "help": [ "review", "--help" ],
  "root": [
    "review", "<transform>",
    "--workspace", "<workspace>",
    "--json"
  ],
  "filteredFinding": [
    "transform", "review", "<transform>",
    "--workspace", "<workspace>",
    "--scope", "<validation-scope>",
    "--target", "<target>",
    "--page", "1",
    "--limit", "10",
    "--json"
  ],
  "expandedFinding": [
    "transform", "review", "<transform>",
    "--workspace", "<workspace>",
    "--scope", "<validation-scope>",
    "--expand-to", "details",
    "--limit", "1",
    "--json"
  ],
  "targetRequest": [
    "review", "<transform>",
    "--workspace", "<workspace>",
    "--scope", "<validation-target-scope>",
    "--request-changes", "Target-specific feedback.",
    "--json"
  ],
  "clearTarget": [
    "transform", "review", "<transform>",
    "--workspace", "<workspace>",
    "--scope", "<validation-target-scope>",
    "--clear",
    "--json"
  ],
  "invalidApproval": [
    "transform", "review", "<transform>",
    "--scope", "<validation-scope>",
    "--approve",
    "--json"
  ]
}
```
## cli assertions
```json
{
  "helpScope": "--scope <REVIEW_SCOPE_KEY>",
  "helpTarget": "--target <TARGET_ID>",
  "helpPage": "--page <N>",
  "helpLimit": "--limit <N>",
  "helpExpand": "--expand-to <LEVEL>",
  "helpCluster": "--cluster",
  "helpChange": "--change <",
  "helpLocation": "--location",
  "helpValidation": "--validation",
  "operationProperty": "operation",
  "codeProperty": "review",
  "findingsProperty": "findings",
  "targetIdJson": "\"targetId\"",
  "outputPathJson": "\"outputPath\"",
  "itemsProperty": "items",
  "kindProperty": "kind",
  "scopeKindProperty": "scopeKind",
  "targetIdProperty": "targetId",
  "pageIndexProperty": "pageIndex",
  "pageSizeProperty": "pageSize",
  "decisionsProperty": "decisions",
  "scopeKeyProperty": "scopeKey",
  "feedbackProperty": "feedback",
  "errorProperty": "error",
  "errorCodeProperty": "code"
}
```
## expected
```text
Help=Exit:0,Scope:True,Target:True,Page:True,Limit:True,Expand:True,Cluster:False,Change:False,Location:False,Validation:False
Root=Exit:0,Operation:review.page,Code:Object,Findings:Object,TargetDetail:False,OutputBody:False,OutputPath:False
FilteredFinding=Exit:0,Items:1,Kind:validation-target,Scope:validation-target,Target:alpha-api,Page:1,Size:10
ExpandedFinding=Exit:0,Level:details,Collections:1,Children:1,Nodes:1
TargetFeedback=Exit:0,Decisions:1,Feedback:Target-specific feedback.,ScopeMatch:True
ClearTarget=Exit:0,Value:Null
InvalidApproval=2:invalid_review_approval
```
