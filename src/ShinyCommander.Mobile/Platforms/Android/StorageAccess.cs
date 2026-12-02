using Android.Content;
using Android.Provider;

namespace ShinyCommander;

/// <summary>
/// All files access (MANAGE_EXTERNAL_STORAGE): with it, shared storage is ordinary paths, so the panes, copy, move,
/// archives and the share server work on it exactly as on desktop. Google Play allows it for file managers.
/// </summary>
public static class StorageAccess
{
    public static bool IsGranted => Android.OS.Environment.IsExternalStorageManager;

    /// <summary>The system screen where the user turns it on for this app.</summary>
    public static void OpenSettings()
    {
        var intent = new Intent(Settings.ActionManageAppAllFilesAccessPermission, Android.Net.Uri.Parse("package:" + AppInfo.PackageName));
        intent.AddFlags(ActivityFlags.NewTask);
        Platform.AppContext.StartActivity(intent);
    }
}
