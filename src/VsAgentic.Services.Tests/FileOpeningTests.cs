using System;
using System.IO;
using System.Text;
using VsAgentic.Services.Services;
using Xunit;

namespace VsAgentic.Services.Tests;

public class FileOpeningTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vsagentic-open-" + Guid.NewGuid().ToString("N"));

    public FileOpeningTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Theory]
    [InlineData(@"C:\x\setup.exe")]
    [InlineData(@"C:\x\run.PS1")]
    [InlineData(@"C:\x\go.cmd")]
    [InlineData(@"C:\x\link.lnk")]
    [InlineData(@"C:\x\Makefile")]
    [InlineData(@"C:\x\tool.custom")]
    public void IsProgram_RefusesWhatWindowsWouldRun(string path)
        => Assert.True(FileOpening.IsProgram(path, ".COM;.EXE;.CUSTOM"));

    [Theory]
    [InlineData(@"C:\x\grant.sql")]
    [InlineData(@"C:\x\page.html")]
    [InlineData(@"C:\x\notes.txt")]
    [InlineData(@"C:\x\report.pdf")]
    public void IsProgram_AllowsDocuments(string path)
        => Assert.False(FileOpening.IsProgram(path, ".COM;.EXE"));

    [Fact]
    public void ReadText_ReadsUtf8WithAndWithoutBom()
    {
        var plain = Write("a.sql", Encoding.UTF8.GetBytes("SELECT 'čšž';"));
        var bom = Write("b.sql", new UTF8Encoding(true).GetPreamble().Then(Encoding.UTF8.GetBytes("SELECT 1;")));

        Assert.Equal("SELECT 'čšž';", FileOpening.ReadText(plain));
        Assert.Equal("SELECT 1;", FileOpening.ReadText(bom));
    }

    [Fact]
    public void ReadText_ReadsUtf16WithBom()
    {
        var path = Write("u.sql", new UnicodeEncoding(false, true).GetPreamble().Then(Encoding.Unicode.GetBytes("GRANT EXECUTE;")));

        Assert.Equal("GRANT EXECUTE;", FileOpening.ReadText(path));
    }

    [Fact]
    public void ReadText_FallsBackToTheSystemCodePage()
    {
        // 0xE8 alone is not valid UTF-8.
        var bytes = new byte[] { (byte)'a', 0xE8, (byte)'b' };
        var path = Write("ansi.sql", bytes);

        Assert.Equal(Encoding.Default.GetString(bytes), FileOpening.ReadText(path));
    }

    [Fact]
    public void ReadText_RefusesBinaryAndLargeFiles()
    {
        var binary = Write("x.dll", new byte[] { 0x4D, 0x5A, 0x00, 0x01 });
        var large = Write("big.txt", Encoding.ASCII.GetBytes(new string('a', FileOpening.MaxTextBytes + 1)));

        Assert.False(FileOpening.IsText(binary));
        Assert.Equal("binary file", FileOpening.TextProblem(binary));
        Assert.Null(FileOpening.ReadText(binary));
        Assert.False(FileOpening.IsText(large));
        Assert.Equal("larger than 1 MB", FileOpening.TextProblem(large));
        Assert.Null(FileOpening.ReadText(Path.Combine(_dir, "missing.txt")));
    }

    [Fact]
    public void DefaultApp_KnowsTheProgramForText()
    {
        // Every Windows has a program for .txt, whichever one it is.
        var app = FileOpening.DefaultApp(".txt");

        Assert.NotNull(app);
        Assert.False(string.IsNullOrWhiteSpace(app!.Value.Name));
    }

    [Fact]
    public void DefaultApp_NullForAnUnknownType()
        => Assert.Null(FileOpening.DefaultApp(".vsagentic-no-such-type"));
}

internal static class ByteArrayExtensions
{
    public static byte[] Then(this byte[] a, byte[] b)
    {
        var result = new byte[a.Length + b.Length];
        Buffer.BlockCopy(a, 0, result, 0, a.Length);
        Buffer.BlockCopy(b, 0, result, a.Length, b.Length);
        return result;
    }
}
