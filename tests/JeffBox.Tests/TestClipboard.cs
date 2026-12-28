using System.Windows;
using System.Windows.Media.Imaging;
using TodoApp.Services;
using SystemClipboard = System.Windows.Clipboard;

namespace JeffBox.Tests;

internal static class TestClipboard
{
    static IDataObject? _data;
    static readonly string? Mode = Environment.GetEnvironmentVariable("JEFFBOX_TEST_REAL_CLIPBOARD");
    static bool RealDesktop
    {
        get
        {
            if (Mode == "isolated") IsolatedClipboard.VerifyStation();
            return Mode is "1" or "isolated";
        }
    }

    internal static void Initialize()
    {
        if (Mode == "isolated") IsolatedClipboard.Start();
        if (RealDesktop) return;
        AppClipboard.ReadOverride = () => _data;
        AppClipboard.ImageWriteOverride = SetImage;
        AppClipboard.WriteOverride = text => SetData(DataFormats.UnicodeText, text);
    }

    internal static void SetDataObject(IDataObject data)
    {
        if (RealDesktop) SystemClipboard.SetDataObject(data);
        else _data = data;
    }

    internal static void SetData(string format, object value)
    {
        if (RealDesktop) SystemClipboard.SetData(format, value);
        else _data = new DataObject(format, value);
    }

    internal static void SetImage(BitmapSource image)
    {
        if (RealDesktop) SystemClipboard.SetImage(image);
        else SetData(DataFormats.Bitmap, image);
    }

    internal static string GetText() => RealDesktop ? SystemClipboard.GetText()
        : _data?.GetData(DataFormats.UnicodeText) as string ?? "";

    internal static void Clear()
    {
        if (RealDesktop) SystemClipboard.Clear();
        else _data = null;
    }
}
