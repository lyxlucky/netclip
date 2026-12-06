using SkiaSharp;

namespace NetClip.TestKit.Builders;

/// <summary>
/// Generates valid, transparent, or intentionally malformed PNG byte payloads in memory via SkiaSharp.
/// </summary>
public static class TestPngFactory
{
    public static byte[] CreateSolidPng(int width = 16, int height = 16, SKColor? color = null)
    {
        var fill = color ?? new SKColor(0x0D, 0x94, 0x88, 0xFF);
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        bitmap.Erase(fill);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public static byte[] CreateTransparentPng(int width = 16, int height = 16)
    {
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        bitmap.Erase(new SKColor(0, 0, 0, 0));
        bitmap.SetPixel(0, 0, new SKColor(255, 64, 32, 128));
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public static byte[] CreateCorruptedBytes() => [0x89, 0x50, 0x4E, 0x47, 0x00, 0xDE, 0xAD, 0xBE, 0xEF];

    public static string WritePngToFile(string directory, string fileName, int width = 32, int height = 32, SKColor? color = null)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, fileName);
        File.WriteAllBytes(path, CreateSolidPng(width, height, color));
        return path;
    }
}
