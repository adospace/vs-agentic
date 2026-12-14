namespace VsAgentic.Services.Dictation;

/// <summary>
/// A secret that an Options page shows and saves, kept in a store of its own
/// (Credential Manager). It is read on first use and written back only when
/// it was read or set, so saving the page never replaces the stored secret
/// with a value nobody saw.
/// </summary>
public sealed class CachedSecret
{
    private readonly Func<string?> _read;
    private readonly Action<string> _write;
    private string? _value;

    /// <param name="read">Returns the stored secret, "" when there is none, or null when reading failed.</param>
    /// <param name="write">Stores the secret; "" removes it.</param>
    public CachedSecret(Func<string?> read, Action<string> write)
    {
        _read = read;
        _write = write;
    }

    /// <summary>The secret. A failed read gives "" and is tried again on the next use.</summary>
    public string Value
    {
        get
        {
            if (_value is null)
            {
                var stored = _read();
                if (stored is null) return "";
                _value = stored;
            }
            return _value;
        }
        set => _value = value ?? "";
    }

    /// <summary>Writes the secret, unless it was neither read nor set since the last <see cref="Forget"/>.</summary>
    public void Save()
    {
        if (_value is not null) _write(_value.Trim());
    }

    /// <summary>Drops the cached value, so the next use reads the store again.</summary>
    public void Forget() => _value = null;
}
