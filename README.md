# VsAgentic

**An agentic AI coding assistant for Visual Studio 2026** — chat with Claude to explore, understand, and modify your codebase, powered by the Claude Code CLI and your Claude subscription.

> ⭐ If VsAgentic saves you time, please consider giving it a star — it helps others discover the extension and motivates continued development!

![VsAgentic](https://github.com/user-attachments/assets/8d088aa2-cdf8-421b-9834-7f8851bdacdd)

<img alt="VsAgentic - AI coding assistant for Visual Studio 2026" src="https://github.com/user-attachments/assets/cde8d1a6-c1bd-40f1-99a3-ed11b9f5c839" />

## 🚀 Highlights

- **A real coding agent inside Visual Studio.** Claude Code reads, edits, builds and tests your solution, on the Claude subscription you already pay for.
- **Claude sees what Visual Studio sees.** It reads the Error List, looks up symbols as the compiler sees them, runs Find All References and Go To Implementation, and can see where the debugger stopped.
- **Fix an error in one click.** Choose **Fix in VsAgentic Chat** in the Error List, the editor or the light bulb.
- **Review before you commit.** Claude reviews your uncommitted changes and puts the findings in the Error List.
- **You stay in control.** Approve each tool call, allow it for the session or always, see every edit in the Visual Studio diff viewer, and approve Claude's plan before it starts.
- **Give Claude the right context.** Attach files, screenshots, the editor selection, a commit, a branch or a pull request.
- **Work on several things at once.** Run many chats side by side, keep typing while Claude works, ask a side question without interrupting it, and get a notification when a chat needs you.
- **Know what you spend.** The bar under the input shows the context window, your 5-hour and weekly plan limits, and the cost of the session.

---

## ✨ Features

### 🤖 Powered by Claude Code CLI
VsAgentic uses the [Claude Code CLI](https://code.claude.com/docs/en/overview) as its backend, leveraging your Claude subscription (Pro/Max) to understand your questions and act on your codebase — not just answer them. The CLI handles model selection, tool execution, and all agentic capabilities natively.

### ⚙️ Configurable Settings
Settings are available in the Visual Studio **Tools → Options → VsAgentic** dialog:

**Claude CLI**
- **Claude CLI Path** — path to the `claude` executable (defaults to `claude` on PATH)
- **Check for CLI updates** — show a banner when a newer Claude Code CLI is available. The banner offers to run `claude update`; nothing is installed without a click
- **Check setup** — click **…** to check the CLI and its version, the sign-in, the Visual Studio tools, the chat view and your Claude Code settings files. Typing `/doctor` in a chat runs the same check. For a problem it can fix, the check offers a button: **Install Claude Code**, **Update Claude Code**, **Sign in**, or **Use this Claude Code** when `claude.exe` is on disk but not on Visual Studio's PATH

**Model and permissions**
- **CLI Permission Mode** — the permission mode a new chat starts in. The dropdown under the chat input changes it for one chat. See [Permissions](#-permissions)
- **Model** / **Reasoning effort** — remembered from the model button under the chat input
- **Show thinking summaries** — show a **Thinking** step with a short summary of what Claude thought before it answered (on by default)

**Context and limits**
- **Background command limit** — most time Claude may give a shell command before the CLI stops it. The CLI allows 2 hours (`CliDefault`, the default); the other values raise this through `BASH_MAX_TIMEOUT_MS` for a background command (dev server, watcher) and for a foreground command alike

**Access and connections**
- **Use my user MCP servers** — also load the MCP servers you added with `claude mcp add --scope user`. Servers from a repository's `.mcp.json` are never loaded, so opening a repository never starts a server it defines. Servers that do not connect are listed in the chat

**Commits and pull requests**
- **Attribution** — the line Claude adds at the end of a commit message and a pull request description: your Claude Code setting (`CliSetting`, the default), no line (`Off`), or your own text (`Custom`)

**Usage meters**
- **Plan** — which subscription the 5h / 7d estimates are sized against (`Unlimited` hides the 5h / 7d readings)
- **5-hour / weekly token budget** — override the estimated limits behind those estimates

**Appearance and notifications**
- **Zoom (%)** — size of the chat text. Ctrl+mouse wheel, Ctrl+Plus and Ctrl+Minus in the chat change it too, and Ctrl+0 restores 100%
- Signals for a chat that works, waits for you, or has finished: a spinner, a waving hand or a sparkle on the tab title, a pulse in the bar under the input, a Windows notification when Visual Studio is not the active window, and a flashing taskbar button. Each one can be turned off. VsAgentic can also say aloud, with a voice installed in Windows, that Claude has finished or waits for you; this is off by default. The settings button above the session list switches the spoken and the Windows notifications too, and **Mute for 1 hour** there silences both in every open Visual Studio. The speaker for it can be another one than the Windows default

**Editor context, debugger and sessions**
- **Suggest the active file and selection** — offer the file open in the editor and its selected lines as a chip above the chat input. Nothing is sent until you click the chip
- **Let Claude read the debugger** — `Off` (default), `WhereItStopped` or `WhereItStoppedAndValues`. See [Visual Studio tools for Claude](#-visual-studio-tools-for-claude)
- **Keep days of activity** — a session with no activity for this many days is archived, and an archived session is deleted after the same time (default 30; 0 turns the cleanup off)

### 🧰 Built-in Agentic Tools
Claude Code comes with a full suite of agentic tools — file search, code search, file reading/editing, bash commands, web fetching, and sub-agent delegation. The CLI manages all tools natively; VsAgentic displays tool steps inline so you can follow every action.

- A subagent's steps appear under its **Agent** step. The step's header shows the agent type and model, a short summary of what the subagent is doing while it runs, and at the end the tokens and time it took
- Edit and Write steps have a **Diff** button that opens the change in the Visual Studio diff viewer
- When a turn ends, a folded card under the answer lists the files the turn changed, with the lines added and removed. Click it to open the list; each file has a **Diff** button
- A running step can be moved to the background with **Run in background**. A strip under the chat lists running background tasks, and each one has a button that stops it. A finished background command has an **Open output** link
- API retries, compaction and hook messages appear in the chat as notices

### 🧠 Visual Studio Tools for Claude
VsAgentic gives Claude tools that ask Visual Studio itself, so Claude sees what the IDE sees:

| Tool | What Claude gets |
|------|------------------|
| `get_editor_context` | The file open in the editor and the selected lines, including unsaved changes |
| `get_diagnostics` | The errors and warnings in the Error List |
| `get_symbol_context` | A C# or VB symbol as the compiler sees it: kind, type, parameters, declaration and documentation |
| `find_references` | Where a symbol is used, as **Find All References** finds it |
| `find_implementations` | The implementations of an interface or a virtual member, as **Go To Implementation** finds them |
| `get_debug_context` | Where the debugger stopped and why: the exception type and the call stack, but no values |
| `get_debug_values` | Arguments, locals and the exception message of one frame. Every call asks you first. Values that look like secrets are withheld |

The debugger tools are off until you turn them on under **Debugger** in **Tools → Options → VsAgentic → General**, or with the debugger button in a chat for that chat only.

### 💬 Persistent Chat Sessions
- Sessions are saved per-workspace under `%AppData%\VsAgentic\workspaces\`
- Conversation history is fully restored when you reopen VS
- Auto-generated session titles based on your first message
- Manage sessions from the **VsAgentic Sessions** panel:
  - **Rename** (or F2), **Pin to top**, **Archive**, and in the archive **Restore** or **Delete permanently**. Delete asks first
  - Search by session name and message content
  - See which sessions are working, waiting for you or running background tasks, and the current step
  - **Other solutions** shows the same for the sessions of your other open Visual Studio windows; click one to switch to its window and open it there
  - **VsAgentic Monitor** shows the sessions of all open solutions in a small window outside Visual Studio (see [Watch all solutions in one window](#watch-all-solutions-in-one-window))
  - A session moves to the top of the list (below the pinned ones) when you send it a message
- Old sessions are archived and then deleted after **Keep days of activity** (see above)

### 📊 Usage in the Status Bar
The status bar under the chat input shows where your tokens are going:

- **Context** — how full the model's context window is, so a compaction is never a surprise
- **5h / 7d** — how much of your plan's 5-hour and weekly limits is used, as Claude Code reports it for your account; the tooltip shows when each window resets and any model-specific weekly limit
- **Session** — what this conversation has cost so far, broken down by input, output and cache in the tooltip
- **Model** button — one panel for the model, the reasoning effort, **Fast mode** (for models that have it) and **Advisor**, a stronger model Claude can ask for advice during a turn. The Advisor choice applies to this chat only. Switch without leaving the chat; the conversation is resumed, not lost. Effort `Default` sends no level to the CLI. `/model`, `/effort` and `/fast` open the panel too, and `/model opus`, `/effort high` or `/fast on` set it directly

Click the readings to open **Usage details** with all of them in one panel.

In a narrow pane the readings drop out one by one; the context reading stays longest.

The 5h / 7d percentages come from Claude Code after the first reply in a session, and include everything your account spends: the terminal, other IDEs and claude.ai. They turn amber at 75% and red at 90%. All open sessions share the same reading.

Until then — and with a Claude Code that cannot report plan limits, or when they do not apply to your sign-in — the readings fall back to a local estimate: tokens VsAgentic itself spent in the trailing windows, counted across every session on the machine and kept between restarts. Anthropic does not publish the token budgets behind the limits, so the estimate is a gauge, not an authority. Adjust the budgets under **Tools → Options → VsAgentic** if you have measured your own.

### 🖼️ Rich Markdown Rendering
Responses are rendered with full Markdown support — syntax-highlighted code blocks, tables, lists, and inline formatting — via an embedded WebView2 control.

- Code blocks and block quotes have their own copy button, and pointing at inline code shows one too. Copying a message gives the Markdown it was built from, with tables and code fences intact
- File paths in the chat are links that open the file in the editor
- **Ctrl+F** finds text in the open chat
- The chat follows the colors of your Visual Studio theme

### ✍️ Working in the Chat
- **Send while Claude works.** The message waits as **Queued**, and Claude reads it at its next step. The × button takes it back into the message box
- **Ask a side question** with `/btw` or **Ctrl+Shift+Enter**. Claude answers in a separate panel without stopping its work, and the question does not join the conversation
- **Commands and skills.** Type `/` for a menu of the commands and skills Claude Code reports, including your own and those from plugins. The list fills after Claude's first answer
- **Thinking summaries.** A **Thinking** step shows a short summary of what Claude thought before it answered
- **Plan card.** In plan mode, Claude's plan appears as a card: **Yes, accept edits**, **Yes, ask before edits**, or **Keep planning** with your feedback
- **Questions.** Claude's questions appear as a card that you can answer with the mouse or the keyboard (**Alt+1…9** picks an option, **Ctrl+Enter** submits)
- **Pinned question.** When a turn ends with a question, it stays pinned above the message box until you reply, also while background tasks finish. **Show in chat** scrolls to it. When Claude offers answers, pick one or type your own and click **Send**
- **Suggested next prompt.** A few seconds after a turn ends, the empty message box shows a suggested next message in grey. **Tab** takes it, ready to edit or send
- **Message box.** The box grows with the text up to 10 lines. Drag the grip above it to make it taller; a double-click on the grip fits it to the text again
- **Long messages** you sent are shortened in the chat, with **Show more** to expand them
- **Login and updates.** When the CLI is not signed in, a banner offers **Sign in with Claude**. When a newer CLI exists, a banner offers to update it

### 📎 Context and Attachments
- **@ menu** — type `@` to insert a file or folder path, or to attach a commit, the changes of the current branch, or a pull request
- **Files and images** — paste with Ctrl+V (screenshots and files copied in Explorer), drop files on the message box, or use the attach button (**Ctrl+U**). Images go inline; other files are sent as a path
- **Editor** — click the chip with the active file and selection, or right-click in the editor and choose **Add to VsAgentic Chat**
- **AGENTS.md** — when the solution has an `AGENTS.md` that your `CLAUDE.md` does not load, a banner offers **Import AGENTS.md**. It adds `@AGENTS.md` to `CLAUDE.md`, or creates `CLAUDE.md` with that line

### 🔐 Permissions
When Claude wants to run a tool that needs approval, a banner asks you:

- **Allow** or **Deny**
- **Allow for this session**, and under **More ways to allow**: **Always allow**, **Allow similar for this session** and **Always allow similar**
- **Other…** — tell Claude what to do instead
- **View diff** — see a file change before you allow it

The permission mode dropdown under the chat input changes the mode for that chat: **CLI setting**, **Manual**, **Accept edits**, **Plan**, **Auto** and **Bypass**. The **Run unattended** switch at its bottom lets Claude keep going: calls that need your approval are skipped instead of waiting for you.

### 🩺 Fix and Review
- **Fix in VsAgentic Chat** — from the Error List context menu, the editor context menu, the light bulb, or the icon in the editor margin. It writes the request with the error locations into the chat you used last. You review it and send it
- **Review** — the review button next to the attach buttons asks Claude to review your uncommitted changes. The findings appear in the Error List, and a double-click opens the line. Text in the message box tells Claude what to focus on

### 🪟 Multi-Window Support
- Open multiple chat sessions simultaneously as floating or docked tool windows
- Each session maintains its own independent conversation history and AI context

### 🎙️ Dictation
- Click the microphone at the right edge of the prompt box, speak, and click it again. The text goes in at the caret.
- **Ctrl+Shift+M** starts and stops dictation anywhere in the chat window. You can change the shortcut in the options.
- A recording can be up to 55 seconds long. A recording shorter than a second is dropped.
- Dictation is off until you choose a speech provider. See [Set up dictation](#5-set-up-dictation-optional).

---

## 📋 Requirements

- **Visual Studio 2026** version **17.14 or later** (Community, Professional, or Enterprise)
- **Windows x64** (amd64)
- **The [Claude Code CLI](https://code.claude.com/docs/en/setup)** — see **Setup** below. The native installer needs nothing else. Only the npm package needs [Node.js](https://nodejs.org/) 18 or later
- **An active [Claude Pro or Max subscription](https://claude.ai/pricing)** — VsAgentic uses the Claude Code CLI which requires a paid Claude subscription. API keys are **not** supported.

---

## 🚀 Installation

### Option 1 — Visual Studio Marketplace *(recommended)*
1. Visit the [VsAgentic page](https://marketplace.visualstudio.com/items?itemName=adospace.VsAgentic) on the Visual Studio Marketplace
2. Click **Install** and follow the prompts
3. Or, open Visual Studio 2026, go to **Extensions → Manage Extensions**, search for **VsAgentic**, click **Download** and restart Visual Studio

### Option 2 — Manual VSIX install
1. Download the latest `.vsix` file from the [Releases](https://github.com/adospace/vs-agentic/releases) page
2. Double-click the `.vsix` file to launch the VSIX Installer
3. Follow the prompts and restart Visual Studio

---

## ⚙️ Setup

### 1. Install the Claude Code CLI

Open PowerShell and run the native installer:

```
irm https://claude.ai/install.ps1 | iex
```

The installer puts `claude.exe` in `%USERPROFILE%\.local\bin`. Visual Studio keeps the `PATH` it started with, so if it was open during the install, run **Check setup** and click **Use this Claude Code**, or restart Visual Studio. You can also skip this step: when Claude Code is missing, **Check setup** offers **Install Claude Code**, which runs the same installer.

If you use npm, `npm install -g @anthropic-ai/claude-code` also works and needs Node.js 18 or later. For other ways, see the official [Claude Code setup guide](https://code.claude.com/docs/en/setup).

### 2. Log in with your Claude subscription

Open a terminal (PowerShell or Command Prompt) and run:

```
claude auth login
```

This will open your browser to authenticate with your Claude account. You need an active **Pro** or **Max** subscription.

If you skip this step, or the login expires, the chat shows a **Sign in with Claude** button that runs the login in a console window.

> For detailed instructions, see the official [Claude Code authentication docs](https://code.claude.com/docs/en/authentication).

### 3. Verify the CLI works

```
claude -p "hello"
```

If you see a response from Claude, you're all set.

### 4. Configure VsAgentic (optional)

- If `claude` is not on your PATH, go to **Tools → Options → VsAgentic → General** and set **Claude CLI Path** to the full path: `C:\Users\<you>\.local\bin\claude.exe` for the native installer, or `C:\Users\<you>\AppData\Roaming\npm\claude.cmd` for npm. **Check setup** finds both and offers **Use this Claude Code**

### 5. Set up dictation (optional)

Dictation needs a speech provider. Claude does not turn speech into text, so the recording goes to the provider you choose. Go to **Tools → Options → VsAgentic → Dictation** and set **Provider**. Until you set one, the microphone button opens this page.

| Provider | What you need | Cost and privacy |
|----------|---------------|------------------|
| **OpenAI** | An API key from [platform.openai.com/api-keys](https://platform.openai.com/api-keys) | Paid to OpenAI by usage, separately from your Claude subscription. The recording goes to OpenAI |
| **AzureSpeech** | A **Foundry** (AI Services) or **Speech** resource in the [Azure portal](https://portal.azure.com). Copy a key from **Resource Management → Keys and Endpoint**, and the region from **Location** under **Resource Management → Properties** | Paid to Microsoft by usage. Azure also has a free tier with a monthly limit. The recording goes to Azure |
| **OpenAICompatible** | A server with the OpenAI transcription API, for example [Speaches](https://github.com/speaches-ai/speaches) (faster-whisper) or [LocalAI](https://localai.io) | A server on your computer is free, and the recording stays on the computer |
| **WindowsSpeech** | Nothing. It uses the speech recognizer installed in Windows | Free, and the recording stays on the computer. It knows only the languages added under **Settings → Time & language → Speech**. A fresh Windows has English only. It writes without capitals or punctuation |

Then fill in the fields your provider uses:

- **API key**: OpenAI, AzureSpeech, and a compatible server that requires a key. VsAgentic stores the key in Windows Credential Manager, not in the Visual Studio settings.
- **Azure region**: AzureSpeech only, for example `westeurope`.
- **Endpoint**: OpenAICompatible only. Give the base URL up to and including the version, for example `http://localhost:8000/v1`. VsAgentic adds `/audio/transcriptions`.
- **Model**: OpenAI and OpenAICompatible. Leave it empty for `gpt-4o-transcribe` on OpenAI and `whisper-1` on a compatible server. Many local servers do not know `whisper-1`. Enter the model name your server uses, for example `Systran/faster-whisper-small` on Speaches.
- **Language**: the language you speak, for example `en`, `de` or `sl`. Leave it empty to detect the language automatically. AzureSpeech does not detect the language and uses `en-US` when the field is empty.

To test the setup, click the microphone and say a sentence.

### Open VsAgentic

Go to **View → Other Windows → VsAgentic** to open a new chat session.

A **VsAgentic Sessions** panel will also appear (docked next to Solution Explorer by default) where you can manage all your conversations.

### Watch all solutions in one window

Go to **View → Other Windows → VsAgentic Monitor**, or choose it from the settings button above the session list. A small window opens that stays on top and follows you to every virtual desktop. It lists the open sessions of all Visual Studio windows, the most urgent first: those that wait for you, have just finished or work. Idle sessions come last, in gray, and **Draft** marks one with a message you have not sent. Click a session to switch to its Visual Studio window and open it there.

**Recent** under the list shows the last 50 changes since the window opened: when a session started, waited for you, finished, was viewed or was closed. Click an entry to open its session. Click **Recent** to hide or show the section.

The arrow button, or a double-click on the top row, folds the window to a strip with only the counts. Drag the top row to move the window. It remembers its place and size. It has no button on the taskbar.

The window takes the colors of the Visual Studio theme. When the open Visual Studio windows have different themes, it takes those of the one you used last. To pick other colors, right-click the window and choose **Use Windows theme**, **Light theme** or **Dark theme**.

There is one monitor window for all Visual Studio windows. It closes itself two minutes after the last of them closes.

### Troubleshooting

To check the setup, type `/doctor` in a chat, choose **Check setup...** from the settings button above the session list, or click **…** next to **Check setup** in **Tools → Options → VsAgentic**. The check looks at the CLI, the sign-in, the Visual Studio tools, the chat view and your Claude Code settings files, and offers a button for each problem it can fix. Nothing is sent to Claude.

| Error | Cause | Fix |
|-------|-------|-----|
| **"Not logged in · Please run /login"** | The CLI is not authenticated | Click **Sign in with Claude** in the chat, or run `claude auth login` from a terminal and complete the browser-based login flow |
| **"Invalid API key"** | A Claude Code settings file sets an API key: `ANTHROPIC_API_KEY` in its `env` block, or `apiKeyHelper`. VsAgentic clears the `ANTHROPIC_API_KEY` environment variable, but the CLI applies these settings after that | Remove `ANTHROPIC_API_KEY` from `env` and remove `apiKeyHelper` in `%USERPROFILE%\.claude\settings.json` and in `.claude\settings.json` / `.claude\settings.local.json` of the solution folder, then start a new chat — VsAgentic uses subscription auth, not API keys |
| **"Failed to start Claude CLI"** | The `claude` command was not found | Install the CLI (see **Setup** above), or set the full path in **Tools → Options → VsAgentic** |
| **Update banner keeps appearing after upgrading** | Visual Studio may keep stale extension directories from a previous version and continue loading old files | Close VS, go to `%LOCALAPPDATA%\Microsoft\VisualStudio\<instance>\Extensions\`, delete any old VsAgentic folders (check `extension.vsixmanifest` inside each to identify the version), and restart VS |
| **The microphone button opens the options** | No speech provider is chosen | Set **Provider** in **Tools → Options → VsAgentic → Dictation** (see [Set up dictation](#5-set-up-dictation-optional)) |
| **"The microphone recorded only silence"** or **"The microphone could not be opened"** | Windows blocks the microphone for desktop apps, the microphone is muted, or another program is using it | In **Settings → Privacy & security → Microphone**, turn on **Microphone access** and **Let desktop apps access your microphone**. VsAgentic offers to open this page |
| **"No microphone was found."** | Windows has no recording device | Connect a microphone and check that it appears under **Settings → System → Sound → Input** |
| **"The speech service answered 401"** or **"Azure Speech answered 401"** | The API key is wrong or missing | Enter the key again in **Tools → Options → VsAgentic → Dictation**. For Azure, check that **Azure region** matches the resource |
| **"Could not reach the speech service"** | The endpoint is wrong, or the local server is not running | Check **Endpoint**. It ends with the version, for example `/v1` |
| **"Windows has no speech recognizer for …"** | The language is not installed in Windows | Add it under **Settings → Time & language → Speech**, or choose another provider |
| **OpenAI writes Slovenian in Cyrillic** | The model guessed the script | Set **Language** to `sl`. VsAgentic then sends a Slovenian sample sentence with the recording. You can also write your own sample text in **Prompt** |

---

## 🎮 Usage

1. **Open a solution** — VsAgentic automatically scopes all file operations to your solution's root directory.
2. **Type a message** in the chat input and press **Ctrl+Enter** or click **Send**. **Enter** starts a new line.
3. **Watch Claude work** — tool calls are shown inline as expandable steps so you can follow every action.

### Keyboard shortcuts

| Keys | Where | Action |
|------|-------|--------|
| **Ctrl+Enter** | Message box | Send |
| **Ctrl+Shift+Enter** | Message box | Ask a side question (`/btw`) |
| **Escape** | Message box | Clear the text (Ctrl+Z brings it back); press again to remove the attachments |
| **Tab** | Empty message box | Take the suggested next prompt |
| **@** / **/** | Message box | Open the @ menu or the command menu |
| **Ctrl+U** | Chat | Attach files |
| **Ctrl+F**, **F3**, **Shift+F3** | Chat | Find text, next match, previous match |
| **Ctrl+mouse wheel**, **Ctrl+Plus**, **Ctrl+Minus**, **Ctrl+0** | Chat | Zoom in, zoom out, back to 100% |
| **Alt+1…9**, **Ctrl+Enter** | Question card | Pick an option, submit |
| **F2** | Sessions panel | Rename the selected session |

### Example prompts

```
Explain how the authentication flow works in this codebase.
```
```
Find all places where we catch exceptions without logging them.
```
```
Refactor the UserService to use dependency injection instead of static methods.
```
```
Add XML documentation comments to all public methods in IOrderRepository.cs
```
```
Run the unit tests and fix any failures you find.
```

---

## 🗂️ Project Structure

```
src/VsAgentic.slnx
├── VsAgentic.VSExtension/                  # VSIX entry point — commands, tool windows, options, package bootstrap
├── VsAgentic.UI/                           # Shared WPF controls, ViewModels, Markdown renderer (WebView2)
├── VsAgentic.Services/                     # Core service layer — CLI integration, session store, IDE tools
├── VsAgentic.Services.McpPermissionServer/ # MCP server that gives Claude the Visual Studio tools
├── VsAgentic.SessionMonitor/               # The monitor window outside Visual Studio
├── VsAgentic.Services.Tests/               # Unit tests
└── VsAgentic.Console/                      # Console host (for development & testing)
```

---

## 🔒 Privacy & Security

- Your code is sent to **Anthropic** via the Claude Code CLI to fulfill requests. Review [Anthropic's privacy policy](https://www.anthropic.com/privacy) before use on sensitive or proprietary codebases.
- **No Claude API keys are stored or required.** Authentication is handled entirely by the Claude Code CLI via your Claude subscription.
- **Dictation** sends each recording to the speech provider you choose, and to no one else. With OpenAI or Azure Speech the recording leaves your machine. With WindowsSpeech or a local server it stays on the computer. The provider key is stored in Windows Credential Manager under your account.
- Session history (messages) is stored **locally** in `%AppData%\VsAgentic\` and never leaves your machine.

---

## 🐛 Known Limitations

- Currently supports **Visual Studio 2026 (17.14+)** only — VS Code and Rider are not yet supported.
- The extension targets **x64 Windows** only.

---

## 💬 Feedback & Support

Your feedback makes VsAgentic better! Here's how to get involved:

- 🐛 **Found a bug?** [Open an issue](https://github.com/adospace/vs-agentic/issues/new)
- 💡 **Have a feature idea?** [Open an issue](https://github.com/adospace/vs-agentic/issues/new) and describe it
- ⭐ **Enjoying the extension?** A star on GitHub goes a long way — thank you!
- 🗳️ **Marketplace review** — Leaving a review on the Visual Studio Marketplace helps other developers discover VsAgentic.
- 🛠️ **Want to contribute?** See [CONTRIBUTING.md](https://github.com/adospace/vs-agentic/blob/main/CONTRIBUTING.md) for how to build, run, and test the extension locally, on a fork and before raising a PR back to the main repo

---

## 📄 License

This project is licensed under the [MIT License](LICENSE).

---

<p align="center">
  Built with ❤️ for Visual Studio developers &nbsp;|&nbsp; Powered by <a href="https://www.anthropic.com">Anthropic Claude</a>
</p>
