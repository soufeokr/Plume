using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Plume;

/// <summary>Ce qu'on garde d'un onglet entre deux sessions, en plus de son adresse.</summary>
public class TabMeta
{
    public int Workspace { get; set; }
    public int Island { get; set; }
    public string? Emoji { get; set; }
}

/// <summary>
/// Onglets d'Opera GX : Workspaces (espaces de travail dans la barre latérale), Tab Islands (îlots d'onglets ouverts
/// depuis une même page), Tab Emojis, Split Screen (deux onglets côte à côte) et Tab Traces (derniers onglets vus).
/// </summary>
public partial class MainWindow
{
    StackPanel? _workspaceStrip;
    readonly Dictionary<int, BrowserTab> _lastByWorkspace = new();
    readonly HashSet<int> _collapsedIslands = new();
    readonly List<BrowserTab> _recentTabs = new();
    int _nextIsland = 1;
    (BrowserTab Left, BrowserTab Right)? _split;
    GridSplitter? _splitter;
    readonly HashSet<object> _focusHooked = new();

    static string MetaFile => Path.Combine(Settings.Folder, "session-meta.json");

    int ActiveWorkspace
    {
        get => Math.Clamp(App.Settings.ActiveWorkspace, 0, Math.Max(0, App.Settings.Workspaces.Count - 1));
        set { App.Settings.ActiveWorkspace = value; App.Settings.Save(); }
    }

    static readonly string[] Emojis =
    {
        "🏠", "🎮", "💼", "🎵", "🎬", "📚", "🛒", "💬", "⭐", "🔥", "💡", "🧪", "🎨", "✈️", "⚽", "🍕", "🐱", "🚀", "❤️", "📌",
    };

    // ───────── Workspaces ─────────

    void InitWorkspaces()
    {
        if (App.Settings.Workspaces.Count == 0) App.Settings.Workspaces = WorkspaceInfo.Defaults();
        _workspaceStrip = new StackPanel { Margin = new Thickness(0, 6, 0, 2) };
        DockPanel.SetDock(_workspaceStrip, Dock.Top);
        int at = Math.Max(0, TabPanel.Children.IndexOf(MusicButton));
        TabPanel.Children.Insert(at, _workspaceStrip);
        var line = new Border { Height = 1, Margin = new Thickness(10, 4, 10, 4) };
        line.SetResourceReference(Border.BackgroundProperty, "Border");
        DockPanel.SetDock(line, Dock.Top);
        TabPanel.Children.Insert(at + 1, line);
        RenderWorkspaces();
    }

    void RenderWorkspaces()
    {
        if (_workspaceStrip == null) return;
        _workspaceStrip.Children.Clear();
        var list = App.Settings.Workspaces;
        for (int i = 0; i < list.Count; i++)
        {
            int index = i;
            var ws = list[i];
            bool active = i == ActiveWorkspace;
            var emoji = new TextBlock
            {
                Text = ws.Icon, FontFamily = new FontFamily("Segoe UI Emoji"), FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Opacity = active ? 1 : 0.55,
            };
            var bar = new Border { Width = 3, Height = 18, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left,
                                   Margin = new Thickness(-6, 0, 0, 0), Visibility = active ? Visibility.Visible : Visibility.Hidden };
            bar.SetResourceReference(Border.BackgroundProperty, "Accent");
            var grid = new Grid();
            grid.Children.Add(bar);
            grid.Children.Add(emoji);
            int count = _tabs.Count(t => t.Workspace == i && !t.IsPinned);
            var button = new Button
            {
                Content = grid, Width = 36, Height = 34, HorizontalAlignment = HorizontalAlignment.Center,
                ToolTip = $"{ws.Name} ({count} onglet{(count > 1 ? "s" : "")})",
            };
            button.SetResourceReference(StyleProperty, "FlatButton");
            button.Click += (_, _) => SwitchWorkspace(index);
            button.ContextMenu = WorkspaceMenu(index);
            _workspaceStrip.Children.Add(button);
        }
        var add = Ui.IconButton("I_Plus", "Nouvel espace de travail", (_, _) => AddWorkspace(), 30);
        add.HorizontalAlignment = HorizontalAlignment.Center;
        add.Opacity = 0.7;
        _workspaceStrip.Children.Add(add);
    }

    ContextMenu WorkspaceMenu(int index)
    {
        var menu = new ContextMenu();
        menu.Items.Add(GxEntry("I_Sliders", "Renommer…", "", () =>
        {
            var ws = App.Settings.Workspaces[index];
            if (Prompt("Nom de l'espace de travail", ws.Name) is { Length: > 0 } name)
            {
                ws.Name = name.Length > 30 ? name[..30] : name;
                App.Settings.Save();
                RenderWorkspaces();
            }
        }));
        var icons = new MenuItem { Header = "Icône" };
        foreach (var e in Emojis)
        {
            var item = new MenuItem { Header = new TextBlock { Text = e, FontFamily = new FontFamily("Segoe UI Emoji"), FontSize = 15 } };
            item.Click += (_, _) => { App.Settings.Workspaces[index].Icon = e; App.Settings.Save(); RenderWorkspaces(); };
            icons.Items.Add(item);
        }
        menu.Items.Add(icons);
        var delete = GxEntry("I_Trash", "Supprimer (ses onglets vont dans le premier espace)", "", () => DeleteWorkspace(index));
        delete.IsEnabled = App.Settings.Workspaces.Count > 1;
        menu.Items.Add(delete);
        return menu;
    }

    void AddWorkspace()
    {
        var list = App.Settings.Workspaces;
        if (list.Count >= 10) return;
        list.Add(new WorkspaceInfo { Name = $"Espace {list.Count + 1}", Icon = Emojis[list.Count % Emojis.Length] });
        App.Settings.Save();
        SwitchWorkspace(list.Count - 1);
    }

    void DeleteWorkspace(int index)
    {
        var list = App.Settings.Workspaces;
        if (list.Count <= 1 || index >= list.Count) return;
        foreach (var t in _tabs)
        {
            if (t.Workspace == index) t.Workspace = 0;
            else if (t.Workspace > index) t.Workspace--;
        }
        list.RemoveAt(index);
        _lastByWorkspace.Clear();
        ActiveWorkspace = ActiveWorkspace == index ? 0 : ActiveWorkspace > index ? ActiveWorkspace - 1 : ActiveWorkspace;
        ApplyTabVisibility();
        RenderWorkspaces();
        if (_active != null && !IsTabShown(_active)) SelectAfterSwitch();
    }

    void SwitchWorkspace(int index)
    {
        if (index == ActiveWorkspace || index < 0 || index >= App.Settings.Workspaces.Count) return;
        if (_active != null) _lastByWorkspace[ActiveWorkspace] = _active;
        ActiveWorkspace = index;
        GxSounds.Play("TAB_SLASH");
        ApplyTabVisibility();
        RenderWorkspaces();
        SelectAfterSwitch();
    }

    void SelectAfterSwitch()
    {
        int ws = ActiveWorkspace;
        var target = _lastByWorkspace.TryGetValue(ws, out var last) && _tabs.Contains(last) && last.Workspace == ws ? last
            : _tabs.FirstOrDefault(t => t.Workspace == ws && !t.IsPinned);
        if (target != null) Select(target);
        else _ = NewTab(SpeedDialUrl());
    }

    /// <summary>Un onglet d'un autre espace est choisi (recherche dans les onglets…) : on passe dans son espace.</summary>
    void EnsureWorkspaceFor(BrowserTab tab)
    {
        if (tab.IsPinned || tab.Workspace == ActiveWorkspace || !App.Settings.ShowWorkspaces) return;
        if (_active != null) _lastByWorkspace[ActiveWorkspace] = _active;
        ActiveWorkspace = Math.Clamp(tab.Workspace, 0, App.Settings.Workspaces.Count - 1);
        ApplyTabVisibility();
        RenderWorkspaces();
    }

    // Espaces de travail masqués (réglage par défaut, comme GX) : tous les onglets restent visibles
    bool IsTabShown(BrowserTab t) => t.IsPinned || !App.Settings.ShowWorkspaces || t.Workspace == ActiveWorkspace;

    /// <summary>Onglets visibles : ceux de l'espace actif (et les épinglés) ; îlots repliés réduits à un onglet.</summary>
    void ApplyTabVisibility()
    {
        var firstOfIsland = new HashSet<int>();
        foreach (var t in _tabs)
        {
            bool show = IsTabShown(t);
            if (show && t.Island != 0 && _collapsedIslands.Contains(t.Island) && t != _active)
                show = firstOfIsland.Add(t.Island); // le premier onglet de l'îlot replié reste visible
            else if (show && t.Island != 0) firstOfIsland.Add(t.Island);
            t.Header.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // ───────── Tab Islands ─────────

    /// <summary>Une page ouvre un nouvel onglet (lien target=_blank…) : il rejoint l'îlot de la page, juste après lui.</summary>
    async Task OpenRequestedWindowFrom(BrowserTab opener, string url, bool background, bool isPrivate)
    {
        int? index = null;
        if (_tabs.Contains(opener) && !opener.IsPinned)
        {
            int i = _tabs.IndexOf(opener);
            while (i + 1 < _tabs.Count && opener.Island != 0 && _tabs[i + 1].Island == opener.Island) i++;
            index = i + 1;
        }
        var popup = await NewTab(url, activate: !background, isPrivate: isPrivate, index: index, opener: opener);
        if (App.Settings.TabIslands && _tabs.Contains(opener) && !opener.IsPinned && opener.IsPrivate == popup.IsPrivate)
        {
            if (opener.Island == 0) opener.Island = _nextIsland++;
            popup.Island = opener.Island;
            popup.Workspace = opener.Workspace;
            ApplyTabVisibility();
        }
    }

    void ToggleIsland(int island)
    {
        if (!_collapsedIslands.Remove(island)) _collapsedIslands.Add(island);
        ApplyTabVisibility();
    }

    void CleanIslands()
    {
        foreach (var group in _tabs.Where(t => t.Island != 0).GroupBy(t => t.Island).ToList())
            if (group.Count() < 2)
            {
                foreach (var t in group) t.Island = 0;
                _collapsedIslands.Remove(group.Key);
            }
    }

    // ───────── Split Screen ─────────

    void StartSplit(BrowserTab other)
    {
        if (_active == null || other == _active) return;
        _split = (_active, other);
        foreach (var t in new[] { _active, other })
            if (_focusHooked.Add(t.WebView))
            {
                var tab = t;
                t.WebView.GotFocus += (_, _) =>
                {
                    if (_split is { } s && (s.Left == tab || s.Right == tab) && _active != tab)
                    {
                        _active = tab;
                        UpdateToolbar();
                    }
                };
            }
        Select(_active);
    }

    void EndSplit()
    {
        _split = null;
        if (_active != null) Select(_active);
        else ApplySplit(null);
    }

    /// <summary>Affiche les deux onglets côte à côte si l'onglet choisi fait partie de l'écran partagé.</summary>
    void ApplySplit(BrowserTab? active)
    {
        bool on = _split is { } s && active != null && (s.Left == active || s.Right == active) &&
                  _tabs.Contains(s.Left) && _tabs.Contains(s.Right);
        if (!on)
        {
            if (WebHost.ColumnDefinitions.Count > 0)
            {
                WebHost.ColumnDefinitions.Clear();
                if (_splitter != null) WebHost.Children.Remove(_splitter);
                foreach (UIElement child in WebHost.Children) Grid.SetColumn(child, 0);
            }
            return;
        }
        var (left, right) = _split!.Value;
        if (WebHost.ColumnDefinitions.Count == 0)
        {
            WebHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 200 });
            WebHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            WebHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 200 });
            _splitter ??= new GridSplitter { Width = 6, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeBehavior = GridResizeBehavior.PreviousAndNext, Cursor = Cursors.SizeWE };
            _splitter.SetResourceReference(BackgroundProperty, "Accent");
            Grid.SetColumn(_splitter, 1);
            WebHost.Children.Add(_splitter);
        }
        foreach (UIElement child in WebHost.Children)
            if (child != _splitter) Grid.SetColumn(child, 0);
        Grid.SetColumn(left.WebView, 0);
        Grid.SetColumn(right.WebView, 2);
        var partner = active == left ? right : left;
        partner.SetActive(true);
    }

    // ───────── Tab Traces ─────────

    void UpdateTraces(BrowserTab selected)
    {
        _recentTabs.Remove(selected);
        _recentTabs.Insert(0, selected);
        _recentTabs.RemoveAll(t => !_tabs.Contains(t));
        if (_recentTabs.Count > 6) _recentTabs.RemoveRange(6, _recentTabs.Count - 6);
        foreach (var t in _tabs)
        {
            int rank = _recentTabs.IndexOf(t);
            t.Trace = App.Settings.TabTraces && rank > 0 ? rank : 0;
        }
    }

    // ───────── Raccordement aux onglets (appelé par MainWindow.xaml.cs et MainWindow.Tabs.cs) ─────────

    /// <summary>Après le choix d'un onglet : espace, écran partagé, traces.</summary>
    void AfterSelect(BrowserTab tab)
    {
        ApplySplit(tab);
        UpdateTraces(tab);
        if (tab.Island != 0 && _collapsedIslands.Contains(tab.Island)) ApplyTabVisibility();
    }

    /// <summary>Un onglet est fermé : écran partagé, îlots ; renvoie l'onglet à afficher ensuite.</summary>
    BrowserTab? NextAfterClose(BrowserTab closed, int index)
    {
        if (_split is { } s && (s.Left == closed || s.Right == closed))
        {
            _split = null;
            ApplySplit(null);
        }
        _recentTabs.Remove(closed);
        CleanIslands();
        // Le plus récent onglet vu du même espace, sinon le voisin du même espace
        var recent = _recentTabs.FirstOrDefault(t => t != closed && _tabs.Contains(t) && IsTabShown(t));
        if (recent != null) return recent;
        var same = _tabs.Where(IsTabShown).ToList();
        if (same.Count == 0) return null;
        return same.OrderBy(t => Math.Abs(_tabs.IndexOf(t) - index)).First();
    }

    void FillGxTabMenu(ContextMenu menu, BrowserTab tab)
    {
        menu.Items.Add(new Separator());

        // Écran partagé
        if (_split is { } s && (s.Left == tab || s.Right == tab))
            menu.Items.Add(GxEntry("I_Close", "Fermer l'écran partagé", "", EndSplit));
        else if (_active != null && tab != _active && !tab.IsPinned)
            menu.Items.Add(GxEntry("I_Max", "Écran partagé avec l'onglet affiché", "", () => StartSplit(tab)));

        // Espaces de travail
        if (App.Settings.Workspaces.Count > 1 && !tab.IsPinned)
        {
            var move = new MenuItem { Header = "Déplacer vers l'espace" };
            for (int i = 0; i < App.Settings.Workspaces.Count; i++)
            {
                if (i == tab.Workspace) continue;
                int target = i;
                var ws = App.Settings.Workspaces[i];
                var item = new MenuItem { Header = ws.Icon + "  " + ws.Name };
                item.Click += (_, _) =>
                {
                    tab.Workspace = target;
                    tab.Island = 0;
                    CleanIslands();
                    ApplyTabVisibility();
                    RenderWorkspaces();
                    if (tab == _active) SelectAfterSwitchFrom(tab);
                };
                move.Items.Add(item);
            }
            menu.Items.Add(move);
        }

        // Îlots
        if (tab.Island != 0)
        {
            int island = tab.Island;
            var islandMenu = new MenuItem { Header = "Îlot d'onglets" };
            var fold = new MenuItem { Header = _collapsedIslands.Contains(island) ? "Déplier l'îlot" : "Replier l'îlot" };
            fold.Click += (_, _) => ToggleIsland(island);
            var leave = new MenuItem { Header = "Retirer de l'îlot" };
            leave.Click += (_, _) => { tab.Island = 0; CleanIslands(); ApplyTabVisibility(); };
            var close = new MenuItem { Header = "Fermer l'îlot" };
            close.Click += (_, _) => { foreach (var t in _tabs.Where(t => t.Island == island && !t.IsPinned).ToList()) CloseTab(t); };
            islandMenu.Items.Add(fold);
            islandMenu.Items.Add(leave);
            islandMenu.Items.Add(close);
            menu.Items.Add(islandMenu);
        }
        else if (_active != null && tab != _active && !tab.IsPinned && !_active.IsPinned)
            menu.Items.Add(GxEntry("I_Plus", "Grouper avec l'onglet affiché (îlot)", "", () =>
            {
                if (_active.Island == 0) _active.Island = _nextIsland++;
                tab.Island = _active.Island;
                tab.Workspace = _active.Workspace;
                MoveTab(tab, _tabs.IndexOf(_active) + (_tabs.IndexOf(tab) > _tabs.IndexOf(_active) ? 1 : 0));
                ApplyTabVisibility();
            }));

        // Émoji
        var emoji = new MenuItem { Header = "Émoji de l'onglet" };
        foreach (var e in Emojis)
        {
            var item = new MenuItem { Header = new TextBlock { Text = e, FontFamily = new FontFamily("Segoe UI Emoji"), FontSize = 15 } };
            item.Click += (_, _) => tab.Emoji = e;
            emoji.Items.Add(item);
        }
        var none = new MenuItem { Header = "Aucun (icône du site)", IsEnabled = tab.Emoji != null };
        none.Click += (_, _) => tab.Emoji = null;
        emoji.Items.Add(new Separator());
        emoji.Items.Add(none);
        menu.Items.Add(emoji);
    }

    void SelectAfterSwitchFrom(BrowserTab moved)
    {
        var next = _tabs.FirstOrDefault(t => t != moved && IsTabShown(t));
        if (next != null) Select(next);
        else _ = NewTab(SpeedDialUrl());
    }

    // ───────── Session ─────────

    void SaveTabMeta(List<BrowserTab> saved)
    {
        try
        {
            var meta = saved.Select(t => new TabMeta { Workspace = t.Workspace, Island = t.Island, Emoji = t.Emoji }).ToList();
            File.WriteAllText(MetaFile, JsonSerializer.Serialize(meta));
        }
        catch { }
    }

    /// <summary>Remet espace, îlot et émoji aux onglets restaurés (dans l'ordre de la session).</summary>
    void RestoreTabMeta()
    {
        List<TabMeta>? meta = null;
        try { if (File.Exists(MetaFile)) meta = JsonSerializer.Deserialize<List<TabMeta>>(File.ReadAllText(MetaFile)); } catch { }
        if (meta != null)
            for (int i = 0; i < Math.Min(meta.Count, _tabs.Count); i++)
            {
                var t = _tabs[i];
                t.Workspace = Math.Clamp(meta[i].Workspace, 0, Math.Max(0, App.Settings.Workspaces.Count - 1));
                if (meta[i].Island != 0) t.Island = meta[i].Island;
                t.Emoji = meta[i].Emoji;
            }
        _nextIsland = _tabs.Count == 0 ? 1 : Math.Max(1, _tabs.Max(t => t.Island) + 1);
        CleanIslands();
        ApplyTabVisibility();
        RenderWorkspaces();
        var shown = _tabs.FirstOrDefault(t => IsTabShown(t) && !t.IsPinned) ?? _tabs.FirstOrDefault(IsTabShown);
        if (shown != null && (_active == null || !IsTabShown(_active))) Select(shown);
    }

    /// <summary>Petite fenêtre de saisie (renommer un espace…).</summary>
    string? Prompt(string title, string initial)
    {
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 8, 0, 12), Padding = new Thickness(6, 4, 6, 4), FontSize = 13 };
        var ok = Ui.TextButton("OK", "AccentButton", (_, _) => { });
        ok.IsDefault = true;
        ok.Height = 30;
        ok.Width = 90;
        ok.HorizontalAlignment = HorizontalAlignment.Right;
        var stack = new StackPanel { Margin = new Thickness(16) };
        stack.Children.Add(Ui.Text(title, 13));
        stack.Children.Add(box);
        stack.Children.Add(ok);
        var win = new Window
        {
            Owner = this, Title = title, Content = stack, SizeToContent = SizeToContent.Height, Width = 340,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
        };
        win.SetResourceReference(BackgroundProperty, "BgPanel");
        win.SetResourceReference(ForegroundProperty, "TextMain");
        ok.Click += (_, _) => win.DialogResult = true;
        win.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return win.ShowDialog() == true ? box.Text.Trim() : null;
    }
}
