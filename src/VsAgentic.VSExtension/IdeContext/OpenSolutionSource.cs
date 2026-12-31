using VsAgentic.Services.IdeContext;

namespace VsAgentic.VSExtension.IdeContext;

/// <summary>The folder of the solution Visual Studio has open, as the package tracks it.</summary>
internal sealed class OpenSolutionSource : IOpenSolutionSource
{
    private readonly Func<string?> _directory;

    public OpenSolutionSource(Func<string?> directory) => _directory = directory;

    // Null with no solution file open. The profile check stays as a guard:
    // the package uses that folder while no solution is open.
    public string? OpenSolutionDirectory => OpenSolutionCopy.OpenFolderOrNull(
        _directory(), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
}
