using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace VsAgentic.Services.ClaudeCli.Permissions;

/// <summary>
/// Turns a pending permission request into the rules the CLI needs in order to
/// stop asking for calls of the same shape.
///
/// Rules are written in the CLI's own syntax, where <c>Bash(git log:*)</c> means
/// "any command starting with git log", <c>Bash(git -C . status)</c> means "that
/// command and nothing else" and <c>Edit(//c/src/a.cs)</c> means "edits to that
/// one file". The CLI does the matching; this class only decides what to key on.
///
/// Everything here fails the same way. A rule is granted without being asked
/// again, so it must never cover a command the user was not shown. Wherever the
/// line cannot be read with certainty, no rules are produced at all: the banner
/// then drops the button and the next call of the same shape is asked again,
/// which costs a click and grants nothing.
/// </summary>
public static class PermissionRuleBuilder
{
    private static readonly IReadOnlyList<PermissionRule> None = Array.Empty<PermissionRule>();

    /// <summary>
    /// Rules covering calls of this shape. Empty when the request has nothing
    /// stable to key on, in which case only a one-off allow makes sense.
    /// </summary>
    public static IReadOnlyList<PermissionRule> Build(string toolName, JsonElement input)
    {
        if (string.IsNullOrWhiteSpace(toolName)) return None;

        if (IsShell(toolName))
            return BuildShellRules(toolName, input);

        if (IsFileEdit(toolName))
        {
            // The CLI matches every file-editing tool against Edit rules, so a
            // Write(...) rule would be stored and then never consulted.
            var raw = ReadString(input, "file_path") ?? ReadString(input, "notebook_path");
            if (NamesSensitivePath(raw)) return None;

            var path = FileRulePath(raw);
            return path is null
                ? None
                : new[] { new PermissionRule("Edit", path) };
        }

        if (toolName.Equals("Read", StringComparison.OrdinalIgnoreCase))
        {
            var path = FileRulePath(ReadString(input, "file_path"));
            return path is null
                ? None
                : new[] { new PermissionRule("Read", path) };
        }

        if (toolName.Equals("WebFetch", StringComparison.OrdinalIgnoreCase))
        {
            // Without a specifier this would allow fetching any URL.
            return Uri.TryCreate(ReadString(input, "url"), UriKind.Absolute, out var uri) && uri.Host.Length > 0
                ? new[] { new PermissionRule(toolName, "domain:" + uri.Host) }
                : None;
        }

        // A rule for a whole tool is only as narrow as the tool itself, so it is
        // kept to the ones whose arguments cannot widen it: an MCP tool reaches
        // exactly one server, and WebSearch reads a search engine. Grep and Glob
        // are not in that group — without a path they search the whole disk,
        // while Read above is held to one file.
        return IsMcpTool(toolName) || toolName.Equals("WebSearch", StringComparison.OrdinalIgnoreCase)
            ? new[] { new PermissionRule(toolName) }
            : None;
    }

    /// <summary>
    /// Broader rules for the family this request belongs to, for the "similar"
    /// choices: the file's folder for a file edit or a read, and nothing for
    /// any other tool.
    ///
    /// Shell commands get nothing beyond <see cref="Build"/>. That already
    /// gives the widest rule it can stand behind: a prefix only for commands
    /// that only read and for subcommands on a list where no flag runs a
    /// program. Anything wider names a program without its subcommand, and
    /// every program that is not on those lists has a subcommand or a flag
    /// that runs other code (<c>npm exec</c>, <c>dotnet run</c>, <c>git
    /// -c</c>, <c>go env -w</c>). WebFetch is already held to the domain, and
    /// a rule for every domain would be the bare tool.
    ///
    /// A folder rule covers every file under it, so it is refused where that
    /// reaches too far: a drive or file system root, the home folder or a
    /// folder above it, and any folder whose name starts with a dot. Those
    /// hold what runs code or grants access: <c>.git</c> hooks, the
    /// permission rules in <c>.claude</c>, keys in <c>.ssh</c>.
    /// </summary>
    public static IReadOnlyList<PermissionRule> BuildSimilar(string toolName, JsonElement input)
    {
        if (string.IsNullOrWhiteSpace(toolName)) return None;

        string? file;
        string tool;
        if (IsFileEdit(toolName))
        {
            file = ReadString(input, "file_path") ?? ReadString(input, "notebook_path");
            tool = "Edit";
        }
        else if (toolName.Equals("Read", StringComparison.OrdinalIgnoreCase))
        {
            file = ReadString(input, "file_path");
            tool = "Read";
        }
        else
        {
            return None;
        }

        var folder = FolderRulePath(FileRulePath(file));
        return folder is null
            ? None
            : new[] { new PermissionRule(tool, folder + "/**") };
    }

    /// <summary>
    /// Rules that let Claude read every file of this one's type, in any
    /// folder: <c>Read(//**/*.md)</c>. An image stands for all images, so
    /// one choice covers screenshots whatever format they come in. Empty for
    /// any other tool and for a type that is not in <see cref="ImageExtensions"/>
    /// or <see cref="LowRiskExtensions"/>.
    ///
    /// The rule form was measured on CLI 2.1.351 (Windows). <c>//**/*.md</c>
    /// matches a <c>.md</c> file in any folder and its subfolders, and no
    /// other extension. <c>*.md</c> and <c>**/*.md</c> match nothing outside
    /// the working folder. Matching ignores case, so <c>*.md</c> also takes
    /// <c>U1.MD</c>, and the rule is written in lower case.
    /// </summary>
    /// <param name="name">What the rules cover, for the menu: <c>images</c>
    /// or <c>.md files</c>. Null when there are no rules.</param>
    public static IReadOnlyList<PermissionRule> BuildFileType(string toolName, JsonElement input, out string? name)
    {
        name = null;
        if (string.IsNullOrWhiteSpace(toolName) ||
            !toolName.Equals("Read", StringComparison.OrdinalIgnoreCase))
            return None;

        // The same checks as for the one-file rule: an absolute path to one
        // file, with nothing in it the matcher would read as a pattern.
        var path = ReadString(input, "file_path");
        if (FileRulePath(path) is null) return None;

        var extension = FileExtension(path!);
        if (extension is null) return None;

        if (ImageExtensions.Contains(extension))
        {
            name = "images";
            return ImageExtensions.Select(e => new PermissionRule("Read", "//**/*." + e)).ToArray();
        }

        if (!LowRiskExtensions.Contains(extension)) return None;

        name = "." + extension + " files";
        return new[] { new PermissionRule("Read", "//**/*." + extension) };
    }

    /// <summary>
    /// The extension of the file name in lower case, without the dot. Null
    /// for a name with no extension or one that starts with a dot
    /// (<c>.env</c>, <c>.npmrc</c>): those are settings files, often with a
    /// secret in them, and a rule for them would cover every such file.
    /// Null as well for an extension with anything but letters and digits,
    /// which a rule could not name exactly.
    /// </summary>
    private static string? FileExtension(string path)
    {
        var p = path.Replace('\\', '/');
        var fileName = p.Substring(p.LastIndexOf('/') + 1);
        if (fileName.StartsWith(".", StringComparison.Ordinal)) return null;

        var dot = fileName.LastIndexOf('.');
        if (dot <= 0 || dot == fileName.Length - 1) return null;

        var extension = fileName.Substring(dot + 1);
        if (extension.Length > 16 || !extension.All(c => c < 128 && char.IsLetterOrDigit(c))) return null;

        return extension.ToLowerInvariant();
    }

    /// <summary>
    /// The image types one "images" choice covers, in the order the rules are
    /// written.
    /// </summary>
    private static readonly string[] ImageExtensions = { "png", "jpg", "jpeg", "gif", "webp", "bmp" };

    /// <summary>
    /// The other types the choice is offered for: documentation, styles and
    /// source code of compiled languages, which rarely hold a secret. A rule
    /// covers every such file on the disk, so a type is listed only when that
    /// is acceptable; an unknown type is not offered.
    ///
    /// Left out on purpose, because settings, credentials, tokens or data are
    /// often kept in them: <c>.json</c>, <c>.xml</c>, <c>.config</c>,
    /// <c>.yml</c>, <c>.yaml</c>, <c>.ini</c>, <c>.txt</c>, <c>.log</c>,
    /// <c>.sql</c>, <c>.csv</c>, <c>.pdf</c>, and scripts whose settings are
    /// code (<c>.py</c>, <c>.js</c>, <c>.ts</c>, <c>.php</c>, <c>.ps1</c>,
    /// <c>.sh</c>).
    /// </summary>
    private static readonly HashSet<string> LowRiskExtensions = new(StringComparer.Ordinal)
    {
        "md", "svg", "css", "scss", "less",
        "cs", "vb", "fs", "xaml", "c", "h", "cpp", "hpp",
    };

    /// <summary>
    /// The folder of a file rule path (<c>//c/src/a.cs</c> → <c>//c/src</c>),
    /// or null when a rule for everything under it would reach too far. See
    /// <see cref="BuildSimilar"/>.
    /// </summary>
    private static string? FolderRulePath(string? fileRule)
    {
        if (fileRule is null) return null;

        var slash = fileRule.LastIndexOf('/');
        if (slash <= 2) return null;
        var folder = fileRule.Substring(0, slash);

        var segments = folder.Substring(2).Split('/');
        if (segments.Any(s => s.Length == 0 || s.StartsWith(".", StringComparison.Ordinal))) return null;

        // //c is the root of drive C:, and //home the folder above every home.
        var isDrive = segments[0].Length == 1 && char.IsLetter(segments[0][0]);
        if (segments.Length < (isDrive ? 2 : 1)) return null;

        var home = HomeRulePath();
        if (home is not null &&
            (home.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
             home.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase)))
            return null;

        return folder;
    }

    private static string? HomeRulePath()
    {
        try
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return string.IsNullOrEmpty(home) ? null : RulePathForm(home.TrimEnd('\\', '/'));
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether a rule may hold a credential: a token, a password, an
    /// <c>Authorization</c> header or a long random string, as in
    /// <c>curl -H "Authorization: Bearer …"</c>. The exact command from
    /// <see cref="Build"/> keeps every argument, so such a rule would put the
    /// secret into <c>~/.claude/settings.json</c>, in plain text and for good.
    /// The CLI keeps such rules for the session only (2.1.323), and the banner
    /// then offers no "Always" choice. A false alarm costs only that choice.
    /// </summary>
    public static bool MayHoldSecret(IEnumerable<PermissionRule> rules) =>
        rules.Any(r => r.RuleContent is { } content && MayHoldSecret(content));

    private static bool MayHoldSecret(string text)
    {
        foreach (var word in SecretWords)
            if (text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0) return true;

        // user:password@host in a URL.
        var scheme = text.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
        {
            var rest = text.Substring(scheme + 3);
            var end = rest.IndexOfAny(new[] { '/', ' ', '"', '\'' });
            var authority = end >= 0 ? rest.Substring(0, end) : rest;
            if (authority.IndexOf('@') > authority.IndexOf(':') && authority.IndexOf(':') >= 0) return true;
        }

        // Well-known token shapes: GitHub, GitLab, Slack, OpenAI-style, AWS,
        // Google, a JWT. Checked at the start of a word only.
        var start = true;
        for (var i = 0; i < text.Length; i++)
        {
            if (start)
                foreach (var prefix in SecretPrefixes)
                    if (string.CompareOrdinal(text, i, prefix, 0, prefix.Length) == 0) return true;

            start = !char.IsLetterOrDigit(text[i]);
        }

        // A long run of letters and digits mixed, as a key or a token is. A
        // commit hash is hex of 40 characters at most and is let through.
        var run = 0;
        var letters = false;
        var digits = false;
        var hex = true;
        for (var i = 0; i <= text.Length; i++)
        {
            var c = i < text.Length ? text[i] : ' ';
            if (char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '+' || c == '=')
            {
                run++;
                letters |= char.IsLetter(c);
                digits |= char.IsDigit(c);
                hex &= Uri.IsHexDigit(c);
                continue;
            }

            if (run >= 32 && letters && digits && !(hex && run <= 40)) return true;
            run = 0;
            letters = digits = false;
            hex = true;
        }

        return false;
    }

    private static readonly string[] SecretWords =
    {
        "authorization", "bearer", "password", "passwd", "secret", "token",
        "api_key", "apikey", "api-key", "private_key", "private-key", "credential",
    };

    private static readonly string[] SecretPrefixes =
    {
        "ghp_", "gho_", "ghu_", "ghs_", "ghr_", "github_pat_", "glpat-",
        "xoxb-", "xoxp-", "xoxa-", "sk-", "AKIA", "ASIA", "AIza", "eyJ",
    };

    /// <summary>
    /// Whether <see cref="BuildSimilar"/> grants anything beyond <see cref="Build"/>.
    /// </summary>
    public static bool HasDistinctSimilar(string toolName, JsonElement input)
    {
        var specific = Build(toolName, input);
        var similar = BuildSimilar(toolName, input);
        if (specific.Count == 0 || similar.Count == 0) return false;

        return similar.Any(s => specific.All(p => p.Display != s.Display));
    }

    private static IReadOnlyList<PermissionRule> BuildShellRules(string toolName, JsonElement input)
    {
        var command = ReadString(input, "command");
        if (string.IsNullOrWhiteSpace(command)) return None;

        // The CLI asks again for a line that touches .git, .claude and the like,
        // whatever rule it holds for it, so the button would buy nothing.
        if (NamesSensitivePath(command)) return None;

        // Bash escapes with a backslash and substitutes with a backtick;
        // PowerShell escapes with the backtick and leaves the backslash alone,
        // which matters on Windows paths.
        var posix = toolName.Equals("Bash", StringComparison.OrdinalIgnoreCase);

        // A shell line is usually several commands joined by && or |, and the
        // CLI only stops asking once every one of them is covered. Granting the
        // first segment alone produces Bash(cd:*) for "cd x && rm -rf y", which
        // reads as if the prompt was about cd while the next prompt is
        // identical.
        var segments = SplitCommands(command!, posix);
        if (segments is null || segments.Count == 0) return None;

        var rules = new List<PermissionRule>();

        foreach (var (segment, piped) in segments)
        {
            var content = CommandRule(segment, piped);

            // One command that cannot be read is enough to drop the button.
            // Keeping the other rules would not help: the CLI would go on asking
            // for this line anyway, so the click would buy nothing while the
            // banner claimed it bought something.
            if (content is null) return None;

            var rule = new PermissionRule(toolName, content);
            if (!rules.Any(r => r.Display == rule.Display))
                rules.Add(rule);
        }

        return rules;
    }

    private static bool IsShell(string toolName) =>
        toolName.Equals("Bash", StringComparison.OrdinalIgnoreCase) ||
        toolName.Equals("PowerShell", StringComparison.OrdinalIgnoreCase);

    private static bool IsFileEdit(string toolName) =>
        toolName.Equals("Edit", StringComparison.OrdinalIgnoreCase) ||
        toolName.Equals("MultiEdit", StringComparison.OrdinalIgnoreCase) ||
        toolName.Equals("Write", StringComparison.OrdinalIgnoreCase) ||
        toolName.Equals("NotebookEdit", StringComparison.OrdinalIgnoreCase);

    private static bool IsMcpTool(string toolName) =>
        toolName.StartsWith("mcp__", StringComparison.Ordinal);

    /// <summary>
    /// The commands a shell line runs, or null when the line holds syntax this
    /// class cannot read the same way the shell does.
    ///
    /// Splitting is the whole risk in this class. Every character below either
    /// ends a command, or means that what follows is not what it looks like —
    /// and a rule built on a misread line names one command while allowing
    /// another. So anything that hides a command (a heredoc body, a
    /// substitution, a subshell), and anything that takes the meaning off a
    /// quote or a separator (an escape), gives up on the whole line instead.
    ///
    /// Each command comes with whether a pipe feeds it, because what a program
    /// reads on its input can be the program it runs.
    /// </summary>
    private static List<(string Text, bool Piped)>? SplitCommands(string command, bool posix)
    {
        if (!posix)
        {
            // PowerShell takes the curly quotes ‘ ’ ‚ ‛ “ ” „ for quotes, so
            // Write-Output “x ; Remove-Item foo” prints one string. Read as
            // plain characters, the ; inside it would split the line.
            foreach (var c in command)
                if (c is >= '‘' and <= '‛' or >= '“' and <= '„') return null;

            // After --% PowerShell passes the rest of the line as text, so
            // nothing after it is a command of its own.
            if (command.IndexOf("--%", StringComparison.Ordinal) >= 0) return null;
        }

        var escape = posix ? '\\' : '`';
        var commands = new List<(string Text, bool Piped)>();
        var current = new StringBuilder();
        var quote = '\0';
        var wordStart = true;
        var piped = false;

        bool Flush()
        {
            var s = current.ToString().Trim();
            current.Clear();
            if (s.Length == 0) return false;
            commands.Add((s, piped));
            return true;
        }

        for (var i = 0; i < command.Length; i++)
        {
            var c = command[i];
            var next = i + 1 < command.Length ? command[i + 1] : '\0';
            var previous = i > 0 ? command[i - 1] : '\0';

            if (quote != '\0')
            {
                // Inside double quotes the escape bites on these four, and every
                // one of them moves the end of the string: echo "a\" | sh "
                // prints one string, but read without the escape it looks like a
                // pipe into sh.
                if (c == escape && quote == '"' &&
                    (next == '"' || next == escape || next == '$' || next == '`' || next == '\n'))
                    return null;

                if (c == quote)
                {
                    // PowerShell doubles a quote to escape it, so 'a''b' is one
                    // string. Read as two strings, whatever sits between them
                    // would be taken for shell syntax.
                    if (!posix && next == quote) return null;
                    quote = '\0';
                }

                current.Append(c);
                continue;
            }

            if (c == '"' || c == '\'')
            {
                quote = c;
                current.Append(c);
                wordStart = false;
                continue;
            }

            if (c == escape)
            {
                // Outside quotes the escape takes the meaning off the next
                // character, which is exactly the meaning this loop reads: in
                // echo a\;b the semicolon is text, and a line ending in the
                // escape continues on the next one. An escaped ordinary
                // character (R:\3) changes nothing here and is kept.
                if (next == '\0' || next == '"' || next == '\'' || next == ';' || next == '|' ||
                    next == '&' || next == '\n' || next == '\r' || next == '$' || next == '`' ||
                    next == escape)
                    return null;

                current.Append(c);
                wordStart = false;
                continue;
            }

            // A substitution or a subshell puts a whole command where this loop
            // sees an argument, and brace expansion multiplies the line.
            if (posix && c == '`') return null;
            if (c == '$' && (next == '(' || next == '{')) return null;

            // Bash reads escapes inside $'…' that this loop does not, so the
            // string can end somewhere else than it seems to: cat $'a\' ; rm x'
            // runs cat alone. $"…" is the same kind of string with translation.
            if (c == '$' && (next == '\'' || next == '"')) return null;
            if (c == '(' || c == ')' || c == '{' || c == '}') return null;

            // A heredoc turns the rest of the line and the lines after it into
            // text. The body is usually a file being written, and reading it as
            // commands is how a curl … | sh inside a deploy script became a
            // rule of its own.
            if (c == '<' && next == '<') return null;

            // PowerShell's own forms of the same: a here-string (@"…"@, @'…'@)
            // runs over lines, and a block comment (<# … #>) hides what is
            // between its marks. Read as code, both gave rules for commands
            // that never run.
            if (!posix && c == '@' && (next == '"' || next == '\'')) return null;
            if (!posix && c == '<' && next == '#') return null;

            if (c == '#' && wordStart)
            {
                // The rest of the line is a comment: ls # ; rm -rf x runs ls and
                // nothing else.
                Flush();
                while (i + 1 < command.Length && command[i + 1] != '\n') i++;
                continue;
            }

            if (c == '&')
            {
                if (next == '&')
                {
                    Flush();
                    piped = false;
                    i++;
                    wordStart = true;
                    continue;
                }

                // 2>&1 and &>out are redirections, not the background operator.
                if (previous == '>' || next == '>')
                {
                    current.Append(c);
                    wordStart = false;
                    continue;
                }

                // A lone & sends the command to the background and starts
                // another one, so the tail of the line is not an argument of
                // this one. PowerShell's & is the call operator, which is no
                // more readable.
                return null;
            }

            if (c == '|')
            {
                Flush();
                if (next == '|')
                {
                    piped = false;
                    i++;
                }
                else
                {
                    piped = true;
                }

                wordStart = true;
                continue;
            }

            // Bash ends a command only at a line feed. A carriage return on its
            // own is a character of the word: git status<CR>rm -rf x is one
            // command to bash, but would read as two here. It is refused rather
            // than kept, as it hides the second line on the banner as well. A
            // CR before a LF is the Windows line end and stays a separator.
            if (posix && c == '\r' && next != '\n') return null;

            if (c == ';' || c == '\n' || c == '\r')
            {
                // A pipe at the end of a line carries on into the next one, so
                // a line break with no command before it keeps the pipe.
                if (Flush() || c == ';') piped = false;
                wordStart = true;
                continue;
            }

            current.Append(c);
            wordStart = c == ' ' || c == '\t';
        }

        // An unbalanced quote means the split above ran on a reading of the line
        // the shell does not share.
        if (quote != '\0') return null;

        Flush();
        return commands;
    }

    /// <summary>
    /// The rule content for one command, or null when the command gives nothing
    /// that can be keyed on without covering more than it says.
    /// </summary>
    private static string? CommandRule(string segment, bool piped)
    {
        var words = SplitWords(segment);
        if (words.Count == 0) return null;

        // A command that sends its output into a file is refused by the CLI
        // whatever the rules say — checked against 2.1.270 with a rule holding
        // the command verbatim. No rule helps here, so the button would promise
        // something it cannot deliver. 2>&1 and >&2 point one handle at another
        // and write nothing, so they do not count.
        if (WritesToFile(segment)) return null;

        var head = words[0];

        // Shell syntax, not a command. Bash(for:*), Bash(then:*) and Bash(fi:*)
        // were all found in settings after a day of use: they allow nothing,
        // name nothing, and only take up room where the user looks for the rules
        // that do something.
        if (ShellKeywords.Contains(head)) return null;

        // VAR=value in front of a command. A rule that dropped the assignment
        // would not match the line it came from, and one that kept it would key
        // on a value instead of a command — Bash(R="R:/3:*) is the real example.
        if (head.IndexOf('=') >= 0) return null;

        // The lists below hold program names, and python.exe, npx.cmd or a full
        // path in quotes are the same programs under another spelling.
        var quoted = QuotedProgram(head);
        string name;
        if (quoted is not null) name = ExecutableLeaf(quoted.Substring(1, quoted.Length - 2));
        else if (IsCommandName(head)) name = ExecutableLeaf(head);
        else return null;

        // The CLI checks each command of a pipe on its own, so a rule for a
        // command fed by a pipe also covers it fed by anything else later:
        // Remove-Item approved after Get-ChildItem x | Remove-Item would also
        // take Get-ChildItem -Recurse C:\src | Remove-Item, and git apply
        // after cat a.patch | git apply any other patch. Only commands that
        // read their input and write nothing but their output get a rule there.
        if (piped && !ReadOnlyCommands.Contains(name) && !PipeFilters.Contains(name)) return null;
        if (PipeFilters.Contains(name)) return ExactRule(segment);

        if (RunsOtherCode(name, words))
        {
            // Such a program runs whatever its arguments or its input say. A
            // rule for the exact command is the most it can get, and not even
            // that when the code comes from its input: Bash(sh) approved after
            // curl … | sh would also cover a later cat evil.sh | sh.
            if (ReadsCodeFromInput(words)) return null;
            return ExactRule(segment);
        }

        // A prefix rule covers every flag of the command, the ones on the banner
        // and any added later. A flag that runs a program (git grep -O, go env
        // -w GOFLAGS=-toolexec=…, npm run --script-shell) turns the rule into
        // "run anything", so a line that has one gets the command as written.
        if (HasCodeRunningFlag(words)) return ExactRule(segment);

        // Read-only commands take no subcommand: cd src would otherwise yield
        // Bash(cd src:*), which never matches the next cd. The list is held to
        // commands that only read, so the widest thing a rule from it can allow
        // is a read. Not for a program named by its path: that path is part of
        // what the user was shown.
        if (quoted is null && ReadOnlyCommands.Contains(name))
            return head + ":*";

        // git log --oneline -5 keys on "git log", but only for a subcommand on
        // a short list of ones that only read and have no flag that runs a
        // program or changes state. The rule matches every later call with
        // that prefix, flags the user never saw included, so a build or
        // install is not on it (go build -toolexec, dotnet build
        // -p:CscToolExe, npm install --script-shell). Every other subcommand
        // gets the command as written: the subcommands that run code (git grep
        // -O, go env -w, dotnet run, cargo run, docker container …) are no
        // list that is ever complete, so the list goes the other way.
        //
        // One subcommand, not two: two looks right on gh issue list but
        // misreads git ls-tree main, where the second word is a branch name and
        // the rule would only ever match that branch. A flag, a path or a
        // quoted string in this position is an operand, and generalising over
        // it is what turned git -C . status into Bash(git:*). The quotes of a
        // program named by its path stay in the rule, because the CLI compares
        // against the command as written.
        if (words.Count >= 2 && IsPlainWord(words[1]) && PrefixSubcommands.Contains(name + " " + words[1]))
            return head + " " + words[1] + ":*";

        // Nothing here can be generalised from, so the rule is the command as
        // written. It matches the same call again and nothing else.
        return ExactRule(segment);
    }

    /// <summary>
    /// The command as written, which the CLI matches exactly. Null when the text
    /// would not mean the same thing next time: a rule ending in <c>:*</c> reads
    /// as a prefix, a star or a question mark is a wildcard to the CLI's matcher
    /// (<c>Bash(touch x*)</c> was checked against 2.1.270 and allows
    /// <c>touch xyz</c>), and a variable means whatever it holds at the time it
    /// is matched.
    /// </summary>
    private static string? ExactRule(string segment)
    {
        var text = segment.Trim();
        if (text.Length == 0) return null;
        if (text.IndexOfAny(new[] { '$', '*', '?' }) >= 0) return null;
        if (text.EndsWith(":*", StringComparison.Ordinal)) return null;
        return text;
    }

    /// <summary>
    /// The words of a command, with quoted strings kept whole: the program in
    /// <c>"C:/Program Files/gh/gh.exe" --version</c> is one word. Splitting on
    /// spaces first gave a rule for "C:/Program", which matches nothing.
    /// </summary>
    private static List<string> SplitWords(string segment)
    {
        var words = new List<string>();
        var current = new StringBuilder();
        var quote = '\0';

        foreach (var c in segment)
        {
            if (quote != '\0')
            {
                current.Append(c);
                if (c == quote) quote = '\0';
                continue;
            }

            if (c == '"' || c == '\'')
            {
                quote = c;
                current.Append(c);
                continue;
            }

            if (c == ' ' || c == '\t')
            {
                if (current.Length > 0)
                {
                    words.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }

            current.Append(c);
        }

        if (current.Length > 0) words.Add(current.ToString());
        return words;
    }

    /// <summary>
    /// A bare command name: <c>dotnet</c>, <c>python3</c>, <c>g++</c>,
    /// <c>Get-ChildItem</c>. A word holding a path separator, an operator, a
    /// variable or a quote is not one, and nothing is generalised from it: the
    /// rule would carry a piece of syntax this class did not read.
    /// </summary>
    private static bool IsCommandName(string word)
    {
        if (word.Length == 0) return false;
        if (!char.IsLetterOrDigit(word[0]) && word[0] != '_') return false;

        foreach (var c in word)
        {
            if (char.IsLetterOrDigit(c)) continue;
            if (c != '_' && c != '-' && c != '.' && c != '+') return false;
        }

        return true;
    }

    /// <summary>
    /// A subcommand: a bare word such as <c>status</c>, <c>log</c> or
    /// <c>build</c>. Nothing with a dot, a slash or a colon in it, so a version,
    /// a path or a URL never ends up in a prefix rule, and nothing starting with
    /// a digit, because a number is an operand — <c>kill 123</c> would otherwise
    /// give a rule that also covers <c>kill 1234</c>.
    /// </summary>
    private static bool IsPlainWord(string word)
    {
        if (word.Length == 0) return false;
        if (!char.IsLetter(word[0]) && word[0] != '_') return false;

        foreach (var c in word)
        {
            if (char.IsLetterOrDigit(c)) continue;
            if (c != '_' && c != '-') return false;
        }

        return true;
    }

    /// <summary>
    /// The first word when it is one whole quoted string, quotes included, or
    /// null when it is not.
    /// </summary>
    private static string? QuotedProgram(string word)
    {
        if (word.Length < 3) return null;

        var quote = word[0];
        if (quote != '"' && quote != '\'') return null;
        if (word[word.Length - 1] != quote) return null;

        // One string, not two run together: "a""b" is not a program path.
        return word.IndexOf(quote, 1) == word.Length - 1 ? word : null;
    }

    /// <summary>The file name of a program path, without directory or extension.</summary>
    private static string ExecutableLeaf(string path)
    {
        var p = path.Replace('\\', '/');

        var slash = p.LastIndexOf('/');
        if (slash >= 0) p = p.Substring(slash + 1);

        var dot = p.LastIndexOf('.');
        return dot > 0 ? p.Substring(0, dot) : p;
    }

    /// <summary>
    /// Whether the command runs code it was handed rather than doing one thing
    /// of its own: a shell, an interpreter, a wrapper, a package runner, or a
    /// tool whose subcommand is a runner (<c>npm exec</c>, <c>docker run</c>).
    /// </summary>
    private static bool RunsOtherCode(string name, List<string> words) =>
        CodeFromInput.Contains(name) ||
        Wrappers.Contains(name) ||
        (words.Count >= 2 && RunnerSubcommands.Contains(name + " " + words[1]));

    /// <summary>
    /// Whether a program in the command may take the code it runs from its
    /// input: xargs always does, and a shell or interpreter does when nothing
    /// after it names a script or a command (<c>sh</c>, <c>env python</c>,
    /// <c>pwsh -NoProfile</c>), or when it is told to (<c>bash -s</c>,
    /// <c>python -</c>). Every word is checked, not only the first, because a
    /// wrapper puts the program somewhere further along.
    /// </summary>
    private static bool ReadsCodeFromInput(List<string> words)
    {
        for (var i = 0; i < words.Count; i++)
        {
            var name = ExecutableLeaf(Unquote(words[i]));
            if (name.Equals("xargs", StringComparison.OrdinalIgnoreCase)) return true;
            if (!CodeFromInput.Contains(name)) continue;

            var rest = words.Skip(i + 1).ToList();
            if (rest.All(w => w.StartsWith("-", StringComparison.Ordinal))) return true;
            if (rest.Any(w => w == "-" || w == "-s")) return true;
        }

        return false;
    }

    private static string Unquote(string word) =>
        QuotedProgram(word) is { } quoted ? quoted.Substring(1, quoted.Length - 2) : word;

    /// <summary>
    /// Whether the command sends its output into a file. <c>2&gt;&amp;1</c> and
    /// <c>&gt;&amp;2</c> point one handle at another and write nothing, so they
    /// do not count: the compound line in the issue ends in
    /// <c>git push … 2&gt;&amp;1 | tail -5</c>.
    ///
    /// Only a handle number or <c>-</c> after <c>&gt;&amp;</c> makes it that.
    /// Any other word is a file name, and bash then writes both output and
    /// errors into it: <c>git status &gt;&amp;out.txt</c> would otherwise get
    /// <c>Bash(git status:*)</c>, a rule for a read that also covers the same
    /// command writing a file.
    /// </summary>
    private static bool WritesToFile(string segment)
    {
        var quote = '\0';

        for (var i = 0; i < segment.Length; i++)
        {
            var c = segment[i];

            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
                continue;
            }

            if (c == '"' || c == '\'')
            {
                quote = c;
                continue;
            }

            if (c != '>') continue;

            var j = i + 1;
            while (j < segment.Length && (segment[j] == '>' || segment[j] == ' ' || segment[j] == '\t')) j++;
            if (j >= segment.Length || segment[j] != '&') return true;
            if (!IsHandleTarget(segment, j + 1)) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether the word starting at <paramref name="start"/>, after the
    /// <c>&gt;&amp;</c> of a redirection, names a handle (<c>1</c>, <c>2</c>)
    /// or closes one (<c>-</c>). Anything else, including no word at all, is
    /// taken for a file.
    /// </summary>
    private static bool IsHandleTarget(string segment, int start)
    {
        while (start < segment.Length && (segment[start] == ' ' || segment[start] == '\t')) start++;

        var end = start;
        while (end < segment.Length && segment[end] != ' ' && segment[end] != '\t') end++;

        var word = segment.Substring(start, end - start);
        return word == "-" || (word.Length > 0 && word.All(c => c >= '0' && c <= '9'));
    }

    /// <summary>
    /// Commands that only read, and that take an operand where another command
    /// would take a subcommand.
    /// </summary>
    private static readonly HashSet<string> ReadOnlyCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "cd", "ls", "dir", "pwd", "cat", "head", "tail", "wc", "grep",
        "which", "where", "stat",

        // The same commands under their PowerShell names. ls, cat and pwd are
        // aliases of these three, so leaving them out would make the rule depend
        // on which name the model happened to type.
        "Get-ChildItem", "Get-Content", "Get-Location",
    };

    /// <summary>
    /// Shells and interpreters. They take the code they run from their
    /// arguments, or from their input when the arguments do not name any, so a
    /// prefix rule on one of them is a rule for "run anything".
    /// </summary>
    private static readonly HashSet<string> CodeFromInput = new(StringComparer.OrdinalIgnoreCase)
    {
        // Shells
        "bash", "sh", "zsh", "dash", "ksh", "csh", "fish",
        "cmd", "powershell", "pwsh", "wsl",

        // Interpreters
        "python", "python2", "python3", "py", "node", "nodejs", "deno", "bun",
        "perl", "ruby", "php", "osascript", "lua", "tclsh", "Rscript", "irb", "sqlite3",

        // PowerShell's eval, which reads the pipe as well as its argument
        "Invoke-Expression", "iex",
    };

    /// <summary>
    /// Programs that hand their tail to another program: wrappers and package
    /// runners. A prefix rule on one of them covers whatever it is asked to run.
    /// </summary>
    private static readonly HashSet<string> Wrappers = new(StringComparer.OrdinalIgnoreCase)
    {
        "env", "xargs", "sudo", "doas", "su", "timeout", "nohup", "time", "nice",
        "stdbuf", "watch", "start", "ssh", "eval", "exec", "source", "command",
        "builtin", "busybox", "setsid", "flock", "winpty", "chroot", "unshare",
        "nsenter", "taskset", "ionice", "runuser", "pkexec", "script", "parallel",

        // The same in PowerShell
        "Start-Process", "saps", "Invoke-Command", "icm", "Start-Job",

        // Package runners
        "npx", "pnpx", "bunx", "uvx", "pipx",
    };

    /// <summary>
    /// Subcommands that make an ordinary tool a runner: <c>npm exec x</c> runs
    /// whatever x is, just as <c>npx x</c> does. Keyed on the program name and
    /// the subcommand, so <c>npm ls</c> still gets <c>npm ls:*</c>.
    /// </summary>
    private static readonly HashSet<string> RunnerSubcommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "npm exec", "npm x", "pnpm exec", "pnpm dlx", "yarn exec", "yarn dlx",
        "uv run", "uv tool", "dotnet exec", "dotnet dnx", "dotnet tool",
        "docker run", "docker exec", "docker compose", "podman run", "podman exec",
        "go run", "poetry run", "pipenv run", "conda run", "bundle exec",
        "kubectl exec", "git submodule",
    };

    /// <summary>
    /// The only subcommands that get a prefix rule (<c>git log:*</c>): ones
    /// where no flag runs a program or changes state. The rule matches every
    /// later call with the prefix, whatever flags it has, so checking the
    /// approved command for <see cref="CodeRunningFlags"/> is not enough. That
    /// keeps builds and installs off the list (<c>go build -toolexec</c>,
    /// <c>go vet -vettool</c>, <c>cargo build --config
    /// build.rustc-wrapper=…</c>, <c>npm install --script-shell</c>,
    /// <c>dotnet build -p:CscToolExe=…</c>), and <c>git branch</c>
    /// (<c>-D</c>, <c>-f</c>), and kubectl: <c>--kubeconfig=&lt;file&gt;</c>
    /// names a file whose <c>exec</c> credential plugin kubectl runs. One
    /// known leftover: git log, show and diff
    /// <c>--output=&lt;file&gt;</c> write a file. Any other subcommand, and
    /// the second word of any other program, gets the command as written: it
    /// can be a path to delete (<c>rm old</c>), a file to write
    /// (<c>tee log</c>), a program to run (<c>poetry run</c>,
    /// <c>dotnet run</c>) or a setting that a later command runs
    /// (<c>go env -w</c>, <c>git config</c>).
    /// </summary>
    private static readonly HashSet<string> PrefixSubcommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "git status", "git log", "git diff", "git show", "git ls-files",
        "npm ls",
        "docker ps", "docker images",
    };

    /// <summary>
    /// Flags that make a command run a program it is handed: git grep
    /// <c>-O</c>/<c>--open-files-in-pager</c>, git fetch
    /// <c>--upload-pack</c>, git push <c>--receive-pack</c>/<c>--exec</c>,
    /// git clone <c>-u</c>, npm <c>--script-shell</c>, go test
    /// <c>-exec</c>, go build <c>-toolexec</c>, cargo <c>--config</c>
    /// (<c>build.rustc-wrapper=…</c>) and git <c>-c</c> (a config value, such
    /// as a pager, for this one call).
    /// </summary>
    private static readonly string[] CodeRunningFlags =
    {
        "-O", "--open-files-in-pager", "--upload-pack", "--receive-pack", "--exec", "-u",
        "--script-shell", "-exec", "-toolexec", "--config", "-c",
    };

    /// <summary>
    /// Whether a word after the program is one of <see cref="CodeRunningFlags"/>,
    /// alone, with <c>=value</c>, or, for a single-letter flag, with its value
    /// joined on (<c>-O'echo x'</c>). Quotes around the word do not hide it.
    /// </summary>
    private static bool HasCodeRunningFlag(List<string> words)
    {
        foreach (var raw in words.Skip(1))
        {
            var word = Unquote(raw);
            foreach (var flag in CodeRunningFlags)
            {
                if (word == flag || word.StartsWith(flag + "=", StringComparison.Ordinal)) return true;
                var singleLetter = flag.Length == 2 && flag[0] == '-' && flag[1] != '-';
                if (singleLetter && word.StartsWith(flag, StringComparison.Ordinal)) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Programs that read their input and write only their output, so a rule
    /// for one fed by a pipe allows no more than filtering. They get the
    /// command as written, not a prefix: sort -o and uniq with a second file
    /// write a file.
    /// </summary>
    private static readonly HashSet<string> PipeFilters = new(StringComparer.OrdinalIgnoreCase)
    {
        "sort", "uniq", "cut", "tr", "nl", "column", "jq", "findstr",
        "Select-Object", "select", "Select-String", "sls", "Sort-Object",
        "Measure-Object", "measure", "Group-Object", "Format-Table", "ft",
        "Format-List", "fl", "Out-String", "ConvertFrom-Json", "ConvertTo-Json",
    };

    /// <summary>
    /// Words that open, join or close a block. They arrive as the head of a
    /// segment because a for or if line is split on the same separators as a
    /// compound command.
    /// </summary>
    private static readonly HashSet<string> ShellKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        // POSIX shell
        "if", "then", "elif", "else", "fi", "for", "while", "until", "do", "done",
        "case", "esac", "in", "select", "function", "coproc", "[", "[[", "!",

        // PowerShell
        "foreach", "elseif", "switch", "try", "catch", "finally", "param", "data",
        "begin", "process", "end", "filter", "return", "break", "continue", "throw",
    };

    /// <summary>
    /// The path in the form the CLI's file rules are documented to take. Those
    /// follow gitignore syntax, where a single leading slash is relative to the
    /// settings file and an absolute path needs two. On Windows the CLI compares
    /// against the POSIX form, so <c>C:\src\a.cs</c> becomes <c>//c/src/a.cs</c>.
    ///
    /// Returns null for anything that would not name the one file on the banner:
    /// a relative path is resolved against a directory we cannot see, a glob
    /// matches more files, and a trailing separator, a <c>..</c> segment or a
    /// path that is a directory makes the rule cover a directory — gitignore
    /// syntax then covers everything under it, so a Read of <c>~/.ssh</c>
    /// would allow reading every key in it. Spaces at either end are refused
    /// as well: gitignore matching drops trailing spaces, so the rule would not
    /// name the path the request did.
    /// </summary>
    private static string? FileRulePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (path!.Trim() != path) return null;
        if (path.IndexOfAny(new[] { '*', '?', '[', ']', '!', '#', '{', '}' }) >= 0) return null;

        try
        {
            if (System.IO.Directory.Exists(path)) return null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or System.IO.IOException or UnauthorizedAccessException)
        {
            return null;
        }

        var p = path.Replace('\\', '/');

        if (p.EndsWith("/", StringComparison.Ordinal)) return null;
        if (p.Split('/').Any(part => part == "..")) return null;

        return RulePathForm(p);
    }

    /// <summary>
    /// An absolute path in the CLI's rule form (<c>C:\src</c> →
    /// <c>//c/src</c>, <c>/home/me</c> → <c>//home/me</c>), or null for a
    /// relative one. No other checks.
    /// </summary>
    private static string? RulePathForm(string path)
    {
        var p = path.Replace('\\', '/');

        if (p.Length >= 3 && char.IsLetter(p[0]) && p[1] == ':' && p[2] == '/')
            return "//" + char.ToLowerInvariant(p[0]) + p.Substring(2);

        if (p.StartsWith("/", StringComparison.Ordinal) && !p.StartsWith("//", StringComparison.Ordinal))
            return "/" + p;

        return null;
    }

    /// <summary>
    /// Whether the text names a path the CLI protects: a folder such as
    /// <c>.git</c> or <c>.claude</c> at any depth, or a file such as
    /// <c>.envrc</c> or <c>.gitconfig</c>. For such a call the CLI asks again
    /// each time, whatever allow rule it holds (CLI 2.1.323: "don't ask again"
    /// is no longer offered there).
    ///
    /// Measured on 2.1.325 with a session rule holding the call exactly: the
    /// second <c>cp a.txt .claude/b.txt</c> was asked again, and so were the
    /// same copy into <c>.git</c>, <c>.vscode</c>, <c>.husky</c>,
    /// <c>sub/.claude</c>, an absolute path into <c>.claude</c> and onto
    /// <c>.envrc</c>, a copy out of <c>.claude</c>, <c>touch</c>,
    /// <c>mkdir</c>, <c>rm</c> and <c>&gt;</c> into it, PowerShell's
    /// <c>Copy-Item</c>, and Write into <c>.claude</c> and <c>.git</c>. The
    /// same copy into <c>sub</c>, <c>.github</c>, <c>.foo</c> or onto
    /// <c>.myfile</c> was not, and neither was <c>git config</c>, which
    /// writes <c>.git/config</c> without naming it.
    ///
    /// The text is cut at every character that can sit next to a path in a
    /// command line (separators, quotes, <c>=</c>, redirections), and each
    /// piece is compared with the lists, so <c>&gt;'.claude/x'</c> and
    /// <c>--out=.git/x</c> are caught. Over-matching only drops a button.
    /// </summary>
    private static bool NamesSensitivePath(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;

        foreach (var piece in text!.Split(PathCuts, StringSplitOptions.RemoveEmptyEntries))
            if (SensitiveFolders.Contains(piece) || SensitiveFiles.Contains(piece)) return true;

        return false;
    }

    private static readonly char[] PathCuts =
    {
        '/', '\\', ' ', '\t', '\r', '\n', '"', '\'', '`', '=', '<', '>', '|', '&', ';', ',', ':', '(', ')', '{', '}',
    };

    /// <summary>
    /// Folders the CLI protects wherever they sit. <c>.idea</c> was not
    /// measured; the CLI keeps it in one list with <c>.git</c> and
    /// <c>.vscode</c>.
    /// </summary>
    private static readonly HashSet<string> SensitiveFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".claude", ".vscode", ".idea", ".husky",
    };

    /// <summary>
    /// Files the CLI protects, as listed in CLI 2.1.325. <c>.envrc</c> was
    /// measured; the others share its list.
    /// </summary>
    private static readonly HashSet<string> SensitiveFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ".gitconfig", ".gitmodules", ".bashrc", ".bash_profile", ".zshrc", ".zprofile", ".profile",
        ".zshenv", ".zlogin", ".zlogout", ".bash_login", ".bash_aliases", ".bash_logout", ".envrc",
        ".ripgreprc", ".mcp.json", ".claude.json", ".npmrc", ".yarnrc", ".yarnrc.yml", ".pnp.cjs",
        ".pnp.loader.mjs", ".pnpmfile.cjs", "bunfig.toml", ".bunfig.toml", ".bazelrc", ".bazelversion",
        ".bazeliskrc", ".pre-commit-config.yaml", "lefthook.yml", ".lefthook.yml", "lefthook.yaml",
        ".lefthook.yaml", "gradle-wrapper.properties", "maven-wrapper.properties", ".devcontainer.json",
        "pyrightconfig.json",
    };

    private static string? ReadString(JsonElement input, string property)
    {
        if (input.ValueKind != JsonValueKind.Object) return null;
        if (!input.TryGetProperty(property, out var el)) return null;
        return el.ValueKind == JsonValueKind.String ? el.GetString() : null;
    }
}
