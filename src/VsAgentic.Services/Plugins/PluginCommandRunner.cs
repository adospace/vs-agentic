using System.Diagnostics;
using System.IO;
using System.Text;

namespace VsAgentic.Services.Plugins;

/// <summary>What a <see cref="PluginCommand"/> printed, and how it ended.</summary>
public sealed class PluginCommandResult
{
    public PluginCommandResult(int? exitCode, string output, string error)
    {
        ExitCode = exitCode;
        Output = output;
        Error = error;
    }

    /// <summary>Null when the command did not finish in time and was stopped.</summary>
    public int? ExitCode { get; }
    public string Output { get; }
    public string Error { get; }
    public bool Succeeded => ExitCode == 0;

    /// <summary>The last non-empty line, which the Plugins page shows.</summary>
    public string LastLine(bool fromError = false)
    {
        var text = fromError && Error.Trim().Length > 0 ? Error : Output;
        return text.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "";
    }
}

/// <summary>Runs a plugin's status command or one of its buttons.</summary>
public static class PluginCommandRunner
{
    public static async Task<PluginCommandResult> RunAsync(
        InstalledPlugin plugin, PluginCommand command, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(plugin.DataFolder);
        var psi = new ProcessStartInfo
        {
            FileName = command.Command,
            Arguments = string.Join(" ", command.Args.Select(Quote)),
            WorkingDirectory = plugin.Folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.EnvironmentVariables["CLAUDE_PLUGIN_ROOT"] = plugin.Folder;
        psi.EnvironmentVariables["CLAUDE_PLUGIN_DATA"] = plugin.DataFolder;

        using var process = new Process { StartInfo = psi };
        process.Start();
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();

        var exited = Task.Run(() => process.WaitForExit((int)timeout.TotalMilliseconds), cancellationToken);
        bool finished;
        try
        {
            finished = await exited.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            finished = false;
        }

        if (!finished)
        {
            try { process.Kill(); } catch { }
            return new PluginCommandResult(null, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
        }
        return new PluginCommandResult(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
    }

    /// <summary>Quotes one argument the way the C runtime splits a command line.</summary>
    internal static string Quote(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
        var sb = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in arg)
        {
            if (c == '\\') { backslashes++; continue; }
            if (c == '"') sb.Append('\\', backslashes * 2 + 1).Append('"');
            else sb.Append('\\', backslashes).Append(c);
            backslashes = 0;
        }
        sb.Append('\\', backslashes * 2).Append('"');
        return sb.ToString();
    }
}
