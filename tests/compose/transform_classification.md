# AST regions keep changed C++ parents with multiple children
## scenario
```json
{ "operation": "analyze-file-regions" }
```
## diff change
```diff
diff --git a/src/Worker.cpp b/src/Worker.cpp
--- a/src/Worker.cpp
+++ b/src/Worker.cpp
@@ -1,4 +1,4 @@
-class Worker {
-    void First() { OldOne(); }
-    void Second() { OldTwo(); }
+class Worker final {
+    void First() { NewOne(); }
+    void Second() { NewTwo(); }
 };
```
## file src/Worker.cpp
```cpp
class Worker final {
    void First() { NewOne(); }
    void Second() { NewTwo(); }
};
```
## expected
```text
File=src/Worker.cpp
Language=cpp
Fallback=None
BeforeRoot=translation_unit
AfterRoot=translation_unit
Regions=1
1: -1,3 +1,3 class Worker { => class Worker final {
```
# AST regions keep changed parents with multiple children
## scenario
```json
{ "operation": "analyze-file-regions" }
```
## diff change
```diff
diff --git a/src/Worker.cs b/src/Worker.cs
--- a/src/Worker.cs
+++ b/src/Worker.cs
@@ -1,4 +1,4 @@
-class Worker {
-    void First() { OldOne(); }
-    void Second() { OldTwo(); }
+sealed class Worker {
+    void First() { NewOne(); }
+    void Second() { NewTwo(); }
 }
```
## file src/Worker.cs
```csharp
sealed class Worker {
    void First() { NewOne(); }
    void Second() { NewTwo(); }
}
```
## expected
```text
File=src/Worker.cs
Language=csharp
Fallback=None
BeforeRoot=compilation_unit
AfterRoot=compilation_unit
Regions=1
1: -1,3 +1,3 class Worker { => sealed class Worker {
```
# AST regions keep inserted parents with multiple children
## scenario
```json
{ "operation": "analyze-file-regions" }
```
## diff change
```diff
diff --git a/src/Generated.cs b/src/Generated.cs
--- a/src/Generated.cs
+++ b/src/Generated.cs
@@ -1 +1,6 @@
 namespace Demo;
+class Generated
+{
+    void First() {}
+    void Second() {}
+}
```
## file src/Generated.cs
```csharp
namespace Demo;
class Generated
{
    void First() {}
    void Second() {}
}
```
## expected
```text
File=src/Generated.cs
Language=csharp
Fallback=None
BeforeRoot=compilation_unit
AfterRoot=compilation_unit
Regions=1
1: -1,0 +2,5  => class Generated
```
# AST regions partially align named sibling owners
## scenario
```json
{ "operation": "analyze-file-regions" }
```
## diff change
```diff
diff --git a/src/MockHelper.hpp b/src/MockHelper.hpp
--- a/src/MockHelper.hpp
+++ b/src/MockHelper.hpp
@@ -1,2 +1,4 @@
-#define AUTOMOCK2(old, fn) auto fn##args
-#define AUTOMOCK2_ALLTHREADS(old, fn) auto fn##args
+#define AUTOMOCK2(old, fn) auto fn args
+#define AUTOMOCK2_ALLTHREADS(old, fn) auto fn args
+#define AUTOMOCK_JOIN(a, b) AUTOMOCK_JOIN_I(a, b)
+#define AUTOMOCK_JOIN_I(a, b) a ## b
```
## file src/MockHelper.hpp
```cpp
#define AUTOMOCK2(old, fn) auto fn args
#define AUTOMOCK2_ALLTHREADS(old, fn) auto fn args
#define AUTOMOCK_JOIN(a, b) AUTOMOCK_JOIN_I(a, b)
#define AUTOMOCK_JOIN_I(a, b) a ## b
```
## expected
```text
File=src/MockHelper.hpp
Language=cpp
Fallback=None
BeforeRoot=translation_unit
AfterRoot=translation_unit
Regions=3
1: -1,1 +1,1 #define AUTOMOCK2(old, fn) auto fn##args => #define AUTOMOCK2(old, fn) auto fn args
2: -2,1 +2,1 #define AUTOMOCK2_ALLTHREADS(old, fn) auto fn##args => #define AUTOMOCK2_ALLTHREADS(old, fn) auto fn args
3: -2,0 +3,2  => #define AUTOMOCK_JOIN(a, b) AUTOMOCK_JOIN_I(a, b)
```
# AST regions partially align owners inserted before matches
## scenario
```json
{
  "operation": "analyze-file-regions",
  "selectionIndex": 1
}
```
## diff change
```diff
diff --git a/src/Leading.hpp b/src/Leading.hpp
--- a/src/Leading.hpp
+++ b/src/Leading.hpp
@@ -1,2 +1,3 @@
-#define FIRST(x) x##one
-#define SECOND(x) x##two
+#define HELPER(x) x
+#define FIRST(x) x one
+#define SECOND(x) x two
```
## file src/Leading.hpp
```cpp
#define HELPER(x) x
#define FIRST(x) x one
#define SECOND(x) x two
```
## expected
```text
File=src/Leading.hpp
Language=cpp
Fallback=None
BeforeRoot=translation_unit
AfterRoot=translation_unit
Regions=3
1: -0,0 +1,1  => #define HELPER(x) x
2: -1,1 +2,1 #define FIRST(x) x##one => #define FIRST(x) x one
3: -2,1 +3,1 #define SECOND(x) x##two => #define SECOND(x) x two
Selected=@@ -0,0 +1 @@|+#define HELPER(x) x
```
# AST regions partially align trailing deleted owners
## scenario
```json
{
  "operation": "analyze-file-regions",
  "selectionIndex": 3
}
```
## diff change
```diff
diff --git a/src/Trailing.hpp b/src/Trailing.hpp
--- a/src/Trailing.hpp
+++ b/src/Trailing.hpp
@@ -1,4 +1,2 @@
-#define FIRST(x) x##one
-#define SECOND(x) x##two
-#define LEGACY_ONE(x) x
-#define LEGACY_TWO(x) x
+#define FIRST(x) x one
+#define SECOND(x) x two
```
## file src/Trailing.hpp
```cpp
#define FIRST(x) x one
#define SECOND(x) x two
```
## expected
```text
File=src/Trailing.hpp
Language=cpp
Fallback=None
BeforeRoot=translation_unit
AfterRoot=translation_unit
Regions=3
1: -1,1 +1,1 #define FIRST(x) x##one => #define FIRST(x) x one
2: -2,1 +2,1 #define SECOND(x) x##two => #define SECOND(x) x two
3: -3,2 +2,0 #define LEGACY_ONE(x) x =>
Selected=@@ -3,2 +2,0 @@|-#define LEGACY_ONE(x) x|-#define LEGACY_TWO(x) x
```
# AST regions preserve duplicate named siblings
## scenario
```json
{ "operation": "analyze-file-regions" }
```
## diff change
```diff
diff --git a/src/Duplicates.hpp b/src/Duplicates.hpp
--- a/src/Duplicates.hpp
+++ b/src/Duplicates.hpp
@@ -1,2 +1,2 @@
-#define DUPLICATE(x) x##one
-#define DUPLICATE(x) x##two
+#define DUPLICATE(x) x one
+#define DUPLICATE(x) x two
```
## file src/Duplicates.hpp
```cpp
#define DUPLICATE(x) x one
#define DUPLICATE(x) x two
```
## expected
```text
File=src/Duplicates.hpp
Language=cpp
Fallback=None
BeforeRoot=translation_unit
AfterRoot=translation_unit
Regions=1
1: -1,2 +1,2 #define DUPLICATE(x) x##one => #define DUPLICATE(x) x one
```
# AST regions preserve reordered named siblings
## scenario
```json
{ "operation": "analyze-file-regions" }
```
## diff change
```diff
diff --git a/src/Reordered.cs b/src/Reordered.cs
--- a/src/Reordered.cs
+++ b/src/Reordered.cs
@@ -1,4 +1,4 @@
 class Reordered {
-    void First() { OldOne(); }
-    void Second() { OldTwo(); }
+    void Second() { NewTwo(); }
+    void First() { NewOne(); }
 }
```
## file src/Reordered.cs
```csharp
class Reordered {
    void Second() { NewTwo(); }
    void First() { NewOne(); }
}
```
## expected
```text
File=src/Reordered.cs
Language=csharp
Fallback=None
BeforeRoot=compilation_unit
AfterRoot=compilation_unit
Regions=1
1: -2,2 +2,2 void First() { OldOne(); } => void Second() { NewTwo(); }
```
# AST regions refine repeated JSON entries
## scenario
```json
{ "operation": "analyze-file-regions", "selectionIndex": 1 }
```
## diff change
```diff
diff --git a/config/assemblies.json b/config/assemblies.json
--- a/config/assemblies.json
+++ b/config/assemblies.json
@@ -1,7 +1,7 @@
 {
   "assemblies": [
-    "net9.0/A.dll",
-    "net9.0/B.dll",
-    "net9.0/C.dll"
+    "net10.0/A.dll",
+    "net10.0/B.dll",
+    "net10.0/C.dll"
   ]
 }
```
## file config/assemblies.json
```json
{
  "assemblies": [
    "net10.0/A.dll",
    "net10.0/B.dll",
    "net10.0/C.dll"
  ]
}
```
## expected
```text
File=config/assemblies.json
Language=json
Fallback=None
BeforeRoot=document
AfterRoot=document
Regions=3
1: -3,1 +3,1 "net9.0/A.dll", => "net10.0/A.dll",
2: -4,1 +4,1 "net9.0/B.dll", => "net10.0/B.dll",
3: -5,1 +5,1 "net9.0/C.dll" => "net10.0/C.dll"
Selected=@@ -3 +3 @@|-    "net9.0/A.dll",|+    "net10.0/A.dll",
```
# AST regions render ambiguous repeated JSON entries
## scenario
```json
{ "operation": "analyze-file-regions", "selectionIndex": 2 }
```
## diff change
```diff
diff --git a/config/repeated.json b/config/repeated.json
--- a/config/repeated.json
+++ b/config/repeated.json
@@ -1,6 +1,6 @@
 {
   "assemblies": [
-    "net9.0/Shared.dll",
-    "net9.0/Shared.dll"
+    "net10.0/Shared.dll",
+    "net10.0/Shared.dll"
   ]
 }
```
## file config/repeated.json
```json
{
  "assemblies": [
    "net10.0/Shared.dll",
    "net10.0/Shared.dll"
  ]
}
```
## expected
```text
File=config/repeated.json
Language=json
Fallback=None
BeforeRoot=document
AfterRoot=document
Regions=2
1: -3,1 +3,1 "net9.0/Shared.dll", => "net10.0/Shared.dll",
2: -4,1 +4,1 "net9.0/Shared.dll" => "net10.0/Shared.dll"
Selected=@@ -4 +4 @@|-    "net9.0/Shared.dll"|+    "net10.0/Shared.dll"
```
# AST regions retain multiline C# statements
## scenario
```json
{ "operation": "analyze-file-regions" }
```
## diff change
```diff
diff --git a/src/Sample.cs b/src/Sample.cs
--- a/src/Sample.cs
+++ b/src/Sample.cs
@@ -2,8 +2,8 @@
 {
     void Configure()
     {
-        var result = Create(
-            oldValue,
+        var updated = Create(
+            newValue,
             options);
     }
 }
```
## file src/Sample.cs
```csharp
class Sample
{
    void Configure()
    {
        var updated = Create(
            newValue,
            options);
    }
}
```
## expected
```text
File=src/Sample.cs
Language=csharp
Fallback=None
BeforeRoot=compilation_unit
AfterRoot=compilation_unit
Regions=1
1: -5,2 +5,2 var result = Create( => var updated = Create(
```
# AST regions split C++ out-of-line functions after signature changes
## scenario
```json
{
  "operation": "analyze-file-regions",
  "selectionIndex": 3
}
```
## diff change
```diff
diff --git a/src/Values.cpp b/src/Values.cpp
--- a/src/Values.cpp
+++ b/src/Values.cpp
@@ -1,2 +1,3 @@
-void Values::First(int value) { Use(value); }
-void Values::Second(int value) { Use(value); }
+void Values::First(long value) { Use(value); }
+void Values::Second(long value) { Use(value); }
+void Values::Helper() { Use(0); }
```
## file src/Values.cpp
```cpp
void Values::First(long value) { Use(value); }
void Values::Second(long value) { Use(value); }
void Values::Helper() { Use(0); }
```
## expected
```text
File=src/Values.cpp
Language=cpp
Fallback=None
BeforeRoot=translation_unit
AfterRoot=translation_unit
Regions=3
1: -1,1 +1,1 void Values::First(int value) { Use(value); } => void Values::First(long value) { Use(value); }
2: -2,1 +2,1 void Values::Second(int value) { Use(value); } => void Values::Second(long value) { Use(value); }
3: -2,0 +3,1  => void Values::Helper() { Use(0); }
Selected=@@ -2,0 +3 @@|+void Values::Helper() { Use(0); }
```
# AST regions split changed C++ sibling methods
## scenario
```json
{ "operation": "analyze-file-regions" }
```
## diff change
```diff
diff --git a/src/Siblings.cpp b/src/Siblings.cpp
--- a/src/Siblings.cpp
+++ b/src/Siblings.cpp
@@ -1,4 +1,4 @@
 class Siblings {
-    void First() { OldOne(); }
-    void Second() { OldTwo(); }
+    void First() { NewOne(); }
+    void Second() { NewTwo(); }
 };
```
## file src/Siblings.cpp
```cpp
class Siblings {
    void First() { NewOne(); }
    void Second() { NewTwo(); }
};
```
## expected
```text
File=src/Siblings.cpp
Language=cpp
Fallback=None
BeforeRoot=translation_unit
AfterRoot=translation_unit
Regions=2
1: -2,1 +2,1 void First() { OldOne(); } => void First() { NewOne(); }
2: -3,1 +3,1 void Second() { OldTwo(); } => void Second() { NewTwo(); }
```
# AST regions split changed sibling methods
## scenario
```json
{ "operation": "analyze-file-regions" }
```
## diff change
```diff
diff --git a/src/Siblings.cs b/src/Siblings.cs
--- a/src/Siblings.cs
+++ b/src/Siblings.cs
@@ -1,4 +1,4 @@
 class Siblings {
-    void First() { OldOne(); }
-    void Second() { OldTwo(); }
+    void First() { NewOne(); }
+    void Second() { NewTwo(); }
 }
```
## file src/Siblings.cs
```csharp
class Siblings {
    void First() { NewOne(); }
    void Second() { NewTwo(); }
}
```
## expected
```text
File=src/Siblings.cs
Language=csharp
Fallback=None
BeforeRoot=compilation_unit
AfterRoot=compilation_unit
Regions=2
1: -2,1 +2,1 void First() { OldOne(); } => void First() { NewOne(); }
2: -3,1 +3,1 void Second() { OldTwo(); } => void Second() { NewTwo(); }
```
# AST regions use line nodes for unsupported languages
## scenario
```json
{ "operation": "analyze-file-regions" }
```
## diff change
```diff
diff --git a/content/sample.unknown b/content/sample.unknown
--- a/content/sample.unknown
+++ b/content/sample.unknown
@@ -1,3 +1,3 @@
-first old
-second old
-third old
+first new
+second new
+third new
```
## file content/sample.unknown
```text
first new
second new
third new
```
## expected
```text
File=content/sample.unknown
Language=text
Fallback=UnrecognizedLanguage
BeforeRoot=text_file
AfterRoot=text_file
Regions=3
1: -1,1 +1,1 first old => first new
2: -2,1 +2,1 second old => second new
3: -3,1 +3,1 third old => third new
```
# Classifier diff regions expose before and after shapes
## scenario
```json
{ "operation": "classify-diff-regions" }
```
## diff change
```diff
diff --git a/src/Worker.cs b/src/Worker.cs
--- a/src/Worker.cs
+++ b/src/Worker.cs
@@ -1,5 +1,5 @@
 class Worker {
     void Run() {
-        OldCall();
+        if (enabled) { NewCall(); }
     }
 }
```
## file src/Worker.cs
```csharp
class Worker {
    void Run() {
        if (enabled) { NewCall(); }
    }
}
```
## expected
```text
File=src/Worker.cs
Language=csharp
Regions=1
1: -3,1 +3,1 Kind=Source
BeforeShape=expression_statement(invocation_expression(function=identifier,arguments=argument_list((,))),;)
AfterShape=if_statement(if,(,condition=identifier,),consequence=block({,expression_statement(invocation_expression(function=identifier,arguments=argument_list((,))),;),}))
```
# Classifier vectors across inputs
## scenario
```json
{ "operation": "classify-diff-vectors", "summaryOnly": true }
```
## diff classifier-language-comments.diff
```diff
diff --git a/src/language/sample.py b/src/language/sample.py
--- a/src/language/sample.py
+++ b/src/language/sample.py
@@ -1,5 +1,5 @@
 def ratio(total, divisor):
-    value = total // divisor # old ratio
+    value = total // divisor # new ratio
     text = 'literal // still string'
     return value
diff --git a/src/language/query.sql b/src/language/query.sql
--- a/src/language/query.sql
+++ b/src/language/query.sql
@@ -1,4 +1,4 @@
 select name -- keep comment shape
 from items
-where label = 'literal -- old';
+where label = 'literal -- new';
```
## diff classifier-migration-string-conversions.diff
```diff
diff --git a/src/migrations/logging.cpp b/src/migrations/logging.cpp
--- a/src/migrations/logging.cpp
+++ b/src/migrations/logging.cpp
@@ -1,5 +1,5 @@
 void log_display(Name displayName) {
-    LogMessage(MSG_FAILURE, displayName);
+    LogMessage(MSG_FAILURE, displayName.GetString());
 }
@@ -8,5 +8,5 @@
 void log_share(Name shareName) {
-    DialogError(parent, ERR_SHARE, shareName);
+    DialogError(parent, ERR_SHARE, shareName.GetString());
 }
diff --git a/src/migrations/cstr.cpp b/src/migrations/cstr.cpp
--- a/src/migrations/cstr.cpp
+++ b/src/migrations/cstr.cpp
@@ -1,4 +1,4 @@
-trace->Info(L"record %u", *name);
+trace->Info(L"record %S", (*name).c_str());
```
## diff classifier-token-paste.diff
```diff
diff --git a/src/paste/alpha.cpp b/src/paste/alpha.cpp
--- a/src/paste/alpha.cpp
+++ b/src/paste/alpha.cpp
@@ -10,4 +10,4 @@
 int read_alpha(Source source) {
-    return source->##member;
+    return source->member;
 }
diff --git a/src/paste/beta.cpp b/src/paste/beta.cpp
--- a/src/paste/beta.cpp
+++ b/src/paste/beta.cpp
@@ -20,4 +20,4 @@
 int read_beta(Source source) {
-    return source  ->  ##  field;
+    return source -> field;
 }
```
## diff classifier-operator-numbers.diff
```diff
diff --git a/src/operators/numbers.rs b/src/operators/numbers.rs
--- a/src/operators/numbers.rs
+++ b/src/operators/numbers.rs
@@ -1,7 +1,7 @@
-value = 1+a;
+value = 1-a;
-value = 1.0 + 2.5;
+value = 1.0 + 3.5;
-value = 1e-3 + delta;
+value = 1e+3 + delta;
-value = 0x10_u32 + delta;
+value = 0x20_u32 + delta;
-value = 123u32 + delta;
+value = 124u32 + delta;
-value = 1u32+a;
+value = 1u32-a;
```
## diff classifier-state-migration.diff
```diff
diff --git a/src/polyglot/lang_alpha.cs b/src/polyglot/lang_alpha.cs
--- a/src/polyglot/lang_alpha.cs
+++ b/src/polyglot/lang_alpha.cs
@@ -1,6 +1,6 @@
-root.State = AstFileState.DeclarationsFound;
-root.State = AstFileState.TypesBound;
-root.State = AstFileState.NamesBound;
+file.State.SetDeclaredNames();
+file.State.SetBoundTypes();
+file.State.SetBoundNames();
diff --git a/src/polyglot/lang_beta.cs b/src/polyglot/lang_beta.cs
--- a/src/polyglot/lang_beta.cs
+++ b/src/polyglot/lang_beta.cs
@@ -10,6 +10,6 @@
-root.State = AstFileState.DeclarationsFound;
-root.State = AstFileState.TypesBound;
-root.State = AstFileState.NamesBound;
+file.State.SetDeclaredNames();
+file.State.SetBoundTypes();
+file.State.SetBoundNames();
diff --git a/src/polyglot/lang_tail.cs b/src/polyglot/lang_tail.cs
--- a/src/polyglot/lang_tail.cs
+++ b/src/polyglot/lang_tail.cs
@@ -20,5 +20,5 @@
-root.State = AstFileState.DeclarationsFound;
-root.State = AstFileState.TypesBound;
+file.State.SetDeclaredNames();
+file.State.SetBoundTypes();
diff --git a/src/polyglot/lang_extra.cs b/src/polyglot/lang_extra.cs
--- a/src/polyglot/lang_extra.cs
+++ b/src/polyglot/lang_extra.cs
@@ -30,4 +30,6 @@
-root.State = AstFileState.DeclarationsFound;
+file.State.SetDeclaredNames();
+LanguageBindings["alpha"] = LanguageBindings["beta"];
+LanguageBindings["gamma"] = LanguageBindings["delta"];
```
## diff classifier-include-insertion.diff
```diff
diff --git a/src/includes/alpha.c b/src/includes/alpha.c
--- a/src/includes/alpha.c
+++ b/src/includes/alpha.c
@@ -1,3 +1,4 @@
+#include <alpha/header.h>
 int alpha(void);
diff --git a/src/includes/beta.c b/src/includes/beta.c
--- a/src/includes/beta.c
+++ b/src/includes/beta.c
@@ -1,3 +1,4 @@
+#include <beta/header.h>
 int beta(void);
diff --git a/src/includes/gamma.c b/src/includes/gamma.c
--- a/src/includes/gamma.c
+++ b/src/includes/gamma.c
@@ -1,3 +1,5 @@
+#include <gamma/first.h>
+#include <gamma/second.h>
 int gamma(void);
```
## expected
```text
Input=classifier-language-comments.diff;Files=2;Regions=2
File=src/language/sample.py;Regions=1
File=src/language/query.sql;Regions=1
Input=classifier-migration-string-conversions.diff;Files=2;Regions=3
File=src/migrations/logging.cpp;Regions=2
File=src/migrations/cstr.cpp;Regions=1
Input=classifier-token-paste.diff;Files=2;Regions=2
File=src/paste/alpha.cpp;Regions=1
File=src/paste/beta.cpp;Regions=1
Input=classifier-operator-numbers.diff;Files=1;Regions=1
File=src/operators/numbers.rs;Regions=1
Input=classifier-state-migration.diff;Files=4;Regions=4
File=src/polyglot/lang_alpha.cs;Regions=1
File=src/polyglot/lang_beta.cs;Regions=1
File=src/polyglot/lang_tail.cs;Regions=1
File=src/polyglot/lang_extra.cs;Regions=1
Input=classifier-include-insertion.diff;Files=3;Regions=3
File=src/includes/alpha.c;Regions=1
File=src/includes/beta.c;Regions=1
File=src/includes/gamma.c;Regions=1
```
# Classifier vectors casts and qualifications
## scenario
```json
{ "operation": "classify-diff-vectors" }
```
## diff classifier-migration-casts-qualifications.diff
```diff
diff --git a/src/migrations/casts.cpp b/src/migrations/casts.cpp
--- a/src/migrations/casts.cpp
+++ b/src/migrations/casts.cpp
@@ -1,5 +1,5 @@
 void write_app(Name appName) {
-    WriteInfo(LIST_MODULES, appName);
+    WriteInfo(LIST_MODULES, static_cast<LPCTSTR>(appName));
 }
@@ -8,5 +8,5 @@
 void write_file(Module module) {
-    WriteInfo(LIST_FILE, module.fileName);
+    WriteInfo(LIST_FILE, static_cast<LPCTSTR>(module.fileName));
 }
diff --git a/src/migrations/qualification.cpp b/src/migrations/qualification.cpp
--- a/src/migrations/qualification.cpp
+++ b/src/migrations/qualification.cpp
@@ -1,5 +1,5 @@
 const Case cases[] = {
-    { 7, true, &CaseSeven, "case" },
+    { 7, true, &FixtureSuite::CaseSeven, "case" },
 };
@@ -8,4 +8,4 @@
 bool run(Object object, Output output) {
-    return Forward(&ReadValue, object, output);
+    return Forward(&Widget::ReadValue, object, output);
 }
```
## expected
```text
Input=classifier-migration-casts-qualifications.diff;Files=2;Regions=4
File=src/migrations/casts.cpp;Regions=2
Entry=1;Old=2,1;New=2;Kind=Source;EditShape=6e34d8775cec
BeforeShapes=cpp[syntactic:0416c3a4427e,concrete:93afa706b6ea]
AfterShapes=cpp[syntactic:313634b20306,concrete:6dcfe336c8b7]
Entry=2;Old=9,1;New=9;Kind=Source;EditShape=6847dd398a5f
BeforeShapes=cpp[syntactic:79e656a0f974,concrete:dad8273416d9]
AfterShapes=cpp[syntactic:bab77821b374,concrete:93a043f098ac]
File=src/migrations/qualification.cpp;Regions=2
Entry=1;Old=2,1;New=2;Kind=Source;EditShape=cf5f0fc2a265
BeforeShapes=cpp[syntactic:65070871a3bb,concrete:2d150cf3ea78]
AfterShapes=cpp[syntactic:a77bf7685fea,concrete:426ce45f2cfa]
Entry=2;Old=9,1;New=9;Kind=Source;EditShape=ea4a81781bc8
BeforeShapes=cpp[syntactic:473b81932214,concrete:2f2dfcd327cf]
AfterShapes=cpp[syntactic:3e4387b2e6e2,concrete:f13a392621a8]
```
# Classifier vectors config and malformed literals
## scenario
```json
{ "operation": "classify-diff-vectors" }
```
## diff classifier-config-edits.diff
```diff
diff --git a/src/config/widget.xml b/src/config/widget.xml
--- a/src/config/widget.xml
+++ b/src/config/widget.xml
@@ -1,3 +1,3 @@
-<item name="alpha"><!-- hidden --></item>
+<item name="alpha" enabled="true"><!-- hidden --></item>
 <item name="beta" />
diff --git a/src/config/settings.json b/src/config/settings.json
--- a/src/config/settings.json
+++ b/src/config/settings.json
@@ -1,3 +1,3 @@
-{"name":"alpha"}
+{"name":"alpha","enabled":true}
```
## diff classifier-malformed-literals.diff
```diff
diff --git a/src/language/broken.cs b/src/language/broken.cs
--- a/src/language/broken.cs
+++ b/src/language/broken.cs
@@ -1,4 +1,4 @@
-var name = "unterminated // not a comment
+var name = "closed";
 var next = value; // comment
```
## expected
```text
Input=classifier-config-edits.diff;Files=2;Regions=2
File=src/config/widget.xml;Regions=1
Entry=1;Old=1,1;New=1;Kind=Source;EditShape=139a9b1400da
BeforeShapes=xml[syntactic:9610ffdc1493,concrete:097499c65593]
AfterShapes=xml[syntactic:b5203ef91c26,concrete:402ec4417c68]
File=src/config/settings.json;Regions=1
Entry=1;Old=1,1;New=1;Kind=Source;EditShape=3dbdada41cc3
BeforeShapes=json[syntactic:b02346e651a6,concrete:7378d010118f]
AfterShapes=json[syntactic:4b772ca80504,concrete:92dd7d932d21]
Input=classifier-malformed-literals.diff;Files=1;Regions=1
File=src/language/broken.cs;Regions=1
Entry=1;Old=1,1;New=1;Kind=Source;EditShape=9aa79504e797
BeforeShapes=csharp[syntactic:85e2f10e7ebe,concrete:237bd3a2708e]
AfterShapes=csharp[syntactic:2603921bb64c,concrete:864032b55f4f]
```
# Classifier vectors include insertions
## scenario
```json
{ "operation": "classify-diff-vectors" }
```
## diff classifier-include-insertion.diff
```diff
diff --git a/src/includes/alpha.c b/src/includes/alpha.c
--- a/src/includes/alpha.c
+++ b/src/includes/alpha.c
@@ -1,3 +1,4 @@
+#include <alpha/header.h>
 int alpha(void);
diff --git a/src/includes/beta.c b/src/includes/beta.c
--- a/src/includes/beta.c
+++ b/src/includes/beta.c
@@ -1,3 +1,4 @@
+#include <beta/header.h>
 int beta(void);
diff --git a/src/includes/gamma.c b/src/includes/gamma.c
--- a/src/includes/gamma.c
+++ b/src/includes/gamma.c
@@ -1,3 +1,5 @@
+#include <gamma/first.h>
+#include <gamma/second.h>
 int gamma(void);
```
## expected
```text
Input=classifier-include-insertion.diff;Files=3;Regions=3
File=src/includes/alpha.c;Regions=1
Entry=1;Old=1,0;New=1;Kind=Source;EditShape=c5344a28a0c4
BeforeShapes=none
AfterShapes=c[syntactic:59ed004d9760,concrete:3c8a3a2402f5]
File=src/includes/beta.c;Regions=1
Entry=1;Old=1,0;New=1;Kind=Source;EditShape=c5344a28a0c4
BeforeShapes=none
AfterShapes=c[syntactic:59ed004d9760,concrete:d59c0420f202]
File=src/includes/gamma.c;Regions=1
Entry=1;Old=1,0;New=1;Kind=Source;EditShape=da396140a6fe
BeforeShapes=none
AfterShapes=c[syntactic:49cef481bdc7,concrete:b1bb28c37322]
```
# Classifier vectors mechanical whitespace
## scenario
```json
{ "operation": "classify-diff-vectors" }
```
## diff classifier-mechanical-whitespace.diff
```diff
diff --git a/src/mechanical.cpp b/src/mechanical.cpp
--- a/src/mechanical.cpp
+++ b/src/mechanical.cpp
@@ -1,3 +1,3 @@
 int main() {
-    return value + 1;
+  return value + 1;
 }
diff --git a/src/semantic.cpp b/src/semantic.cpp
--- a/src/semantic.cpp
+++ b/src/semantic.cpp
@@ -1,3 +1,3 @@
 void run() {
-  old_call(value);
+  new_call(value);
 }
diff --git a/src/blank-line-removed.cpp b/src/blank-line-removed.cpp
--- a/src/blank-line-removed.cpp
+++ b/src/blank-line-removed.cpp
@@ -1,3 +1,2 @@
 int first();
-
 int second();
diff --git a/src/blank-line-added.cpp b/src/blank-line-added.cpp
--- a/src/blank-line-added.cpp
+++ b/src/blank-line-added.cpp
@@ -1,2 +1,3 @@
 int first();
+
 int second();
```
## expected
```text
Input=classifier-mechanical-whitespace.diff;Files=4;Regions=4
File=src/mechanical.cpp;Regions=1
Entry=1;Old=2,1;New=2;Kind=WhitespaceOnly;EditShape=68c72dfa3f00
BeforeShapes=cpp[syntactic:470ccdd23430,concrete:7cc39df49189]
AfterShapes=cpp[syntactic:470ccdd23430,concrete:7cc39df49189]
File=src/semantic.cpp;Regions=1
Entry=1;Old=2,1;New=2;Kind=Source;EditShape=7a0519001099
BeforeShapes=cpp[syntactic:a3fed3c94e0b,concrete:540632eee1fa]
AfterShapes=cpp[syntactic:a3fed3c94e0b,concrete:213b88d418c8]
File=src/blank-line-removed.cpp;Regions=1
Entry=1;Old=2,1;New=1;Kind=WhitespaceOnly;EditShape=685770853902
BeforeShapes=none
AfterShapes=none
File=src/blank-line-added.cpp;Regions=1
Entry=1;Old=1,0;New=2;Kind=WhitespaceOnly;EditShape=685770853902
BeforeShapes=none
AfterShapes=none
```
# Classifier vectors operator and collision shapes
## scenario
```json
{ "operation": "classify-diff-vectors" }
```
## diff classifier-operator-numbers.diff
```diff
diff --git a/src/operators/numbers.rs b/src/operators/numbers.rs
--- a/src/operators/numbers.rs
+++ b/src/operators/numbers.rs
@@ -1,7 +1,7 @@
-value = 1+a;
+value = 1-a;
-value = 1.0 + 2.5;
+value = 1.0 + 3.5;
-value = 1e-3 + delta;
+value = 1e+3 + delta;
-value = 0x10_u32 + delta;
+value = 0x20_u32 + delta;
-value = 123u32 + delta;
+value = 124u32 + delta;
-value = 1u32+a;
+value = 1u32-a;
```
## diff classifier-operator-templates.diff
```diff
diff --git a/src/operators/templates.cpp b/src/operators/templates.cpp
--- a/src/operators/templates.cpp
+++ b/src/operators/templates.cpp
@@ -1,6 +1,6 @@
-Map<string, Vector<Item> > values;
+Map<string, Vector<Item>> values;
-using Alias = Handler<Map<Key, Vector<Value>>>;
+using Alias = Handler<Map<Key, Vector<Value> > >;
-target := source ?? fallback;
+target := source ??= fallback;
-range = start .. end .. next;
+range = start ..= end .. next;
-score = base * exponent | normalize;
+score = base ** exponent |> normalize;
```
## diff classifier-operator-macro-collision.diff
```diff
diff --git a/src/operators/macro.h b/src/operators/macro.h
--- a/src/operators/macro.h
+++ b/src/operators/macro.h
@@ -1,4 +1,4 @@
-#define JOIN(left, right) left ## right
+#define JOIN(left, right) left##right
 #define TEXT(x) #x
 value = JOIN(alpha, beta);
diff --git a/src/operators/collision.cpp b/src/operators/collision.cpp
--- a/src/operators/collision.cpp
+++ b/src/operators/collision.cpp
@@ -1,4 +1,4 @@
-a + -> c;
+a - c;
-a + c;
+a -> - c;
```
## expected
```text
Input=classifier-operator-numbers.diff;Files=1;Regions=1
File=src/operators/numbers.rs;Regions=1
Entry=1;Old=1,6;New=1;Kind=Source;EditShape=7ca866d12179
BeforeShapes=rust[syntactic:8f4f27e572ff,concrete:1d1553690100]
AfterShapes=rust[syntactic:bf9ddf7c067a,concrete:9e1d24c65073]
Input=classifier-operator-templates.diff;Files=1;Regions=1
File=src/operators/templates.cpp;Regions=1
Entry=1;Old=1,5;New=1;Kind=Source;EditShape=1266c5376d15
BeforeShapes=cpp[syntactic:87784ab6bf3a,concrete:113e0f84f20d]
AfterShapes=cpp[syntactic:638e0152c35d,concrete:7ce67a099aa3]
Input=classifier-operator-macro-collision.diff;Files=2;Regions=2
File=src/operators/macro.h;Regions=1
Entry=1;Old=1,1;New=1;Kind=WhitespaceOnly;EditShape=fa680c94a548
BeforeShapes=c[syntactic:fe9fd0f0d312,concrete:79e3ff43421b]
AfterShapes=c[syntactic:fe9fd0f0d312,concrete:c0c601364c24]
File=src/operators/collision.cpp;Regions=1
Entry=1;Old=1,2;New=1;Kind=Source;EditShape=904ace273d0d
BeforeShapes=cpp[syntactic:11cab72c2b57,concrete:4aa8ed417060]
AfterShapes=cpp[syntactic:a995986bfba9,concrete:c8afe5e7a1cf]
```
# Classifier vectors parses quoted diff paths
## scenario
```json
{ "operation": "classify-diff-vectors" }
```
## diff classifier-diff-paths.diff
```diff
diff --git "a/src paths/space file.cpp" "b/src paths/space file.cpp"
--- "a/src paths/space file.cpp"
+++ "b/src paths/space file.cpp"
@@ -1,4 +1,4 @@
-LogValue(item);
+LogValue(item.GetText());
diff --git "a/C:\\temp\\old path.cpp" "b/C:\\temp\\new path.cpp"
--- "a/C:\\temp\\old path.cpp"
+++ "b/C:\\temp\\new path.cpp"
@@ -1,4 +1,4 @@
-Call(value);
+Call(context, value);
```
## expected
```text
Input=classifier-diff-paths.diff;Files=2;Regions=2
File=src paths/space file.cpp;Regions=1
Entry=1;Old=1,1;New=1;Kind=Source;EditShape=a4a194bfb6cb
BeforeShapes=cpp[syntactic:a3fed3c94e0b,concrete:282707c40a69]
AfterShapes=cpp[syntactic:984038a4af8d,concrete:388557ff554d]
File=C:\\temp\\new path.cpp;Regions=1
Entry=1;Old=1,1;New=1;Kind=Source;EditShape=73e32cd4904f
BeforeShapes=cpp[syntactic:a3fed3c94e0b,concrete:3edae1c4be66]
AfterShapes=cpp[syntactic:0416c3a4427e,concrete:78087a1a3927]
```
# Classifier vectors profiles comments and strings
## scenario
```json
{ "operation": "classify-diff-vectors" }
```
## diff classifier-language-comments.diff
```diff
diff --git a/src/language/sample.py b/src/language/sample.py
--- a/src/language/sample.py
+++ b/src/language/sample.py
@@ -1,5 +1,5 @@
 def ratio(total, divisor):
-    value = total // divisor # old ratio
+    value = total // divisor # new ratio
     text = 'literal // still string'
     return value
diff --git a/src/language/query.sql b/src/language/query.sql
--- a/src/language/query.sql
+++ b/src/language/query.sql
@@ -1,4 +1,4 @@
 select name -- keep comment shape
 from items
-where label = 'literal -- old';
+where label = 'literal -- new';
```
## diff classifier-language-strings.diff
```diff
diff --git a/src/language/client.ts b/src/language/client.ts
--- a/src/language/client.ts
+++ b/src/language/client.ts
@@ -1,5 +1,5 @@
 const url = `https://example.test/path//item`;
-const next = value ?? fallback; // tail
+const next = value ??= fallback; // tail
 send(url, next);
diff --git a/src/language/lifetime.rs b/src/language/lifetime.rs
--- a/src/language/lifetime.rs
+++ b/src/language/lifetime.rs
@@ -1,5 +1,5 @@
-fn borrow<'a>(text: &'a str) -> &'a str {
+fn borrow<'b>(text: &'b str) -> &'b str {
     let raw = r#"raw // still string"#;
     text
 }
```
## expected
```text
Input=classifier-language-comments.diff;Files=2;Regions=2
File=src/language/sample.py;Regions=1
Entry=1;Old=2,1;New=2;Kind=Source;EditShape=39812f2a3853
BeforeShapes=python[syntactic:f2ca3c8b1163,concrete:ad6b3cdd2b00]
AfterShapes=python[syntactic:f2ca3c8b1163,concrete:9d4dcb9a3884]
File=src/language/query.sql;Regions=1
Entry=1;Old=3,1;New=3;Kind=Source;EditShape=f6e5f84f6738
BeforeShapes=text[syntactic:a0ff5ecaa3b2,concrete:f3ad9ef9a326]
AfterShapes=text[syntactic:a0ff5ecaa3b2,concrete:1dcad81ce393]
Input=classifier-language-strings.diff;Files=2;Regions=2
File=src/language/client.ts;Regions=1
Entry=1;Old=2,1;New=2;Kind=Source;EditShape=e02d44052274
BeforeShapes=typescript[syntactic:203fccc61103,concrete:c870168a64bd]
AfterShapes=typescript[syntactic:e4308215ed48,concrete:82b7fa2fef5d]
File=src/language/lifetime.rs;Regions=1
Entry=1;Old=1,1;New=1;Kind=Source;EditShape=99e44d895f8e
BeforeShapes=rust[syntactic:5adaaf02010b,concrete:e7328c9ab8a1]
AfterShapes=rust[syntactic:5adaaf02010b,concrete:f548ba9da403]
```
# Classifier vectors separates cast and template variants
## scenario
```json
{ "operation": "classify-diff-vectors" }
```
## diff classifier-repeated-casts.diff
```diff
diff --git a/src/casts/one.cpp b/src/casts/one.cpp
--- a/src/casts/one.cpp
+++ b/src/casts/one.cpp
@@ -1,4 +1,4 @@
-Process(buffer);
+Process(static_cast<const Buffer*>(buffer));
diff --git a/src/casts/two.cpp b/src/casts/two.cpp
--- a/src/casts/two.cpp
+++ b/src/casts/two.cpp
@@ -1,4 +1,4 @@
-Copy(source, target);
+Copy(static_cast<const Buffer*>(source), static_cast<const Buffer*>(target));
diff --git a/src/casts/many.cpp b/src/casts/many.cpp
--- a/src/casts/many.cpp
+++ b/src/casts/many.cpp
@@ -1,4 +1,4 @@
-Blend(a, b, c, d);
+Blend(static_cast<const Buffer*>(a), static_cast<const Buffer*>(b), static_cast<const Buffer*>(c), static_cast<const Buffer*>(d));
```
## diff classifier-template-specialization.diff
```diff
diff --git a/src/templates/serializer.hpp b/src/templates/serializer.hpp
--- a/src/templates/serializer.hpp
+++ b/src/templates/serializer.hpp
@@ -1,3 +1,6 @@
+template <> struct Adapter<Map<Key, Vector<Value>>> {
+    using Type = Handler<Map<Key, Vector<Value>>>::Result;
+};
 void serialize();
diff --git a/src/templates/diagnostics.hpp b/src/templates/diagnostics.hpp
--- a/src/templates/diagnostics.hpp
+++ b/src/templates/diagnostics.hpp
@@ -1,3 +1,6 @@
+template <> struct Adapter<Map<Key, Vector<Value> > > {
+    using Type = Handler<Map<Key, Vector<Value> > >::Result;
+};
 void diagnose();
```
## expected
```text
Input=classifier-repeated-casts.diff;Files=3;Regions=3
File=src/casts/one.cpp;Regions=1
Entry=1;Old=1,1;New=1;Kind=Source;EditShape=6fabc4663078
BeforeShapes=cpp[syntactic:a3fed3c94e0b,concrete:02db06b30367]
AfterShapes=cpp[syntactic:00eb4ccdb2c1,concrete:e86aeee9d15e]
File=src/casts/two.cpp;Regions=1
Entry=1;Old=1,1;New=1;Kind=Source;EditShape=0ad98606b4d2
BeforeShapes=cpp[syntactic:0416c3a4427e,concrete:5f7f329d1529]
AfterShapes=cpp[syntactic:ce074cd1731a,concrete:bd1b343fec06]
File=src/casts/many.cpp;Regions=1
Entry=1;Old=1,1;New=1;Kind=Source;EditShape=124800cf0996
BeforeShapes=cpp[syntactic:01e2b2053b75,concrete:863f6c4f8600]
AfterShapes=cpp[syntactic:c090f4a25a87,concrete:e314affa4ddb]
Input=classifier-template-specialization.diff;Files=2;Regions=2
File=src/templates/serializer.hpp;Regions=1
Entry=1;Old=1,0;New=1;Kind=Source;EditShape=d5dd0a232abe
BeforeShapes=none
AfterShapes=cpp[syntactic:b28c0fe1e57a,concrete:878d73be8ef4]
File=src/templates/diagnostics.hpp;Regions=1
Entry=1;Old=1,0;New=1;Kind=Source;EditShape=d5dd0a232abe
BeforeShapes=none
AfterShapes=cpp[syntactic:b28c0fe1e57a,concrete:878d73be8ef4]
```
# Classifier vectors separates initializer and qualification variants
## scenario
```json
{ "operation": "classify-diff-vectors" }
```
## diff classifier-default-initializers.diff
```diff
diff --git a/src/init/basic.cpp b/src/init/basic.cpp
--- a/src/init/basic.cpp
+++ b/src/init/basic.cpp
@@ -1,5 +1,5 @@
-const Guid EmptyValue;
+const Guid EmptyValue{};
-static const Vector ZeroValue;
+static const Vector ZeroValue{};
diff --git a/src/init/equals.cpp b/src/init/equals.cpp
--- a/src/init/equals.cpp
+++ b/src/init/equals.cpp
@@ -1,5 +1,5 @@
-CounterQuery QueryValue;
+CounterQuery QueryValue = {};
-PerfEntry EntryValue;
+PerfEntry EntryValue = {};
diff --git a/src/init/tail.cpp b/src/init/tail.cpp
--- a/src/init/tail.cpp
+++ b/src/init/tail.cpp
@@ -1,5 +1,4 @@
-extern const OldGuid RemovedValue;
-const Guid ReplacementValue;
+const Guid ReplacementValue{};
```
## diff classifier-deep-qualification.diff
```diff
diff --git a/src/qualification/shallow.cpp b/src/qualification/shallow.cpp
--- a/src/qualification/shallow.cpp
+++ b/src/qualification/shallow.cpp
@@ -1,4 +1,4 @@
-return &ReadValue;
+return &Widget::ReadValue;
diff --git a/src/qualification/medium.cpp b/src/qualification/medium.cpp
--- a/src/qualification/medium.cpp
+++ b/src/qualification/medium.cpp
@@ -1,4 +1,4 @@
-return &MakeValue;
+return &Outer::Inner::MakeValue;
diff --git a/src/qualification/deep.cpp b/src/qualification/deep.cpp
--- a/src/qualification/deep.cpp
+++ b/src/qualification/deep.cpp
@@ -1,4 +1,4 @@
-return &BuildValue;
+return &Root::Subsystem::Feature::Builder::BuildValue;
```
## expected
```text
Input=classifier-default-initializers.diff;Files=3;Regions=3
File=src/init/basic.cpp;Regions=1
Entry=1;Old=1,2;New=1;Kind=Source;EditShape=48326e57ac25
BeforeShapes=cpp[syntactic:df660288a945,concrete:4e3153d63863]
AfterShapes=cpp[syntactic:8250560dac80,concrete:9a0c8ed623ac]
File=src/init/equals.cpp;Regions=1
Entry=1;Old=1,2;New=1;Kind=Source;EditShape=b215363a0caa
BeforeShapes=cpp[syntactic:9d356076374f,concrete:ed73ef874f3a]
AfterShapes=cpp[syntactic:f918471cb62e,concrete:5ce6f4faa297]
File=src/init/tail.cpp;Regions=1
Entry=1;Old=1,2;New=1;Kind=Source;EditShape=f1a49c87dbc6
BeforeShapes=cpp[syntactic:a3521ca2e91a,concrete:d762b90db759]
AfterShapes=cpp[syntactic:b1bbb082fdb4,concrete:690591191e27]
Input=classifier-deep-qualification.diff;Files=3;Regions=3
File=src/qualification/shallow.cpp;Regions=1
Entry=1;Old=1,1;New=1;Kind=Source;EditShape=26c08d061dee
BeforeShapes=cpp[syntactic:b1a18ba5aab5,concrete:4ea5499c16d2]
AfterShapes=cpp[syntactic:ef04882f08b7,concrete:d780523d0091]
File=src/qualification/medium.cpp;Regions=1
Entry=1;Old=1,1;New=1;Kind=Source;EditShape=c3876377a29e
BeforeShapes=cpp[syntactic:b1a18ba5aab5,concrete:9a997c560a65]
AfterShapes=cpp[syntactic:6a633f338e35,concrete:74ec87918642]
File=src/qualification/deep.cpp;Regions=1
Entry=1;Old=1,1;New=1;Kind=Source;EditShape=91beb5f9ff25
BeforeShapes=cpp[syntactic:b1a18ba5aab5,concrete:7a7a7327f1b1]
AfterShapes=cpp[syntactic:b5a3fa6591ea,concrete:846c36597b4b]
```
# Classifier vectors separates repeated conversion shapes
## scenario
```json
{ "operation": "classify-diff-vectors" }
```
## diff classifier-repeated-conversions.diff
```diff
diff --git a/src/repeated/single.cpp b/src/repeated/single.cpp
--- a/src/repeated/single.cpp
+++ b/src/repeated/single.cpp
@@ -1,4 +1,4 @@
-ReportValue(label);
+ReportValue(label.GetText());
diff --git a/src/repeated/double.cpp b/src/repeated/double.cpp
--- a/src/repeated/double.cpp
+++ b/src/repeated/double.cpp
@@ -1,4 +1,4 @@
-ReportPair(first, second);
+ReportPair(first.GetText(), second.GetText());
diff --git a/src/repeated/cast-single.cpp b/src/repeated/cast-single.cpp
--- a/src/repeated/cast-single.cpp
+++ b/src/repeated/cast-single.cpp
@@ -1,4 +1,4 @@
-WriteValue(output, item);
+WriteValue(output, static_cast<TextView>(item));
diff --git a/src/repeated/cast-double.cpp b/src/repeated/cast-double.cpp
--- a/src/repeated/cast-double.cpp
+++ b/src/repeated/cast-double.cpp
@@ -1,4 +1,4 @@
-WritePair(output, itemA, itemB);
+WritePair(output, static_cast<TextView>(itemA), static_cast<TextView>(itemB));
diff --git a/src/repeated/mixed.cpp b/src/repeated/mixed.cpp
--- a/src/repeated/mixed.cpp
+++ b/src/repeated/mixed.cpp
@@ -1,4 +1,4 @@
-WriteMixed(output, itemA, itemB);
+WriteMixed(output, itemA.GetText(), static_cast<TextView>(itemB));
```
## expected
```text
Input=classifier-repeated-conversions.diff;Files=5;Regions=5
File=src/repeated/single.cpp;Regions=1
Entry=1;Old=1,1;New=1;Kind=Source;EditShape=a4a194bfb6cb
BeforeShapes=cpp[syntactic:a3fed3c94e0b,concrete:00aad814b1d6]
AfterShapes=cpp[syntactic:984038a4af8d,concrete:215314e3eccf]
File=src/repeated/double.cpp;Regions=1
Entry=1;Old=1,1;New=1;Kind=Source;EditShape=88033fd70b8a
BeforeShapes=cpp[syntactic:0416c3a4427e,concrete:c135ac448bd4]
AfterShapes=cpp[syntactic:208d3242ea05,concrete:22250292d1db]
File=src/repeated/cast-single.cpp;Regions=1
Entry=1;Old=1,1;New=1;Kind=Source;EditShape=6e34d8775cec
BeforeShapes=cpp[syntactic:0416c3a4427e,concrete:4bb3364c42f3]
AfterShapes=cpp[syntactic:313634b20306,concrete:1159215f22cc]
File=src/repeated/cast-double.cpp;Regions=1
Entry=1;Old=1,1;New=1;Kind=Source;EditShape=1c2609e41e10
BeforeShapes=cpp[syntactic:4d46ac849745,concrete:889dc56d144f]
AfterShapes=cpp[syntactic:bec7dd2ba5b9,concrete:50eb35dd2624]
File=src/repeated/mixed.cpp;Regions=1
Entry=1;Old=1,1;New=1;Kind=Source;EditShape=f4b41efb32d3
BeforeShapes=cpp[syntactic:4d46ac849745,concrete:2ae40cbfc8ba]
AfterShapes=cpp[syntactic:f4a18caa897b,concrete:8023aa377a3e]
```
# Classifier vectors state migrations
## scenario
```json
{ "operation": "classify-diff-vectors" }
```
## diff classifier-state-migration.diff
```diff
diff --git a/src/polyglot/lang_alpha.cs b/src/polyglot/lang_alpha.cs
--- a/src/polyglot/lang_alpha.cs
+++ b/src/polyglot/lang_alpha.cs
@@ -1,6 +1,6 @@
-root.State = AstFileState.DeclarationsFound;
-root.State = AstFileState.TypesBound;
-root.State = AstFileState.NamesBound;
+file.State.SetDeclaredNames();
+file.State.SetBoundTypes();
+file.State.SetBoundNames();
diff --git a/src/polyglot/lang_beta.cs b/src/polyglot/lang_beta.cs
--- a/src/polyglot/lang_beta.cs
+++ b/src/polyglot/lang_beta.cs
@@ -10,6 +10,6 @@
-root.State = AstFileState.DeclarationsFound;
-root.State = AstFileState.TypesBound;
-root.State = AstFileState.NamesBound;
+file.State.SetDeclaredNames();
+file.State.SetBoundTypes();
+file.State.SetBoundNames();
diff --git a/src/polyglot/lang_tail.cs b/src/polyglot/lang_tail.cs
--- a/src/polyglot/lang_tail.cs
+++ b/src/polyglot/lang_tail.cs
@@ -20,5 +20,5 @@
-root.State = AstFileState.DeclarationsFound;
-root.State = AstFileState.TypesBound;
+file.State.SetDeclaredNames();
+file.State.SetBoundTypes();
diff --git a/src/polyglot/lang_extra.cs b/src/polyglot/lang_extra.cs
--- a/src/polyglot/lang_extra.cs
+++ b/src/polyglot/lang_extra.cs
@@ -30,4 +30,6 @@
-root.State = AstFileState.DeclarationsFound;
+file.State.SetDeclaredNames();
+LanguageBindings["alpha"] = LanguageBindings["beta"];
+LanguageBindings["gamma"] = LanguageBindings["delta"];
```
## expected
```text
Input=classifier-state-migration.diff;Files=4;Regions=4
File=src/polyglot/lang_alpha.cs;Regions=1
Entry=1;Old=1,3;New=1;Kind=Source;EditShape=0ad1ecb9d183
BeforeShapes=csharp[syntactic:69284c226f40,concrete:3ac0ecfc24dc]
AfterShapes=csharp[syntactic:0610696db60d,concrete:ebcfc4e27043]
File=src/polyglot/lang_beta.cs;Regions=1
Entry=1;Old=10,3;New=10;Kind=Source;EditShape=0ad1ecb9d183
BeforeShapes=csharp[syntactic:69284c226f40,concrete:3ac0ecfc24dc]
AfterShapes=csharp[syntactic:0610696db60d,concrete:ebcfc4e27043]
File=src/polyglot/lang_tail.cs;Regions=1
Entry=1;Old=20,2;New=20;Kind=Source;EditShape=b79038387721
BeforeShapes=csharp[syntactic:eef004e1ae02,concrete:e3dffc4f9acc]
AfterShapes=csharp[syntactic:19fd0532633a,concrete:c56ba4678a44]
File=src/polyglot/lang_extra.cs;Regions=1
Entry=1;Old=30,1;New=30;Kind=Source;EditShape=ba4b73ef6909
BeforeShapes=csharp[syntactic:e25eae8c19b0,concrete:6763494dd341]
AfterShapes=csharp[syntactic:f74b954ed37c,concrete:d49532ba8c70]
```
# Classifier vectors string conversions
## scenario
```json
{ "operation": "classify-diff-vectors" }
```
## diff classifier-migration-string-conversions.diff
```diff
diff --git a/src/migrations/logging.cpp b/src/migrations/logging.cpp
--- a/src/migrations/logging.cpp
+++ b/src/migrations/logging.cpp
@@ -1,5 +1,5 @@
 void log_display(Name displayName) {
-    LogMessage(MSG_FAILURE, displayName);
+    LogMessage(MSG_FAILURE, displayName.GetString());
 }
@@ -8,5 +8,5 @@
 void log_share(Name shareName) {
-    DialogError(parent, ERR_SHARE, shareName);
+    DialogError(parent, ERR_SHARE, shareName.GetString());
 }
diff --git a/src/migrations/cstr.cpp b/src/migrations/cstr.cpp
--- a/src/migrations/cstr.cpp
+++ b/src/migrations/cstr.cpp
@@ -1,4 +1,4 @@
-trace->Info(L"record %u", *name);
+trace->Info(L"record %S", (*name).c_str());
```
## expected
```text
Input=classifier-migration-string-conversions.diff;Files=2;Regions=3
File=src/migrations/logging.cpp;Regions=2
Entry=1;Old=2,1;New=2;Kind=Source;EditShape=b22d54746808
BeforeShapes=cpp[syntactic:0416c3a4427e,concrete:ca3be61af089]
AfterShapes=cpp[syntactic:08d37ae2e7d0,concrete:b4a5142fb597]
Entry=2;Old=9,1;New=9;Kind=Source;EditShape=13970596084e
BeforeShapes=cpp[syntactic:4d46ac849745,concrete:dec3c2a874e9]
AfterShapes=cpp[syntactic:af27dbcbb84a,concrete:49131488e6cd]
File=src/migrations/cstr.cpp;Regions=1
Entry=1;Old=1,1;New=1;Kind=Source;EditShape=8efb6743e9d5
BeforeShapes=cpp[syntactic:c269adab8b5d,concrete:e3528bacd810]
AfterShapes=cpp[syntactic:63ae91c9ef9b,concrete:afa71215ade5]
```
# Classifier vectors token paste and risks
## scenario
```json
{ "operation": "classify-diff-vectors" }
```
## diff classifier-token-paste.diff
```diff
diff --git a/src/paste/alpha.cpp b/src/paste/alpha.cpp
--- a/src/paste/alpha.cpp
+++ b/src/paste/alpha.cpp
@@ -10,4 +10,4 @@
 int read_alpha(Source source) {
-    return source->##member;
+    return source->member;
 }
diff --git a/src/paste/beta.cpp b/src/paste/beta.cpp
--- a/src/paste/beta.cpp
+++ b/src/paste/beta.cpp
@@ -20,4 +20,4 @@
 int read_beta(Source source) {
-    return source  ->  ##  field;
+    return source -> field;
 }
```
## diff classifier-token-paste-risks.diff
```diff
diff --git a/src/paste/risky.cpp b/src/paste/risky.cpp
--- a/src/paste/risky.cpp
+++ b/src/paste/risky.cpp
@@ -1,6 +1,6 @@
-return object->##field;
+return objectfield;
-return Maker ## kind ## (
+return Maker kind (
```
## expected
```text
Input=classifier-token-paste.diff;Files=2;Regions=2
File=src/paste/alpha.cpp;Regions=1
Entry=1;Old=11,1;New=11;Kind=Source;EditShape=872152d661f0
BeforeShapes=cpp[syntactic:08b0814d96f6,concrete:c168e1c2279d]
AfterShapes=cpp[syntactic:1da9105a53d5,concrete:5a89a7bd4bc4]
File=src/paste/beta.cpp;Regions=1
Entry=1;Old=21,1;New=21;Kind=Source;EditShape=872152d661f0
BeforeShapes=cpp[syntactic:08b0814d96f6,concrete:4d206b381008]
AfterShapes=cpp[syntactic:1da9105a53d5,concrete:062e6dcb96b5]
Input=classifier-token-paste-risks.diff;Files=1;Regions=1
File=src/paste/risky.cpp;Regions=1
Entry=1;Old=1,2;New=1;Kind=Source;EditShape=ceeab40c62a1
BeforeShapes=cpp[syntactic:6c479af0a3de,concrete:39ed64c1e8b9]
AfterShapes=cpp[syntactic:3b4c2046cdf9,concrete:c02dd7bafb51]
```
# Classifier vectors tracks alias and blind spot shapes
## scenario
```json
{ "operation": "classify-diff-vectors" }
```
## diff classifier-const-string-aliases.diff
```diff
diff --git a/src/strings/const.cpp b/src/strings/const.cpp
--- a/src/strings/const.cpp
+++ b/src/strings/const.cpp
@@ -1,6 +1,6 @@
-char* label = "alpha";
+const char* label = "alpha";
-PSTR title = "beta";
+PCSTR title = "beta";
-MutableStringPtr message = "gamma";
+ConstStringPtr message = "gamma";
diff --git a/src/strings/multi.cpp b/src/strings/multi.cpp
--- a/src/strings/multi.cpp
+++ b/src/strings/multi.cpp
@@ -1,4 +1,4 @@
-StringPointer name = "delta";
+ReadOnly StringPointer name = "delta";
```
## diff classifier-normalized-blind-spots.diff
```diff
diff --git a/src/blind/rename.cpp b/src/blind/rename.cpp
--- a/src/blind/rename.cpp
+++ b/src/blind/rename.cpp
@@ -1,4 +1,4 @@
-OldApi(value);
+NewApi(value);
diff --git a/src/blind/reorder.cpp b/src/blind/reorder.cpp
--- a/src/blind/reorder.cpp
+++ b/src/blind/reorder.cpp
@@ -1,4 +1,4 @@
-Emit(name, count);
+Emit(count, name);
diff --git a/src/blind/comment.cpp b/src/blind/comment.cpp
--- a/src/blind/comment.cpp
+++ b/src/blind/comment.cpp
@@ -1,4 +1,4 @@
-value = compute(); // old explanation
+value = compute(); // new explanation
```
## expected
```text
Input=classifier-const-string-aliases.diff;Files=2;Regions=2
File=src/strings/const.cpp;Regions=1
Entry=1;Old=1,3;New=1;Kind=Source;EditShape=69bfbf51cee4
BeforeShapes=cpp[syntactic:826a962a7445,concrete:316494373c75]
AfterShapes=cpp[syntactic:1ab62951e229,concrete:2a4ce0ef4d08]
File=src/strings/multi.cpp;Regions=1
Entry=1;Old=1,1;New=1;Kind=Source;EditShape=fcf3d5f6fadd
BeforeShapes=cpp[syntactic:687d16a94a98,concrete:d2ce13a4ba20]
AfterShapes=cpp[syntactic:ce703299f95f,concrete:591a903e7371]
Input=classifier-normalized-blind-spots.diff;Files=3;Regions=3
File=src/blind/rename.cpp;Regions=1
Entry=1;Old=1,1;New=1;Kind=Source;EditShape=7a0519001099
BeforeShapes=cpp[syntactic:a3fed3c94e0b,concrete:13472693a7e5]
AfterShapes=cpp[syntactic:a3fed3c94e0b,concrete:86a13e6fa707]
File=src/blind/reorder.cpp;Regions=1
Entry=1;Old=1,1;New=1;Kind=Source;EditShape=60cbfb44dd29
BeforeShapes=cpp[syntactic:0416c3a4427e,concrete:62c13152cd04]
AfterShapes=cpp[syntactic:0416c3a4427e,concrete:c53f9830137d]
File=src/blind/comment.cpp;Regions=1
Entry=1;Old=1,1;New=1;Kind=Source;EditShape=669570c28d3d
BeforeShapes=cpp[syntactic:49bde1f17668,concrete:332e133b5325]
AfterShapes=cpp[syntactic:49bde1f17668,concrete:e5e74d311245]
```
# Classifier vectors type parameter and structural shapes
## scenario
```json
{ "operation": "classify-diff-vectors" }
```
## diff classifier-migration-types-parameters.diff
```diff
diff --git a/src/migrations/types.cpp b/src/migrations/types.cpp
--- a/src/migrations/types.cpp
+++ b/src/migrations/types.cpp
@@ -1,7 +1,7 @@
-char* message = "hello";
+const char* message = "hello";
 char * label,
-PSTR labelText = "hello";
+PCSTR labelText = "hello";
-const Guid EmptyValue;
+const Guid EmptyValue{};
-static const Vector ZeroValue;
+static const Vector ZeroValue{};
diff --git a/src/migrations/parameters.cpp b/src/migrations/parameters.cpp
--- a/src/migrations/parameters.cpp
+++ b/src/migrations/parameters.cpp
@@ -1,8 +1,8 @@
-Call(value);
+Call(context, value);
-Call(first, third);
+Call(first, second, third);
-Call(first);
+Call(first, last);
-Emit(name, count);
+Emit(count, name);
```
## diff classifier-migration-structural.diff
```diff
diff --git a/src/migrations/structural.cpp b/src/migrations/structural.cpp
--- a/src/migrations/structural.cpp
+++ b/src/migrations/structural.cpp
@@ -1,5 +1,6 @@
 if (source.IsReady()) {
-    LogEvent(EVENT_READY, source.Name);
+    auto nameView = source.Name.GetString();
+    LogEvent(EVENT_READY, nameView);
 }
@@ -10,3 +11,5 @@
-SendMetric(metricName, payload);
+if (payload != nullptr) {
+    SendMetric(metricName.GetString(), payload);
+}
```
## expected
```text
Input=classifier-migration-types-parameters.diff;Files=2;Regions=3
File=src/migrations/types.cpp;Regions=2
Entry=1;Old=1,1;New=1;Kind=Source;EditShape=c2a053ba43dc
BeforeShapes=cpp[syntactic:062cb497dc23,concrete:3eacbd0e356b]
AfterShapes=cpp[syntactic:a105573bf35b,concrete:57c9f62e041a]
Entry=2;Old=3,3;New=3;Kind=Source;EditShape=eb36b353f171
BeforeShapes=cpp[syntactic:911df7a957e7,concrete:ebac80c95320]
AfterShapes=cpp[syntactic:18810c91de96,concrete:34ad98ce8f6d]
File=src/migrations/parameters.cpp;Regions=1
Entry=1;Old=1,4;New=1;Kind=Source;EditShape=b5bb0c9883ff
BeforeShapes=cpp[syntactic:ca872fa8777d,concrete:ea412b7b57c8]
AfterShapes=cpp[syntactic:b1098478a626,concrete:a74f560d4a51]
Input=classifier-migration-structural.diff;Files=1;Regions=2
File=src/migrations/structural.cpp;Regions=2
Entry=1;Old=2,1;New=2;Kind=Source;EditShape=35a967ce8d5f
BeforeShapes=cpp[syntactic:79e656a0f974,concrete:436d21ebcdf2]
AfterShapes=cpp[syntactic:adda21ce30f7,concrete:656dcf9536aa]
Entry=2;Old=10,1;New=11;Kind=Source;EditShape=c82dd7379b0f
BeforeShapes=cpp[syntactic:0416c3a4427e,concrete:f2fbfae58c55]
AfterShapes=cpp[syntactic:5b841305dd3f,concrete:d762d60fb0eb]
```
# Code edit groups dedup edits
## scenario
```json
{ "operation": "edit-groups" }
```
## diff includes
```diff
diff --git a/src/alpha.c b/src/alpha.c
--- a/src/alpha.c
+++ b/src/alpha.c
@@ -1 +1,2 @@
+#include <alpha/header.h>
 int alpha(void);
diff --git a/src/beta.c b/src/beta.c
--- a/src/beta.c
+++ b/src/beta.c
@@ -1 +1,2 @@
+#include <beta/header.h>
 int beta(void);
diff --git a/src/gamma.c b/src/gamma.c
--- a/src/gamma.c
+++ b/src/gamma.c
@@ -1 +1,3 @@
+#include <gamma/first.h>
+#include <gamma/second.h>
 int gamma(void);
```
## diff casts
```diff
diff --git a/src/one.cpp b/src/one.cpp
--- a/src/one.cpp
+++ b/src/one.cpp
@@ -1 +1 @@
-Process(buffer);
+Process(static_cast<const Buffer*>(buffer));
diff --git a/src/two.cpp b/src/two.cpp
--- a/src/two.cpp
+++ b/src/two.cpp
@@ -1 +1 @@
-Copy(source, target);
+Copy(static_cast<const Buffer*>(source), static_cast<const Buffer*>(target));
```
## expected
```text
Groups=4
Group=676e8c0910d6;Shape=syntactic;Edits=2;Files=src/alpha.c@1,src/beta.c@1
Group=2e6cce94f02d;Shape=syntactic;Edits=1;Files=src/two.cpp@1
Group=7692ea56a1e6;Shape=syntactic;Edits=1;Files=src/one.cpp@1
Group=b945183f6d7c;Shape=syntactic;Edits=1;Files=src/gamma.c@1
```
# Code edit groups exclude fallback facts from semantic identity
## scenario
```json
{ "operation": "coherent-source-edit-groups" }
```
## file config/a.yaml
```yaml
steps:
- script: |
    bin/Debug/net10.0/e
```
## file config/b.yaml
```yaml
steps:
- script: |
    bin/Debug/net10.0/e
```
## file config/c.yaml
```yaml
steps:
- script: |
    bin/Debug/net11.0/e
```
## diff a
```diff
diff --git a/config/a.yaml b/config/a.yaml
--- a/config/a.yaml
+++ b/config/a.yaml
@@ -1,3 +1,3 @@
 steps:
 - script: |
-    bin/Debug/net9.0/e
+    bin/Debug/net10.0/e
```
## diff b
```diff
diff --git a/config/b.yaml b/config/b.yaml
--- a/config/b.yaml
+++ b/config/b.yaml
@@ -1,3 +1,3 @@
 steps:
 - script: |
-    bin/Debug/net9.0/e
+    bin/Debug/net10.0/e
```
## diff c
```diff
diff --git a/config/c.yaml b/config/c.yaml
--- a/config/c.yaml
+++ b/config/c.yaml
@@ -1,3 +1,3 @@
 steps:
 - script: |
-    bin/Debug/net9.0/e
+    bin/Debug/net11.0/e
```
## expected
```text
Groups=1
Group=aec9f4d924e6;Shape=syntactic;Edits=3;Files=config/a.yaml@3,config/b.yaml@3,config/c.yaml@3
```
# Code edit groups use atomic facts across owners
## scenario
```json
{ "operation": "coherent-source-edit-groups" }
```
## file src/a.cs
```csharp
class A { string M() => newName; }
```
## file src/b.cs
```csharp
class B { string M() => newName; }
```
## file src/c.cs
```csharp
class C { string M() => otherName; }
```
## diff a
```diff
diff --git a/src/a.cs b/src/a.cs
--- a/src/a.cs
+++ b/src/a.cs
@@ -1 +1 @@
-class A { string M() => oldName; }
+class A { string M() => newName; }
```
## diff b
```diff
diff --git a/src/b.cs b/src/b.cs
--- a/src/b.cs
+++ b/src/b.cs
@@ -1 +1 @@
-class B { string M() => oldName; }
+class B { string M() => newName; }
```
## diff c
```diff
diff --git a/src/c.cs b/src/c.cs
--- a/src/c.cs
+++ b/src/c.cs
@@ -1 +1 @@
-class C { string M() => oldName; }
+class C { string M() => otherName; }
```
## expected
```text
Groups=2
Group=91fa239247f1;Shape=syntactic;Edits=2;Files=src/a.cs@1,src/b.cs@1
Group=82dc029dcb6f;Shape=syntactic;Edits=1;Files=src/c.cs@1
```
# Code edit regionizer covers core shapes
## scenario
```json
{
  "operation": "core-region-shapes",
  "trailingWhitespaceSpaces": 2
}
```
## diff insertion
```diff
diff --git a/sample.cs b/sample.cs
--- a/sample.cs
+++ b/sample.cs
@@ -4,0 +5,2 @@
+first
+second
```
## diff deletion
```diff
diff --git a/sample.cs b/sample.cs
--- a/sample.cs
+++ b/sample.cs
@@ -7,2 +7,0 @@
-first
-second
```
## diff contextual-insertion
```diff
diff --git a/sample.cs b/sample.cs
--- a/sample.cs
+++ b/sample.cs
@@ -1,2 +1,3 @@
 before
+inserted
 after
```
## diff contextual-deletion
```diff
diff --git a/sample.cs b/sample.cs
--- a/sample.cs
+++ b/sample.cs
@@ -1,3 +1,2 @@
 before
-deleted
 after
```
## diff synthesized-insertion
```diff
diff --git a/sample.cs b/sample.cs
--- a/sample.cs
+++ b/sample.cs
@@ -1,2 +1,3 @@
-before
-after
+before
+inserted
+after
```
## diff repeated
```diff
diff --git a/sample.cs b/sample.cs
--- a/sample.cs
+++ b/sample.cs
@@ -10,3 +10,3 @@
-same
-keep
-same
+changed
+keep
+changed
```
## diff blank
```diff
diff --git a/sample.cs b/sample.cs
--- a/sample.cs
+++ b/sample.cs
@@ -2 +2 @@
-
+value
```
## diff trailing-whitespace
```diff
diff --git a/sample.cs b/sample.cs
--- a/sample.cs
+++ b/sample.cs
@@ -2 +2 @@
-value
+value
```
## expected
```text
Insertion=4,0>5,2:>first/second
Deletion=7,2>7,0:first/second>
ContextualInsertion=1,0>2,1:>inserted
ContextualDeletion=2,1>1,0:deleted>
RegionInsertion=@@ -1,0 +2 @@
RegionDeletion=@@ -2 +1,0 @@
SynthesizedInsertion=1,0>2,1:>inserted
Repeated=10,1>10,1:same>changed|12,1>12,1:same>changed
RepeatedDeterministic=True
Blank=2,1>2,1:>value
TrailingWhitespacePreserved=True
CrLfNormalized=True
```
# Code edit regionizer falls back to input block
## scenario
```json
{
  "operation": "region-budget-fallback",
  "workBudget": 0
}
```
## diff input
```diff
diff --git a/sample.cs b/sample.cs
--- a/sample.cs
+++ b/sample.cs
@@ -20,3 +20,3 @@
-old-one
-anchor
-old-two
+new-one
+anchor
+new-two
```
## expected
```text
Refined=20,1>20,1:old-one>new-one|22,1>22,1:old-two>new-two
Retained=20,3>20,3:old-one/anchor/old-two>new-one/anchor/new-two
RemovedCoverage=True
AddedCoverage=True
```
# Code edit regionizer normalizes patch presentation
## scenario
```json
{ "operation": "normalize-regions" }
```
## diff context
```diff
diff --git a/sample.cs b/sample.cs
--- a/sample.cs
+++ b/sample.cs
@@ -1,5 +1,5 @@
 head
-old-one
+new-one
 anchor
-old-two
+new-two
 tail
```
## diff zero-context
```diff
diff --git a/sample.cs b/sample.cs
--- a/sample.cs
+++ b/sample.cs
@@ -2 +2 @@
-old-one
+new-one
@@ -4 +4 @@
-old-two
+new-two
```
## diff synthesized
```diff
diff --git a/sample.cs b/sample.cs
--- a/sample.cs
+++ b/sample.cs
@@ -2,3 +2,3 @@
-old-one
-anchor
-old-two
+new-one
+anchor
+new-two
```
## expected
```text
Context=2,1>2,1:old-one>new-one|4,1>4,1:old-two>new-two
ZeroContextMatches=True
SynthesizedMatches=True
```
# Diff engine parses quoted file paths
## scenario
```json
{ "operation": "parse-diff-files" }
```
## diff input
```diff
diff --git "a/src/space name.cs" "b/src/space name.cs"
--- "a/src/space name.cs"
+++ "b/src/space name.cs"
@@ -1 +1 @@
-OldCall();
+NewCall();
diff --git a/src/plain.cs b/src/plain.cs
--- a/src/plain.cs
+++ b/src/plain.cs
@@ -2 +2 @@
-before
+after
```
## expected
```text
File=src/space name.cs;Hunks=1;Regions=1
File=src/plain.cs;Hunks=1;Regions=1
```
# Diff reconstruction preserves line endings in memory
The visible `<CR>` and `<LF>` markers expand to literal characters. Source inputs
do not gain an implicit final newline. Expected JSON strings expose every retained
carriage return and newline, including the intentional normalization of CRLF to LF.
All files still exist, including the two whose contents become empty.
## scenario
```json
{ "operation": "reconstruct-diff-sources" }
```
## diff lf
```diff
diff --git a/file.txt b/file.txt
--- a/file.txt
+++ b/file.txt
@@ -1 +1 @@
-old
+new<LF>
```
## source lf
```text
new<LF>
```
## diff crlf-source
```diff
diff --git a/file.txt b/file.txt
--- a/file.txt
+++ b/file.txt
@@ -1 +1 @@
-old<CR>
+new<CR><LF>
```
## source crlf-source
```text
new<CR><LF>
```
## diff crlf-presentation
```diff
diff --git a/file.txt b/file.txt<CR>
--- a/file.txt<CR>
+++ b/file.txt<CR>
@@ -1 +1 @@<CR>
-old<CR><CR>
+new<CR><CR><LF>
```
## source crlf-presentation
```text
new<CR><LF>
```
## diff embedded-cr
```diff
diff --git a/file.txt b/file.txt
--- a/file.txt
+++ b/file.txt
@@ -1 +1 @@
-old<CR>value
+new<CR>value<LF>
```
## source embedded-cr
```text
new<CR>value<LF>
```
## diff unterminated-cr
```diff
diff --git a/file.txt b/file.txt
--- a/file.txt
+++ b/file.txt
@@ -1 +1 @@
-old<CR>
\ No newline at end of file
+new<CR>
\ No newline at end of file
```
## source unterminated-cr
```text
new<CR>
```
## diff missing-final-newline
```diff
diff --git a/file.txt b/file.txt
--- a/file.txt
+++ b/file.txt
@@ -1 +1 @@
-old
\ No newline at end of file
+new
\ No newline at end of file
```
## source missing-final-newline
```text
new
```
## diff added-final-newline
```diff
diff --git a/file.txt b/file.txt
--- a/file.txt
+++ b/file.txt
@@ -1 +1 @@
-old
\ No newline at end of file
+new<LF>
```
## source added-final-newline
```text
new<LF>
```
## diff removed-final-newline
```diff
diff --git a/file.txt b/file.txt
--- a/file.txt
+++ b/file.txt
@@ -1 +1 @@
-old
+new
\ No newline at end of file
```
## source removed-final-newline
```text
new
```
## diff empty-from-terminated
```diff
diff --git a/file.txt b/file.txt
--- a/file.txt
+++ b/file.txt
@@ -1 +0,0 @@
-old<LF>
```
## source empty-from-terminated
```text

```
## diff empty-from-unterminated
```diff
diff --git a/file.txt b/file.txt
--- a/file.txt
+++ b/file.txt
@@ -1 +0,0 @@
-old
\ No newline at end of file
```
## source empty-from-unterminated
```text

```
## expected
```text
Input=lf;Reconstructed=True
Before="old\n"
After="new\n"
Input=crlf-source;Reconstructed=True
Before="old\n"
After="new\n"
Input=crlf-presentation;Reconstructed=True
Before="old\n"
After="new\n"
Input=embedded-cr;Reconstructed=True
Before="old\rvalue\n"
After="new\rvalue\n"
Input=unterminated-cr;Reconstructed=True
Before="old\r"
After="new\r"
Input=missing-final-newline;Reconstructed=True
Before="old"
After="new"
Input=added-final-newline;Reconstructed=True
Before="old"
After="new\n"
Input=removed-final-newline;Reconstructed=True
Before="old\n"
After="new"
Input=empty-from-terminated;Reconstructed=True
Before="old\n"
After=""
Input=empty-from-unterminated;Reconstructed=True
Before="old"
After=""
```
# Java AST regions distinguish duplicate methods by classes
## scenario
```json
{ "operation": "analyze-file-regions" }
```
## diff change
```diff
diff --git a/src/Workers.java b/src/Workers.java
--- a/src/Workers.java
+++ b/src/Workers.java
@@ -1,7 +1,7 @@
 class First {
-    int value() { return oldValue(); }
+    int value() { return newValue(); }
 }
 // separator
 class Second {
-    int value() { return oldValue(); }
+    int value() { return newValue(); }
 }
```
## file src/Workers.java
```java
class First {
    int value() { return newValue(); }
}
// separator
class Second {
    int value() { return newValue(); }
}
```
## expected
```text
File=src/Workers.java
Language=java
Fallback=None
BeforeRoot=program
AfterRoot=program
Regions=2
1: -2,1 +2,1 int value() { return oldValue(); } => int value() { return newValue(); }
2: -6,1 +6,1 int value() { return oldValue(); } => int value() { return newValue(); }
```
# Location drafts focus column spans
## scenario
```json
{ "operation": "location-drafts", "source": "focus.csv" }
```
## file focus.csv
```csv
File,StartLine,StartColumn,EndLine,EndColumn,Code,Message
src/macros.c,1,36,1,38,-Winvalid-token-paste,pasting formed an invalid preprocessing token
src/macros.c,2,35,2,37,-Winvalid-token-paste,pasting formed an invalid preprocessing token
```
## file src/macros.c
```c
#define LOG_TAG(id)    Trace("tag" ## id)
#define LOG_NAME(name) Trace(name ## "sfx")
```
## expected
```text
Rows=2
Diagnostics=0
Row=1;Focus=")    Trace(\u0022tag\u0022 ## id)";Language=c;Shape=3072c13c6905
Row=2;Focus=") Trace(name ## \u0022sfx\u0022)";Language=c;Shape=a720df6ae818
```
# Python AST regions split named sibling functions
## scenario
```json
{ "operation": "analyze-file-regions" }
```
## diff change
```diff
diff --git a/src/workers.py b/src/workers.py
--- a/src/workers.py
+++ b/src/workers.py
@@ -1,5 +1,8 @@
+def helper():
+    return 0
+
 def first():
-    return old_value()
+    return new_value()
 # separator
 def second():
-    return old_value()
+    return new_value()
```
## file src/workers.py
```python
def helper():
    return 0

def first():
    return new_value()
# separator
def second():
    return new_value()
```
## expected
```text
File=src/workers.py
Language=python
Fallback=None
BeforeRoot=module
AfterRoot=module
Regions=3
1: -1,0 +1,3  => def helper():
2: -2,1 +5,1 return old_value() => return new_value()
3: -5,1 +8,1 return old_value() => return new_value()
```
# Retained syntax handles created files from an empty baseline
## scenario
```json
{ "operation": "analyze-file-regions", "changeType": "created" }
```
## diff change
```diff
diff --git a/config/new.json b/config/new.json
new file mode 100644
--- /dev/null
+++ b/config/new.json
@@ -0,0 +1,3 @@
+{
+  "version": 10
+}
```
## file config/new.json
```json
{
  "version": 10
}

```
## expected
```text
File=config/new.json
Language=json
Fallback=None
BeforeRoot=document
AfterRoot=document
BeforeEnd=1,1
AfterEnd=4,1
Regions=1
1: -0,0 +1,3  => {
```
# Retained syntax handles created files with UTF-8 encoding preambles
## scenario
```json
{
  "operation": "analyze-file-regions",
  "changeType": "created",
  "utf8Bom": true
}
```
## diff change
```diff
diff --git a/src/Created.csproj b/src/Created.csproj
new file mode 100644
--- /dev/null
+++ b/src/Created.csproj
@@ -0,0 +1,3 @@
+<UTF8-BOM><Project>
+  <PropertyGroup />
+</Project>
```
## file src/Created.csproj
```xml
<Project>
  <PropertyGroup />
</Project>
```
## expected
```text
File=src/Created.csproj
Language=xml
Fallback=None
BeforeRoot=ERROR
AfterRoot=document
BeforeEnd=1,1
AfterEnd=3,11
Regions=1
1: -0,0 +1,3  => <Project>
```
# Retained syntax handles deleted files missing a terminal newline
## scenario
```json
{ "operation": "analyze-file-regions", "changeType": "deleted" }
```
## diff change
```diff
diff --git a/config/retired.json b/config/retired.json
deleted file mode 100644
--- a/config/retired.json
+++ /dev/null
@@ -1,3 +0,0 @@
-{
-  "version": 9
-}
\ No newline at end of file
```
## file config/retired.json
```json
{
  "version": 9
}
```
## expected
```text
File=config/retired.json
Language=json
Fallback=None
BeforeRoot=document
AfterRoot=document
BeforeEnd=3,2
AfterEnd=1,1
Regions=1
1: -1,3 +0,0 { =>
```
# Retained syntax handles deleted files preserving a terminal newline
## scenario
```json
{ "operation": "analyze-file-regions", "changeType": "deleted" }
```
## diff change
```diff
diff --git a/config/retired-newline.json b/config/retired-newline.json
deleted file mode 100644
--- a/config/retired-newline.json
+++ /dev/null
@@ -1,3 +0,0 @@
-{
-  "version": 9
-}
```
## file config/retired-newline.json
```json
{
  "version": 9
}
```
## expected
```text
File=config/retired-newline.json
Language=json
Fallback=None
BeforeRoot=document
AfterRoot=document
BeforeEnd=4,1
AfterEnd=1,1
Regions=1
1: -1,3 +0,0 { =>
```
# Retained syntax handles deleted files with UTF-8 encoding preambles
## scenario
```json
{
  "operation": "analyze-file-regions",
  "changeType": "deleted",
  "utf8Bom": true
}
```
## diff change
```diff
diff --git a/src/Deleted.csproj b/src/Deleted.csproj
deleted file mode 100644
--- a/src/Deleted.csproj
+++ /dev/null
@@ -1,3 +0,0 @@
-<UTF8-BOM><Project>
-  <PropertyGroup />
-</Project>
```
## file src/Deleted.csproj
```xml
<Project>
  <PropertyGroup />
</Project>
```
## expected
```text
File=src/Deleted.csproj
Language=xml
Fallback=None
BeforeRoot=document
AfterRoot=ERROR
BeforeEnd=4,1
AfterEnd=1,1
Regions=1
1: -1,3 +0,0 <Project> =>
```
# Retained syntax handles renamed files at the current path
## scenario
```json
{ "operation": "analyze-file-regions", "changeType": "renamed" }
```
## diff change
```diff
diff --git a/config/old.json b/config/current.json
similarity index 70%
rename from config/old.json
rename to config/current.json
--- a/config/old.json
+++ b/config/current.json
@@ -1,3 +1,3 @@
 {
-  "version": 9
+  "version": 10
 }
```
## file config/current.json
```json
{
  "version": 10
}
```
## expected
```text
File=config/current.json
Language=json
Fallback=None
BeforeRoot=document
AfterRoot=document
BeforeEnd=3,2
AfterEnd=3,2
Regions=1
1: -2,1 +2,1 "version": 9 => "version": 10
```
# Retained syntax ignores UTF-8 encoding preambles
## scenario
```json
{ "operation": "analyze-file-regions", "utf8Bom": true }
```
## diff change
```diff
diff --git a/src/Example.csproj b/src/Example.csproj
--- a/src/Example.csproj
+++ b/src/Example.csproj
@@ -1,5 +1,5 @@
 <UTF8-BOM><Project Sdk="Microsoft.NET.Sdk">
   <PropertyGroup>
-    <TargetFramework>net9.0</TargetFramework>
+    <TargetFramework>net10.0</TargetFramework>
   </PropertyGroup>
 </Project>
```
## file src/Example.csproj
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>
</Project>
```
## expected
```text
File=src/Example.csproj
Language=xml
Fallback=None
BeforeRoot=document
AfterRoot=document
Regions=1
1: -3,1 +3,1 <TargetFramework>net9.0</TargetFramework> => <TargetFramework>net10.0</TargetFramework>
```
# Rust AST regions distinguish duplicate functions by modules
## scenario
```json
{ "operation": "analyze-file-regions" }
```
## diff change
```diff
diff --git a/src/workers.rs b/src/workers.rs
--- a/src/workers.rs
+++ b/src/workers.rs
@@ -1,7 +1,7 @@
 mod first {
-    fn run() { old_value(); }
+    fn run() { new_value(); }
 }
 // separator
 mod second {
-    fn run() { old_value(); }
+    fn run() { new_value(); }
 }
```
## file src/workers.rs
```rust
mod first {
    fn run() { new_value(); }
}
// separator
mod second {
    fn run() { new_value(); }
}
```
## expected
```text
File=src/workers.rs
Language=rust
Fallback=None
BeforeRoot=source_file
AfterRoot=source_file
Regions=2
1: -2,1 +2,1 fn run() { old_value(); } => fn run() { new_value(); }
2: -6,1 +6,1 fn run() { old_value(); } => fn run() { new_value(); }
```
# Source windows classify resolved rows
## scenario
```json
{
  "operation": "source-windows",
  "source": "issues.csv",
  "contextLines": 0
}
```
## file issues.csv
```csv
File,Line,EndLine,Code,Message
src/alpha.cs,2,2,CA100,Use new API
src/beta.cs,2,2,CA100,Use new API
src/missing.cs,1,1,CA404,Missing file
src/alpha.cs,99,99,CA999,Stale location
src/alpha.cs,,,CA000,Invalid line
```
## file src/alpha.cs
```csharp
public class Alpha {
    void M() { OldCall(value); }
}
```
## file src/beta.cs
```csharp
public class Beta {
    void M() { OldCall(other); }
}
```
## expected
```text
Rows=5
Row=1;File=src/alpha.cs;Requested=2:0-2:0;Window=2-2;Status=resolved;Diagnostic=none;Language=csharp;Shape=3f70a03ec918
Row=2;File=src/beta.cs;Requested=2:0-2:0;Window=2-2;Status=resolved;Diagnostic=none;Language=csharp;Shape=3f70a03ec918
Row=3;File=src/missing.cs;Requested=1:0-1:0;Window=0-0;Status=missing;Diagnostic=missing-file;Language=;Shape=
Row=4;File=src/alpha.cs;Requested=99:0-99:0;Window=0-0;Status=missing;Diagnostic=line-out-of-range;Language=;Shape=
Row=5;File=src/alpha.cs;Requested=0:0-0:0;Window=0-0;Status=invalid;Diagnostic=invalid-location;Language=;Shape=
```
# Source windows preserve full spans
## scenario
```json
{ "operation": "source-windows", "source": "full-span.csv" }
```
## file full-span.csv
```csv
File,StartLine,StartColumn,EndLine,EndColumn,Code,Message
src/macros.c,1,36,1,38,-Winvalid-token-paste,pasting formed an invalid preprocessing token
src/macros.c,2,35,2,37,-Winvalid-token-paste,pasting formed an invalid preprocessing token
```
## file src/macros.c
```c
#define LOG_TAG(id)    Trace("tag" ## id)
#define LOG_NAME(name) Trace(name ## "sfx")
```
## expected
```text
Rows=2
Row=1;File=src/macros.c;Requested=1:36-1:38;Window=1-1;Status=resolved;Diagnostic=none;Language=c;Shape=ba8c1e1018fb
Row=2;File=src/macros.c;Requested=2:35-2:37;Window=2-2;Status=resolved;Diagnostic=none;Language=c;Shape=ba8c1e1018fb
```
# Source windows preserve start columns
## scenario
```json
{ "operation": "source-windows", "source": "start-column.csv" }
```
## file start-column.csv
```csv
File,Line,Column,Code,Message
src/macros.c,1,36,-Winvalid-token-paste,pasting formed an invalid preprocessing token
src/macros.c,2,35,-Winvalid-token-paste,pasting formed an invalid preprocessing token
```
## file src/macros.c
```c
#define LOG_TAG(id)    Trace("tag" ## id)
#define LOG_NAME(name) Trace(name ## "sfx")
```
## expected
```text
Rows=2
Row=1;File=src/macros.c;Requested=1:36-1:0;Window=1-1;Status=resolved;Diagnostic=none;Language=c;Shape=ba8c1e1018fb
Row=2;File=src/macros.c;Requested=2:35-2:0;Window=2-2;Status=resolved;Diagnostic=none;Language=c;Shape=ba8c1e1018fb
```
# Source windows retain parser languages without columns
## scenario
```json
{ "operation": "source-windows", "source": "languages.csv" }
```
## file languages.csv
```csv
File,Line,Code,Message
src/example.c,1,c,macro
src/example.cs,1,cs,method call
src/example.rs,1,rust,macro call
src/example.ts,1,ts,arrow function
src/example.js,1,js,function call
src/example.py,1,py,call
src/example.yaml,1,yaml,nested value
src/example.json,2,json,string member
src/example.csproj,2,xml,element
src/example.sql,1,sql,select
```
## file src/example.c
```c
#define LOG_TAG(id) Trace("tag" ## id)
```
## file src/example.cs
```csharp
public string Greet(string name) => Format("hi {0}", name);
```
## file src/example.rs
```rust
fn greet(name: &str) -> String { format!("hi {}", name) }
```
## file src/example.ts
```typescript
const greet = (name: string): string => formatMsg(name, `hi`);
```
## file src/example.js
```javascript
function greet(name) { return formatMsg(name, `hi`); }
```
## file src/example.py
```python
return format_msg(name, "hi")
```
## file src/example.yaml
```yaml
label: "first entry"
```
## file src/example.json
```json
{
  "name": "greeter"
}
```
## file src/example.csproj
```xml
<Project>
  <PackageReference Include="Example" />
</Project>
```
## file src/example.sql
```sql
select name from items;
```
## expected
```text
Rows=10
Row=1;File=src/example.c;Requested=1:0-1:0;Window=1-1;Status=resolved;Diagnostic=none;Language=c;Shape=ba8c1e1018fb
Row=2;File=src/example.cs;Requested=1:0-1:0;Window=1-1;Status=resolved;Diagnostic=none;Language=csharp;Shape=569d84ceb773
Row=3;File=src/example.rs;Requested=1:0-1:0;Window=1-1;Status=resolved;Diagnostic=none;Language=rust;Shape=25ae2ace3618
Row=4;File=src/example.ts;Requested=1:0-1:0;Window=1-1;Status=resolved;Diagnostic=none;Language=typescript;Shape=f2a152d2d8a4
Row=5;File=src/example.js;Requested=1:0-1:0;Window=1-1;Status=resolved;Diagnostic=none;Language=javascript;Shape=f98c861accbc
Row=6;File=src/example.py;Requested=1:0-1:0;Window=1-1;Status=resolved;Diagnostic=none;Language=python;Shape=b5e6f5fd9074
Row=7;File=src/example.yaml;Requested=1:0-1:0;Window=1-1;Status=resolved;Diagnostic=none;Language=yaml;Shape=71acb44759b1
Row=8;File=src/example.json;Requested=2:0-2:0;Window=2-2;Status=resolved;Diagnostic=none;Language=json;Shape=2835e1bb68c7
Row=9;File=src/example.csproj;Requested=2:0-2:0;Window=2-2;Status=resolved;Diagnostic=none;Language=xml;Shape=ca484c504202
Row=10;File=src/example.sql;Requested=1:0-1:0;Window=1-1;Status=resolved;Diagnostic=none;Language=text;Shape=a0ff5ecaa3b2
```
# Transform edit groups dedup patches by delta
## scenario
```json
{ "operation": "dedup-patches" }
```
## diff alpha
```diff
diff --git a/alpha.cs b/alpha.cs
--- a/alpha.cs
+++ b/alpha.cs
@@ -1 +1 @@
-log(name);
+log(name.GetString());
```
## diff beta
```diff
diff --git a/beta.cs b/beta.cs
--- a/beta.cs
+++ b/beta.cs
@@ -1 +1 @@
-warn(share);
+warn(share.GetString());
```
## diff gamma
```diff
diff --git a/gamma.cs b/gamma.cs
--- a/gamma.cs
+++ b/gamma.cs
@@ -1 +1 @@
-emit(payload);
+emit(payload);
```
## expected
```text
[
  {
    "id": "32c8d8e51274",
    "shapeName": "syntactic",
    "beforeShape": "global_statement(expression_statement(invocation_expression(function=identifier,arguments=argument_list((,argument(identifier),))),;))",
    "afterShape": "global_statement(expression_statement(invocation_expression(function=identifier,arguments=argument_list((,argument(invocation_expression(function=member_access_expression(expression=identifier,.,name=identifier),arguments=argument_list((,)))),))),;))",
    "edits": [
      {
        "editKey": "vYnNJczz2RRn0\u002B9ccFDB/Qf\u002Bmt6EJDNemCAIV8cK2bM=",
        "filePath": "alpha.cs",
        "hunkIndex": 1,
        "oldStart": 1,
        "oldCount": 1,
        "newStart": 1,
        "newCount": 1,
        "line": 1
      },
      {
        "editKey": "DAjI\u002B506MvgQ919lW8wQB1C9ZVrvwfcYGRQzs6NUcho=",
        "filePath": "beta.cs",
        "hunkIndex": 1,
        "oldStart": 1,
        "oldCount": 1,
        "newStart": 1,
        "newCount": 1,
        "line": 1
      }
    ]
  },
  {
    "id": "f744283dac95",
    "shapeName": "syntactic",
    "beforeShape": "global_statement(expression_statement(invocation_expression(function=identifier,arguments=argument_list((,argument(identifier),))),;))",
    "afterShape": "global_statement(expression_statement(invocation_expression(function=identifier,arguments=argument_list((,argument(identifier),))),;))",
    "edits": [
      {
        "editKey": "zUhRJBZg5VP57dj5Q/tWtWXnKunl/pRN5CpEvr9WKPQ=",
        "filePath": "gamma.cs",
        "hunkIndex": 1,
        "oldStart": 1,
        "oldCount": 1,
        "newStart": 1,
        "newCount": 1,
        "line": 1
      }
    ]
  }
]
```
# Transform edit keys distinguish structured content
## scenario
```json
{ "operation": "structured-edit-keys" }
```
## diff duplicate
```diff
diff --git a/identical.cs b/identical.cs
--- a/identical.cs
+++ b/identical.cs
@@ -1 +1 @@
-old();
+new();
@@ -100 +100 @@
-old();
+new();
```
## diff blank-insertion
```diff
diff --git a/blank.cs b/blank.cs
--- a/blank.cs
+++ b/blank.cs
@@ -1,0 +1 @@
+
```
## diff blank-replacement
```diff
diff --git a/blank.cs b/blank.cs
--- a/blank.cs
+++ b/blank.cs
@@ -1 +1 @@
-
+
```
## diff context
```diff
diff --git a/context.cs b/context.cs
--- a/context.cs
+++ b/context.cs
@@ -1,3 +1,3 @@
 anchorA
-old();
+new();
 anchorB
@@ -10,3 +10,3 @@
 anchorA
 anchorB
-old();
+new();
```
## expected
```text
{
  "identicalDuplicateIdentities": 2,
  "identicalDuplicateIdentitiesStable": true,
  "blankLineSequenceIdentities": 2,
  "contextPlacementIdentities": 2
}
```
# Transform edit keys stable across line moves and duplicates
## scenario
```json
{ "operation": "stable-edit-keys" }
```
## diff singleton
```diff
diff --git a/sample.cs b/sample.cs
--- a/sample.cs
+++ b/sample.cs
@@ -1 +1 @@
-old();
+new();
```
## diff shifted
```diff
diff --git a/sample.cs b/sample.cs
--- a/sample.cs
+++ b/sample.cs
@@ -50 +50 @@
-old();
+new();
```
## diff duplicate
```diff
diff --git a/sample.cs b/sample.cs
--- a/sample.cs
+++ b/sample.cs
@@ -1 +1 @@
-old();
+new();
@@ -100,2 +100,2 @@
 different context
-old();
+new();
```
## expected
```text
{
  "shiftedIdentityStable": true,
  "duplicateInvalidatesSingleton": true,
  "duplicateIdentityCount": 2,
  "duplicateIdentitiesAmbiguous": true
}
```
# Transform review renders exact regions
## scenario
```json
{
  "operation": "select-exact-regions",
  "contextLines": 3,
  "blankContextLine": " context before one"
}
```
## diff input
```diff
diff --git a/sample.cs b/sample.cs
--- a/sample.cs
+++ b/sample.cs
@@ -20,2 +4 @@
-old first
-old second
+new first
@@ -38,5 +18,5 @@
 context before one
 context before two
-old later
+new later
 context after one
-old neighbor
+new neighbor
@@ -50,2 +30,0 @@
-deleted first
-deleted second
```
## diff synthesized
```diff
diff --git a/sample.cs b/sample.cs
--- a/sample.cs
+++ b/sample.cs
@@ -10,3 +10,3 @@
-old focus
-preserved
-old neighbor
+new focus
+preserved
+new neighbor
```
## expected
```text
Shifted=@@ -40 +20 @@
Context=@@ -38,4 +18,4 @@| context before one| context before two|-old later|+new later| context after one
BlankBoundary=@@ -39,3 +19,3 @@| context before two|-old later|+new later| context after one
SynthesizedContext=@@ -10,2 +10,2 @@|-old focus|+new focus| preserved
Deletion=@@ -50,2 +30,0 @@
```
# TypeScript AST regions distinguish duplicate methods by classes
## scenario
```json
{ "operation": "analyze-file-regions" }
```
## diff change
```diff
diff --git a/src/workers.ts b/src/workers.ts
--- a/src/workers.ts
+++ b/src/workers.ts
@@ -1,7 +1,7 @@
 class First {
-    run() { return oldValue(); }
+    run() { return newValue(); }
 }
 // separator
 class Second {
-    run() { return oldValue(); }
+    run() { return newValue(); }
 }
```
## file src/workers.ts
```typescript
class First {
    run() { return newValue(); }
}
// separator
class Second {
    run() { return newValue(); }
}
```
## expected
```text
File=src/workers.ts
Language=typescript
Fallback=None
BeforeRoot=program
AfterRoot=program
Regions=2
1: -2,1 +2,1 run() { return oldValue(); } => run() { return newValue(); }
2: -6,1 +6,1 run() { return oldValue(); } => run() { return newValue(); }
```
# XML AST regions conservatively retain adjacent parent elements
## scenario
```json
{ "operation": "analyze-file-regions" }
```
## diff change
```diff
diff --git a/config/workers.xml b/config/workers.xml
--- a/config/workers.xml
+++ b/config/workers.xml
@@ -1,4 +1,4 @@
 <workers>
-  <first><value>old</value></first>
-  <second><value>old</value></second>
+  <first><value>new</value></first>
+  <second><value>new</value></second>
 </workers>
```
## file config/workers.xml
```xml
<workers>
  <first><value>new</value></first>
  <second><value>new</value></second>
</workers>
```
## expected
```text
File=config/workers.xml
Language=xml
Fallback=None
BeforeRoot=document
AfterRoot=document
Regions=1
1: -2,2 +2,2 <first><value>old</value></first> => <first><value>new</value></first>
```
# YAML AST regions split named mapping entries
## scenario
```json
{ "operation": "analyze-file-regions" }
```
## diff change
```diff
diff --git a/config/workers.yaml b/config/workers.yaml
--- a/config/workers.yaml
+++ b/config/workers.yaml
@@ -1,4 +1,4 @@
 first:
-  value: old
+  value: new
 second:
-  value: old
+  value: new
```
## file config/workers.yaml
```yaml
first:
  value: new
second:
  value: new
```
## expected
```text
File=config/workers.yaml
Language=yaml
Fallback=None
BeforeRoot=stream
AfterRoot=stream
Regions=2
1: -2,1 +2,1 value: old => value: new
2: -4,1 +4,1 value: old => value: new
```
