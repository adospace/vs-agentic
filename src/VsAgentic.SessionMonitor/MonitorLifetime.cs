using System;

namespace VsAgentic.SessionMonitor;

/// <summary>
/// Decides when the window closes itself: some time after the last Visual
/// Studio. The wait covers a restart of Visual Studio, so the window does not
/// disappear in between.
/// </summary>
internal sealed class MonitorLifetime
{
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(2);

    private DateTime? _emptySinceUtc;

    /// <summary>Takes the result of one read of the instances.</summary>
    /// <returns>True when the window should close.</returns>
    public bool Update(int instanceCount, DateTime nowUtc)
    {
        if (instanceCount > 0)
        {
            _emptySinceUtc = null;
            return false;
        }

        _emptySinceUtc ??= nowUtc;
        return nowUtc - _emptySinceUtc.Value >= Grace;
    }
}
