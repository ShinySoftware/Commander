using Foundation;
using Security;
using ShinyCommander.Core.Remote;

namespace ShinyCommander;

/// <summary>
/// Connection passwords and keys in the keychain, where both the app and its File Provider extension can read them:
/// the items carry no access group of their own, so they land in the first group both list in their entitlements
/// ($(AppIdentifierPrefix)org.shiny.commander). (MAUI's SecureStorage names its items after the bundle, which the
/// extension's differs from.) Compiled into the app and the extension alike.
/// </summary>
public sealed class KeychainSecretStore : ISecretStore
{
    const string Service = "org.shiny.commander.connections";

    static SecRecord Query(string key) => new(SecKind.GenericPassword) { Service = Service, Account = key };

    public string? Get(string key)
    {
        var match = SecKeyChain.QueryAsRecord(Query(key), out var status);
        return status == SecStatusCode.Success && match?.ValueData is { } data ? data.ToString(NSStringEncoding.UTF8) : null;
    }

    public void Set(string key, string secret)
    {
        this.Remove(key);
        var record = Query(key);
        record.ValueData = NSData.FromString(secret, NSStringEncoding.UTF8);
        // readable once the phone has been unlocked since it started - the extension works with the screen locked
        record.Accessible = SecAccessible.AfterFirstUnlockThisDeviceOnly;
        SecKeyChain.Add(record);
    }

    public void Remove(string key) => SecKeyChain.Remove(Query(key));
}
