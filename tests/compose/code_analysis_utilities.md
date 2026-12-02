# Shared files
## utility fixture
```json
{
  "files": {
    "file1.txt": "Root file content",
    "SubFolder/file2.txt": "Subfolder file content",
    "exclude1.txt": "Root exclude file content",
    "SubFolder/exclude2.txt": "Subfolder exclude file content"
  },
  "defaultRoot": "<workspace>"
}
```
# Combined wildcard patterns
## scenario
```json
{
  "operation": "find-files",
  "files": {
    "FolderA/fileA.txt": "Content A",
    "FolderA/FolderB/fileB.txt": "Content B",
    "FolderA/FolderB/FolderC/fileC.txt": "Content C",
    "fileOutside.txt": "Outside content"
  },
  "includes": [ "FolderA/**/*.txt" ],
  "observations": [
    { "label": "ContainsFileA", "path": "<workspace>/FolderA/fileA.txt" },
    { "label": "ContainsFileB", "path": "<workspace>/FolderA/FolderB/fileB.txt" },
    { "label": "ContainsFileC", "path": "<workspace>/FolderA/FolderB/FolderC/fileC.txt" },
    { "label": "ContainsFileOutside", "path": "<workspace>/fileOutside.txt" }
  ]
}
```
## expected
```text
ResultsCount: 3
ContainsFileA: True
ContainsFileB: True
ContainsFileC: True
ContainsFileOutside: False
```
# Find file with different roots
## scenario
```json
{
  "operation": "find-files",
  "root": "D:/TempDir",
  "includes": [ "<workspace>/file*.txt" ],
  "observeEmpty": true
}
```
## expected
```text
ResultsCount: 0
ResultsEmpty: True
```
# Find file with different separators
## scenario
```json
{
  "operation": "find-files",
  "includes": [ "<workspace>/SubFolder/file*.txt" ],
  "observations": [
    { "label": "ContainsBaselineSubFile", "path": "<workspace>/SubFolder/file2.txt" }
  ]
}
```
## expected
```text
ResultsCount: 1
ContainsBaselineSubFile: True
```
# Find files absolute
## scenario
```json
{
  "operation": "existing-files",
  "includes": [
    "<workspace>/file1.txt",
    "<workspace>/SubFolder/file2.txt"
  ],
  "observations": [
    { "label": "ContainsBaselineRootFile", "path": "<workspace>/file1.txt" },
    { "label": "ContainsBaselineSubFile", "path": "<workspace>/SubFolder/file2.txt" }
  ]
}
```
## expected
```text
MatchedFilesCount: 2
ContainsBaselineRootFile: True
ContainsBaselineSubFile: True
```
# Find files complex glob
## scenario
```json
{
  "operation": "find-files",
  "files": {
    "ignore.cs": "Root .cs file",
    "SystemFolder/foo.cs": "SystemFolder foo.cs",
    "SystemFolder/bar.cs": "Excluded bar.cs",
    "SystemFolder/SubFolder/nested.cs": "Excluded nested.cs",
    "SystemFolder/SubFolder/nested.txt": "Nested txt",
    "OtherFolder/other.cs": "OtherFolder other.cs"
  },
  "includes": [ "**/*.cs", "file1.txt" ],
  "excludes": [ "SystemFolder/bar.cs", "**/nested.cs" ],
  "observations": [
    { "label": "ContainsRootCs", "path": "<workspace>/ignore.cs" },
    { "label": "ContainsSystemFile1", "path": "<workspace>/SystemFolder/foo.cs" },
    { "label": "ContainsOtherFile", "path": "<workspace>/OtherFolder/other.cs" },
    { "label": "ContainsBaselineRootFile", "path": "<workspace>/file1.txt" },
    { "label": "ContainsSystemFile2", "path": "<workspace>/SystemFolder/bar.cs" },
    { "label": "ContainsNestedFile1", "path": "<workspace>/SystemFolder/SubFolder/nested.cs" },
    { "label": "ContainsNestedFile2", "path": "<workspace>/SystemFolder/SubFolder/nested.txt" }
  ]
}
```
## expected
```text
ResultsCount: 4
ContainsRootCs: True
ContainsSystemFile1: True
ContainsOtherFile: True
ContainsBaselineRootFile: True
ContainsSystemFile2: False
ContainsNestedFile1: False
ContainsNestedFile2: False
```
# Find files for relative globs
## scenario
```json
{
  "operation": "relative-globs",
  "files": {
    "Root1/a.txt": "Content A",
    "Root2/b.txt": "Content B",
    "Root2/c.cpp": "Content C"
  },
  "roots": [
    "<workspace>/Root1",
    "<workspace>/Root2"
  ],
  "includes": [ "*.txt", "nonexistent.txt" ],
  "observeMissingCount": true,
  "observations": [
    { "label": "ContainsFileA", "path": "<workspace>/Root1/a.txt" },
    { "label": "ContainsFileB", "path": "<workspace>/Root2/b.txt" },
    { "label": "ContainsFileC", "path": "<workspace>/Root2/c.cpp" }
  ],
  "missingObservations": [
    { "label": "HasExpectedNonExistentFile", "literal": "nonexistent.txt" }
  ]
}
```
## expected
```text
MatchedFilesCount: 2
ContainsFileA: True
ContainsFileB: True
ContainsFileC: False
NonExistentPathsCount: 1
HasExpectedNonExistentFile: True
```
# Find files from absolute globs
## scenario
```json
{
  "operation": "absolute-globs",
  "files": {
    "file1.cpp": "Content 1",
    "Root2/file2.cpp": "Content 2",
    "Root2/file3.txt": "Content 3"
  },
  "includes": [
    "<workspace>/**/*.cpp",
    "<workspace>/Root2/*.txt",
    "<workspace>/SubFolder/file2.txt",
    "<workspace>/Root2/nonexistent.txt"
  ],
  "observeMissingCount": true,
  "observations": [
    { "label": "ContainsFile1", "path": "<workspace>/file1.cpp" },
    { "label": "ContainsFile2", "path": "<workspace>/Root2/file2.cpp" },
    { "label": "ContainsFile3", "path": "<workspace>/Root2/file3.txt" },
    { "label": "ContainsBaselineSubFile", "path": "<workspace>/SubFolder/file2.txt" }
  ],
  "missingObservations": [
    { "label": "HasExpectedNonExistentFile", "path": "<workspace>/Root2/nonexistent.txt" }
  ]
}
```
## expected
```text
MatchedFilesCount: 4
ContainsFile1: True
ContainsFile2: True
ContainsFile3: True
ContainsBaselineSubFile: True
NonExistentPathsCount: 1
HasExpectedNonExistentFile: True
```
# Find files in root
## scenario
```json
{
  "operation": "find-files",
  "includes": [ "*.txt" ],
  "observations": [
    { "label": "ContainsBaselineRootFile", "path": "<workspace>/file1.txt" },
    { "label": "ContainsBaselineRootExcludeFile", "path": "<workspace>/exclude1.txt" },
    { "label": "ContainsBaselineSubFile", "path": "<workspace>/SubFolder/file2.txt" }
  ]
}
```
## expected
```text
ResultsCount: 2
ContainsBaselineRootFile: True
ContainsBaselineRootExcludeFile: True
ContainsBaselineSubFile: False
```
# Find files in root with exclude pattern
## scenario
```json
{
  "operation": "find-files",
  "includes": [ "*.txt" ],
  "excludes": [ "exclude1.txt" ],
  "observations": [
    { "label": "ContainsBaselineRootFile", "path": "<workspace>/file1.txt" },
    { "label": "ContainsBaselineRootExcludeFile", "path": "<workspace>/exclude1.txt" }
  ]
}
```
## expected
```text
ResultsCount: 1
ContainsBaselineRootFile: True
ContainsBaselineRootExcludeFile: False
```
# Find files in subdirectory
## scenario
```json
{
  "operation": "find-files",
  "includes": [ "**/*.txt" ],
  "observations": [
    { "label": "ContainsBaselineRootFile", "path": "<workspace>/file1.txt" },
    { "label": "ContainsBaselineSubFile", "path": "<workspace>/SubFolder/file2.txt" },
    { "label": "ContainsBaselineRootExcludeFile", "path": "<workspace>/exclude1.txt" },
    { "label": "ContainsBaselineSubExcludeFile", "path": "<workspace>/SubFolder/exclude2.txt" }
  ]
}
```
## expected
```text
ResultsCount: 4
ContainsBaselineRootFile: True
ContainsBaselineSubFile: True
ContainsBaselineRootExcludeFile: True
ContainsBaselineSubExcludeFile: True
```
# Find files in subdirectory with exclude pattern
## scenario
```json
{
  "operation": "find-files",
  "includes": [ "**/*.txt" ],
  "excludes": [ "**/exclude2.txt", "exclude1.txt" ],
  "observations": [
    { "label": "ContainsBaselineRootFile", "path": "<workspace>/file1.txt" },
    { "label": "ContainsBaselineSubFile", "path": "<workspace>/SubFolder/file2.txt" },
    { "label": "ContainsBaselineRootExcludeFile", "path": "<workspace>/exclude1.txt" },
    { "label": "ContainsBaselineSubExcludeFile", "path": "<workspace>/SubFolder/exclude2.txt" }
  ]
}
```
## expected
```text
ResultsCount: 2
ContainsBaselineRootFile: True
ContainsBaselineSubFile: True
ContainsBaselineRootExcludeFile: False
ContainsBaselineSubExcludeFile: False
```
# Find files with full absolute patterns different root
## scenario
```json
{
  "operation": "find-files",
  "files": {
    "tempfile.txt": "Temp file content",
    "<external>/ExternalTest/externalTest.txt": "External content"
  },
  "includes": [
    "<workspace>/tempfile.txt",
    "<external>/ExternalTest/externalTest.txt"
  ],
  "observations": [
    { "label": "ContainsFullPathPattern", "path": "<workspace>/tempfile.txt" }
  ]
}
```
## expected
```text
ResultsCount: 1
ContainsFullPathPattern: True
```
# Find single file
## scenario
```json
{
  "operation": "find-files",
  "includes": [ "SubFolder/file2.txt" ],
  "observations": [
    { "label": "ContainsBaselineSubFile", "path": "<workspace>/SubFolder/file2.txt" }
  ]
}
```
## expected
```text
ResultsCount: 1
ContainsBaselineSubFile: True
```
# Path equivalent aliases
## scenario
```json
{
  "operation": "path-equivalence",
  "root": "workspace",
  "includes": [ "crates/trace-core/src/provider.rs" ],
  "observations": [
    { "label": "source", "path": "crates/trace-core/src/provider.rs" },
    { "label": "other", "path": "other/src/provider.rs" }
  ]
}
```
## expected
```text
SameWithRoot: True
BasenameCollision: False
```
