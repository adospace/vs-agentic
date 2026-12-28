using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using VsAgentic.Services.LiveSessions;

namespace VsAgentic.SessionMonitor;

/// <summary>A color without transparency.</summary>
internal readonly record struct Rgb(byte R, byte G, byte B)
{
    public static readonly Rgb Black = new(0, 0, 0);
    public static readonly Rgb White = new(255, 255, 255);

    /// <summary>Reads "#RRGGBB"; null for anything else.</summary>
    public static Rgb? Parse(string? text) =>
        text is { Length: 7 } && text[0] == '#'
        && int.TryParse(text.Substring(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
            ? new Rgb((byte)(value >> 16), (byte)(value >> 8), (byte)value)
            : null;

    /// <summary>This color with a share of another one, 0 to 1.</summary>
    public Rgb Mix(Rgb other, double share)
    {
        byte Part(byte from, byte to) => (byte)Math.Round(from + (to - from) * share);
        return new Rgb(Part(R, other.R), Part(G, other.G), Part(B, other.B));
    }

    /// <summary>The contrast ratio of WCAG, 1 to 21.</summary>
    public double Contrast(Rgb other)
    {
        double a = Luminance(), b = other.Luminance();
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private double Luminance()
    {
        static double Linear(byte channel)
        {
            var c = channel / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(R) + 0.7152 * Linear(G) + 0.0722 * Linear(B);
    }
}

/// <summary>The colors of the window that come from the theme of a Visual Studio.</summary>
internal sealed record VisualStudioColors(Rgb Window, Rgb Edge, Rgb Text, Rgb Muted, Rgb Hover)
{
    private const double ReadableText = 4.5;
    private const double VisibleEdge = 1.5;

    /// <summary>Whether dark text reads better on the window than light text.</summary>
    public bool IsLight => Window.Contrast(Rgb.Black) >= Window.Contrast(Rgb.White);

    /// <summary>
    /// The colors of the Visual Studio the user was in last. The instances can
    /// have different themes. Null when none of them gives its colors, as one
    /// with an older version of the extension.
    /// </summary>
    public static VisualStudioColors? OfLastUsed(IEnumerable<LiveInstanceState> instances) => instances
        .OrderByDescending(i => i.ActivatedUtc ?? i.ProcessStartUtc)
        .Select(i => From(i.Colors))
        .FirstOrDefault(c => c is not null);

    private static VisualStudioColors? From(LiveInstanceColors? colors)
    {
        if (Rgb.Parse(colors?.Background) is not { } window || Rgb.Parse(colors?.Text) is not { } text) return null;

        text = Readable(text, window, ReadableText);
        return new VisualStudioColors(
            window,
            Readable(Rgb.Parse(colors?.Edge) ?? window, window, VisibleEdge),
            text,
            Readable(Rgb.Parse(colors?.MutedText) ?? text, window, ReadableText),
            window.Mix(text, 0.1));
    }

    /// <summary>
    /// The color itself, or moved toward black or white as far as it takes to
    /// stand out from the background.
    /// </summary>
    public static Rgb Readable(Rgb color, Rgb background, double contrast)
    {
        var target = background.Contrast(Rgb.Black) >= background.Contrast(Rgb.White) ? Rgb.Black : Rgb.White;
        for (var share = 0.0; share < 1; share += 0.05)
        {
            var mixed = color.Mix(target, share);
            if (mixed.Contrast(background) >= contrast) return mixed;
        }
        return target;
    }

    /// <summary>A color of the window itself, made readable on this background.</summary>
    public Rgb ReadableHere(Rgb color) => Readable(color, Window, ReadableText);
}
