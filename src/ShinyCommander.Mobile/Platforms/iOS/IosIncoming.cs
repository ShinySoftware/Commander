using Foundation;
using UIKit;

namespace ShinyCommander;

/// <summary>
/// iOS: files opened in ShinyCommander from another app ("Open in", the share sheet's "Save to" apps, the Files app)
/// arrive as URLs on the scene - while running (SceneOpenUrl) or at launch (SceneWillConnect).
/// </summary>
public static class IosIncoming
{
    public static bool OnSceneOpenUrl(UIScene scene, NSSet<UIOpenUrlContext> urlContexts)
    {
        _ = Receive(urlContexts.ToArray().Select(x => x.Url));
        return true;
    }

    public static void OnSceneWillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions connectionOptions)
    {
        if (connectionOptions.UrlContexts is { Count: > 0 } contexts)
            _ = Receive(contexts.ToArray().Select(x => x.Url));
    }

    static async Task Receive(IEnumerable<NSUrl> urls)
    {
        var accessed = new List<NSUrl>();
        var files = new List<(string Name, Stream Content)>();
        try
        {
            foreach (var url in urls.Where(x => x.IsFileUrl && x.Path != null))
            {
                // opened in place: the file stays where it is and is readable while access is held
                if (url.StartAccessingSecurityScopedResource())
                    accessed.Add(url);
                files.Add((url.LastPathComponent ?? "file", File.OpenRead(url.Path!)));
            }
            await IncomingFiles.AcceptAsync(files);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ShinyCommander] receiving files failed: {ex}");
        }
        finally
        {
            foreach (var url in accessed)
                url.StopAccessingSecurityScopedResource();
        }
    }
}
