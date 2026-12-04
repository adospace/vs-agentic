# VsAgentic

**An agentic AI coding assistant for Visual Studio 2026** — chat with Claude to explore, understand, and modify your codebase, powered by the Claude Code CLI and your Claude subscription.

> ⭐ If VsAgentic saves you time, please consider giving it a star — it helps others discover the extension and motivates continued development!

![VsAgentic](https://github.com/user-attachments/assets/8d088aa2-cdf8-421b-9834-7f8851bdacdd)

<img alt="VsAgentic - AI coding assistant for Visual Studio 2026" src="https://github.com/user-attachments/assets/cde8d1a6-c1bd-40f1-99a3-ed11b9f5c839" />

---

## ✨ Features

### 🤖 Powered by Claude Code CLI
VsAgentic uses the [Claude Code CLI](https://docs.anthropic.com/en/docs/claude-code) as its backend, leveraging your Claude subscription (Pro/Max) to understand your questions and act on your codebase — not just answer them. The CLI handles model selection, tool execution, and all agentic capabilities natively.

### ⚙️ Configurable Settings
Settings are available in the Visual Studio **Tools → Options → VsAgentic** dialog:

- **Claude CLI Path** — path to the `claude` executable (defaults to `claude` on PATH)
- **CLI Permission Mode** — controls how the CLI handles tool permissions
- **Model** / **Reasoning effort** — remembered from the dropdowns under the chat input
- **Background command limit** — most time Claude may give a shell command before the CLI stops it. The CLI allows 2 hours (`CliDefault`, the default); the other values raise this through `BASH_MAX_TIMEOUT_MS` for a background command (dev server, watcher) and for a foreground command alike
- **Plan** — which subscription the 5h / 7d estimates are sized against (`Unlimited` hides the 5h / 7d readings)
- **5-hour / weekly token budget** — override the estimated limits behind those estimates

### 🧰 Built-in Agentic Tools
Claude Code comes with a full suite of agentic tools — file search, code search, file reading/editing, bash commands, web fetching, and sub-agent delegation. The CLI manages all tools natively; VsAgentic displays tool steps inline so you can follow every action.

### 💬 Persistent Chat Sessions
- Sessions are saved per-workspace under `%AppData%\VsAgentic\workspaces\`
- Conversation history is fully restored when you reopen VS
- Auto-generated session titles based on your first message
- Manage sessions from the **VsAgentic Sessions** panel (open, rename, delete)

### 📊 Usage in the Status Bar
The status bar under the chat input shows where your tokens are going:

- **Context** — how full the model's context window is, so a compaction is never a surprise
- **5h / 7d** — how much of your plan's 5-hour and weekly limits is used, as Claude Code reports it for your account; the tooltip shows when each window resets and any model-specific weekly limit
- **Session** — what this conversation has cost so far, broken down by input, output and cache in the tooltip
- **Model / effort** dropdowns — switch either without leaving the chat; the conversation is resumed, not lost. Effort `Default` sends no level to the CLI

In a narrow pane the readings drop out one by one; the context reading stays longest.

The 5h / 7d percentages come from Claude Code after the first reply in a session, and include everything your account spends: the terminal, other IDEs and claude.ai. They turn amber at 75% and red at 90%. All open sessions share the same reading.

Until then — and with a Claude Code that cannot report plan limits, or when they do not apply to your sign-in — the readings fall back to a local estimate: tokens VsAgentic itself spent in the trailing windows, counted across every session on the machine and kept between restarts. Anthropic does not publish the token budgets behind the limits, so the estimate is a gauge, not an authority. Adjust the budgets under **Tools → Options → VsAgentic** if you have measured your own.

### 🖼️ Rich Markdown Rendering
Responses are rendered with full Markdown support — syntax-highlighted code blocks, tables, lists, and inline formatting — via an embedded WebView2 control.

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
- **[Node.js](https://nodejs.org/)** (v18 or later) — required to install the Claude Code CLI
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

Follow the official [Claude Code installation guide](https://docs.anthropic.com/en/docs/claude-code/getting-started) or run:

```
npm install -g @anthropic-ai/claude-code
```

### 2. Log in with your Claude subscription

Open a terminal (PowerShell or Command Prompt) and run:

```
claude login
```

This will open your browser to authenticate with your Claude account. You need an active **Pro** or **Max** subscription.

> For detailed instructions, see the official [Claude Code authentication docs](https://docs.anthropic.com/en/docs/claude-code/getting-started#authentication).

### 3. Verify the CLI works

```
claude -p "hello"
```

If you see a response from Claude, you're all set.

### 4. Configure VsAgentic (optional)

- If `claude` is not on your PATH, go to **Tools → Options → VsAgentic → General** and set **Claude CLI Path** to the full path (e.g. `C:\Users\<you>\AppData\Roaming\npm\claude.cmd`)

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

### Troubleshooting

| Error | Cause | Fix |
|-------|-------|-----|
| **"Not logged in · Please run /login"** | The CLI is not authenticated | Run `claude login` from a terminal and complete the browser-based login flow |
| **"Invalid API key"** | A Claude Code settings file sets an API key: `ANTHROPIC_API_KEY` in its `env` block, or `apiKeyHelper`. VsAgentic clears the `ANTHROPIC_API_KEY` environment variable, but the CLI applies these settings after that | Remove `ANTHROPIC_API_KEY` from `env` and remove `apiKeyHelper` in `%USERPROFILE%\.claude\settings.json` and in `.claude\settings.json` / `.claude\settings.local.json` of the solution folder, then start a new chat — VsAgentic uses subscription auth, not API keys |
| **"Failed to start Claude CLI"** | The `claude` command was not found | Install the CLI with `npm install -g @anthropic-ai/claude-code`, or set the full path in **Tools → Options → VsAgentic** |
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
2. **Type a message** in the chat input and press **Enter** or click **Send**.
3. **Watch Claude work** — tool calls are shown inline as expandable steps so you can follow every action.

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
VsAgentic.sln
├── VsAgentic.VSExtension/   # VSIX entry point — commands, tool windows, package bootstrap
├── VsAgentic.UI/            # Shared WPF controls, ViewModels, Markdown renderer (WebView2)
├── VsAgentic.Services/      # Core service layer — CLI integration, session store
└── VsAgentic.Console/       # Console host (for development & testing)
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
