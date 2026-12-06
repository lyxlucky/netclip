using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;

namespace NetClip.App.Services;

public static class AppIconFactory
{
    private static readonly Uri LogoLightIcoUri = new("avares://NetClip/Assets/netclip-logo.ico");
    private static readonly Uri LogoLightPngUri = new("avares://NetClip/Assets/netclip-logo.png");
    private static readonly Uri LogoDarkIcoUri = new("avares://NetClip/Assets/netclip-logo-dark.ico");
    private static readonly Uri LogoDarkPngUri = new("avares://NetClip/Assets/netclip-logo-dark.png");

    private static readonly ConcurrentDictionary<bool, Bitmap?> CachedLogoBitmaps = new();
    private static readonly ConcurrentDictionary<(TrayIconVisualState State, bool IsDark), WindowIcon> CachedTrayIcons = new();

    public static bool IsCurrentThemeDark() =>
        Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

    public static WindowIcon CreateWindowIcon() => CreateWindowIcon(IsCurrentThemeDark());

    public static WindowIcon CreateWindowIcon(bool isDark)
    {
        var icoUri = isDark ? LogoDarkIcoUri : LogoLightIcoUri;
        var pngUri = isDark ? LogoDarkPngUri : LogoLightPngUri;

        // Prefer multi-frame .ico on Windows for razor-sharp 16x16 / 20x20 / 24x24 taskbar & titlebar rendering
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var icoStream = AssetLoader.Open(icoUri);
                return new WindowIcon(icoStream);
            }
            catch
            {
                // Fall back to PNG asset below
            }
        }

        try
        {
            using var stream = AssetLoader.Open(pngUri);
            return new WindowIcon(stream);
        }
        catch
        {
            if (isDark)
            {
                return CreateWindowIcon(isDark: false);
            }

            return CreateFallbackBlankIcon();
        }
    }

    public static WindowIcon CreateTrayIcon(TrayIconVisualState state) =>
        CreateTrayIcon(state, IsCurrentThemeDark());

    public static WindowIcon CreateTrayIcon(TrayIconVisualState state, bool isDark)
    {
        return CachedTrayIcons.GetOrAdd((state, isDark), BuildTrayIconForState);
    }

    public static Bitmap? GetCachedLogoBitmap(bool isDark)
    {
        return CachedLogoBitmaps.GetOrAdd(isDark, static dark => LoadLogoBitmap(dark) ?? (dark ? LoadLogoBitmap(false) : null));
    }

    public static Bitmap? LoadLogoBitmap() => LoadLogoBitmap(IsCurrentThemeDark());

    public static Bitmap? LoadLogoBitmap(bool isDark)
    {
        try
        {
            using var stream = AssetLoader.Open(isDark ? LogoDarkPngUri : LogoLightPngUri);
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }

    private static WindowIcon BuildTrayIconForState((TrayIconVisualState State, bool IsDark) key)
    {
        var (state, isDark) = key;
        if (state == TrayIconVisualState.Listening)
        {
            return CreateWindowIcon(isDark);
        }

        try
        {
            using var logo = LoadLogoBitmap(isDark) ?? LoadLogoBitmap(isDark: false);
            if (logo is null)
            {
                return CreateWindowIcon(isDark);
            }

            var srcWidth = logo.PixelSize.Width;
            var srcHeight = logo.PixelSize.Height;
            var srcStride = srcWidth * 4;
            var srcPixels = new byte[srcStride * srcHeight];

            var pinnedSrc = GCHandle.Alloc(srcPixels, GCHandleType.Pinned);
            try
            {
                logo.CopyPixels(new PixelRect(0, 0, srcWidth, srcHeight), pinnedSrc.AddrOfPinnedObject(), srcPixels.Length, srcStride);
            }
            finally
            {
                pinnedSrc.Free();
            }

            const int targetSize = 32;
            var outPixels = RenderStateIconBgraPixels(srcPixels, srcWidth, srcHeight, state, targetSize);

            var wb = new WriteableBitmap(
                new PixelSize(targetSize, targetSize),
                new Vector(96, 96),
                PixelFormat.Bgra8888,
                AlphaFormat.Premul);
            using (var fb = wb.Lock())
            {
                Marshal.Copy(outPixels, 0, fb.Address, outPixels.Length);
            }

            using var ms = new MemoryStream();
            wb.Save(ms, PngBitmapEncoderOptions.Default);
            ms.Position = 0;
            return new WindowIcon(ms);
        }
        catch
        {
            return CreateWindowIcon(isDark);
        }
    }

    /// <summary>
    /// Pure BGRA8888 downsampler and status badge compositor for Paused / Warning tray icons.
    /// Exposed for deterministic headless unit testing.
    /// </summary>
    public static byte[] RenderStateIconBgraPixels(
        byte[] sourceBgra,
        int srcWidth,
        int srcHeight,
        TrayIconVisualState state,
        int targetSize = 32)
    {
        var dst = new byte[targetSize * targetSize * 4];
        if (srcWidth <= 0 || srcHeight <= 0 || sourceBgra.Length < srcWidth * srcHeight * 4)
        {
            return dst;
        }

        // 1. Box-filter downsample into targetSize x targetSize
        for (var y = 0; y < targetSize; y++)
        {
            var y0 = y * srcHeight / targetSize;
            var y1 = Math.Max(y0 + 1, (y + 1) * srcHeight / targetSize);
            for (var x = 0; x < targetSize; x++)
            {
                var x0 = x * srcWidth / targetSize;
                var x1 = Math.Max(x0 + 1, (x + 1) * srcWidth / targetSize);

                long sumB = 0, sumG = 0, sumR = 0, sumA = 0;
                var count = 0;
                for (var sy = y0; sy < y1; sy++)
                {
                    var rowOffset = sy * srcWidth * 4;
                    for (var sx = x0; sx < x1; sx++)
                    {
                        var idx = rowOffset + sx * 4;
                        sumB += sourceBgra[idx];
                        sumG += sourceBgra[idx + 1];
                        sumR += sourceBgra[idx + 2];
                        sumA += sourceBgra[idx + 3];
                        count++;
                    }
                }

                var b = (byte)(sumB / count);
                var g = (byte)(sumG / count);
                var r = (byte)(sumR / count);
                var a = (byte)(sumA / count);

                if (state == TrayIconVisualState.Paused)
                {
                    // Low-saturation grayscale dim for unmistakable paused recognition
                    var gray = (byte)Math.Clamp((int)Math.Round(0.299 * r + 0.587 * g + 0.114 * b), 0, 255);
                    r = (byte)(gray * 78 / 100);
                    g = (byte)(gray * 78 / 100);
                    b = (byte)(gray * 78 / 100);
                }

                var dstIdx = (y * targetSize + x) * 4;
                dst[dstIdx] = b;
                dst[dstIdx + 1] = g;
                dst[dstIdx + 2] = r;
                dst[dstIdx + 3] = a;
            }
        }

        if (state == TrayIconVisualState.Listening)
        {
            return dst;
        }

        // 2. Composite crisp bottom-right circular status badge with white halo rim
        var cx = targetSize * 0.72;
        var cy = targetSize * 0.72;
        var outerR = targetSize * 0.27;
        var innerR = targetSize * 0.22;

        // Paused: Amber (#D97706); Warning: Crimson-Red (#DC2626)
        var (badgeR, badgeG, badgeB) = state == TrayIconVisualState.Paused
            ? ((byte)0xD9, (byte)0x77, (byte)0x06)
            : ((byte)0xDC, (byte)0x26, (byte)0x26);

        for (var y = 0; y < targetSize; y++)
        {
            for (var x = 0; x < targetSize; x++)
            {
                var dx = x + 0.5 - cx;
                var dy = y + 0.5 - cy;
                var dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist > outerR)
                {
                    continue;
                }

                var dstIdx = (y * targetSize + x) * 4;
                if (dist <= innerR)
                {
                    var isGlyph = false;
                    if (state == TrayIconVisualState.Paused)
                    {
                        // Two vertical pause bars ||
                        var inBarY = Math.Abs(dy) <= innerR * 0.48;
                        var inLeftBar = dx >= -innerR * 0.38 && dx <= -innerR * 0.12;
                        var inRightBar = dx >= innerR * 0.12 && dx <= innerR * 0.38;
                        isGlyph = inBarY && (inLeftBar || inRightBar);
                    }
                    else
                    {
                        // Exclamation mark !
                        var inStem = Math.Abs(dx) <= innerR * 0.14 && dy >= -innerR * 0.52 && dy <= innerR * 0.14;
                        var inDot = Math.Abs(dx) <= innerR * 0.15 && dy >= innerR * 0.32 && dy <= innerR * 0.55;
                        isGlyph = inStem || inDot;
                    }

                    if (isGlyph)
                    {
                        dst[dstIdx] = 255;
                        dst[dstIdx + 1] = 255;
                        dst[dstIdx + 2] = 255;
                        dst[dstIdx + 3] = 255;
                    }
                    else
                    {
                        dst[dstIdx] = badgeB;
                        dst[dstIdx + 1] = badgeG;
                        dst[dstIdx + 2] = badgeR;
                        dst[dstIdx + 3] = 255;
                    }
                }
                else
                {
                    // Crisp white separator halo so badge stands out on both light & dark taskbars
                    dst[dstIdx] = 255;
                    dst[dstIdx + 1] = 255;
                    dst[dstIdx + 2] = 255;
                    dst[dstIdx + 3] = 255;
                }
            }
        }

        return dst;
    }

    private static WindowIcon CreateFallbackBlankIcon()
    {
        using var ms = new MemoryStream();
        var bmp = new WriteableBitmap(new PixelSize(16, 16), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        bmp.Save(ms, PngBitmapEncoderOptions.Default);
        ms.Position = 0;
        return new WindowIcon(ms);
    }
}
