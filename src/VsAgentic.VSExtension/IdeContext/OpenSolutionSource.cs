using VsAgentic.Services.IdeContext;

namespace VsAgentic.VSExtension.IdeContext;

/// <summary>The folder of the solution Visual Studio has open, as the package tracks it.</summary>
internal sealed class OpenSolutionSource : IOpenSolutionSource
{
    private readonly Func<string?> _directory;

    public OpenSolutionSource(Func<string?> directory) => _directory = directory;

    public string? OpenSolutionDirectory => _directory();
}
