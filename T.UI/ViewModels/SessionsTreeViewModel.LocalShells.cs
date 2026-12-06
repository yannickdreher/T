using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using T.Models;

namespace T.UI.ViewModels;

public partial class SessionsTreeViewModel
{
    /// <summary>
    /// Console programs installed on this computer, native architecture first. Local shells are a Windows
    /// feature: on other systems the list stays empty and nothing of it is shown.
    /// </summary>
    public ObservableCollection<LocalShellItem> LocalShells { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WelcomeHint))]
    private bool _hasLocalShells;

    /// <summary>The welcome screen's hint; it mentions local shells only where they are offered.</summary>
    public string WelcomeHint => HasLocalShells
        ? "Double-click a session in the sidebar to connect, create a new one, or open a shell on this computer."
        : "Double-click a session in the sidebar to connect, or create a new one.";

    /// <summary>
    /// T runs without administrator rights: "as administrator" opens an elevated window of its own.
    /// With those rights every tab is elevated already, so the separate entry is left out.
    /// </summary>
    public bool CanStartElevated => _localShells?.IsElevated != true;

    private async Task DetectLocalShellsAsync()
    {
        if (_localShells is null || !OperatingSystem.IsWindows()) return;
        try
        {
            foreach (var shell in await _localShells.DetectShellsAsync())
                AddLocalShell(shell);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Without the registry or the system folder there is simply no local shell to offer.
            Debug.WriteLine($"[SessionsTree] Detecting local shells failed: {ex.Message}");
        }
        HasLocalShells = LocalShells.Count > 0;

        // The buttons are usable before their icons arrive; a missing icon leaves the generic one.
        foreach (var item in LocalShells.SelectMany(shell => shell.Variants.Prepend(shell)))
        {
            try
            {
                if (await _localShells.GetIconAsync(item.Profile, LocalShellItem.IconPixelSize) is { } icon)
                    item.SetIcon(icon);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Debug.WriteLine($"[SessionsTree] Reading the icon of {item.Name} failed: {ex.Message}");
            }
        }
    }

    /// <summary>Adds a button for the shell, or an entry in the menu of its native version.</summary>
    private void AddLocalShell(LocalShellProfile profile)
    {
        var item = CreateItem(profile);
        if (LocalShells.FirstOrDefault(main => profile.IsVariantOf(main.Profile)) is { } owner)
            owner.AddVariant(item);
        else
            LocalShells.Add(item);
    }

    private LocalShellItem CreateItem(LocalShellProfile profile) =>
        new(profile, CanStartElevated, OpenLocalShellAsync, OpenLocalShellAsAdministratorAsync);

    /// <summary>Starts the local shell with administrator rights (UAC prompt, own window).</summary>
    private async Task OpenLocalShellAsAdministratorAsync(LocalShellProfile profile)
    {
        if (_localShells is null) return;
        if (_localShells.IsElevated)
        {
            await OpenLocalShellAsync(profile);
            return;
        }

        try
        {
            // Declining the UAC prompt is the user's answer, not an error.
            _localShells.StartElevated(profile);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            await ShowErrorAsync($"Starting {profile.Name} as administrator failed", ex.Message);
        }
    }

    private async Task OpenLocalShellAsync(LocalShellProfile profile)
    {
        // Same title as Windows Terminal gives an elevated tab.
        var name = _localShells?.IsElevated == true ? $"Administrator: {profile.Name}" : profile.Name;
        var session = new SshSession { Id = profile.Id, Name = name };
        var sessionVm = ActivatorUtilities.CreateInstance<SessionViewModel>(_serviceProvider, session);
        sessionVm.LocalShell = profile;
        AddTab(sessionVm);
        await sessionVm.ConnectAsync();
    }

    private void LoadLocalShellsDesignTimeData()
    {
        var version = new Version(5, 1, 26100, 1);
        AddLocalShell(new LocalShellProfile(LocalShellKind.WindowsPowerShell,
            @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", "", version, ShellArchitecture.X64, true));
        AddLocalShell(new LocalShellProfile(LocalShellKind.WindowsPowerShell,
            @"C:\Windows\SysWOW64\WindowsPowerShell\v1.0\powershell.exe", "", version, ShellArchitecture.X86, false));
        AddLocalShell(new LocalShellProfile(LocalShellKind.CommandPrompt,
            @"C:\Windows\System32\cmd.exe", "", new Version(10, 0, 26100, 1), ShellArchitecture.X64, true));
        AddLocalShell(new LocalShellProfile(LocalShellKind.GitBash,
            @"C:\Program Files\Git\bin\bash.exe", "--login -i", new Version(2, 56, 0, 4), ShellArchitecture.X64, true));
        HasLocalShells = true;
    }
}
