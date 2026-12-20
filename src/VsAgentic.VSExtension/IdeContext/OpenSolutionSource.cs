using VsAgentic.Services.IdeContext;

namespace VsAgentic.VSExtension.IdeContext;

/// <summary>The folder of the solution Visual Studio has open, as the package tracks it.</summary>
internal sealed class OpenSolutionSource : IOpenSolutionSource
{
    private readonly Func<string?> _directory;

    public OpenSolutionSource(Func<string?> directory) => _directory = directory;

    // With no solution open the package holds the user's profile folder
    // instead, which is no solution.
    public string? OpenSolutionDirectory => OpenSolutionCopy.OpenFolderOrNull(
        _directory(), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
}
