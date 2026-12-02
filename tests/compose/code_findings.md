# Code finding CSV importer normalizes findings
## scenario
```json
{
  "operation": "import",
  "importId": "finding-import",
  "fullDetails": true,
  "csv": "File,StartLine,EndLine,Code,Severity,Category,Message,Target\nsrc/alpha.cs,2,3,CA100,warning,api,\"Use \"\"NewCall\"\" instead\",alpha\nsrc/beta.cs,4,,CA100,error,api,Use NewCall instead,beta\n,5,5,CA000,info,ignored,Missing file path,"
}
```
## expected
```text
Count: 2
Row: 1
  Id: finding-2caf626eab24cdd8553b
  Fingerprint: 2caf626eab24cdd8553b
  Target: alpha
  Location: src/alpha.cs:2-3
  Code: CA100
  Severity: warning
  Category: api
  Message: Use "NewCall" instead
Row: 2
  Id: finding-315825b2d458b5637483
  Fingerprint: 315825b2d458b5637483
  Target: beta
  Location: src/beta.cs:4-4
  Code: CA100
  Severity: error
  Category: api
  Message: Use NewCall instead
```
# Code finding CSV importer supports column overrides and optional columns
## scenario
```json
{
  "operation": "import",
  "importId": "finding-overrides",
  "columns": {
    "file": "Path",
    "startLine": "LineNumber",
    "message": "Notes"
  },
  "csv": "Path,LineNumber,Notes\nsrc/gamma.cs,7,Only custom file and line columns are required"
}
```
## expected
```text
Location: src/gamma.cs:7-7
Code: (null)
Message: Only custom file and line columns are required
```
# Code source window resolver reports location states
## scenario
```json
{
  "operation": "source-windows",
  "files": {
    "src/alpha.cs": "public class Alpha {\n    void M() {\n        OldCall(value);\n    }\n}"
  },
  "windows": [
    {
      "label": "resolved",
      "range": { "filePath": "src/alpha.cs", "startLine": 3, "endLine": 3 }
    },
    {
      "label": "missing",
      "range": { "filePath": "src/missing.cs", "startLine": 1 }
    },
    {
      "label": "invalid",
      "range": { "filePath": "src/alpha.cs" }
    },
    {
      "label": "stale",
      "range": { "filePath": "src/alpha.cs", "startLine": 99 }
    }
  ]
}
```
## expected
```text
# resolved
Status: resolved
Diagnostic: (none)
Requested: src/alpha.cs:3-3
Window: 2-4
Text:     void M() { |         OldCall(value); |     }
# missing
Status: missing
Diagnostic: missing-file
Requested: src/missing.cs:1-
Window: (null)-(null)
Text: (null)
# invalid
Status: invalid
Diagnostic: invalid-location
Requested: src/alpha.cs:-
Window: (null)-(null)
Text: (null)
# stale
Status: missing
Diagnostic: line-out-of-range
Requested: src/alpha.cs:99-
Window: (null)-(null)
Text: (null)
```
