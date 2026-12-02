# Aligned AST owners correlate multiple preserved targets in one region
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Correlate multiple preserved targets through aligned AST owners",
  "targetId": "worker",
  "path": "src/Values.cs",
  "changeType": "modified",
  "includeShapes": true,
  "includeSyntaxIdentity": true
}
```
## file src/Values.cs
```csharp
sealed class Values {
    void First() { Use("value"); }
    void Second() { Use("value"); }
    void Helper() { Use("value"); }
}
```
## diff change
```diff
diff --git a/src/Values.cs b/src/Values.cs
--- a/src/Values.cs
+++ b/src/Values.cs
@@ -1,4 +1,5 @@
-class Values {
-    void First() { Use("##value"); }
-    void Second() { Use("##value"); }
+sealed class Values {
+    void First() { Use("value"); }
+    void Second() { Use("value"); }
+    void Helper() { Use("value"); }
 }
```
## patterns
```json
[
  {
    "id": "owner-correlated-values",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove value prefixes",
    "description": "Two preserved targets resolve inside aligned methods while an inserted helper target remains unrelated.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=src/Values.cs
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:2,unresolved:0,unverified:0
PhysicalIdentity=find/old/2:25;SemanticOwner=Scope:class_declaration:Values>Scope:method_declaration:First;SyntaxPath=Scope:class_declaration~Scope:class_declaration:Values>body:Interior:declaration_list>Scope:method_declaration~Scope:method_declaration:First>body:Scope:block>Interior:expression_statement>Interior:invocation_expression>arguments:Interior:argument_list>Interior:argument>Interior:string_literal
PhysicalIdentity=find/old/3:26;SemanticOwner=Scope:class_declaration:Values>Scope:method_declaration:Second;SyntaxPath=Scope:class_declaration~Scope:class_declaration:Values>body:Interior:declaration_list>Scope:method_declaration~Scope:method_declaration:Second>body:Scope:block>Interior:expression_statement>Interior:invocation_expression>arguments:Interior:argument_list>Interior:argument>Interior:string_literal
PhysicalIdentity=ensure/new/2:25;SemanticOwner=Scope:class_declaration:Values>Scope:method_declaration:First;SyntaxPath=Scope:class_declaration~Scope:class_declaration:Values>body:Interior:declaration_list>Scope:method_declaration~Scope:method_declaration:First>body:Scope:block>Interior:expression_statement>Interior:invocation_expression>arguments:Interior:argument_list>Interior:argument>Interior:string_literal
PhysicalIdentity=ensure/new/3:26;SemanticOwner=Scope:class_declaration:Values>Scope:method_declaration:Second;SyntaxPath=Scope:class_declaration~Scope:class_declaration:Values>body:Interior:declaration_list>Scope:method_declaration~Scope:method_declaration:Second>body:Scope:block>Interior:expression_statement>Interior:invocation_expression>arguments:Interior:argument_list>Interior:argument>Interior:string_literal
Instance=owner-correlated-values;Status=resolved;Reason=expected-produced;EditKey=0W3DGSHQOoc/I1mPje1n9DkAk5bPHxhsyVdrkJuq0qw=;Occurrences=2
  Occurrence=find/source/old;Range=2:25-2:32;EditKey=0W3DGSHQOoc/I1mPje1n9DkAk5bPHxhsyVdrkJuq0qw=;FactId=9ecf28f4efa20467784e
    Shapes=Language:csharp;Items:syntactic:e89ab7f88f3c,concrete:a1b5b6390185
    SemanticOwner=Scope:class_declaration:Values>Scope:method_declaration:First;SyntaxPath=Scope:class_declaration~Scope:class_declaration:Values>body:Interior:declaration_list>Scope:method_declaration~Scope:method_declaration:First>body:Scope:block>Interior:expression_statement>Interior:invocation_expression>arguments:Interior:argument_list>Interior:argument>Interior:string_literal
  Occurrence=ensure/target/new;Range=2:25-2:30;EditKey=0W3DGSHQOoc/I1mPje1n9DkAk5bPHxhsyVdrkJuq0qw=;FactId=none
    Shapes=Language:csharp;Items:syntactic:e89ab7f88f3c,concrete:ce220b43f69c
    SemanticOwner=Scope:class_declaration:Values>Scope:method_declaration:First;SyntaxPath=Scope:class_declaration~Scope:class_declaration:Values>body:Interior:declaration_list>Scope:method_declaration~Scope:method_declaration:First>body:Scope:block>Interior:expression_statement>Interior:invocation_expression>arguments:Interior:argument_list>Interior:argument>Interior:string_literal
Instance=owner-correlated-values;Status=resolved;Reason=expected-produced;EditKey=0W3DGSHQOoc/I1mPje1n9DkAk5bPHxhsyVdrkJuq0qw=;Occurrences=2
  Occurrence=find/source/old;Range=3:26-3:33;EditKey=0W3DGSHQOoc/I1mPje1n9DkAk5bPHxhsyVdrkJuq0qw=;FactId=90da88f62ceb781e4135
    Shapes=Language:csharp;Items:syntactic:e89ab7f88f3c,concrete:a1b5b6390185
    SemanticOwner=Scope:class_declaration:Values>Scope:method_declaration:Second;SyntaxPath=Scope:class_declaration~Scope:class_declaration:Values>body:Interior:declaration_list>Scope:method_declaration~Scope:method_declaration:Second>body:Scope:block>Interior:expression_statement>Interior:invocation_expression>arguments:Interior:argument_list>Interior:argument>Interior:string_literal
  Occurrence=ensure/target/new;Range=3:26-3:31;EditKey=0W3DGSHQOoc/I1mPje1n9DkAk5bPHxhsyVdrkJuq0qw=;FactId=87ec3cfe38f84e56b02a
    Shapes=Language:csharp;Items:syntactic:e89ab7f88f3c,concrete:ce220b43f69c
    SemanticOwner=Scope:class_declaration:Values>Scope:method_declaration:Second;SyntaxPath=Scope:class_declaration~Scope:class_declaration:Values>body:Interior:declaration_list>Scope:method_declaration~Scope:method_declaration:Second>body:Scope:block>Interior:expression_statement>Interior:invocation_expression>arguments:Interior:argument_list>Interior:argument>Interior:string_literal
```
# Aligned C++ AST owners correlate multiple preserved targets in one region
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Correlate multiple preserved C++ targets through aligned AST owners",
  "targetId": "worker",
  "path": "src/values.cpp",
  "changeType": "modified",
  "includeShapes": true,
  "includeSyntaxIdentity": true
}
```
## file src/values.cpp
```cpp
class Values final {
    void First() { Use("value"); }
    void Second() { Use("value"); }
    void Helper() { Use("value"); }
};
```
## diff change
```diff
diff --git a/src/values.cpp b/src/values.cpp
--- a/src/values.cpp
+++ b/src/values.cpp
@@ -1,4 +1,5 @@
-class Values {
-    void First() { Use("##value"); }
-    void Second() { Use("##value"); }
+class Values final {
+    void First() { Use("value"); }
+    void Second() { Use("value"); }
+    void Helper() { Use("value"); }
 };
```
## patterns
```json
[
  {
    "id": "owner-correlated-cpp-values",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove C++ value prefixes",
    "description": "C++ owner alignment resolves two targets without selecting the inserted helper.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=src/values.cpp
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:2,unresolved:0,unverified:0
PhysicalIdentity=find/old/2:25;SemanticOwner=Scope:function_definition:First;SyntaxPath=Interior:class_specifier~Interior:class_specifier:Values>body:Interior:field_declaration_list>Scope:function_definition~Scope:function_definition:First>body:Interior:compound_statement>Interior:expression_statement>Interior:call_expression>arguments:Interior:argument_list>Interior:string_literal
PhysicalIdentity=find/old/3:26;SemanticOwner=Scope:function_definition:Second;SyntaxPath=Interior:class_specifier~Interior:class_specifier:Values>body:Interior:field_declaration_list>Scope:function_definition~Scope:function_definition:Second>body:Interior:compound_statement>Interior:expression_statement>Interior:call_expression>arguments:Interior:argument_list>Interior:string_literal
PhysicalIdentity=ensure/new/2:25;SemanticOwner=Scope:function_definition:First;SyntaxPath=Interior:class_specifier~Interior:class_specifier:Values>body:Interior:field_declaration_list>Scope:function_definition~Scope:function_definition:First>body:Interior:compound_statement>Interior:expression_statement>Interior:call_expression>arguments:Interior:argument_list>Interior:string_literal
PhysicalIdentity=ensure/new/3:26;SemanticOwner=Scope:function_definition:Second;SyntaxPath=Interior:class_specifier~Interior:class_specifier:Values>body:Interior:field_declaration_list>Scope:function_definition~Scope:function_definition:Second>body:Interior:compound_statement>Interior:expression_statement>Interior:call_expression>arguments:Interior:argument_list>Interior:string_literal
Instance=owner-correlated-cpp-values;Status=resolved;Reason=expected-produced;EditKey=s8l3NWKE7VWX1p3iK6q6PdcbYv4dSlObw2VlupG7ppw=;Occurrences=2
  Occurrence=find/source/old;Range=2:25-2:32;EditKey=s8l3NWKE7VWX1p3iK6q6PdcbYv4dSlObw2VlupG7ppw=;FactId=50da8aa4a4736f0d7ef0
    Shapes=Language:cpp;Items:syntactic:d4a61b80a26f,concrete:a8ae1cc953be
    SemanticOwner=Scope:function_definition:First;SyntaxPath=Interior:class_specifier~Interior:class_specifier:Values>body:Interior:field_declaration_list>Scope:function_definition~Scope:function_definition:First>body:Interior:compound_statement>Interior:expression_statement>Interior:call_expression>arguments:Interior:argument_list>Interior:string_literal
  Occurrence=ensure/target/new;Range=2:25-2:30;EditKey=s8l3NWKE7VWX1p3iK6q6PdcbYv4dSlObw2VlupG7ppw=;FactId=none
    Shapes=Language:cpp;Items:syntactic:d4a61b80a26f,concrete:4731369e59f6
    SemanticOwner=Scope:function_definition:First;SyntaxPath=Interior:class_specifier~Interior:class_specifier:Values>body:Interior:field_declaration_list>Scope:function_definition~Scope:function_definition:First>body:Interior:compound_statement>Interior:expression_statement>Interior:call_expression>arguments:Interior:argument_list>Interior:string_literal
Instance=owner-correlated-cpp-values;Status=resolved;Reason=expected-produced;EditKey=s8l3NWKE7VWX1p3iK6q6PdcbYv4dSlObw2VlupG7ppw=;Occurrences=2
  Occurrence=find/source/old;Range=3:26-3:33;EditKey=s8l3NWKE7VWX1p3iK6q6PdcbYv4dSlObw2VlupG7ppw=;FactId=f90fdc4de28b436481fc
    Shapes=Language:cpp;Items:syntactic:d4a61b80a26f,concrete:a8ae1cc953be
    SemanticOwner=Scope:function_definition:Second;SyntaxPath=Interior:class_specifier~Interior:class_specifier:Values>body:Interior:field_declaration_list>Scope:function_definition~Scope:function_definition:Second>body:Interior:compound_statement>Interior:expression_statement>Interior:call_expression>arguments:Interior:argument_list>Interior:string_literal
  Occurrence=ensure/target/new;Range=3:26-3:31;EditKey=s8l3NWKE7VWX1p3iK6q6PdcbYv4dSlObw2VlupG7ppw=;FactId=f33ee8fe511ba3e323f4
    Shapes=Language:cpp;Items:syntactic:d4a61b80a26f,concrete:4731369e59f6
    SemanticOwner=Scope:function_definition:Second;SyntaxPath=Interior:class_specifier~Interior:class_specifier:Values>body:Interior:field_declaration_list>Scope:function_definition~Scope:function_definition:Second>body:Interior:compound_statement>Interior:expression_statement>Interior:call_expression>arguments:Interior:argument_list>Interior:string_literal
```
# Aligned Python AST owners correlate multiple preserved targets in one region
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Correlate multiple preserved Python targets through aligned AST owners",
  "targetId": "worker",
  "path": "src/values.py",
  "changeType": "modified",
  "includeShapes": true,
  "includeSyntaxIdentity": true
}
```
## file src/values.py
```python
class Values(Base):
    def first(self): use("value")
    def second(self): use("value")
    def helper(self): use("value")
```
## diff change
```diff
diff --git a/src/values.py b/src/values.py
--- a/src/values.py
+++ b/src/values.py
@@ -1,3 +1,4 @@
-class Values:
-    def first(self): use("##value")
-    def second(self): use("##value")
+class Values(Base):
+    def first(self): use("value")
+    def second(self): use("value")
+    def helper(self): use("value")
```
## patterns
```json
[
  {
    "id": "owner-correlated-python-values",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove Python value prefixes",
    "description": "Python owner alignment resolves two targets without selecting the inserted helper.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=src/values.py
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:2,unresolved:0,unverified:0
PhysicalIdentity=find/old/2:27;SemanticOwner=Scope:class_definition:Values>Scope:function_definition:first;SyntaxPath=Scope:class_definition~Scope:class_definition:Values>body:Scope:block>Scope:function_definition~Scope:function_definition:first>body:Scope:block>Interior:call>arguments:Interior:argument_list>Interior:string
PhysicalIdentity=find/old/3:28;SemanticOwner=Scope:class_definition:Values>Scope:function_definition:second;SyntaxPath=Scope:class_definition~Scope:class_definition:Values>body:Scope:block>Scope:function_definition~Scope:function_definition:second>body:Scope:block>Interior:call>arguments:Interior:argument_list>Interior:string
PhysicalIdentity=ensure/new/2:27;SemanticOwner=Scope:class_definition:Values>Scope:function_definition:first;SyntaxPath=Scope:class_definition~Scope:class_definition:Values>body:Scope:block>Scope:function_definition~Scope:function_definition:first>body:Scope:block>Interior:call>arguments:Interior:argument_list>Interior:string
PhysicalIdentity=ensure/new/3:28;SemanticOwner=Scope:class_definition:Values>Scope:function_definition:second;SyntaxPath=Scope:class_definition~Scope:class_definition:Values>body:Scope:block>Scope:function_definition~Scope:function_definition:second>body:Scope:block>Interior:call>arguments:Interior:argument_list>Interior:string
Instance=owner-correlated-python-values;Status=resolved;Reason=expected-produced;EditKey=DKsKFgX2CD5NJmaRXhbTrMaFhgoOGL3i+ClgJSmukts=;Occurrences=2
  Occurrence=find/source/old;Range=2:27-2:34;EditKey=DKsKFgX2CD5NJmaRXhbTrMaFhgoOGL3i+ClgJSmukts=;FactId=3c424151246f7ba0ecde
    Shapes=Language:python;Items:syntactic:4269df065ca9,concrete:b3dfb9cc24e6
    SemanticOwner=Scope:class_definition:Values>Scope:function_definition:first;SyntaxPath=Scope:class_definition~Scope:class_definition:Values>body:Scope:block>Scope:function_definition~Scope:function_definition:first>body:Scope:block>Interior:call>arguments:Interior:argument_list>Interior:string
  Occurrence=ensure/target/new;Range=2:27-2:32;EditKey=DKsKFgX2CD5NJmaRXhbTrMaFhgoOGL3i+ClgJSmukts=;FactId=none
    Shapes=Language:python;Items:syntactic:4269df065ca9,concrete:25e68ce222ec
    SemanticOwner=Scope:class_definition:Values>Scope:function_definition:first;SyntaxPath=Scope:class_definition~Scope:class_definition:Values>body:Scope:block>Scope:function_definition~Scope:function_definition:first>body:Scope:block>Interior:call>arguments:Interior:argument_list>Interior:string
Instance=owner-correlated-python-values;Status=resolved;Reason=expected-produced;EditKey=DKsKFgX2CD5NJmaRXhbTrMaFhgoOGL3i+ClgJSmukts=;Occurrences=2
  Occurrence=find/source/old;Range=3:28-3:35;EditKey=DKsKFgX2CD5NJmaRXhbTrMaFhgoOGL3i+ClgJSmukts=;FactId=73653acf275045787dac
    Shapes=Language:python;Items:syntactic:4269df065ca9,concrete:b3dfb9cc24e6
    SemanticOwner=Scope:class_definition:Values>Scope:function_definition:second;SyntaxPath=Scope:class_definition~Scope:class_definition:Values>body:Scope:block>Scope:function_definition~Scope:function_definition:second>body:Scope:block>Interior:call>arguments:Interior:argument_list>Interior:string
  Occurrence=ensure/target/new;Range=3:28-3:33;EditKey=DKsKFgX2CD5NJmaRXhbTrMaFhgoOGL3i+ClgJSmukts=;FactId=8d34a90f6b96dfe93d4f
    Shapes=Language:python;Items:syntactic:4269df065ca9,concrete:25e68ce222ec
    SemanticOwner=Scope:class_definition:Values>Scope:function_definition:second;SyntaxPath=Scope:class_definition~Scope:class_definition:Values>body:Scope:block>Scope:function_definition~Scope:function_definition:second>body:Scope:block>Interior:call>arguments:Interior:argument_list>Interior:string
```
# Aligned Rust AST owners correlate multiple preserved targets in one region
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Correlate multiple preserved Rust targets through aligned AST owners",
  "targetId": "worker",
  "path": "src/values.rs",
  "changeType": "modified",
  "includeShapes": true,
  "includeSyntaxIdentity": true
}
```
## file src/values.rs
```rust
impl Values {
    fn first(&self) { consume("value"); }
    fn second(&self) { consume("value"); }
    fn helper(&self) { consume("value"); }
} // Values
```
## diff change
```diff
diff --git a/src/values.rs b/src/values.rs
--- a/src/values.rs
+++ b/src/values.rs
@@ -1,4 +1,5 @@
 impl Values {
-    fn first(&self) { consume("##value"); }
-    fn second(&self) { consume("##value"); }
-}
+    fn first(&self) { consume("value"); }
+    fn second(&self) { consume("value"); }
+    fn helper(&self) { consume("value"); }
+} // Values
```
## patterns
```json
[
  {
    "id": "owner-correlated-rust-values",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove Rust value prefixes",
    "description": "Rust owner alignment resolves two targets without selecting the inserted helper.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=src/values.rs
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:2,unresolved:0,unverified:0
PhysicalIdentity=find/old/2:32;SemanticOwner=Scope:function_item:first;SyntaxPath=Scope:impl_item>body:Interior:declaration_list>Scope:function_item~Scope:function_item:first>body:Scope:block>Interior:expression_statement>Interior:call_expression>arguments:Interior:arguments>Interior:string_literal
PhysicalIdentity=find/old/3:33;SemanticOwner=Scope:function_item:second;SyntaxPath=Scope:impl_item>body:Interior:declaration_list>Scope:function_item~Scope:function_item:second>body:Scope:block>Interior:expression_statement>Interior:call_expression>arguments:Interior:arguments>Interior:string_literal
PhysicalIdentity=ensure/new/2:32;SemanticOwner=Scope:function_item:first;SyntaxPath=Scope:impl_item>body:Interior:declaration_list>Scope:function_item~Scope:function_item:first>body:Scope:block>Interior:expression_statement>Interior:call_expression>arguments:Interior:arguments>Interior:string_literal
PhysicalIdentity=ensure/new/3:33;SemanticOwner=Scope:function_item:second;SyntaxPath=Scope:impl_item>body:Interior:declaration_list>Scope:function_item~Scope:function_item:second>body:Scope:block>Interior:expression_statement>Interior:call_expression>arguments:Interior:arguments>Interior:string_literal
Instance=owner-correlated-rust-values;Status=resolved;Reason=expected-produced;EditKey=5Sd1hrKghEaOWgVbXBmthsqSb8HTSZHCUlq91NS1cKk=;Occurrences=2
  Occurrence=find/source/old;Range=2:32-2:39;EditKey=5Sd1hrKghEaOWgVbXBmthsqSb8HTSZHCUlq91NS1cKk=;FactId=e910af09d23a71b856b2
    Shapes=Language:rust;Items:syntactic:5bafc9aa22be,concrete:3057c345d0da
    SemanticOwner=Scope:function_item:first;SyntaxPath=Scope:impl_item>body:Interior:declaration_list>Scope:function_item~Scope:function_item:first>body:Scope:block>Interior:expression_statement>Interior:call_expression>arguments:Interior:arguments>Interior:string_literal
  Occurrence=ensure/target/new;Range=2:32-2:37;EditKey=5Sd1hrKghEaOWgVbXBmthsqSb8HTSZHCUlq91NS1cKk=;FactId=none
    Shapes=Language:rust;Items:syntactic:5bafc9aa22be,concrete:ccaaa7966e47
    SemanticOwner=Scope:function_item:first;SyntaxPath=Scope:impl_item>body:Interior:declaration_list>Scope:function_item~Scope:function_item:first>body:Scope:block>Interior:expression_statement>Interior:call_expression>arguments:Interior:arguments>Interior:string_literal
Instance=owner-correlated-rust-values;Status=resolved;Reason=expected-produced;EditKey=5Sd1hrKghEaOWgVbXBmthsqSb8HTSZHCUlq91NS1cKk=;Occurrences=2
  Occurrence=find/source/old;Range=3:33-3:40;EditKey=5Sd1hrKghEaOWgVbXBmthsqSb8HTSZHCUlq91NS1cKk=;FactId=936043aa4f788b988bf7
    Shapes=Language:rust;Items:syntactic:5bafc9aa22be,concrete:3057c345d0da
    SemanticOwner=Scope:function_item:second;SyntaxPath=Scope:impl_item>body:Interior:declaration_list>Scope:function_item~Scope:function_item:second>body:Scope:block>Interior:expression_statement>Interior:call_expression>arguments:Interior:arguments>Interior:string_literal
  Occurrence=ensure/target/new;Range=3:33-3:38;EditKey=5Sd1hrKghEaOWgVbXBmthsqSb8HTSZHCUlq91NS1cKk=;FactId=none
    Shapes=Language:rust;Items:syntactic:5bafc9aa22be,concrete:ccaaa7966e47
    SemanticOwner=Scope:function_item:second;SyntaxPath=Scope:impl_item>body:Interior:declaration_list>Scope:function_item~Scope:function_item:second>body:Scope:block>Interior:expression_statement>Interior:call_expression>arguments:Interior:arguments>Interior:string_literal
```
# Aligned TypeScript AST owners correlate multiple preserved targets in one region
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Correlate multiple preserved TypeScript targets through aligned AST owners",
  "targetId": "worker",
  "path": "src/values.ts",
  "changeType": "modified",
  "includeShapes": true,
  "includeSyntaxIdentity": true
}
```
## file src/values.ts
```typescript
export class Values {
    first() { useValue("value"); }
    second() { useValue("value"); }
    helper() { useValue("value"); }
}
```
## diff change
```diff
diff --git a/src/values.ts b/src/values.ts
--- a/src/values.ts
+++ b/src/values.ts
@@ -1,4 +1,5 @@
-class Values {
-    first() { useValue("##value"); }
-    second() { useValue("##value"); }
+export class Values {
+    first() { useValue("value"); }
+    second() { useValue("value"); }
+    helper() { useValue("value"); }
 }
```
## patterns
```json
[
  {
    "id": "owner-correlated-typescript-values",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove TypeScript value prefixes",
    "description": "TypeScript owner alignment resolves two targets without selecting the inserted helper.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=src/values.ts
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:2,unresolved:0,unverified:0
PhysicalIdentity=find/old/2:25;SemanticOwner=Scope:class_declaration:Values>Scope:method_definition:first;SyntaxPath=none
PhysicalIdentity=find/old/3:26;SemanticOwner=Scope:class_declaration:Values>Scope:method_definition:second;SyntaxPath=none
PhysicalIdentity=ensure/new/2:25;SemanticOwner=Scope:class_declaration:Values>Scope:method_definition:first;SyntaxPath=none
PhysicalIdentity=ensure/new/3:26;SemanticOwner=Scope:class_declaration:Values>Scope:method_definition:second;SyntaxPath=none
Instance=owner-correlated-typescript-values;Status=resolved;Reason=expected-produced;EditKey=f8UCMc0AsMDbGugSkF15478jC21hLPm+0JSR4blmngw=;Occurrences=2
  Occurrence=find/source/old;Range=2:25-2:32;EditKey=f8UCMc0AsMDbGugSkF15478jC21hLPm+0JSR4blmngw=;FactId=07311b4c1dc57f15c5a4
    Shapes=Language:typescript;Items:syntactic:d3115ad415b9,concrete:5e6732cab138
    SemanticOwner=Scope:class_declaration:Values>Scope:method_definition:first;SyntaxPath=none
  Occurrence=ensure/target/new;Range=2:25-2:30;EditKey=f8UCMc0AsMDbGugSkF15478jC21hLPm+0JSR4blmngw=;FactId=none
    Shapes=Language:typescript;Items:syntactic:d3115ad415b9,concrete:7f821bbfcd4a
    SemanticOwner=Scope:class_declaration:Values>Scope:method_definition:first;SyntaxPath=none
Instance=owner-correlated-typescript-values;Status=resolved;Reason=expected-produced;EditKey=f8UCMc0AsMDbGugSkF15478jC21hLPm+0JSR4blmngw=;Occurrences=2
  Occurrence=find/source/old;Range=3:26-3:33;EditKey=f8UCMc0AsMDbGugSkF15478jC21hLPm+0JSR4blmngw=;FactId=654b1b9e3c84b0e9a9fb
    Shapes=Language:typescript;Items:syntactic:d3115ad415b9,concrete:5e6732cab138
    SemanticOwner=Scope:class_declaration:Values>Scope:method_definition:second;SyntaxPath=none
  Occurrence=ensure/target/new;Range=3:26-3:31;EditKey=f8UCMc0AsMDbGugSkF15478jC21hLPm+0JSR4blmngw=;FactId=64073a8eb1ff6baadbdb
    Shapes=Language:typescript;Items:syntactic:d3115ad415b9,concrete:7f821bbfcd4a
    SemanticOwner=Scope:class_declaration:Values>Scope:method_definition:second;SyntaxPath=none
```
# Ambiguous preserved target forms stay unverified
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Ambiguous preserved target forms stay unverified",
  "targetId": "worker",
  "path": "src/Values.cs",
  "changeType": "modified"
}
```
## file src/Values.cs
```csharp
class Values
{
    const string Text = "value value";
}
```
## diff change
```diff
diff --git a/src/Values.cs b/src/Values.cs
--- a/src/Values.cs
+++ b/src/Values.cs
@@ -1,4 +1,4 @@
 class Values
 {
-    const string Text = "##value value";
+    const string Text = "value value";
 }
```
## patterns
```json
[
  {
    "id": "ambiguous-preserved-value",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove value prefix",
    "description": "The source cannot choose between identical preserved target forms.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=src/Values.cs
Regions=1
Instances=1
OccurrenceReferences=1
PhysicalOccurrences=3
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:0,unverified:1
Instance=ambiguous-preserved-value;Status=unverified;Reason=ambiguous-attribution;EditKey=A81P20UF8bpS9Q1Jd/+QcwCRPGKvEMBpXCcPywvwqH4=;Occurrences=1
  Occurrence=find/source/old;Range=3:26-3:33;EditKey=A81P20UF8bpS9Q1Jd/+QcwCRPGKvEMBpXCcPywvwqH4=;FactId=e0d42aabaad37e90015a
```
# Authored multiline regex intersects an added changed line
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Authored multiline regex intersects an added changed line",
  "targetId": "worker",
  "path": "src/Worker.cs",
  "changeType": "modified"
}
```
## file src/Worker.cs
```csharp
class Worker
{
    void Run()
    {
        Existing();
        Added();
    }
}
```
## diff change
```diff
diff --git a/src/Worker.cs b/src/Worker.cs
--- a/src/Worker.cs
+++ b/src/Worker.cs
@@ -3,5 +3,6 @@ class Worker
     void Run()
     {
         Existing();
+        Added();
     }
 }
```
## patterns
```json
[
  {
    "id": "multiline-ensure",
    "patternRole": "expected-pattern",
    "operation": "insert",
    "title": "Add paired call",
    "description": "Match a multiline final state that intersects the added line.",
    "globs": ["src/*.cs"],
    "ensure": {
      "kind": "regex",
      "pattern": "Existing\\(\\);\\s*Added\\(\\);",
      "example": "Existing();\nAdded();"
    }
  }
]
```
## expected
```text
File=src/Worker.cs
Regions=1
Instances=1
OccurrenceReferences=1
PhysicalOccurrences=1
PairedTargetDoubleBookings=0
Statuses=resolved:1,unresolved:0,unverified:0
Instance=multiline-ensure;Status=resolved;Reason=expected-produced;EditKey=IMBHOPXLpErtyQBoRpB6pQeU9bJq1iit+Nm1Dl5rRqY=;Occurrences=1
  Occurrence=ensure/target/new;Range=5:9-6:17;EditKey=IMBHOPXLpErtyQBoRpB6pQeU9bJq1iit+Nm1Dl5rRqY=;FactId=730180eb41870a808d07
```
# C owners retain exact replacement correlation
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Preserve exact replacement correlation in C",
  "targetId": "worker",
  "path": "src/value.c",
  "changeType": "modified"
}
```
## file src/value.c
```c
void run(void)
{
    use("value");
}
```
## diff change
```diff
diff --git a/src/value.c b/src/value.c
--- a/src/value.c
+++ b/src/value.c
@@ -1,4 +1,4 @@
 void run(void)
 {
-    use("##value");
+    use("value");
 }
```
## patterns
```json
[
  {
    "id": "c-value-prefix",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove C value prefix",
    "description": "C syntax owners continue to correlate a unique replacement.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=src/value.c
Regions=1
Instances=1
OccurrenceReferences=2
PhysicalOccurrences=2
PairedTargetDoubleBookings=0
Statuses=resolved:1,unresolved:0,unverified:0
Instance=c-value-prefix;Status=resolved;Reason=expected-produced;EditKey=S0WIKEFmrud5Zp+2FutZ7XZgs+87ILK1hXZXzbAFl2I=;Occurrences=2
  Occurrence=find/source/old;Range=3:10-3:17;EditKey=S0WIKEFmrud5Zp+2FutZ7XZgs+87ILK1hXZXzbAFl2I=;FactId=67dfb7da1587a1225941
  Occurrence=ensure/target/new;Range=3:10-3:15;EditKey=S0WIKEFmrud5Zp+2FutZ7XZgs+87ILK1hXZXzbAFl2I=;FactId=none
```
# Changed JSON discriminator values stay ambiguous
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Reject changed discriminator values",
  "targetId": "config",
  "path": "config/routes.json",
  "changeType": "modified"
}
```
## file config/routes.json
```json
{"routes":[{"handler":"value","rank":3},{"handler":"value","rank":4}]}
```
## diff change
```diff
diff --git a/config/routes.json b/config/routes.json
--- a/config/routes.json
+++ b/config/routes.json
@@ -1 +1 @@
-{"routes":[{"handler":"##value","rank":2},{"handler":"##value","rank":1}]}
+{"routes":[{"handler":"value","rank":3},{"handler":"value","rank":4}]}
```
## patterns
```json
[
  {
    "id": "changed-json-discriminators",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Reject changed route identities",
    "description": "Changed rank fields cannot establish correspondence between anonymous objects.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=config/routes.json
Regions=1
Instances=2
OccurrenceReferences=2
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:0,unverified:2
Instance=changed-json-discriminators;Status=unverified;Reason=ambiguous-attribution;EditKey=P5D05WU+R2fd5H3neRxNEvdPmAU1RlaabTzdRHzTjIc=;Occurrences=1
  Occurrence=find/source/old;Range=1:24-1:31;EditKey=P5D05WU+R2fd5H3neRxNEvdPmAU1RlaabTzdRHzTjIc=;FactId=96236af8d7f76e681b94
Instance=changed-json-discriminators;Status=unverified;Reason=ambiguous-attribution;EditKey=P5D05WU+R2fd5H3neRxNEvdPmAU1RlaabTzdRHzTjIc=;Occurrences=1
  Occurrence=find/source/old;Range=1:55-1:62;EditKey=P5D05WU+R2fd5H3neRxNEvdPmAU1RlaabTzdRHzTjIc=;FactId=9263712c42eb1f3d6645
```
# Changed nested JSON fingerprints stay ambiguous
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Reject changed nested identity fingerprints",
  "targetId": "config",
  "path": "config/routes.json",
  "changeType": "modified"
}
```
## file config/routes.json
```json
{"routes":[{"identity":{"tenant":"commerce","region":"apac"},"handler":"value"},{"identity":{"tenant":"commerce","region":"emea"},"handler":"value"}]}
```
## diff change
```diff
diff --git a/config/routes.json b/config/routes.json
--- a/config/routes.json
+++ b/config/routes.json
@@ -1 +1 @@
-{"routes":[{"identity":{"tenant":"commerce","region":"us"},"handler":"##value"},{"identity":{"tenant":"commerce","region":"eu"},"handler":"##value"}]}
+{"routes":[{"identity":{"tenant":"commerce","region":"apac"},"handler":"value"},{"identity":{"tenant":"commerce","region":"emea"},"handler":"value"}]}
```
## patterns
```json
[
  {
    "id": "changed-nested-json-routes",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Reject changed nested route identities",
    "description": "Changed nested region values cannot establish correspondence between anonymous objects.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=config/routes.json
Regions=1
Instances=2
OccurrenceReferences=2
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:0,unverified:2
Instance=changed-nested-json-routes;Status=unverified;Reason=ambiguous-attribution;EditKey=ABUQn7JN6eL1WLtHG27LUIBdV5xFNpCydrxEI1mK520=;Occurrences=1
  Occurrence=find/source/old;Range=1:71-1:78;EditKey=ABUQn7JN6eL1WLtHG27LUIBdV5xFNpCydrxEI1mK520=;FactId=03d39d4b72acf73daa7b
Instance=changed-nested-json-routes;Status=unverified;Reason=ambiguous-attribution;EditKey=ABUQn7JN6eL1WLtHG27LUIBdV5xFNpCydrxEI1mK520=;Occurrences=1
  Occurrence=find/source/old;Range=1:140-1:147;EditKey=ABUQn7JN6eL1WLtHG27LUIBdV5xFNpCydrxEI1mK520=;FactId=f644fdd37b9529855d94
```
# Composite JSON scalar combinations align reordered siblings
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Align anonymous objects only through a unique combination of stable fields",
  "targetId": "config",
  "path": "config/routes.json",
  "changeType": "modified"
}
```
## file config/routes.json
```json
{"routes":[{"region":"eu","tier":"secondary","handler":"value"},{"region":"us","tier":"primary","handler":"value"},{"region":"eu","tier":"primary","handler":"value"},{"region":"us","tier":"secondary","handler":"value"}]}
```
## diff change
```diff
diff --git a/config/routes.json b/config/routes.json
--- a/config/routes.json
+++ b/config/routes.json
@@ -1 +1 @@
-{"routes":[{"region":"us","tier":"primary","handler":"##value"},{"region":"us","tier":"secondary","handler":"##value"},{"region":"eu","tier":"primary","handler":"##value"},{"region":"eu","tier":"secondary","handler":"##value"}]}
+{"routes":[{"region":"eu","tier":"secondary","handler":"value"},{"region":"us","tier":"primary","handler":"value"},{"region":"eu","tier":"primary","handler":"value"},{"region":"us","tier":"secondary","handler":"value"}]}
```
## patterns
```json
[
  {
    "id": "composite-json-routes",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove route value prefixes",
    "description": "Region and tier are each duplicated, but their unchanged combination uniquely identifies every reordered route.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=config/routes.json
Regions=1
Instances=4
OccurrenceReferences=8
PhysicalOccurrences=8
PairedTargetDoubleBookings=0
Statuses=resolved:4,unresolved:0,unverified:0
Instance=composite-json-routes;Status=resolved;Reason=expected-produced;EditKey=89tTYqklKjTcwDMg4xbdBZfJ/w4z06aNjXTrKgBThIg=;Occurrences=2
  Occurrence=find/source/old;Range=1:55-1:62;EditKey=89tTYqklKjTcwDMg4xbdBZfJ/w4z06aNjXTrKgBThIg=;FactId=5b5dd40f0d2910182183
  Occurrence=ensure/target/new;Range=1:108-1:113;EditKey=89tTYqklKjTcwDMg4xbdBZfJ/w4z06aNjXTrKgBThIg=;FactId=none
Instance=composite-json-routes;Status=resolved;Reason=expected-produced;EditKey=89tTYqklKjTcwDMg4xbdBZfJ/w4z06aNjXTrKgBThIg=;Occurrences=2
  Occurrence=find/source/old;Range=1:110-1:117;EditKey=89tTYqklKjTcwDMg4xbdBZfJ/w4z06aNjXTrKgBThIg=;FactId=e72f42faebfba632d1d4
  Occurrence=ensure/target/new;Range=1:212-1:217;EditKey=89tTYqklKjTcwDMg4xbdBZfJ/w4z06aNjXTrKgBThIg=;FactId=none
Instance=composite-json-routes;Status=resolved;Reason=expected-produced;EditKey=89tTYqklKjTcwDMg4xbdBZfJ/w4z06aNjXTrKgBThIg=;Occurrences=2
  Occurrence=find/source/old;Range=1:163-1:170;EditKey=89tTYqklKjTcwDMg4xbdBZfJ/w4z06aNjXTrKgBThIg=;FactId=117acd4b4b402c2b99eb
  Occurrence=ensure/target/new;Range=1:159-1:164;EditKey=89tTYqklKjTcwDMg4xbdBZfJ/w4z06aNjXTrKgBThIg=;FactId=none
Instance=composite-json-routes;Status=resolved;Reason=expected-produced;EditKey=89tTYqklKjTcwDMg4xbdBZfJ/w4z06aNjXTrKgBThIg=;Occurrences=2
  Occurrence=find/source/old;Range=1:218-1:225;EditKey=89tTYqklKjTcwDMg4xbdBZfJ/w4z06aNjXTrKgBThIg=;FactId=507a4f23f52ee8d1020a
  Occurrence=ensure/target/new;Range=1:57-1:62;EditKey=89tTYqklKjTcwDMg4xbdBZfJ/w4z06aNjXTrKgBThIg=;FactId=none
```
# Conflicting known owners reject a nearby target
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Reject a target that belongs to a different known owner",
  "targetId": "worker",
  "path": "src/Routes.cs",
  "changeType": "modified",
  "factTopology": "coalesce-replacement-facts"
}
```
## file src/Routes.cs
```csharp
class Routes { void First() => Use("gone"); void Second() => Use("new"); }
```
## diff change
```diff
diff --git a/src/Routes.cs b/src/Routes.cs
--- a/src/Routes.cs
+++ b/src/Routes.cs
@@ -1 +1 @@
-class Routes { void First() => Use("old"); void Second() => Use("keep"); }
+class Routes { void First() => Use("gone"); void Second() => Use("new"); }
```
## patterns
```json
[
  {
    "id": "conflicting-owner-target",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Keep replacements inside one owner",
    "description": "A nearby target in another method cannot satisfy the source replacement.",
    "find": {
      "kind": "exact",
      "pattern": "old"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "new"
    }
  }
]
```
## expected
```text
File=src/Routes.cs
Regions=1
Instances=1
OccurrenceReferences=1
PhysicalOccurrences=1
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:1,unverified:0
Instance=conflicting-owner-target;Status=unresolved;Reason=expected-missing;EditKey=92A/+TNhZDJXaUohnjB63bKx8K4rPhHY8eWkDq26zic=;Occurrences=1
  Occurrence=find/source/old;Range=1:37-1:40;EditKey=92A/+TNhZDJXaUohnjB63bKx8K4rPhHY8eWkDq26zic=;FactId=64e420b9e69391b7f50c-coalesced
```
# Conflicting shared JSON fields cancel correlation
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Reject shared fields that imply opposite sibling mappings",
  "targetId": "config",
  "path": "config/routes.json",
  "changeType": "modified"
}
```
## file config/routes.json
```json
{"routes":[{"region":"us","tier":"secondary","handler":"value"},{"region":"eu","tier":"primary","handler":"value"}]}
```
## diff change
```diff
diff --git a/config/routes.json b/config/routes.json
--- a/config/routes.json
+++ b/config/routes.json
@@ -1 +1 @@
-{"routes":[{"region":"us","tier":"primary","handler":"##value"},{"region":"eu","tier":"secondary","handler":"##value"}]}
+{"routes":[{"region":"us","tier":"secondary","handler":"value"},{"region":"eu","tier":"primary","handler":"value"}]}
```
## patterns
```json
[
  {
    "id": "conflicting-json-routes",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Reject conflicting route identities",
    "description": "Region and tier imply opposite mappings, so neither may establish correspondence.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=config/routes.json
Regions=1
Instances=2
OccurrenceReferences=2
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:0,unverified:2
Instance=conflicting-json-routes;Status=unverified;Reason=ambiguous-attribution;EditKey=mUYcMZbCGL7A9jTjngkW32b0fWCAUf4pcNQH7rYjBog=;Occurrences=1
  Occurrence=find/source/old;Range=1:55-1:62;EditKey=mUYcMZbCGL7A9jTjngkW32b0fWCAUf4pcNQH7rYjBog=;FactId=a8cd63aa276776546f0b
Instance=conflicting-json-routes;Status=unverified;Reason=ambiguous-attribution;EditKey=mUYcMZbCGL7A9jTjngkW32b0fWCAUf4pcNQH7rYjBog=;Occurrences=1
  Occurrence=find/source/old;Range=1:110-1:117;EditKey=mUYcMZbCGL7A9jTjngkW32b0fWCAUf4pcNQH7rYjBog=;FactId=61b99fa4a06aa9b34c03
```
# Conservative replacement precedence keeps remaining source unresolved
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Conservative replacement precedence keeps remaining source unresolved",
  "targetId": "worker",
  "path": "src/Worker.cs",
  "changeType": "modified"
}
```
## file src/Worker.cs
```csharp
class Worker
{
    void Run() { OldCall(2); NewCall(); }
}
```
## diff change
```diff
diff --git a/src/Worker.cs b/src/Worker.cs
--- a/src/Worker.cs
+++ b/src/Worker.cs
@@ -1,4 +1,4 @@
 class Worker
 {
-    void Run() { OldCall(1); }
+    void Run() { OldCall(2); NewCall(); }
 }
```
## patterns
```json
[
  {
    "id": "conservative-replacement",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Replace old call conservatively",
    "description": "A produced target cannot resolve an edit while the source remains.",
    "globs": ["src/*.cs"],
    "find": {
      "kind": "regex",
      "pattern": "OldCall\\([^)]+\\);",
      "example": "OldCall(value);"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "NewCall();"
    }
  }
]
```
## expected
```text
File=src/Worker.cs
Regions=1
Instances=1
OccurrenceReferences=2
PhysicalOccurrences=2
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:1,unverified:0
Instance=conservative-replacement;Status=unresolved;Reason=source-remains;EditKey=Ew+dyDq7pFWSmbJugmSC4AApJzg5yuo8hfhm11EICio=;Occurrences=2
  Occurrence=find/source/old;Range=3:18-3:29;EditKey=Ew+dyDq7pFWSmbJugmSC4AApJzg5yuo8hfhm11EICio=;FactId=e65c4b7375c37cb65d01
  Occurrence=find/source/new;Range=3:18-3:29;EditKey=Ew+dyDq7pFWSmbJugmSC4AApJzg5yuo8hfhm11EICio=;FactId=50aa68a7980949a2fc04
```
# Deeply nested JSON fingerprints align reordered siblings
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Align anonymous objects through deeply nested stable identity fields",
  "targetId": "config",
  "path": "config/routes.json",
  "changeType": "modified"
}
```
## file config/routes.json
```json
{"routes":[{"identity":{"location":{"tenant":"commerce","region":"eu"}},"handler":"value"},{"identity":{"location":{"tenant":"commerce","region":"us"}},"handler":"value"}]}
```
## diff change
```diff
diff --git a/config/routes.json b/config/routes.json
--- a/config/routes.json
+++ b/config/routes.json
@@ -1 +1 @@
-{"routes":[{"identity":{"location":{"tenant":"commerce","region":"us"}},"handler":"##value"},{"identity":{"location":{"tenant":"commerce","region":"eu"}},"handler":"##value"}]}
+{"routes":[{"identity":{"location":{"tenant":"commerce","region":"eu"}},"handler":"value"},{"identity":{"location":{"tenant":"commerce","region":"us"}},"handler":"value"}]}
```
## patterns
```json
[
  {
    "id": "deep-nested-json-routes",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove route value prefixes",
    "description": "Nested structural-path hashing remains stable beyond one wrapper level.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=config/routes.json
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:2,unresolved:0,unverified:0
Instance=deep-nested-json-routes;Status=resolved;Reason=expected-produced;EditKey=iDachqx90clDQ124p2cGD5rkGP10bsu0Kq1a5jb78l0=;Occurrences=2
  Occurrence=find/source/old;Range=1:84-1:91;EditKey=iDachqx90clDQ124p2cGD5rkGP10bsu0Kq1a5jb78l0=;FactId=aab6aa1ced1ccebc560f
  Occurrence=ensure/target/new;Range=1:164-1:169;EditKey=iDachqx90clDQ124p2cGD5rkGP10bsu0Kq1a5jb78l0=;FactId=8eb0173725b3f663a59d
Instance=deep-nested-json-routes;Status=resolved;Reason=expected-produced;EditKey=iDachqx90clDQ124p2cGD5rkGP10bsu0Kq1a5jb78l0=;Occurrences=2
  Occurrence=find/source/old;Range=1:166-1:173;EditKey=iDachqx90clDQ124p2cGD5rkGP10bsu0Kq1a5jb78l0=;FactId=f0b076b6893bd5f17e2d
  Occurrence=ensure/target/new;Range=1:84-1:89;EditKey=iDachqx90clDQ124p2cGD5rkGP10bsu0Kq1a5jb78l0=;FactId=1a9f8ec397f07f018e17
```
# Deletion resolves when the source form is removed
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Deletion resolves when the source form is removed",
  "targetId": "worker",
  "path": "src/Legacy.cs",
  "changeType": "deleted"
}
```
## file src/Legacy.cs
```csharp
class Legacy
{
    void Run() => OldCall();
}
```
## diff change
```diff
diff --git a/src/Legacy.cs b/src/Legacy.cs
deleted file mode 100644
--- a/src/Legacy.cs
+++ /dev/null
@@ -1,4 +0,0 @@
-class Legacy
-{
-    void Run() => OldCall();
-}
```
## patterns
```json
[
  {
    "id": "delete-call",
    "patternRole": "expected-pattern",
    "operation": "delete",
    "title": "Delete legacy call",
    "description": "Remove the legacy invocation.",
    "globs": ["src/*.cs"],
    "find": {
      "kind": "exact",
      "pattern": "OldCall();"
    }
  }
]
```
## expected
```text
File=src/Legacy.cs
Regions=1
Instances=1
OccurrenceReferences=1
PhysicalOccurrences=1
PairedTargetDoubleBookings=0
Statuses=resolved:1,unresolved:0,unverified:0
Instance=delete-call;Status=resolved;Reason=source-removed;EditKey=43H+BPqvai0bzJLYGFaSNodWTTPkHCKCCzF9uX3Skms=;Occurrences=1
  Occurrence=find/source/old;Range=3:19-3:29;EditKey=43H+BPqvai0bzJLYGFaSNodWTTPkHCKCCzF9uX3Skms=;FactId=7c401dd157258db2245f
```
# Disjoint replacements without shared identities stay ambiguous
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Reject ordinal-only pairing for disjoint replacements",
  "targetId": "worker",
  "path": "src/Worker.cs",
  "changeType": "modified"
}
```
## file src/Worker.cs
```csharp
class Worker
{
    void First() => NewCall();
    void Second() => NewCall();
}
```
## diff change
```diff
diff --git a/src/Worker.cs b/src/Worker.cs
--- a/src/Worker.cs
+++ b/src/Worker.cs
@@ -1,5 +1,5 @@
 class Worker
 {
-    const string First = "old";
-    const string Second = "old";
+    void First() => NewCall();
+    void Second() => NewCall();
 }
```
## patterns
```json
[
  {
    "id": "ordinal-pairing",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Reject ordinal-only disjoint replacements",
    "description": "Equal counts do not prove correspondence when facts and structural identities are disjoint.",
    "globs": ["src/*.cs"],
    "find": {
      "kind": "exact",
      "pattern": "old"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "NewCall();"
    }
  }
]
```
## expected
```text
File=src/Worker.cs
Regions=1
Instances=2
OccurrenceReferences=2
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:0,unverified:2
Instance=ordinal-pairing;Status=unverified;Reason=ambiguous-attribution;EditKey=LBPw7GXW+SxTByIcPvUJQRodwnJTadbu0WEWXNMIeyY=;Occurrences=1
  Occurrence=find/source/old;Range=3:27-3:30;EditKey=LBPw7GXW+SxTByIcPvUJQRodwnJTadbu0WEWXNMIeyY=;FactId=35a6c1f16b6737b7e87e
Instance=ordinal-pairing;Status=unverified;Reason=ambiguous-attribution;EditKey=LBPw7GXW+SxTByIcPvUJQRodwnJTadbu0WEWXNMIeyY=;Occurrences=1
  Occurrence=find/source/old;Range=4:28-4:31;EditKey=LBPw7GXW+SxTByIcPvUJQRodwnJTadbu0WEWXNMIeyY=;FactId=c60978698cfe503fae7b
```
# Duplicate anonymous structural paths stay ambiguous
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Reject duplicate anonymous object paths without unique facts",
  "targetId": "config",
  "path": "config/routes.json",
  "changeType": "modified"
}
```
## file config/routes.json
```json
{"routes":[{"handler":"value"},{"handler":"value"}]}
```
## diff change
```diff
diff --git a/config/routes.json b/config/routes.json
--- a/config/routes.json
+++ b/config/routes.json
@@ -1 +1 @@
-{"routes":[{"handler":"##value"},{"handler":"##value"}]}
+{"routes":[{"handler":"value"},{"handler":"value"}]}
```
## patterns
```json
[
  {
    "id": "duplicate-anonymous-routes",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove route value prefixes",
    "description": "Identical anonymous array objects remain ambiguous when neither facts nor structural paths distinguish them.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=config/routes.json
Regions=1
Instances=2
OccurrenceReferences=2
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:0,unverified:2
Instance=duplicate-anonymous-routes;Status=unverified;Reason=ambiguous-attribution;EditKey=qR8JqvKKR8oHg3DNESL/h4pEt7OLje7VTtUrKVcdA/8=;Occurrences=1
  Occurrence=find/source/old;Range=1:24-1:31;EditKey=qR8JqvKKR8oHg3DNESL/h4pEt7OLje7VTtUrKVcdA/8=;FactId=6254ec9719a572f48f3f
Instance=duplicate-anonymous-routes;Status=unverified;Reason=ambiguous-attribution;EditKey=qR8JqvKKR8oHg3DNESL/h4pEt7OLje7VTtUrKVcdA/8=;Occurrences=1
  Occurrence=find/source/old;Range=1:46-1:53;EditKey=qR8JqvKKR8oHg3DNESL/h4pEt7OLje7VTtUrKVcdA/8=;FactId=4ea09af2234ac5924ff3
```
# Duplicate C++ AST owners remain ambiguous within one region
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Keep duplicate C++ owner correlation ambiguous",
  "targetId": "worker",
  "path": "src/duplicates.hpp",
  "changeType": "modified"
}
```
## file src/duplicates.hpp
```cpp
#define DUPLICATE(x) x value
#define DUPLICATE(x) x value
```
## diff change
```diff
diff --git a/src/duplicates.hpp b/src/duplicates.hpp
--- a/src/duplicates.hpp
+++ b/src/duplicates.hpp
@@ -1,2 +1,2 @@
-#define DUPLICATE(x) x##value
-#define DUPLICATE(x) x##value
+#define DUPLICATE(x) x value
+#define DUPLICATE(x) x value
```
## patterns
```json
[
  {
    "id": "duplicate-cpp-owner-values",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove duplicate macro prefixes",
    "description": "Duplicate semantic owners stay ambiguous instead of being paired by line order.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=src/duplicates.hpp
Regions=1
Instances=2
OccurrenceReferences=2
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:0,unverified:2
Instance=duplicate-cpp-owner-values;Status=unverified;Reason=ambiguous-attribution;EditKey=uaHIRbCSaa7ghZXk/Fag/dBOUBYJNoBg7SgI7ONnRQY=;Occurrences=1
  Occurrence=find/source/old;Range=1:23-1:30;EditKey=uaHIRbCSaa7ghZXk/Fag/dBOUBYJNoBg7SgI7ONnRQY=;FactId=1dff2b02f1fe09c7c0eb
Instance=duplicate-cpp-owner-values;Status=unverified;Reason=ambiguous-attribution;EditKey=uaHIRbCSaa7ghZXk/Fag/dBOUBYJNoBg7SgI7ONnRQY=;Occurrences=1
  Occurrence=find/source/old;Range=2:23-2:30;EditKey=uaHIRbCSaa7ghZXk/Fag/dBOUBYJNoBg7SgI7ONnRQY=;FactId=b26184a5b79ab7af4372
```
# Duplicate composite JSON fingerprints stay ambiguous
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Reject duplicate composite discriminator signatures",
  "targetId": "config",
  "path": "config/routes.json",
  "changeType": "modified"
}
```
## file config/routes.json
```json
{"routes":[{"region":"us","tier":"primary","handler":"value"},{"region":"us","tier":"primary","handler":"value"}]}
```
## diff change
```diff
diff --git a/config/routes.json b/config/routes.json
--- a/config/routes.json
+++ b/config/routes.json
@@ -1 +1 @@
-{"routes":[{"region":"us","tier":"primary","handler":"##value"},{"region":"us","tier":"primary","handler":"##value"}]}
+{"routes":[{"region":"us","tier":"primary","handler":"value"},{"region":"us","tier":"primary","handler":"value"}]}
```
## patterns
```json
[
  {
    "id": "duplicate-composite-json-routes",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Reject duplicate route fingerprints",
    "description": "A repeated region and tier combination cannot distinguish anonymous siblings.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=config/routes.json
Regions=1
Instances=2
OccurrenceReferences=2
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:0,unverified:2
Instance=duplicate-composite-json-routes;Status=unverified;Reason=ambiguous-attribution;EditKey=Zadv9GZJCvGXWmrdo80QwNn8T+r+yyArUXVxnbSjuM0=;Occurrences=1
  Occurrence=find/source/old;Range=1:55-1:62;EditKey=Zadv9GZJCvGXWmrdo80QwNn8T+r+yyArUXVxnbSjuM0=;FactId=2b97bd76c6a8551bef65
Instance=duplicate-composite-json-routes;Status=unverified;Reason=ambiguous-attribution;EditKey=Zadv9GZJCvGXWmrdo80QwNn8T+r+yyArUXVxnbSjuM0=;Occurrences=1
  Occurrence=find/source/old;Range=1:108-1:115;EditKey=Zadv9GZJCvGXWmrdo80QwNn8T+r+yyArUXVxnbSjuM0=;FactId=265db5cebe81d0d6e066
```
# Duplicate edit attribution is unverified
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Duplicate edit attribution is unverified",
  "targetId": "worker",
  "path": "src/Worker.cs",
  "duplicateRegions": true,
  "duplicateEditKey": "edit-duplicate",
  "changeType": "modified"
}
```
## file src/Worker.cs
```csharp
class Worker
{
    void Run() => NewCall();
}
```
## diff change
```diff
diff --git a/src/Worker.cs b/src/Worker.cs
--- a/src/Worker.cs
+++ b/src/Worker.cs
@@ -1,3 +1,4 @@
 class Worker
 {
+    void Run() => NewCall();
 }
```
## patterns
```json
[
  {
    "id": "ambiguous-insert",
    "patternRole": "expected-pattern",
    "operation": "insert",
    "title": "Insert new call",
    "description": "Equal fact attribution cannot select an edit.",
    "ensure": {
      "kind": "exact",
      "pattern": "NewCall();"
    }
  }
]
```
## expected
```text
File=src/Worker.cs
Regions=2
Instances=1
OccurrenceReferences=1
PhysicalOccurrences=1
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:0,unverified:1
Instance=ambiguous-insert;Status=unverified;Reason=ambiguous-attribution;EditKey=none;Occurrences=1
  Occurrence=ensure/target/new;Range=3:19-3:29;EditKey=none;FactId=none
```
# Duplicate local names retain distinct aligned owner paths
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Correlate duplicate local names through their aligned methods",
  "targetId": "worker",
  "path": "src/Locals.cs",
  "changeType": "modified"
}
```
## file src/Locals.cs
```csharp
sealed class Locals {
    void First() { var result = "value"; Use(result); }
    void Second() { var result = "value"; Use(result); }
    void Helper() { var result = "value"; Use(result); }
}
```
## diff change
```diff
diff --git a/src/Locals.cs b/src/Locals.cs
--- a/src/Locals.cs
+++ b/src/Locals.cs
@@ -1,4 +1,5 @@
-class Locals {
-    void First() { var result = "##value"; Use(result); }
-    void Second() { var result = "##value"; Use(result); }
+sealed class Locals {
+    void First() { var result = "value"; Use(result); }
+    void Second() { var result = "value"; Use(result); }
+    void Helper() { var result = "value"; Use(result); }
 }
```
## patterns
```json
[
  {
    "id": "qualified-local-owner-values",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove prefixes from duplicate local names",
    "description": "Same-named locals remain distinct through their parent-qualified method owners.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=src/Locals.cs
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:2,unresolved:0,unverified:0
Instance=qualified-local-owner-values;Status=resolved;Reason=expected-produced;EditKey=FrUAFoWdExK0OypJ3Fi4oDd4UOsyt1pnnONufLW+3Bg=;Occurrences=2
  Occurrence=find/source/old;Range=2:34-2:41;EditKey=FrUAFoWdExK0OypJ3Fi4oDd4UOsyt1pnnONufLW+3Bg=;FactId=4d2fa42f00a1068c28fd
  Occurrence=ensure/target/new;Range=2:34-2:39;EditKey=FrUAFoWdExK0OypJ3Fi4oDd4UOsyt1pnnONufLW+3Bg=;FactId=none
Instance=qualified-local-owner-values;Status=resolved;Reason=expected-produced;EditKey=FrUAFoWdExK0OypJ3Fi4oDd4UOsyt1pnnONufLW+3Bg=;Occurrences=2
  Occurrence=find/source/old;Range=3:35-3:42;EditKey=FrUAFoWdExK0OypJ3Fi4oDd4UOsyt1pnnONufLW+3Bg=;FactId=3e6e7ce91c55e0da3813
  Occurrence=ensure/target/new;Range=3:35-3:40;EditKey=FrUAFoWdExK0OypJ3Fi4oDd4UOsyt1pnnONufLW+3Bg=;FactId=3774738e4317bd48e7ff
```
# Duplicate overloaded C# owners remain ambiguous within one region
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Keep overloaded C sharp owner correlation ambiguous",
  "targetId": "worker",
  "path": "src/Overloads.cs",
  "changeType": "modified"
}
```
## file src/Overloads.cs
```csharp
sealed class Overloads {
    void Run(int value) { Use("value"); }
    void Run(string value) { Use("value"); }
}
```
## diff change
```diff
diff --git a/src/Overloads.cs b/src/Overloads.cs
--- a/src/Overloads.cs
+++ b/src/Overloads.cs
@@ -1,4 +1,4 @@
-class Overloads {
-    void Run(int value) { Use("##value"); }
-    void Run(string value) { Use("##value"); }
+sealed class Overloads {
+    void Run(int value) { Use("value"); }
+    void Run(string value) { Use("value"); }
 }
```
## patterns
```json
[
  {
    "id": "overloaded-owner-values",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove overloaded method prefixes",
    "description": "Overloaded same-named owners stay ambiguous instead of being paired by line order.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=src/Overloads.cs
Regions=1
Instances=2
OccurrenceReferences=2
PhysicalOccurrences=6
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:0,unverified:2
Instance=overloaded-owner-values;Status=unverified;Reason=ambiguous-attribution;EditKey=87wWp16ZlmDXlq8p6hyWwmjFmtpYPS+xUyRNpirrp4M=;Occurrences=1
  Occurrence=find/source/old;Range=2:32-2:39;EditKey=87wWp16ZlmDXlq8p6hyWwmjFmtpYPS+xUyRNpirrp4M=;FactId=ab913a637501c8638613
Instance=overloaded-owner-values;Status=unverified;Reason=ambiguous-attribution;EditKey=87wWp16ZlmDXlq8p6hyWwmjFmtpYPS+xUyRNpirrp4M=;Occurrences=1
  Occurrence=find/source/old;Range=3:35-3:42;EditKey=87wWp16ZlmDXlq8p6hyWwmjFmtpYPS+xUyRNpirrp4M=;FactId=0f11cf3f709bbcb05703
```
# Ensure-only insertion resolves from added facts
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Ensure-only insertion resolves from added facts",
  "targetId": "worker",
  "path": "src/Worker.cs",
  "changeType": "modified"
}
```
## file src/Worker.cs
```csharp
class Worker
{
    void Run() => NewCall();
}
```
## diff change
```diff
diff --git a/src/Worker.cs b/src/Worker.cs
--- a/src/Worker.cs
+++ b/src/Worker.cs
@@ -1,3 +1,4 @@
 class Worker
 {
+    void Run() => NewCall();
 }
```
## patterns
```json
[
  {
    "id": "insert-call",
    "patternRole": "expected-pattern",
    "operation": "insert",
    "title": "Insert new call",
    "description": "Require the new invocation.",
    "globs": ["src/*.cs"],
    "ensure": {
      "kind": "exact",
      "pattern": "NewCall();"
    }
  }
]
```
## expected
```text
File=src/Worker.cs
Regions=1
Instances=1
OccurrenceReferences=1
PhysicalOccurrences=1
PairedTargetDoubleBookings=0
Statuses=resolved:1,unresolved:0,unverified:0
Instance=insert-call;Status=resolved;Reason=expected-produced;EditKey=tq0LI3YzBxrnHeaesk7Uu92sVbNWo9gMpeBXfUe3c6c=;Occurrences=1
  Occurrence=ensure/target/new;Range=3:19-3:29;EditKey=tq0LI3YzBxrnHeaesk7Uu92sVbNWo9gMpeBXfUe3c6c=;FactId=ba78fe9c0205c2d39a3e
```
# Exact replacement records UTF-16 coordinates, facts, and parser shapes
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Exact replacement records UTF-16 coordinates, facts, and parser shapes",
  "targetId": "worker",
  "path": "src/Worker.cs",
  "includeShapes": true,
  "changeType": "modified"
}
```
## file src/Worker.cs
```csharp
class Worker
{
    void Run()
    {
        var icon = "😀"; NewCall();
    }
}
```
## diff change
```diff
diff --git a/src/Worker.cs b/src/Worker.cs
--- a/src/Worker.cs
+++ b/src/Worker.cs
@@ -2,6 +2,6 @@ class Worker
 {
     void Run()
     {
-        var icon = "😀"; OldCall();
+        var icon = "😀"; NewCall();
     }
 }
```
## patterns
```json
[
  {
    "id": "replace-call",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Replace call",
    "description": "Replace the legacy invocation.",
    "globs": ["src/**/*.cs"],
    "find": {
      "kind": "exact",
      "pattern": "OldCall();"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "NewCall();"
    }
  }
]
```
## expected
```text
File=src/Worker.cs
Regions=1
Instances=1
OccurrenceReferences=2
PhysicalOccurrences=2
PairedTargetDoubleBookings=0
Statuses=resolved:1,unresolved:0,unverified:0
Instance=replace-call;Status=resolved;Reason=expected-produced;EditKey=OUq4xj3Eopo9OTwdlnWzd+Lmzu49jg3SRG5zI/NoGCY=;Occurrences=2
  Occurrence=find/source/old;Range=5:26-5:36;EditKey=OUq4xj3Eopo9OTwdlnWzd+Lmzu49jg3SRG5zI/NoGCY=;FactId=06c5bb21c21a0d325339
    Shapes=Language:csharp;Items:syntactic:64f8767d3315,concrete:05ea3c225eb2
  Occurrence=ensure/target/new;Range=5:26-5:36;EditKey=OUq4xj3Eopo9OTwdlnWzd+Lmzu49jg3SRG5zI/NoGCY=;FactId=06c5bb21c21a0d325339
    Shapes=Language:csharp;Items:syntactic:64f8767d3315,concrete:8f731adc0475
```
# Fact-backed deletions resolve uniquely preserved target forms
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Fact-backed deletions resolve uniquely preserved target forms",
  "targetId": "worker",
  "path": "src/Macros.cs",
  "changeType": "modified"
}
```
## file src/Macros.cs
```csharp
class Macros
{
    const string AfterComma = ", required";
    const string BeforeArguments = "fn args";
    const string MultiplePaste = "leftright";
}
```
## diff change
```diff
diff --git a/src/Macros.cs b/src/Macros.cs
--- a/src/Macros.cs
+++ b/src/Macros.cs
@@ -1,6 +1,6 @@
 class Macros
 {
-    const string AfterComma = ", ##required";
-    const string BeforeArguments = "fn##args";
-    const string MultiplePaste = "##left##right";
+    const string AfterComma = ", required";
+    const string BeforeArguments = "fn args";
+    const string MultiplePaste = "leftright";
 }
```
## patterns
```json
[
  {
    "id": "paste-after-comma",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove paste after comma",
    "description": "The required argument survives deletion of the paste operator.",
    "find": {
      "kind": "exact",
      "pattern": ", ##required"
    },
    "ensure": {
      "kind": "exact",
      "pattern": ", required"
    }
  },
  {
    "id": "paste-before-arguments",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove paste before arguments",
    "description": "The function and arguments survive deletion of the paste operator.",
    "find": {
      "kind": "regex",
      "pattern": "fn##[a-z]+",
      "example": "fn##args"
    },
    "ensure": {
      "kind": "regex",
      "pattern": "fn [a-z]+",
      "example": "fn args"
    }
  },
  {
    "id": "multiple-paste-deletions",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove multiple paste operators",
    "description": "One target form survives multiple independent deletions.",
    "find": {
      "kind": "exact",
      "pattern": "##left##right"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "leftright"
    }
  }
]
```
## expected
```text
File=src/Macros.cs
Regions=3
Instances=3
OccurrenceReferences=6
PhysicalOccurrences=6
PairedTargetDoubleBookings=0
Statuses=resolved:3,unresolved:0,unverified:0
Instance=multiple-paste-deletions;Status=resolved;Reason=expected-produced;EditKey=fq8B6sy4UUB69XEyYedjyrjjGcPh4JbeFSaGwvPUJxM=;Occurrences=2
  Occurrence=find/source/old;Range=5:35-5:48;EditKey=fq8B6sy4UUB69XEyYedjyrjjGcPh4JbeFSaGwvPUJxM=;FactId=d66ff29c688f28389657
  Occurrence=ensure/target/new;Range=5:35-5:44;EditKey=fq8B6sy4UUB69XEyYedjyrjjGcPh4JbeFSaGwvPUJxM=;FactId=edde932745fd179730d3
Instance=paste-after-comma;Status=resolved;Reason=expected-produced;EditKey=p/PRBDfH++aLLCMFw6CL1a5ApvGCQSUVCjQXJ9osMSY=;Occurrences=2
  Occurrence=find/source/old;Range=3:32-3:44;EditKey=p/PRBDfH++aLLCMFw6CL1a5ApvGCQSUVCjQXJ9osMSY=;FactId=a3a6988373e7a61b5fe1
  Occurrence=ensure/target/new;Range=3:32-3:42;EditKey=p/PRBDfH++aLLCMFw6CL1a5ApvGCQSUVCjQXJ9osMSY=;FactId=none
Instance=paste-before-arguments;Status=resolved;Reason=expected-produced;EditKey=tq8/MrHAy1/w9PdmB9dQqeiHeslcnXf8XGrgkyBdiq0=;Occurrences=2
  Occurrence=find/source/old;Range=4:37-4:45;EditKey=tq8/MrHAy1/w9PdmB9dQqeiHeslcnXf8XGrgkyBdiq0=;FactId=1420866705a238babadb
  Occurrence=ensure/target/new;Range=4:37-4:44;EditKey=tq8/MrHAy1/w9PdmB9dQqeiHeslcnXf8XGrgkyBdiq0=;FactId=none
```
# Introduced forbidden form remains unresolved
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Introduced forbidden form remains unresolved",
  "targetId": "worker",
  "path": "src/Worker.cs",
  "changeType": "modified"
}
```
## file src/Worker.cs
```csharp
class Worker
{
    void Run() => Dangerous();
}
```
## diff change
```diff
diff --git a/src/Worker.cs b/src/Worker.cs
--- a/src/Worker.cs
+++ b/src/Worker.cs
@@ -1,3 +1,4 @@
 class Worker
 {
+    void Run() => Dangerous();
 }
```
## patterns
```json
[
  {
    "id": "forbid-dangerous",
    "patternRole": "forbidden-pattern",
    "title": "Forbid dangerous call",
    "description": "The changed edit must not introduce this invocation.",
    "globs": ["src/*.cs"],
    "forbid": {
      "kind": "exact",
      "pattern": "Dangerous();"
    }
  }
]
```
## expected
```text
File=src/Worker.cs
Regions=1
Instances=1
OccurrenceReferences=1
PhysicalOccurrences=1
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:1,unverified:0
Instance=forbid-dangerous;Status=unresolved;Reason=forbidden-introduced;EditKey=KWwP95q6k+OPFSu9KN0nX6CSfy7RfJBwvi6a7sP36wQ=;Occurrences=1
  Occurrence=forbid/forbidden/new;Range=3:19-3:31;EditKey=KWwP95q6k+OPFSu9KN0nX6CSfy7RfJBwvi6a7sP36wQ=;FactId=9169fe11e6d2ca191681
```
# Invalid authored matcher leaves the edit unverified
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Invalid authored matcher leaves the edit unverified",
  "targetId": "worker",
  "path": "src/Worker.cs",
  "changeType": "modified"
}
```
## file src/Worker.cs
```csharp
class Worker
{
    void Run() => NewCall();
}
```
## diff change
```diff
diff --git a/src/Worker.cs b/src/Worker.cs
--- a/src/Worker.cs
+++ b/src/Worker.cs
@@ -1,4 +1,4 @@
 class Worker
 {
-    void Run() => OldCall();
+    void Run() => NewCall();
 }
```
## patterns
```json
[
  {
    "id": "invalid-matcher",
    "patternRole": "expected-pattern",
    "operation": "delete",
    "title": "Invalid matcher",
    "description": "An invalid authored regular expression cannot be evaluated.",
    "find": {
      "kind": "regex",
      "pattern": "(",
      "example": "OldCall();"
    }
  }
]
```
## expected
```text
File=src/Worker.cs
Regions=1
Instances=1
OccurrenceReferences=0
PhysicalOccurrences=0
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:0,unverified:1
Instance=invalid-matcher;Status=unverified;Reason=matcher-failed;EditKey=nDHVtt8FJWJIC0O0H8ytxuibiv+UbMNYvv16dO3lbUw=;Occurrences=0
```
# JSON pattern occurrences retain parser shapes
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Correlate JSON pattern occurrences with parser shapes",
  "targetId": "config",
  "path": "config/values.json",
  "changeType": "modified",
  "includeShapes": true
}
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
## patterns
```json
[
  {
    "id": "json-value-prefixes",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove JSON value prefixes",
    "description": "Anonymous JSON values use exact facts and retain JSON parser shapes.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=config/values.json
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:2,unresolved:0,unverified:0
Instance=json-value-prefixes;Status=resolved;Reason=expected-produced;EditKey=aaRf4cQt1AJNrBbFKcZdMpibTCIsKPRU0CNVca7ectk=;Occurrences=2
  Occurrence=find/source/old;Range=1:11-1:18;EditKey=aaRf4cQt1AJNrBbFKcZdMpibTCIsKPRU0CNVca7ectk=;FactId=2c2a80c708d98e3897da
    Shapes=Language:json;Items:syntactic:3cee3c2c84d4,concrete:f4d7e6af02d8
  Occurrence=ensure/target/new;Range=1:11-1:16;EditKey=aaRf4cQt1AJNrBbFKcZdMpibTCIsKPRU0CNVca7ectk=;FactId=none
    Shapes=Language:json;Items:syntactic:3cee3c2c84d4,concrete:7ebf6056fbe0
Instance=json-value-prefixes;Status=resolved;Reason=expected-produced;EditKey=aaRf4cQt1AJNrBbFKcZdMpibTCIsKPRU0CNVca7ectk=;Occurrences=2
  Occurrence=find/source/old;Range=1:30-1:37;EditKey=aaRf4cQt1AJNrBbFKcZdMpibTCIsKPRU0CNVca7ectk=;FactId=c1fe6e360e86a4fad6ae
    Shapes=Language:json;Items:syntactic:3cee3c2c84d4,concrete:f4d7e6af02d8
  Occurrence=ensure/target/new;Range=1:28-1:33;EditKey=aaRf4cQt1AJNrBbFKcZdMpibTCIsKPRU0CNVca7ectk=;FactId=none
    Shapes=Language:json;Items:syntactic:3cee3c2c84d4,concrete:7ebf6056fbe0
```
# Java owners retain exact replacement correlation
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Preserve exact replacement correlation in Java",
  "targetId": "worker",
  "path": "src/Value.java",
  "changeType": "modified"
}
```
## file src/Value.java
```java
class Value {
    void run() {
        use("value");
    }
}
```
## diff change
```diff
diff --git a/src/Value.java b/src/Value.java
--- a/src/Value.java
+++ b/src/Value.java
@@ -1,5 +1,5 @@
 class Value {
     void run() {
-        use("##value");
+        use("value");
     }
 }
```
## patterns
```json
[
  {
    "id": "java-value-prefix",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove Java value prefix",
    "description": "Java syntax owners continue to correlate a unique replacement.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=src/Value.java
Regions=1
Instances=1
OccurrenceReferences=2
PhysicalOccurrences=2
PairedTargetDoubleBookings=0
Statuses=resolved:1,unresolved:0,unverified:0
Instance=java-value-prefix;Status=resolved;Reason=expected-produced;EditKey=IEMnjlVykGboI6YKvVYDWHyAB8YKdpo/Hse6Zig076Y=;Occurrences=2
  Occurrence=find/source/old;Range=3:14-3:21;EditKey=IEMnjlVykGboI6YKvVYDWHyAB8YKdpo/Hse6Zig076Y=;FactId=739ab520a09c9af048c9
  Occurrence=ensure/target/new;Range=3:14-3:19;EditKey=IEMnjlVykGboI6YKvVYDWHyAB8YKdpo/Hse6Zig076Y=;FactId=none
```
# Long JSON scalar discriminators are hashed without truncation
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Align anonymous objects through long stable scalar identities",
  "targetId": "config",
  "path": "config/routes.json",
  "changeType": "modified"
}
```
## file config/routes.json
```json
{"routes":[{"id":"route-bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb","handler":"value"},{"id":"route-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","handler":"value"}]}
```
## diff change
```diff
diff --git a/config/routes.json b/config/routes.json
--- a/config/routes.json
+++ b/config/routes.json
@@ -1 +1 @@
-{"routes":[{"id":"route-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","handler":"##value"},{"id":"route-bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb","handler":"##value"}]}
+{"routes":[{"id":"route-bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb","handler":"value"},{"id":"route-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","handler":"value"}]}
```
## patterns
```json
[
  {
    "id": "long-json-routes",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove route value prefixes",
    "description": "Long scalar identities are hashed into fixed-size temporary keys rather than truncated or retained.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=config/routes.json
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:2,unresolved:0,unverified:0
Instance=long-json-routes;Status=resolved;Reason=expected-produced;EditKey=i3Oe1ih3NxGMGM+g57YYwOHzTROMV6rLAi6ZtcxTm5w=;Occurrences=2
  Occurrence=find/source/old;Range=1:354-1:361;EditKey=i3Oe1ih3NxGMGM+g57YYwOHzTROMV6rLAi6ZtcxTm5w=;FactId=5c1968451328fa129d8a
  Occurrence=ensure/target/new;Range=1:688-1:693;EditKey=i3Oe1ih3NxGMGM+g57YYwOHzTROMV6rLAi6ZtcxTm5w=;FactId=170bfaa74207959efaff
Instance=long-json-routes;Status=resolved;Reason=expected-produced;EditKey=i3Oe1ih3NxGMGM+g57YYwOHzTROMV6rLAi6ZtcxTm5w=;Occurrences=2
  Occurrence=find/source/old;Range=1:690-1:697;EditKey=i3Oe1ih3NxGMGM+g57YYwOHzTROMV6rLAi6ZtcxTm5w=;FactId=affae959e8f96b6ff6a1
  Occurrence=ensure/target/new;Range=1:338-1:343;EditKey=i3Oe1ih3NxGMGM+g57YYwOHzTROMV6rLAi6ZtcxTm5w=;FactId=c8a69f6c04894f4497ba
```
# Missing current source leaves matching unverified
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Missing current source leaves matching unverified",
  "targetId": "worker",
  "path": "src/Missing.cs",
  "removeCurrentFile": true,
  "changeType": "modified"
}
```
## file src/Missing.cs
```csharp
NewCall();
```
## diff change
```diff
diff --git a/src/Missing.cs b/src/Missing.cs
--- a/src/Missing.cs
+++ b/src/Missing.cs
@@ -1 +1 @@
-OldCall();
+NewCall();
```
## patterns
```json
[
  {
    "id": "unavailable-replacement",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Replace unavailable source",
    "description": "The matcher cannot verify a source pair that cannot be reconstructed.",
    "find": {
      "kind": "exact",
      "pattern": "OldCall();"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "NewCall();"
    }
  }
]
```
## expected
```text
File=src/Missing.cs
Regions=1
Instances=1
OccurrenceReferences=0
PhysicalOccurrences=0
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:0,unverified:1
Instance=unavailable-replacement;Status=unverified;Reason=source-unavailable;EditKey=ZYR156O1Qo29fVpjIRevXED/9BKr4qu8Re36eIKyk9M=;Occurrences=0
```
# Mixed direct and preserved target forms correlate independently
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Mixed direct and preserved target forms correlate independently",
  "targetId": "worker",
  "path": "src/Values.cs",
  "changeType": "modified"
}
```
## file src/Values.cs
```csharp
class Values
{
    const string Direct = "new-a";
    const string Preserved = "new-b";
}
```
## diff change
```diff
diff --git a/src/Values.cs b/src/Values.cs
--- a/src/Values.cs
+++ b/src/Values.cs
@@ -1,5 +1,5 @@
 class Values
 {
-    const string Direct = "old-a";
-    const string Preserved = "##new-b";
+    const string Direct = "new-a";
+    const string Preserved = "new-b";
 }
```
## patterns
```json
[
  {
    "id": "mixed-direct-preserved",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Resolve direct and preserved targets",
    "description": "Direct replacement facts and preserved target forms pair independently.",
    "find": {
      "kind": "regex",
      "pattern": "old-a|##new-b",
      "example": "old-a"
    },
    "ensure": {
      "kind": "regex",
      "pattern": "new-[ab]",
      "example": "new-a"
    }
  }
]
```
## expected
```text
File=src/Values.cs
Regions=2
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:2,unresolved:0,unverified:0
Instance=mixed-direct-preserved;Status=resolved;Reason=expected-produced;EditKey=OOGW5mlBhmWFcMUx0t4i82PTZn9HZYosji+ROYBqP3w=;Occurrences=2
  Occurrence=find/source/old;Range=3:28-3:33;EditKey=OOGW5mlBhmWFcMUx0t4i82PTZn9HZYosji+ROYBqP3w=;FactId=8fae1a49455b69ff3fac
  Occurrence=ensure/target/new;Range=3:28-3:33;EditKey=OOGW5mlBhmWFcMUx0t4i82PTZn9HZYosji+ROYBqP3w=;FactId=8fae1a49455b69ff3fac
Instance=mixed-direct-preserved;Status=resolved;Reason=expected-produced;EditKey=QuwmfXdAcKx8ThiQJwhdK7UxKrP1PhC5Z7vqU54+4Qs=;Occurrences=2
  Occurrence=find/source/old;Range=4:31-4:38;EditKey=QuwmfXdAcKx8ThiQJwhdK7UxKrP1PhC5Z7vqU54+4Qs=;FactId=f018dd2389c01ec39852
  Occurrence=ensure/target/new;Range=4:31-4:36;EditKey=QuwmfXdAcKx8ThiQJwhdK7UxKrP1PhC5Z7vqU54+4Qs=;FactId=none
```
# Mixed shared facts precede exact-range residual correlation
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Mixed shared facts precede exact-range residual correlation",
  "targetId": "worker",
  "path": "src/Worker.cs",
  "changeType": "modified",
  "factTopology": "split-last-replacement"
}
```
## file src/Worker.cs
```csharp
class Worker
{
    static readonly string[] Values = ["new-a", "new-b"];
}
```
## diff change
```diff
diff --git a/src/Worker.cs b/src/Worker.cs
--- a/src/Worker.cs
+++ b/src/Worker.cs
@@ -1,4 +1,4 @@
 class Worker
 {
-    static readonly string[] Values = ["old-a", "old-b"];
+    static readonly string[] Values = ["new-a", "new-b"];
 }
```
## patterns
```json
[
  {
    "id": "mixed-pairing",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Pair shared fact before exact-range residual",
    "description": "A unique shared fact is consumed before the remaining source and target pair through exact physical continuity.",
    "globs": ["src/*.cs"],
    "find": {
      "kind": "regex",
      "pattern": "old-[ab]",
      "example": "old-a"
    },
    "ensure": {
      "kind": "regex",
      "pattern": "new-[ab]",
      "example": "new-a"
    }
  }
]
```
## expected
```text
File=src/Worker.cs
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:2,unresolved:0,unverified:0
Instance=mixed-pairing;Status=resolved;Reason=expected-produced;EditKey=4/pouL79R7fbGbI4P0OtF9R6t9nZtbrIx/oYDrQ4auI=;Occurrences=2
  Occurrence=find/source/old;Range=3:41-3:46;EditKey=4/pouL79R7fbGbI4P0OtF9R6t9nZtbrIx/oYDrQ4auI=;FactId=eed4d145cd9404066019
  Occurrence=ensure/target/new;Range=3:41-3:46;EditKey=4/pouL79R7fbGbI4P0OtF9R6t9nZtbrIx/oYDrQ4auI=;FactId=eed4d145cd9404066019
Instance=mixed-pairing;Status=resolved;Reason=expected-produced;EditKey=4/pouL79R7fbGbI4P0OtF9R6t9nZtbrIx/oYDrQ4auI=;Occurrences=2
  Occurrence=find/source/old;Range=3:50-3:55;EditKey=4/pouL79R7fbGbI4P0OtF9R6t9nZtbrIx/oYDrQ4auI=;FactId=962666f04504dc80765d-source
  Occurrence=ensure/target/new;Range=3:50-3:55;EditKey=4/pouL79R7fbGbI4P0OtF9R6t9nZtbrIx/oYDrQ4auI=;FactId=962666f04504dc80765d-target
```
# Moved nested owners preserve independent method correlations
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Keep unrelated owner movement local to its methods",
  "targetId": "worker",
  "path": "src/MovedOwner.cs",
  "changeType": "modified"
}
```
## file src/MovedOwner.cs
```csharp
sealed class MovedOwner {
    void First() { Use("first"); }
    void Second() { var moved = 0; Use("second"); }
    void Helper() { Use("first"); }
}
```
## diff change
```diff
diff --git a/src/MovedOwner.cs b/src/MovedOwner.cs
--- a/src/MovedOwner.cs
+++ b/src/MovedOwner.cs
@@ -1,4 +1,5 @@
-class MovedOwner {
-    void First() { var moved = 0; Use("##first"); }
-    void Second() { Use("##second"); }
+sealed class MovedOwner {
+    void First() { Use("first"); }
+    void Second() { var moved = 0; Use("second"); }
+    void Helper() { Use("first"); }
 }
```
## patterns
```json
[
  {
    "id": "moved-nested-owner-values",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove prefixes around a moved nested owner",
    "description": "Moving an unrelated local between methods does not invalidate otherwise aligned sibling owners.",
    "find": {
      "kind": "regex",
      "pattern": "##(?:first|second)",
      "example": "##first"
    },
    "ensure": {
      "kind": "regex",
      "pattern": "(?:first|second)",
      "example": "first"
    }
  }
]
```
## expected
```text
File=src/MovedOwner.cs
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:2,unresolved:0,unverified:0
Instance=moved-nested-owner-values;Status=resolved;Reason=expected-produced;EditKey=h5hvATzErPEsj9/PWmQi02+5ZYlLtvK1IMm+Rz/Ejho=;Occurrences=2
  Occurrence=find/source/old;Range=2:40-2:47;EditKey=h5hvATzErPEsj9/PWmQi02+5ZYlLtvK1IMm+Rz/Ejho=;FactId=5e5c33ca8d2d9256fe54
  Occurrence=ensure/target/new;Range=2:25-2:30;EditKey=h5hvATzErPEsj9/PWmQi02+5ZYlLtvK1IMm+Rz/Ejho=;FactId=215f26651eaa2792f29c
Instance=moved-nested-owner-values;Status=resolved;Reason=expected-produced;EditKey=h5hvATzErPEsj9/PWmQi02+5ZYlLtvK1IMm+Rz/Ejho=;Occurrences=2
  Occurrence=find/source/old;Range=3:26-3:34;EditKey=h5hvATzErPEsj9/PWmQi02+5ZYlLtvK1IMm+Rz/Ejho=;FactId=8ce6999eeb930859c75e
  Occurrence=ensure/target/new;Range=3:41-3:47;EditKey=h5hvATzErPEsj9/PWmQi02+5ZYlLtvK1IMm+Rz/Ejho=;FactId=8e6dbc0cd7a93919642b
```
# Nested JSON scalar fingerprints align reordered siblings
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Align anonymous objects through nested stable identity fields",
  "targetId": "config",
  "path": "config/routes.json",
  "changeType": "modified"
}
```
## file config/routes.json
```json
{"routes":[{"identity":{"tenant":"commerce","region":"eu"},"handler":"value"},{"identity":{"tenant":"commerce","region":"us"},"handler":"value"}]}
```
## diff change
```diff
diff --git a/config/routes.json b/config/routes.json
--- a/config/routes.json
+++ b/config/routes.json
@@ -1 +1 @@
-{"routes":[{"identity":{"tenant":"commerce","region":"us"},"handler":"##value"},{"identity":{"tenant":"commerce","region":"eu"},"handler":"##value"}]}
+{"routes":[{"identity":{"tenant":"commerce","region":"eu"},"handler":"value"},{"identity":{"tenant":"commerce","region":"us"},"handler":"value"}]}
```
## patterns
```json
[
  {
    "id": "nested-json-routes",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove route value prefixes",
    "description": "Nested tenant and region fields establish a stable structural fingerprint without flattening arbitrary expressions.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=config/routes.json
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:2,unresolved:0,unverified:0
Instance=nested-json-routes;Status=resolved;Reason=expected-produced;EditKey=askpG0s8/xVK3Ji4IVKjxXnTPUvh8/3yoJtnw6y1lKs=;Occurrences=2
  Occurrence=find/source/old;Range=1:71-1:78;EditKey=askpG0s8/xVK3Ji4IVKjxXnTPUvh8/3yoJtnw6y1lKs=;FactId=16af28c3e15cfb5933cb
  Occurrence=ensure/target/new;Range=1:138-1:143;EditKey=askpG0s8/xVK3Ji4IVKjxXnTPUvh8/3yoJtnw6y1lKs=;FactId=e5e6f39fbc134057717d
Instance=nested-json-routes;Status=resolved;Reason=expected-produced;EditKey=askpG0s8/xVK3Ji4IVKjxXnTPUvh8/3yoJtnw6y1lKs=;Occurrences=2
  Occurrence=find/source/old;Range=1:140-1:147;EditKey=askpG0s8/xVK3Ji4IVKjxXnTPUvh8/3yoJtnw6y1lKs=;FactId=1e077668d73ea71329b2
  Occurrence=ensure/target/new;Range=1:71-1:76;EditKey=askpG0s8/xVK3Ji4IVKjxXnTPUvh8/3yoJtnw6y1lKs=;FactId=044d3332e7a2bcecc046
```
# Non-whitespace target expansion remains unverified
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Non-whitespace target expansion remains unverified",
  "targetId": "worker",
  "path": "src/Values.cs",
  "changeType": "modified"
}
```
## file src/Values.cs
```csharp
class Values
{
    const string Text = "value!";
}
```
## diff change
```diff
diff --git a/src/Values.cs b/src/Values.cs
--- a/src/Values.cs
+++ b/src/Values.cs
@@ -1,4 +1,4 @@
 class Values
 {
-    const string Text = "##value!";
+    const string Text = "value!";
 }
```
## patterns
```json
[
  {
    "id": "expanded-preserved-value",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Reject target expansion outside source form",
    "description": "Unchanged non-whitespace outside the source form cannot be claimed as its preserved result.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value!"
    }
  }
]
```
## expected
```text
File=src/Values.cs
Regions=1
Instances=1
OccurrenceReferences=2
PhysicalOccurrences=2
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:0,unverified:1
Instance=expanded-preserved-value;Status=unverified;Reason=fact-unavailable;EditKey=O7fPNYRlID6QWFzjPT5WXl/5Sd+Kbii+xCX3C2vDwrI=;Occurrences=2
  Occurrence=find/source/old;Range=3:26-3:33;EditKey=O7fPNYRlID6QWFzjPT5WXl/5Sd+Kbii+xCX3C2vDwrI=;FactId=38920de3875620c16bb3
  Occurrence=ensure/target/new;Range=3:26-3:32;EditKey=O7fPNYRlID6QWFzjPT5WXl/5Sd+Kbii+xCX3C2vDwrI=;FactId=none
```
# Owner-aware C sharp residual stays unresolved
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Detect an untouched residual inside a changed C sharp method",
  "targetId": "worker",
  "path": "src/Worker.cs",
  "changeType": "modified",
  "includeSyntaxIdentity": true
}
```
## file src/Worker.cs
```csharp
class Worker
{
    void Run()
    {
        NewCall(1);
        OldCall(2);
    }
}
```
## diff change
```diff
diff --git a/src/Worker.cs b/src/Worker.cs
--- a/src/Worker.cs
+++ b/src/Worker.cs
@@ -1,8 +1,8 @@
 class Worker
 {
     void Run()
     {
-        OldCall(1);
+        NewCall(1);
         OldCall(2);
     }
 }
```
## patterns
```json
[
  {
    "id": "csharp-owner-residual",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Replace every old call in the method",
    "description": "An untouched old call in the edited method remains unresolved.",
    "find": {
      "kind": "regex",
      "pattern": "OldCall\\([^)]+\\);",
      "example": "OldCall(value);"
    },
    "ensure": {
      "kind": "regex",
      "pattern": "NewCall\\([^)]+\\);",
      "example": "NewCall(value);"
    }
  }
]
```
## expected
```text
File=src/Worker.cs
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:1,unresolved:1,unverified:0
PhysicalIdentity=find/old/5:9;SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
PhysicalIdentity=find/old/6:9;SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
PhysicalIdentity=ensure/new/5:9;SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
PhysicalIdentity=find/new/6:9;SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
Instance=csharp-owner-residual;Status=resolved;Reason=expected-produced;EditKey=01RVQw9eIQUXwNW7eZa6Bx+apfB8xWqeveUzrblbhf8=;Occurrences=2
  Occurrence=find/source/old;Range=5:9-5:20;EditKey=01RVQw9eIQUXwNW7eZa6Bx+apfB8xWqeveUzrblbhf8=;FactId=dc7e277e37b387233dc1
    SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
  Occurrence=ensure/target/new;Range=5:9-5:20;EditKey=01RVQw9eIQUXwNW7eZa6Bx+apfB8xWqeveUzrblbhf8=;FactId=dc7e277e37b387233dc1
    SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
Instance=csharp-owner-residual;Status=unresolved;Reason=source-remains;EditKey=01RVQw9eIQUXwNW7eZa6Bx+apfB8xWqeveUzrblbhf8=;Occurrences=2
  Occurrence=find/source/old;Range=6:9-6:20;EditKey=01RVQw9eIQUXwNW7eZa6Bx+apfB8xWqeveUzrblbhf8=;FactId=none
    SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
  Occurrence=find/source/new;Range=6:9-6:20;EditKey=01RVQw9eIQUXwNW7eZa6Bx+apfB8xWqeveUzrblbhf8=;FactId=none
    SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
```
# Owner-aware insertion-only replacement finds untouched source
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Detect untouched source when only the expected replacement was inserted",
  "targetId": "worker",
  "path": "src/Worker.cs",
  "changeType": "modified",
  "includeSyntaxIdentity": true
}
```
## file src/Worker.cs
```csharp
class Worker
{
    void Run()
    {
        OldCall();
        NewCall();
    }
}
```
## diff change
```diff
diff --git a/src/Worker.cs b/src/Worker.cs
--- a/src/Worker.cs
+++ b/src/Worker.cs
@@ -2,6 +2,7 @@ class Worker
 {
     void Run()
     {
         OldCall();
+        NewCall();
     }
 }
```
## patterns
```json
[
  {
    "id": "inserted-target-source-remains",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Replace rather than copy the old call",
    "description": "Adding the target without removing the source remains unresolved.",
    "find": {
      "kind": "exact",
      "pattern": "OldCall();"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "NewCall();"
    }
  }
]
```
## expected
```text
File=src/Worker.cs
Regions=1
Instances=1
OccurrenceReferences=2
PhysicalOccurrences=2
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:1,unverified:0
PhysicalIdentity=find/old/5:9;SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
PhysicalIdentity=find/new/5:9;SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
Instance=inserted-target-source-remains;Status=unresolved;Reason=source-remains;EditKey=46IFPlm3F1F73C84Pw6PUBRjT5A47jiBgjd6x7WQo/0=;Occurrences=2
  Occurrence=find/source/old;Range=5:9-5:19;EditKey=46IFPlm3F1F73C84Pw6PUBRjT5A47jiBgjd6x7WQo/0=;FactId=none
    SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
  Occurrence=find/source/new;Range=5:9-5:19;EditKey=46IFPlm3F1F73C84Pw6PUBRjT5A47jiBgjd6x7WQo/0=;FactId=none
    SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
```
# Owner-aware JSON residual ignores an unrelated object
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Detect a JSON residual only inside the changed object",
  "targetId": "config",
  "path": "config/routes.json",
  "changeType": "modified",
  "includeSyntaxIdentity": true
}
```
## file config/routes.json
```json
{
  "changed": {
    "first": "new-value",
    "second": "old-value"
  },
  "unrelated": {
    "value": "old-value"
  }
}
```
## diff change
```diff
diff --git a/config/routes.json b/config/routes.json
--- a/config/routes.json
+++ b/config/routes.json
@@ -1,7 +1,7 @@
 {
   "changed": {
-    "first": "old-value",
+    "first": "new-value",
     "second": "old-value"
   },
   "unrelated": {
```
## patterns
```json
[
  {
    "id": "json-owner-residual",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Replace values inside the changed JSON object",
    "description": "The sibling value remains while the unrelated object stays outside residual scope.",
    "find": {
      "kind": "exact",
      "pattern": "old-value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "new-value"
    }
  }
]
```
## expected
```text
File=config/routes.json
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:1,unresolved:1,unverified:0
PhysicalIdentity=find/old/3:15;SemanticOwner=Scope:object:"changed";SyntaxPath=Scope:object>Interior:pair~Interior:pair:"changed">value:Scope:object>Interior:pair~Interior:pair:"first">value:Interior:string
PhysicalIdentity=find/old/4:16;SemanticOwner=Scope:object:"changed";SyntaxPath=Scope:object>Interior:pair~Interior:pair:"changed">value:Scope:object>Interior:pair~Interior:pair:"second">value:Interior:string
PhysicalIdentity=ensure/new/3:15;SemanticOwner=Scope:object:"changed";SyntaxPath=Scope:object>Interior:pair~Interior:pair:"changed">value:Scope:object>Interior:pair~Interior:pair:"first">value:Interior:string
PhysicalIdentity=find/new/4:16;SemanticOwner=Scope:object:"changed";SyntaxPath=Scope:object>Interior:pair~Interior:pair:"changed">value:Scope:object>Interior:pair~Interior:pair:"second">value:Interior:string
Instance=json-owner-residual;Status=resolved;Reason=expected-produced;EditKey=iSAasYrRK8n4itmia/8PXbxrgqfyPXrqTXs4p5O4+zI=;Occurrences=2
  Occurrence=find/source/old;Range=3:15-3:24;EditKey=iSAasYrRK8n4itmia/8PXbxrgqfyPXrqTXs4p5O4+zI=;FactId=b5b4fe7d8073e3c2f470
    SemanticOwner=Scope:object:"changed";SyntaxPath=Scope:object>Interior:pair~Interior:pair:"changed">value:Scope:object>Interior:pair~Interior:pair:"first">value:Interior:string
  Occurrence=ensure/target/new;Range=3:15-3:24;EditKey=iSAasYrRK8n4itmia/8PXbxrgqfyPXrqTXs4p5O4+zI=;FactId=b5b4fe7d8073e3c2f470
    SemanticOwner=Scope:object:"changed";SyntaxPath=Scope:object>Interior:pair~Interior:pair:"changed">value:Scope:object>Interior:pair~Interior:pair:"first">value:Interior:string
Instance=json-owner-residual;Status=unresolved;Reason=source-remains;EditKey=iSAasYrRK8n4itmia/8PXbxrgqfyPXrqTXs4p5O4+zI=;Occurrences=2
  Occurrence=find/source/old;Range=4:16-4:25;EditKey=iSAasYrRK8n4itmia/8PXbxrgqfyPXrqTXs4p5O4+zI=;FactId=none
    SemanticOwner=Scope:object:"changed";SyntaxPath=Scope:object>Interior:pair~Interior:pair:"changed">value:Scope:object>Interior:pair~Interior:pair:"second">value:Interior:string
  Occurrence=find/source/new;Range=4:16-4:25;EditKey=iSAasYrRK8n4itmia/8PXbxrgqfyPXrqTXs4p5O4+zI=;FactId=none
    SemanticOwner=Scope:object:"changed";SyntaxPath=Scope:object>Interior:pair~Interior:pair:"changed">value:Scope:object>Interior:pair~Interior:pair:"second">value:Interior:string
```
# Owner-aware multiple edit regions share one residual
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Represent one untouched residual once across multiple edits in one owner",
  "targetId": "worker",
  "path": "src/Worker.cs",
  "changeType": "modified",
  "includeSyntaxIdentity": true
}
```
## file src/Worker.cs
```csharp
class Worker
{
    void Run()
    {
        NewCall(1);
        Keep(1);
        Keep(2);
        OldCall(2);
        Keep(3);
        Keep(4);
        NewCall(3);
    }
}
```
## diff change
```diff
diff --git a/src/Worker.cs b/src/Worker.cs
--- a/src/Worker.cs
+++ b/src/Worker.cs
@@ -4,3 +4,3 @@
     {
-        OldCall(1);
+        NewCall(1);
         Keep(1);
@@ -10,3 +10,3 @@
         Keep(4);
-        OldCall(3);
+        NewCall(3);
     }
```
## patterns
```json
[
  {
    "id": "multi-edit-owner-residual",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Replace calls across separate edits in one method",
    "description": "One untouched source occurrence is emitted once without arbitrary edit attribution.",
    "find": {
      "kind": "regex",
      "pattern": "OldCall\\([^)]+\\);",
      "example": "OldCall(value);"
    },
    "ensure": {
      "kind": "regex",
      "pattern": "NewCall\\([^)]+\\);",
      "example": "NewCall(value);"
    }
  }
]
```
## expected
```text
File=src/Worker.cs
Regions=2
Instances=3
OccurrenceReferences=6
PhysicalOccurrences=6
PairedTargetDoubleBookings=0
Statuses=resolved:2,unresolved:1,unverified:0
PhysicalIdentity=find/old/5:9;SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
PhysicalIdentity=find/old/8:9;SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
PhysicalIdentity=find/old/11:9;SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
PhysicalIdentity=ensure/new/5:9;SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
PhysicalIdentity=find/new/8:9;SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
PhysicalIdentity=ensure/new/11:9;SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
Instance=multi-edit-owner-residual;Status=unresolved;Reason=source-remains;EditKey=none;Occurrences=2
  Occurrence=find/source/old;Range=8:9-8:20;EditKey=none;FactId=none
    SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
  Occurrence=find/source/new;Range=8:9-8:20;EditKey=none;FactId=none
    SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
Instance=multi-edit-owner-residual;Status=resolved;Reason=expected-produced;EditKey=01RVQw9eIQUXwNW7eZa6Bx+apfB8xWqeveUzrblbhf8=;Occurrences=2
  Occurrence=find/source/old;Range=5:9-5:20;EditKey=01RVQw9eIQUXwNW7eZa6Bx+apfB8xWqeveUzrblbhf8=;FactId=dc7e277e37b387233dc1
    SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
  Occurrence=ensure/target/new;Range=5:9-5:20;EditKey=01RVQw9eIQUXwNW7eZa6Bx+apfB8xWqeveUzrblbhf8=;FactId=dc7e277e37b387233dc1
    SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
Instance=multi-edit-owner-residual;Status=resolved;Reason=expected-produced;EditKey=MDnIgETbn9Rc+4Q0l7Y1g3j34UU+jpd8UMMcfawj+yQ=;Occurrences=2
  Occurrence=find/source/old;Range=11:9-11:20;EditKey=MDnIgETbn9Rc+4Q0l7Y1g3j34UU+jpd8UMMcfawj+yQ=;FactId=df05d18eda84c78db35a
    SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
  Occurrence=ensure/target/new;Range=11:9-11:20;EditKey=MDnIgETbn9Rc+4Q0l7Y1g3j34UU+jpd8UMMcfawj+yQ=;FactId=df05d18eda84c78db35a
    SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
```
# Owner-aware multiple patterns stay independent
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Keep multiple patterns independent inside one edit and owner",
  "targetId": "worker",
  "path": "src/Worker.cs",
  "changeType": "modified",
  "includeSyntaxIdentity": true
}
```
## file src/Worker.cs
```csharp
class Worker
{
    void Run()
    {
        NewA(); NewB();
        OldA(); OldB();
    }
}
```
## diff change
```diff
diff --git a/src/Worker.cs b/src/Worker.cs
--- a/src/Worker.cs
+++ b/src/Worker.cs
@@ -2,7 +2,7 @@ class Worker
 {
     void Run()
     {
-        OldA(); OldB();
+        NewA(); NewB();
         OldA(); OldB();
     }
 }
```
## patterns
```json
[
  {
    "id": "replace-a",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Replace every A call",
    "description": "A evidence remains independent from B evidence.",
    "find": {
      "kind": "exact",
      "pattern": "OldA();"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "NewA();"
    }
  },
  {
    "id": "replace-b",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Replace every B call",
    "description": "B evidence remains independent from A evidence.",
    "find": {
      "kind": "exact",
      "pattern": "OldB();"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "NewB();"
    }
  }
]
```
## expected
```text
File=src/Worker.cs
Regions=1
Instances=4
OccurrenceReferences=8
PhysicalOccurrences=8
PairedTargetDoubleBookings=0
Statuses=resolved:2,unresolved:2,unverified:0
PhysicalIdentity=find/old/5:9;SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
PhysicalIdentity=find/old/5:17;SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
PhysicalIdentity=find/old/6:9;SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
PhysicalIdentity=find/old/6:17;SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
PhysicalIdentity=ensure/new/5:9;SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
PhysicalIdentity=ensure/new/5:17;SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
PhysicalIdentity=find/new/6:9;SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
PhysicalIdentity=find/new/6:17;SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
Instance=replace-a;Status=resolved;Reason=expected-produced;EditKey=jJk1cIRt26ikRy1T6bnMbP0N9BQl8Nc82d2Zht2V5xA=;Occurrences=2
  Occurrence=find/source/old;Range=5:9-5:16;EditKey=jJk1cIRt26ikRy1T6bnMbP0N9BQl8Nc82d2Zht2V5xA=;FactId=5cd3f954f5df5c3d9471
    SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
  Occurrence=ensure/target/new;Range=5:9-5:16;EditKey=jJk1cIRt26ikRy1T6bnMbP0N9BQl8Nc82d2Zht2V5xA=;FactId=5cd3f954f5df5c3d9471
    SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
Instance=replace-a;Status=unresolved;Reason=source-remains;EditKey=jJk1cIRt26ikRy1T6bnMbP0N9BQl8Nc82d2Zht2V5xA=;Occurrences=2
  Occurrence=find/source/old;Range=6:9-6:16;EditKey=jJk1cIRt26ikRy1T6bnMbP0N9BQl8Nc82d2Zht2V5xA=;FactId=none
    SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
  Occurrence=find/source/new;Range=6:9-6:16;EditKey=jJk1cIRt26ikRy1T6bnMbP0N9BQl8Nc82d2Zht2V5xA=;FactId=none
    SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
Instance=replace-b;Status=resolved;Reason=expected-produced;EditKey=jJk1cIRt26ikRy1T6bnMbP0N9BQl8Nc82d2Zht2V5xA=;Occurrences=2
  Occurrence=find/source/old;Range=5:17-5:24;EditKey=jJk1cIRt26ikRy1T6bnMbP0N9BQl8Nc82d2Zht2V5xA=;FactId=74bec39a95ed5a999cbe
    SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
  Occurrence=ensure/target/new;Range=5:17-5:24;EditKey=jJk1cIRt26ikRy1T6bnMbP0N9BQl8Nc82d2Zht2V5xA=;FactId=74bec39a95ed5a999cbe
    SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
Instance=replace-b;Status=unresolved;Reason=source-remains;EditKey=jJk1cIRt26ikRy1T6bnMbP0N9BQl8Nc82d2Zht2V5xA=;Occurrences=2
  Occurrence=find/source/old;Range=6:17-6:24;EditKey=jJk1cIRt26ikRy1T6bnMbP0N9BQl8Nc82d2Zht2V5xA=;FactId=none
    SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
  Occurrence=find/source/new;Range=6:17-6:24;EditKey=jJk1cIRt26ikRy1T6bnMbP0N9BQl8Nc82d2Zht2V5xA=;FactId=none
    SemanticOwner=Scope:class_declaration:Worker>Scope:method_declaration:Run;SyntaxPath=none
```
# Owner-aware Rust residual stays unresolved
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Detect an untouched residual inside a changed Rust function",
  "targetId": "worker",
  "path": "src/worker.rs",
  "changeType": "modified",
  "includeSyntaxIdentity": true
}
```
## file src/worker.rs
```rust
fn run() {
    new_call(1);
    old_call(2);
}
```
## diff change
```diff
diff --git a/src/worker.rs b/src/worker.rs
--- a/src/worker.rs
+++ b/src/worker.rs
@@ -1,4 +1,4 @@
 fn run() {
-    old_call(1);
+    new_call(1);
     old_call(2);
 }
```
## patterns
```json
[
  {
    "id": "rust-owner-residual",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Replace every old Rust call",
    "description": "An untouched call in the edited function remains unresolved.",
    "find": {
      "kind": "regex",
      "pattern": "old_call\\([^)]+\\);",
      "example": "old_call(value);"
    },
    "ensure": {
      "kind": "regex",
      "pattern": "new_call\\([^)]+\\);",
      "example": "new_call(value);"
    }
  }
]
```
## expected
```text
File=src/worker.rs
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:1,unresolved:1,unverified:0
PhysicalIdentity=find/old/2:5;SemanticOwner=Scope:function_item:run;SyntaxPath=none
PhysicalIdentity=find/old/3:5;SemanticOwner=Scope:function_item:run;SyntaxPath=none
PhysicalIdentity=ensure/new/2:5;SemanticOwner=Scope:function_item:run;SyntaxPath=none
PhysicalIdentity=find/new/3:5;SemanticOwner=Scope:function_item:run;SyntaxPath=none
Instance=rust-owner-residual;Status=resolved;Reason=expected-produced;EditKey=jDC/gB2BY/9Gp/EBrCpHi38rCg/0DD0WaReZSIy1MC4=;Occurrences=2
  Occurrence=find/source/old;Range=2:5-2:17;EditKey=jDC/gB2BY/9Gp/EBrCpHi38rCg/0DD0WaReZSIy1MC4=;FactId=899dcfa9a7c063c293cb
    SemanticOwner=Scope:function_item:run;SyntaxPath=none
  Occurrence=ensure/target/new;Range=2:5-2:17;EditKey=jDC/gB2BY/9Gp/EBrCpHi38rCg/0DD0WaReZSIy1MC4=;FactId=899dcfa9a7c063c293cb
    SemanticOwner=Scope:function_item:run;SyntaxPath=none
Instance=rust-owner-residual;Status=unresolved;Reason=source-remains;EditKey=jDC/gB2BY/9Gp/EBrCpHi38rCg/0DD0WaReZSIy1MC4=;Occurrences=2
  Occurrence=find/source/old;Range=3:5-3:17;EditKey=jDC/gB2BY/9Gp/EBrCpHi38rCg/0DD0WaReZSIy1MC4=;FactId=none
    SemanticOwner=Scope:function_item:run;SyntaxPath=none
  Occurrence=find/source/new;Range=3:5-3:17;EditKey=jDC/gB2BY/9Gp/EBrCpHi38rCg/0DD0WaReZSIy1MC4=;FactId=none
    SemanticOwner=Scope:function_item:run;SyntaxPath=none
```
# Owner-aware XML residual ignores an unrelated element
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Detect an XML residual only inside the changed element",
  "targetId": "config",
  "path": "config/routes.xml",
  "changeType": "modified",
  "includeSyntaxIdentity": true
}
```
## file config/routes.xml
```xml
<root>
  <changed first="new-value" second="old-value" />
  <unrelated value="old-value" />
</root>
```
## diff change
```diff
diff --git a/config/routes.xml b/config/routes.xml
--- a/config/routes.xml
+++ b/config/routes.xml
@@ -1,4 +1,4 @@
 <root>
-  <changed first="old-value" second="old-value" />
+  <changed first="new-value" second="old-value" />
   <unrelated value="old-value" />
 </root>
```
## patterns
```json
[
  {
    "id": "xml-owner-residual",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Replace values inside the changed XML element",
    "description": "The second attribute remains while the unrelated element stays outside residual scope.",
    "find": {
      "kind": "exact",
      "pattern": "old-value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "new-value"
    }
  }
]
```
## expected
```text
File=config/routes.xml
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:1,unresolved:1,unverified:0
PhysicalIdentity=find/old/2:19;SemanticOwner=Scope:element:root>Scope:element:changed;SyntaxPath=none
PhysicalIdentity=find/old/2:38;SemanticOwner=Scope:element:root>Scope:element:changed;SyntaxPath=root:Scope:element~Scope:element:root>Interior:content>Scope:element~Scope:element:changed>Interior:EmptyElemTag>Interior:Attribute#a:e49e32db42b0a7e7831bf22c049f90e867059669023dd9d338255e0790bc8b73:1
PhysicalIdentity=ensure/new/2:19;SemanticOwner=Scope:element:root>Scope:element:changed;SyntaxPath=none
PhysicalIdentity=find/new/2:38;SemanticOwner=Scope:element:root>Scope:element:changed;SyntaxPath=root:Scope:element~Scope:element:root>Interior:content>Scope:element~Scope:element:changed>Interior:EmptyElemTag>Interior:Attribute#a:e49e32db42b0a7e7831bf22c049f90e867059669023dd9d338255e0790bc8b73:1
Instance=xml-owner-residual;Status=resolved;Reason=expected-produced;EditKey=b60pkL1PKQcFWnsEZZ9WXR0hw2p7OQapBUKELjsbniU=;Occurrences=2
  Occurrence=find/source/old;Range=2:19-2:28;EditKey=b60pkL1PKQcFWnsEZZ9WXR0hw2p7OQapBUKELjsbniU=;FactId=f969b4919d6a05405b19
    SemanticOwner=Scope:element:root>Scope:element:changed;SyntaxPath=none
  Occurrence=ensure/target/new;Range=2:19-2:28;EditKey=b60pkL1PKQcFWnsEZZ9WXR0hw2p7OQapBUKELjsbniU=;FactId=f969b4919d6a05405b19
    SemanticOwner=Scope:element:root>Scope:element:changed;SyntaxPath=none
Instance=xml-owner-residual;Status=unresolved;Reason=source-remains;EditKey=b60pkL1PKQcFWnsEZZ9WXR0hw2p7OQapBUKELjsbniU=;Occurrences=2
  Occurrence=find/source/old;Range=2:38-2:47;EditKey=b60pkL1PKQcFWnsEZZ9WXR0hw2p7OQapBUKELjsbniU=;FactId=none
    SemanticOwner=Scope:element:root>Scope:element:changed;SyntaxPath=root:Scope:element~Scope:element:root>Interior:content>Scope:element~Scope:element:changed>Interior:EmptyElemTag>Interior:Attribute#a:e49e32db42b0a7e7831bf22c049f90e867059669023dd9d338255e0790bc8b73:1
  Occurrence=find/source/new;Range=2:38-2:47;EditKey=b60pkL1PKQcFWnsEZZ9WXR0hw2p7OQapBUKELjsbniU=;FactId=none
    SemanticOwner=Scope:element:root>Scope:element:changed;SyntaxPath=root:Scope:element~Scope:element:root>Interior:content>Scope:element~Scope:element:changed>Interior:EmptyElemTag>Interior:Attribute#a:e49e32db42b0a7e7831bf22c049f90e867059669023dd9d338255e0790bc8b73:1
```
# Owner-aware YAML residual ignores an unrelated mapping
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Detect a YAML residual only inside the changed mapping",
  "targetId": "config",
  "path": "config/routes.yaml",
  "changeType": "modified",
  "includeSyntaxIdentity": true
}
```
## file config/routes.yaml
```yaml
changed:
  first: new-value
  second: old-value
unrelated:
  value: old-value
```
## diff change
```diff
diff --git a/config/routes.yaml b/config/routes.yaml
--- a/config/routes.yaml
+++ b/config/routes.yaml
@@ -1,5 +1,5 @@
 changed:
-  first: old-value
+  first: new-value
   second: old-value
 unrelated:
   value: old-value
```
## patterns
```json
[
  {
    "id": "yaml-owner-residual",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Replace values inside the changed YAML mapping",
    "description": "The sibling scalar remains while the unrelated mapping stays outside residual scope.",
    "find": {
      "kind": "exact",
      "pattern": "old-value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "new-value"
    }
  }
]
```
## expected
```text
File=config/routes.yaml
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:1,unresolved:1,unverified:0
PhysicalIdentity=find/old/2:10;SemanticOwner=Scope:block_node:changed;SyntaxPath=Interior:document>Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:changed>value:Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:first>value:Interior:flow_node>Interior:plain_scalar
PhysicalIdentity=find/old/3:11;SemanticOwner=Scope:block_node:changed;SyntaxPath=Interior:document>Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:changed>value:Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:second>value:Interior:flow_node>Interior:plain_scalar
PhysicalIdentity=ensure/new/2:10;SemanticOwner=Scope:block_node:changed;SyntaxPath=Interior:document>Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:changed>value:Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:first>value:Interior:flow_node>Interior:plain_scalar
PhysicalIdentity=find/new/3:11;SemanticOwner=Scope:block_node:changed;SyntaxPath=Interior:document>Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:changed>value:Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:second>value:Interior:flow_node>Interior:plain_scalar
Instance=yaml-owner-residual;Status=resolved;Reason=expected-produced;EditKey=BWdUMPt7XPUPjesx9fjz3vEHpCrDnfyeG6Ry7tiWbjM=;Occurrences=2
  Occurrence=find/source/old;Range=2:10-2:19;EditKey=BWdUMPt7XPUPjesx9fjz3vEHpCrDnfyeG6Ry7tiWbjM=;FactId=04995151c98684a92044
    SemanticOwner=Scope:block_node:changed;SyntaxPath=Interior:document>Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:changed>value:Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:first>value:Interior:flow_node>Interior:plain_scalar
  Occurrence=ensure/target/new;Range=2:10-2:19;EditKey=BWdUMPt7XPUPjesx9fjz3vEHpCrDnfyeG6Ry7tiWbjM=;FactId=04995151c98684a92044
    SemanticOwner=Scope:block_node:changed;SyntaxPath=Interior:document>Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:changed>value:Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:first>value:Interior:flow_node>Interior:plain_scalar
Instance=yaml-owner-residual;Status=unresolved;Reason=source-remains;EditKey=BWdUMPt7XPUPjesx9fjz3vEHpCrDnfyeG6Ry7tiWbjM=;Occurrences=2
  Occurrence=find/source/old;Range=3:11-3:20;EditKey=BWdUMPt7XPUPjesx9fjz3vEHpCrDnfyeG6Ry7tiWbjM=;FactId=none
    SemanticOwner=Scope:block_node:changed;SyntaxPath=Interior:document>Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:changed>value:Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:second>value:Interior:flow_node>Interior:plain_scalar
  Occurrence=find/source/new;Range=3:11-3:20;EditKey=BWdUMPt7XPUPjesx9fjz3vEHpCrDnfyeG6Ry7tiWbjM=;FactId=none
    SemanticOwner=Scope:block_node:changed;SyntaxPath=Interior:document>Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:changed>value:Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:second>value:Interior:flow_node>Interior:plain_scalar
```
# Parser recovery cannot provide structural proof
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Fail closed when incomplete syntax would be the only correlation proof",
  "targetId": "worker",
  "path": "src/Broken.cs",
  "changeType": "modified",
  "factTopology": "split-last-replacement"
}
```
## file src/Broken.cs
```csharp
??? "new"
```
## diff change
```diff
diff --git a/src/Broken.cs b/src/Broken.cs
--- a/src/Broken.cs
+++ b/src/Broken.cs
@@ -1 +1 @@
-??? "old"
+??? "new"
```
## patterns
```json
[
  {
    "id": "incomplete-csharp-replacement",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Replace incomplete C sharp value",
    "description": "Parser recovery is not accepted as structural correlation evidence.",
    "find": {
      "kind": "exact",
      "pattern": "old"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "new"
    }
  }
]
```
## expected
```text
File=src/Broken.cs
Regions=1
Instances=1
OccurrenceReferences=1
PhysicalOccurrences=2
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:0,unverified:1
Instance=incomplete-csharp-replacement;Status=unverified;Reason=ambiguous-attribution;EditKey=xKkSYui7BacCHfbhAc0ytP7PyfA5zerdMUGeVdRGC7E=;Occurrences=1
  Occurrence=find/source/old;Range=1:6-1:9;EditKey=xKkSYui7BacCHfbhAc0ytP7PyfA5zerdMUGeVdRGC7E=;FactId=3cb37164caa5d4f2e6d5-source
```
# Reordered AST owners remain ambiguous within one region
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Keep reordered owner correlation ambiguous",
  "targetId": "worker",
  "path": "src/Reordered.cs",
  "changeType": "modified"
}
```
## file src/Reordered.cs
```csharp
class Reordered {
    void Second() { Use("second"); }
    void First() { Use("first"); }
}
```
## diff change
```diff
diff --git a/src/Reordered.cs b/src/Reordered.cs
--- a/src/Reordered.cs
+++ b/src/Reordered.cs
@@ -1,4 +1,4 @@
 class Reordered {
-    void First() { Use("##first"); }
-    void Second() { Use("##second"); }
+    void Second() { Use("second"); }
+    void First() { Use("first"); }
 }
```
## patterns
```json
[
  {
    "id": "reordered-owner-values",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove reordered value prefixes",
    "description": "Reordered semantic owners stay ambiguous instead of being paired by line order.",
    "find": {
      "kind": "regex",
      "pattern": "##(?:first|second)",
      "example": "##first"
    },
    "ensure": {
      "kind": "regex",
      "pattern": "(?:first|second)",
      "example": "first"
    }
  }
]
```
## expected
```text
File=src/Reordered.cs
Regions=1
Instances=2
OccurrenceReferences=2
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:0,unverified:2
Instance=reordered-owner-values;Status=unverified;Reason=ambiguous-attribution;EditKey=ObdgKXT9Pmgqy+c3gjwCeFV2AB7HkS0sF2hCl6RL1k8=;Occurrences=1
  Occurrence=find/source/old;Range=2:25-2:32;EditKey=ObdgKXT9Pmgqy+c3gjwCeFV2AB7HkS0sF2hCl6RL1k8=;FactId=7491a8b4f7101883a308
Instance=reordered-owner-values;Status=unverified;Reason=ambiguous-attribution;EditKey=ObdgKXT9Pmgqy+c3gjwCeFV2AB7HkS0sF2hCl6RL1k8=;Occurrences=1
  Occurrence=find/source/old;Range=3:26-3:34;EditKey=ObdgKXT9Pmgqy+c3gjwCeFV2AB7HkS0sF2hCl6RL1k8=;FactId=22a3d3b9d821efb4b57c
```
# Repeated deletion facts resolve one preserved token-paste result
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Resolve repeated token paste deletion",
  "targetId": "worker",
  "path": "src/assert.hxx",
  "changeType": "modified"
}
```
## file src/assert.hxx
```cpp
#define ASSERT(x) Log("Assertion " #x " failed")
```
## diff change
```diff
diff --git a/src/assert.hxx b/src/assert.hxx
--- a/src/assert.hxx
+++ b/src/assert.hxx
@@ -1 +1 @@
-#define ASSERT(x) Log("Assertion " ## #x ## " failed")
+#define ASSERT(x) Log("Assertion " #x " failed")
```
## patterns
```json
[
  {
    "id": "remove-token-paste",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove token paste",
    "description": "Remove both repeated token-paste operators.",
    "find": {
      "kind": "exact",
      "pattern": "\"Assertion \" ## #x ## \" failed\""
    },
    "ensure": {
      "kind": "exact",
      "pattern": "\"Assertion \" #x \" failed\""
    }
  }
]
```
## expected
```text
File=src/assert.hxx
Regions=1
Instances=1
OccurrenceReferences=2
PhysicalOccurrences=2
PairedTargetDoubleBookings=0
Statuses=resolved:1,unresolved:0,unverified:0
Instance=remove-token-paste;Status=resolved;Reason=expected-produced;EditKey=WESIDZ/UwSSGnsh5jjE6celjBgFr/NfHC87swhwBZgM=;Occurrences=2
  Occurrence=find/source/old;Range=1:23-1:54;EditKey=WESIDZ/UwSSGnsh5jjE6celjBgFr/NfHC87swhwBZgM=;FactId=47e812786e03ed8b30b2
  Occurrence=ensure/target/new;Range=1:23-1:48;EditKey=WESIDZ/UwSSGnsh5jjE6celjBgFr/NfHC87swhwBZgM=;FactId=none
```
# Repeated JSON scalar multiplicity participates in fingerprints
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Preserve repeated labelled scalar multiplicity",
  "targetId": "config",
  "path": "config/routes.json",
  "changeType": "modified"
}
```
## file config/routes.json
```json
{"routes":[{"tag":"shared","handler":"value"},{"tag":"shared","tag":"shared","handler":"value"}]}
```
## diff change
```diff
diff --git a/config/routes.json b/config/routes.json
--- a/config/routes.json
+++ b/config/routes.json
@@ -1 +1 @@
-{"routes":[{"tag":"shared","tag":"shared","handler":"##value"},{"tag":"shared","handler":"##value"}]}
+{"routes":[{"tag":"shared","handler":"value"},{"tag":"shared","tag":"shared","handler":"value"}]}
```
## patterns
```json
[
  {
    "id": "multiplicity-json-routes",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove route value prefixes",
    "description": "One versus two occurrences of the same stable labelled scalar remain distinct identities.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=config/routes.json
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:2,unresolved:0,unverified:0
Instance=multiplicity-json-routes;Status=resolved;Reason=expected-produced;EditKey=w2NzJ1sGYa5mp1MHoS5yZO8Sgw3iPAIgJWkS+/N2n/0=;Occurrences=2
  Occurrence=find/source/old;Range=1:54-1:61;EditKey=w2NzJ1sGYa5mp1MHoS5yZO8Sgw3iPAIgJWkS+/N2n/0=;FactId=bacb70b1ee5599dda219
  Occurrence=ensure/target/new;Range=1:89-1:94;EditKey=w2NzJ1sGYa5mp1MHoS5yZO8Sgw3iPAIgJWkS+/N2n/0=;FactId=none
Instance=multiplicity-json-routes;Status=resolved;Reason=expected-produced;EditKey=w2NzJ1sGYa5mp1MHoS5yZO8Sgw3iPAIgJWkS+/N2n/0=;Occurrences=2
  Occurrence=find/source/old;Range=1:91-1:98;EditKey=w2NzJ1sGYa5mp1MHoS5yZO8Sgw3iPAIgJWkS+/N2n/0=;FactId=3381d168cb28e27013b8
  Occurrence=ensure/target/new;Range=1:39-1:44;EditKey=w2NzJ1sGYa5mp1MHoS5yZO8Sgw3iPAIgJWkS+/N2n/0=;FactId=a4bf6c63bfab1c73550f
```
# Repeated operator can remain while its peer is deleted
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Resolve one repeated token paste deletion",
  "targetId": "worker",
  "path": "src/assert.hxx",
  "changeType": "modified"
}
```
## file src/assert.hxx
```cpp
#define ASSERT(x) Log("Assertion " ## #x " failed")
```
## diff change
```diff
diff --git a/src/assert.hxx b/src/assert.hxx
--- a/src/assert.hxx
+++ b/src/assert.hxx
@@ -1 +1 @@
-#define ASSERT(x) Log("Assertion " ## #x ## " failed")
+#define ASSERT(x) Log("Assertion " ## #x " failed")
```
## patterns
```json
[
  {
    "id": "remove-second-token-paste",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove second token paste",
    "description": "Keep one repeated operator and remove the other.",
    "find": {
      "kind": "exact",
      "pattern": "\"Assertion \" ## #x ## \" failed\""
    },
    "ensure": {
      "kind": "exact",
      "pattern": "\"Assertion \" ## #x \" failed\""
    }
  }
]
```
## expected
```text
File=src/assert.hxx
Regions=1
Instances=1
OccurrenceReferences=2
PhysicalOccurrences=2
PairedTargetDoubleBookings=0
Statuses=resolved:1,unresolved:0,unverified:0
Instance=remove-second-token-paste;Status=resolved;Reason=expected-produced;EditKey=hnRVdAGrxGIUlUYjtF3goadXC32nxPyia8T25I1PoDM=;Occurrences=2
  Occurrence=find/source/old;Range=1:23-1:54;EditKey=hnRVdAGrxGIUlUYjtF3goadXC32nxPyia8T25I1PoDM=;FactId=301e30cb568a22ea8d71
  Occurrence=ensure/target/new;Range=1:23-1:51;EditKey=hnRVdAGrxGIUlUYjtF3goadXC32nxPyia8T25I1PoDM=;FactId=none
```
# Repeated sources without unique facts stay ambiguous
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Keep repeated source and target candidates ambiguous",
  "targetId": "worker",
  "path": "src/Text.cs",
  "changeType": "modified",
  "factTopology": "coalesce-replacement-facts"
}
```
## file src/Text.cs
```csharp
class Text
{
    const string Value = "old-z new-a new-b";
}
```
## diff change
```diff
diff --git a/src/Text.cs b/src/Text.cs
--- a/src/Text.cs
+++ b/src/Text.cs
@@ -1,4 +1,4 @@
 class Text
 {
-    const string Value = "old-a old-b old-c";
+    const string Value = "old-z new-a new-b";
 }
```
## patterns
```json
[
  {
    "id": "partial-remaining",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Reject repeated non-unique fact pairing",
    "description": "The surviving source pairs physically, but the remaining repeated sources and targets share one non-unique fact and cannot be correlated safely.",
    "globs": ["src/*.cs"],
    "find": {
      "kind": "regex",
      "pattern": "old-[a-z]",
      "example": "old-a"
    },
    "ensure": {
      "kind": "regex",
      "pattern": "new-[ab]",
      "example": "new-a"
    }
  }
]
```
## expected
```text
File=src/Text.cs
Regions=1
Instances=3
OccurrenceReferences=4
PhysicalOccurrences=6
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:1,unverified:2
Instance=partial-remaining;Status=unresolved;Reason=source-remains;EditKey=ct/+2YGWsl5ZScnVAPk44G3EwRVXnVvvchF5N4z6NTM=;Occurrences=2
  Occurrence=find/source/old;Range=3:27-3:32;EditKey=ct/+2YGWsl5ZScnVAPk44G3EwRVXnVvvchF5N4z6NTM=;FactId=7f3ea2aff74993827385-coalesced
  Occurrence=find/source/new;Range=3:27-3:32;EditKey=ct/+2YGWsl5ZScnVAPk44G3EwRVXnVvvchF5N4z6NTM=;FactId=7f3ea2aff74993827385-coalesced
Instance=partial-remaining;Status=unverified;Reason=ambiguous-attribution;EditKey=ct/+2YGWsl5ZScnVAPk44G3EwRVXnVvvchF5N4z6NTM=;Occurrences=1
  Occurrence=find/source/old;Range=3:33-3:38;EditKey=ct/+2YGWsl5ZScnVAPk44G3EwRVXnVvvchF5N4z6NTM=;FactId=7f3ea2aff74993827385-coalesced
Instance=partial-remaining;Status=unverified;Reason=ambiguous-attribution;EditKey=ct/+2YGWsl5ZScnVAPk44G3EwRVXnVvvchF5N4z6NTM=;Occurrences=1
  Occurrence=find/source/old;Range=3:39-3:44;EditKey=ct/+2YGWsl5ZScnVAPk44G3EwRVXnVvvchF5N4z6NTM=;FactId=7f3ea2aff74993827385-coalesced
```
# Repeated token deletion cannot cover unchanged text
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Reject uncovered text removal",
  "targetId": "worker",
  "path": "src/assert.hxx",
  "changeType": "modified"
}
```
## file src/assert.hxx
```cpp
#define ASSERT(x) Log("Assertion " #x " failed!")
```
## diff change
```diff
diff --git a/src/assert.hxx b/src/assert.hxx
--- a/src/assert.hxx
+++ b/src/assert.hxx
@@ -1 +1 @@
-#define ASSERT(x) Log("Assertion " ## #x ## " failed!")
+#define ASSERT(x) Log("Assertion " #x " failed!")
```
## patterns
```json
[
  {
    "id": "remove-token-paste-and-unchanged-text",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Do not claim unchanged text",
    "description": "Deletion facts cannot justify removing unchanged non-whitespace text from the source form.",
    "find": {
      "kind": "exact",
      "pattern": "Log(\"Assertion \" ## #x ## \" failed!\")"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "\"Assertion \" #x \" failed!\""
    }
  }
]
```
## expected
```text
File=src/assert.hxx
Regions=1
Instances=1
OccurrenceReferences=2
PhysicalOccurrences=2
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:0,unverified:1
Instance=remove-token-paste-and-unchanged-text;Status=unverified;Reason=fact-unavailable;EditKey=ySnFkHRpdOtxJne4md289tM54L0jvmTP7gymbwS95rI=;Occurrences=2
  Occurrence=find/source/old;Range=1:19-1:56;EditKey=ySnFkHRpdOtxJne4md289tM54L0jvmTP7gymbwS95rI=;FactId=7d573cb331467b78c485
  Occurrence=ensure/target/new;Range=1:23-1:49;EditKey=ySnFkHRpdOtxJne4md289tM54L0jvmTP7gymbwS95rI=;FactId=none
```
# Shared ambiguous target is not reused across sources
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Ambiguous target is not reused across sources",
  "targetId": "worker",
  "path": "src/Text.cs",
  "changeType": "modified"
}
```
## file src/Text.cs
```csharp
class Text
{
    const string Value = "new";
}
```
## diff change
```diff
diff --git a/src/Text.cs b/src/Text.cs
--- a/src/Text.cs
+++ b/src/Text.cs
@@ -1,4 +1,4 @@
 class Text
 {
-    const string Value = "old old";
+    const string Value = "new";
 }
```
## patterns
```json
[
  {
    "id": "shared-occurrence-replacement",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Replace repeated literal fragments",
    "description": "Two source occurrences and one target stay unverified without fabricating source-target pairs.",
    "globs": ["src/*.cs"],
    "find": {
      "kind": "exact",
      "pattern": "old"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "new"
    }
  }
]
```
## expected
```text
File=src/Text.cs
Regions=1
Instances=2
OccurrenceReferences=2
PhysicalOccurrences=3
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:0,unverified:2
Instance=shared-occurrence-replacement;Status=unverified;Reason=ambiguous-attribution;EditKey=ul7SOZ7FlBkxtKwUawhbgyO/vhD1J70YLd+PWaYaMYE=;Occurrences=1
  Occurrence=find/source/old;Range=3:27-3:30;EditKey=ul7SOZ7FlBkxtKwUawhbgyO/vhD1J70YLd+PWaYaMYE=;FactId=460a8d2291e6f15345b6
Instance=shared-occurrence-replacement;Status=unverified;Reason=ambiguous-attribution;EditKey=ul7SOZ7FlBkxtKwUawhbgyO/vhD1J70YLd+PWaYaMYE=;Occurrences=1
  Occurrence=find/source/old;Range=3:31-3:34;EditKey=ul7SOZ7FlBkxtKwUawhbgyO/vhD1J70YLd+PWaYaMYE=;FactId=f2e928e7eb8ba311cfa0
```
# Slot-backed regex forms capture replacement
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Slot-backed regex forms capture replacement",
  "targetId": "worker",
  "path": "src/Worker.cs",
  "changeType": "modified"
}
```
## file src/Worker.cs
```csharp
class Worker
{
    void Run()
    {
        NewCall(user);
    }
}
```
## diff change
```diff
diff --git a/src/Worker.cs b/src/Worker.cs
--- a/src/Worker.cs
+++ b/src/Worker.cs
@@ -2,6 +2,6 @@ class Worker
 {
     void Run()
     {
-        OldCall(user);
+        NewCall(user);
     }
 }
```
## patterns
```json
[
  {
    "id": "slot-backed-call",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Replace captured call",
    "description": "Use a placeholder-backed regular expression.",
    "find": {
      "kind": "regex",
      "pattern": "OldCall\\([^)]+\\);",
      "placeholders": ["argument"]
    },
    "ensure": {
      "kind": "regex",
      "pattern": "NewCall\\([^)]+\\);",
      "placeholders": ["argument"]
    }
  }
]
```
## expected
```text
File=src/Worker.cs
Regions=1
Instances=1
OccurrenceReferences=2
PhysicalOccurrences=2
PairedTargetDoubleBookings=0
Statuses=resolved:1,unresolved:0,unverified:0
Instance=slot-backed-call;Status=resolved;Reason=expected-produced;EditKey=2oLciPqYEIvRkn1TvilrJ63KKit7iHZy8w4KM/PQMD0=;Occurrences=2
  Occurrence=find/source/old;Range=5:9-5:23;EditKey=2oLciPqYEIvRkn1TvilrJ63KKit7iHZy8w4KM/PQMD0=;FactId=c0e1a141b0afd55a7bea
  Occurrence=ensure/target/new;Range=5:9-5:23;EditKey=2oLciPqYEIvRkn1TvilrJ63KKit7iHZy8w4KM/PQMD0=;FactId=c0e1a141b0afd55a7bea
```
# Source remains and wrong replacement stay unresolved
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Source remains and wrong replacement stay unresolved",
  "targetId": "worker",
  "path": "src/Worker.cs",
  "changeType": "modified"
}
```
## file src/Worker.cs
```csharp
class Worker
{
    void Run() => OldCall(2);
}
```
## diff change
```diff
diff --git a/src/Worker.cs b/src/Worker.cs
--- a/src/Worker.cs
+++ b/src/Worker.cs
@@ -1,4 +1,4 @@
 class Worker
 {
-    void Run() => OldCall(1);
+    void Run() => OldCall(2);
 }
```
## patterns
```json
[
  {
    "id": "delete-old-family",
    "patternRole": "expected-pattern",
    "operation": "delete",
    "title": "Remove all old calls",
    "description": "The broad old-call family must disappear.",
    "globs": ["src/*.cs"],
    "find": {
      "kind": "regex",
      "pattern": "OldCall\\([^)]+\\);",
      "example": "OldCall(value);"
    }
  },
  {
    "id": "replace-with-right-call",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Produce right call",
    "description": "The exact source must become the expected call.",
    "globs": ["src/*.cs"],
    "find": {
      "kind": "exact",
      "pattern": "OldCall(1);"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "RightCall();"
    }
  }
]
```
## expected
```text
File=src/Worker.cs
Regions=1
Instances=2
OccurrenceReferences=3
PhysicalOccurrences=3
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:2,unverified:0
Instance=delete-old-family;Status=unresolved;Reason=source-remains;EditKey=OuGJrLRBB2Iz/sjgd8scO2Y8Ax5xoLELUDtzL75OKQk=;Occurrences=2
  Occurrence=find/source/old;Range=3:19-3:30;EditKey=OuGJrLRBB2Iz/sjgd8scO2Y8Ax5xoLELUDtzL75OKQk=;FactId=f0bb69782392ebce62be
  Occurrence=find/source/new;Range=3:19-3:30;EditKey=OuGJrLRBB2Iz/sjgd8scO2Y8Ax5xoLELUDtzL75OKQk=;FactId=f0bb69782392ebce62be
Instance=replace-with-right-call;Status=unresolved;Reason=expected-missing;EditKey=OuGJrLRBB2Iz/sjgd8scO2Y8Ax5xoLELUDtzL75OKQk=;Occurrences=1
  Occurrence=find/source/old;Range=3:19-3:30;EditKey=OuGJrLRBB2Iz/sjgd8scO2Y8Ax5xoLELUDtzL75OKQk=;FactId=f0bb69782392ebce62be
```
# Source revision reuse invalidation and no carry-forward
## scenario
```json
{
  "operation": "revision-semantics"
}
```
## analysis
```json
{
  "goal": "Source revision reuse invalidation and no carry-forward",
  "targetId": "worker",
  "path": "src/Worker.cs",
  "firstCaptureId": "capture-source-a",
  "secondCaptureId": "capture-source-b",
  "observedAt": "2026-06-01T12:00:00Z",
  "firstPassSummary": "Changed source revision.",
  "unchangedPassSummary": "Unchanged source revision.",
  "secondPassSummary": "Replaced source revision with no current diffs.",
  "changeType": "modified"
}
```
## file src/Worker.cs
```csharp
class Worker
{
    void Run() => NewCall();
}
```
## diff change
```diff
diff --git a/src/Worker.cs b/src/Worker.cs
--- a/src/Worker.cs
+++ b/src/Worker.cs
@@ -1,4 +1,4 @@
 class Worker
 {
-    void Run() => OldCall();
+    void Run() => NewCall();
 }
```
## patterns
```json
[
  {
    "id": "revision-replacement",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Replace call",
    "description": "Materialize instances only for the current source revision.",
    "find": {
      "kind": "exact",
      "pattern": "OldCall();"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "NewCall();"
    }
  }
]
```
## expected
```text
First=SourceRevision:1,Instances:1
Unchanged=SourceRevision:1,Instances:1,Reused:True
Changed=SourceRevision:2,InstancesBeforeMaterialize:0
Rematerialized=Instances:0,CarryForward:False
```
# Stable YAML structural paths survive preceding insertion
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Correlate a YAML value after lines are inserted before it",
  "targetId": "config",
  "path": "config/settings.yaml",
  "changeType": "modified"
}
```
## file config/settings.yaml
```yaml
preamble: true
first: "value"
second: "keep"
```
## diff change
```diff
diff --git a/config/settings.yaml b/config/settings.yaml
--- a/config/settings.yaml
+++ b/config/settings.yaml
@@ -1,2 +1,3 @@
-first: "##value"
+preamble: true
+first: "value"
 second: "keep"
```
## patterns
```json
[
  {
    "id": "shifted-yaml-value",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove shifted YAML value prefix",
    "description": "The named mapping path remains stable when unrelated lines are inserted before it.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=config/settings.yaml
Regions=2
Instances=1
OccurrenceReferences=2
PhysicalOccurrences=2
PairedTargetDoubleBookings=0
Statuses=resolved:1,unresolved:0,unverified:0
Instance=shifted-yaml-value;Status=resolved;Reason=expected-produced;EditKey=i43j2BckPzkSXVPUJWMszP7DgNa6y5Hbjmx617p/oLQ=;Occurrences=2
  Occurrence=find/source/old;Range=1:9-1:16;EditKey=i43j2BckPzkSXVPUJWMszP7DgNa6y5Hbjmx617p/oLQ=;FactId=fd71475beb0b86981ef9
  Occurrence=ensure/target/new;Range=2:9-2:14;EditKey=i43j2BckPzkSXVPUJWMszP7DgNa6y5Hbjmx617p/oLQ=;FactId=none
```
# Unique facts resolve despite unknown owners
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Let unique exact facts survive unknown overloaded owners",
  "targetId": "worker",
  "path": "src/Ambiguous.cs",
  "changeType": "modified",
  "includeSyntaxIdentity": true
}
```
## file src/Ambiguous.cs
```csharp
class Ambiguous
{
    void Run(int value)
    {
        NewCall(value);
        OldCall(2);
    }
    void Run(string value)
    {
        NewCall(value);
    }
}
```
## diff change
```diff
diff --git a/src/Ambiguous.cs b/src/Ambiguous.cs
--- a/src/Ambiguous.cs
+++ b/src/Ambiguous.cs
@@ -1,11 +1,11 @@
 class Ambiguous
 {
     void Run(int value)
     {
-        OldCall(value);
+        NewCall(value);
         OldCall(2);
     }
     void Run(string value)
     {
-        OldCall(value);
+        NewCall(value);
     }
 }
```
## patterns
```json
[
  {
    "id": "ambiguous-owner-residual",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Replace calls through exact facts",
    "description": "Each edit has one exact source and target fact, so unavailable overloaded-owner identity does not veto the replacement.",
    "find": {
      "kind": "regex",
      "pattern": "OldCall\\([^)]+\\);",
      "example": "OldCall(value);"
    },
    "ensure": {
      "kind": "regex",
      "pattern": "NewCall\\([^)]+\\);",
      "example": "NewCall(value);"
    }
  }
]
```
## expected
```text
File=src/Ambiguous.cs
Regions=2
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:2,unresolved:0,unverified:0
PhysicalIdentity=find/old/5:9;SemanticOwner=none;SyntaxPath=none
PhysicalIdentity=find/old/10:9;SemanticOwner=none;SyntaxPath=none
PhysicalIdentity=ensure/new/5:9;SemanticOwner=none;SyntaxPath=none
PhysicalIdentity=ensure/new/10:9;SemanticOwner=none;SyntaxPath=none
Instance=ambiguous-owner-residual;Status=resolved;Reason=expected-produced;EditKey=ambiguous:GZiSUs6vopHQ222Rsg8HJVDYWRMWM0l1DH/ney7I+Ew=;Occurrences=2
  Occurrence=find/source/old;Range=10:9-10:24;EditKey=ambiguous:GZiSUs6vopHQ222Rsg8HJVDYWRMWM0l1DH/ney7I+Ew=;FactId=7a25a6cd6b955f6aaf53
    SemanticOwner=none;SyntaxPath=none
  Occurrence=ensure/target/new;Range=10:9-10:24;EditKey=ambiguous:GZiSUs6vopHQ222Rsg8HJVDYWRMWM0l1DH/ney7I+Ew=;FactId=7a25a6cd6b955f6aaf53
    SemanticOwner=none;SyntaxPath=none
Instance=ambiguous-owner-residual;Status=resolved;Reason=expected-produced;EditKey=ambiguous:Po4kic1g4GDA0d4PHST/U+CCNHMAGJcCE33jPhw31/U=;Occurrences=2
  Occurrence=find/source/old;Range=5:9-5:24;EditKey=ambiguous:Po4kic1g4GDA0d4PHST/U+CCNHMAGJcCE33jPhw31/U=;FactId=7d2e4e3eb6ee7972e6b2
    SemanticOwner=none;SyntaxPath=none
  Occurrence=ensure/target/new;Range=5:9-5:24;EditKey=ambiguous:Po4kic1g4GDA0d4PHST/U+CCNHMAGJcCE33jPhw31/U=;FactId=7d2e4e3eb6ee7972e6b2
    SemanticOwner=none;SyntaxPath=none
```
# Unique shared facts pair corresponding replacements
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Unique shared facts pair corresponding replacements",
  "targetId": "worker",
  "path": "src/Text.cs",
  "changeType": "modified"
}
```
## file src/Text.cs
```csharp
class Text
{
    static readonly string[] Values = ["new-a", "new-b"];
}
```
## diff change
```diff
diff --git a/src/Text.cs b/src/Text.cs
--- a/src/Text.cs
+++ b/src/Text.cs
@@ -1,4 +1,4 @@
 class Text
 {
-    static readonly string[] Values = ["old-a", "old-b"];
+    static readonly string[] Values = ["new-a", "new-b"];
 }
```
## patterns
```json
[
  {
    "id": "fact-pairing",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Pair by unique shared fact",
    "description": "Each source occurrence pairs with the target selected by the same fact.",
    "globs": ["src/*.cs"],
    "find": {
      "kind": "regex",
      "pattern": "old-[ab]",
      "example": "old-a"
    },
    "ensure": {
      "kind": "regex",
      "pattern": "new-[ab]",
      "example": "new-a"
    }
  }
]
```
## expected
```text
File=src/Text.cs
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:2,unresolved:0,unverified:0
Instance=fact-pairing;Status=resolved;Reason=expected-produced;EditKey=WoOQ6RiyEOyNJxExdnxURcMgq6B5uygWkAuIgrXTIfk=;Occurrences=2
  Occurrence=find/source/old;Range=3:41-3:46;EditKey=WoOQ6RiyEOyNJxExdnxURcMgq6B5uygWkAuIgrXTIfk=;FactId=bb8d2e86646cfe617397
  Occurrence=ensure/target/new;Range=3:41-3:46;EditKey=WoOQ6RiyEOyNJxExdnxURcMgq6B5uygWkAuIgrXTIfk=;FactId=bb8d2e86646cfe617397
Instance=fact-pairing;Status=resolved;Reason=expected-produced;EditKey=WoOQ6RiyEOyNJxExdnxURcMgq6B5uygWkAuIgrXTIfk=;Occurrences=2
  Occurrence=find/source/old;Range=3:50-3:55;EditKey=WoOQ6RiyEOyNJxExdnxURcMgq6B5uygWkAuIgrXTIfk=;FactId=6a46d5a98408a1ce774e
  Occurrence=ensure/target/new;Range=3:50-3:55;EditKey=WoOQ6RiyEOyNJxExdnxURcMgq6B5uygWkAuIgrXTIfk=;FactId=6a46d5a98408a1ce774e
```
# Unique unchanged JSON fields align reordered anonymous siblings
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Align reordered anonymous JSON objects through unchanged unique fields",
  "targetId": "config",
  "path": "config/routes.json",
  "changeType": "modified"
}
```
## file config/routes.json
```json
{"routes":[{"handler":"value","rank":1},{"handler":"value","rank":2}]}
```
## diff change
```diff
diff --git a/config/routes.json b/config/routes.json
--- a/config/routes.json
+++ b/config/routes.json
@@ -1 +1 @@
-{"routes":[{"handler":"##value","rank":2},{"handler":"##value","rank":1}]}
+{"routes":[{"handler":"value","rank":1},{"handler":"value","rank":2}]}
```
## patterns
```json
[
  {
    "id": "discriminated-json-routes",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove route value prefixes",
    "description": "Unique unchanged rank fields identify reordered anonymous objects without using sibling positions.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=config/routes.json
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:2,unresolved:0,unverified:0
Instance=discriminated-json-routes;Status=resolved;Reason=expected-produced;EditKey=Mtouw55YAS6rqBY2sP84kx2yeDRwMLb6dZGIMM8gqEo=;Occurrences=2
  Occurrence=find/source/old;Range=1:24-1:31;EditKey=Mtouw55YAS6rqBY2sP84kx2yeDRwMLb6dZGIMM8gqEo=;FactId=3abdd02772734321746b
  Occurrence=ensure/target/new;Range=1:53-1:58;EditKey=Mtouw55YAS6rqBY2sP84kx2yeDRwMLb6dZGIMM8gqEo=;FactId=7e811c677419020daee5
Instance=discriminated-json-routes;Status=resolved;Reason=expected-produced;EditKey=Mtouw55YAS6rqBY2sP84kx2yeDRwMLb6dZGIMM8gqEo=;Occurrences=2
  Occurrence=find/source/old;Range=1:55-1:62;EditKey=Mtouw55YAS6rqBY2sP84kx2yeDRwMLb6dZGIMM8gqEo=;FactId=c1a0d2311f70bbb245c2
  Occurrence=ensure/target/new;Range=1:24-1:29;EditKey=Mtouw55YAS6rqBY2sP84kx2yeDRwMLb6dZGIMM8gqEo=;FactId=e6548c613fd4de90dd85
```
# Unique unchanged XML attributes align reordered sibling elements
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Align reordered XML elements through unchanged unique attributes",
  "targetId": "config",
  "path": "config/routes.xml",
  "changeType": "modified",
  "includeSyntaxIdentity": true
}
```
## file config/routes.xml
```xml
<routes>
  <route owner="route" rank="1"><handler>value</handler></route>
  <route owner="route" rank="2"><handler>value</handler></route>
</routes>
```
## diff change
```diff
diff --git a/config/routes.xml b/config/routes.xml
--- a/config/routes.xml
+++ b/config/routes.xml
@@ -1,4 +1,4 @@
 <routes>
-  <route owner="route" rank="2"><handler>##value</handler></route>
-  <route owner="route" rank="1"><handler>##value</handler></route>
+  <route owner="route" rank="1"><handler>value</handler></route>
+  <route owner="route" rank="2"><handler>value</handler></route>
 </routes>
```
## patterns
```json
[
  {
    "id": "discriminated-xml-routes",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove route value prefixes",
    "description": "Unique unchanged rank attributes identify reordered sibling elements without using sibling positions.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=config/routes.xml
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:2,unresolved:0,unverified:0
PhysicalIdentity=find/old/2:42;SemanticOwner=Scope:element:routes>Scope:element:route#a:8c4d9710681fe14975c7ba371a199cf6ff1e91238f85b32f6fddf7d660add596:1;SyntaxPath=root:Scope:element~Scope:element:routes>Interior:content>Scope:element~Scope:element:route#a:8c4d9710681fe14975c7ba371a199cf6ff1e91238f85b32f6fddf7d660add596:1
PhysicalIdentity=find/old/3:42;SemanticOwner=Scope:element:routes>Scope:element:route#a:59e56fea4099b1e7af93d6f50fe3f30fb5d2f810b2a51283a747b32629dbc4da:1;SyntaxPath=root:Scope:element~Scope:element:routes>Interior:content>Scope:element~Scope:element:route#a:59e56fea4099b1e7af93d6f50fe3f30fb5d2f810b2a51283a747b32629dbc4da:1
PhysicalIdentity=ensure/new/2:42;SemanticOwner=Scope:element:routes>Scope:element:route#a:59e56fea4099b1e7af93d6f50fe3f30fb5d2f810b2a51283a747b32629dbc4da:1;SyntaxPath=root:Scope:element~Scope:element:routes>Interior:content>Scope:element~Scope:element:route#a:59e56fea4099b1e7af93d6f50fe3f30fb5d2f810b2a51283a747b32629dbc4da:1
PhysicalIdentity=ensure/new/3:42;SemanticOwner=Scope:element:routes>Scope:element:route#a:8c4d9710681fe14975c7ba371a199cf6ff1e91238f85b32f6fddf7d660add596:1;SyntaxPath=root:Scope:element~Scope:element:routes>Interior:content>Scope:element~Scope:element:route#a:8c4d9710681fe14975c7ba371a199cf6ff1e91238f85b32f6fddf7d660add596:1
Instance=discriminated-xml-routes;Status=resolved;Reason=expected-produced;EditKey=idR5ACE1QI80GYUnZaq4bJJrDqwHOOhR6UxjYdT0USY=;Occurrences=2
  Occurrence=find/source/old;Range=2:42-2:49;EditKey=idR5ACE1QI80GYUnZaq4bJJrDqwHOOhR6UxjYdT0USY=;FactId=ad1e377bbf6933a94ca8
    SemanticOwner=Scope:element:routes>Scope:element:route#a:8c4d9710681fe14975c7ba371a199cf6ff1e91238f85b32f6fddf7d660add596:1;SyntaxPath=root:Scope:element~Scope:element:routes>Interior:content>Scope:element~Scope:element:route#a:8c4d9710681fe14975c7ba371a199cf6ff1e91238f85b32f6fddf7d660add596:1
  Occurrence=ensure/target/new;Range=3:42-3:47;EditKey=idR5ACE1QI80GYUnZaq4bJJrDqwHOOhR6UxjYdT0USY=;FactId=15aa6d86531def989127
    SemanticOwner=Scope:element:routes>Scope:element:route#a:8c4d9710681fe14975c7ba371a199cf6ff1e91238f85b32f6fddf7d660add596:1;SyntaxPath=root:Scope:element~Scope:element:routes>Interior:content>Scope:element~Scope:element:route#a:8c4d9710681fe14975c7ba371a199cf6ff1e91238f85b32f6fddf7d660add596:1
Instance=discriminated-xml-routes;Status=resolved;Reason=expected-produced;EditKey=idR5ACE1QI80GYUnZaq4bJJrDqwHOOhR6UxjYdT0USY=;Occurrences=2
  Occurrence=find/source/old;Range=3:42-3:49;EditKey=idR5ACE1QI80GYUnZaq4bJJrDqwHOOhR6UxjYdT0USY=;FactId=5c4d804a0cf732b53bf9
    SemanticOwner=Scope:element:routes>Scope:element:route#a:59e56fea4099b1e7af93d6f50fe3f30fb5d2f810b2a51283a747b32629dbc4da:1;SyntaxPath=root:Scope:element~Scope:element:routes>Interior:content>Scope:element~Scope:element:route#a:59e56fea4099b1e7af93d6f50fe3f30fb5d2f810b2a51283a747b32629dbc4da:1
  Occurrence=ensure/target/new;Range=2:42-2:47;EditKey=idR5ACE1QI80GYUnZaq4bJJrDqwHOOhR6UxjYdT0USY=;FactId=7c216ece334ab292d9e2
    SemanticOwner=Scope:element:routes>Scope:element:route#a:59e56fea4099b1e7af93d6f50fe3f30fb5d2f810b2a51283a747b32629dbc4da:1;SyntaxPath=root:Scope:element~Scope:element:routes>Interior:content>Scope:element~Scope:element:route#a:59e56fea4099b1e7af93d6f50fe3f30fb5d2f810b2a51283a747b32629dbc4da:1
```
# Unique unchanged YAML fields align reordered sequence entries
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Align reordered YAML entries through unchanged unique fields",
  "targetId": "config",
  "path": "config/routes.yaml",
  "changeType": "modified",
  "includeSyntaxIdentity": true
}
```
## file config/routes.yaml
```yaml
routes: [{ handler: value, rank: 1 }, { handler: value, rank: 2 }]
```
## diff change
```diff
diff --git a/config/routes.yaml b/config/routes.yaml
--- a/config/routes.yaml
+++ b/config/routes.yaml
@@ -1 +1 @@
-routes: [{ handler: "##value", rank: 2 }, { handler: "##value", rank: 1 }]
+routes: [{ handler: value, rank: 1 }, { handler: value, rank: 2 }]
```
## patterns
```json
[
  {
    "id": "discriminated-yaml-routes",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove route value prefixes",
    "description": "Unique unchanged rank fields identify reordered sequence entries without using sibling positions.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=config/routes.yaml
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:2,unresolved:0,unverified:0
PhysicalIdentity=find/old/1:22;SemanticOwner=Scope:block_node:$anonymous;SyntaxPath=Interior:document>Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:routes>value:Interior:flow_node>Interior:flow_sequence>Interior:flow_node#a:8776d41c459877d970e89d59a3af68f547180e0393e1091cebbf1aafe1e88ec0:1
PhysicalIdentity=find/old/1:55;SemanticOwner=Scope:block_node:$anonymous;SyntaxPath=Interior:document>Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:routes>value:Interior:flow_node>Interior:flow_sequence>Interior:flow_node#a:e8ee5d569d5677793a416ccc41c6725dd3e79ba8095eea1a426d726e0cb8e4f9:1
PhysicalIdentity=ensure/new/1:21;SemanticOwner=Scope:block_node:$anonymous;SyntaxPath=Interior:document>Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:routes>value:Interior:flow_node>Interior:flow_sequence>Interior:flow_node#a:e8ee5d569d5677793a416ccc41c6725dd3e79ba8095eea1a426d726e0cb8e4f9:1
PhysicalIdentity=ensure/new/1:50;SemanticOwner=Scope:block_node:$anonymous;SyntaxPath=Interior:document>Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:routes>value:Interior:flow_node>Interior:flow_sequence>Interior:flow_node#a:8776d41c459877d970e89d59a3af68f547180e0393e1091cebbf1aafe1e88ec0:1
Instance=discriminated-yaml-routes;Status=resolved;Reason=expected-produced;EditKey=mlObBZhWowdgGw/wCwzit9z4jvkPyIQZI4glbBpomFc=;Occurrences=2
  Occurrence=find/source/old;Range=1:22-1:29;EditKey=mlObBZhWowdgGw/wCwzit9z4jvkPyIQZI4glbBpomFc=;FactId=7a9ca192afdfd1300ee1
    SemanticOwner=Scope:block_node:$anonymous;SyntaxPath=Interior:document>Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:routes>value:Interior:flow_node>Interior:flow_sequence>Interior:flow_node#a:8776d41c459877d970e89d59a3af68f547180e0393e1091cebbf1aafe1e88ec0:1
  Occurrence=ensure/target/new;Range=1:50-1:55;EditKey=mlObBZhWowdgGw/wCwzit9z4jvkPyIQZI4glbBpomFc=;FactId=f53c38acec2e7bd4deb7
    SemanticOwner=Scope:block_node:$anonymous;SyntaxPath=Interior:document>Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:routes>value:Interior:flow_node>Interior:flow_sequence>Interior:flow_node#a:8776d41c459877d970e89d59a3af68f547180e0393e1091cebbf1aafe1e88ec0:1
Instance=discriminated-yaml-routes;Status=resolved;Reason=expected-produced;EditKey=mlObBZhWowdgGw/wCwzit9z4jvkPyIQZI4glbBpomFc=;Occurrences=2
  Occurrence=find/source/old;Range=1:55-1:62;EditKey=mlObBZhWowdgGw/wCwzit9z4jvkPyIQZI4glbBpomFc=;FactId=5a8fc30798bbf0660ed7
    SemanticOwner=Scope:block_node:$anonymous;SyntaxPath=Interior:document>Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:routes>value:Interior:flow_node>Interior:flow_sequence>Interior:flow_node#a:e8ee5d569d5677793a416ccc41c6725dd3e79ba8095eea1a426d726e0cb8e4f9:1
  Occurrence=ensure/target/new;Range=1:21-1:26;EditKey=mlObBZhWowdgGw/wCwzit9z4jvkPyIQZI4glbBpomFc=;FactId=186ea5d71c505265f908
    SemanticOwner=Scope:block_node:$anonymous;SyntaxPath=Interior:document>Scope:block_node>Interior:block_mapping>Interior:block_mapping_pair~Interior:block_mapping_pair:routes>value:Interior:flow_node>Interior:flow_sequence>Interior:flow_node#a:e8ee5d569d5677793a416ccc41c6725dd3e79ba8095eea1a426d726e0cb8e4f9:1
```
# Unknown target owners keep source verdict unverified
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Keep present targets with unknown owners unverified",
  "targetId": "worker",
  "path": "src/UnknownTargets.cs",
  "changeType": "modified"
}
```
## file src/UnknownTargets.cs
```csharp
sealed class UnknownTargets {
    void Source() { Use("gone"); }
    void Run(int value) { Use("value"); }
    void Run(string value) { Use("value"); }
}
```
## diff change
```diff
diff --git a/src/UnknownTargets.cs b/src/UnknownTargets.cs
--- a/src/UnknownTargets.cs
+++ b/src/UnknownTargets.cs
@@ -1,5 +1,5 @@
-class UnknownTargets {
-    void Source() { Use("##value"); }
-    void Run(int value) { Use("old"); }
-    void Run(string value) { Use("old"); }
+sealed class UnknownTargets {
+    void Source() { Use("gone"); }
+    void Run(int value) { Use("value"); }
+    void Run(string value) { Use("value"); }
 }
```
## patterns
```json
[
  {
    "id": "unknown-target-owner",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Correlate a target with an uncertain owner",
    "description": "Physically present targets under duplicate owners stay unverified rather than being reported missing.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=src/UnknownTargets.cs
Regions=1
Instances=1
OccurrenceReferences=1
PhysicalOccurrences=5
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:0,unverified:1
Instance=unknown-target-owner;Status=unverified;Reason=ambiguous-attribution;EditKey=+BALhF+K+j4/sQYuQoos9jmpIc7MHhzZBt9eSlwS4QY=;Occurrences=1
  Occurrence=find/source/old;Range=2:26-2:33;EditKey=+BALhF+K+j4/sQYuQoos9jmpIc7MHhzZBt9eSlwS4QY=;FactId=9dec6206b59952825d08
```
# XML pattern occurrences retain parser shapes
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Correlate XML pattern occurrences with parser shapes",
  "targetId": "config",
  "path": "config/values.xml",
  "changeType": "modified",
  "includeShapes": true
}
```
## file config/values.xml
```xml
<root><first>value</first><second>value</second></root>
```
## diff change
```diff
diff --git a/config/values.xml b/config/values.xml
--- a/config/values.xml
+++ b/config/values.xml
@@ -1 +1 @@
-<root><first>##value</first><second>##value</second></root>
+<root><first>value</first><second>value</second></root>
```
## patterns
```json
[
  {
    "id": "xml-value-prefixes",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove XML value prefixes",
    "description": "Anonymous XML text uses exact facts and retains XML parser shapes.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=config/values.xml
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:2,unresolved:0,unverified:0
Instance=xml-value-prefixes;Status=resolved;Reason=expected-produced;EditKey=FfeKTLLd2TTH/Ac5s/oTHXFPCFS7JBhAfmOle2960L0=;Occurrences=2
  Occurrence=find/source/old;Range=1:14-1:21;EditKey=FfeKTLLd2TTH/Ac5s/oTHXFPCFS7JBhAfmOle2960L0=;FactId=f743d153e26fd60c6464
    Shapes=Language:xml;Items:syntactic:01d76bae387f,concrete:26f09c172e50
  Occurrence=ensure/target/new;Range=1:14-1:19;EditKey=FfeKTLLd2TTH/Ac5s/oTHXFPCFS7JBhAfmOle2960L0=;FactId=none
    Shapes=Language:xml;Items:syntactic:01d76bae387f,concrete:7b8d3a61cf5d
Instance=xml-value-prefixes;Status=resolved;Reason=expected-produced;EditKey=FfeKTLLd2TTH/Ac5s/oTHXFPCFS7JBhAfmOle2960L0=;Occurrences=2
  Occurrence=find/source/old;Range=1:37-1:44;EditKey=FfeKTLLd2TTH/Ac5s/oTHXFPCFS7JBhAfmOle2960L0=;FactId=1bb2df1551b449316038
    Shapes=Language:xml;Items:syntactic:01d76bae387f,concrete:26f09c172e50
  Occurrence=ensure/target/new;Range=1:35-1:40;EditKey=FfeKTLLd2TTH/Ac5s/oTHXFPCFS7JBhAfmOle2960L0=;FactId=none
    Shapes=Language:xml;Items:syntactic:01d76bae387f,concrete:7b8d3a61cf5d
```
# YAML pattern occurrences retain parser shapes
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Correlate YAML pattern occurrences with parser shapes",
  "targetId": "config",
  "path": "config/values.yaml",
  "changeType": "modified",
  "includeShapes": true
}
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
## patterns
```json
[
  {
    "id": "yaml-value-prefixes",
    "patternRole": "expected-pattern",
    "operation": "replace",
    "title": "Remove YAML value prefixes",
    "description": "Anonymous YAML scalars use exact facts and retain YAML parser shapes.",
    "find": {
      "kind": "exact",
      "pattern": "##value"
    },
    "ensure": {
      "kind": "exact",
      "pattern": "value"
    }
  }
]
```
## expected
```text
File=config/values.yaml
Regions=1
Instances=2
OccurrenceReferences=4
PhysicalOccurrences=4
PairedTargetDoubleBookings=0
Statuses=resolved:2,unresolved:0,unverified:0
Instance=yaml-value-prefixes;Status=resolved;Reason=expected-produced;EditKey=IZbncyRWveQkk/EvOHS5cpfTNJ2/2Dtxvui0EXLDsNI=;Occurrences=2
  Occurrence=find/source/old;Range=1:9-1:16;EditKey=IZbncyRWveQkk/EvOHS5cpfTNJ2/2Dtxvui0EXLDsNI=;FactId=944dc75ca189f903225d
    Shapes=Language:yaml;Items:syntactic:be6b028db8e4,concrete:86ed2fd9a3ec
  Occurrence=ensure/target/new;Range=1:9-1:14;EditKey=IZbncyRWveQkk/EvOHS5cpfTNJ2/2Dtxvui0EXLDsNI=;FactId=none
    Shapes=Language:yaml;Items:syntactic:be6b028db8e4,concrete:86ed2fd9a3ec
Instance=yaml-value-prefixes;Status=resolved;Reason=expected-produced;EditKey=IZbncyRWveQkk/EvOHS5cpfTNJ2/2Dtxvui0EXLDsNI=;Occurrences=2
  Occurrence=find/source/old;Range=2:10-2:17;EditKey=IZbncyRWveQkk/EvOHS5cpfTNJ2/2Dtxvui0EXLDsNI=;FactId=7eca540b0bdb8c47de4e
    Shapes=Language:yaml;Items:syntactic:be6b028db8e4,concrete:86ed2fd9a3ec
  Occurrence=ensure/target/new;Range=2:10-2:15;EditKey=IZbncyRWveQkk/EvOHS5cpfTNJ2/2Dtxvui0EXLDsNI=;FactId=none
    Shapes=Language:yaml;Items:syntactic:be6b028db8e4,concrete:86ed2fd9a3ec
```
# Zero-change occurrences and unlisted repository files are ignored
## scenario
```json
{
  "operation": "analyze-change"
}
```
## analysis
```json
{
  "goal": "Untouched occurrences and unlisted repository files are ignored",
  "targetId": "worker",
  "path": "src/Worker.cs",
  "changeType": "modified"
}
```
## file src/Worker.cs
```csharp
class Worker
{
    void Run()
    {
        OldCall();
        Updated();
    }
}
```
## file src/Unchanged.cs
```csharp
class Unchanged
{
    void Run() => OldCall();
}
```
## diff change
```diff
diff --git a/src/Worker.cs b/src/Worker.cs
--- a/src/Worker.cs
+++ b/src/Worker.cs
@@ -3,6 +3,6 @@ class Worker
     void Run()
     {
         OldCall();
-        Original();
+        Updated();
     }
 }
```
## patterns
```json
[
  {
    "id": "untouched-old-call",
    "patternRole": "expected-pattern",
    "operation": "delete",
    "title": "Remove old call",
    "description": "Only occurrences intersecting the supplied changed lines are candidates.",
    "globs": ["src/*.cs"],
    "find": {
      "kind": "exact",
      "pattern": "OldCall();"
    }
  }
]
```
## expected
```text
File=src/Worker.cs
Regions=1
Instances=0
OccurrenceReferences=0
PhysicalOccurrences=0
PairedTargetDoubleBookings=0
Statuses=resolved:0,unresolved:0,unverified:0
```
