# Transform run limit settings
## scenario
```json
{
  "operation": "transform-run-limits",
  "variants": [
    "variants/snake/.compose.settings.json",
    "variants/camel/.compose.settings.json",
    "variants/invalid/.compose.settings.json"
  ]
}
```
## file variants/snake/.compose.settings.json
```json
{
  "transform_no_progress_limit": 5,
  "transform_pass_limit": "42"
}
```
## file variants/camel/.compose.settings.json
```json
{
  "transformNoProgressLimit": "7",
  "transformPassLimit": 80
}
```
## file variants/invalid/.compose.settings.json
```json
{
  "transform_no_progress_limit": 0,
  "transform_pass_limit": -1
}
```
## expected
```text
SettingsNoProgressLimit: 5
SettingsPassLimit: 42
CamelNoProgressLimit: 7
CamelPassLimit: 80
InvalidNoProgressLimit: none
InvalidPassLimit: none
```
# Workspace anchored settings discovery
## scenario
```json
{
  "operation": "workspace-discovery"
}
```
## file workspace/.compose.settings.json
```json
{
  "parallel_degree": 7,
  "language_model": "workspace-model"
}
```
## expected
```text
Workspace: workspace
ParallelDegree: 7
LanguageModel: workspace-model
```
