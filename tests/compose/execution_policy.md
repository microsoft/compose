# Policy hook observability events
## scenario
```json
{
  "policy": {
    "workspaceBoundary": "<workspace>",
    "allowReadsOutsideBoundary": false
  },
  "steps": [
    { "id": "pre denied", "tool": "edit", "path": "/other/file.cs" },
    {
      "id": "post filtered",
      "hook": "post",
      "tool": "glob",
      "resultLines": [
        "<workspace>/src/foo.cs",
        "/other/file.cs"
      ]
    }
  ],
  "observeEvents": "details"
}
```
## expected
```text
pre denied: DENIED — Access denied: the path '/other/file.cs' is outside the allowed working directory '/workspace/project'. You can only access files in the working directory or any subdirectories.
post filtered: MODIFIED
/workspace/project/src/foo.cs
Event=agent.policy.denied,Tool=edit,Removed=0,Remaining=0,HasReason=True
Event=agent.policy.filtered,Tool=glob,Removed=1,Remaining=1,RemovedPaths=<outside>/file.cs,HasReason=True
```
# Post hook all results filtered
## scenario
```json
{
  "policy": {
    "workspaceBoundary": "<workspace>",
    "deniedPaths": [ "docs/**", "scripts/**" ],
    "filters": {
      "includedPatterns": [ "src/**" ]
    }
  },
  "steps": [
    {
      "id": "glob all filtered",
      "hook": "post",
      "tool": "glob",
      "resultLines": [
        "<workspace>/docs/readme.md",
        "<workspace>/scripts/build.sh"
      ]
    }
  ]
}
```
## expected
```text
glob all filtered: MODIFIED
No results after applying policy rules.
```
# Post hook rg glob filtering
## scenario
```json
{
  "policy": {
    "workspaceBoundary": "<workspace>",
    "stateDirectory": "<state>",
    "allowReadsOutsideBoundary": false,
    "deniedPaths": [ "scripts/**" ],
    "filters": {
      "excludedPatterns": [ "scripts/**" ]
    }
  },
  "steps": [
    {
      "id": "glob mixed paths",
      "hook": "post",
      "tool": "glob",
      "resultLines": [
        "<workspace>/src/foo.cs",
        "/other/secret.cs",
        "<state>/root.md",
        "<workspace>/scripts/build.sh"
      ]
    },
    {
      "id": "rg mixed paths",
      "hook": "post",
      "tool": "rg",
      "resultLines": [
        "<workspace>/src/foo.cs:10:let x = 1;",
        "/other/secret.cs:5:secret",
        "<workspace>/scripts/build.sh:1:#!/bin/bash"
      ]
    },
    {
      "id": "glob all allowed",
      "hook": "post",
      "tool": "glob",
      "resultLines": [
        "<workspace>/src/foo.cs",
        "<workspace>/src/bar.cs"
      ]
    },
    {
      "id": "view (not rg/glob)",
      "hook": "post",
      "tool": "view",
      "resultLines": [
        "<workspace>/src/foo.cs",
        "/other/secret.cs",
        "<state>/root.md",
        "<workspace>/scripts/build.sh"
      ]
    }
  ]
}
```
## expected
```text
glob mixed paths: MODIFIED
/workspace/project/src/foo.cs
rg mixed paths: MODIFIED
/workspace/project/src/foo.cs:10:let x = 1;
glob all allowed: UNMODIFIED
view (not rg/glob): UNMODIFIED
```
# Pre hook filter patterns
## scenario
```json
{
  "policy": {
    "workspaceBoundary": "<workspace>",
    "filters": {
      "includedPatterns": [ "src/**" ],
      "excludedPatterns": [ "src/generated/**" ]
    }
  },
  "steps": [
    { "id": "view included path", "tool": "view", "path": "<workspace>/src/foo.cs" },
    { "id": "view excluded path", "tool": "view", "path": "<workspace>/src/generated/auto.cs" },
    { "id": "view outside include", "tool": "view", "path": "<workspace>/docs/readme.md" },
    { "id": "edit excluded path", "tool": "edit", "path": "<workspace>/src/generated/auto.cs" }
  ]
}
```
## expected
```text
view included path: ALLOWED
view excluded path: ALLOWED
view outside include: ALLOWED
edit excluded path: DENIED — Access denied: the path '/workspace/project/src/generated/auto.cs' is not allowed by the configured filter patterns. Only files matching the inclusion filters (and not excluded) may be accessed.
```
# Pre hook Git write policy
## scenario
```json
{
  "policy": {
    "workspaceBoundary": "<workspace>",
    "allowGitWrites": false
  },
  "steps": [
    { "id": "status", "tool": "bash", "command": "git status --short" },
    { "id": "scoped diff", "tool": "bash", "command": "git -C <workspace> diff --stat" },
    { "id": "absolute log", "tool": "bash", "command": "/usr/bin/git log -1" },
    { "id": "environment branch list", "tool": "bash", "command": "env GIT_OPTIONAL_LOCKS=0 git branch --list" },
    { "id": "branch filter", "tool": "bash", "command": "git branch --contains HEAD" },
    { "id": "branch filter pattern", "tool": "bash", "command": "git branch --contains HEAD main" },
    { "id": "combined branch flags", "tool": "bash", "command": "git branch -avv" },
    { "id": "remote list", "tool": "bash", "command": "git remote -v" },
    { "id": "remote url", "tool": "bash", "command": "git remote get-url origin" },
    { "id": "config read", "tool": "bash", "command": "git config --get user.name" },
    { "id": "typed config read", "tool": "bash", "command": "git config --bool feature.enabled" },
    { "id": "tag list", "tool": "bash", "command": "git tag --list 'v*'" },
    { "id": "tag contains", "tool": "bash", "command": "git tag --contains HEAD" },
    { "id": "tag annotations", "tool": "bash", "command": "git tag -ln5 'v*'" },
    { "id": "tag spaced annotations", "tool": "bash", "command": "git tag -n 1" },
    { "id": "tag filtered pattern", "tool": "bash", "command": "git tag --contains HEAD 'v*'" },
    { "id": "ls remote", "tool": "bash", "command": "git ls-remote origin" },
    { "id": "reflog", "tool": "bash", "command": "git reflog" },
    { "id": "stash list", "tool": "bash", "command": "git stash list" },
    { "id": "worktree list", "tool": "bash", "command": "git worktree list" },
    { "id": "submodule status", "tool": "bash", "command": "git submodule status" },
    { "id": "non-git build", "tool": "bash", "command": "dotnet build" },
    { "id": "read chain", "tool": "bash", "command": "git status && dotnet build" },
    { "id": "add", "tool": "bash", "command": "git add ." },
    { "id": "commit", "tool": "bash", "command": "git commit -am update" },
    { "id": "push", "tool": "bash", "command": "git push origin HEAD" },
    { "id": "fetch", "tool": "bash", "command": "git fetch origin" },
    { "id": "checkout", "tool": "bash", "command": "git checkout main" },
    { "id": "switch", "tool": "bash", "command": "git switch -c feature" },
    { "id": "reset", "tool": "bash", "command": "git reset --hard" },
    { "id": "restore", "tool": "bash", "command": "git restore ." },
    { "id": "clean", "tool": "bash", "command": "git clean -fd" },
    { "id": "stash", "tool": "bash", "command": "git stash push" },
    { "id": "merge", "tool": "bash", "command": "git merge feature" },
    { "id": "rebase", "tool": "bash", "command": "git rebase main" },
    { "id": "cherry-pick", "tool": "bash", "command": "git cherry-pick abc123" },
    { "id": "revert", "tool": "bash", "command": "git revert abc123" },
    { "id": "branch create", "tool": "bash", "command": "git branch feature" },
    { "id": "branch delete", "tool": "bash", "command": "git branch -D feature" },
    { "id": "tag create", "tool": "bash", "command": "git tag v1" },
    { "id": "worktree add", "tool": "bash", "command": "git worktree add ../other" },
    { "id": "remote add", "tool": "bash", "command": "git remote add fork https://example.test/repo" },
    { "id": "config write", "tool": "bash", "command": "git config user.name bot" },
    { "id": "submodule update", "tool": "bash", "command": "git submodule update --init" },
    { "id": "unknown git", "tool": "bash", "command": "git frobnicate" },
    { "id": "mixed chain", "tool": "bash", "command": "dotnet build && git commit -am update" },
    { "id": "nested bash", "tool": "bash", "command": "bash -lc \"git push origin HEAD\"" },
    { "id": "nested powershell", "tool": "bash", "command": "pwsh -Command \"git reset --hard\"" },
    { "id": "command wrapper", "tool": "bash", "command": "command git commit -am update" },
    { "id": "sudo wrapper", "tool": "bash", "command": "sudo git commit -am update" },
    { "id": "time wrapper", "tool": "bash", "command": "time git commit -am update" },
    { "id": "exec wrapper", "tool": "bash", "command": "exec git push origin HEAD" },
    { "id": "nice wrapper", "tool": "bash", "command": "nice git reset --hard" },
    { "id": "timeout wrapper", "tool": "bash", "command": "timeout 30 git clean -fd" },
    { "id": "eval wrapper", "tool": "bash", "command": "eval git commit -am update" },
    { "id": "xargs wrapper", "tool": "bash", "command": "printf '%s\\n' file | xargs git add" },
    { "id": "find wrapper", "tool": "bash", "command": "find . -name '*.cs' -exec git add {} \\;" },
    { "id": "cmd read", "tool": "bash", "command": "cmd /c git status" },
    { "id": "cmd call wrapper", "tool": "bash", "command": "cmd /c call git commit -am update" },
    { "id": "cmd start wrapper", "tool": "bash", "command": "cmd /c start /wait git commit -am update" },
    { "id": "encoded powershell", "tool": "bash", "command": "cmd /c powershell -EncodedCommand Z2l0IHB1c2g=" },
    { "id": "powershell expression", "tool": "bash", "command": "pwsh -Command \"Invoke-Expression 'git push origin HEAD'\"" },
    { "id": "powershell process", "tool": "bash", "command": "pwsh -Command \"Start-Process git -ArgumentList 'push origin HEAD' -Wait\"" },
    { "id": "shell conditional", "tool": "bash", "command": "if git push origin HEAD; then echo bad; fi" },
    { "id": "shell loop", "tool": "bash", "command": "for file in *.cs; do git add \"$file\"; done" },
    { "id": "quoted windows git", "tool": "bash", "command": "cmd /c \"C:\\Program Files\\Git\\bin\\git.exe\" reset --hard" },
    { "id": "stdin shell", "tool": "bash", "command": "bash -s <<< \"git push origin HEAD\"" },
    { "id": "dynamic git", "tool": "bash", "command": "echo $(git commit -am update)" },
    { "id": "missing command", "tool": "bash", "missingArguments": true },
    { "id": "interactive shell", "tool": "bash", "command": "bash" },
    { "id": "opaque build script", "tool": "bash", "command": "bash build.sh" },
    { "id": "interactive input", "tool": "write-bash", "input": "git commit -am update" },
    { "id": "powershell git", "tool": "powershell", "command": "git push origin HEAD" },
    { "id": "powershell input", "tool": "write-powershell", "input": "git push origin HEAD" },
    {
      "id": "explicit write policy",
      "tool": "bash",
      "command": "git commit -am update",
      "policy": {
        "workspaceBoundary": "<workspace>",
        "allowGitWrites": true
      }
    }
  ],
  "observeEvents": "summary"
}
```
## expected
```text
status: ALLOWED
scoped diff: ALLOWED
absolute log: ALLOWED
environment branch list: ALLOWED
branch filter: ALLOWED
branch filter pattern: ALLOWED
combined branch flags: ALLOWED
remote list: ALLOWED
remote url: ALLOWED
config read: ALLOWED
typed config read: ALLOWED
tag list: ALLOWED
tag contains: ALLOWED
tag annotations: ALLOWED
tag spaced annotations: ALLOWED
tag filtered pattern: ALLOWED
ls remote: ALLOWED
reflog: ALLOWED
stash list: ALLOWED
worktree list: ALLOWED
submodule status: ALLOWED
non-git build: ALLOWED
read chain: ALLOWED
add: DENIED — Git read-only policy denied `git add` because it may modify Git state.
commit: DENIED — Git read-only policy denied `git commit` because it may modify Git state.
push: DENIED — Git read-only policy denied `git push` because it may modify Git state.
fetch: DENIED — Git read-only policy denied `git fetch` because it may modify Git state.
checkout: DENIED — Git read-only policy denied `git checkout` because it may modify Git state.
switch: DENIED — Git read-only policy denied `git switch` because it may modify Git state.
reset: DENIED — Git read-only policy denied `git reset` because it may modify Git state.
restore: DENIED — Git read-only policy denied `git restore` because it may modify Git state.
clean: DENIED — Git read-only policy denied `git clean` because it may modify Git state.
stash: DENIED — Git read-only policy denied `git stash` because it may modify Git state.
merge: DENIED — Git read-only policy denied `git merge` because it may modify Git state.
rebase: DENIED — Git read-only policy denied `git rebase` because it may modify Git state.
cherry-pick: DENIED — Git read-only policy denied `git cherry-pick` because it may modify Git state.
revert: DENIED — Git read-only policy denied `git revert` because it may modify Git state.
branch create: DENIED — Git read-only policy denied `git branch` because it may modify Git state.
branch delete: DENIED — Git read-only policy denied `git branch` because it may modify Git state.
tag create: DENIED — Git read-only policy denied `git tag` because it may modify Git state.
worktree add: DENIED — Git read-only policy denied `git worktree` because it may modify Git state.
remote add: DENIED — Git read-only policy denied `git remote` because it may modify Git state.
config write: DENIED — Git read-only policy denied `git config` because it may modify Git state.
submodule update: DENIED — Git read-only policy denied `git submodule` because it may modify Git state.
unknown git: DENIED — Git read-only policy denied `git frobnicate` because it may modify Git state.
mixed chain: DENIED — Git read-only policy denied `git commit` because it may modify Git state.
nested bash: DENIED — Git read-only policy denied `git push` because it may modify Git state.
nested powershell: DENIED — Git read-only policy denied `git reset` because it may modify Git state.
command wrapper: DENIED — Git read-only policy denied `git commit` because it may modify Git state.
sudo wrapper: DENIED — Git read-only policy denied `git commit` because it may modify Git state.
time wrapper: DENIED — Git read-only policy denied `git commit` because it may modify Git state.
exec wrapper: DENIED — Git read-only policy denied `git push` because it may modify Git state.
nice wrapper: DENIED — Git read-only policy denied `git reset` because it may modify Git state.
timeout wrapper: DENIED — Git read-only policy denied `git clean` because it may modify Git state.
eval wrapper: DENIED — Git read-only policy denied `git commit` because it may modify Git state.
xargs wrapper: DENIED — Git read-only policy denied `git add` because it may modify Git state.
find wrapper: DENIED — Git read-only policy denied `git add` because it may modify Git state.
cmd read: ALLOWED
cmd call wrapper: DENIED — Git read-only policy denied `git commit` because it may modify Git state.
cmd start wrapper: DENIED — Git read-only policy denied `git commit` because it may modify Git state.
encoded powershell: DENIED — Git read-only policy denied `opaque encoded shell command` because it may modify Git state.
powershell expression: DENIED — Git read-only policy denied `git push` because it may modify Git state.
powershell process: DENIED — Git read-only policy denied `git push` because it may modify Git state.
shell conditional: DENIED — Git read-only policy denied `git push` because it may modify Git state.
shell loop: DENIED — Git read-only policy denied `git add` because it may modify Git state.
quoted windows git: DENIED — Git read-only policy denied `git reset` because it may modify Git state.
stdin shell: DENIED — Git read-only policy denied an interactive nested shell because subsequent commands cannot be inspected.
dynamic git: DENIED — Git read-only policy denied `dynamic git` because it may modify Git state.
missing command: DENIED — Git read-only policy denied the terminal call because its command could not be inspected.
interactive shell: DENIED — Git read-only policy denied an interactive nested shell because subsequent commands cannot be inspected.
opaque build script: ALLOWED
interactive input: DENIED — Git read-only policy denied interactive terminal input because subsequent commands cannot be inspected.
powershell git: DENIED — Git read-only policy denied `git push` because it may modify Git state.
powershell input: DENIED — Git read-only policy denied interactive terminal input because subsequent commands cannot be inspected.
explicit write policy: ALLOWED
DeniedEvents=49
AllDeniedEventsHaveReasons=True
```
# Pre hook missing path fail closed
## scenario
```json
{
  "policy": {
    "workspaceBoundary": "<workspace>"
  },
  "steps": [
    { "id": "view without path arg", "tool": "view", "missingArguments": true },
    { "id": "rg without path arg", "tool": "rg", "missingArguments": true }
  ]
}
```
## expected
```text
view without path arg: DENIED — Access denied: could not determine the file path for 'view'. Ensure the tool arguments identify the target path.
rg without path arg: ALLOWED
```
# Pre hook nested repository access
## scenario
```json
{
  "fixture": "nested-repository",
  "policy": {
    "workspaceBoundary": "<workspace>",
    "filters": {
      "excludeNestedRepos": true
    }
  },
  "steps": [
    { "id": "edit root workspace file", "tool": "edit", "path": "<workspace>/src/root.cs" },
    { "id": "view nested repo default", "tool": "view", "path": "<workspace>/src/vendor/lib.cs" },
    { "id": "edit nested repo", "tool": "edit", "path": "<workspace>/src/vendor/lib.cs" },
    {
      "id": "view nested repo read-blocked",
      "tool": "view",
      "path": "<workspace>/src/vendor/lib.cs",
      "policy": {
        "workspaceBoundary": "<workspace>",
        "allowReadsInNestedRepos": false,
        "filters": {
          "excludeNestedRepos": true
        }
      }
    },
    {
      "id": "glob nested repo filtered",
      "hook": "post",
      "tool": "glob",
      "resultLines": [
        "<workspace>/src/root.cs",
        "<workspace>/src/vendor/lib.cs"
      ],
      "policy": {
        "workspaceBoundary": "<workspace>",
        "allowReadsInNestedRepos": false,
        "filters": {
          "excludeNestedRepos": true
        }
      }
    }
  ]
}
```
## expected
```text
edit root workspace file: ALLOWED
view nested repo default: ALLOWED
edit nested repo: DENIED — Access denied: the path '<workspace>/src/vendor/lib.cs' is inside a nested repository. Modifications to nested repositories (submodules) are not permitted.
view nested repo read-blocked: DENIED — Access denied: the path '<workspace>/src/vendor/lib.cs' is inside a nested repository. Nested repositories (submodules) are out of scope for this agent.
glob nested repo filtered: MODIFIED
<workspace>/src/root.cs
```
# Pre hook owned transform context and scratch access
## scenario
```json
{
  "policy": {
    "workspaceBoundary": "<workspace>",
    "stateDirectory": "<state>",
    "contextDirectory": "<context>",
    "scratchDirectory": "<scratch>",
    "readOnly": true
  },
  "steps": [
    { "id": "view transform context", "tool": "view", "path": "<context>/plan.md" },
    { "id": "edit transform context", "tool": "edit", "path": "<context>/plan.md" },
    { "id": "view current scratch", "tool": "view", "path": "<scratch>/notes.md" },
    { "id": "edit current scratch", "tool": "edit", "path": "<scratch>/notes.md" },
    { "id": "view sibling scratch", "tool": "view", "path": "<state>/transforms/scratch/session-456/notes.md" },
    { "id": "view target artifact outside session", "tool": "view", "path": "<target>/missing-state.json" },
    { "id": "edit workspace in read-only", "tool": "edit", "path": "<workspace>/src/file.cs" },
    {
      "id": "apply_patch current scratch",
      "tool": "apply-patch",
      "patches": [
        { "action": "update", "path": "<scratch>/notes.md" }
      ]
    }
  ]
}
```
## expected
```text
view transform context: ALLOWED
edit transform context: DENIED — Access denied: this is a read-only session. The tool 'edit' is not permitted.
view current scratch: ALLOWED
edit current scratch: ALLOWED
view sibling scratch: DENIED — Access denied: the state file 'notes.md' is not available to this agent.
view target artifact outside session: DENIED — Access denied: the state file 'missing-state.json' is not available to this agent.
edit workspace in read-only: DENIED — Access denied: this is a read-only session. The tool 'edit' is not permitted.
apply_patch current scratch: ALLOWED
```
# Pre hook path boundary
## scenario
```json
{
  "policy": {
    "workspaceBoundary": "<workspace>"
  },
  "steps": [
    { "id": "view inside workspace", "tool": "view", "path": "<workspace>/src/foo.cs" },
    { "id": "view outside workspace", "tool": "view", "path": "/other/secret.cs" },
    { "id": "edit inside workspace", "tool": "edit", "path": "<workspace>/src/bar.cs" },
    { "id": "edit outside workspace", "tool": "edit", "path": "/other/bar.cs" },
    {
      "id": "apply_patch mixed targets",
      "tool": "apply-patch",
      "patches": [
        { "action": "update", "path": "<workspace>/src/allowed.cs" },
        { "action": "update", "path": "/other/secret.cs" },
        { "action": "add", "path": "/other/new.cs" }
      ]
    },
    { "id": "non-path tool", "tool": "other" }
  ]
}
```
## expected
```text
view inside workspace: ALLOWED
view outside workspace: ALLOWED
edit inside workspace: ALLOWED
edit outside workspace: DENIED — Access denied: the path '/other/bar.cs' is outside the allowed working directory '/workspace/project'. You can only access files in the working directory or any subdirectories.
apply_patch mixed targets: DENIED — Access denied: apply_patch cannot touch these files. They are outside the allowed working directory '/workspace/project'. You can only access files in the working directory or any subdirectories.
- '/other/secret.cs'
- '/other/new.cs'
non-path tool: ALLOWED
```
# Pre hook protected application roots
## scenario
```json
{
  "policy": {
    "workspaceBoundary": "/custom/compose/workspace",
    "stateDirectory": "/custom/compose/transforms/transform-1",
    "contextDirectory": "/custom/compose/transforms/transform-1/context",
    "scratchDirectory": "/custom/compose/transforms/transform-1/scratch/session-1",
    "protectedDirectories": [
      "/home/user/.compose",
      "/home/user/.copilot",
      "/custom/compose",
      "/custom/copilot"
    ],
    "allowReadsOutsideBoundary": true
  },
  "steps": [
    { "id": "view external project", "tool": "view", "path": "/home/user/project/readme.md" },
    { "id": "view workspace inside protected root", "tool": "view", "path": "/custom/compose/workspace/readme.md" },
    { "id": "view default Compose root", "tool": "view", "path": "/home/user/.compose/compose.db" },
    { "id": "view default Copilot root", "tool": "view", "path": "/home/user/.copilot/session-state/events.jsonl" },
    { "id": "view configured Compose root", "tool": "view", "path": "/custom/compose/compose.db" },
    { "id": "view configured Copilot root", "tool": "view", "path": "/custom/copilot/session-state/events.jsonl" },
    { "id": "view transform context exception", "tool": "view", "path": "/custom/compose/transforms/transform-1/context/plan.md" },
    { "id": "view current scratch exception", "tool": "view", "path": "/custom/compose/transforms/transform-1/scratch/session-1/notes.md" },
    { "id": "edit current scratch exception", "tool": "edit", "path": "/custom/compose/transforms/transform-1/scratch/session-1/notes.md" },
    { "id": "view sibling scratch denied", "tool": "view", "path": "/custom/compose/transforms/transform-1/scratch/session-2/notes.md" }
  ]
}
```
## expected
```text
view external project: ALLOWED
view workspace inside protected root: DENIED — Access denied: the path '/custom/compose/workspace/readme.md' is inside protected application state.
view default Compose root: DENIED — Access denied: the path '/home/user/.compose/compose.db' is inside protected application state.
view default Copilot root: DENIED — Access denied: the path '/home/user/.copilot/session-state/events.jsonl' is inside protected application state.
view configured Compose root: DENIED — Access denied: the path '/custom/compose/compose.db' is inside protected application state.
view configured Copilot root: DENIED — Access denied: the path '/custom/copilot/session-state/events.jsonl' is inside protected application state.
view transform context exception: ALLOWED
view current scratch exception: ALLOWED
edit current scratch exception: ALLOWED
view sibling scratch denied: DENIED — Access denied: the path '/custom/compose/transforms/transform-1/scratch/session-2/notes.md' is inside protected application state.
```
# Pre hook read only
## scenario
```json
{
  "policy": {
    "workspaceBoundary": "<workspace>",
    "readOnly": true
  },
  "steps": [
    { "id": "view in read-only", "tool": "view", "path": "<workspace>/file.cs" },
    { "id": "edit in read-only", "tool": "edit", "path": "<workspace>/file.cs" },
    {
      "id": "apply_patch add in read-only",
      "tool": "apply-patch",
      "patches": [
        { "action": "add", "path": "<workspace>/new.cs" }
      ]
    },
    {
      "id": "apply_patch delete in read-only",
      "tool": "apply-patch",
      "patches": [
        { "action": "delete", "path": "<workspace>/old.cs" }
      ]
    }
  ]
}
```
## expected
```text
view in read-only: ALLOWED
edit in read-only: DENIED — Access denied: this is a read-only session. The tool 'edit' is not permitted.
apply_patch add in read-only: DENIED — Access denied: apply_patch cannot touch these files. This is a read-only session. The tool 'apply_patch' is not permitted.
- '/workspace/project/new.cs'
apply_patch delete in read-only: DENIED — Access denied: apply_patch cannot touch these files. This is a read-only session. The tool 'apply_patch' is not permitted.
- '/workspace/project/old.cs'
```
# Pre hook root workspace read access
## scenario
```json
{
  "policy": {
    "workspaceBoundary": "<workspace>",
    "rootWorkspaceBoundary": "<root-workspace>"
  },
  "steps": [
    { "id": "view inside project", "tool": "view", "path": "<workspace>/src/foo.cs" },
    { "id": "view sibling project", "tool": "view", "path": "<root-workspace>/other-project/src/bar.cs" },
    { "id": "edit sibling project", "tool": "edit", "path": "<root-workspace>/other-project/src/bar.cs" },
    { "id": "view outside root workspace", "tool": "view", "path": "/other/secret.cs" },
    {
      "id": "view sibling without root boundary",
      "tool": "view",
      "path": "<root-workspace>/other-project/src/bar.cs",
      "policy": {
        "workspaceBoundary": "<workspace>"
      }
    }
  ]
}
```
## expected
```text
view inside project: ALLOWED
view sibling project: ALLOWED
edit sibling project: DENIED — Access denied: the path '/workspace/other-project/src/bar.cs' is outside the allowed working directory '/workspace/project'. You can only access files in the working directory or any subdirectories.
view outside root workspace: ALLOWED
view sibling without root boundary: ALLOWED
```
# Pre hook state and protected directory access
## scenario
```json
{
  "policy": {
    "workspaceBoundary": "<workspace>",
    "stateDirectory": "<state>",
    "contextDirectory": "<context>",
    "scratchDirectory": "<scratch>",
    "protectedDirectories": ["<protected>"]
  },
  "steps": [
    { "id": "view transform database", "tool": "view", "path": "<state>/transform.db" },
    { "id": "view target state", "tool": "view", "path": "<target>/missing-state.json" },
    { "id": "view transform context", "tool": "view", "path": "<context>/plan.md" },
    { "id": "edit transform context", "tool": "edit", "path": "<context>/plan.md" },
    { "id": "view current scratch", "tool": "view", "path": "<scratch>/notes.md" },
    { "id": "edit current scratch", "tool": "edit", "path": "<scratch>/notes.md" },
    { "id": "view protected root", "tool": "view", "path": "<protected>/config.json" },
    { "id": "view sibling scratch", "tool": "view", "path": "<state>/transforms/scratch/session-456/notes.md" }
  ]
}
```
## expected
```text
view transform database: DENIED — Access denied: the state file 'transform.db' is not available to this agent.
view target state: DENIED — Access denied: the state file 'missing-state.json' is not available to this agent.
view transform context: ALLOWED
edit transform context: DENIED — Access denied: you may not directly modify files under the state directory '/workspace/project/.state'.
view current scratch: ALLOWED
edit current scratch: ALLOWED
view protected root: DENIED — Access denied: the path '/home/user/.compose/config.json' is inside protected application state.
view sibling scratch: DENIED — Access denied: the state file 'notes.md' is not available to this agent.
```
# Pre hook two layer filters
## scenario
```json
{
  "policy": {
    "workspaceBoundary": "<workspace>",
    "rootWorkspaceBoundary": "<root-workspace>",
    "deniedPaths": [ "**/secrets/**", "project/tests/**" ],
    "rootFilters": {
      "excludedPatterns": [ "**/secrets/**" ]
    },
    "filters": {
      "excludedPatterns": [ "tests/**" ]
    }
  },
  "steps": [
    { "id": "view normal source", "tool": "view", "path": "<workspace>/src/foo.cs" },
    { "id": "view root-excluded", "tool": "view", "path": "<workspace>/secrets/key.pem" },
    { "id": "view workspace-excluded", "tool": "view", "path": "<workspace>/tests/test1.cs" }
  ]
}
```
## expected
```text
view normal source: ALLOWED
view root-excluded: DENIED — Access denied: the path '/workspace/project/secrets/key.pem' matches an access.deny pattern.
view workspace-excluded: DENIED — Access denied: the path '/workspace/project/tests/test1.cs' matches an access.deny pattern.
```
