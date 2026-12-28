using Microsoft.Maui.LifecycleEvents;
#if DEBUG
using Microsoft.Maui.DevFlow.Agent;
#endif

namespace ShinyCommander;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        // folders picked with Add Folder (iOS) - resolved and opened before anything lists the places
        FolderBookmarks.Load();

        var builder = MauiApp.CreateBuilder();
        // registered before UseShinyCommander, which adds the desktop ones only when nothing else is there
#if IOS
        // the keychain group the File Provider extension shares
        builder.Services.AddSingleton<ISecretStore, KeychainSecretStore>();
#else
        builder.Services.AddSingleton<ISecretStore, MobileSecretStore>();
#endif
#if IOS
        builder.Services.AddSingleton<ITrashService, IosTrashService>();
#endif
        builder
            .UseMauiApp<App>()
            .UseShinyCommander();

#if IOS
        // files opened in ShinyCommander from other apps
        builder.ConfigureLifecycleEvents(events => events.AddiOS(ios => ios
            .SceneOpenUrl(IosIncoming.OnSceneOpenUrl)
            .SceneWillConnect(IosIncoming.OnSceneWillConnect)));
#endif

#if DEBUG
        builder.AddMauiDevFlowAgent();
#endif

        BorderlessEntry.Register();
        builder.Services.AddSingleton<BackgroundJobs>();
        var app = builder.Build();
        // follows the job queue from the start
        app.Services.GetRequiredService<BackgroundJobs>();
        // the system's file picker lists the saved connections: Android's DocumentsProvider, iOS's File Provider
        var connections = app.Services.GetRequiredService<RemoteConnections>();
        connections.Changed += OnConnectionsChanged;
#if FILE_PROVIDER
        _ = FileProviderDomains.PublishAsync(connections.All);
#endif
        return app;
    }

    static void OnConnectionsChanged(object? sender, EventArgs e)
    {
#if ANDROID
        ConnectionsDocumentsProvider.NotifyRootsChanged();
#elif FILE_PROVIDER
        if (sender is RemoteConnections connections)
            _ = FileProviderDomains.PublishAsync(connections.All);
#endif
    }

}
