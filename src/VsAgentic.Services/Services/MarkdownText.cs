using System;
using System.Text;

namespace VsAgentic.Services.Services;

/// <summary>
/// Puts text the extension does not control (an error from the CLI, a
/// server's reason) into a markdown body, so that it shows as written.
/// The chat renders markdown with showdown, which also passes HTML through.
/// </summary>
public static class MarkdownText
{
    /// <summary>
    /// Escapes markdown punctuation with a backslash and HTML with entities.
    /// Line breaks become spaces, so the text stays inside the line or the
    /// emphasis it is put in.
    /// </summary>
    public static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length + 16);
        foreach (var c in text)
        {
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '\r': break;
                case '\n': sb.Append(' '); break;
                case '\\': case '`': case '*': case '_': case '{': case '}':
                case '[': case ']': case '(': case ')': case '#': case '+':
                case '-': case '.': case '!': case '|': case '~':
                    sb.Append('\\').Append(c);
                    break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Escapes a sentence that has code spans in single backticks and no other
    /// markdown. The code spans stay, and the rest shows as written. A backtick
    /// without a partner is text. Only what markdown or HTML would act on
    /// inside a line is escaped, so the source stays readable when copied.
    /// </summary>
    public static string EscapeAroundCode(string text)
    {
        var sb = new StringBuilder(text.Length + 16);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            switch (c)
            {
                case '`':
                    var end = text.IndexOf('`', i + 1);
                    if (end > i + 1)
                    {
                        sb.Append(InlineCode(text.Substring(i + 1, end - i - 1)));
                        i = end;
                    }
                    else
                    {
                        sb.Append("&#96;");
                    }
                    break;
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '\r': break;
                case '\n': sb.Append(' '); break;
                // Showdown takes a backtick after any backslash as text, also
                // after an escaped one, and the code span would not open.
                case '\\' when i + 1 < text.Length && text[i + 1] == '`':
                    sb.Append("&#92;");
                    break;
                case '\\': case '*': case '_': case '[': case ']':
                    sb.Append('\\').Append(c);
                    break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Puts text in a fenced code block, so that it shows exactly as written,
    /// line breaks included. The fence is longer than the longest run of
    /// backticks in the text, so no line in it can close the block.
    /// </summary>
    public static string CodeBlock(string text)
    {
        var longest = 0;
        var run = 0;
        foreach (var c in text)
        {
            run = c == '`' ? run + 1 : 0;
            if (run > longest) longest = run;
        }

        var fence = new string('`', Math.Max(3, longest + 1));
        return fence + "\n" + text.Replace("\r\n", "\n") + "\n" + fence;
    }

    /// <summary>
    /// Wraps the text in inline code that shows it as written, also when it
    /// contains backticks: the fence is one backtick longer than the longest
    /// run in the text, and a space pads text that starts or ends with a
    /// backtick or a space. Line breaks become spaces. Empty text stays empty.
    /// </summary>
    public static string InlineCode(string text)
    {
        if (text.Length == 0) return "";
        text = text.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');

        int longest = 0, run = 0;
        foreach (var c in text)
        {
            run = c == '`' ? run + 1 : 0;
            if (run > longest) longest = run;
        }
        var fence = new string('`', longest + 1);
        var pad = NeedsPad(text[0]) || NeedsPad(text[text.Length - 1]) ? " " : "";
        return fence + pad + text + pad + fence;

        static bool NeedsPad(char c) => c == '`' || c == ' ';
    }
}
