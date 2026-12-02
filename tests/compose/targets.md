# Target service catalog API
## scenario
```json
{
  "operation": "catalog-api"
}
```
## catalog queries
```json
{
  "all": "all",
  "anchorTargetId": "alpha-api",
  "unrelatedDirectory": "unrelated",
  "name": "name:alpha-api",
  "label": "label:backend",
  "regex": "regex:.*-api$",
  "bareId": "gamma-tests",
  "glob": "*-worker"
}
```
## file .compose.targets.json
```json
{
  "targets": [
    {
      "id": "beta-worker",
      "path": "services/beta",
      "kind": "package",
      "labels": [ "workers", "backend" ],
      "writeBoundary": "repo"
    },
    {
      "id": "alpha-api",
      "path": "services/alpha",
      "project": "services/alpha/.compose.project.json",
      "kind": "repo",
      "labels": [ "api", "backend" ]
    },
    {
      "id": "gamma-tests",
      "path": "tests/gamma",
      "kind": "folder",
      "labels": [ "tests" ]
    }
  ]
}
```
## expected
```text
# List
beta-worker: Kind=package, Path=<workspace>/services/beta, Labels=backend,workers, WriteBoundary=repo, Project=(none)
alpha-api: Kind=repo, Path=<workspace>/services/alpha, Labels=api,backend, WriteBoundary=(none), Project=<workspace>/services/alpha/.compose.project.json
gamma-tests: Kind=folder, Path=<workspace>/tests/gamma, Labels=tests, WriteBoundary=(none), Project=(none)
# Resolve all
alpha-api, beta-worker, gamma-tests
# Resolve default selector
alpha-api, beta-worker, gamma-tests
# Workspace anchored discovery
alpha-api, beta-worker, gamma-tests
AlphaPath: <workspace>/services/alpha
AlphaProject: <workspace>/services/alpha/.compose.project.json
# Resolve name
alpha-api
# Resolve label
alpha-api, beta-worker
# Resolve regex
alpha-api
# Reject bare id
ExceptionType: InvalidOperationException
# Reject glob
ExceptionType: InvalidOperationException
```
# Target service default catalog
## scenario
```json
{
  "operation": "default-catalog"
}
```
## file .compose.project.json
```json
{}
```
## expected
```text
Id: default
Path: <workspace>
Project: (null)
ResolvedProject: <workspace>/.compose.project.json
ValidationValid: True
```
# Target service validation
## scenario
```json
{
  "operation": "validation"
}
```
## file .compose.targets.json
```json
{
  "targets": [
    { "id": "alpha-api", "path": "services/alpha" },
    { "id": "alpha-api", "path": "services/duplicate" },
    { "id": "missing-path" },
    { "id": "", "path": "services/no-id" }
  ]
}
```
## expected
```text
TargetCount: 4
Valid: False
- Duplicate target id `alpha-api`.
- Target `missing-path` must specify `path`.
- Target id is required.
```
# Target workspace anchors relative project paths
## scenario
```json
{
  "operation": "workspace-project-path",
  "targetId": "ada",
  "workspaceDirectory": "workspace",
  "unrelatedDirectory": "unrelated",
  "resolvedLabel": "Resolved",
  "localPath": "parsers/compose-ada",
  "project": "parsers/compose-ada/.compose.project.json"
}
```
## file workspace/parsers/compose-ada/.compose.project.json
```json
{}
```
## expected
```text
# Workspace anchored project path
Resolved: TargetRelative=parsers/compose-ada, ProjectRelative=parsers/compose-ada/.compose.project.json, ProjectIsAbsolute=True, ProjectUnderWorkspace=True
```
