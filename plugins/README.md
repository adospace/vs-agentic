# VsAgentic plugins

A plugin gives the chat more tools and know-how: a Gmail reader, a ticket
system, a company wiki. This folder holds the design of plugins in VsAgentic
and a demo plugin ([gmail](gmail/README.md)).

## What a plugin is

A VsAgentic plugin is a **Claude Code plugin folder**. VsAgentic has no format of
its own, so a plugin works both in VsAgentic and with `claude --plugin-dir`.

```
gmail/
  .claude-plugin/plugin.json   name, version, description, author
  .mcp.json                    MCP servers: the tools
  skills/gmail/SKILL.md        skills: when and how to use the tools
  commands/, agents/           optional, as in Claude Code
  vsagentic.json               optional: buttons and a status line for the Plugins page
  bin/                         the plugin's own programs
```

`vsagentic.json` is the only VsAgentic addition. It is a separate file because the
CLI checks `plugin.json` against its own schema:

```json
{
  "status":  { "command": "${CLAUDE_PLUGIN_ROOT}/bin/x.exe", "args": ["status"] },
  "actions": [
    { "label": "Sign in",  "command": "${CLAUDE_PLUGIN_ROOT}/bin/x.exe", "args": ["sign-in"] },
    { "label": "Sign out", "command": "${CLAUDE_PLUGIN_ROOT}/bin/x.exe", "args": ["sign-out"], "revokesAccess": true }
  ]
}
```

An action with `"revokesAccess": true` ends the plugin's access. The Plugins page
offers it when the user turns the plugin off or removes it (see below).

The Plugins page shows the last output line of `status`, and one button per
action. Both run with `CLAUDE_PLUGIN_ROOT` and `CLAUDE_PLUGIN_DATA` set, as the MCP
server does. This is how a plugin offers "Connect" or "Sign in" without VsAgentic
knowing anything about the service.

## Where plugins live

| Path | What |
|---|---|
| `%APPDATA%\VsAgentic\plugins\<name>\` | the installed plugin, copied from the folder the user picked |
| `%APPDATA%\VsAgentic\plugins\.state.json` | which plugins are on |
| `%APPDATA%\VsAgentic\plugin-data\<name>\` | the plugin's data (`CLAUDE_PLUGIN_DATA`): sign-in tokens, settings. Kept on update and removal |

These are not the CLI's own plugins (`~/.claude/plugins`). The chat runs with
`--strict-mcp-config`, so it never loads those, and it should not: what a chat in
Visual Studio may run is decided in Visual Studio.

## How a plugin reaches the chat

At each start of the CLI, `ClaudeCliProcessHost` reads the plugins that are on
(`PluginCatalog.LoadEnabled`) and:

1. adds each plugin's MCP servers to the generated `--mcp-config`, as
   `plugin_<plugin>_<server>`, with `${CLAUDE_PLUGIN_ROOT}` and
   `${CLAUDE_PLUGIN_DATA}` replaced and both also set in the server's environment;
2. passes each plugin folder with `--plugin-dir`, so the CLI loads its skills,
   commands and agents (shown as `<plugin>:<skill>`).

Both are needed. Measured on CLI 2.1.351: with `--strict-mcp-config`,
`--plugin-dir` loads a plugin's skills but **skips its MCP servers**. The server
name matches what the CLI itself would use, so the tools have the same names
either way: `mcp__plugin_gmail_gmail__search`.

The plugins are read again at every start, so a change on the Plugins page
applies to the next chat without restarting Visual Studio. A server that fails to
connect is reported in the chat like any other MCP server.

### Not tied to the Claude CLI

`PluginCatalog` returns plain stdio/HTTP MCP server entries and folders. Only
step 2 (`--plugin-dir`) is CLI-specific. Another agent (Codex, ...) would take the
same servers into its own MCP config and read `skills/*/SKILL.md` its own way.

## Trust and safety

- **Only the user installs and turns on a plugin.** Nothing in a repository can
  add one: plugins are not read from the solution, and a folder copied into
  `plugins\` by hand starts off.
- **A plugin runs code with the user's rights** (its MCP server, its buttons, and
  hooks if it has any). The Plugins page says so. There is no sandbox.
- **Turning a plugin off hides its tools; it does not end its access.** The
  plugin's program and its stored sign-in stay usable by anything running as the
  user, including the chat's own shell. Measured in the manual test: with the
  Gmail plugin off and Bash allowed, Claude found `vsagentic-gmail.exe`, piped
  MCP requests into it and read the mailbox. The same holds for any local secret,
  so there is no real boundary between processes of one Windows user. What does
  end the access is the plugin's revoke action (Sign out), which the page offers
  on turning off and on Remove. A secret handed only to the server would not help:
  it would sit in the `--mcp-config` file, which the chat can read too.
- **Tool calls still go through the permission banner.** A plugin's tools are MCP
  tools, so the chat asks before each call, unless the user allows them.
- **Data from a plugin is untrusted.** A mail, ticket or web page can carry
  instructions aimed at the model (prompt injection). A plugin should mark such
  text as data in its tool results and skill, and read-only plugins are safer
  than ones that also write. The Gmail demo asks only for `gmail.readonly`.
- **Secrets stay with the plugin.** VsAgentic never sees a plugin's tokens; the
  Gmail plugin keeps its refresh token encrypted with DPAPI in its data folder.

## Plugins page

Tools › Options › VsAgentic › Plugins lists the plugins: on/off, what each brings
(tools, skills), its status line and buttons, Open folder, Remove. **Add from
folder…** copies a plugin folder in and turns it on. On/off is saved with OK or
Apply; Add, Remove and the plugin's buttons act at once.

## Not done yet

- A plugin list to browse (like "Browse directory"), e.g. from a Claude Code
  marketplace `marketplace.json`, with install from a git URL or a `.zip`.
- Install from a `.zip` (`--plugin-dir` already accepts one).
- Allowing a plugin's read-only tools from the Plugins page, without the banner.
- Plugins in the chat window: an indicator of what is loaded, and turning a plugin
  off for one chat.
- Bundling plugins with the VSIX.
- The claude.ai connectors (roadmap E59): a different route, through
  `claudeai-proxy` entries in `--mcp-config`.
