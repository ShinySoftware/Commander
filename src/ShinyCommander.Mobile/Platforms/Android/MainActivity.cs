using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;

namespace ShinyCommander;

[Activity(
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density
)]
// Share to ShinyCommander (one file or several) and Open with: the files are copied into Download/ShinyCommander
[IntentFilter([Intent.ActionSend], Categories = [Intent.CategoryDefault], DataMimeType = "*/*")]
[IntentFilter([Intent.ActionSendMultiple], Categories = [Intent.CategoryDefault], DataMimeType = "*/*")]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault], DataMimeType = "*/*", DataScheme = "content")]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        this.Receive(this.Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        this.Receive(intent);
    }

    void Receive(Intent? intent)
    {
        var uris = intent?.Action switch
        {
            Intent.ActionSend => Extras(intent).Take(1).ToList(),
            Intent.ActionSendMultiple => Extras(intent).ToList(),
            Intent.ActionView when intent.Data is { } data => [data],
            _ => []
        };
        if (uris.Count == 0 || this.ContentResolver is not { } resolver)
            return;

        var files = new List<(string Name, Stream Content)>();
        foreach (var uri in uris)
        {
            var stream = resolver.OpenInputStream(uri);
            if (stream != null)
                files.Add((DisplayName(resolver, uri), stream));
        }
        _ = IncomingFiles.AcceptAsync(files);
        // handled - a configuration change mustn't receive the same files again
        intent!.SetAction(null);
    }

    static IEnumerable<Android.Net.Uri> Extras(Intent intent)
    {
        if (Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu)
        {
            if (intent.GetParcelableArrayListExtra(Intent.ExtraStream, Java.Lang.Class.FromType(typeof(Android.Net.Uri))) is { } many)
                return many.Cast<Android.Net.Uri>();
            return intent.GetParcelableExtra(Intent.ExtraStream, Java.Lang.Class.FromType(typeof(Android.Net.Uri))) is Android.Net.Uri one ? [one] : [];
        }
#pragma warning disable CA1422 // the pre-33 overloads
        if (intent.GetParcelableArrayListExtra(Intent.ExtraStream) is { } list)
            return list.Cast<Android.Net.Uri>();
        return intent.GetParcelableExtra(Intent.ExtraStream) is Android.Net.Uri single ? [single] : [];
#pragma warning restore CA1422
    }

    // the name the sending app gives it (OpenableColumns.DisplayName), else the URI's last segment
    static string DisplayName(ContentResolver resolver, Android.Net.Uri uri)
    {
        using var cursor = resolver.Query(uri, [IOpenableColumns.DisplayName], null, null, null);
        if (cursor != null && cursor.MoveToFirst() && cursor.GetString(0) is { Length: > 0 } name)
            return name;
        return uri.LastPathSegment ?? "file";
    }
}
