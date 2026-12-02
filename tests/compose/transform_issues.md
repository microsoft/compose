# Issue correlation in C plus plus retains distinct facts and shapes
## scenario
```json
{ "operation": "correlate-change" }
```
## analysis
```json
{ "path": "src/values.cpp", "changeType": "modified" }
```
## file src/values.cpp
```cpp
class Values final {
    void First() { Use("value"); }
    void Second() { Use("value"); }
};
```
## diff change
```diff
diff --git a/src/values.cpp b/src/values.cpp
--- a/src/values.cpp
+++ b/src/values.cpp
@@ -1,4 +1,4 @@
-class Values {
-    void First() { Use("##value"); }
-    void Second() { Use("##value"); }
+class Values final {
+    void First() { Use("value"); }
+    void Second() { Use("value"); }
 };
```
## issues
```json
[
  { "ordinal": 0, "issueCaptureId": "issues", "issueRowOrdinal": 0, "issueId": "cpp-first", "filePath": "src/values.cpp", "startLine": 2, "endLine": 2 },
  { "ordinal": 1, "issueCaptureId": "issues", "issueRowOrdinal": 1, "issueId": "cpp-second", "filePath": "src/values.cpp", "startLine": 3, "endLine": 3 }
]
```
## expected
```text
File=src/values.cpp
Language=cpp
Regions=1
Issues=2
Facts=4
PossiblePairs=2
CandidatePairs=2
Matches=2
Ambiguities=0
Issue=cpp-first;Range=2;Result=matched:1;EditKeys=SMjbw/XCejTO3qeGsCIjC+yvk9IhBL6KtCeJUGlhQjM=;FactIds=ddbdf11b8d8a645ff50f;Candidates=0;Shapes=Language:cpp;Items:syntactic:5eae15898cb9,concrete:ec1d70255cb2
Issue=cpp-second;Range=3;Result=matched:1;EditKeys=SMjbw/XCejTO3qeGsCIjC+yvk9IhBL6KtCeJUGlhQjM=;FactIds=7628d11046b090ffed45;Candidates=0;Shapes=Language:cpp;Items:syntactic:5eae15898cb9,concrete:0b2034dc61a4
```
# Issue correlation in C sharp retains distinct facts and shapes
## scenario
```json
{ "operation": "correlate-change" }
```
## analysis
```json
{ "path": "src/Values.cs", "changeType": "modified" }
```
## file src/Values.cs
```csharp
sealed class Values {
    void First() { Use("value"); }
    void Second() { Use("value"); }
}
```
## diff change
```diff
diff --git a/src/Values.cs b/src/Values.cs
--- a/src/Values.cs
+++ b/src/Values.cs
@@ -1,4 +1,4 @@
-class Values {
-    void First() { Use("##value"); }
-    void Second() { Use("##value"); }
+sealed class Values {
+    void First() { Use("value"); }
+    void Second() { Use("value"); }
 }
```
## issues
```json
[
  { "ordinal": 0, "issueCaptureId": "issues", "issueRowOrdinal": 0, "issueId": "csharp-first", "filePath": "src/Values.cs", "startLine": 2, "endLine": 2 },
  { "ordinal": 1, "issueCaptureId": "issues", "issueRowOrdinal": 1, "issueId": "csharp-second", "filePath": "src/Values.cs", "startLine": 3, "endLine": 3 }
]
```
## expected
```text
File=src/Values.cs
Language=csharp
Regions=1
Issues=2
Facts=4
PossiblePairs=2
CandidatePairs=2
Matches=2
Ambiguities=0
Issue=csharp-first;Range=2;Result=matched:1;EditKeys=RKf9nmCNw1WrvxDU3nCdg4TX+icmisr9PUQnhUsQ/5s=;FactIds=ae6760fa6bb53b3fb3bc;Candidates=0;Shapes=Language:csharp;Items:syntactic:7f4e0ef298cf,concrete:811134545a88
Issue=csharp-second;Range=3;Result=matched:1;EditKeys=RKf9nmCNw1WrvxDU3nCdg4TX+icmisr9PUQnhUsQ/5s=;FactIds=c92918c33446dae4aeb0;Candidates=0;Shapes=Language:csharp;Items:syntactic:7f4e0ef298cf,concrete:c33a77fd36bc
```
# Issue correlation in JSON retains distinct facts and shapes
## scenario
```json
{ "operation": "correlate-change" }
```
## analysis
```json
{ "path": "config/values.json", "changeType": "modified" }
```
## file config/values.json
```json
{"first":"value","second":"value"}
```
## diff change
```diff
diff --git a/config/values.json b/config/values.json
--- a/config/values.json
+++ b/config/values.json
@@ -1 +1 @@
-{"first":"##value","second":"##value"}
+{"first":"value","second":"value"}
```
## issues
```json
[
  { "ordinal": 0, "issueCaptureId": "issues", "issueRowOrdinal": 0, "issueId": "json-first", "filePath": "config/values.json", "startLine": 1, "startColumn": 11, "endLine": 1, "endColumn": 18 },
  { "ordinal": 1, "issueCaptureId": "issues", "issueRowOrdinal": 1, "issueId": "json-second", "filePath": "config/values.json", "startLine": 1, "startColumn": 30, "endLine": 1, "endColumn": 37 }
]
```
## expected
```text
File=config/values.json
Language=json
Regions=1
Issues=2
Facts=2
PossiblePairs=2
CandidatePairs=2
Matches=2
Ambiguities=0
Issue=json-first;Range=1;Result=matched:1;EditKeys=aaRf4cQt1AJNrBbFKcZdMpibTCIsKPRU0CNVca7ectk=;FactIds=2c2a80c708d98e3897da;Candidates=0;Shapes=Language:json;Items:syntactic:3cee3c2c84d4,concrete:f4d7e6af02d8
Issue=json-second;Range=1;Result=matched:1;EditKeys=aaRf4cQt1AJNrBbFKcZdMpibTCIsKPRU0CNVca7ectk=;FactIds=c1fe6e360e86a4fad6ae;Candidates=0;Shapes=Language:json;Items:syntactic:3cee3c2c84d4,concrete:f4d7e6af02d8
```
# Issue correlation in Python retains distinct facts and shapes
## scenario
```json
{ "operation": "correlate-change" }
```
## analysis
```json
{ "path": "src/values.py", "changeType": "modified" }
```
## file src/values.py
```python
class Values(Base):
    def first(self): use("value")
    def second(self): use("value")
```
## diff change
```diff
diff --git a/src/values.py b/src/values.py
--- a/src/values.py
+++ b/src/values.py
@@ -1,3 +1,3 @@
-class Values:
-    def first(self): use("##value")
-    def second(self): use("##value")
+class Values(Base):
+    def first(self): use("value")
+    def second(self): use("value")
```
## issues
```json
[
  { "ordinal": 0, "issueCaptureId": "issues", "issueRowOrdinal": 0, "issueId": "python-first", "filePath": "src/values.py", "startLine": 2, "endLine": 2 },
  { "ordinal": 1, "issueCaptureId": "issues", "issueRowOrdinal": 1, "issueId": "python-second", "filePath": "src/values.py", "startLine": 3, "endLine": 3 }
]
```
## expected
```text
File=src/values.py
Language=python
Regions=1
Issues=2
Facts=5
PossiblePairs=2
CandidatePairs=2
Matches=2
Ambiguities=0
Issue=python-first;Range=2;Result=matched:1;EditKeys=5cPcc2Cw89E2jJBmGp0pkFXO0prRpMD5AB+fNHs6G7w=;FactIds=8e6dddd53a5dcef1147e;Candidates=0;Shapes=Language:python;Items:syntactic:e1a6cbaa3d26,concrete:d032b48f94ce
Issue=python-second;Range=3;Result=matched:1;EditKeys=5cPcc2Cw89E2jJBmGp0pkFXO0prRpMD5AB+fNHs6G7w=;FactIds=934edcfb02b0c34819f7;Candidates=0;Shapes=Language:python;Items:syntactic:e1a6cbaa3d26,concrete:b1890c4cea34
```
# Issue correlation in Rust retains distinct facts and shapes
## scenario
```json
{ "operation": "correlate-change" }
```
## analysis
```json
{ "path": "src/values.rs", "changeType": "modified" }
```
## file src/values.rs
```rust
impl Values where Values: Sized {
    fn first(&self) { use_value("value"); }
    fn second(&self) { use_value("value"); }
}
```
## diff change
```diff
diff --git a/src/values.rs b/src/values.rs
--- a/src/values.rs
+++ b/src/values.rs
@@ -1,4 +1,4 @@
-impl Values {
-    fn first(&self) { use_value("##value"); }
-    fn second(&self) { use_value("##value"); }
+impl Values where Values: Sized {
+    fn first(&self) { use_value("value"); }
+    fn second(&self) { use_value("value"); }
 }
```
## issues
```json
[
  { "ordinal": 0, "issueCaptureId": "issues", "issueRowOrdinal": 0, "issueId": "rust-first", "filePath": "src/values.rs", "startLine": 2, "endLine": 2 },
  { "ordinal": 1, "issueCaptureId": "issues", "issueRowOrdinal": 1, "issueId": "rust-second", "filePath": "src/values.rs", "startLine": 3, "endLine": 3 }
]
```
## expected
```text
File=src/values.rs
Language=rust
Regions=1
Issues=2
Facts=10
PossiblePairs=2
CandidatePairs=2
Matches=2
Ambiguities=0
Issue=rust-first;Range=2;Result=matched:1;EditKeys=vPZ3/22QZqeMyJFUHg2KgSG90yoJV+RpNKSTqaJT+1Y=;FactIds=249a832458c4d4d5d063;Candidates=0;Shapes=Language:rust;Items:syntactic:6f4a1e6672cd,concrete:7d436a95b1c2
Issue=rust-second;Range=3;Result=matched:1;EditKeys=vPZ3/22QZqeMyJFUHg2KgSG90yoJV+RpNKSTqaJT+1Y=;FactIds=7d478173cf30d74da793;Candidates=0;Shapes=Language:rust;Items:syntactic:6f4a1e6672cd,concrete:3df712e07bca
```
# Issue correlation in TypeScript retains distinct facts and shapes
## scenario
```json
{ "operation": "correlate-change" }
```
## analysis
```json
{ "path": "src/values.ts", "changeType": "modified" }
```
## file src/values.ts
```typescript
export class Values {
    first() { useValue("value"); }
    second() { useValue("value"); }
}
```
## diff change
```diff
diff --git a/src/values.ts b/src/values.ts
--- a/src/values.ts
+++ b/src/values.ts
@@ -1,4 +1,4 @@
-class Values {
-    first() { useValue("##value"); }
-    second() { useValue("##value"); }
+export class Values {
+    first() { useValue("value"); }
+    second() { useValue("value"); }
 }
```
## issues
```json
[
  { "ordinal": 0, "issueCaptureId": "issues", "issueRowOrdinal": 0, "issueId": "typescript-first", "filePath": "src/values.ts", "startLine": 2, "endLine": 2 },
  { "ordinal": 1, "issueCaptureId": "issues", "issueRowOrdinal": 1, "issueId": "typescript-second", "filePath": "src/values.ts", "startLine": 3, "endLine": 3 }
]
```
## expected
```text
File=src/values.ts
Language=typescript
Regions=1
Issues=2
Facts=4
PossiblePairs=2
CandidatePairs=2
Matches=2
Ambiguities=0
Issue=typescript-first;Range=2;Result=matched:1;EditKeys=n5Y90n0lllxBJ1Aq44gBxW78XVSZ+TbKUDsrMx1rato=;FactIds=2bc29d7aac2f79e219bc;Candidates=0;Shapes=Language:typescript;Items:syntactic:d81f34d2de8b,concrete:ab73319a533f
Issue=typescript-second;Range=3;Result=matched:1;EditKeys=n5Y90n0lllxBJ1Aq44gBxW78XVSZ+TbKUDsrMx1rato=;FactIds=e6774988a6d7a48a9d2f;Candidates=0;Shapes=Language:typescript;Items:syntactic:d81f34d2de8b,concrete:7658abcb4e72
```
# Issue correlation in XML retains distinct facts and shapes
## scenario
```json
{ "operation": "correlate-change" }
```
## analysis
```json
{ "path": "config/values.xml", "changeType": "modified" }
```
## file config/values.xml
```xml
<root>
  <first>value</first>
  <second>value</second>
</root>
```
## diff change
```diff
diff --git a/config/values.xml b/config/values.xml
--- a/config/values.xml
+++ b/config/values.xml
@@ -1,4 +1,4 @@
 <root>
-  <first>##value</first>
-  <second>##value</second>
+  <first>value</first>
+  <second>value</second>
 </root>
```
## issues
```json
[
  { "ordinal": 0, "issueCaptureId": "issues", "issueRowOrdinal": 0, "issueId": "xml-first", "filePath": "config/values.xml", "startLine": 2, "endLine": 2 },
  { "ordinal": 1, "issueCaptureId": "issues", "issueRowOrdinal": 1, "issueId": "xml-second", "filePath": "config/values.xml", "startLine": 3, "endLine": 3 }
]
```
## expected
```text
File=config/values.xml
Language=xml
Regions=1
Issues=2
Facts=2
PossiblePairs=2
CandidatePairs=2
Matches=2
Ambiguities=0
Issue=xml-first;Range=2;Result=matched:1;EditKeys=yF+hlGlnX7vYIiQYQ7+gvLOOLTALO9+ATBPpXhuA/8s=;FactIds=84ee7211a910effd2721;Candidates=0;Shapes=Language:xml;Items:syntactic:ef16a7f3e829,concrete:f376a89ce735
Issue=xml-second;Range=3;Result=matched:1;EditKeys=yF+hlGlnX7vYIiQYQ7+gvLOOLTALO9+ATBPpXhuA/8s=;FactIds=650a8f3d69667f716b03;Candidates=0;Shapes=Language:xml;Items:syntactic:ef16a7f3e829,concrete:9d34ed783da1
```
# Issue correlation in YAML retains distinct facts and shapes
## scenario
```json
{ "operation": "correlate-change" }
```
## analysis
```json
{ "path": "config/values.yaml", "changeType": "modified" }
```
## file config/values.yaml
```yaml
first: "value"
second: "value"
```
## diff change
```diff
diff --git a/config/values.yaml b/config/values.yaml
--- a/config/values.yaml
+++ b/config/values.yaml
@@ -1,2 +1,2 @@
-first: "##value"
-second: "##value"
+first: "value"
+second: "value"
```
## issues
```json
[
  { "ordinal": 0, "issueCaptureId": "issues", "issueRowOrdinal": 0, "issueId": "yaml-first", "filePath": "config/values.yaml", "startLine": 1, "endLine": 1 },
  { "ordinal": 1, "issueCaptureId": "issues", "issueRowOrdinal": 1, "issueId": "yaml-second", "filePath": "config/values.yaml", "startLine": 2, "endLine": 2 }
]
```
## expected
```text
File=config/values.yaml
Language=yaml
Regions=1
Issues=2
Facts=2
PossiblePairs=2
CandidatePairs=2
Matches=2
Ambiguities=0
Issue=yaml-first;Range=1;Result=matched:1;EditKeys=IZbncyRWveQkk/EvOHS5cpfTNJ2/2Dtxvui0EXLDsNI=;FactIds=944dc75ca189f903225d;Candidates=0;Shapes=Language:yaml;Items:syntactic:20e53543723c,concrete:8d01881790ed
Issue=yaml-second;Range=2;Result=matched:1;EditKeys=IZbncyRWveQkk/EvOHS5cpfTNJ2/2Dtxvui0EXLDsNI=;FactIds=7eca540b0bdb8c47de4e;Candidates=0;Shapes=Language:yaml;Items:syntactic:20e53543723c,concrete:a75b7415f729
```
# Transform issue evidence carries forward across revisions
## scenario
```json
{
  "operation": "carry-forward"
}
```
## issue capture
```json
{
  "captureId": "issues_carry_forward",
  "issueImportId": "os2020-invalid-token-paste",
  "importer": "test",
  "source": "test",
  "status": "captured",
  "issues": [
    { "rowOrdinal": 1, "issueId": "issue-1", "fingerprint": "fingerprint-1", "filePath": "file1.cs", "startLine": 1, "endLine": 1, "code": "-Winvalid-token-paste", "severity": "warning", "category": "compiler", "message": "Invalid token paste 1", "inScope": true },
    { "rowOrdinal": 2, "issueId": "issue-2", "fingerprint": "fingerprint-2", "filePath": "file2.cs", "startLine": 1, "endLine": 1, "code": "-Winvalid-token-paste", "severity": "warning", "category": "compiler", "message": "Invalid token paste 2", "inScope": true },
    { "rowOrdinal": 3, "issueId": "issue-3", "fingerprint": "fingerprint-3", "filePath": "file3.cs", "startLine": 1, "endLine": 1, "code": "-Winvalid-token-paste", "severity": "warning", "category": "compiler", "message": "Invalid token paste 3", "inScope": true }
  ]
}
```
## previous diffs
```json
[
  { "filePath": "file1.cs", "changeType": "Modified", "rawPatch": "@@ -1 +1 @@\n-v1-before\n+v1-after", "diffDigest": "sha256:file1.cs:v1", "fileSha256": "sha256:file:file1.cs:v1", "hunksJson": "[{\"oldStart\":1,\"oldCount\":1,\"newStart\":1,\"newCount\":1,\"addedLineCount\":1,\"deletedLineCount\":1}]", "addedLineCount": 1, "deletedLineCount": 1 },
  { "filePath": "file2.cs", "changeType": "Modified", "rawPatch": "@@ -1 +1 @@\n-v1-before\n+v1-after", "diffDigest": "sha256:file2.cs:v1", "fileSha256": "sha256:file:file2.cs:v1", "hunksJson": "[{\"oldStart\":1,\"oldCount\":1,\"newStart\":1,\"newCount\":1,\"addedLineCount\":1,\"deletedLineCount\":1}]", "addedLineCount": 1, "deletedLineCount": 1 }
]
```
## same diffs
```json
[
  { "filePath": "file1.cs", "changeType": "Modified", "rawPatch": "@@ -1 +1 @@\n-v1-before\n+v1-after", "diffDigest": "sha256:file1.cs:v1", "fileSha256": "sha256:file:file1.cs:v1", "hunksJson": "[{\"oldStart\":1,\"oldCount\":1,\"newStart\":1,\"newCount\":1,\"addedLineCount\":1,\"deletedLineCount\":1}]", "addedLineCount": 1, "deletedLineCount": 1 },
  { "filePath": "file2.cs", "changeType": "Modified", "rawPatch": "@@ -1 +1 @@\n-v1-before\n+v1-after", "diffDigest": "sha256:file2.cs:v1", "fileSha256": "sha256:file:file2.cs:v1", "hunksJson": "[{\"oldStart\":1,\"oldCount\":1,\"newStart\":1,\"newCount\":1,\"addedLineCount\":1,\"deletedLineCount\":1}]", "addedLineCount": 1, "deletedLineCount": 1 }
]
```
## changed diffs
```json
[
  { "filePath": "file1.cs", "changeType": "Modified", "rawPatch": "@@ -1 +1 @@\n-v2-before\n+v2-after", "diffDigest": "sha256:file1.cs:v2", "fileSha256": "sha256:file:file1.cs:v2", "hunksJson": "[{\"oldStart\":1,\"oldCount\":1,\"newStart\":1,\"newCount\":1,\"addedLineCount\":1,\"deletedLineCount\":1}]", "addedLineCount": 1, "deletedLineCount": 1 },
  { "filePath": "file2.cs", "changeType": "Modified", "rawPatch": "@@ -1 +1 @@\n-v1-before\n+v1-after", "diffDigest": "sha256:file2.cs:v1", "fileSha256": "sha256:file:file2.cs:v1", "hunksJson": "[{\"oldStart\":1,\"oldCount\":1,\"newStart\":1,\"newCount\":1,\"addedLineCount\":1,\"deletedLineCount\":1}]", "addedLineCount": 1, "deletedLineCount": 1 }
]
```
## whitespace diffs
```json
[
  { "filePath": "file1.cs", "changeType": "Modified", "rawPatch": "@@ -15 +15 @@\n-    value\n+        value", "diffDigest": "sha256:file1.cs:whitespace", "fileSha256": "sha256:file:file1.cs:whitespace", "hunksJson": "[{\"oldStart\":15,\"oldCount\":1,\"newStart\":15,\"newCount\":1,\"addedLineCount\":1,\"deletedLineCount\":1}]", "addedLineCount": 1, "deletedLineCount": 1 },
  { "filePath": "file2.cs", "changeType": "Modified", "rawPatch": "@@ -1 +1 @@\n-v1-before\n+v1-after", "diffDigest": "sha256:file2.cs:v1", "fileSha256": "sha256:file:file2.cs:v1", "hunksJson": "[{\"oldStart\":1,\"oldCount\":1,\"newStart\":1,\"newCount\":1,\"addedLineCount\":1,\"deletedLineCount\":1}]", "addedLineCount": 1, "deletedLineCount": 1 }
]
```
## removed diffs
```json
[
  { "filePath": "file1.cs", "changeType": "Modified", "rawPatch": "@@ -1 +1 @@\n-v1-before\n+v1-after", "diffDigest": "sha256:file1.cs:v1", "fileSha256": "sha256:file:file1.cs:v1", "hunksJson": "[{\"oldStart\":1,\"oldCount\":1,\"newStart\":1,\"newCount\":1,\"addedLineCount\":1,\"deletedLineCount\":1}]", "addedLineCount": 1, "deletedLineCount": 1 }
]
```
## degraded diffs
```json
[
  { "filePath": "degraded.cs", "changeType": "Modified" }
]
```
## carry forward
```json
{
  "initial": {
    "contractRevision": 1,
    "fileEvidenceCaptureId": "fec_first",
    "executionRevision": 1
  },
  "reviewCaptureId": "sec_reviewed",
  "reviews": [
    {
      "issueRowOrdinal": 1,
      "status": "resolved",
      "certainty": "verified",
      "reason": "semantic-review-resolved",
      "groundingLocations": [
        { "filePath": "file2.cs", "startLine": 1, "endLine": 1 }
      ]
    },
    {
      "issueRowOrdinal": 2,
      "status": "unresolved",
      "certainty": "verified",
      "reason": "semantic-review-unresolved",
      "groundingLocations": []
    },
    {
      "issueRowOrdinal": 3,
      "status": "unverified",
      "certainty": "unverified",
      "reason": "semantic-review-unknown",
      "groundingLocations": []
    }
  ],
  "noDelta": {
    "contractRevision": 1,
    "fileEvidenceCaptureId": "fec_no_delta",
    "executionRevision": 2
  },
  "changedFile": {
    "contractRevision": 1,
    "fileEvidenceCaptureId": "fec_changed_file1",
    "executionRevision": 3
  },
  "whitespaceChanged": {
    "contractRevision": 1,
    "fileEvidenceCaptureId": "fec_whitespace_changed",
    "executionRevision": 6
  },
  "removedFile": {
    "contractRevision": 1,
    "fileEvidenceCaptureId": "fec_removed_file2",
    "executionRevision": 4
  },
  "contractChanged": {
    "contractRevision": 2,
    "fileEvidenceCaptureId": "fec_contract_changed",
    "executionRevision": 5
  }
}
```
## working issue scope
```json
{
  "authority": "Issue",
  "issues": {
    "imports": [
      {
        "id": "diagnostics",
        "importer": "csv",
        "path": "diagnostics.csv",
        "columns": { "file": "File", "startLine": "Line" }
      }
    ]
  }
}
```
## working issue capture
```json
{
  "captureId": "issues_working_refresh",
  "issueImportId": "diagnostics",
  "importer": "test",
  "source": "test",
  "status": "captured",
  "issues": [
    { "rowOrdinal": 1, "issueId": "working-refresh-issue", "fingerprint": "fingerprint-1", "filePath": "file1.cs", "startLine": 1, "endLine": 1, "code": "-Winvalid-token-paste", "severity": "warning", "category": "compiler", "message": "Invalid token paste 1", "inScope": true }
  ]
}
```
## working first diff
```json
{ "filePath": "file1.cs", "changeType": "Modified", "rawPatch": "@@ -1 +1 @@\n-v1-before\n+v1-after", "diffDigest": "sha256:file1.cs:v1", "fileSha256": "sha256:file:file1.cs:v1", "hunksJson": "[{\"oldStart\":1,\"oldCount\":1,\"newStart\":1,\"newCount\":1,\"addedLineCount\":1,\"deletedLineCount\":1}]", "addedLineCount": 1, "deletedLineCount": 1 }
```
## working first pass
```json
{
  "observedAt": "2026-08-20T12:00:00Z",
  "passSummary": "Recorded initial issue evidence."
}
```
## working final diff
```json
{ "filePath": "file1.cs", "changeType": "Modified", "rawPatch": "@@ -1 +1 @@\n-v2-before\n+v2-after", "diffDigest": "sha256:file1.cs:v2", "fileSha256": "sha256:file:file1.cs:v2", "hunksJson": "[{\"oldStart\":1,\"oldCount\":1,\"newStart\":1,\"newCount\":1,\"addedLineCount\":1,\"deletedLineCount\":1}]", "addedLineCount": 1, "deletedLineCount": 1 }
```
## working final pass
```json
{
  "observedAt": "2026-08-20T12:01:00Z",
  "passSummary": "Recorded final issue evidence after working refresh."
}
```
## working refresh
```json
{
  "firstCaptureId": "fec_working_refresh_1",
  "firstPass": 1,
  "unknownCaptureId": "sec_working_refresh_unknown",
  "unknownReason": "semantic-review-unknown",
  "finalCaptureId": "fec_working_refresh_2",
  "finalPass": 2
}
```
## expected
```text
Deltas: Initial=2, Same=0, ChangedFile1=1, Whitespace=1, RemovedFile2=1, Degraded=1
# Reviewed
Capture=sec_reviewed
Revision=1
Rows=3
Resolved=1
Unresolved=1
Unverified=1
CertUnverified=1
Attributes=none
  Row1: Status=resolved, Certainty=verified, Reason=semantic-review-resolved, Review=semantic
  Row2: Status=unresolved, Certainty=verified, Reason=semantic-review-unresolved, Review=semantic
  Row3: Status=unverified, Certainty=unverified, Reason=semantic-review-unknown, Review=semantic
# NoDelta
Capture=sec_<generated>
Revision=2
Rows=3
Resolved=1
Unresolved=1
Unverified=1
CertUnverified=1
Attributes=previousRevision=1, carried=3, reset=0
  Row1: Status=resolved, Certainty=verified, Reason=carried-forward:semantic-review-resolved, Review=semantic
  Row2: Status=unresolved, Certainty=verified, Reason=carried-forward:semantic-review-unresolved, Review=semantic
  Row3: Status=unverified, Certainty=unverified, Reason=carried-forward:semantic-review-unknown, Review=semantic
# ChangedFile1
Capture=sec_<generated>
Revision=3
Rows=3
Resolved=0
Unresolved=1
Unverified=2
CertUnverified=2
Attributes=previousRevision=1, carried=1, reset=2
  Row1: Status=unverified, Certainty=unverified, Reason=pending-review, Review=deterministic
  Row2: Status=unresolved, Certainty=verified, Reason=carried-forward:semantic-review-unresolved, Review=semantic
  Row3: Status=unverified, Certainty=unverified, Reason=pending-review, Review=deterministic
# WhitespaceChanged
Capture=sec_<generated>
Revision=6
Rows=3
Resolved=0
Unresolved=1
Unverified=2
CertUnverified=2
Attributes=previousRevision=1, carried=1, reset=2
  Row1: Status=unverified, Certainty=unverified, Reason=pending-review, Review=deterministic
  Row2: Status=unresolved, Certainty=verified, Reason=carried-forward:semantic-review-unresolved, Review=semantic
  Row3: Status=unverified, Certainty=unverified, Reason=pending-review, Review=deterministic
# RemovedFile2
Capture=sec_<generated>
Revision=4
Rows=3
Resolved=0
Unresolved=0
Unverified=3
CertUnverified=3
Attributes=previousRevision=1, carried=0, reset=3
  Row1: Status=unverified, Certainty=unverified, Reason=pending-review, Review=deterministic
  Row2: Status=unverified, Certainty=unverified, Reason=pending-review, Review=deterministic
  Row3: Status=unverified, Certainty=unverified, Reason=pending-review, Review=deterministic
# ContractChanged
Capture=sec_<generated>
Revision=5
Rows=3
Resolved=0
Unresolved=0
Unverified=3
CertUnverified=3
Attributes=previousRevision=1, carried=0, reset=3
  Row1: Status=unverified, Certainty=unverified, Reason=pending-review, Review=deterministic
  Row2: Status=unverified, Certainty=unverified, Reason=pending-review, Review=deterministic
  Row3: Status=unverified, Certainty=unverified, Reason=pending-review, Review=deterministic
# WorkingRefresh
Capture=sec_<generated>
Revision=2
Rows=1
Resolved=0
Unresolved=0
Unverified=1
CertUnverified=1
Attributes=previousRevision=1, carried=0, reset=1
  Row1: Status=unverified, Certainty=unverified, Reason=pending-review, Review=deterministic
```
# Transform issue evidence presentation
## scenario
```json
{
  "operation": "presentation"
}
```
## issue spans
```json
[
  {},
  { "startLine": 7, "endLine": 7 },
  { "startLine": 7, "endLine": 9 }
]
```
## expected
```text
Ranks=0,1,2,3
Missing=?
Single=7
Range=7-9
```
# Transform issue import service adapts generic findings
## scenario
```json
{
  "operation": "import",
  "importId": "issue-import"
}
```
## file issues.csv
```csv
File,Line,Code,Severity,Category,Message,Target
src/alpha.cs,2,CA100,warning,api,Use new API,alpha
```
## expected
```text
IssueId: issue-14dc3075a284497ce812
Fingerprint: 14dc3075a284497ce812
Target: alpha
Location: src/alpha.cs:2-2
Code: CA100
Severity: warning
Category: api
Message: Use new API
```
