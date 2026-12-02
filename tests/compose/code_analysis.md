# AST range queries preserve containment and file identity
## scenario
```json
{
  "operation": "syntax-ranges",
  "rangeQuery": {
    "source": "ranges.cs",
    "path": "ranges.cs",
    "selectedLine": 5,
    "selectedText": "OldCall",
    "disjointLine": 6,
    "disjointText": "NewCall",
    "whitespaceColumn": 1
  }
}
```
## source ranges.cs
```csharp
class Sample
{
    void Apply()
    {
        var first = OldCall();
        var second = NewCall();
    }
}
```
## expected
```text
Language=csharp
LineNodes=local_declaration_statement@5:9..5:31
SelectedNodes=identifier@5:21..5:28
ContainingRows=block@4:5..7:6
ContainingRange=identifier@5:21..5:28
SelectedLeafOverlap=True
WhitespaceLeafOverlap=False
LineSelectionOverlapsSelected=True
SelectedOverlapsDisjoint=False
SelectedOverlapsClone=False
```
# Exact AST shape ranges preserve Unicode coordinates
## scenario
```json
{
  "operation": "exact-shape-set",
  "subjects": [
    {
      "id": "call",
      "source": "unicode.cs",
      "path": "unicode.cs",
      "startLine": 5,
      "startColumn": 28,
      "endLine": 5,
      "endColumn": 35
    }
  ]
}
```
## source unicode.cs
```csharp
class Sample
{
    void Apply()
    {
        var label = "é😀"; OldCall(value);
    }
}
```
## expected
```text
Text=OldCall
Offsets=65..72
SyntaxRange=5:31..5:38
RoundTripOffsets=65..72
InvalidColumnAccepted=False
LineLeaves=Identifier:label@50..55;Literal:é😀@59..62;Identifier:OldCall@65..72;Identifier:value@73..78
Nodes=identifier@5:31..5:38
syntactic: 92d39ee77adb identifier
concrete: d846b2626f42 identifier["OldCall"]
```
# Parse Compose source syntax across bundled languages
## scenario
```json
{
  "operation": "parse-file-asts",
  "unavailableLanguage": {
    "name": "Unavailable",
    "identifier": "unavailable",
    "extensions": [ ".unavailable" ],
    "aliases": [ "Unavailable" ],
    "assembly": "Compose.Parser.Unavailable.dll",
    "file": "sample.unavailable",
    "content": "content"
  }
}
```
## source sample.json
```json
{
  "name": "sample",
  "enabled": true,
  "items": [1, 2]
}
```
## source sample.csproj
```xml
<Project>
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>
</Project>
```
## source sample.yaml
```yaml
name: sample
enabled: true
items:
  - one
  - two
```
## source sample.cs
```csharp
namespace Sample;

public sealed class Greeter
{
    public string Greet() => "hello";
}
```
## source sample.cpp
```cpp
int add(int left, int right)
{
    return left + right;
}
```
## source sample.ts
```typescript
export function add(left: number, right: number): number {
  return left + right;
}
```
## source sample.py
```python
def add(left: int, right: int) -> int:
    return left + right
```
## source sample.rs
```rust
fn add(left: i32, right: i32) -> i32 {
    left + right
}
```
## source sample.java
```java
class Greeter {
    String greet() {
        return "hello";
    }
}
```
## source sample.go
```go
package sample

func Add(left int, right int) int {
    return left + right
}
```
## source sample.tsx
```tsx
export function Greeting() {
  return <div>Hello</div>;
}
```
## source sample.unknown
```text
unrecognized formats use the text parser
```
## expected
```text
sample.json: language=json root=document category=File range=(1,1)..(5,2)
sample.csproj: language=xml root=document category=File range=(1,1)..(5,11)
sample.yaml: language=yaml root=stream category=File range=(1,1)..(5,8)
sample.cs: language=csharp root=compilation_unit category=File range=(1,1)..(6,2)
sample.cpp: language=cpp root=translation_unit category=File range=(1,1)..(4,2)
sample.ts: language=typescript root=program category=File range=(1,1)..(3,2)
sample.py: language=python root=module category=File range=(1,1)..(2,24)
sample.rs: language=rust root=source_file category=File range=(1,1)..(3,2)
sample.java: language=java root=program category=File range=(1,1)..(5,2)
sample.go: language=go root=source_file category=File range=(1,1)..(5,2)
sample.tsx: language=tsx root=program category=File range=(1,1)..(3,2)
sample.unknown: language=text root=text_file category=File range=(1,1)..(1,41) fallback=UnrecognizedLanguage
sample.unavailable: language=text fallback=ParserUnavailable
```
# Shape providers compare across evidence subjects
## scenario
```json
{
  "operation": "shape-sets",
  "subjects": [
    {
      "id": "diff",
      "source": "diff.yaml",
      "path": "pipeline.yaml",
      "startLine": 4,
      "endLine": 4
    },
    {
      "id": "issue",
      "source": "issue.yaml",
      "path": "pipeline.yaml",
      "startLine": 4,
      "endLine": 4
    },
    {
      "id": "pattern",
      "source": "pattern.yaml",
      "path": "pattern.yaml",
      "startLine": 1,
      "endLine": 1
    }
  ]
}
```
## source diff.yaml
```yaml
steps:
  - task: PowerShell@2
    inputs:
      SourceFolder: bin/net10.0
```
## source issue.yaml
```yaml
steps:
  - task: PowerShell@2
    inputs:
      SourceFolder: bin/net10.0
```
## source pattern.yaml
```yaml
SourceFolder: bin/net10.0
```
## expected
```text
# diff (yaml)
syntactic: a072aa7f56b7 block_node(block_mapping(block_mapping_pair(key=flow_node(plain_scalar(string_scalar)),:,value=flow_node(plain_scalar(string_scalar)))))
concrete: d92048ddd34f block_node(block_mapping(block_mapping_pair(key=flow_node(plain_scalar(string_scalar["SourceFolder"])),:[":"],value=flow_node(plain_scalar(string_scalar["bin/net10.0"])))))
# issue (yaml)
syntactic: a072aa7f56b7 block_node(block_mapping(block_mapping_pair(key=flow_node(plain_scalar(string_scalar)),:,value=flow_node(plain_scalar(string_scalar)))))
concrete: d92048ddd34f block_node(block_mapping(block_mapping_pair(key=flow_node(plain_scalar(string_scalar["SourceFolder"])),:[":"],value=flow_node(plain_scalar(string_scalar["bin/net10.0"])))))
# pattern (yaml)
syntactic: a072aa7f56b7 block_node(block_mapping(block_mapping_pair(key=flow_node(plain_scalar(string_scalar)),:,value=flow_node(plain_scalar(string_scalar)))))
concrete: d92048ddd34f block_node(block_mapping(block_mapping_pair(key=flow_node(plain_scalar(string_scalar["SourceFolder"])),:[":"],value=flow_node(plain_scalar(string_scalar["bin/net10.0"])))))
# Matches
syntactic: available=3/3 equal=True
concrete: available=3/3 equal=True
```
# Shape providers cover source languages
## scenario
```json
{
  "operation": "shape-sets",
  "subjects": [
    {
      "id": "json",
      "source": "sample.json",
      "startLine": 2,
      "endLine": 2
    },
    {
      "id": "yaml",
      "source": "sample.yaml",
      "startLine": 1,
      "endLine": 1
    },
    {
      "id": "csharp",
      "source": "sample.cs",
      "startLine": 3,
      "endLine": 3
    },
    {
      "id": "text",
      "source": "sample.unknown",
      "startLine": 2,
      "endLine": 2
    }
  ]
}
```
## source sample.json
```json
{
  "target": "net10.0"
}
```
## source sample.yaml
```yaml
SourceFolder: bin/net10.0
```
## source sample.cs
```csharp
class Sample {
    void Configure() {
        target = "net10.0";
    }
}
```
## source sample.unknown
```text
header
target=net10.0
```
## expected
```text
# json (json)
syntactic: f13e235797a4 pair(key=string(quote,string_content,quote),:,value=string(quote,string_content,quote))
concrete: 65b6dc848b43 pair(key=string(quote["\""],string_content["target"],quote["\""]),:[":"],value=string(quote["\""],string_content["net10.0"],quote["\""]))
# yaml (yaml)
syntactic: a072aa7f56b7 block_node(block_mapping(block_mapping_pair(key=flow_node(plain_scalar(string_scalar)),:,value=flow_node(plain_scalar(string_scalar)))))
concrete: d92048ddd34f block_node(block_mapping(block_mapping_pair(key=flow_node(plain_scalar(string_scalar["SourceFolder"])),:[":"],value=flow_node(plain_scalar(string_scalar["bin/net10.0"])))))
# csharp (csharp)
syntactic: a390678d2113 expression_statement(assignment_expression(left=identifier,operator==,right=string_literal(quote,string_literal_content,quote)),;)
concrete: c70616fb436f expression_statement(assignment_expression(left=identifier["target"],operator==["="],right=string_literal(quote["\""],string_literal_content["net10.0"],quote["\""])),;[";"])
# text (text)
syntactic: a0ff5ecaa3b2 text_line
concrete: a05c9d6b7702 text_line["target=net10.0"]
# Matches
syntactic: available=4/4 equal=False
concrete: available=4/4 equal=False
```
