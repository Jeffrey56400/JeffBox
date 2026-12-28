using System.Collections.Specialized;
using System.Windows;
using System.Windows.Media.Imaging;

namespace TodoApp.Services;

/// <summary>Desktop clipboard boundary. Tests may supply a scoped WPF data object.</summary>
internal static class AppClipboard
{
    internal static Func<IDataObject?>? ReadOverride;
    internal static Action<string>? WriteOverride;

    public static IDataObject? GetDataObject() =>
        ReadOverride is { } read ? read() : Clipboard.GetDataObject();
    public static bool ContainsText() => ReadOverride == null ? Clipboard.ContainsText()
        : GetDataObject()?.GetDataPresent(DataFormats.UnicodeText) == true;
    public static bool ContainsFileDropList() => ReadOverride == null ? Clipboard.ContainsFileDropList()
        : GetDataObject()?.GetDataPresent(DataFormats.FileDrop) == true;
    public static StringCollection GetFileDropList()
    {
        if (ReadOverride == null) return Clipboard.GetFileDropList();
        var result = new StringCollection();
        if (GetDataObject()?.GetData(DataFormats.FileDrop) is string[] files) result.AddRange(files);
        return result;
    }

    public static bool ContainsImage() => ReadOverride == null ? Clipboard.ContainsImage()
        : GetDataObject()?.GetDataPresent(DataFormats.Bitmap) == true;
    public static BitmapSource? GetImage() => ReadOverride == null ? Clipboard.GetImage()
        : GetDataObject()?.GetData(DataFormats.Bitmap) as BitmapSource;
    internal static Action<BitmapSource>? ImageWriteOverride { get; set; }
    internal static void SetImage(BitmapSource image)
    {
        if (ImageWriteOverride is { } write) write(image);
        else Clipboard.SetImage(image);
    }
    public static void SetText(string text)
    {
        if (WriteOverride is { } write) write(text);
        else Clipboard.SetText(text);
    }

    public static void SetDataObject(string text, bool copy)
    {
        if (WriteOverride is { } write) write(text);
        else Clipboard.SetDataObject(text, copy);
    }
}
