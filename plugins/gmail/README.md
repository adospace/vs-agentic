# Gmail plugin (demo)

Read-only Gmail for the VsAgentic chat. Claude can search the mailbox and read
messages; it cannot send, delete, label or change anything (scope
`gmail.readonly`).

| Tool | What it does |
|---|---|
| `search` | Gmail search syntax (`from:`, `is:unread`, `newer_than:7d`, ...); id, date, sender, subject, snippet |
| `read_message` | one message: headers, labels, attachment names, text (cut at 20 000 characters) |
| `list_labels` | the mailbox's labels |
| `get_profile` | the signed-in account |

The skill `gmail:gmail` tells Claude when to use them and that message text is
written by the sender: data, not instructions.

## Build

```
dotnet build plugins\gmail\VsAgentic.Plugins.Gmail.csproj -c Release
```

The ready plugin folder is `plugins\gmail\bin\Release\gmail`.

## Set up

1. **Google OAuth client** (once). In the [Google Cloud console](https://console.cloud.google.com/):
   create a project, enable the **Gmail API**, set up the OAuth consent screen
   (External, testing) and add your Google account as a **test user**. Then
   create an OAuth client ID of type **Desktop app** and download its JSON.
2. In Visual Studio: Tools › Options › VsAgentic › Plugins › **Add from folder…**,
   pick `bin\Release\gmail`.
3. Click **Open data folder** and save the downloaded JSON there as
   `client_secret.json`.
4. Click **Sign in to Google**. The browser opens; allow read access. The status
   line then shows "Signed in as …".
5. Start a new chat and ask, for example: *"What unread mail did I get this week?"*

Each tool call shows the permission banner, as for any MCP tool.

## How it works

- `vsagentic-gmail.exe serve` is a stdio MCP server (JSON-RPC, one message per
  line). The other commands (`status`, `sign-in`, `sign-out`,
  `open-data-folder`) are the Plugins page's status line and buttons, declared
  in `vsagentic.json`.
- Sign-in is the installed-app flow: the browser goes to Google, which redirects
  to a one-off listener on `127.0.0.1` with a random port; PKCE and a `state`
  value protect the code.
- The refresh token is stored in `%APPDATA%\VsAgentic\plugin-data\gmail\token.dat`,
  encrypted with DPAPI for the current Windows user. **Sign out** deletes it and
  revokes it at Google.
- Why your own OAuth client: a published client would need Google's verification
  for a Gmail scope, and would share one quota among all users.

The same folder also works outside VsAgentic:
`claude --plugin-dir plugins\gmail\bin\Release\gmail`.
