# Code shape extractor classifies flat snippets
## scenario
```json
{
  "operation": "shape-report",
  "language": "cpp",
  "issueId": "issue-001",
  "beforeId": "diff-001:before",
  "afterId": "diff-001:after",
  "inputs": [
    { "sourceId": "issue-001", "text": "MI_T(\"##property##\")" },
    { "sourceId": "diff-001:before", "text": "MI_T(\"##property##\")" },
    { "sourceId": "diff-001:after", "text": "MI_T(\"property\")" },
    { "sourceId": "empty", "text": "" }
  ]
}
```
## expected
```text
{
  "results": [
    {
      "id": "issue-001",
      "shapes": {
        "language": "cpp",
        "shapes": [
          {
            "name": "syntactic",
            "key": "e49e15825a23",
            "representation": "expression_statement(call_expression(function=identifier,arguments=argument_list((,string_literal(quote,string_content,quote),))),;)"
          },
          {
            "name": "concrete",
            "key": "d8ffb3d814b3",
            "representation": "expression_statement(call_expression(function=identifier[\u0022MI_T\u0022],arguments=argument_list(([\u0022(\u0022],string_literal(quote[\u0022\\\u0022\u0022],string_content[\u0022##property##\u0022],quote[\u0022\\\u0022\u0022]),)[\u0022)\u0022])),;[\u0022\u0022])"
          }
        ]
      },
      "diagnostics": []
    },
    {
      "id": "diff-001:before",
      "shapes": {
        "language": "cpp",
        "shapes": [
          {
            "name": "syntactic",
            "key": "e49e15825a23",
            "representation": "expression_statement(call_expression(function=identifier,arguments=argument_list((,string_literal(quote,string_content,quote),))),;)"
          },
          {
            "name": "concrete",
            "key": "d8ffb3d814b3",
            "representation": "expression_statement(call_expression(function=identifier[\u0022MI_T\u0022],arguments=argument_list(([\u0022(\u0022],string_literal(quote[\u0022\\\u0022\u0022],string_content[\u0022##property##\u0022],quote[\u0022\\\u0022\u0022]),)[\u0022)\u0022])),;[\u0022\u0022])"
          }
        ]
      },
      "diagnostics": []
    },
    {
      "id": "diff-001:after",
      "shapes": {
        "language": "cpp",
        "shapes": [
          {
            "name": "syntactic",
            "key": "e49e15825a23",
            "representation": "expression_statement(call_expression(function=identifier,arguments=argument_list((,string_literal(quote,string_content,quote),))),;)"
          },
          {
            "name": "concrete",
            "key": "491efe05baaf",
            "representation": "expression_statement(call_expression(function=identifier[\u0022MI_T\u0022],arguments=argument_list(([\u0022(\u0022],string_literal(quote[\u0022\\\u0022\u0022],string_content[\u0022property\u0022],quote[\u0022\\\u0022\u0022]),)[\u0022)\u0022])),;[\u0022\u0022])"
          }
        ]
      },
      "diagnostics": []
    },
    {
      "id": "empty",
      "diagnostics": [
        {
          "id": "empty",
          "code": "empty-snippet",
          "message": "Snippet text is empty."
        }
      ]
    }
  ],
  "sameObservedKey": true,
  "differentAfterKey": false,
  "edit": {
    "name": "syntactic",
    "key": "52293188d7c3",
    "representation": "EDIT(before=expression_statement(call_expression(function=identifier,arguments=argument_list((,string_literal(quote,string_content,quote),))),;),after=expression_statement(call_expression(function=identifier,arguments=argument_list((,string_literal(quote,string_content,quote),))),;))"
  }
}
```
