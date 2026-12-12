using System;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace VsAgentic.Services.Mail;

/// <summary>
/// Turns the HTML body of an email into plain text that reads like the
/// email: paragraphs and line breaks stay, list items get a dash, links keep
/// their address. Styles, scripts and comments go. This is not a browser:
/// layout tables come out as lines of text, which is what an email needs.
/// </summary>
public static class HtmlText
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant;

    private static readonly Regex Hidden = new(@"<!--.*?-->|<(head|style|script|title|xml)\b[^>]*>.*?</\1\s*>", Options);
    private static readonly Regex Link = new(@"<a\b[^>]*?\bhref\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))[^>]*>(.*?)</a\s*>", Options);
    private static readonly Regex LineBreak = new(@"<br\b[^>]*>", Options);
    private static readonly Regex ListItem = new(@"<li\b[^>]*>", Options);
    private static readonly Regex Cell = new(@"</t[dh]\s*>", Options);
    private static readonly Regex Block = new(@"</?(p|div|tr|table|h[1-6]|ul|ol|li|blockquote|pre|hr|section|article|header|footer|center)\b[^>]*>", Options);
    private static readonly Regex Tag = new(@"<[^>]+>", Options);
    private static readonly Regex Spaces = new(@"[ \t\f\v ]+");
    private static readonly Regex SourceBreaks = new(@"\s*[\r\n]+\s*");
    private static readonly Regex EmptyLines = new(@"\n{3,}");

    public static string ToPlainText(string html)
    {
        if (string.IsNullOrEmpty(html)) return "";

        var text = Hidden.Replace(html, "");
        // Line breaks in the source are spaces in HTML.
        text = SourceBreaks.Replace(text, " ");
        text = Link.Replace(text, m =>
        {
            var href = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
            href = WebUtility.HtmlDecode(href).Trim();
            var inner = m.Groups[4].Value;
            var label = WebUtility.HtmlDecode(Tag.Replace(inner, "")).Trim();
            var external = href.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                || href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase);
            if (!external || label.Length == 0) return inner;
            var target = href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? href.Substring(7) : href;
            return label.IndexOf(target, StringComparison.OrdinalIgnoreCase) >= 0 ? inner : $"{inner} ({target})";
        });
        text = LineBreak.Replace(text, "\n");
        text = ListItem.Replace(text, "\n- ");
        text = Cell.Replace(text, " ");
        text = Block.Replace(text, "\n");
        text = Tag.Replace(text, "");
        text = WebUtility.HtmlDecode(text);
        text = Spaces.Replace(text, " ");

        var lines = text.Replace("\r", "").Split('\n').Select(l => l.Trim());
        text = string.Join("\n", lines);
        text = EmptyLines.Replace(text, "\n\n");
        return text.Trim();
    }
}
