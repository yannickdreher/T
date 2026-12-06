using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using T.Models;

namespace T.Services;

/// <summary>Reads the icon Explorer shows for a program, as pixels the UI can turn into an image.</summary>
[SupportedOSPlatform("windows")]
internal static partial class ShellIconExtractor
{
    private const uint DibRgbColors = 0;

    /// <summary>The program's first icon at <paramref name="size"/> pixels, or null when it has none.</summary>
    public static unsafe ShellIcon? Extract(string executablePath, int size)
    {
        // Only the large icon is asked for; the shell picks the closest size the file contains and scales it.
        if (SHDefExtractIconW(executablePath, 0, 0, out var icon, IntPtr.Zero, (uint)size) != 0 || icon == IntPtr.Zero)
            return null;
        try
        {
            if (!GetIconInfo(icon, out var info)) return null;
            try
            {
                // A monochrome icon has no colour bitmap; no shell of ours ships one.
                if (info.Color == IntPtr.Zero) return null;
                Bitmap bitmap;
                if (GetObjectW(info.Color, sizeof(Bitmap), &bitmap) == 0) return null;
                var width = bitmap.Width;
                var height = Math.Abs(bitmap.Height);

                var pixels = ReadPixels(info.Color, width, height);
                if (pixels is null) return null;
                if (!HasAlpha(pixels) && ReadPixels(info.Mask, width, height) is { } mask)
                {
                    // Icons without an alpha channel mark their transparent pixels in the mask (white = transparent).
                    for (var i = 3; i < pixels.Length; i += 4)
                        pixels[i] = mask[i - 1] == 0 ? (byte)255 : (byte)0;
                }
                return new ShellIcon(width, height, pixels);
            }
            finally
            {
                DeleteObject(info.Color);
                DeleteObject(info.Mask);
            }
        }
        finally
        {
            DestroyIcon(icon);
        }
    }

    private static unsafe byte[]? ReadPixels(IntPtr bitmap, int width, int height)
    {
        if (bitmap == IntPtr.Zero) return null;
        var header = new BitmapInfoHeader
        {
            Size = (uint)sizeof(BitmapInfoHeader),
            Width = width,
            Height = -height, // negative: rows top to bottom
            Planes = 1,
            BitCount = 32
        };
        var pixels = new byte[width * height * 4];
        var dc = CreateCompatibleDC(IntPtr.Zero);
        try
        {
            fixed (byte* bits = pixels)
                return GetDIBits(dc, bitmap, 0, (uint)height, bits, &header, DibRgbColors) == height ? pixels : null;
        }
        finally
        {
            DeleteDC(dc);
        }
    }

    private static bool HasAlpha(byte[] pixels)
    {
        for (var i = 3; i < pixels.Length; i += 4)
            if (pixels[i] != 0) return true;
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public int IsIcon;
        public uint HotspotX;
        public uint HotspotY;
        public IntPtr Mask;
        public IntPtr Color;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bitmap
    {
        public int Type;
        public int Width;
        public int Height;
        public int WidthBytes;
        public ushort Planes;
        public ushort BitsPixel;
        public IntPtr Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHDefExtractIconW(string iconFile, int index, uint flags, out IntPtr large, IntPtr small, uint iconSize);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetIconInfo(IntPtr icon, out IconInfo info);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(IntPtr icon);

    [LibraryImport("gdi32.dll")]
    private static unsafe partial int GetObjectW(IntPtr handle, int size, void* buffer);

    [LibraryImport("gdi32.dll")]
    private static partial IntPtr CreateCompatibleDC(IntPtr dc);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(IntPtr dc);

    [LibraryImport("gdi32.dll")]
    private static unsafe partial int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte* bits, BitmapInfoHeader* info, uint usage);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(IntPtr handle);
}
