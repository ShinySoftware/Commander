using ShinyCommander.Core.Remote;

namespace ShinyCommander;

/// <summary>
/// Connection passwords and keys in the phone's own secure store - the iOS keychain, the Android Keystore - through
/// MAUI's SecureStorage. (The desktop store drives the macOS keychain, Windows Credential Manager or secret-tool, none
/// of which a phone has.)
/// </summary>
public sealed class MobileSecretStore : ISecretStore
{
    const string Prefix = "connection.";

    // SecureStorage is async, ISecretStore isn't; both platforms' stores answer without a round trip to the UI thread
    public string? Get(string key) => Task.Run(() => SecureStorage.Default.GetAsync(Prefix + key)).GetAwaiter().GetResult();

    public void Set(string key, string secret) => Task.Run(() => SecureStorage.Default.SetAsync(Prefix + key, secret)).GetAwaiter().GetResult();

    public void Remove(string key) => SecureStorage.Default.Remove(Prefix + key);
}
