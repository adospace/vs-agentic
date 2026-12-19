# Changelog

What is new in each version of VsAgentic. Each item links to its issue, or to its pull request when it has none. For versions before 3.5.0, see the [GitHub releases](https://github.com/adospace/vs-agentic/releases).

## v3.15.0 — 2026-12-19

### New

- **Attach an Outlook email to the chat by dragging it in.** Drag an email from classic or new Outlook into the message box, or copy it and press Ctrl+V, and it is attached as a text file with its headers and body; its attachments are attached as separate files. An .msg or .eml file from disk is converted the same way, and when new Outlook does not keep the email on this computer, a notice says how to save it. ([#371](https://github.com/adospace/vs-agentic/issues/371))
- **Ask a stronger model for advice in a chat (Advisor).** The model panel has an Advisor row where you choose Default, Off or one of the models Claude Code offers; the choice applies to this chat only and does not change your settings files. The status bar shows the advisor in use, and each time Claude asks it, a step appears in the chat. ([#355](https://github.com/adospace/vs-agentic/issues/355))
- **Install, update and sign in to Claude Code from the setup check.** The setup check (`/doctor` in the chat, or Tools → Options → VsAgentic → Check setup) now offers a button for each problem it can fix: Install Claude Code, Use this Claude Code, Update Claude Code, Sign in and Get WebView2. When a message cannot find Claude Code, the chat shows the setup check on its own. ([#240](https://github.com/adospace/vs-agentic/issues/240))
- **A question Claude waits on stays pinned above the message box.** When a turn ends with a question, a notice shows it until you reply, so later answers no longer push it out of view; Show in chat scrolls to it. When Claude offers answers, you can pick one in the notice and click Send. ([#340](https://github.com/adospace/vs-agentic/issues/340))
- **Suggest the next prompt in the message box.** After a turn, the empty message box shows Claude Code's guess for your next prompt in gray. Press Tab to take it, or Escape to hide it. ([#193](https://github.com/adospace/vs-agentic/issues/193))
- **See which files a turn changed, below the answer.** When a turn ends, a folded "Edited N files" card shows the total of added and removed lines. Click it to see each file with its line counts, a Diff button and a link that opens the file. ([#265](https://github.com/adospace/vs-agentic/issues/265), [#279](https://github.com/adospace/vs-agentic/issues/279))
- **Color the code in chat code blocks.** Code blocks that name a language show keywords, strings, numbers and comments in colors that follow the light or dark theme. ([#215](https://github.com/adospace/vs-agentic/issues/215))
- **See what a subagent is doing and which model it uses.** The step of a running subagent shows a short summary of its current work, also in the background tasks strip. Its header shows the agent type, the model, and at the end the tokens used and the time it took. ([#205](https://github.com/adospace/vs-agentic/issues/205), [#245](https://github.com/adospace/vs-agentic/issues/245))
- **The message box stands out from the chat and grows to 10 lines.** The message box is now a card, and the chat fades out above it. It grows with your text up to 10 lines and keeps the height you drag it to; a double-click on the grip lets it fit the text again. The gray hint in an empty box no longer runs under the microphone icon. ([#357](https://github.com/adospace/vs-agentic/issues/357), [#361](https://github.com/adospace/vs-agentic/issues/361), [#359](https://github.com/adospace/vs-agentic/issues/359))
- **Show when Claude Code ignores a settings file with errors.** Claude Code ignores a whole settings file that has an error, including its permission rules and hooks. The chat now shows which file, which setting and why, and the setup check reports such files as errors instead of "reads without errors". ([#209](https://github.com/adospace/vs-agentic/issues/209), [#305](https://github.com/adospace/vs-agentic/issues/305))
- **The status line under the chat stands out from the conversation.** The line that shows "Thinking...", the running step or "Done" is now a separate strip with an orange bar and text. High contrast themes keep their own colors. ([#328](https://github.com/adospace/vs-agentic/issues/328))
- **Copy inline code from a reply with one click.** Point at inline code, such as a path or a command, and click the small copy button to copy exactly that text. Right-clicking inline code also offers Copy. ([#301](https://github.com/adospace/vs-agentic/issues/301))
- **Each permission mode says what it does.** The permission mode menu shows a short description under each mode, and a tooltip says when to choose it. ([#295](https://github.com/adospace/vs-agentic/issues/295))
- **The session you send a message to moves to the top of the session list.** It goes to the top of the list if it is pinned, otherwise just below the pinned sessions. ([#373](https://github.com/adospace/vs-agentic/issues/373))

### Fixes

- **The chat says when auto mode could not check an action.** When auto mode's safety check is not available, the step says the action did not run and was not judged unsafe, and one notice at the end of the turn says what to do. The chat no longer repeats Claude's reply as a red Error step. ([#369](https://github.com/adospace/vs-agentic/issues/369))
- **Auto-hide tool windows stay visible when they slide out over the chat.** Windows such as VsAgentic Sessions or Solution Explorer no longer appear behind the chat, also while a turn is running. ([#376](https://github.com/adospace/vs-agentic/issues/376))
- **Rules allowed for the session survive a restart of Claude Code.** A command you allowed with Allow for this session no longer asks again, or is skipped with Run unattended on, after Claude Code restarts, for example when you switch Run unattended or change the model. Clear forgets the rules. ([#309](https://github.com/adospace/vs-agentic/issues/309))
- **Run unattended no longer stops Claude Code older than 2.1.259 from starting.** With an older Claude Code, the chat starts it without the option, approval prompts work as usual, and the chat says that Run unattended needs 2.1.259 or later. ([#353](https://github.com/adospace/vs-agentic/issues/353))
- **The note that approval prompts are back goes only with the process it describes.** It no longer goes out after Run unattended is turned on again. ([#343](https://github.com/adospace/vs-agentic/issues/343))
- **Permission requests no longer depend on the Visual Studio tools server.** If that server does not connect, the chat says "Visual Studio tools not connected" and you can still answer permission requests; the setup check shows this as a warning, not an error. ([#331](https://github.com/adospace/vs-agentic/issues/331))
- **Attached branches and commits are read with commands that are safe in any shell.** A branch name with shell characters can no longer run code, and attached commits use the full hash. ([#307](https://github.com/adospace/vs-agentic/issues/307))
- **Notices and the setup check show outside text as written.** Email subjects, file names, error messages and setup check lines that contain Markdown or HTML characters no longer change the formatting. ([PR #382](https://github.com/adospace/vs-agentic/pull/382))
- **The session list's context menu is no longer see-through.** In Visual Studio 2026 themes, the right-click menu in the session list has a solid background. ([PR #387](https://github.com/adospace/vs-agentic/pull/387))
- **Review findings leave the Error List when `/clear` starts a new conversation.** `/clear`, `/reset` and `/new` now remove the chat's review findings. ([#315](https://github.com/adospace/vs-agentic/issues/315))
- **A screen reader can read the usage panel, and "Not reported" says why.** The panel opens with the focus on its first row, Tab moves between the rows, and Escape returns to the readings. A tooltip on "Not reported" explains that Claude Code reports no reading when the window is not active or has just reset. ([#317](https://github.com/adospace/vs-agentic/issues/317))
- **The AGENTS.md notice gives no wrong advice when CLAUDE.md is a link to AGENTS.md, and Clear removes it.** ([#347](https://github.com/adospace/vs-agentic/issues/347))
- **The README shows what VsAgentic can do today and explains how to set up dictation.** ([#363](https://github.com/adospace/vs-agentic/issues/363), [#348](https://github.com/adospace/vs-agentic/issues/348))

## v3.14.0 — 2026-12-03

### New

- **Ask the chat to fix an error or warning.** "Fix in VsAgentic Chat" writes a request with the file and line into the message box, and sends nothing until you press Send. It is in the Error List context menu, the editor context menu, the light bulb (Ctrl+.), and as an icon beside each line that has an error or a warning. ([#287](https://github.com/adospace/vs-agentic/issues/287))
- **Dictate prompts with the microphone.** Click the microphone button in the message box or press Ctrl+Shift+M, speak, and click again; the text goes in at the caret. Choose the provider (OpenAI, Azure Speech, an OpenAI-compatible server, or Windows speech recognition) in Tools → Options → VsAgentic → Dictation; the feature is off until you do. ([#277](https://github.com/adospace/vs-agentic/issues/277))
- **Ask Claude a quick side question with /btw while it works.** Type `/btw <question>`, use the button beside Send, or press Ctrl+Shift+Enter. Claude answers from the session's context in a panel over the bottom of the chat, the running turn goes on, and the question is not added to the conversation. ([#281](https://github.com/adospace/vs-agentic/issues/281))
- **Load AGENTS.md for Claude when CLAUDE.md leaves it out.** When the solution folder has `AGENTS.md` and Claude did not load it, a notice appears above the message box. **Import AGENTS.md** adds `@AGENTS.md` to `CLAUDE.md`, and Claude reads the file from the next message on. ([#259](https://github.com/adospace/vs-agentic/issues/259))
- **A finished background task takes one line in the chat.** The outcome line of a background command or agent stays on one line: a long command ends in an ellipsis, and the outcome and "Open output" stay in view. When Claude answers the finished task, that line is the header of the answer instead of a second line. ([#323](https://github.com/adospace/vs-agentic/issues/323), [#325](https://github.com/adospace/vs-agentic/issues/325))
- **The elapsed time stands apart from the current step.** The line under the chat and the session list show the time after the step without a dot, in upright text with fixed-width digits. In a narrow window the step is shortened and the time stays in view. ([#327](https://github.com/adospace/vs-agentic/issues/327))

### Fixes

- **The tab title and the status bar no longer say the chat is done while background tasks still run.** The Completed marker and the status bar flash now come when the turn that reports the last background task ends. ([#321](https://github.com/adospace/vs-agentic/issues/321))
- **Zoom set in Options applies to open chats when you click OK.** Tools → Options → VsAgentic → General → Zoom (%) no longer needs a restart of Visual Studio. The value snaps to the nearest zoom step. ([#319](https://github.com/adospace/vs-agentic/issues/319))
- **AltGr+V types the character instead of pasting.** On keyboard layouts with AltGr, such as Slovenian, AltGr+V in the message box types `@` again. Ctrl+V still pastes. ([#303](https://github.com/adospace/vs-agentic/issues/303))
- **Type your answer right after clicking Other… on the permission banner.** The cursor goes into the text box, and Back returns the focus to the Other… button. ([#336](https://github.com/adospace/vs-agentic/issues/336))
- **The bar under the message box keeps the theme color while it flashes.** After a theme change during the flash, the text in the bar stays readable. ([#332](https://github.com/adospace/vs-agentic/issues/332))
- **A stopped background command no longer labels the next Monitor update.** After you stop a background command, later updates from a running Monitor show the Monitor as their source. ([#298](https://github.com/adospace/vs-agentic/issues/298))
- **The log keeps recording open chats after you close a chat.** All chats write to one log file per day, and closing one chat no longer stops the log for the others. ([#311](https://github.com/adospace/vs-agentic/issues/311))

## v3.13.0 — 2026-11-27

### New

- **Review your changes and see the findings in the Error List.** The **Review changes** button beside the attach button asks Claude to review the uncommitted changes; text in the message box is added as the focus of the review. The findings appear in the Error List under the tool "VsAgentic review", and a double-click opens the file at the line. ([#267](https://github.com/adospace/vs-agentic/issues/267))
- **Attach a commit, branch or pull request from the @ menu.** The `@` menu lists the changes of the current branch, the latest commits and the open pull requests above the files. A pick becomes a chip above the message box, and Claude reads the changes when it needs them. ([#269](https://github.com/adospace/vs-agentic/issues/269))
- **Get a Windows notification when a session needs you.** When a session asks for permission, asks a question or finishes a turn while Visual Studio is not the active window, a Windows notification appears and the taskbar button flashes. A click on the notification brings Visual Studio to the front and opens the session. The switches are in Tools → Options → VsAgentic → Notifications. ([#263](https://github.com/adospace/vs-agentic/issues/263))
- **Run Claude unattended.** Turn on **Run unattended** in the permission mode picker, and a tool call that would show the permission banner is skipped instead. Claude is told the call was not run and goes on with the rest of the task. The switch applies to the current chat. ([#261](https://github.com/adospace/vs-agentic/issues/261))
- **Always allow and Allow similar on the permission banner.** The arrow next to **Allow for this session** offers **Always allow**, which keeps the rule in your Claude Code user settings, and **Allow similar**, which allows the whole folder of the file. Always allow is not offered for a command that may contain a password or token. ([PR #45](https://github.com/adospace/vs-agentic/pull/45))
- **Check whether VsAgentic is set up.** Type `/doctor` in a chat, or click **Check setup** in Tools → Options → VsAgentic → Claude CLI. The check covers the Claude Code CLI and its version, sign-in, the settings files, the permission server, WebView2 and the log folder, sends nothing to Claude, and can be copied for a bug report. ([#223](https://github.com/adospace/vs-agentic/issues/223))
- **See all usage details in one panel.** Click the usage readings under the message box to see each plan limit with its reset time, the context window, the session cost, the cache hit rate and the tokens by kind. ([#217](https://github.com/adospace/vs-agentic/issues/217))
- **Choose the commit and pull request attribution in Options.** In Tools → Options → VsAgentic → General → Commits and pull requests, keep the Claude Code setting, turn the attribution lines off, or enter your own texts. ([#283](https://github.com/adospace/vs-agentic/issues/283))
- **See which background task made Claude answer.** A turn started by a Monitor or a background task opens with a header that names the task, and consecutive updates from the same task fold into one block. The session no longer switches between working and done for each Monitor line. ([#231](https://github.com/adospace/vs-agentic/issues/231))
- **Clear the session search with one click.** The search box in the session list has a clear button, and Escape also clears it. While a search term filters the list, the box has an accent border and a line such as "9 of 104 sessions shown" with a **Clear filter** link. ([#227](https://github.com/adospace/vs-agentic/issues/227))

### Fixes

- **The 5h and 7d meters show the plan limits.** After Visual Studio starts, the meters show the last plan limits until their reset time instead of the local estimate. When Claude Code reports only one of the two limits, the other meter shows a dash instead of the estimate. ([#289](https://github.com/adospace/vs-agentic/issues/289), [#291](https://github.com/adospace/vs-agentic/issues/291))
- **A reopened session keeps its usage readings.** The session tokens, the context reading and window, and the cost are saved with the session. ([#273](https://github.com/adospace/vs-agentic/issues/273))
- **Usage counts include the whole answer of a subagent.** The Session count and the local 5h and 7d estimate no longer miss most of a subagent's output. ([#219](https://github.com/adospace/vs-agentic/issues/219))
- **A question from an MCP server no longer stops the chat.** VsAgentic cancels the question at once, the turn goes on, and a notice in the chat shows which server asked and what. ([#233](https://github.com/adospace/vs-agentic/issues/233))
- **Allow for this session no longer appears for writes into .git or .claude.** Claude Code asks again for such calls whatever rule it holds, so the button had no effect. **Allow** still works. ([#257](https://github.com/adospace/vs-agentic/issues/257))
- **Links outside message text use the theme's accent color.** For example, "Open output" in a notice is now readable in a dark theme. ([#293](https://github.com/adospace/vs-agentic/issues/293))

## v3.12.0 — 2026-11-17

### New

- **Allow a command for the rest of the session.** The permission banner has a new **Allow for this session** button. The banner lists the rules that the button adds, and Claude Code stops asking for matching calls until the session ends. ([#9](https://github.com/adospace/vs-agentic/issues/9))
- **See Claude's file changes in the Visual Studio diff viewer.** The permission banner for Edit, MultiEdit and Write has a "View diff" button. After the call, its step in the chat has a "Diff" button. ([#167](https://github.com/adospace/vs-agentic/issues/167))
- **Approve Claude's plan from a card.** The plan shows in the chat as a card. Choose **Yes, accept edits**, **Yes, ask before edits** or **Keep planning**. ([#207](https://github.com/adospace/vs-agentic/issues/207))
- **Start-up hooks show while they run.** A slow `SessionStart` or `Setup` hook shows a line with its name and last output, and a failed hook shows its error. Stop ends the turn at once. ([#203](https://github.com/adospace/vs-agentic/issues/203))

## v3.11.0 — 2026-11-15

### New

- **See a summary of Claude's thinking in the chat.** The Thinking step shows the summary and how long Claude thought. To turn it off, use Tools → Options → VsAgentic → Claude CLI → **Show thinking summaries**. ([#201](https://github.com/adospace/vs-agentic/issues/201))
- **See why auto mode blocked a step.** The failed step shows "Blocked by auto mode" with the reason. ([#235](https://github.com/adospace/vs-agentic/issues/235))
- **Your messages use the theme's accent color.** The frame of your messages takes the accent color of the theme instead of the link color. ([#185](https://github.com/adospace/vs-agentic/issues/185))
- **Error steps name the error in their header.** For example, the header shows `[Settings file ignored]` or `[MCP servers not connected]` instead of `[ClaudeCli]`. ([#237](https://github.com/adospace/vs-agentic/issues/237))

### Fixes

- **Archiving a chat from the session list menu no longer closes Visual Studio.** ([#213](https://github.com/adospace/vs-agentic/issues/213))
- **A chat can start Claude Code again after it once failed to start.** Before, every later message in that chat failed with "No process is associated with this object." ([#239](https://github.com/adospace/vs-agentic/issues/239))
- **A double-click no longer approves the next permission prompt.** A prompt that appears right after you answer one ignores clicks for a short moment. ([#225](https://github.com/adospace/vs-agentic/issues/225))
- **A finished background subagent shows one line.** The notice says that the agent finished, failed or stopped. Its report stays in the Agent step. ([#199](https://github.com/adospace/vs-agentic/issues/199))
- **The chat no longer flashes while you answer a question.** While the chat has focus, the status bar does not flash and the tab title shows a static `?`. ([#243](https://github.com/adospace/vs-agentic/issues/243))

## v3.10.0 — 2026-11-04

### New

- **Send a message while Claude works.** The Send button stays available during a turn, next to Stop. Claude reads the message at its next step. ([#131](https://github.com/adospace/vs-agentic/issues/131))
- **Find Claude Code's commands and skills in a menu.** Type "/" at the start of the message box, or click the new "/" button, to see every command and skill with its description. ([#153](https://github.com/adospace/vs-agentic/issues/153))
- **Claude can read the editor, the Error List and code references in Visual Studio.** Claude can ask which file and selection are open, read the errors and warnings in the Error List, and find references and implementations of a symbol, as Find All References does. These read-only steps show in the chat without a permission banner. ([#159](https://github.com/adospace/vs-agentic/issues/159), [#160](https://github.com/adospace/vs-agentic/issues/160), [#169](https://github.com/adospace/vs-agentic/issues/169))
- **Let Claude read the debugger.** Set Tools → Options → VsAgentic → Debugger → **Let Claude read the debugger** to the location only, or to the location and variable values. A "Debugger" button in the chat shows the level and changes it for that chat. The default is off. ([#173](https://github.com/adospace/vs-agentic/issues/173))

### Fixes

- **Permission requests no longer get stuck.** When parallel tasks ask at the same time, the banners show one after the other. A request that Claude withdraws leaves the chat. ([#175](https://github.com/adospace/vs-agentic/issues/175))
- **A line that starts with a number such as `#123` shows as text.** Before, it became a heading and lost the `#`. ([#211](https://github.com/adospace/vs-agentic/issues/211))

## v3.9.0 — 2026-11-02

### New

- **Choose the model, reasoning effort and Fast mode from one button.** The button under the message box shows the current state, for example `Opus 5.5 · Medium`, and opens a panel with all three settings. They stay available in a narrow chat window. ([#149](https://github.com/adospace/vs-agentic/issues/149))
- **Change the permission mode during a chat.** A picker in the status row under the message box switches between CLI setting, Manual, Accept edits, Plan, Auto and Bypass. Most changes apply at once, also while Claude works. ([#123](https://github.com/adospace/vs-agentic/issues/123))
- **The session list shows which sessions are working or waiting.** The second line of a session shows the current step and its time, "Waiting for you", or "Running in background". ([#139](https://github.com/adospace/vs-agentic/issues/139))
- **Animated dots show while Claude works.** The dots turn next to the status text under the chat and stop while a prompt waits for you. When a turn ends with a command or agent still running in the background, the status text says "Running in background" and the dots keep turning until the task ends. ([#179](https://github.com/adospace/vs-agentic/issues/179), [#195](https://github.com/adospace/vs-agentic/issues/195))
- **Long messages are shortened in the chat.** A long message shows about twelve lines and a "Show all (N lines)" link. Claude and the copy button still get the whole text. ([#177](https://github.com/adospace/vs-agentic/issues/177))
- **Repeated scheduled checks fold into one block.** Checks from `CronCreate` or `/loop` show as one block with the time of the last check and the number of checks. A check that edits files or fails stays visible on its own. ([#189](https://github.com/adospace/vs-agentic/issues/189))
- **Escape clears the message box.** Press Escape to remove the text, and Escape again to remove the attachments. Ctrl+Z restores the text. ([#191](https://github.com/adospace/vs-agentic/issues/191))
- **The chat reports MCP servers that do not connect, and can use your own servers.** A step in the chat names the server and the reason. To load your user-scope MCP servers from `~/.claude.json`, turn on **Use my user MCP servers** in Tools → Options → VsAgentic. ([#127](https://github.com/adospace/vs-agentic/issues/127))
- **Background commands can run longer.** Set Tools → Options → VsAgentic → Claude CLI → **Background command limit** to 8 hours, 1 day or 1 week, so a dev server or watcher that Claude starts is not stopped after 2 hours. ([#110](https://github.com/adospace/vs-agentic/issues/110))
- **The message box is easier to see.** It has a visible edge, and the edge takes the theme accent color while you type. ([#181](https://github.com/adospace/vs-agentic/issues/181))

### Fixes

- **Token usage counts the whole answer.** Before, the output count in the usage tooltip included only the first tokens of each answer. ([#157](https://github.com/adospace/vs-agentic/issues/157))
- **File paths that contain a space become links.** This works for a path in inline code or in double quotes. ([#67](https://github.com/adospace/vs-agentic/issues/67))
- **Chat text is drawn with ClearType, like the rest of Visual Studio.** Before, all chat text used grayscale smoothing. ([#187](https://github.com/adospace/vs-agentic/issues/187))
- **The bottom row of the message box has the theme color.** Before, it was gray in the Dark theme and in other Visual Studio 2026 themes. ([#183](https://github.com/adospace/vs-agentic/issues/183))
- **The sparkle on the chat tab clears when you return to Visual Studio.** It now goes away when the focus returns to the chat, without a click. ([#197](https://github.com/adospace/vs-agentic/issues/197))
- **The README explains the "Invalid API key" error.** The Troubleshooting entry names the Claude Code settings files that cause it and what to remove. ([#165](https://github.com/adospace/vs-agentic/issues/165))

## v3.8.0 — 2026-10-24

### New

- **Control background tasks from the chat.** A step whose work runs in the background shows "running in background" and then how it ended. Each task in the strip above the message box has a Stop button, and its tooltip shows the last lines of output. A long command or subagent can be moved to the background with "Run in background", and an ended command has an "Open output" link. ([#95](https://github.com/adospace/vs-agentic/issues/95), [#129](https://github.com/adospace/vs-agentic/issues/129))
- **The 5h and 7d meters show your plan limits.** The meters show the percentage that Claude Code reports for your account, and the tooltip shows when the limit resets. A meter turns amber at 75% and red at 90%. ([#108](https://github.com/adospace/vs-agentic/issues/108))
- **Search the session list by message content.** The search box finds sessions whose prompts or replies contain the text and shows the match under the session name. ([#141](https://github.com/adospace/vs-agentic/issues/141))

### Fixes

- **The chat shows turns that Claude Code starts on its own.** When a background command ends, Claude Code can answer without a new message. That answer now shows in the chat and is saved with the session. ([#89](https://github.com/adospace/vs-agentic/issues/89))
- **The context meter shows the new size right after a compaction.** Before, it kept the old size until the next reply. ([#151](https://github.com/adospace/vs-agentic/issues/151))

## v3.7.0 — 2026-10-23

### New

- **Attach the open file or the selected lines from the editor.** A button next to the attach button offers the active file or selection, for example `OrderService.cs · lines 123–162`. You can also right-click in the editor and choose "Add to VsAgentic Chat". To hide the button, turn off Tools → Options → VsAgentic → Editor context → "Suggest the active file and selection". ([#147](https://github.com/adospace/vs-agentic/issues/147))
- **Find text in the open chat with Ctrl+F.** The find bar counts the matches. F3 and Shift+F3 move between them, and a match in a folded row opens that row. ([#142](https://github.com/adospace/vs-agentic/issues/142))
- **Archive a session instead of deleting it.** Archive moves a session to the archive view, reached with a button in the session list toolbar. From there you can restore it or delete it permanently. Sessions idle longer than the "Keep days of activity" setting are archived, and archived sessions are deleted after the same time. ([#8](https://github.com/adospace/vs-agentic/issues/8))
- **The chat tab shows when a session needs you or has finished.** The tab title shows a waving hand while a permission or question waits for an answer, and a sparkle when a turn ends in a session you are not looking at. The status bar can flash as well. Turn each indicator on or off in Tools → Options → VsAgentic → Appearance. ([PR #97](https://github.com/adospace/vs-agentic/pull/97))
- **The model picker lists the models your Claude Code offers.** Each model has a description in its tooltip, and the effort picker offers only the levels the selected model supports. ([#133](https://github.com/adospace/vs-agentic/issues/133))
- **Turn on Fast mode for models that support it.** A Fast switch appears in the status bar next to the effort picker. It applies to the current chat only, and a new chat starts without it. ([#134](https://github.com/adospace/vs-agentic/issues/134))
- **The chat shows API retries, compaction and hook messages.** A retry line tells you that Claude Code waits for the API, and a divider shows when the conversation is compacted and how many tokens remain. ([#145](https://github.com/adospace/vs-agentic/issues/145))
- **A subagent's steps show under its Agent step.** ([#125](https://github.com/adospace/vs-agentic/issues/125))
- **Files that an MCP tool returns are listed in its step.** Click a local file in the list to open it in the editor. ([#137](https://github.com/adospace/vs-agentic/issues/137))

### Fixes

- **Stop ends the turn in Claude Code.** Before, Stop only ended the turn in the chat: commands kept running and your next message waited until the turn finished. ([#117](https://github.com/adospace/vs-agentic/issues/117))
- **A message you send while Claude Code works on its own gets its own reply.** Before, it could receive the text of the other turn, and the real reply was lost. ([#118](https://github.com/adospace/vs-agentic/issues/118))
- **The chat shows the error text from Claude Code instead of "Unknown CLI error".** The same error also no longer shows twice. ([#112](https://github.com/adospace/vs-agentic/issues/112))
- **An old session starts a new conversation when Claude Code no longer has the earlier one.** Before, every message in such a session failed. The chat explains that Claude does not see the earlier messages. ([#101](https://github.com/adospace/vs-agentic/issues/101))
- **Ending a session also ends the commands Claude Code started.** Claude Code gets time to close on its own first. ([#113](https://github.com/adospace/vs-agentic/issues/113))
- **The context meter shows the real context window of the model.** Before, it showed 200k for models with a 1M window. ([#105](https://github.com/adospace/vs-agentic/issues/105))
- **The Session tooltip in the status bar shows the session cost.** Before, it never showed a cost. ([#104](https://github.com/adospace/vs-agentic/issues/104))
- **Visual Studio 2026 themes color the chat windows fully.** The message box, the status row, the session list and the chat text now follow a theme made for the Visual Studio 2026 shell. ([#76](https://github.com/adospace/vs-agentic/issues/76), [#78](https://github.com/adospace/vs-agentic/issues/78))
- **Old sessions are cleaned up in the solution's session list.** Before, the "Keep days of activity" clean-up ran only before a solution was open. ([#103](https://github.com/adospace/vs-agentic/issues/103))

## v3.6.0 — 2026-10-11

### New

- **Attach images and files to a message.** Paste a screenshot, an image or any file or folder copied in File Explorer with Ctrl+V, drop files on the message box, or pick them with the paperclip button in the status bar. ([#7](https://github.com/adospace/vs-agentic/issues/7), [#27](https://github.com/adospace/vs-agentic/issues/27), [#72](https://github.com/adospace/vs-agentic/issues/72))
- **The steps of a turn fold into one row.** While Claude works, the row names the step in progress and counts the steps. When the turn ends, it lists the tools that were used. Click the row to see all steps. ([#40](https://github.com/adospace/vs-agentic/issues/40))
- **See when commands run in the background.** A strip above the message box names the background task, or shows how many run, with their descriptions in the tooltip. ([#93](https://github.com/adospace/vs-agentic/issues/93))
- **Model and effort changes apply to the running session.** Changing the model or effort in the status bar no longer restarts Claude Code. ([#99](https://github.com/adospace/vs-agentic/issues/99))
- **VsAgentic tells you when a newer Claude Code CLI is available.** A bar in Visual Studio offers to run `claude update`, to show what is new, or to skip the version. ([#80](https://github.com/adospace/vs-agentic/issues/80))
- **Answer a question card from the keyboard.** Alt+1 to Alt+9 pick an option, the arrow keys move between options, and Ctrl+Enter submits. The first option has the focus when the card opens. ([#60](https://github.com/adospace/vs-agentic/issues/60))
- **Copy a block quote with one click.** Every block quote in the chat has its own copy button. It copies the text without the `>` markers. ([#62](https://github.com/adospace/vs-agentic/issues/62))
- **VsAgentic asks before it deletes a session.** The dialog names the session, and Cancel is the default answer. ([#69](https://github.com/adospace/vs-agentic/issues/69))
- **A line separates pinned sessions from the others in the session list.** ([#82](https://github.com/adospace/vs-agentic/issues/82))

### Fixes

- **The last answer of a turn no longer shows or saves empty.** ([#91](https://github.com/adospace/vs-agentic/issues/91))
- **Stop removes an open permission banner or question card.** The chat notes that the request was cancelled, and the session no longer shows as waiting for you after Stop. ([#53](https://github.com/adospace/vs-agentic/issues/53), [#58](https://github.com/adospace/vs-agentic/issues/58))
- **The login banner appears when your Claude sign-in expires.** Before, the chat showed an empty reply. ([#85](https://github.com/adospace/vs-agentic/issues/85))
- **A failed tool call is marked as an error in the chat.** Before, every step showed as successful. ([#46](https://github.com/adospace/vs-agentic/issues/46))
- **The message copy button copies the markdown.** Tables, code fences and other formatting now survive when you paste the message into an editor. ([#50](https://github.com/adospace/vs-agentic/issues/50))
- **The chat takes its accent color from Visual Studio 2026 themes.** Before, a theme made for the Visual Studio 2026 shell did not change the accent color in the chat. ([#74](https://github.com/adospace/vs-agentic/issues/74))
- **Tooltips use the colors of the Visual Studio theme.** ([#55](https://github.com/adospace/vs-agentic/issues/55))
- **The session context menu uses the colors of the Visual Studio theme.** Before, it showed the stock Windows menu with a blue highlight. ([#54](https://github.com/adospace/vs-agentic/issues/54))
- **A Claude Code error no longer becomes the session title.** When the title cannot be generated, the session is named after the first line of your message. ([#87](https://github.com/adospace/vs-agentic/issues/87))
- **New chats no longer leave unused Claude Code sessions behind.** The call that generates the session title no longer saves its own session file. ([#43](https://github.com/adospace/vs-agentic/issues/43))
- **The model picker names a model you set in Options, even when it does not know it.** Before, an unknown model name in Tools → Options → VsAgentic → Model showed as Default. Right-clicking a file link inside a selection now offers both the file actions and Copy. ([PR #49](https://github.com/adospace/vs-agentic/pull/49))
- **VsAgentic removes the old WebView2 data folder left by earlier versions.** ([#42](https://github.com/adospace/vs-agentic/issues/42))

## v3.5.0 — 2026-09-17

### New

- **The status bar shows token usage, context, model and effort.** The row under the message box shows the 7d and 5h usage, the session tokens and how full the context is, with pickers for the model and the effort. In a narrow chat window the less important readings hide first; the context reading stays longest. ([#5](https://github.com/adospace/vs-agentic/issues/5), [#30](https://github.com/adospace/vs-agentic/issues/30))
- **Rename a session and pin it to the top of the list.** Rename a session from its `...` menu, its context menu or with F2, and press Enter to apply. A pinned session stays above the others, also after a restart. ([#38](https://github.com/adospace/vs-agentic/issues/38))
- **Zoom the chat window like a browser.** Use Ctrl+mouse wheel, Ctrl+Plus and Ctrl+Minus, and Ctrl+0 to go back to 100%. The level applies to all chat windows and is kept in Tools → Options → VsAgentic → Zoom (%). ([#29](https://github.com/adospace/vs-agentic/issues/29))
- **File links work from anywhere in the repository and have a right-click menu.** A relative path is looked up from the solution folder up to the repository root. Right-click a file link to open it, copy its full path or show it in File Explorer. A link to a missing file reports "File not found" in the Visual Studio status bar. ([#47](https://github.com/adospace/vs-agentic/issues/47))
- **Copy a code block with one click.** Every code block in the chat has a copy button in its top right corner, which stays in place when the code scrolls sideways. ([#23](https://github.com/adospace/vs-agentic/issues/23))
- **Your prompts stand out in the chat.** A prompt has an accent bar on the left and a tinted background in the theme colors, so it is easy to find in a long conversation. ([#20](https://github.com/adospace/vs-agentic/issues/20))

### Fixes

- **The chat window is no longer empty when another Visual Studio instance uses VsAgentic.** Each Visual Studio instance now has its own WebView2 data folder. ([#18](https://github.com/adospace/vs-agentic/issues/18))
- **The chat stays scrolled to the latest message.** The end of the conversation no longer hides under the message box when the box grows, a banner opens or an image loads. When you scroll up and new output arrives, a button takes you back to the latest message. ([#25](https://github.com/adospace/vs-agentic/issues/25))
