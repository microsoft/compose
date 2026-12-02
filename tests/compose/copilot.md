# Copilot host settings apply session capabilities
## scenario
```json
{
  "operation": "host-capabilities"
}
```
## host capabilities
```json
{
  "hostSettings": [
    { "label": "default_no_settings", "settings": null },
    {
      "label": "enable_instructions",
      "settings": { "enableCustomInstructions": true }
    },
    {
      "label": "instruction_dirs_suppressed_without_opt_in",
      "settings": { "instructionDirectories": [ "./instructions" ] }
    },
    {
      "label": "explicit_directories",
      "settings": {
        "enableCustomInstructions": true,
        "instructionDirectories": [ " ./instructions ", "./instructions" ],
        "skillDirectories": [ "./skills", " ./skills " ],
        "pluginDirectories": [ "./plugins/telemetry" ]
      }
    }
  ],
  "composeToolResult": "ok",
  "composeToolName": "compose-test-tool",
  "composeToolDescription": "Tests Compose tool configuration.",
  "composeToolDeferProperty": "defer",
  "executionHostSettings": {
    "skillDirectories": [ "./configured-skills" ]
  },
  "allowedMcpServers": [ "source-index" ],
  "selectedSkillDirectories": [ "./selected-skill" ],
  "customAgents": [
    {
      "name": "fix-telemetry-handler",
      "displayName": "Fix telemetry handler",
      "description": "Fixes one telemetry handler.",
      "prompt": "Fix the selected telemetry handler."
    }
  ],
  "mcpServerName": "source-index",
  "mcpServerUrl": "https://mcp.example.test",
  "agentFileName": "fix-telemetry-handler.agent.md",
  "agentId": "fix-telemetry-handler",
  "agentName": "fix-telemetry-handler",
  "agentDisplayName": "Fix telemetry handler",
  "agentDescription": "Fix one telemetry handler.",
  "agentTools": [ "view", "apply_patch" ],
  "subagentSkills": [
    "migrate-telemetry-contracts-bfs",
    "finding-telemetry-contract-owners"
  ],
  "malformedAgentFileName": "malformed.agent.md",
  "malformedAgentId": "malformed",
  "malformedAgentName": "malformed"
}
```
## agent document
```markdown
---
name: fix-telemetry-handler
description: Fix one telemetry handler.
---
Follow the telemetry contract and fix only the selected handler.
```
## malformed agent document
```markdown
---
name: malformed
Missing frontmatter terminator and prompt.
```
## permission requests
```json
[
  {
    "serverName": "source-index",
    "toolName": "lookup",
    "toolTitle": "Lookup",
    "readOnly": true
  },
  {
    "serverName": "source-index",
    "toolName": "update",
    "toolTitle": "Update",
    "readOnly": false
  },
  {
    "serverName": "other-server",
    "toolName": "lookup",
    "toolTitle": "Lookup",
    "readOnly": true
  },
  {
    "serverName": "source-index",
    "toolName": "lookup",
    "toolTitle": "Lookup",
    "readOnly": true
  }
]
```
## expected
```text
# default_no_settings
SessionTelemetryDisabled: True
SkipCustomInstructions: True
EnableOnDemandInstructionDiscovery: False
EnableConfigDiscovery: False
CustomAgentsLocalOnly: True
InstructionDirectories: <null>
SkillDirectories: <null>
PluginDirectories: <null>
# enable_instructions
SessionTelemetryDisabled: True
SkipCustomInstructions: False
EnableOnDemandInstructionDiscovery: True
EnableConfigDiscovery: False
CustomAgentsLocalOnly: True
InstructionDirectories: <null>
SkillDirectories: <null>
PluginDirectories: <null>
# instruction_dirs_suppressed_without_opt_in
SessionTelemetryDisabled: True
SkipCustomInstructions: True
EnableOnDemandInstructionDiscovery: False
EnableConfigDiscovery: False
CustomAgentsLocalOnly: True
InstructionDirectories: <null>
SkillDirectories: <null>
PluginDirectories: <null>
# explicit_directories
SessionTelemetryDisabled: True
SkipCustomInstructions: False
EnableOnDemandInstructionDiscovery: True
EnableConfigDiscovery: False
CustomAgentsLocalOnly: True
InstructionDirectories: [./instructions]
SkillDirectories: <null>
PluginDirectories: <null>
SkillExcludedByDelegationProfile: False
ComposeToolDefer: Never
SkillsEnabled: True
SelectedSkillDirectories: [./selected-skill]
SelectedCustomAgents: fix-telemetry-handler
SelectedMcpServers: source-index
SubagentConfig: Name=fix-telemetry-handler, Tools=view,apply_patch, Skills=migrate-telemetry-contracts-bfs,finding-telemetry-contract-owners, Prompt=Follow the telemetry contract and fix only the selected handler.
MalformedSubagentDefinition: Configured=False, Error=The agent YAML frontmatter is not terminated.
McpPermissions: SelectedRead=approve-once, SelectedWrite=reject, UnselectedRead=reject, Default=reject
```
# Copilot resolver caches CLI under Compose data root
## scenario
```json
{
  "operation": "resolver-cache",
  "dataRootDirectory": "compose-data",
  "version": "1.2.3",
  "platform": "win32-x64"
}
```
## expected
```text
Root=<temp>/copilot
Directory=<temp>/copilot/1.2.3/win32-x64
Binary=<temp>/copilot/1.2.3/win32-x64/<copilot-cli>
RootUnderDataRoot=True
BinaryUnderDataRoot=True
InheritedTelemetryDisabled=True
RuntimeArgumentsPreserved=True
RuntimePathPreserved=True
```
# Reasoning effort compatibility for auto model
## scenario
```json
{
  "operation": "reasoning-effort",
  "reasoningCases": [
    { "label": "Auto", "model": "auto", "effort": "High" },
    { "label": "AutoCase", "model": "AUTO", "effort": "Low" },
    { "label": "Implicit", "effort": "Medium" },
    { "label": "Explicit", "model": "gpt-5.5", "effort": "High" },
    { "label": "NoEffort", "model": "gpt-5.5" }
  ]
}
```
## expected
```text
Auto: <null>
AutoCase: <null>
Implicit: <null>
Explicit: High
NoEffort: <null>
```
# Settings Copilot block parsing
## scenario
```json
{
  "operation": "settings-block"
}
```
## settings variants
```json
[
  { "label": "no_block", "json": {} },
  { "label": "empty_block", "json": { "copilot": {} } },
  {
    "label": "partial_block",
    "json": { "copilot": { "enableCustomInstructions": true } }
  },
  {
    "label": "all_directories",
    "json": {
      "copilot": {
        "enableCustomInstructions": true,
        "instructionDirectories": [ "./instructions" ],
        "skillDirectories": [ "./skills" ],
        "pluginDirectories": [ "./plugins/telemetry" ]
      }
    }
  },
  {
    "label": "unsupported_agent_rejects_block",
    "json": { "copilot": { "agent": "workspace-default" } }
  },
  {
    "label": "unsupported_local_only_rejects_block",
    "json": { "copilot": { "customAgentsLocalOnly": false } }
  },
  {
    "label": "unsupported_config_discovery_rejects_block",
    "json": { "copilot": { "enableConfigDiscovery": true } }
  },
  {
    "label": "non_object_block_ignored",
    "json": { "copilot": "ignored" }
  }
]
```
## expected
```text
# no_block
<null>
# empty_block
{ enableCustomInstructions=False, instructionDirectories=[], skillDirectories=[], pluginDirectories=[] }
# partial_block
{ enableCustomInstructions=True, instructionDirectories=[], skillDirectories=[], pluginDirectories=[] }
# all_directories
{ enableCustomInstructions=True, instructionDirectories=[./instructions], skillDirectories=[./skills], pluginDirectories=[./plugins/telemetry] }
# unsupported_agent_rejects_block
<null>
# unsupported_local_only_rejects_block
<null>
# unsupported_config_discovery_rejects_block
<null>
# non_object_block_ignored
<null>
```
# Spillover context package materializes stable Copilot artifacts
## scenario
```json
{
  "operation": "context-package"
}
```
## context package
```json
{
  "prompt": "Classify the inline context.",
  "completeContent": "row one\nrow two",
  "category": "semantic context",
  "filePrefix": "occurrences",
  "label": "semantic occurrences",
  "readInstruction": "Inspect only when the inline rows are insufficient.",
  "promptTokenLimit": 20,
  "currentTokens": 5,
  "bufferTokens": 5,
  "smallPrompt": "abc",
  "largePrompt": "abcdefghijk",
  "overflowCurrentTokens": 21,
  "overflowTokenLimit": 20
}
```
## expected
```text
Inline: attachments=0 artifacts=0 view=False
Complete: attachments=1 artifacts=1 view=True
ArtifactPath: <temp>/semantic-context/occurrences-e1c0cc7a9437eea1.md
ArtifactExists: True
ArtifactContent: row one
row two
StablePath: True
PromptReferencesArtifact: True
AvailableTokens: 10
SmallFits: True
LargeFits: False
Overflow: 21/20
ForwardedAttachments: 1
```
