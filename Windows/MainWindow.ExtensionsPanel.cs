using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Plume;

/// <summary>
/// Petite fenêtre « Extensions » du bouton puzzle, comme dans Chrome / Opera : extensions classées selon leur accès
/// au site ouvert (« Accès total », « Aucun accès nécessaire »), épingle pour les mettre dans la barre d'outils,
/// menu ⋮ (options, désactiver, supprimer) et « Gérer les extensions » en bas.
/// </summary>
public partial class MainWindow
{
    Popup? _extPanel;
    readonly List<Button> _pinnedButtons = new();

    void ShowExtensionsPanel()
    {
        if (_extButton == null) return;
        if (_extPanel is { IsOpen: true }) { _extPanel.IsOpen = false; return; }

        var url = _active?.Url ?? "";
        var all = ChromeExtensions.Installed.Where(e => e.Enabled).ToList();
        var full = all.Where(e => HasSiteAccess(e, url)).ToList();
        var none = all.Except(full).ToList();

        var stack = new StackPanel();
        // En-tête : titre + croix
        var head = new DockPanel { Margin = new Thickness(16, 12, 8, 6) };
        var close = PanelIconButton("M6,6 L18,18 M18,6 L6,18", "Fermer");
        close.Click += (_, _) => { if (_extPanel != null) _extPanel.IsOpen = false; };
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        var title = new TextBlock { Text = "Extensions", FontSize = 17, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
        head.Children.Add(title);
        stack.Children.Add(head);

        var list = new StackPanel();
        if (full.Count > 0) AddSection(list, "Accès total", "Ces extensions peuvent voir et modifier des informations sur ce site.", full);
        if (none.Count > 0) AddSection(list, "Aucun accès nécessaire", "Ces extensions n'ont pas besoin de voir ni de modifier des informations sur ce site.", none);
        if (all.Count == 0)
        {
            var empty = new TextBlock { Text = "Aucune extension activée.", Margin = new Thickness(16, 8, 16, 12) };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
            list.Children.Add(empty);
        }
        stack.Children.Add(new ScrollViewer { Content = list, MaxHeight = 430, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        // Pied : Gérer les extensions
        var sep = new Border { Height = 1, Margin = new Thickness(0, 4, 0, 0) };
        sep.SetResourceReference(Border.BackgroundProperty, "Border");
        stack.Children.Add(sep);
        var manage = PanelRow();
        manage.Margin = new Thickness(4, 4, 4, 0);
        var mi = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 3, 0, 3) };
        var gear = new Path { Data = (Geometry)FindResource("G_Settings"), Width = 18, Height = 18, Stretch = Stretch.Uniform, StrokeThickness = 1.5, Margin = new Thickness(0, 0, 14, 0) };
        gear.SetResourceReference(Shape.StrokeProperty, "TextMain");
        mi.Children.Add(gear);
        var mt = new TextBlock { Text = "Gérer les extensions", VerticalAlignment = VerticalAlignment.Center };
        mt.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
        mi.Children.Add(mt);
        manage.Content = mi;
        manage.Click += (_, _) => { if (_extPanel != null) _extPanel.IsOpen = false; OpenExtensionsPage(); };
        stack.Children.Add(manage);

        var card = new Border { Child = stack, Width = 360, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(0, 0, 0, 4) };
        card.SetResourceReference(Border.BackgroundProperty, "BgPanel");
        card.SetResourceReference(Border.BorderBrushProperty, "Border");
        card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.45 };
        Ui.PopupFont(card);

        _extPanel = new Popup
        {
            Child = new Border { Child = card, Padding = new Thickness(8) },
            AllowsTransparency = true, PlacementTarget = _extButton, Placement = PlacementMode.Custom,
            StaysOpen = false, PopupAnimation = PopupAnimation.Fade,
        };
        // Aligné à droite sous le bouton, comme Chrome
        _extPanel.CustomPopupPlacementCallback = (size, target, _) => new[]
        {
            new CustomPopupPlacement(new Point(target.Width - size.Width + 8, target.Height - 4), PopupPrimaryAxis.Horizontal),
        };
        _extPanel.IsOpen = true;
    }

    void AddSection(StackPanel list, string title, string text, List<ChromeExtension> exts)
    {
        var t = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(16, 10, 16, 2) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
        list.Children.Add(t);
        var d = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(16, 0, 16, 6) };
        d.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        list.Children.Add(d);
        foreach (var e in exts.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)) list.Children.Add(ExtensionRow(e));
    }

    UIElement ExtensionRow(ChromeExtension e)
    {
        var row = new Grid { Margin = new Thickness(4, 0, 4, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var main = PanelRow();
        var content = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 1, 0, 1) };
        content.Children.Add(ExtIcon(e, 20));
        var badge = ExtensionHost.Badge(e.Id);
        var name = new TextBlock { Text = e.Name, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = badge != "" ? 175 : 215, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
        content.Children.Add(name);
        if (badge != "")
        {
            var b = new Border { CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            b.SetResourceReference(Border.BackgroundProperty, "Accent");
            var bt = new TextBlock { Text = badge, FontSize = 10.5 };
            bt.SetResourceReference(TextBlock.ForegroundProperty, "OnAccent");
            b.Child = bt;
            content.Children.Add(b);
        }
        main.Content = content;
        main.ToolTip = e.Name;
        main.IsEnabled = ExtensionHost.ActionEnabled(e.Id);
        main.Click += (_, _) => { if (_extPanel != null) _extPanel.IsOpen = false; ExtensionHost.OpenAction(e, PinnedButtonFor(e.Id) ?? _extButton!); };
        row.Children.Add(main);

        bool pinned = App.Settings.PinnedExtensions.Contains(e.Id);
        var pin = PanelIconButton(pinned
            ? "M9,3 H15 L14,9 L17,12 V13.5 H7 V12 L10,9 Z M12,13.5 V21"
            : "M9,3 H15 L14,9 L17,12 V13.5 H7 V12 L10,9 Z M12,13.5 V21 M4,4 L20,20", pinned ? "Retirer de la barre d'outils" : "Épingler dans la barre d'outils");
        if (pinned && pin.Content is Path pp) pp.SetResourceReference(Shape.StrokeProperty, "Accent");
        pin.Click += (_, _) =>
        {
            if (!App.Settings.PinnedExtensions.Remove(e.Id)) App.Settings.PinnedExtensions.Add(e.Id);
            try { App.Settings.Save(); } catch { }
            RefreshPinnedExtensions();
            if (_extPanel != null) _extPanel.IsOpen = false;
            ShowExtensionsPanel();
        };
        Grid.SetColumn(pin, 1);
        row.Children.Add(pin);

        var more = PanelIconButton("M12,5.5 v0.1 M12,12 v0.1 M12,18.5 v0.1", "Plus d'actions");
        if (more.Content is Path mp) mp.StrokeThickness = 3;
        more.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = more, Placement = PlacementMode.Bottom };
            if (e.Options != null)
            {
                var opt = new MenuItem { Header = "Options" };
                opt.Click += (_, _) => { if (_extPanel != null) _extPanel.IsOpen = false; ExtensionHost.OpenOptions(e); };
                menu.Items.Add(opt);
            }
            var pinItem = new MenuItem { Header = pinned ? "Retirer de la barre d'outils" : "Épingler" };
            pinItem.Click += (_, _) => { if (!App.Settings.PinnedExtensions.Remove(e.Id)) App.Settings.PinnedExtensions.Add(e.Id); try { App.Settings.Save(); } catch { } RefreshPinnedExtensions(); };
            menu.Items.Add(pinItem);
            var off = new MenuItem { Header = "Désactiver" };
            off.Click += (_, _) => { if (_extPanel != null) _extPanel.IsOpen = false; ChromeExtensions.SetEnabled(e, false); };
            menu.Items.Add(off);
            var del = new MenuItem { Header = "Supprimer de Plume" };
            del.Click += (_, _) =>
            {
                if (_extPanel != null) _extPanel.IsOpen = false;
                if (MessageBox.Show(this, $"Supprimer « {e.Name} » ?", "Plume", MessageBoxButton.OKCancel) == MessageBoxResult.OK) ChromeExtensions.Remove(e);
            };
            menu.Items.Add(del);
            menu.Items.Add(new Separator());
            var manage = new MenuItem { Header = "Gérer les extensions" };
            manage.Click += (_, _) => { if (_extPanel != null) _extPanel.IsOpen = false; OpenExtensionsPage(); };
            menu.Items.Add(manage);
            menu.IsOpen = true;
        };
        Grid.SetColumn(more, 2);
        row.Children.Add(more);
        return row;
    }

    Button PanelRow()
    {
        // « TextButton » : toute la largeur, texte à gauche (« FlatButton » est un bouton d'icône : 34 px, centré, police d'icônes)
        var b = new Button { Cursor = Cursors.Hand };
        b.SetResourceReference(StyleProperty, "TextButton");
        return b;
    }

    Button PanelIconButton(string geometry, string tip)
    {
        var p = new Path { Data = Geometry.Parse(geometry), Width = 24, Height = 24, Stretch = Stretch.None, StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, LayoutTransform = new ScaleTransform(0.8, 0.8) };
        p.SetResourceReference(Shape.StrokeProperty, "TextMain");
        var b = new Button { Content = p, ToolTip = tip, Width = 34, Height = 34, Padding = new Thickness(0), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
        b.SetResourceReference(StyleProperty, "FlatButton");
        return b;
    }

    static UIElement ExtIcon(ChromeExtension e, double size)
    {
        var img = new Image { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        if (ExtensionHost.ActionIcon(e.Id) is { } custom) img.Source = custom;
        else if (e.IconPath != null) { try { img.Source = Ui.LoadImageUnlocked(e.IconPath); } catch { } }
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        return img;
    }

    /// <summary>L'extension peut-elle lire/modifier ce site ? (scripts de contenu ou permissions d'hôte qui le couvrent)</summary>
    static bool HasSiteAccess(ChromeExtension e, string url)
    {
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;
        var patterns = new List<string>();
        foreach (var s in e.Scripts) patterns.AddRange(s.Matches);
        try
        {
            using var doc = JsonDocument.Parse(e.ManifestJson);
            foreach (var key in new[] { "host_permissions", "permissions" })
                if (doc.RootElement.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array)
                    foreach (var p in arr.EnumerateArray())
                        if (p.ValueKind == JsonValueKind.String && p.GetString() is { } v && (v.Contains("://") || v == "<all_urls>")) patterns.Add(v);
        }
        catch { }
        foreach (var p in patterns)
        {
            if (p == "<all_urls>") return true;
            if (ChromeExtensions.PatternRegex(p) is { } r)
            {
                try { if (Regex.IsMatch(url, r, RegexOptions.IgnoreCase)) return true; } catch { }
            }
        }
        return false;
    }

    Button? PinnedButtonFor(string id) => _pinnedButtons.FirstOrDefault(b => b.Tag as string == id);

    /// <summary>Extensions épinglées : une icône chacune dans la barre d'outils, juste avant le puzzle.</summary>
    void RefreshPinnedExtensions()
    {
        if (_extButton?.Parent is not Panel tools) return;
        foreach (var b in _pinnedButtons) tools.Children.Remove(b);
        _pinnedButtons.Clear();
        int at = tools.Children.IndexOf(_extButton);
        foreach (var id in App.Settings.PinnedExtensions.ToList())
        {
            var e = ChromeExtensions.Installed.FirstOrDefault(x => x.Id == id && x.Enabled);
            if (e == null) continue;
            var grid = new Grid();
            grid.Children.Add(ExtIcon(e, 18));
            var badge = ExtensionHost.Badge(e.Id);
            if (badge != "")
            {
                var bb = new Border { CornerRadius = new CornerRadius(3), Padding = new Thickness(2, 0, 2, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -6, -5) };
                bb.SetResourceReference(Border.BackgroundProperty, "Accent");
                var bt = new TextBlock { Text = badge.Length > 4 ? badge[..4] : badge, FontSize = 9 };
                bt.SetResourceReference(TextBlock.ForegroundProperty, "OnAccent");
                bt.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont"); // le bouton est en police d'icônes
                bb.Child = bt;
                grid.Children.Add(bb);
            }
            var btn = new Button { Content = grid, ToolTip = e.Name, Tag = e.Id, IsEnabled = ExtensionHost.ActionEnabled(e.Id) };
            btn.SetResourceReference(StyleProperty, "ToolButton");
            var ext = e;
            btn.Click += (_, _) => ExtensionHost.OpenAction(ext, btn);
            btn.MouseRightButtonUp += (_, ev) =>
            {
                ev.Handled = true;
                var menu = new ContextMenu { PlacementTarget = btn, Placement = PlacementMode.Bottom };
                if (ext.Options != null) { var o = new MenuItem { Header = "Options" }; o.Click += (_, _) => ExtensionHost.OpenOptions(ext); menu.Items.Add(o); }
                var un = new MenuItem { Header = "Retirer de la barre d'outils" };
                un.Click += (_, _) => { App.Settings.PinnedExtensions.Remove(ext.Id); try { App.Settings.Save(); } catch { } RefreshPinnedExtensions(); };
                menu.Items.Add(un);
                menu.IsOpen = true;
            };
            tools.Children.Insert(at++, btn);
            _pinnedButtons.Add(btn);
        }
    }
}
