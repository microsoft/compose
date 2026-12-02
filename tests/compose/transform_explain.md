# Transform explain pattern glob decision
## scenario
```json
{
  "operation": "pattern-glob-decision"
}
```
## explain input
```json
{
  "goal": "Move settings into appsettings.json without hardcoding them in C#.",
  "targetId": "target"
}
```
## file target/src/Program.cs
```csharp
public class Program { }
```
## forbidden patterns
```json
[
  {
    "id": "no-hardcoded-config-in-code",
    "patternRole": "forbidden-pattern",
    "title": "No hardcoded config in C#",
    "description": "Configuration values may be added to appsettings.json but not hardcoded in C# source.",
    "globs": ["src/**/*.cs"],
    "forbid": {
      "kind": "exact",
      "pattern": "\"USD\""
    }
  }
]
```
## file evidence
```json
{
  "captureId": "appsettings-diff",
  "source": "workspace-diff",
  "status": "captured",
  "changes": [
    {
      "ordinal": 0,
      "path": "src/appsettings.json",
      "changeType": "Created"
    }
  ]
}
```
## diff appsettings
```diff
@@ -0,0 +1,5 @@
+{
+  "InvoiceCurrency": "USD",
+  "EnvironmentName": "sandbox"
+}
```
## explain pass
```json
{
  "observedAt": "2026-05-01T09:00:00Z",
  "hadChanges": true,
  "passSummary": "Captured the authored appsettings diff."
}
```
## explain request
```json
{
  "patternSelector": "no-hardcoded-config-in-code",
  "filePath": "src/appsettings.json"
}
```
## expected
```text
Ok=True, Operation=explain, Targets=1, Diagnostics=
# target
Pattern=no-hardcoded-config-in-code:forbidden-pattern
  Globs=src/**/*.cs
File=src/appsettings.json, UnderTarget=True, Applies=False, Reason=excluded-by-pattern-scope
  Considered=src/appsettings.json;target/src/appsettings.json
  MatchedGlobs=
FileCapture=appsettings-diff:workspace-diff:captured
Form=forbid:forbidden:exact
PatternInstances=0
```
