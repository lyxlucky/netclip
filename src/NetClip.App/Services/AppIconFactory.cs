using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace NetClip.App.Services;

public static class AppIconFactory
{
    public static WindowIcon CreateWindowIcon()
    {
        const int size = 64;
        using var bitmap = new WriteableBitmap(
            new PixelSize(size, size),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);

        using (var fb = bitmap.Lock())
        {
            var pixels = new byte[size * size * 4];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var idx = (y * size + x) * 4;
                    var px = x + 0.5;
                    var py = y + 0.5;

                    if (InRoundedRect(px, py, 3, 3, 61, 61, 16))
                    {
                        // Apple System Blue Liquid Glass gradient (#0070EB -> #0058BC)
                        var t = (x + y) / 128.0;
                        var r = (byte)0;
                        var g = (byte)Math.Round(112 * (1 - t) + 88 * t);
                        var b = (byte)Math.Round(235 * (1 - t) + 188 * t);
                        byte a = 255;

                        // Subtle specular top rim sheen
                        if (py < 10 && InRoundedRect(px, py, 5, 5, 59, 59, 14))
                        {
                            r = (byte)Math.Min(255, r + 48);
                            g = (byte)Math.Min(255, g + 48);
                            b = (byte)Math.Min(255, b + 20);
                        }

                        var outerBoard = InRoundedRect(px, py, 16, 16, 48, 52, 5);
                        var innerBoard = InRoundedRect(px, py, 20, 20, 44, 48, 2.5);
                        var clipHead = InRoundedRect(px, py, 24, 11, 40, 20, 3.5);
                        var line1 = InRoundedRect(px, py, 24, 28, 40, 31.5, 1.5);
                        var line2 = InRoundedRect(px, py, 24, 35, 40, 38.5, 1.5);
                        var line3 = InRoundedRect(px, py, 24, 42, 34, 45.5, 1.5);

                        if (clipHead || (outerBoard && !innerBoard) || line1 || line2 || line3)
                        {
                            r = 248;
                            g = 250;
                            b = 252;
                        }

                        // BGRA premultiplied
                        pixels[idx] = b;
                        pixels[idx + 1] = g;
                        pixels[idx + 2] = r;
                        pixels[idx + 3] = a;
                    }
                }
            }

            Marshal.Copy(pixels, 0, fb.Address, pixels.Length);
        }

        using var ms = new MemoryStream();
        bitmap.Save(ms, PngBitmapEncoderOptions.Default);
        ms.Position = 0;
        return new WindowIcon(ms);
    }

    private static bool InRoundedRect(double x, double y, double x0, double y0, double x1, double y1, double radius)
    {
        var cx = Math.Clamp(x, x0 + radius, x1 - radius);
        var cy = Math.Clamp(y, y0 + radius, y1 - radius);
        var dx = x - cx;
        var dy = y - cy;
        return (dx * dx) + (dy * dy) <= radius * radius;
    }
}
