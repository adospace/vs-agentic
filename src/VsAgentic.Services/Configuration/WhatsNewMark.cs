using System;
using System.IO;
using System.Text;

namespace VsAgentic.Services.Configuration;

/// <summary>
/// Remembers the last version of VsAgentic that started, so that the first
/// start after an update can say once what is new. Kept as a file next to the
/// sessions in %APPDATA%\VsAgentic, like the CLI update skip mark: it is state
/// about this machine, not a preference for Tools → Options.
/// </summary>
public sealed class WhatsNewMark
{
    private readonly string _folder;
    private readonly string _markPath;

    /// <param name="instance">
    /// The Visual Studio instance, such as "18.0_1a2b3c4d" or "18.0_1a2b3c4dExp".
    /// Each one has its own mark: two instances can run different versions of
    /// VsAgentic, and with one mark each start of one would announce its
    /// version again after a start of the other.
    /// </param>
    public WhatsNewMark(string instance)
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VsAgentic"), instance)
    {
    }

    /// <param name="folder">The VsAgentic data folder; tests pass a temporary one.</param>
    /// <param name="instance">See <see cref="WhatsNewMark(string)"/>.</param>
    public WhatsNewMark(string folder, string instance)
    {
        _folder = folder;
        foreach (var c in Path.GetInvalidFileNameChars()) instance = instance.Replace(c, '_');
        _markPath = Path.Combine(folder, "last-version", instance + ".txt");
    }

    private string MarkPath => _markPath;

    /// <summary>
    /// Records <paramref name="running"/> as the last version that started.
    /// Returns it when this start is the first one after an update, and null
    /// otherwise: on a first install, on a later start of the same version,
    /// and after going back to an older version.
    /// </summary>
    public Version? Update(Version running)
    {
        running = Normalize(running);
        var last = Read();

        // No mark: a first install, or an update from a version that did not
        // write one yet. Sessions on disk mean VsAgentic was used before.
        var updated = last is null
            ? Directory.Exists(Path.Combine(_folder, "workspaces"))
            : running > last;

        if (last != running) Write(running);
        return updated ? running : null;
    }

    private Version? Read()
    {
        try
        {
            return File.Exists(MarkPath) && Version.TryParse(File.ReadAllText(MarkPath).Trim(), out var v)
                ? Normalize(v)
                : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private void Write(Version version)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(MarkPath)!);
            File.WriteAllText(MarkPath, version.ToString(), new UTF8Encoding(false));
        }
        // Worst case the notice comes back at the next start.
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // The manifest has three parts ("3.15.0"); a fourth, or a missing third,
    // must not make one version look newer than the same version.
    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));
}
