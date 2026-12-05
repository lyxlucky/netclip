using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace NetClip.App.Services;

public static class AppIconFactory
{
    private static readonly Uri LogoPngUri = new("avares://NetClip/Assets/netclip-logo.png");

    public static WindowIcon CreateWindowIcon()
    {
        try
        {
            using var stream = AssetLoader.Open(LogoPngUri);
            return new WindowIcon(stream);
        }
        catch
        {
            // Safe fallback in headless unit test environments
            using var ms = new MemoryStream();
            var bmp = new WriteableBitmap(new Avalonia.PixelSize(16, 16), new Avalonia.Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            bmp.Save(ms, PngBitmapEncoderOptions.Default);
            ms.Position = 0;
            return new WindowIcon(ms);
        }
    }

    public static Bitmap? LoadLogoBitmap()
    {
        try
        {
            using var stream = AssetLoader.Open(LogoPngUri);
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }
}
