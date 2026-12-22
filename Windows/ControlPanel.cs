using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Plume;

/// <summary>
/// GX Control, à l'image d'Opera GX : limiteur de RAM (jauge), limiteur de réseau, Hot Tabs Killer,
/// limiteur de CPU, et réglages des onglets en arrière-plan.
/// </summary>
public class ControlPanel : DockPanel
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // Préréglages du limiteur de réseau (Ko/s), comme dans Opera GX
    static readonly (string Label, int KBps)[] NetworkPresets =
    {
        ("0.5 MB/s - 4 Mbps", 512),
        ("1 MB/s - 8 Mbps", 1024),
        ("2 MB/s - 16 Mbps", 2048),
        ("5 MB/s - 40 Mbps", 5120),
        ("10 MB/s - 80 Mbps", 10240),
        ("25 MB/s - 200 Mbps", 25600),
        ("50 MB/s - 400 Mbps", 51200),
    };

    readonly GxEngine _gx;
    readonly Action _reapply;
    readonly Action<BrowserTab> _free;
    readonly Action<BrowserTab> _close;

    /// <summary>Répartition de la mémoire : onglets, extensions, Plume et son moteur.</summary>
    readonly TextBlock _ramSplit = Ui.Text("", 12, "TextDim");
    readonly GxGauge _gauge = new() { Width = 250, Height = 250, HorizontalAlignment = HorizontalAlignment.Center };
    readonly TextBlock _down = Ui.Text("0.0 KB/s", 12, "TextDim", head: true);
    readonly TextBlock _up = Ui.Text("0.0 KB/s", 12, "TextDim", head: true);
    readonly TextBlock _cpuNow = Ui.Text("", 12, "TextDim", head: true);
    readonly StackPanel _tabList = new();
    readonly double _totalGb;
    string _lastKey = "";
    readonly List<(BrowserTab Tab, TextBlock Value)> _values = new();

    public ControlPanel(GxEngine gx, Action reapply, Action<BrowserTab> free, Action<BrowserTab> close)
    {
        _gx = gx;
        _reapply = reapply;
        _free = free;
        _close = close;
        var s = App.Settings;

        double total = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1024.0 / 1024 / 1024;
        _totalGb = total > 0 ? total : 16;
        _gauge.Max = Math.Max(2, Math.Ceiling(_totalGb / 2) * 2);

        var stack = new StackPanel { Margin = new Thickness(14, 12, 14, 12) };
        stack.Children.Add(RamCard());
        stack.Children.Add(NetworkCard());
        stack.Children.Add(HotTabsCard());
        stack.Children.Add(CpuCard());
        stack.Children.Add(BackgroundCard());

        Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack });

        _gx.Updated += OnUpdated;
        IsVisibleChanged += (_, _) =>
        {
            _gx.PanelVisible = IsVisible;
            _gx.Reconfigure();
            if (IsVisible) { _lastKey = ""; if (_gx.Last != null) OnUpdated(_gx.Last); }
        };
        RefreshGauge(0);
    }

    void Apply()
    {
        App.Settings.Save();
        _reapply();
        _gx.Reconfigure();
    }

    // ───────── Limiteur de RAM ─────────

    UIElement RamCard()
    {
        var s = App.Settings;
        var toggle = Gx.Toggle(s.RamLimiter, on => { s.RamLimiter = on; Apply(); RefreshGauge(_gx.Last?.Memory ?? 0); },
            "Activer le limiteur de RAM");
        var header = Gx.Header("Limiteur de RAM", "I_Ram",
            "Au-delà de la limite (hors extensions), Plume met les extensions inactives en veille, puis décharge les onglets cachés les plus lourds (ils se rechargent quand tu les rouvres).", toggle);

        _gauge.Margin = new Thickness(0, 18, 0, 10);

        var title = Gx.Label("Limite de mémoire (Go)");
        title.Margin = new Thickness(0, 8, 0, 0);
        double maxGb = Math.Max(1, Math.Floor(_totalGb * 2) / 2);
        var (slider, _) = Gx.ValueSlider(0.5, maxGb, 0.5, s.RamLimitMb / 1024.0,
            v => v.ToString("0.0", Inv),
            v => { s.RamLimitMb = (int)Math.Round(v * 1024); RefreshGauge(_gx.Last?.Memory ?? 0); },
            Apply);

        var hard = Gx.Toggle(s.RamHardLimit, on => { s.RamHardLimit = on; Apply(); });
        var hardTitle = Gx.Label("LIMITE MATÉRIELLE", 13.5);
        var hardRow = new Grid { Margin = new Thickness(0, 22, 0, 0) };
        hardRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hardRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hardRow.Children.Add(hardTitle);
        Grid.SetColumn(hard, 1);
        hardRow.Children.Add(hard);
        var hardHint = Ui.Text("Décharge aussi les onglets épinglés ou qui jouent du son, s'ils sont cachés depuis au moins 3 minutes.", 12, "TextDim");
        hardHint.TextWrapping = TextWrapping.Wrap;
        hardHint.TextTrimming = TextTrimming.None;
        hardHint.Margin = new Thickness(0, 4, 0, 0);

        _ramSplit.TextWrapping = TextWrapping.Wrap;
        _ramSplit.TextTrimming = TextTrimming.None;
        _ramSplit.TextAlignment = TextAlignment.Center;
        return Gx.Card(header, _gauge, _ramSplit, title, slider, hardRow, hardHint);
    }

    void RefreshGauge(long bytes)
    {
        _gauge.Value = bytes / 1024.0 / 1024 / 1024;
        _gauge.Limit = App.Settings.RamLimitMb / 1024.0;
        _gauge.Active = App.Settings.RamLimiter;
        _gauge.Refresh();
    }

    // ───────── Limiteur de réseau ─────────

    UIElement NetworkCard()
    {
        var s = App.Settings;
        var combo = new ComboBox { Margin = new Thickness(0, 16, 0, 0) };
        combo.SetResourceReference(StyleProperty, "GxCombo");
        foreach (var (label, _) in NetworkPresets) combo.Items.Add(label);
        int nearest = 0;
        for (int i = 0; i < NetworkPresets.Length; i++)
            if (Math.Abs(NetworkPresets[i].KBps - s.NetworkLimitKBps) < Math.Abs(NetworkPresets[nearest].KBps - s.NetworkLimitKBps)) nearest = i;
        combo.SelectedIndex = nearest;
        combo.IsEnabled = s.NetworkLimiter;
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex < 0) return;
            s.NetworkLimitKBps = NetworkPresets[combo.SelectedIndex].KBps;
            Apply();
        };

        var toggle = Gx.Toggle(s.NetworkLimiter, on =>
        {
            s.NetworkLimiter = on;
            if (on && combo.SelectedIndex >= 0) s.NetworkLimitKBps = NetworkPresets[combo.SelectedIndex].KBps;
            combo.IsEnabled = on;
            Apply();
        }, "Activer le limiteur de réseau");
        var header = Gx.Header("Limiteur de réseau", "I_Wifi",
            "Limite le débit des pages ouvertes dans Plume. Les gros téléchargements de fichiers peuvent y échapper. " +
            "Les chiffres affichés sont le trafic de tout l'ordinateur.", toggle);

        var columns = new Grid { Margin = new Thickness(0, 16, 0, 0) };
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var downCol = Metric("M 2,2 L 18,18 M 18,8 L 18,18 L 8,18", "Télécharger", _down);
        var upCol = Metric("M 2,18 L 18,2 M 8,2 L 18,2 L 18,12", "Envoyer", _up);
        Grid.SetColumn(upCol, 1);
        columns.Children.Add(downCol);
        columns.Children.Add(upCol);

        return Gx.Card(header, columns, combo);
    }

    static UIElement Metric(string arrow, string label, TextBlock value)
    {
        var path = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(arrow), StrokeThickness = 2, Width = 22, Height = 22, Stretch = Stretch.None,
            Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "TextDim");
        var texts = new StackPanel();
        texts.Children.Add(Gx.Label(label, 14));
        texts.Children.Add(value);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(path);
        row.Children.Add(texts);
        return row;
    }

    static string Rate(double bytesPerSecond)
    {
        double kb = bytesPerSecond / 1024;
        return kb >= 1024 ? (kb / 1024).ToString("0.0", Inv) + " MB/s" : kb.ToString("0.0", Inv) + " KB/s";
    }

    // ───────── Hot Tabs Killer ─────────

    UIElement HotTabsCard()
    {
        var s = App.Settings;
        var header = Gx.Header("Hot Tabs Killer", "I_Flame",
            "Les onglets qui utilisent le plus de processeur ou de mémoire. Survole un onglet pour le décharger ou le fermer.");

        var cpu = Segment("CPU", "I_Cpu", s.HotTabsSort != "ram");
        var ram = Segment("RAM", "I_Ram", s.HotTabsSort == "ram");
        cpu.Checked += (_, _) => { s.HotTabsSort = "cpu"; s.Save(); _lastKey = ""; if (_gx.Last != null) UpdateTabs(_gx.Last); };
        ram.Checked += (_, _) => { s.HotTabsSort = "ram"; s.Save(); _lastKey = ""; if (_gx.Last != null) UpdateTabs(_gx.Last); };
        var seg = new UniformGrid2(cpu, ram);
        var segFrame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Child = seg, Margin = new Thickness(0, 16, 0, 12) };
        segFrame.SetResourceReference(Border.BorderBrushProperty, "Border");
        segFrame.SetResourceReference(Border.BackgroundProperty, "BgDeep");

        var listFrame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = _tabList, Padding = new Thickness(0, 2, 0, 2) };
        listFrame.SetResourceReference(Border.BorderBrushProperty, "Border");
        listFrame.SetResourceReference(Border.BackgroundProperty, "BgDeep");

        return Gx.Card(header, segFrame, listFrame);
    }

    static RadioButton Segment(string text, string icon, bool on)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        var path = Ui.Icon(icon, "IcoSm");
        path.Margin = new Thickness(0, 0, 8, 0);
        content.Children.Add(path);
        content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var button = new RadioButton { Content = content, IsChecked = on, GroupName = "hottabs" };
        button.SetResourceReference(StyleProperty, "GxSegment");
        return button;
    }

    /// <summary>Deux colonnes de même largeur.</summary>
    sealed class UniformGrid2 : Grid
    {
        public UniformGrid2(UIElement a, UIElement b)
        {
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            SetColumn(b, 1);
            Children.Add(a);
            Children.Add(b);
        }
    }

    void UpdateTabs(GxSnapshot snap)
    {
        bool byRam = App.Settings.HotTabsSort == "ram";
        var top = (byRam ? snap.Tabs.OrderByDescending(t => t.Memory) : snap.Tabs.OrderByDescending(t => t.Cpu).ThenByDescending(t => t.Memory))
            .Take(8).ToList();
        string Value(TabUsage u) => byRam ? Ui.Size(u.Memory) : $"{u.Cpu:0} %";

        var key = (byRam ? "r" : "c") + string.Join("|", top.Select(t => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(t.Tab)));
        if (key == _lastKey)
        {
            foreach (var (tab, label) in _values)
            {
                var usage = top.FirstOrDefault(u => u.Tab == tab);
                if (usage != null) label.Text = Value(usage);
            }
            return;
        }

        _lastKey = key;
        _values.Clear();
        _tabList.Children.Clear();
        if (top.Count == 0)
        {
            var none = Ui.Text("Aucun onglet chargé.", 12.5, "TextDim");
            none.Margin = new Thickness(12, 10, 12, 10);
            _tabList.Children.Add(none);
            return;
        }

        foreach (var u in top)
        {
            var tab = u.Tab;
            var row = new Grid { Height = 38, Background = Brushes.Transparent };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            UIElement icon = tab.Favicon != null
                ? new Image { Source = tab.Favicon, Width = 16, Height = 16 }
                : Ui.Icon("I_Globe", "IcoSm");
            if (icon is FrameworkElement fe) { fe.Margin = new Thickness(12, 0, 10, 0); fe.VerticalAlignment = VerticalAlignment.Center; }

            var name = Ui.Text(HostOrTitle(tab), 13, "TextMain");
            name.ToolTip = tab.Title + "\n" + tab.Url;
            var value = Ui.Text(Value(u), 11.5, "TextDim");
            value.Margin = new Thickness(8, 0, 12, 0);
            _values.Add((tab, value));

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 6, 0) };
            var freeButton = Ui.IconButton("I_Eco", "Décharger l'onglet (libère sa mémoire)", (_, _) => { _free(tab); _lastKey = ""; }, 26);
            freeButton.IsEnabled = !tab.IsActive;
            actions.Children.Add(freeButton);
            actions.Children.Add(Ui.IconButton("I_Close", "Fermer l'onglet", (_, _) => { _close(tab); _lastKey = ""; }, 26));

            row.MouseEnter += (_, _) => { actions.Visibility = Visibility.Visible; row.SetResourceReference(Panel.BackgroundProperty, "GxListHover"); };
            row.MouseLeave += (_, _) => { actions.Visibility = Visibility.Collapsed; row.Background = Brushes.Transparent; };

            Grid.SetColumn(name, 1);
            Grid.SetColumn(value, 2);
            Grid.SetColumn(actions, 3);
            row.Children.Add(icon);
            row.Children.Add(name);
            row.Children.Add(value);
            row.Children.Add(actions);
            _tabList.Children.Add(row);
        }
    }

    static string HostOrTitle(BrowserTab tab)
    {
        if (Uri.TryCreate(tab.Url, UriKind.Absolute, out var u) && u.Host != "")
            return u.Host.StartsWith("www.") ? u.Host[4..] : u.Host;
        return tab.Title;
    }

    // ───────── Limiteur de CPU ─────────

    UIElement CpuCard()
    {
        var s = App.Settings;
        var toggle = Gx.Toggle(s.CpuLimiter, on => { s.CpuLimiter = on; Apply(); }, "Activer le limiteur de CPU");
        var header = Gx.Header("Limiteur CPU", "I_Cpu",
            "Plafonne le processeur que Plume et ses pages peuvent utiliser, pour laisser de la place aux jeux et aux autres applications.", toggle);
        var title = Gx.Label("Limite du processeur (%)");
        title.Margin = new Thickness(0, 16, 0, 0);
        var (slider, _) = Gx.ValueSlider(10, 100, 5, s.CpuLimitPercent, v => v.ToString("0", Inv),
            v => s.CpuLimitPercent = (int)v, Apply);
        _cpuNow.Margin = new Thickness(0, 10, 0, 0);
        return Gx.Card(header, title, slider, _cpuNow);
    }

    // ───────── Onglets en arrière-plan ─────────

    UIElement BackgroundCard()
    {
        var s = App.Settings;
        var header = Gx.Header("Onglets en arrière-plan", "I_Moon",
            "Les onglets que tu ne regardes pas consomment moins : mode économe, puis mise en veille.");
        var eco = Gx.Toggle(s.LowMemoryBackgroundTabs, on => { s.LowMemoryBackgroundTabs = on; Apply(); });
        eco.Content = Gx.Label("Mode économe (moins de mémoire)", 13, bold: false);
        eco.Margin = new Thickness(0, 16, 0, 0);
        var title = Gx.Label("Mise en veille après (minutes, 0 = jamais)");
        title.Margin = new Thickness(0, 16, 0, 0);
        var (slider, _) = Gx.ValueSlider(0, 30, 1, s.SuspendTabsAfterMinutes, v => v == 0 ? "jamais" : v.ToString("0", Inv),
            v => s.SuspendTabsAfterMinutes = (int)v, Apply);
        return Gx.Card(header, eco, title, slider);
    }

    // ───────── Mesures ─────────

    void OnUpdated(GxSnapshot snap)
    {
        if (!IsVisible) return;
        RefreshGauge(snap.Memory);
        _ramSplit.Text = $"Onglets {Ui.Size(snap.TabsMemory)} · Extensions {Ui.Size(snap.ExtensionsMemory)} · Plume et moteur {Ui.Size(Math.Max(0, snap.Memory - snap.TabsMemory - snap.ExtensionsMemory))}";
        _down.Text = Rate(snap.NetDown);
        _up.Text = Rate(snap.NetUp);
        var s = App.Settings;
        _cpuNow.Text = $"Utilisation actuelle : {snap.Cpu:0} %" + (s.CpuLimiter
            ? (snap.CappedProcesses > 0 ? $" · plafond appliqué à {snap.CappedProcesses} processus" : " · Windows a refusé le plafond pour l'instant")
            : "");
        UpdateTabs(snap);
    }
}
