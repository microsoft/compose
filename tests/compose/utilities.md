# Shared files
## utility fixture
```json
{
  "readTextFile": "read-text.txt",
  "invalidUtf8File": "invalid-utf8.txt",
  "missingFile": "missing.txt",
  "writeTextFile": "write-text.txt",
  "nestedDirectory": "nested",
  "detectEncodingFile": "detect-encoding.txt",
  "windowsShell": "cmd.exe",
  "unixShell": "/bin/bash",
  "windowsCommandFormat": "/C {command}",
  "unixCommandFormat": "-c \"{command}\""
}
```
# Command not available
## scenario
```json
{
  "operation": "command-available",
  "command": "dotnet_foo"
}
```
## expected
```text
IsAvailable: False
```
# Detect UTF-8 encoding with BOM
## scenario
```json
{
  "operation": "detect-encoding",
  "encoding": "utf8",
  "withBom": true,
  "observeBom": true,
  "text": "Hello, World! 🌍"
}
```
## expected
```text
IsRightType: True
IsBOMPresent: True
```
# Detect UTF-8 encoding without BOM
## scenario
```json
{
  "operation": "detect-encoding",
  "encoding": "utf8",
  "observeBom": true,
  "text": "Hello, World! 🌍 Тест العالم"
}
```
## expected
```text
IsRightType: True
IsBOMPresent: False
```
# Detect Windows-1252 encoding
## scenario
```json
{
  "operation": "detect-encoding",
  "bytes": [ 72, 101, 108, 108, 111, 32, 233, 232, 224 ]
}
```
## expected
```text
windows-1252
```
# Dotnet command available
## scenario
```json
{
  "operation": "command-available",
  "command": "dotnet"
}
```
## expected
```text
IsAvailable: True
```
# Get file extension
## scenario
```json
{
  "operation": "file-extension",
  "path": "C:\\temp\\test.txt"
}
```
## expected
```text
.txt
```
# Get file extension throws on null or white space
## scenario
```json
{
  "operation": "file-extension-errors",
  "inputs": [
    { "label": "FileExtensionNull" },
    { "label": "FileExtensionEmpty", "value": "" },
    { "label": "FileExtensionWhiteSpace", "value": "   " }
  ]
}
```
## expected
```text
FileExtensionNull:
  ExceptionType: ArgumentNullException
FileExtensionEmpty:
  ExceptionType: ArgumentException
FileExtensionWhiteSpace:
  ExceptionType: ArgumentException
```
# Get file name
## scenario
```json
{
  "operation": "file-name",
  "includeExtension": true,
  "inputs": [
    { "label": "CrossPlatform", "combine": true, "pathSegments": [ "C:", "temp", "test.txt" ] },
    { "label": "WindowsStyle", "value": "C:\\temp\\test.txt" },
    { "label": "UnixStyle", "value": "C:/temp/test.txt" }
  ]
}
```
## expected
```text
CrossPlatform: test.txt
WindowsStyle: test.txt
UnixStyle: test.txt
```
# Get file name throws on null or white space
## scenario
```json
{
  "operation": "file-name-errors",
  "inputs": [
    { "label": "NullFilePath" },
    { "label": "EmptyFilePath", "value": "" },
    { "label": "WhiteSpaceFilePath", "value": "   " }
  ]
}
```
## expected
```text
NullFilePath:
  ExceptionType: ArgumentNullException
EmptyFilePath:
  ExceptionType: ArgumentException
WhiteSpaceFilePath:
  ExceptionType: ArgumentException
```
# Get file name without extension
## scenario
```json
{
  "operation": "file-name",
  "includeExtension": false,
  "inputs": [
    { "label": "CrossPlatform", "combine": true, "pathSegments": [ "C:", "temp", "test.txt" ] },
    { "label": "WindowsStyle", "value": "C:\\temp\\test.txt" },
    { "label": "UnixStyle", "value": "C:/temp/test.txt" }
  ]
}
```
## expected
```text
CrossPlatform: test
WindowsStyle: test
UnixStyle: test
```
# Get language name for C++ file
## scenario
```json
{
  "operation": "language-name",
  "path": "test.cpp"
}
```
## expected
```text
cpp
```
# Get language name for Kotlin file
## scenario
```json
{
  "operation": "language-name",
  "path": "test.kt"
}
```
## expected
```text
kotlin
```
# Is data binary
## scenario
```json
{
  "operation": "binary-detection",
  "inputs": [
    { "label": "Null" },
    { "label": "Text", "text": "text" },
    { "label": "Binary", "bytes": [ 1, 0, 2 ] }
  ]
}
```
## expected
```text
Null: False
Text: False
Binary: True
```
# Materialize collocated scenario files
## scenario
```json
{
  "operation": "scenario-files",
  "path": "nested/sample.txt"
}
```
## file nested/sample.txt
```text
first line
second line
```
## expected
```text
RootIsPrivate: True
Exists: True
Content: first line
second line
```
# Mirrored paths preserve nested layouts and volume roots
## scenario
```json
{ "operation": "mirror-paths" }
```
## mirror paths
```json
[
  { "label": "InRepo", "inputPath": "$ROOT$code/Compose/src/file.cs", "targetRoot": "$ROOT$output", "mirrorRoot": "$ROOT$code/Compose", "keepLeaf": false },
  { "label": "InRepoLeaf", "inputPath": "$ROOT$code/Compose/src/file.cs", "targetRoot": "$ROOT$output", "mirrorRoot": "$ROOT$code/Compose/", "keepLeaf": true },
  { "label": "NestedSibling", "inputPath": "$ROOT$code/sdk/header.h", "targetRoot": "$ROOT$output", "mirrorRoot": "$ROOT$code/Compose", "keepLeaf": false },
  { "label": "NestedSiblingLeaf", "inputPath": "$ROOT$code/sdk/header.h", "targetRoot": "$ROOT$output", "mirrorRoot": "$ROOT$code/Compose", "keepLeaf": true },
  { "label": "VolumeAncestor", "inputPath": "$ROOT$SDK/header.h", "targetRoot": "$ROOT$output", "mirrorRoot": "$ROOT$code/Compose", "keepLeaf": false },
  { "label": "VolumeAncestorLeaf", "inputPath": "$ROOT$SDK/header.h", "targetRoot": "$ROOT$output", "mirrorRoot": "$ROOT$code/Compose", "keepLeaf": true },
  { "label": "VolumeMirrorLeaf", "inputPath": "$ROOT$SDK/header.h", "targetRoot": "$ROOT$output", "mirrorRoot": "$ROOT$", "keepLeaf": true },
  { "label": "DotDotPrefix", "inputPath": "$ROOT$code/Compose/..cache/file.cs", "targetRoot": "$ROOT$output", "mirrorRoot": "$ROOT$code/Compose", "keepLeaf": true },
  { "label": "TraversalNormalized", "inputPath": "$ROOT$code/Compose/../../SDK/header.h", "targetRoot": "$ROOT$output", "mirrorRoot": "$ROOT$code/Compose", "keepLeaf": true },
  { "label": "ReservedLocal", "inputPath": "$ROOT$code/Compose/__external__/drive-D/SDK/header.h", "targetRoot": "$ROOT$output", "mirrorRoot": "$ROOT$code/Compose", "keepLeaf": false },
  { "label": "ReservedRepoLeaf", "inputPath": "$ROOT$code/__external__/drive-D/SDK/header.h", "targetRoot": "$ROOT$output", "mirrorRoot": "$ROOT$code/__external__", "keepLeaf": true },
  { "label": "ReservedNested", "inputPath": "$ROOT$code/Compose/__external__/local/__external__/drive-D/SDK/header.h", "targetRoot": "$ROOT$output", "mirrorRoot": "$ROOT$code/Compose", "keepLeaf": false },
  { "label": "NonReservedNested", "inputPath": "$ROOT$code/Compose/__external__/drive-D/SDK/header.h", "targetRoot": "$ROOT$output", "mirrorRoot": "$ROOT$code/Compose", "keepLeaf": true }
]
```
## expected
```text
InRepo: src/file.cs; contained=True
InRepoLeaf: Compose/src/file.cs; contained=True
NestedSibling: sdk/header.h; contained=True
NestedSiblingLeaf: code/sdk/header.h; contained=True
VolumeAncestor: SDK/header.h; contained=True
VolumeAncestorLeaf: SDK/header.h; contained=True
VolumeMirrorLeaf: SDK/header.h; contained=True
DotDotPrefix: Compose/..cache/file.cs; contained=True
TraversalNormalized: SDK/header.h; contained=True
ReservedLocal: __external__/local/__external__/drive-D/SDK/header.h; contained=True
ReservedRepoLeaf: __external__/local/__external__/drive-D/SDK/header.h; contained=True
ReservedNested: __external__/local/__external__/local/__external__/drive-D/SDK/header.h; contained=True
NonReservedNested: Compose/__external__/drive-D/SDK/header.h; contained=True
Repeatable=True
```
# Mirrored Windows SDK paths handle drive roots and map other volumes
## scenario
```json
{
  "operation": "mirror-paths",
  "skip": {
    "platforms": [ "linux", "macos" ],
    "reason": "Requires Windows System.IO drive and UNC path semantics; not emulated on Unix."
  }
}
```
## mirror paths
```json
[
  { "label": "WindowsSDK", "inputPath": "C:\\Program Files (x86)\\Windows Kits\\10\\Include\\10.0.26100.0\\shared\\rpcdce.h", "targetRoot": "C:\\output", "mirrorRoot": "C:\\code\\Compose\\x\\workspace", "keepLeaf": false },
  { "label": "WindowsSDKLeaf", "inputPath": "C:\\Program Files (x86)\\Windows Kits\\10\\Include\\10.0.26100.0\\shared\\rpcdce.h", "targetRoot": "C:\\output", "mirrorRoot": "C:\\code\\Compose\\x\\workspace", "keepLeaf": true },
  { "label": "DriveRootLeaf", "inputPath": "C:\\SDK\\header.h", "targetRoot": "C:\\output", "mirrorRoot": "C:\\", "keepLeaf": true },
  { "label": "DifferentDrive", "inputPath": "D:\\SDK\\header.h", "targetRoot": "C:\\output", "mirrorRoot": "C:\\code\\Compose", "keepLeaf": true },
  { "label": "DifferentDriveNoLeaf", "inputPath": "D:\\SDK\\header.h", "targetRoot": "C:\\output", "mirrorRoot": "C:\\code\\Compose", "keepLeaf": false },
  { "label": "ThirdDrive", "inputPath": "E:\\SDK\\header.h", "targetRoot": "C:\\output", "mirrorRoot": "C:\\code\\Compose", "keepLeaf": true },
  { "label": "DriveCase", "inputPath": "d:\\SDK\\header.h", "targetRoot": "C:\\output", "mirrorRoot": "C:\\code\\Compose", "keepLeaf": true },
  { "label": "DriveTraversal", "inputPath": "D:\\SDK\\..\\include\\header.h", "targetRoot": "C:\\output", "mirrorRoot": "C:\\code\\Compose", "keepLeaf": true },
  { "label": "LocalExternalNamespace", "inputPath": "C:\\__external__\\drive-D\\SDK\\header.h", "targetRoot": "C:\\output", "mirrorRoot": "C:\\code\\Compose", "keepLeaf": true },
  { "label": "CaseInsensitive", "inputPath": "c:\\CODE\\sdk\\header.h", "targetRoot": "C:\\output", "mirrorRoot": "C:\\code\\Compose", "keepLeaf": true },
  { "label": "UncShare", "inputPath": "\\\\server\\share\\SDK\\header.h", "targetRoot": "C:\\output", "mirrorRoot": "\\\\server\\share\\code\\Compose", "keepLeaf": false },
  { "label": "UncShareLeaf", "inputPath": "\\\\server\\share\\SDK\\header.h", "targetRoot": "C:\\output", "mirrorRoot": "\\\\server\\share\\code\\Compose", "keepLeaf": true },
  { "label": "UncRootLeaf", "inputPath": "\\\\server\\share\\SDK\\header.h", "targetRoot": "C:\\output", "mirrorRoot": "\\\\server\\share\\", "keepLeaf": true },
  { "label": "DifferentShare", "inputPath": "\\\\server\\other\\SDK\\header.h", "targetRoot": "C:\\output", "mirrorRoot": "\\\\server\\share\\code", "keepLeaf": true },
  { "label": "DifferentServer", "inputPath": "\\\\other\\share\\SDK\\header.h", "targetRoot": "C:\\output", "mirrorRoot": "\\\\server\\share\\code", "keepLeaf": false },
  { "label": "UncUnderDriveProject", "inputPath": "\\\\server\\share\\SDK\\header.h", "targetRoot": "C:\\output", "mirrorRoot": "C:\\code\\Compose", "keepLeaf": true },
  { "label": "UncCase", "inputPath": "\\\\SERVER\\SHARE\\SDK\\header.h", "targetRoot": "C:\\output", "mirrorRoot": "C:\\code\\Compose", "keepLeaf": false },
  { "label": "DriveUnderUncProject", "inputPath": "C:\\SDK\\header.h", "targetRoot": "C:\\output", "mirrorRoot": "\\\\server\\share\\code", "keepLeaf": true },
  { "label": "ExtendedDrive", "inputPath": "\\\\?\\D:\\SDK\\header.h", "targetRoot": "C:\\output", "mirrorRoot": "C:\\code\\Compose", "keepLeaf": true },
  { "label": "VolumeGuid", "inputPath": "\\\\?\\Volume{11111111-2222-3333-4444-555555555555}\\SDK\\header.h", "targetRoot": "C:\\output", "mirrorRoot": "C:\\code\\Compose", "keepLeaf": true }
]
```
## expected
```text
WindowsSDK: Program Files (x86)/Windows Kits/10/Include/10.0.26100.0/shared/rpcdce.h; contained=True
WindowsSDKLeaf: Program Files (x86)/Windows Kits/10/Include/10.0.26100.0/shared/rpcdce.h; contained=True
DriveRootLeaf: SDK/header.h; contained=True
DifferentDrive: __external__/drive-D/SDK/header.h; contained=True
DifferentDriveNoLeaf: __external__/drive-D/SDK/header.h; contained=True
ThirdDrive: __external__/drive-E/SDK/header.h; contained=True
DriveCase: __external__/drive-D/SDK/header.h; contained=True
DriveTraversal: __external__/drive-D/include/header.h; contained=True
LocalExternalNamespace: __external__/local/__external__/drive-D/SDK/header.h; contained=True
CaseInsensitive: CODE/sdk/header.h; contained=True
UncShare: SDK/header.h; contained=True
UncShareLeaf: SDK/header.h; contained=True
UncRootLeaf: SDK/header.h; contained=True
DifferentShare: __external__/unc/server/other/SDK/header.h; contained=True
DifferentServer: __external__/unc/other/share/SDK/header.h; contained=True
UncUnderDriveProject: __external__/unc/server/share/SDK/header.h; contained=True
UncCase: __external__/unc/server/share/SDK/header.h; contained=True
DriveUnderUncProject: __external__/drive-C/SDK/header.h; contained=True
ExtendedDrive: __external__/volume-80e01b38de6ae5ff38304bc0a0bd524c772d163ee01f5a595eb850d4b65241ef/SDK/header.h; contained=True
VolumeGuid: __external__/volume-8b5d4c8a189604f82b0c4f9df09eb83115a7a83cf8d57b3738d21c95cf25004c/SDK/header.h; contained=True
Repeatable=True
```
# Parse code blocks from Markdown text
## scenario
```json
{
  "operation": "markdown-code-blocks",
  "contains": [
    "Console.WriteLine(\"Hello\");",
    "echo Hello",
    "print('hi')"
  ]
}
```
## markdown
````markdown
Some introduction.
```csharp
Console.WriteLine("Hello");
```
Some more text.
```bash
echo Hello
```
And another block:
```python
print('hi')
```
More text after code blocks.
````
## expected
```text
Count: 3
Block0Contains: True
Block1Contains: True
Block2Contains: True
```
# Process and Git command utilities
## scenario
```json
{
  "operation": "process-git-primitives",
  "commands": [
    "git status --short",
    "git branch --contains HEAD main",
    "git config --get user.name",
    "git tag --list v*",
    "git commit -am update",
    "git remote add fork https://example.test/repo",
    "git frobnicate"
  ]
}
```
## process inputs
```json
{
  "unixCommand": "/usr/bin/git",
  "windowsCommand": "C:\\Program Files\\Git\\bin\\git.exe",
  "groupedCommand": "(git",
  "environmentAssignment": "GIT_OPTIONAL_LOCKS=0",
  "nonEnvironmentAssignment": "git",
  "shortOption": "-lc",
  "longOption": "--login",
  "option": "c",
  "tokenizeCommand": "git commit -m \"hello world\" 'single value' plain",
  "segmentedCommand": "git status && echo \"a|b\"; git log | head\ncmd /c \"echo x & echo y\"",
  "pipelineCommand": "git status && dotnet build | tail"
}
```
## expected
```text
UnixCommand=git
WindowsCommand=git.exe
GroupedCommand=git
EnvironmentAssignment=True/False
UnixShortOption=True/False
Tokens=git|commit|-m|hello world|single value|plain
Segments=git status || echo "a|b" || git log || head || cmd /c "echo x & echo y"
PipelineOnly=git status && dotnet build || tail
git status --short: Subcommand=True:status,ReadOnly=True
git branch --contains HEAD main: Subcommand=True:branch,ReadOnly=True
git config --get user.name: Subcommand=True:config,ReadOnly=True
git tag --list v*: Subcommand=True:tag,ReadOnly=True
git commit -am update: Subcommand=True:commit,ReadOnly=False
git remote add fork https://example.test/repo: Subcommand=True:remote,ReadOnly=False
git frobnicate: Subcommand=True:frobnicate,ReadOnly=False
```
# Process output capture preserves line endings and whitespace

Both platform commands emit CRLF. JSON-escaped output makes spaces and line endings visible to the scenario comparison.

## scenario
```json
{
  "operation": "run-output-verbatim"
}
```
## capture process
```json
{
  "windowsShell": "cmd.exe",
  "windowsArguments": [ "/d", "/c", "echo final line   " ],
  "unixShell": "/bin/bash",
  "unixArguments": [ "-lc", "printf 'final line   \\r\\n'" ],
  "timeoutMs": 10000
}
```
## expected
```text
VerbatimOutput: "final line   \r\n"
DefaultOutput: "final line"
```
# Read file asynchronously
## scenario
```json
{
  "operation": "read-text",
  "encoding": "utf8",
  "async": true,
  "text": "Hello, ??"
}
```
## expected
```text
Hello, ??
```
# Read file with ISO-8859-1
## scenario
```json
{
  "operation": "read-text",
  "encoding": "iso-8859-1",
  "text": "Café Noël"
}
```
## expected
```text
Café Noël
```
# Read file with UTF-16
## scenario
```json
{
  "operation": "read-text",
  "encoding": "utf16",
  "text": "Hello, 🌟"
}
```
## expected
```text
Hello, 🌟
```
# Read file with UTF-8 signature
## scenario
```json
{
  "operation": "read-text",
  "encoding": "utf8-bom",
  "withBom": true,
  "text": "Hello, 世界"
}
```
## expected
```text
Hello, 世界
```
# Read file with unknown encoding
## scenario
```json
{
  "operation": "read-invalid-utf8",
  "bytes": [ 192, 175 ]
}
```
## expected
```text
ExceptionType: IOException
```
# Read file with Windows-1252
## scenario
```json
{
  "operation": "read-text",
  "encoding": "windows-1252",
  "text": "Copyright © 2025"
}
```
## expected
```text
Copyright © 2025
```
# Read missing file
## scenario
```json
{
  "operation": "read-missing"
}
```
## expected
```text
ExceptionType: FileNotFoundException
```
# Read missing file asynchronously
## scenario
```json
{
  "operation": "read-missing",
  "async": true
}
```
## expected
```text
ExceptionType: FileNotFoundException
```
# Read source file
## scenario
```json
{
  "operation": "read-source",
  "sourcePath": "src/csharp/test1.cs"
}
```
## file src/csharp/test1.cs
```csharp
using System;

namespace ComposeTest
{
    enum Rank
    {
        Value
    };

    // A class to represent a person.
    class Person
    {
        // A property to store the name of the person.
        public string Name { get; set; }

        // A property to store the age of the person.
        public int Age { get; set; }

        // A property to store the gender of the person.
        public string Gender { get; set; }

        // A constructor to initialize the person with name, age, and gender.
        public Person(string name, int age, string gender)
        {
            Name = name;
            Age = age;
            Gender = gender;
        }

        // A method to greet the person.
        public void Greet()
        {
            Console.WriteLine("Hello, my name is {0}. I am {1} years old and I am {2}.", Name, Age, Gender);
        }

        // A method to celebrate the person's birthday.
        public void CelebrateBirthday()
        {
            Age++;
            Console.WriteLine("Happy birthday, {0}! You are now {1} years old.", Name, Age);
        }

        // A method to compare the age of the person with another person.
        public void CompareAge(Person other)
        {
            if (Age > other.Age)
            {
                Console.WriteLine("{0} is older than {1}.", Name, other.Name);
            }
            else if (Age < other.Age)
            {
                Console.WriteLine("{0} is younger than {1}.", Name, other.Name);
            }
            else
            {
                Console.WriteLine("{0} and {1} are the same age.", Name, other.Name);
            }
        }
    }

    // A class to test the Person class.
    class Program
    {
        // The main method.
        static void Main(string[] args)
        {
            // Create a person object with name Alice, age 25, and gender female.
            Person alice = new Person("Alice", 25, "female");

            // Create a person object with name Bob, age 30, and gender male.
            Person bob = new Person("Bob", 30, "male");

            // Let's think about things to do.

            // Greet both persons.
            alice.Greet();
            bob.Greet();
            // Bob was greeted.

            // Celebrate Alice's birthday.
            alice.CelebrateBirthday();

            // Compare the age of Alice and Bob.
            alice.CompareAge(bob);

            // Exit the program.
            Console.WriteLine("Press any key to exit.");
            Console.ReadKey();
        }
    }
}
```
## expected
```text
IsEmpty: False
```
# Reject unsafe scenario file paths
## scenario
```json
{
  "operation": "scenario-files-unsafe"
}
```
## file ../escape.txt
```text
unsafe
```
## expected
```text
ExceptionType: InvalidDataException
```
# Run command timeout allows null logger
## scenario
```json
{
  "operation": "run-timeout"
}
```
## timeout process
```json
{
  "windowsShell": "cmd.exe",
  "windowsArguments": [ "/c", "ping -n 2 127.0.0.1 > nul" ],
  "unixShell": "/bin/bash",
  "unixArguments": [ "-lc", "sleep 1" ],
  "timeoutMs": 10,
  "errorText": "logger"
}
```
## expected
```text
ExceptionType: TimeoutException
MessageContainsLogger: false
```
# Run dotnet command
## scenario
```json
{
  "operation": "run-dotnet",
  "command": "dotnet",
  "arguments": [ "--version" ],
  "timeoutMs": 10000
}
```
## expected
```text
ExitCode: 0
HasOutput: True
HasErrorOutput: False
VersionFormat: True
```
# Run dotnet command on shell
## scenario
```json
{
  "operation": "run-dotnet",
  "command": "dotnet",
  "arguments": [ "--version" ],
  "timeoutMs": 10000,
  "shell": true
}
```
## expected
```text
ExitCode: 0
HasOutput: True
HasErrorOutput: False
VersionFormat: True
```
# Run quoted command on shell argument list
## scenario
```json
{
  "operation": "run-quoted-shell"
}
```
## shell process
```json
{
  "windowsShell": "cmd.exe",
  "windowsArguments": [ "/c", "echo 'Newtonsoft.Json'" ],
  "unixShell": "/bin/bash",
  "unixArguments": [ "-lc", "printf '%s\\n' 'Newtonsoft.Json'" ],
  "timeoutMs": 10000,
  "expectedText": "Newtonsoft.Json",
  "errorText": "unexpected EOF"
}
```
## expected
```text
ExitCode: 0
ContainsQuotedText: True
HasShellQuoteError: False
```
# Scenario content enforcement prunes stale authored data
## scenario
```json
{
  "operation": "scenario-content-enforcement"
}
```
## expected
```text
Unknown: Scenario `Unknown` contains unused scenario properties: `stale`.
UnknownReport: Scenario `Unknown` cannot consume unknown scenario property `missing`.
DuplicateReport: Scenario `Unknown` cannot consume duplicate scenario property `mappedName`.
Local: Scenario `Local` contains unused named inputs: `## stale local`.
SharedAllRetained: True
SharedPromotedToConsumer: True
SharedNotPromotedToNonconsumer: True
SharedStaleRemoved: True
LocalKeepRetained: True
LocalStaleRemoved: True
PropertyStaleRemoved: True
CaseInsensitiveMappedPropertyRetained: True
PartialSharedRemovedFromExecutedNonconsumer: True
PartialSharedPreservedForUnexecutedCase: True
PartialLocalStaleRemoved: True
PartialPropertyStaleRemoved: True
PartialUnexecutedLocalPreserved: True
PartialUnexecutedPropertyPreserved: True
ConcurrentUpdatesRetained: True
ConcurrentDocumentValid: True
ConcurrentAtomicTempCleaned: True
```
# Write file
## scenario
```json
{
  "operation": "write-text",
  "text": "Test content with Unicode: ?? ??"
}
```
## expected
```text
Test content with Unicode: ?? ??
```
# Write file asynchronously
## scenario
```json
{
  "operation": "write-text",
  "async": true,
  "text": "Test async content with Unicode: ?? ??"
}
```
## expected
```text
Test async content with Unicode: ?? ??
```
# Write file creates directory
## scenario
```json
{
  "operation": "write-text",
  "createDirectory": true,
  "observePaths": true,
  "text": "Test content"
}
```
## expected
```text
DirExists: True
FileExists: True
Content: Test content
```
