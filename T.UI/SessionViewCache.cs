using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Microsoft.Extensions.DependencyInjection;
using T.UI.ViewModels;
using T.UI.Views.Components;

namespace T.UI;

/// <summary>
/// Resolves and caches a single <see cref="SessionView"/> per <see cref="SessionViewModel"/> for
/// <see cref="SessionPanesView"/>, so a terminal (scrollback and parser state) survives tab switches
/// and moves between panes. Cached views are evicted when the owning session is disposed.
/// </summary>
/// <remarks>
/// As a data template it deliberately builds an empty control: FATabView hands the selected session to
/// its own content presenter in some situations (adding or selecting a tab), even though the tab items
/// have no content. Giving it the cached view would take that view from its pane (the control "already
/// has a visual parent"); not matching would let <see cref="ViewLocator"/> build a second terminal.
/// </remarks>
public class SessionViewCache : IDataTemplate
{
    private readonly Dictionary<SessionViewModel, SessionView> _cache = [];

    public Control? Build(object? param) => param is SessionViewModel ? new Panel() : null;

    /// <summary>The one view of <paramref name="vm"/>; only the pane that shows the session may host it.</summary>
    public SessionView GetView(SessionViewModel vm)
    {
        if (_cache.TryGetValue(vm, out var cached))
            return cached;

        var services = ((App)Application.Current!).Services;
        var view = services.GetRequiredService<SessionView>();
        view.DataContext = vm;

        _cache[vm] = view;
        vm.Disposed += OnSessionDisposed;
        return view;
    }

    private void OnSessionDisposed(SessionViewModel vm)
    {
        vm.Disposed -= OnSessionDisposed;
        _cache.Remove(vm);
    }

    public bool Match(object? data) => data is SessionViewModel;
}
