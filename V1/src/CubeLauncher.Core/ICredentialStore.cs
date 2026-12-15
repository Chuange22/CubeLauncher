namespace CubeLauncher.Core;

/// <summary>
/// OS-backed secret storage. Refresh tokens and access tokens live here,
/// never in settings.json. Implemented per-platform in CubeLauncher.Platform.
/// </summary>
public interface ICredentialStore
{
    void Set(string key, string secret);
    string? Get(string key);
    void Delete(string key);
}
