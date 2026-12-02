using FileProvider;
using Foundation;
using ShinyCommander.Core.Remote;

namespace ShinyCommander;

/// <summary>
/// The app's half of the Files app integration: the saved connections are written to the App Group (the extension
/// reads them from there) and each gets a File Provider domain - a location in the Files app and every document
/// picker, named after the connection. Kept in step whenever the connections change.
/// </summary>
public static class FileProviderDomains
{
    public const string AppGroup = "group.org.shiny.commander";
    public const string ConnectionsKey = "connections";

    public static async Task PublishAsync(IReadOnlyList<RemoteConnection> connections)
    {
        try
        {
            using var shared = new NSUserDefaults(AppGroup, NSUserDefaultsType.SuiteName);
            shared.SetString(RemoteConnection.Serialize(connections), ConnectionsKey);

            var existing = await NSFileProviderManager.GetDomainsAsync();
            foreach (var domain in existing.Where(d => connections.All(c => c.Id != d.Identifier)))
                await NSFileProviderManager.RemoveDomainAsync(domain);
            foreach (var connection in connections)
            {
                // re-added under the same identifier: a rename shows up, the files the system kept stay
                await NSFileProviderManager.AddDomainAsync(new NSFileProviderDomain(connection.Id, connection.Name));
            }
        }
        catch (Exception ex)
        {
            // no App Group in this build's profile (a wildcard development profile) - the app works without it
            System.Diagnostics.Debug.WriteLine($"[ShinyCommander] File Provider domains not published: {ex.Message}");
        }
    }
}
