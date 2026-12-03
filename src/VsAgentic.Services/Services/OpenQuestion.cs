using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace VsAgentic.Services.Services;

/// <summary>
/// A question that ends an answer and waits for the user. The chat pins it
/// above the input box, so a later answer cannot push it out of view.
/// </summary>
/// <remarks>
/// Claude is asked to write such a question as a question block (see
/// <see cref="Marker"/>), with the answers to choose from as a list:
/// <code>
/// &gt; [!QUESTION]
/// &gt; Keep it as in Kiner?
/// &gt;
/// &gt; - Keep it as in Kiner
/// &gt; - Prevent the second order
/// </code>
/// Without a block, an answer whose last paragraph ends with a question mark
/// asks a question as well, with no answers to offer.
/// </remarks>
public sealed class OpenQuestion
{
    /// <summary>Longest text shown on the notice. A longer paragraph keeps its
    /// last sentences, so the question itself is never cut off.</summary>
    public const int MaxShownLength = 240;

    /// <summary>The first line of a question block, after the quote mark.</summary>
    public const string Marker = "[!QUESTION]";

    /// <summary>Most answers offered. More is not a quick choice any more.</summary>
    public const int MaxOptions = 6;

    private static readonly IReadOnlyList<string> NoOptions = new string[0];

    private OpenQuestion(string text, string paragraph, IReadOnlyList<string> options)
    {
        Text = text;
        Paragraph = paragraph;
        Options = options;
    }

    /// <summary>The question as shown on the notice: the paragraph, or its end
    /// with a leading ellipsis. Plain text, without markdown.</summary>
    public string Text { get; }

    /// <summary>The whole paragraph the question ends, as plain text.</summary>
    public string Paragraph { get; }

    /// <summary>The answers the question block offers, as plain text, in order.
    /// Empty for a question without a block.</summary>
    public IReadOnlyList<string> Options { get; }

    /// <summary>
    /// The question <paramref name="markdown"/> waits on, or null: the last
    /// question block, else the last paragraph when it ends with a question
    /// mark. A code block, a table or a heading at the end is not a question.
    /// When the answer ends with a list, the last item counts.
    /// </summary>
    public static OpenQuestion? Find(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return null;

        var lines = markdown!.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var marked = FindBlock(lines);
        if (marked is not null) return marked;

        var block = LastBlock(lines);
        if (block.Count == 0) return null;

        var last = block[block.Count - 1].Trim();
        if (IsFence(last) || last.StartsWith("|", StringComparison.Ordinal) ||
            last.StartsWith("#", StringComparison.Ordinal))
            return null;

        var paragraph = PlainText(LastItem(block));
        if (!EndsWithQuestionMark(paragraph)) return null;

        return new OpenQuestion(Shorten(paragraph), paragraph, NoOptions);
    }

    private static readonly Regex QuoteLine = new(@"^\s{0,3}>\s?(.*)$", RegexOptions.Compiled);

    // The last question block outside code blocks. Its lines after the marker
    // are the question, except list items, which are the answers; a line
    // indented under an item continues it. A block with neither is ignored.
    private static OpenQuestion? FindBlock(string[] lines)
    {
        List<string>? found = null;
        List<string>? current = null;
        var inFence = false;
        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (IsFence(trimmed)) inFence = !inFence;
            var quote = inFence ? null : QuoteLine.Match(line);

            if (quote is { Success: true })
            {
                var inner = quote.Groups[1].Value;
                if (current is null && inner.TrimStart().StartsWith(Marker, StringComparison.OrdinalIgnoreCase))
                {
                    current = new List<string> { inner.TrimStart().Substring(Marker.Length) };
                    continue;
                }
                current?.Add(inner);
                continue;
            }

            if (current is not null) found = current;
            current = null;
        }
        if (current is not null) found = current;
        if (found is null) return null;

        var question = new List<string>();
        var options = new List<string>();
        var inOption = false;
        foreach (var line in found)
        {
            if (line.Trim().Length == 0)
            {
                inOption = false;
                continue;
            }
            var item = ListMarker.Match(line);
            if (item.Success)
            {
                options.Add(line.Substring(item.Length));
                inOption = true;
            }
            else if (inOption && line.StartsWith(" ", StringComparison.Ordinal))
            {
                options[options.Count - 1] += " " + line.Trim();
            }
            else
            {
                question.Add(line.Trim());
                inOption = false;
            }
        }

        var paragraph = PlainText(string.Join(" ", question));
        // Sent as the user's message, an answer that starts with a slash would
        // run as a command: "/clear" would clear the session.
        var answers = options.Select(PlainText)
            .Where(o => o.Length > 0 && !o.StartsWith("/", StringComparison.Ordinal))
            .Take(MaxOptions)
            .ToList();
        if (paragraph.Length == 0 && answers.Count == 0) return null;
        if (paragraph.Length == 0) paragraph = "Choose an answer.";

        return new OpenQuestion(Shorten(paragraph), paragraph, answers);
    }

    // The lines of the last paragraph, list or quote: after the last blank
    // line outside a code block. A code block is a block of its own, blank
    // lines in it included. An answer cut off inside a code block has none.
    private static List<string> LastBlock(string[] lines)
    {
        var block = new List<string>();
        var inFence = false;
        var newBlock = false;
        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (IsFence(trimmed))
            {
                if (!inFence) block.Clear();
                block.Add(line);
                inFence = !inFence;
                newBlock = !inFence;
                continue;
            }
            if (inFence)
            {
                block.Add(line);
                continue;
            }
            if (trimmed.Length == 0)
            {
                newBlock = true;
                continue;
            }
            if (newBlock)
            {
                block.Clear();
                newBlock = false;
            }
            block.Add(line);
        }
        return inFence ? new List<string>() : block;
    }

    private static bool IsFence(string trimmed) =>
        trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal);

    private static readonly Regex ListMarker = new(@"^\s*(?:[-*+]|\d{1,3}[.)])\s+", RegexOptions.Compiled);
    private static readonly Regex QuoteMarker = new(@"^\s*(?:>\s?)+", RegexOptions.Compiled);

    // A list's last item with the lines that continue it, else the whole block.
    private static string LastItem(List<string> block)
    {
        var start = 0;
        for (var i = block.Count - 1; i >= 0; i--)
        {
            if (ListMarker.IsMatch(QuoteMarker.Replace(block[i], "")))
            {
                start = i;
                break;
            }
        }
        return string.Join(" ", block.Skip(start).Select(l => ListMarker.Replace(QuoteMarker.Replace(l, ""), "").Trim()));
    }

    private static readonly Regex Link = new(@"!?\[([^\]]*)\]\([^)]*\)", RegexOptions.Compiled);
    private static readonly Regex Emphasis = new(@"(\*\*|__|\*|`)", RegexOptions.Compiled);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    private static string PlainText(string text)
    {
        text = Link.Replace(text, "$1");
        text = Emphasis.Replace(text, "");
        return Spaces.Replace(text, " ").Trim();
    }

    // Closing quotes and brackets may follow the mark: (Do you agree?) or
    // »Ali se strinjate?«.
    private static bool EndsWithQuestionMark(string text)
    {
        var end = text.TrimEnd(' ', '_', ')', ']', '"', '\'', '»', '«', '”', '“', '’', '‘');
        return end.EndsWith("?", StringComparison.Ordinal) || end.EndsWith("？", StringComparison.Ordinal);
    }

    // Where a new sentence starts: after . ! ? … and a space, before a capital
    // letter or an opening quote.
    private static readonly Regex SentenceStart = new(@"(?<=[.!?…:])\s+(?=[\p{Lu}»""„“(])", RegexOptions.Compiled);

    private static string Shorten(string paragraph)
    {
        if (paragraph.Length <= MaxShownLength) return paragraph;

        foreach (Match m in SentenceStart.Matches(paragraph))
        {
            var rest = paragraph.Substring(m.Index + m.Length);
            if (rest.Length + 2 <= MaxShownLength) return "… " + rest;
        }

        // One long sentence: its end, from a word boundary.
        var tail = paragraph.Substring(paragraph.Length - (MaxShownLength - 2));
        var space = tail.IndexOf(' ');
        return "… " + (space > 0 && space < 40 ? tail.Substring(space + 1) : tail);
    }
}
