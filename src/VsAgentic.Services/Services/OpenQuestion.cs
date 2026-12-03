using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace VsAgentic.Services.Services;

/// <summary>
/// A question that ends an answer and waits for the user. The chat pins it
/// above the input box, so a later answer cannot push it out of view.
/// </summary>
public sealed class OpenQuestion
{
    /// <summary>Longest text shown on the notice. A longer paragraph keeps its
    /// last sentences, so the question itself is never cut off.</summary>
    public const int MaxShownLength = 240;

    private OpenQuestion(string text, string paragraph)
    {
        Text = text;
        Paragraph = paragraph;
    }

    /// <summary>The question as shown on the notice: the paragraph, or its end
    /// with a leading ellipsis. Plain text, without markdown.</summary>
    public string Text { get; }

    /// <summary>The whole paragraph the question ends, as plain text.</summary>
    public string Paragraph { get; }

    /// <summary>
    /// The question that ends <paramref name="markdown"/>, or null. An answer
    /// asks a question when its last paragraph ends with a question mark. A
    /// code block, a table or a heading at the end is not a question. When the
    /// answer ends with a list, the last item counts.
    /// </summary>
    public static OpenQuestion? Find(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return null;

        var lines = markdown!.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var block = LastBlock(lines);
        if (block.Count == 0) return null;

        var last = block[block.Count - 1].Trim();
        if (IsFence(last) || last.StartsWith("|", StringComparison.Ordinal) ||
            last.StartsWith("#", StringComparison.Ordinal))
            return null;

        var paragraph = PlainText(LastItem(block));
        if (!EndsWithQuestionMark(paragraph)) return null;

        return new OpenQuestion(Shorten(paragraph), paragraph);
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
