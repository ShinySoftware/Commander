using Microsoft.Maui.Handlers;

namespace ShinyCommander;

/// <summary>
/// An Entry with ClassId "Borderless" drops the platform's own box (iOS's rounded rect, Android's underline), for a field
/// that sits inside a drawn search pill.
/// </summary>
public static class BorderlessEntry
{
    public const string ClassId = "Borderless";

    public static void Register() => EntryHandler.Mapper.AppendToMapping(nameof(BorderlessEntry), Map);

    static void Map(IEntryHandler handler, IEntry entry)
    {
        if (entry is not Entry { ClassId: ClassId })
            return;
#if IOS
        handler.PlatformView.BorderStyle = UIKit.UITextBorderStyle.None;
#elif ANDROID
        handler.PlatformView.Background = null;
#endif
    }
}
