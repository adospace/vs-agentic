using System.Linq;
using VsAgentic.Services.Dictation;
using Xunit;

namespace VsAgentic.Services.Tests;

public class DictationShortcutTests
{
    [Fact]
    public void A_modifier_chord_with_a_key()
    {
        var s = DictationShortcut.Parse("Ctrl+Shift+M")!;
        Assert.True(s.Ctrl);
        Assert.True(s.Shift);
        Assert.False(s.Alt);
        Assert.Equal("M", s.Key);
        Assert.Empty(s.Sides);
        Assert.Equal("Ctrl + Shift + M", s.Display);
    }

    [Theory]
    [InlineData("RightCtrl+RightShift")]
    [InlineData("right ctrl + right shift")]
    [InlineData("RCtrl+RShift")]
    public void Right_hand_modifiers_alone_are_a_shortcut(string text)
    {
        var s = DictationShortcut.Parse(text)!;
        Assert.Null(s.Key);
        Assert.True(s.Ctrl);
        Assert.True(s.Shift);
        Assert.Equal(new[] { "RightCtrl", "RightShift" }, s.Sides.ToArray());
        Assert.Equal("Right Ctrl + Right Shift", s.Display);
    }

    [Theory]
    [InlineData("ctrl+shift+m", "M")]
    [InlineData("Alt+F9", "F9")]
    [InlineData("Ctrl+1", "D1")]
    [InlineData("Ctrl+Space", "Space")]
    public void The_closing_key_is_normalised(string text, string key)
    {
        Assert.Equal(key, DictationShortcut.Parse(text)!.Key);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("M")]                 // a key alone would fire while typing
    [InlineData("Ctrl")]              // one modifier alone would fire on every Ctrl press
    [InlineData("RightCtrl")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+M+N")]          // two closing keys
    [InlineData("M+Ctrl")]            // the key must come last
    [InlineData("Ctrl+12")]           // a number, not a key
    [InlineData("Ctrl+%")]
    public void Anything_else_is_not_a_shortcut(string? text)
    {
        Assert.Null(DictationShortcut.Parse(text));
    }

    // ---- Matches: keys down are given as names, the pressed key last ----

    private static bool Press(string shortcut, string pressed, params string[] down)
    {
        var keys = down.Concat(new[] { pressed }).ToArray();
        bool Any(params string[] names) => keys.Any(names.Contains);
        return DictationShortcut.Parse(shortcut)!.Matches(
            ctrl: Any("LeftCtrl", "RightCtrl"),
            shift: Any("LeftShift", "RightShift"),
            alt: Any("LeftAlt", "RightAlt"),
            isDown: keys.Contains,
            isPressed: name => name == pressed);
    }

    [Theory]
    [InlineData("Ctrl+Shift+M", "M", new[] { "LeftCtrl", "LeftShift" }, true)]
    [InlineData("Ctrl+Shift+M", "M", new[] { "RightCtrl", "RightShift" }, true)]
    [InlineData("Ctrl+Shift+M", "M", new[] { "LeftCtrl" }, false)]                       // Shift missing
    [InlineData("Ctrl+Shift+M", "M", new[] { "LeftCtrl", "LeftShift", "LeftAlt" }, false)] // one too many
    [InlineData("Ctrl+Shift+M", "N", new[] { "LeftCtrl", "LeftShift" }, false)]
    [InlineData("RightCtrl+RightShift", "RightShift", new[] { "RightCtrl" }, true)]
    [InlineData("RightCtrl+RightShift", "RightCtrl", new[] { "RightShift" }, true)]      // either order
    [InlineData("RightCtrl+RightShift", "LeftShift", new[] { "RightCtrl" }, false)]      // wrong side
    [InlineData("RightCtrl+RightShift", "RightShift", new[] { "LeftCtrl" }, false)]
    [InlineData("Alt+F9", "F9", new[] { "LeftAlt" }, true)]
    public void A_shortcut_matches_its_keys_and_no_others(string shortcut, string pressed, string[] down, bool expected)
    {
        Assert.Equal(expected, Press(shortcut, pressed, down));
    }

    [Fact]
    public void Right_alt_matches_on_a_layout_with_altgr()
    {
        // AltGr: Windows sends a left Ctrl with the right Alt, and reports Ctrl+Alt.
        Assert.True(Press("RightAlt+M", "M", "LeftCtrl", "RightAlt"));
        Assert.True(Press("RightAlt+RightShift", "RightShift", "LeftCtrl", "RightAlt"));
        // Without AltGr the same shortcut still matches.
        Assert.True(Press("RightAlt+M", "M", "RightAlt"));
    }

    [Fact]
    public void Altgr_does_not_stand_in_for_a_plain_alt_or_the_left_alt()
    {
        // AltGr+key types a character (AltGr+V is @ on the Slovenian layout);
        // only a shortcut that names the right Alt takes it.
        Assert.False(Press("Alt+M", "M", "LeftCtrl", "RightAlt"));
        Assert.False(Press("LeftAlt+M", "M", "LeftCtrl", "RightAlt"));
    }

    [Fact]
    public void Ctrl_alt_still_needs_ctrl()
    {
        Assert.True(Press("Ctrl+RightAlt+M", "M", "LeftCtrl", "RightAlt"));
        Assert.False(Press("Ctrl+Alt+M", "M", "LeftAlt"));
    }
}
