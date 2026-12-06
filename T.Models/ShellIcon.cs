namespace T.Models;

/// <summary>
/// The icon of a program as pixels: rows top to bottom, 4 bytes per pixel in the order blue, green,
/// red, alpha, with alpha not premultiplied.
/// </summary>
public sealed record ShellIcon(int Width, int Height, byte[] Pixels);
