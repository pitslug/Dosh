using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Budgeting.Tray;

/// <summary>
/// The icon in its three looks: running, upgrading (an amber dot) and stopped (a grey dot). The picture is the web
/// client's own icon from the server's <c>wwwroot</c>, or Windows' application icon when it is missing.
/// </summary>
internal sealed class TrayIcons : IDisposable
{
    public Icon Running { get; }
    public Icon Upgrading { get; }
    public Icon Stopped { get; }

    private readonly List<IntPtr> handles = [];

    public TrayIcons(string serverFolder)
    {
        using var picture = LoadPicture(Path.Combine(serverFolder, "wwwroot", "favicon-32.png"));
        Running = Make(picture, null);
        Upgrading = Make(picture, Color.FromArgb(0xE0, 0x9A, 0x1E));
        Stopped = Make(picture, Color.FromArgb(0x80, 0x80, 0x80));
    }

    private static Bitmap LoadPicture(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                using var file = new Bitmap(path);
                return new Bitmap(file, new Size(32, 32));
            }
        }
        catch (ArgumentException) { }
        catch (ExternalException) { }
        return SystemIcons.Application.ToBitmap();
    }

    private Icon Make(Bitmap picture, Color? dot)
    {
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(picture, 0, 0, 32, 32);
            if (dot is { } colour)
            {
                using var edge = new SolidBrush(Color.White);
                using var fill = new SolidBrush(colour);
                g.FillEllipse(edge, 16, 16, 16, 16);
                g.FillEllipse(fill, 18, 18, 12, 12);
            }
        }
        var handle = bitmap.GetHicon();
        handles.Add(handle);
        return Icon.FromHandle(handle);
    }

    public void Dispose()
    {
        Running.Dispose();
        Upgrading.Dispose();
        Stopped.Dispose();
        foreach (var handle in handles) DestroyIcon(handle);
        handles.Clear();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);
}
