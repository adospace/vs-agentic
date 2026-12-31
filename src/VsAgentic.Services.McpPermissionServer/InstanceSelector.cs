using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace VsAgentic.Services.McpPermissionServer;

/// <summary>An open Visual Studio, as its file in the instances folder describes it.</summary>
internal sealed class VsInstance
{
    public int Pid { get; set; }

    /// <summary>When the process started, in UTC ticks.</summary>
    public long Started { get; set; }

    public string Pipe { get; set; } = "";
    public string Secret { get; set; } = "";

    /// <summary>The folder of the open solution. Empty when none is open.</summary>
    public string Folder { get; set; } = "";
}

/// <summary>Finds the Visual Studio that belongs to the folder an agent works in.</summary>
internal static class InstanceSelector
{
    /// <summary>
    /// The instance to use, or null and the reason. The first rule that finds
    /// a solution decides: the solution folder contains the working folder
    /// (the deepest wins), the working folder contains the solution folder, or
    /// both are in the same git repository. Solutions in different folders
    /// that match the same rule are not guessed between.
    /// </summary>
    /// <param name="connectedPid">The instance already in use. Kept when two have the same solution open.</param>
    public static VsInstance? Select(
        IReadOnlyList<VsInstance> instances, string workingFolder, int? connectedPid, out string problem)
    {
        problem = "";
        if (instances.Count == 0)
        {
            problem = "Visual Studio with VsAgentic is not running, or the option \"Let other agents use " +
                      "Visual Studio tools\" is off. Ask the user to open the solution in Visual Studio and to " +
                      "turn the option on in Tools > Options > VsAgentic.";
            return null;
        }

        var cwd = Normalize(workingFolder);
        var open = instances.Where(i => i.Folder.Length > 0)
            .Select(i => (Instance: i, Folder: Normalize(i.Folder)))
            .ToList();

        var matches = open.Where(i => Contains(i.Folder, cwd)).ToList();
        if (matches.Count > 0)
        {
            var deepest = matches.Max(i => i.Folder.Length);
            matches = matches.Where(i => i.Folder.Length == deepest).ToList();
        }
        if (matches.Count == 0)
            matches = open.Where(i => Contains(cwd, i.Folder)).ToList();
        if (matches.Count == 0 && FindRepository(cwd) is { } repository)
        {
            matches = open.Where(i => string.Equals(
                FindRepository(i.Folder), repository, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        var folders = matches.Select(i => i.Folder).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        if (folders == 1)
        {
            return matches.Select(i => i.Instance)
                .OrderByDescending(i => i.Pid == connectedPid)
                .ThenByDescending(i => i.Started)
                .First();
        }

        var list = string.Join(", ", instances
            .Select(i => i.Folder.Length > 0 ? i.Folder : "(no solution open)")
            .Distinct(StringComparer.OrdinalIgnoreCase));
        problem = folders == 0
            ? $"No open Visual Studio has a solution for the folder {workingFolder}. Open in Visual Studio: {list}. "
            : $"More than one open Visual Studio matches the folder {workingFolder}. Open in Visual Studio: {list}. ";
        problem += "The user can start the agent in the folder of the solution, or add \"--folder\" and the " +
                   "folder of the solution to the arguments of this MCP server.";
        return null;
    }

    private static string Normalize(string folder)
    {
        try
        {
            folder = Path.GetFullPath(folder);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // Compared as it is.
        }
        return folder.TrimEnd('\\', '/');
    }

    private static bool Contains(string parent, string child)
        => child.StartsWith(parent, StringComparison.OrdinalIgnoreCase)
           && (child.Length == parent.Length || child[parent.Length] == '\\');

    // .git is a folder in a clone and a file in a worktree.
    private static string? FindRepository(string folder)
    {
        for (string? current = folder + "\\"; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            var git = Path.Combine(current, ".git");
            if (Directory.Exists(git) || File.Exists(git)) return current!.TrimEnd('\\');
        }
        return null;
    }
}
