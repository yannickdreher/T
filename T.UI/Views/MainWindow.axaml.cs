using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Windowing;
using T.Abstractions;
using T.Models;
using T.UI.Services;
using T.UI.ViewModels;

namespace T.UI.Views;

public partial class MainWindow : FAAppWindow
{
    private readonly ISettingsService? _settingsService;
    private bool _closeConfirmed;

    public MainWindow()
    {
        InitializeComponent();

        TitleBar.ExtendsContentIntoTitleBar = true;
        TitleBar.Height = 32;

        SessionTabs.TabCloseRequested += OnTabCloseRequested;
        SessionTabs.AddTabButtonClick += OnAddTabButtonClick;
        SessionTabs.AddHandler(ContextRequestedEvent, OnTabContextRequested);
        SessionTabs.AddHandler(PointerReleasedEvent, OnTabPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);

        // Tunnel: Ctrl+Tab switches tabs before the terminal sees the key.
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
    }

    public MainWindow(MainWindowViewModel viewModel, ISettingsService settingsService) : this()
    {
        DataContext = viewModel;
        _settingsService = settingsService;
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.IsTerminalListCollapsed))
                ApplyTerminalListWidth(viewModel.IsTerminalListCollapsed);
        };
        Closing += OnClosing;
        Opened += async (_, _) => await viewModel.SessionsTree.RestoreLastSessionsAsync();
    }

    private SessionsTreeViewModel? Sessions => (DataContext as MainWindowViewModel)?.SessionsTree;

    // Width of the profile list before it was collapsed (the splitter may have changed it).
    private GridLength _terminalListWidth = new(300);

    /// <summary>The list sits in a fixed-width column; hiding its content alone would leave the gap.</summary>
    private void ApplyTerminalListWidth(bool collapsed)
    {
        var column = Workspace.ColumnDefinitions[1];
        if (collapsed)
        {
            _terminalListWidth = column.Width;
            column.Width = new GridLength(0);
        }
        else
        {
            column.Width = _terminalListWidth;
        }
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || _closeConfirmed)
            return;

        var tree = vm.SessionsTree;
        var connected = tree.OpenSessions.Count(s => s.IsConnected || s.IsReconnecting);

        if (connected > 0 && _settingsService?.Current.General.ConfirmOnClose == true)
        {
            // Closing is async (dialog), so cancel now and close again after confirmation.
            e.Cancel = true;
            if (!await DialogService.ConfirmAsync(this, "Quit",
                    $"{connected} session(s) are still connected. Close all connections and quit?", "Quit"))
                return;
        }

        _closeConfirmed = true;
        tree.RememberOpenSessions();
        tree.CloseAllSessions();

        if (e.Cancel)
            Close();
    }

    // ── Session tabs ─────────────────────────────────────────────────────

    private void OnTabCloseRequested(FATabView sender, FATabViewTabCloseRequestedEventArgs args)
    {
        if (args.Item is SessionViewModel session)
            Sessions?.CloseSessionCommand.Execute(session);
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab && e.KeyModifiers.HasFlag(KeyModifiers.Control) && Sessions is { } sessions)
        {
            sessions.ActivateAdjacentSession(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
            e.Handled = true;
        }
    }

    /// <summary>Middle click on a tab closes it (like browsers).</summary>
    private void OnTabPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Middle) return;
        if (TabAt(e.Source)?.DataContext is SessionViewModel session)
        {
            Sessions?.CloseSessionCommand.Execute(session);
            e.Handled = true;
        }
    }

    private void OnTabContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var tab = TabAt(e.Source);
        if (tab?.DataContext is not SessionViewModel session || Sessions is not { } sessions) return;

        int index = sessions.OpenSessions.IndexOf(session);
        var menu = new ContextMenu
        {
            ItemsSource = new List<Control>
            {
                // Asks before it drops a live connection.
                new MenuItem
                {
                    Header = session.IsLocal ? "Restart" : "Reconnect",
                    Icon = MenuIcon("arrow_clockwise_regular"),
                    Command = session.ReconnectCommand,
                    IsEnabled = !session.IsBusy
                },
                new Separator(),
                new MenuItem { Header = "Copy all output", Icon = MenuIcon("copy_regular"), Command = session.CopyOutputCommand },
                // Local only: nothing is sent to the host.
                new MenuItem { Header = "Clear screen and scrollback", Icon = MenuIcon("delete_regular"), Command = session.ClearOutputCommand },
                new Separator(),
                new MenuItem
                {
                    Header = "Duplicate tab",
                    Icon = MenuIcon("add_regular"),
                    Command = sessions.DuplicateSessionCommand,
                    CommandParameter = session
                },
                new Separator(),
                new MenuItem { Header = "Close tab", Icon = MenuIcon("dismiss_regular"), Command = sessions.CloseSessionCommand, CommandParameter = session },
                new MenuItem
                {
                    Header = "Close other tabs",
                    Command = sessions.CloseOtherSessionsCommand,
                    CommandParameter = session,
                    IsEnabled = sessions.OpenSessions.Count > 1
                },
                new MenuItem
                {
                    Header = "Close tabs to the right",
                    Command = sessions.CloseSessionsToTheRightCommand,
                    CommandParameter = session,
                    IsEnabled = index >= 0 && index < sessions.OpenSessions.Count - 1
                }
            }
        };

        tab.ContextMenu = menu;
        menu.Open(tab);
        e.Handled = true;
    }

    /// <summary>"+" button: menu of all saved sessions (grouped by folder) to open in a new tab.</summary>
    private void OnAddTabButtonClick(FATabView sender, EventArgs args)
    {
        if (Sessions is not { } sessions) return;

        var items = new List<Control>
        {
            new MenuItem { Header = "New terminal profile…", Icon = MenuIcon("plug_connected_add_regular"), Command = sessions.NewSessionCommand },
            new Separator()
        };
        if (sessions.HasLocalShells)
        {
            items.AddRange(sessions.LocalShells.Select(shell => OpenShellItem(shell, shell.Name)));
            var variants = sessions.LocalShells.SelectMany(shell => shell.Variants).ToList();
            if (variants.Count > 0)
            {
                items.Add(new MenuItem
                {
                    Header = "Other versions",
                    Icon = MenuIcon("window_console_regular"),
                    ItemsSource = variants.Select(shell => OpenShellItem(shell, shell.Name)).ToList()
                });
            }
            var elevated = sessions.LocalShells.Concat(variants).Where(shell => shell.CanRunAsAdministrator).ToList();
            if (elevated.Count > 0)
            {
                items.Add(new MenuItem
                {
                    Header = "Run as administrator",
                    Icon = MenuIcon("shield_regular"),
                    ItemsSource = elevated.Select(shell => new MenuItem
                    {
                        Header = shell.Name,
                        Icon = LocalShellIcon(shell),
                        Command = shell.OpenAsAdministratorCommand,
                        [ToolTip.TipProperty] = shell.ToolTip
                    }).ToList()
                });
            }
            items.Add(new Separator());
        }
        items.AddRange(BuildSessionItems(sessions, parentFolderId: null));
        if (sessions.Sessions.Count == 0)
            items.Add(new MenuItem { Header = "No saved sessions", IsEnabled = false });

        var flyout = new MenuFlyout { ItemsSource = items, Placement = PlacementMode.BottomEdgeAlignedLeft };
        var anchor = sender.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "AddButton") ?? (Control)sender;
        flyout.ShowAt(anchor);
    }

    private static IEnumerable<Control> BuildSessionItems(SessionsTreeViewModel sessions, string? parentFolderId)
    {
        foreach (var folder in sessions.Folders.Where(f => f.ParentId == parentFolderId).OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var children = BuildSessionItems(sessions, folder.Id).ToList();
            if (children.Count == 0) continue;
            yield return new MenuItem { Header = folder.Name, Icon = FolderIcon(), ItemsSource = children };
        }

        foreach (var session in sessions.Sessions.Where(s => s.FolderId == parentFolderId).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
            yield return SessionItem(sessions, session);
    }

    private static MenuItem SessionItem(SessionsTreeViewModel sessions, SshSession session)
    {
        var header = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 12 };
        header.Children.Add(new TextBlock { Text = session.Name });
        var address = new TextBlock { Text = session.Address, Opacity = 0.6 };
        header.Children.Add(address);

        return new MenuItem
        {
            Header = header,
            Icon = MenuIcon("window_console_regular"),
            Command = sessions.ConnectToCommand,
            CommandParameter = session
        };
    }

    private static FATabViewItem? TabAt(object? source) =>
        (source as Visual)?.FindAncestorOfType<FATabViewItem>(includeSelf: true);

    private static PathIcon? MenuIcon(string key) =>
        Application.Current?.TryGetResource(key, null, out var geometry) == true && geometry is Geometry g
            ? new PathIcon { Data = g, Width = 14, Height = 14 }
            : null;

    /// <summary>Drop-down of a shell button on the welcome screen: the shell and its other architectures.</summary>
    /// <remarks>
    /// Built before it is opened: a menu flyout without items does not open at all, so filling it in
    /// its Opening event leaves the arrow dead. The shells and their variants are known by then.
    /// </remarks>
    private void OnLocalShellButtonLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not SplitButton { DataContext: LocalShellItem shell } button) return;

        var flyout = new MenuFlyout { ItemsSource = LocalShellMenu(shell), Placement = PlacementMode.BottomEdgeAlignedLeft };
        // Again on every opening: the program icons are read after the buttons appeared.
        flyout.Opening += (_, _) => flyout.ItemsSource = LocalShellMenu(shell);
        button.Flyout = flyout;
    }

    private static List<Control> LocalShellMenu(LocalShellItem shell)
    {

        var items = new List<Control> { OpenShellItem(shell, "Open in a new tab") };
        if (shell.CanRunAsAdministrator) items.Add(AdministratorItem(shell, "Run as administrator"));
        foreach (var variant in shell.Variants)
        {
            var architecture = variant.Profile.ArchitectureName;
            items.Add(new Separator());
            items.Add(OpenShellItem(variant, $"Open {architecture} version in a new tab"));
            if (variant.CanRunAsAdministrator) items.Add(AdministratorItem(variant, $"Run {architecture} version as administrator"));
        }
        return items;
    }

    private static MenuItem OpenShellItem(LocalShellItem shell, string header) => new()
    {
        Header = header,
        Icon = LocalShellIcon(shell),
        Command = shell.OpenCommand,
        [ToolTip.TipProperty] = shell.ToolTip
    };

    private static MenuItem AdministratorItem(LocalShellItem shell, string header) => new()
    {
        Header = header,
        Icon = MenuIcon("shield_regular"),
        Command = shell.OpenAsAdministratorCommand,
        [ToolTip.TipProperty] = shell.ToolTip
    };

    private static Control? LocalShellIcon(LocalShellItem shell) =>
        shell.Icon is { } icon ? new Image { Source = icon, Width = 16, Height = 16 } : MenuIcon("window_console_regular");

    private static Image FolderIcon() => new() { Source = FileIcons.GetFolder(16), Width = 16, Height = 16 };
}
