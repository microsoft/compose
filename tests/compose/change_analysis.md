# Change fact authority admits syntactic facts
## scenario
```json
{
  "operation": "change-fact-authority",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "var value = oldValue;", "filePath": "sample.cs" },
    { "sourceId": "after", "text": "var value = newValue;", "filePath": "sample.cs" }
  ]
}
```
## expected
```text
Methods=syntactic
DecisionEligible=True
GroupingSignature=present
```
# Change fact authority rejects diff facts
## scenario
```json
{
  "operation": "change-fact-authority",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "old", "filePath": "sample.unknown" },
    { "sourceId": "after", "text": "new", "filePath": "sample.unknown" }
  ]
}
```
## expected
```text
Methods=diff
DecisionEligible=False
GroupingSignature=none
```
# Change fact authority rejects whitespace facts
## scenario
```json
{
  "operation": "change-fact-authority",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "let value=1;", "filePath": "sample.rs" },
    { "sourceId": "after", "text": "let value = 1;", "filePath": "sample.rs" }
  ]
}
```
## expected
```text
Methods=lexical,lexical
DecisionEligible=False
GroupingSignature=none
```
# Change fact identities ignore presentation-only facts
## scenario
```json
{
  "operation": "change-fact-identity-stability",
  "beforeId": "before",
  "afterId": "after",
  "variantBeforeId": "variant-before",
  "variantAfterId": "variant-after",
  "inputs": [
    { "sourceId": "before", "text": "var value=oldValue;", "filePath": "sample.cs" },
    { "sourceId": "after", "text": "var value=newValue;", "filePath": "sample.cs" },
    { "sourceId": "variant-before", "text": "var value=oldValue;", "filePath": "sample.cs" },
    { "sourceId": "variant-after", "text": "var value=newValue ;", "filePath": "sample.cs" }
  ]
}
```
## expected
```text
BaseDecisionFacts=1
VariantDecisionFacts=1
PresentationFacts=1
DecisionFactIdsStable=True
GroupingSignatureStable=True
```
# Change facts atomize repeated compound operators
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "#define STRINGIZE(x) ## #x ##", "filePath": "sample.c" },
    { "sourceId": "after", "text": "#define STRINGIZE(x) #x", "filePath": "sample.c" }
  ]
}
```
## expected
```text
Count=4
0:delete:operator:lexical old=`##` new=none anchor=none owner=preproc_arg>none
1:delete:whitespace:lexical old=` ` new=none anchor=none owner=none>none
2:delete:whitespace:lexical old=` ` new=none anchor=none owner=none>none
3:delete:operator:lexical old=`##` new=none anchor=none owner=preproc_arg>none
```
# Change facts cover both token-paste deletions in a macro
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "includeOffsets": true,
  "inputs": [
    { "sourceId": "before", "text": "#define ASSERT(x) Log(\"Assertion \" ## #x ## \" failed\")", "filePath": "sample.hxx" },
    { "sourceId": "after", "text": "#define ASSERT(x) Log(\"Assertion \" #x \" failed\")", "filePath": "sample.hxx" }
  ]
}
```
## expected
```text
Count=4
0:delete:operator:lexical old=`##` new=none anchor=none owner=preproc_arg>none offsets=35-37>none
1:delete:whitespace:lexical old=` ` new=none anchor=none owner=none>none offsets=37-38>none
2:delete:operator:lexical old=`##` new=none anchor=none owner=preproc_arg>none offsets=41-43>none
3:delete:whitespace:lexical old=` ` new=none anchor=none owner=none>none offsets=43-44>none
```
# Change facts distinguish the removed repeated operator
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "includeOffsets": true,
  "inputs": [
    { "sourceId": "before", "text": "#define ASSERT(x) Log(\"Assertion \" ## #x ## \" failed\")", "filePath": "sample.hxx" },
    { "sourceId": "after", "text": "#define ASSERT(x) Log(\"Assertion \" ## #x \" failed\")", "filePath": "sample.hxx" }
  ]
}
```
## expected
```text
Count=2
0:delete:operator:lexical old=`##` new=none anchor=none owner=preproc_arg>none offsets=41-43>none
1:delete:whitespace:lexical old=` ` new=none anchor=none owner=none>none offsets=43-44>none
```
# Change facts fall back for malformed literals
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "{\"path\":\"sdk/9.0.7/net9.0}", "filePath": "sample.json" },
    { "sourceId": "after", "text": "{\"path\":\"sdk/10.0.1/net10.0}", "filePath": "sample.json" }
  ]
}
```
## expected
```text
Count=1
0:replace:literal:syntactic old=`9.0.7/net9` new=`10.0.1/net10` anchor=none owner=string_content>string_content
```
# Change facts isolate deleted path components
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "{\"path\":\"sdk/net9.0/lib/file\"}", "filePath": "sample.json" },
    { "sourceId": "after", "text": "{\"path\":\"sdk/lib/file\"}", "filePath": "sample.json" }
  ]
}
```
## expected
```text
Count=2
0:delete:literal:syntactic old=`net9.0` new=none anchor=none owner=string_content>none
1:delete:literal:syntactic old=`/` new=none anchor=none owner=string_content>none
```
# Change facts isolate inserted path components
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "{\"path\":\"sdk/lib/file\"}", "filePath": "sample.json" },
    { "sourceId": "after", "text": "{\"path\":\"sdk/net10.0/lib/file\"}", "filePath": "sample.json" }
  ]
}
```
## expected
```text
Count=2
0:insert:literal:syntactic old=none new=`net10.0` anchor=13 owner=none>string_content
1:insert:literal:syntactic old=none new=`/` anchor=13 owner=none>string_content
```
# Change facts keep changed prose tokens whole
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "var message = \"target net9.0 ready\";", "filePath": "sample.cs" },
    { "sourceId": "after", "text": "var message = \"target net10.0 ready\";", "filePath": "sample.cs" }
  ]
}
```
## expected
```text
Count=1
0:replace:literal:syntactic old=`net9.0` new=`net10.0` anchor=none owner=string_literal_content>string_literal_content
```
# Change facts keep comment dotted tokens whole
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "// Remove \"tools/net9.0/any\" from the path.", "filePath": "sample.cs" },
    { "sourceId": "after", "text": "// Remove \"tools/net10.0/any\" from the path.", "filePath": "sample.cs" }
  ]
}
```
## expected
```text
Count=1
0:replace:comment:syntactic old=`net9.0` new=`net10.0` anchor=none owner=comment>comment
```
# Change facts keep identifier replacements atomic
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "args = [.. compilerCall.GetArguments()];", "filePath": "sample.cs" },
    { "sourceId": "after", "text": "args = [.. reader.ReadArguments(compilerCall)];", "filePath": "sample.cs" }
  ]
}
```
## expected
```text
Count=3
0:replace:identifier:syntactic old=`compilerCall` new=`reader` anchor=none owner=identifier>identifier
1:replace:identifier:syntactic old=`GetArguments` new=`ReadArguments` anchor=none owner=identifier>identifier
2:insert:identifier:syntactic old=none new=`compilerCall` anchor=37 owner=none>identifier
```
# Change facts keep Rust identifier replacements atomic
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "let current_value = old_value;", "filePath": "sample.rs" },
    { "sourceId": "after", "text": "let current_value = new_value;", "filePath": "sample.rs" }
  ]
}
```
## expected
```text
Count=1
0:replace:identifier:syntactic old=`old_value` new=`new_value` anchor=none owner=identifier>identifier
```
# Change facts keep standalone dotted tokens whole
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "{\"tfm\":\"net9.0\"}", "filePath": "sample.json" },
    { "sourceId": "after", "text": "{\"tfm\":\"net10.0\"}", "filePath": "sample.json" }
  ]
}
```
## expected
```text
Count=1
0:replace:literal:syntactic old=`net9.0` new=`net10.0` anchor=none owner=string_content>string_content
```
# Change facts keep XML text dotted tokens whole
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "<TargetFramework>net9.0</TargetFramework>", "filePath": "sample.csproj" },
    { "sourceId": "after", "text": "<TargetFramework>net10.0</TargetFramework>", "filePath": "sample.csproj" }
  ]
}
```
## expected
```text
Count=1
0:replace:literal:syntactic old=`net9.0` new=`net10.0` anchor=none owner=CharData>CharData
```
# Change facts leave C# verbatim strings coarse
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "var path = @\"sdk/9.0.7/net9.0\";", "filePath": "sample.cs" },
    { "sourceId": "after", "text": "var path = @\"sdk/10.0.1/net10.0\";", "filePath": "sample.cs" }
  ]
}
```
## expected
```text
Count=1
0:replace:literal:syntactic old=`9.0.7/net9` new=`10.0.1/net10` anchor=none owner=verbatim_string_literal>verbatim_string_literal
```
# Change facts leave escaped JSON content coarse
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "{\"path\":\"sdk\\/net9.0\"}", "filePath": "sample.json" },
    { "sourceId": "after", "text": "{\"path\":\"sdk\\/net10.0\"}", "filePath": "sample.json" }
  ]
}
```
## expected
```text
Count=1
0:replace:literal:syntactic old=`9` new=`10` anchor=none owner=string_content>string_content
```
# Change facts leave Rust raw strings coarse
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "let path = r#\"sdk/9.0.7/net9.0\"#;", "filePath": "sample.rs" },
    { "sourceId": "after", "text": "let path = r#\"sdk/10.0.1/net10.0\"#;", "filePath": "sample.rs" }
  ]
}
```
## expected
```text
Count=1
0:replace:literal:syntactic old=`9.0.7/net9` new=`10.0.1/net10` anchor=none owner=string_content>string_content
```
# Change facts leave TypeScript template literal content coarse
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "const path = `sdk/9.0.7/${name}/net9.0`;", "filePath": "sample.ts" },
    { "sourceId": "after", "text": "const path = `sdk/10.0.1/${name}/net10.0`;", "filePath": "sample.ts" }
  ]
}
```
## expected
```text
Count=1
0:replace:literal:syntactic old=`9.0.7/${name}/net9` new=`10.0.1/${name}/net10` anchor=none owner=template_string>template_string
```
# Change facts preserve changed separator runs
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "{\"path\":\"sdk::net9.0\"}", "filePath": "sample.json" },
    { "sourceId": "after", "text": "{\"path\":\"sdk:net10.0\"}", "filePath": "sample.json" }
  ]
}
```
## expected
```text
Count=2
0:replace:literal:syntactic old=`::` new=`:` anchor=none owner=string_content>string_content
1:replace:literal:syntactic old=`net9.0` new=`net10.0` anchor=none owner=string_content>string_content
```
# Change facts preserve escaped Windows path parser segments
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "var path = \"C:\\\\sdk\\\\net9.0\\\\file\";", "filePath": "sample.cs" },
    { "sourceId": "after", "text": "var path = \"C:\\\\sdk\\\\net10.0\\\\file\";", "filePath": "sample.cs" }
  ]
}
```
## expected
```text
Count=1
0:replace:literal:syntactic old=`net9.0` new=`net10.0` anchor=none owner=string_literal_content>string_literal_content
```
# Change facts preserve interpolated string parser atoms
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "var path = $\"sdk/{oldVersion}/file\";", "filePath": "sample.cs" },
    { "sourceId": "after", "text": "var path = $\"sdk/{newVersion}/file\";", "filePath": "sample.cs" }
  ]
}
```
## expected
```text
Count=1
0:replace:identifier:syntactic old=`oldVersion` new=`newVersion` anchor=none owner=identifier>identifier
```
# Change facts preserve mixed Rust insertions
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "let value = chunk[2];", "filePath": "sample.rs" },
    { "sourceId": "after", "text": "let value = vec![chunk[2]];", "filePath": "sample.rs" }
  ]
}
```
## expected
```text
Count=4
0:insert:identifier:syntactic old=none new=`vec` anchor=11 owner=none>identifier
1:insert:operator:syntactic old=none new=`!` anchor=11 owner=none>!
2:insert:delimiter:syntactic old=none new=`[` anchor=11 owner=none>[
3:insert:delimiter:syntactic old=none new=`]` anchor=20 owner=none>]
```
# Change facts preserve opaque macro insertions
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "#define WRAP(str) _T(str)", "filePath": "sample.c" },
    { "sourceId": "after", "text": "#define WRAP(str) _T(\"\") str", "filePath": "sample.c" }
  ]
}
```
## expected
```text
Count=4
0:insert:whitespace:lexical old=none new=` ` anchor=0 owner=none>none
1:insert:literal:lexical old=none new=`""` anchor=21 owner=none>preproc_arg
2:delete:identifier:lexical old=`str` new=none anchor=none owner=preproc_arg>none
3:insert:identifier:lexical old=none new=`str` anchor=25 owner=none>preproc_arg
```
# Change facts preserve YAML double-quoted escaped path tokens
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "value: \"sdk\\\\net9.0\"", "filePath": "sample.yaml" },
    { "sourceId": "after", "text": "value: \"sdk\\\\net10.0\"", "filePath": "sample.yaml" }
  ]
}
```
## expected
```text
Count=1
0:replace:literal:syntactic old=`net9.0` new=`net10.0` anchor=none owner=double_quote_scalar>double_quote_scalar
```
# Change facts refine anchored source fallback lines
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "oldStart": 4,
  "oldCount": 1,
  "newStart": 4,
  "newCount": 1,
  "inputs": [
    { "sourceId": "before", "text": "steps:\n- script: |\n    cd tests\n    bin/Debug/net9.0/e", "filePath": "sample.yaml" },
    { "sourceId": "after", "text": "steps:\n- script: |\n    cd tests\n    bin/Debug/net10.0/e", "filePath": "sample.yaml" }
  ]
}
```
## expected
```text
Count=1
0:replace:other:diff old=`net9.0` new=`net10.0` anchor=none owner=none>none
```
# Change facts refine XML-like fallback literal paths
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "<package path=\"..\\bin\\Debug\\net9.0\\\" />", "filePath": "sample.nuspec" },
    { "sourceId": "after", "text": "<package path=\"..\\bin\\Debug\\net10.0\\\" />", "filePath": "sample.nuspec" }
  ]
}
```
## expected
```text
Count=1
0:replace:literal:syntactic old=`net9.0` new=`net10.0` anchor=none owner=AttValue>AttValue
```
# Change facts retain coarse unanchored source fallback lines
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "oldStart": 3,
  "oldCount": 1,
  "newStart": 3,
  "newCount": 1,
  "inputs": [
    { "sourceId": "before", "text": "steps:\n- script: |\n    old-a old-b", "filePath": "sample.yaml" },
    { "sourceId": "after", "text": "steps:\n- script: |\n    new-a new-b", "filePath": "sample.yaml" }
  ]
}
```
## expected
```text
Count=1
0:replace:other:diff old=`old-a old-b` new=`new-a new-b` anchor=none owner=none>none
```
# Change facts retain inserted whitespace coverage
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "{\"path\":\"sdk/net9.0\"}", "filePath": "sample.json" },
    { "sourceId": "after", "text": "{\"path\":\"sdk net10.0\"}", "filePath": "sample.json" }
  ]
}
```
## expected
```text
Count=3
0:insert:whitespace:lexical old=none new=` ` anchor=0 owner=none>none
1:delete:literal:syntactic old=`/` new=none anchor=none owner=string_content>none
2:replace:literal:syntactic old=`net9.0` new=`net10.0` anchor=none owner=string_content>string_content
```
# Change facts retain whitespace-only coverage facts
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "let value=1;", "filePath": "sample.rs" },
    { "sourceId": "after", "text": "let value = 1;", "filePath": "sample.rs" }
  ]
}
```
## expected
```text
Count=2
0:insert:whitespace:lexical old=none new=` ` anchor=0 owner=none>none
1:insert:whitespace:lexical old=none new=` ` anchor=0 owner=none>none
```
# Change facts split C++ path literals
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "const char* path = \"sdk/9.0.7/net9.0\";", "filePath": "sample.cpp" },
    { "sourceId": "after", "text": "const char* path = \"sdk/10.0.1/net10.0\";", "filePath": "sample.cpp" }
  ]
}
```
## expected
```text
Count=2
0:replace:literal:syntactic old=`9.0.7` new=`10.0.1` anchor=none owner=string_content>string_content
1:replace:literal:syntactic old=`net9.0` new=`net10.0` anchor=none owner=string_content>string_content
```
# Change facts split Java path literals
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "String path = \"sdk/9.0.7/net9.0\";", "filePath": "Sample.java" },
    { "sourceId": "after", "text": "String path = \"sdk/10.0.1/net10.0\";", "filePath": "Sample.java" }
  ]
}
```
## expected
```text
Count=2
0:replace:literal:syntactic old=`9.0.7` new=`10.0.1` anchor=none owner=string_fragment>string_fragment
1:replace:literal:syntactic old=`net9.0` new=`net10.0` anchor=none owner=string_fragment>string_fragment
```
# Change facts split long path literals without retaining coarse spans
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "{\"path\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/9.0.7/net9.0\"}", "filePath": "sample.json" },
    { "sourceId": "after", "text": "{\"path\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/10.0.1/net10.0\"}", "filePath": "sample.json" }
  ]
}
```
## expected
```text
Count=2
0:replace:literal:syntactic old=`9.0.7` new=`10.0.1` anchor=none owner=string_content>string_content
1:replace:literal:syntactic old=`net9.0` new=`net10.0` anchor=none owner=string_content>string_content
```
# Change facts split multiple path literal islands
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "includeOffsets": true,
  "inputs": [
    { "sourceId": "before", "text": "{\"path\":\"[Nuget]/pkg/9.0.7/lib/net9.0/pkg.dll\"}", "filePath": "sample.json" },
    { "sourceId": "after", "text": "{\"path\":\"[Nuget]/pkg/10.0.1/lib/net10.0/pkg.dll\"}", "filePath": "sample.json" }
  ]
}
```
## expected
```text
Count=2
0:replace:literal:syntactic old=`9.0.7` new=`10.0.1` anchor=none owner=string_content>string_content offsets=21-26>21-27
1:replace:literal:syntactic old=`net9.0` new=`net10.0` anchor=none owner=string_content>string_content offsets=31-37>32-39
```
# Change facts split Python path literals
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "path = \"sdk/9.0.7/net9.0\"", "filePath": "sample.py" },
    { "sourceId": "after", "text": "path = \"sdk/10.0.1/net10.0\"", "filePath": "sample.py" }
  ]
}
```
## expected
```text
Count=2
0:replace:literal:syntactic old=`9.0.7` new=`10.0.1` anchor=none owner=string_content>string_content
1:replace:literal:syntactic old=`net9.0` new=`net10.0` anchor=none owner=string_content>string_content
```
# Change facts split single-quoted TypeScript path literals
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "const path = 'sdk/9.0.7/net9.0';", "filePath": "sample.ts" },
    { "sourceId": "after", "text": "const path = 'sdk/10.0.1/net10.0';", "filePath": "sample.ts" }
  ]
}
```
## expected
```text
Count=2
0:replace:literal:syntactic old=`9.0.7` new=`10.0.1` anchor=none owner=string_fragment>string_fragment
1:replace:literal:syntactic old=`net9.0` new=`net10.0` anchor=none owner=string_fragment>string_fragment
```
# Change facts split TypeScript path literals
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "const path = \"sdk/9.0.7/net9.0\";", "filePath": "sample.ts" },
    { "sourceId": "after", "text": "const path = \"sdk/10.0.1/net10.0\";", "filePath": "sample.ts" }
  ]
}
```
## expected
```text
Count=2
0:replace:literal:syntactic old=`9.0.7` new=`10.0.1` anchor=none owner=string_fragment>string_fragment
1:replace:literal:syntactic old=`net9.0` new=`net10.0` anchor=none owner=string_fragment>string_fragment
```
# Change facts split URL path and query literal islands
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "{\"url\":\"https://api/v9.0/items?version=9.0.7\"}", "filePath": "sample.json" },
    { "sourceId": "after", "text": "{\"url\":\"https://api/v10.0/items?version=10.0.1\"}", "filePath": "sample.json" }
  ]
}
```
## expected
```text
Count=2
0:replace:literal:syntactic old=`v9.0` new=`v10.0` anchor=none owner=string_content>string_content
1:replace:literal:syntactic old=`9.0.7` new=`10.0.1` anchor=none owner=string_content>string_content
```
# Change facts split XML attribute path literals
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "<package path=\"sdk/9.0.7/net9.0\" />", "filePath": "sample.xml" },
    { "sourceId": "after", "text": "<package path=\"sdk/10.0.1/net10.0\" />", "filePath": "sample.xml" }
  ]
}
```
## expected
```text
Count=2
0:replace:literal:syntactic old=`9.0.7` new=`10.0.1` anchor=none owner=AttValue>AttValue
1:replace:literal:syntactic old=`net9.0` new=`net10.0` anchor=none owner=AttValue>AttValue
```
# Change facts split XML attribute Windows path literals
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "<add key=\"Local\" value=\"..\\..\\..\\bin\\Debug\\net9.0\\\" />", "filePath": "sample.xml" },
    { "sourceId": "after", "text": "<add key=\"Local\" value=\"..\\..\\..\\bin\\Debug\\net10.0\\\" />", "filePath": "sample.xml" }
  ]
}
```
## expected
```text
Count=1
0:replace:literal:syntactic old=`net9.0` new=`net10.0` anchor=none owner=AttValue>AttValue
```
# Change facts split YAML quoted path literals
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "path: \"sdk/9.0.7/net9.0\"", "filePath": "sample.yaml" },
    { "sourceId": "after", "text": "path: \"sdk/10.0.1/net10.0\"", "filePath": "sample.yaml" }
  ]
}
```
## expected
```text
Count=2
0:replace:literal:syntactic old=`9.0.7` new=`10.0.1` anchor=none owner=double_quote_scalar>double_quote_scalar
1:replace:literal:syntactic old=`net9.0` new=`net10.0` anchor=none owner=double_quote_scalar>double_quote_scalar
```
# Change facts split YAML single-quoted Windows path literals
## scenario
```json
{
  "operation": "change-facts",
  "beforeId": "before",
  "afterId": "after",
  "inputs": [
    { "sourceId": "before", "text": "SourceFolder: '$(Build.SourcesDirectory)\\bin\\Debug\\net9.0'", "filePath": "sample.yaml" },
    { "sourceId": "after", "text": "SourceFolder: '$(Build.SourcesDirectory)\\bin\\Debug\\net10.0'", "filePath": "sample.yaml" }
  ]
}
```
## expected
```text
Count=1
0:replace:literal:syntactic old=`net9.0` new=`net10.0` anchor=none owner=single_quote_scalar>single_quote_scalar
```
# Code edit groups split fact and detector variants
## scenario
```json
{ "operation": "coherent-edit-groups" }
```
## group edits
```json
[
  {
    "editKey": "string-a", "beforeShape": "preproc_arg", "afterShape": "preproc_arg",
    "filePath": "src/a.h", "hunkIndex": 1, "oldStart": 10, "oldCount": 1, "newStart": 10, "newCount": 1,
    "changeSignature": "delete-direct-string-paste", "detectorIdentity": "paste-string-literal-concat:resolved"
  },
  {
    "editKey": "string-b", "beforeShape": "preproc_arg", "afterShape": "preproc_arg",
    "filePath": "src/b.h", "hunkIndex": 1, "oldStart": 20, "oldCount": 1, "newStart": 20, "newCount": 1,
    "changeSignature": "delete-direct-string-paste", "detectorIdentity": "paste-string-literal-concat:resolved"
  },
  {
    "editKey": "varargs", "beforeShape": "preproc_arg", "afterShape": "preproc_arg",
    "filePath": "src/c.h", "hunkIndex": 1, "oldStart": 30, "oldCount": 1, "newStart": 30, "newCount": 1,
    "changeSignature": "delete-variadic-paste", "detectorIdentity": "paste-after-comma-argument:resolved"
  },
  {
    "editKey": "unverified-string", "beforeShape": "preproc_arg", "afterShape": "preproc_arg",
    "filePath": "src/d.h", "hunkIndex": 1, "oldStart": 40, "oldCount": 1, "newStart": 40, "newCount": 1,
    "changeSignature": "delete-direct-string-paste", "detectorIdentity": "paste-string-literal-concat:unverified"
  },
  {
    "editKey": "wrapper", "beforeShape": "preproc_arg", "afterShape": "preproc_arg",
    "filePath": "src/e.h", "hunkIndex": 1, "oldStart": 50, "oldCount": 1, "newStart": 50, "newCount": 1,
    "changeSignature": "remove-text-wrapper"
  },
  {
    "editKey": "different-shape", "beforeShape": "preproc_arg", "afterShape": "call_expression",
    "filePath": "src/f.h", "hunkIndex": 1, "oldStart": 60, "oldCount": 1, "newStart": 60, "newCount": 1,
    "changeSignature": "delete-direct-string-paste", "detectorIdentity": "paste-string-literal-concat:resolved"
  }
]
```
## expected
```text
Groups=5
Group=a33d2d0357a0;Shape=syntactic;Edits=2;Files=src/a.h@10,src/b.h@20
Group=3ad43e48330a;Shape=syntactic;Edits=1;Files=src/e.h@50
Group=682c0af1506b;Shape=syntactic;Edits=1;Files=src/c.h@30
Group=aeeea9b5c06c;Shape=syntactic;Edits=1;Files=src/d.h@40
Group=b3c6e76a6aac;Shape=syntactic;Edits=1;Files=src/f.h@60
```
# Semantic classification batches repair a complete report
## scenario
```json
{
  "operation": "semantic-group-classification-repairs",
  "editGroups": [
    {
      "editGroupId": "edit-group-a",
      "shapeName": "syntax",
      "beforeShape": "##",
      "editCount": 3,
      "inputHash": "hash-a",
      "candidatePatterns": [
        {
          "id": "paste",
          "title": "Remove invalid token pasting",
          "description": "Remove invalid token-paste operators.",
          "patternRole": "expected-pattern",
          "forms": ["find"]
        }
      ]
    },
    {
      "editGroupId": "edit-group-b",
      "shapeName": "syntax",
      "afterShape": "value",
      "editCount": 1,
      "inputHash": "hash-b"
    }
  ],
  "semanticGroups": [
    {
      "id": "semantic-group:remove-invalid-token-pasting",
      "label": "Remove invalid token pasting"
    }
  ],
  "rejectedClassifications": [
    {
      "editGroupId": "edit-group-a",
      "semanticGroupId": "Pattern:PASTE",
      "changeLabel": "Removed invalid token pasting",
      "rationale": "The invalid operator was removed."
    }
  ],
  "acceptedClassifications": [
    {
      "editGroupId": "edit-group-a",
      "semanticGroupId": "semantic-group:remove-invalid-token-pasting",
      "changeLabel": "Removed a redundant token-paste operator",
      "rationale": "The representative edits remove invalid token pasting."
    },
    {
      "editGroupId": "edit-group-b",
      "proposedGroupKey": "normalize-macro-arguments",
      "proposedGroupLabel": "Normalize macro arguments",
      "proposedGroupDescription": "Keep generated macro arguments structurally valid.",
      "changeLabel": "Added the required macro argument value",
      "rationale": "The representative edit supplies the missing value."
    }
  ],
  "maxCharacters": 1,
  "maxEditGroups": 1
}
```
## expected
```text
Rejected=Error: edit group `edit-group-a` references unknown semantic group `Pattern:PASTE`.
Recorded=Recorded 2 semantic edit-group classification(s).
Repairs=1
Batches=1,1
PatternedGroups=1/2
Groups=semantic-group:normalize-macro-arguments:Normalize macro arguments
Classifications=edit-group-a:semantic-group:remove-invalid-token-pasting:Removed a redundant token-paste operator,edit-group-b:semantic-group:normalize-macro-arguments:Added the required macro argument value
PromptHasInputHash=False
PromptHasCandidatePatterns=True
PromptHasPatternGroups=False
PromptHasGenericContext=True
PromptHasLegacyContext=False
SystemPromptHasLegacyContext=False
```
# Semantic hierarchy creates only meaningful parents
## scenario
```json
{
  "operation": "semantic-hierarchy-classification-repairs",
  "groupSummaries": [
    {
      "semanticGroupId": "semantic-group:remove-token-pasting",
      "label": "Remove token pasting",
      "description": "Replace invalid token-paste expressions.",
      "editGroupCount": 2,
      "editCount": 12,
      "representativeChanges": [
        {
          "changeLabel": "Removed diagnostic token pasting",
          "rationale": "The edits preserve diagnostics without invalid pasting."
        }
      ]
    },
    {
      "semanticGroupId": "semantic-group:join-diagnostic-strings",
      "label": "Join diagnostic strings",
      "description": "Use adjacent diagnostic string fragments.",
      "editGroupCount": 1,
      "editCount": 8,
      "representativeChanges": [
        {
          "changeLabel": "Joined diagnostic strings",
          "rationale": "The edits preserve the diagnostic text."
        }
      ]
    },
    {
      "semanticGroupId": "semantic-group:rename-test-symbols",
      "label": "Rename test symbols",
      "description": "Avoid generated test symbol collisions.",
      "editGroupCount": 1,
      "editCount": 3,
      "representativeChanges": [
        {
          "changeLabel": "Renamed generated test symbols",
          "rationale": "The edits make generated names unique."
        }
      ]
    }
  ],
  "semanticGroups": [],
  "rejectedPlacements": [
    {
      "semanticGroupId": "semantic-group:remove-token-pasting",
      "proposedParentKey": "diagnostic-construction",
      "proposedParentLabel": "Modernize diagnostic construction",
      "proposedParentDescription": "Keep generated diagnostics valid and readable."
    },
    {
      "semanticGroupId": "semantic-group:join-diagnostic-strings",
      "isRoot": "true"
    },
    {
      "semanticGroupId": "semantic-group:rename-test-symbols",
      "isRoot": "true"
    }
  ],
  "acceptedPlacements": [
    {
      "semanticGroupId": "semantic-group:remove-token-pasting",
      "proposedParentKey": "diagnostic-construction",
      "proposedParentLabel": "Modernize diagnostic construction",
      "proposedParentDescription": "Keep generated diagnostics valid and readable."
    },
    {
      "semanticGroupId": "semantic-group:join-diagnostic-strings",
      "proposedParentKey": "diagnostic-construction",
      "proposedParentLabel": "Modernize diagnostic construction",
      "proposedParentDescription": "Keep generated diagnostics valid and readable."
    },
    {
      "semanticGroupId": "semantic-group:rename-test-symbols",
      "isRoot": "true"
    }
  ]
}
```
## expected
```text
Rejected=Error: parent semantic group(s) must contain at least two current groups; mark singleton children as roots instead: semantic-group:diagnostic-construction.
Recorded=Recorded 3 semantic group placement(s).
Repairs=1
Groups=semantic-group:diagnostic-construction:Modernize diagnostic construction
Placements=semantic-group:join-diagnostic-strings:semantic-group:diagnostic-construction,semantic-group:remove-token-pasting:semantic-group:diagnostic-construction,semantic-group:rename-test-symbols:root
PromptHasLocations=False
PromptHasCounts=True
```
# Semantic hierarchy reuses an existing parent
## scenario
```json
{
  "operation": "semantic-hierarchy-classification-repairs",
  "groupSummaries": [
    {
      "semanticGroupId": "semantic-group:trace-formatting",
      "label": "Normalize trace formatting",
      "description": "Keep trace messages consistent.",
      "editGroupCount": 2,
      "editCount": 9
    },
    {
      "semanticGroupId": "semantic-group:trace-routing",
      "label": "Route trace output",
      "description": "Send trace messages through the current provider.",
      "editGroupCount": 1,
      "editCount": 5
    }
  ],
  "semanticGroups": [
    {
      "id": "semantic-group:trace-output",
      "label": "Modernize trace output",
      "description": "Update trace formatting and routing."
    },
    {
      "id": "semantic-group:previous-trace-formatting",
      "parentId": "semantic-group:trace-output",
      "label": "Previous trace formatting",
      "description": "Previously grouped trace formatting changes."
    }
  ],
  "rejectedPlacements": [
    {
      "semanticGroupId": "semantic-group:trace-formatting",
      "parentId": "semantic-group:missing"
    },
    {
      "semanticGroupId": "semantic-group:trace-routing",
      "parentId": "semantic-group:trace-output"
    }
  ],
  "acceptedPlacements": [
    {
      "semanticGroupId": "semantic-group:trace-formatting",
      "parentId": "semantic-group:trace-output"
    },
    {
      "semanticGroupId": "semantic-group:trace-routing",
      "parentId": "semantic-group:trace-output"
    }
  ]
}
```
## expected
```text
Rejected=Error: semantic group `semantic-group:trace-formatting` references unknown parent group `semantic-group:missing`.
Recorded=Recorded 2 semantic group placement(s).
Repairs=1
Groups=
Placements=semantic-group:trace-formatting:semantic-group:trace-output,semantic-group:trace-routing:semantic-group:trace-output
PromptHasLocations=False
PromptHasCounts=True
```
# Semantic reports require a semantic group
## scenario
```json
{
  "operation": "semantic-group-classification-repairs",
  "editGroups": [
    {
      "editGroupId": "edit-group-uncertain",
      "shapeName": "syntax",
      "beforeShape": "old",
      "afterShape": "new",
      "editCount": 1,
      "inputHash": "hash-uncertain"
    }
  ],
  "semanticGroups": [],
  "rejectedClassifications": [
    {
      "editGroupId": "edit-group-uncertain",
      "changeLabel": "Changed an uncertain expression",
      "rationale": "The evidence is insufficient."
    }
  ],
  "acceptedClassifications": [
    {
      "editGroupId": "edit-group-uncertain",
      "proposedGroupKey": "uncertain-change",
      "proposedGroupLabel": "Understand the uncertain expression",
      "proposedGroupDescription": "Clarify the purpose of an expression whose evidence is limited.",
      "changeLabel": "Changed an uncertain expression",
      "rationale": "The representative edit still establishes the expression-level purpose."
    }
  ],
  "maxCharacters": 10000,
  "maxEditGroups": 10
}
```
## expected
```text
Rejected=Error: edit group `edit-group-uncertain` must select one existing semanticGroupId or propose one new group key.
Recorded=Recorded 1 semantic edit-group classification(s).
Repairs=1
Batches=1
PatternedGroups=0/1
Groups=semantic-group:uncertain-change:Understand the uncertain expression
Classifications=edit-group-uncertain:semantic-group:uncertain-change:Changed an uncertain expression
PromptHasInputHash=False
PromptHasCandidatePatterns=True
PromptHasPatternGroups=False
PromptHasGenericContext=True
PromptHasLegacyContext=False
SystemPromptHasLegacyContext=False
```
# Semantic reports support groups without pattern evidence
## scenario
```json
{
  "operation": "semantic-group-classification-repairs",
  "editGroups": [
    {
      "editGroupId": "edit-group-no-pattern",
      "shapeName": "syntax",
      "beforeShape": "old_call",
      "afterShape": "new_call",
      "editCount": 2,
      "inputHash": "hash-no-pattern"
    }
  ],
  "semanticGroups": [],
  "rejectedClassifications": [
    {
      "editGroupId": "edit-group-no-pattern",
      "semanticGroupId": "pattern:missing",
      "changeLabel": "Updated the call",
      "rationale": "The replacement uses the current API."
    }
  ],
  "acceptedClassifications": [
    {
      "editGroupId": "edit-group-no-pattern",
      "proposedGroupKey": "adopt-current-api",
      "proposedGroupLabel": "Adopt the current API",
      "proposedGroupDescription": "Replace calls to an obsolete API with its current equivalent.",
      "changeLabel": "Updated the obsolete API call",
      "rationale": "The representative edits use the current API."
    }
  ],
  "maxCharacters": 10000,
  "maxEditGroups": 10
}
```
## expected
```text
Rejected=Error: edit group `edit-group-no-pattern` references unknown semantic group `pattern:missing`.
Recorded=Recorded 1 semantic edit-group classification(s).
Repairs=1
Batches=1
PatternedGroups=0/1
Groups=semantic-group:adopt-current-api:Adopt the current API
Classifications=edit-group-no-pattern:semantic-group:adopt-current-api:Updated the obsolete API call
PromptHasInputHash=False
PromptHasCandidatePatterns=True
PromptHasPatternGroups=False
PromptHasGenericContext=True
PromptHasLegacyContext=False
SystemPromptHasLegacyContext=False
```
# Semantic reports use semantic groups for fully patterned edits
## scenario
```json
{
  "operation": "semantic-group-classification-repairs",
  "editGroups": [
    {
      "editGroupId": "edit-group-paste",
      "shapeName": "syntax",
      "beforeShape": "token_paste",
      "afterShape": "adjacent_tokens",
      "editCount": 4,
      "inputHash": "hash-paste",
      "candidatePatterns": [
        {
          "id": "remove-paste",
          "title": "Remove token pasting",
          "patternRole": "expected-pattern",
          "forms": ["find", "ensure"]
        }
      ]
    },
    {
      "editGroupId": "edit-group-string",
      "shapeName": "syntax",
      "beforeShape": "pasted_string",
      "afterShape": "adjacent_string",
      "editCount": 3,
      "inputHash": "hash-string",
      "candidatePatterns": [
        {
          "id": "join-string",
          "title": "Use adjacent strings",
          "patternRole": "expected-pattern",
          "forms": ["find", "ensure"]
        }
      ]
    }
  ],
  "semanticGroups": [
    {
      "id": "semantic-group:diagnostic-string-migration",
      "label": "Migrate diagnostic strings",
      "description": "Update diagnostic string construction without token pasting."
    }
  ],
  "rejectedClassifications": [
    {
      "editGroupId": "edit-group-paste",
      "semanticGroupId": "pattern:remove-paste",
      "changeLabel": "Removed token pasting",
      "rationale": "The pattern candidate describes the edit."
    }
  ],
  "acceptedClassifications": [
    {
      "editGroupId": "edit-group-paste",
      "semanticGroupId": "semantic-group:diagnostic-string-migration",
      "changeLabel": "Removed diagnostic token pasting",
      "rationale": "The edit preserves diagnostic string construction without pasting."
    },
    {
      "editGroupId": "edit-group-string",
      "semanticGroupId": "semantic-group:diagnostic-string-migration",
      "changeLabel": "Joined diagnostic strings by adjacency",
      "rationale": "The edit preserves diagnostic text with adjacent strings."
    }
  ],
  "maxCharacters": 10000,
  "maxEditGroups": 10
}
```
## expected
```text
Rejected=Error: edit group `edit-group-paste` references unknown semantic group `pattern:remove-paste`.
Recorded=Recorded 2 semantic edit-group classification(s).
Repairs=1
Batches=2
PatternedGroups=2/2
Groups=
Classifications=edit-group-paste:semantic-group:diagnostic-string-migration:Removed diagnostic token pasting,edit-group-string:semantic-group:diagnostic-string-migration:Joined diagnostic strings by adjacency
PromptHasInputHash=False
PromptHasCandidatePatterns=True
PromptHasPatternGroups=False
PromptHasGenericContext=True
PromptHasLegacyContext=False
SystemPromptHasLegacyContext=False
```
