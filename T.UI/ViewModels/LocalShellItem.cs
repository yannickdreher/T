using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using T.Models;

namespace T.UI.ViewModels;

/// <summary>An installed local shell as offered on the welcome screen and in the "+" menu of the tab strip.</summary>
public sealed partial class LocalShellItem(
    LocalShellProfile profile,
    bool canStartElevated,
    Func<LocalShellProfile, Task> open,
    Func<LocalShellProfile, Task> openAsAdministrator) : ObservableObject
{
    /// <summary>Pixel size the icon is read at: sharp at 200 % scaling for its 16px display size.</summary>
    public const int IconPixelSize = 32;

    public LocalShellProfile Profile { get; } = profile;
    public string Name => Profile.Name;

    /// <summary>The same shell for other architectures (x86), offered in this shell's menu instead of as buttons.</summary>
    public IReadOnlyList<LocalShellItem> Variants => _variants;
    private readonly List<LocalShellItem> _variants = [];

    /// <summary>
    /// "Run as administrator" is offered: the shell needs such rights at times, and T runs without them
    /// (with them every tab is elevated already).
    /// </summary>
    public bool CanRunAsAdministrator => canStartElevated && Profile.CanRunAsAdministrator;

    /// <summary>The button has a drop-down: a menu with only "Open in a new tab" would repeat the button.</summary>
    public bool HasMenu => CanRunAsAdministrator || _variants.Count > 0;

    public void AddVariant(LocalShellItem variant)
    {
        _variants.Add(variant);
        OnPropertyChanged(nameof(HasMenu));
    }

    /// <summary>Full version and path, so two installations can be told apart.</summary>
    public string ToolTip => $"{Profile.Description}\n{Profile.ExecutablePath}";

    /// <summary>The program's own icon, as in Explorer and Windows Terminal; null until loaded or when it has none.</summary>
    [ObservableProperty] private Bitmap? _icon;

    /// <summary>Shows <paramref name="icon"/> as <see cref="Icon"/>.</summary>
    public void SetIcon(ShellIcon icon)
    {
        var bitmap = new WriteableBitmap(new PixelSize(icon.Width, icon.Height), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using (var buffer = bitmap.Lock())
        {
            for (var row = 0; row < icon.Height; row++)
                System.Runtime.InteropServices.Marshal.Copy(icon.Pixels, row * icon.Width * 4,
                    buffer.Address + row * buffer.RowBytes, icon.Width * 4);
        }
        Icon = bitmap;
    }

    /// <summary>Opens the shell in a new tab.</summary>
    [RelayCommand]
    private Task Open() => open(Profile);

    /// <summary>Starts the shell with administrator rights.</summary>
    [RelayCommand]
    private Task OpenAsAdministrator() => openAsAdministrator(Profile);
}
