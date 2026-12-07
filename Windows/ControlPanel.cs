using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;

namespace Plume;

/// <summary>GX Control : limiteurs de mémoire, processeur et réseau, et liste des onglets gourmands.</summary>
public class ControlPanel : DockPanel
{
    readonly GxEngine _gx;
    readonly Action _reapply;
    readonly Action<BrowserTab> _free;
    readonly Action<BrowserTab> _close;

    readonly TextBlock _ramValue = Ui.Text("–", 13, "TextMain", head: true);
    readonly TextBlock _cpuValue = Ui.Text("–", 13, "TextMain", head: true);
    readonly TextBlock _netValue = Ui.Text("–", 13, "TextMain", head: true);
    readonly System.Windows.Controls.ProgressBar _ramBar = NewBar();
    readonly System.Windows.Controls.ProgressBar _cpuBar = NewBar();
    readonly System.Windows.Controls.ProgressBar _netBar = NewBar();
    readonly TextBlock _cpuNote = new();
    readonly StackPanel _tabList = new();
    string _lastKey = "";
    readonly List<(BrowserTab Tab, TextBlock Mem)> _memLabels = new();

    public ControlPanel(GxEngine gx, Action reapply, Action<BrowserTab> free, Action<BrowserTab> close)
    {
        _gx = gx;
        _reapply = reapply;
        _free = free;
        _close = close;

        var s = App.Settings;
        var stack = new StackPanel { Margin = new Thickness(14, 12, 14, 12) };

        // ───── Mémoire ─────
        stack.Children.Add(Section("Limiteur de RAM", "I_Ram", _ramValue, _ramBar,
            Ui.Switch("Activer le limiteur", s.RamLimiter, on => { s.RamLimiter = on; Apply(); }),
            SliderRow(512, 8192, 256, s.RamLimitMb, v => $"{v:0} Mo", v => s.RamLimitMb = (int)v),
            "Au-delà de cette limite, Plume décharge l'onglet caché le plus ancien (jamais celui qui joue du son)."));

        // ───── Processeur ─────
        _cpuNote.SetResourceReference(FrameworkElement.StyleProperty, "Hint");
        stack.Children.Add(Section("Limiteur de processeur", "I_Cpu", _cpuValue, _cpuBar,
            Ui.Switch("Activer le limiteur", s.CpuLimiter, on => { s.CpuLimiter = on; Apply(); }),
            SliderRow(10, 100, 5, s.CpuLimitPercent, v => $"{v:0} %", v => s.CpuLimitPercent = (int)v),
            "Plafonne le processeur que le navigateur peut utiliser.", _cpuNote));

        // ───── Réseau ─────
        stack.Children.Add(Section("Limiteur de réseau", "I_Network", _netValue, _netBar,
            Ui.Switch("Activer le limiteur", s.NetworkLimiter, on => { s.NetworkLimiter = on; Apply(); }),
            SliderRow(100, 10000, 100, s.NetworkLimitKBps, v => $"{v:0} Ko/s", v => s.NetworkLimitKBps = (int)v),
            "Limite le débit des pages. Les gros téléchargements de fichiers peuvent y échapper."));

        // ───── Onglets en arrière-plan ─────
        var bg = new StackPanel();
        bg.Children.Add(Ui.Text("ONGLETS EN ARRIÈRE-PLAN", 11, "TextDim", head: true, weight: FontWeights.SemiBold));
        bg.Children.Add(Ui.Switch("Mode économe (moins de mémoire)", s.LowMemoryBackgroundTabs,
            on => { s.LowMemoryBackgroundTabs = on; Apply(); }));
        var sleepLabel = Ui.Text("", 12, "TextDim");
        bg.Children.Add(SliderRow(0, 30, 1, s.SuspendTabsAfterMinutes,
            v => v == 0 ? "Veille : jamais" : $"Veille après {v:0} min", v => s.SuspendTabsAfterMinutes = (int)v));
        stack.Children.Add(Ui.Card(bg));

        // ───── Hot Tabs Killer ─────
        var hot = new StackPanel();
        hot.Children.Add(Ui.Text("ONGLETS LES PLUS GOURMANDS", 11, "TextDim", head: true, weight: FontWeights.SemiBold));
        _tabList.Margin = new Thickness(0, 8, 0, 0);
        hot.Children.Add(_tabList);
        stack.Children.Add(Ui.Card(hot));

        Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack });

        _gx.Updated += OnUpdated;
        IsVisibleChanged += (_, _) =>
        {
            _gx.PanelVisible = IsVisible;
            _gx.Reconfigure();
        };
    }

    static System.Windows.Controls.ProgressBar NewBar()
    {
        var bar = new System.Windows.Controls.ProgressBar { Maximum = 1, Margin = new Thickness(0, 8, 0, 4) };
        bar.SetResourceReference(FrameworkElement.StyleProperty, "GxProgress");
        return bar;
    }

    void Apply()
    {
        App.Settings.Save();
        _reapply();
        _gx.Reconfigure();
    }

    static UIElement SliderRow(double min, double max, double step, double value,
                               Func<double, string> format, Action<double> assign)
    {
        var label = Ui.Text(format(value), 12, "TextDim");
        var slider = new Slider
        {
            Minimum = min, Maximum = max, TickFrequency = step, IsSnapToTickEnabled = true,
            Value = Math.Clamp(value, min, max), Margin = new Thickness(0, 2, 0, 0),
        };
        slider.ValueChanged += (_, e) => { label.Text = format(e.NewValue); assign(e.NewValue); };
        // On enregistre et on applique quand on relâche le curseur
        slider.PreviewMouseLeftButtonUp += (_, _) =>
        {
            App.Settings.Save();
            if (Application.Current.MainWindow is MainWindow w) w.ReapplyGxSettings();
        };

        var panel = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        panel.Children.Add(label);
        panel.Children.Add(slider);
        return panel;
    }

    UIElement Section(string title, string iconKey, TextBlock value, System.Windows.Controls.ProgressBar bar,
                      CheckBox toggle, UIElement slider, string hint, TextBlock? extra = null)
    {
        var icon = Ui.Icon(iconKey, "IcoSm");
        icon.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Accent");
        icon.Margin = new Thickness(0, 0, 8, 0);

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(icon);
        left.Children.Add(Ui.Text(title.ToUpperInvariant(), 11, "TextDim", head: true, weight: FontWeights.SemiBold));
        Grid.SetColumn(value, 1);
        head.Children.Add(left);
        head.Children.Add(value);

        var panel = new StackPanel();
        panel.Children.Add(head);
        panel.Children.Add(bar);
        panel.Children.Add(toggle);
        panel.Children.Add(slider);
        var h = new TextBlock { Text = hint };
        h.SetResourceReference(FrameworkElement.StyleProperty, "Hint");
        panel.Children.Add(h);
        if (extra != null) panel.Children.Add(extra);
        return Ui.Card(panel);
    }

    void OnUpdated(GxSnapshot snap)
    {
        if (!IsVisible) return;
        var s = App.Settings;

        _ramValue.Text = Ui.Size(snap.Memory);
        double ramRef = s.RamLimiter ? s.RamLimitMb * 1024.0 * 1024.0
                                     : GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        _ramBar.Value = ramRef > 0 ? Math.Min(1, snap.Memory / ramRef) : 0;

        _cpuValue.Text = $"{snap.Cpu:0} %";
        _cpuBar.Value = Math.Min(1, snap.Cpu / (s.CpuLimiter ? s.CpuLimitPercent : 100.0));
        _cpuNote.Text = s.CpuLimiter
            ? (snap.CappedProcesses > 0
                ? $"Plafond appliqué à {snap.CappedProcesses} processus."
                : "Plafond non appliqué : Windows a refusé pour ces processus.")
            : "";
        _cpuNote.Visibility = s.CpuLimiter ? Visibility.Visible : Visibility.Collapsed;

        _netValue.Text = "↓ " + Ui.Speed(snap.NetDown) + "   ↑ " + Ui.Speed(snap.NetUp);
        double netRef = s.NetworkLimiter ? s.NetworkLimitKBps * 1024.0 : 10 * 1024 * 1024.0;
        _netBar.Value = Math.Min(1, snap.NetDown / netRef);

        UpdateTabs(snap);
    }

    void UpdateTabs(GxSnapshot snap)
    {
        var top = snap.Tabs.Take(6).ToList();
        var key = string.Join("|", top.Select(t => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(t.Tab)));
        if (key == _lastKey)
        {
            // Même liste : on met seulement à jour les chiffres (les boutons restent cliquables)
            foreach (var (tab, label) in _memLabels)
            {
                var usage = top.FirstOrDefault(u => u.Tab == tab);
                if (usage != null) label.Text = Ui.Size(usage.Memory);
            }
            return;
        }

        _lastKey = key;
        _memLabels.Clear();
        _tabList.Children.Clear();
        if (top.Count == 0)
        {
            _tabList.Children.Add(Ui.Text("Aucun onglet chargé.", 12, "TextDim"));
            return;
        }

        foreach (var u in top)
        {
            var tab = u.Tab;
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var name = Ui.Text(tab.Title, 12.5, "TextMain");
            name.ToolTip = tab.Url;
            var mem = Ui.Text(Ui.Size(u.Memory), 12, "TextDim");
            mem.Margin = new Thickness(8, 0, 6, 0);
            _memLabels.Add((tab, mem));

            var free = Ui.IconButton("I_Eco", "Décharger l'onglet (libère sa mémoire)", (_, _) => { _free(tab); _lastKey = ""; }, 26);
            var close = Ui.IconButton("I_Close", "Fermer l'onglet", (_, _) => { _close(tab); _lastKey = ""; }, 26);
            free.IsEnabled = !tab.IsActive;

            Grid.SetColumn(mem, 1);
            Grid.SetColumn(free, 2);
            Grid.SetColumn(close, 3);
            row.Children.Add(name);
            row.Children.Add(mem);
            row.Children.Add(free);
            row.Children.Add(close);
            _tabList.Children.Add(row);
        }
    }
}
