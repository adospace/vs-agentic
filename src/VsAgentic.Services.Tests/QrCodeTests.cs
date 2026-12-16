using System;
using VsAgentic.Services.Services;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// The QR encoder's structure. That the codes read back was checked with the
/// jsQR decoder (1. 12. 2026): every version 1–10 at the edges of its
/// capacity, each with all eight masks, and UTF-8 text.
/// </summary>
public class QrCodeTests
{
    [Theory]
    [InlineData(14, 1)]
    [InlineData(15, 2)]
    [InlineData(62, 4)]
    [InlineData(63, 5)]
    [InlineData(122, 7)]
    [InlineData(123, 8)]
    [InlineData(180, 9)]
    [InlineData(181, 10)]
    [InlineData(213, 10)]
    public void Smallest_version_that_holds_the_text_at_level_M(int length, int version)
    {
        var qr = QrCode.Encode(new string('a', length));
        Assert.Equal(version, qr.Version);
        Assert.Equal(version * 4 + 17, qr.Size);
    }

    [Fact]
    public void Session_address_fits_version_4()
    {
        var qr = QrCode.Encode("https://claude.ai/code/session_01H1GUamWVn1H64jTK2GxPYq");
        Assert.Equal(4, qr.Version);
    }

    [Fact]
    public void Too_long_text_is_refused() =>
        Assert.Throws<ArgumentException>(() => QrCode.Encode(new string('a', 214)));

    [Fact]
    public void Finder_patterns_and_timing_are_in_place()
    {
        var qr = QrCode.Encode("https://claude.ai/code/session_x");
        var n = qr.Size;
        foreach (var (cx, cy) in new[] { (3, 3), (n - 4, 3), (3, n - 4) })
        {
            Assert.True(qr.IsDark(cx, cy));                // centre
            Assert.False(qr.IsDark(cx + 2, cy));           // light ring
            Assert.True(qr.IsDark(cx + 3, cy));            // dark ring
        }
        for (var i = 8; i < n - 8; i++)
        {
            Assert.Equal(i % 2 == 0, qr.IsDark(i, 6));
            Assert.Equal(i % 2 == 0, qr.IsDark(6, i));
        }
        Assert.True(qr.IsDark(8, n - 8)); // the dark module
    }

    [Fact]
    public void Same_text_gives_the_same_code()
    {
        var a = QrCode.Encode("same");
        var b = QrCode.Encode("same");
        Assert.Equal(a.Mask, b.Mask);
        for (var y = 0; y < a.Size; y++)
            for (var x = 0; x < a.Size; x++)
                Assert.Equal(a.IsDark(x, y), b.IsDark(x, y));
    }
}
