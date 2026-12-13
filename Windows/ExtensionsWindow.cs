using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using Microsoft.Web.WebView2.Core;

namespace Plume;

/// <summary>
/// Page de gestion des extensions, à la manière d'Opera GX : une carte par extension (icône, nom, version,
/// description, interrupteur, Options, Supprimer), recherche, et accès aux boutiques.
/// </summary>
public class ExtensionsWindow : Window
{
    readonly Func<CoreWebView2Profile?> _profile;
    readonly Action<string> _openUrl;
    readonly WrapPanel _cards = new() { Margin = new Thickness(24, 0, 12, 24) };
    readonly TextBox _search = new();
    readonly TextBlock _count = Ui.Text("", 12.5, "TextDim");
    readonly TextBlock _status = Ui.Text("", 12.5, "TextDim");

    public ExtensionsWindow(Window owner, Func<CoreWebView2Profile?> profile, Action<string> openUrl)
    {
        Owner = owner;
        _profile = profile;
        _openUrl = openUrl;
        Title = "Extensions – Plume";
        Width = 1000; Height = 720; MinWidth = 560; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 52, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false,
        });
        SetResourceReference(BackgroundProperty, "BgDeep");
        SetResourceReference(ForegroundProperty, "TextMain");
        FontFamily = (FontFamily)FindResource("UiFont");

        Content = BuildLayout();
        Render();

        Extensions.Changed += OnChanged;
        Closed += (_, _) => Extensions.Changed -= OnChanged;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    void OnChanged() => Dispatcher.BeginInvoke(new Action(Render));

    UIElement BuildLayout()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(52) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());

        // Titre et fermeture
        var icon = Ui.Icon("I_Puzzle");
        icon.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Accent");
        var title = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(icon);
        var name = Ui.Text("EXTENSIONS", 18, "TextMain", head: true, weight: FontWeights.Bold);
        name.Margin = new Thickness(12, 0, 0, 0);
        title.Children.Add(name);
        _count.Margin = new Thickness(12, 2, 0, 0);
        title.Children.Add(_count);
        grid.Children.Add(title);

        var close = new Button { Content = "", Height = 52, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, ToolTip = "Fermer (Échap)" };
        close.SetResourceReference(StyleProperty, "CloseCaptionButton");
        close.Click += (_, _) => Close();
        WindowChrome.SetIsHitTestVisibleInChrome(close, true);
        grid.Children.Add(close);

        // Barre : recherche, boutiques, dossier
        var bar = new Grid { Margin = new Thickness(24, 6, 24, 14) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 360 });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _search.SetResourceReference(StyleProperty, "BareTextBox");
        _search.Padding = new Thickness(34, 0, 10, 0);
        _search.TextChanged += (_, _) => Render();
        var searchIcon = Ui.Icon("I_Search", "IcoSm");
        searchIcon.Margin = new Thickness(11, 0, 0, 0);
        searchIcon.HorizontalAlignment = HorizontalAlignment.Left;
        searchIcon.IsHitTestVisible = false;
        var placeholder = Ui.Text("Rechercher une extension", 13, "TextDim");
        placeholder.Margin = new Thickness(36, 0, 0, 0);
        placeholder.IsHitTestVisible = false;
        _search.TextChanged += (_, _) => placeholder.Visibility = _search.Text == "" ? Visibility.Visible : Visibility.Collapsed;
        var searchInner = new Grid();
        searchInner.Children.Add(_search);
        searchInner.Children.Add(searchIcon);
        searchInner.Children.Add(placeholder);
        var searchFrame = new Border { Height = 38, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Child = searchInner };
        searchFrame.SetResourceReference(Border.BackgroundProperty, "BgInput");
        searchFrame.SetResourceReference(Border.BorderBrushProperty, "Border");
        bar.Children.Add(searchFrame);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var opera = Ui.TextButton("Obtenir des extensions (Opera)", "AccentButton", (_, _) => { _openUrl(ExtensionStore.OperaAddons); Close(); });
        opera.Margin = new Thickness(0, 0, 8, 0);
        var chrome = Ui.TextButton("Chrome Web Store", "GhostButton", (_, _) => { _openUrl(ExtensionStore.ChromeStore); Close(); });
        chrome.Margin = new Thickness(0, 0, 8, 0);
        var folder = Ui.TextButton("Dossier", "GhostButton", (_, _) =>
        {
            Directory.CreateDirectory(Extensions.Folder);
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"\"{Extensions.Folder}\"") { UseShellExecute = true });
        });
        folder.ToolTip = "Ouvrir le dossier des extensions (pour ajouter une extension décompressée)";
        buttons.Children.Add(opera);
        buttons.Children.Add(chrome);
        buttons.Children.Add(folder);
        Grid.SetColumn(buttons, 2);
        bar.Children.Add(buttons);
        Grid.SetRow(bar, 1);
        grid.Children.Add(bar);

        var body = new StackPanel();
        _status.Margin = new Thickness(24, 0, 24, 10);
        _status.TextWrapping = TextWrapping.Wrap;
        _status.TextTrimming = TextTrimming.None;
        body.Children.Add(_status);
        body.Children.Add(_cards);
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body };
        Grid.SetRow(scroll, 2);
        grid.Children.Add(scroll);

        var root = new Border { BorderThickness = new Thickness(1), Child = grid };
        root.SetResourceReference(Border.BorderBrushProperty, "Border");
        return root;
    }

    void Render()
    {
        _cards.Children.Clear();
        var filter = _search.Text.Trim();
        var list = Extensions.Loaded
            .Where(e => filter == "" || e.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                                     || e.Description.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            .OrderByDescending(e => e.IsBuiltIn).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        _count.Text = Extensions.Loaded.Count switch { 0 => "", 1 => "1 extension", var n => $"{n} extensions" };

        if (Extensions.Loaded.Count == 0)
        {
            var empty = new StackPanel { Margin = new Thickness(0, 40, 0, 0), Width = 460 };
            var t = Gx.Label("Aucune extension pour l'instant", 18);
            t.TextAlignment = TextAlignment.Center;
            var h = Ui.Text("Ouvre Opera addons ou le Chrome Web Store, choisis une extension, puis clique sur « Ajouter à Plume » dans la barre d'adresse.", 13, "TextDim");
            h.TextWrapping = TextWrapping.Wrap;
            h.TextTrimming = TextTrimming.None;
            h.TextAlignment = TextAlignment.Center;
            h.Margin = new Thickness(0, 10, 0, 0);
            empty.Children.Add(t);
            empty.Children.Add(h);
            _cards.Children.Add(empty);
            return;
        }

        foreach (var ext in list) _cards.Children.Add(Card(ext));
    }

    UIElement Card(Extensions.Info ext)
    {
        // Icône
        FrameworkElement icon;
        var image = LoadIcon(ext.IconPath);
        if (image != null) icon = new Image { Source = image, Width = 42, Height = 42 };
        else
        {
            var p = Ui.Icon("I_Puzzle");
            p.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Accent");
            icon = new Border { Width = 42, Height = 42, Child = p };
        }
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 0, 14, 0);

        var name = Ui.Text(ext.Name, 15, "TextMain", head: true, weight: FontWeights.Bold);
        name.ToolTip = ext.Name;
        var version = Ui.Text((ext.Version != "" ? "Version " + ext.Version : "") + (ext.IsBuiltIn ? " · intégrée à Plume" : ""), 12, "TextDim");
        var description = Ui.Text(ext.Description, 12.5, "TextDim");
        description.TextWrapping = TextWrapping.Wrap;
        description.TextTrimming = TextTrimming.CharacterEllipsis;
        description.MaxHeight = 38;
        description.Margin = new Thickness(0, 8, 0, 0);
        description.ToolTip = ext.Description;
        var id = Ui.Text("ID : " + ext.Id, 10.5, "TextDim");
        id.Opacity = 0.7;
        id.Margin = new Thickness(0, 6, 0, 0);

        var texts = new StackPanel();
        texts.Children.Add(name);
        texts.Children.Add(version);
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.Children.Add(icon);
        Grid.SetColumn(texts, 1);
        top.Children.Add(texts);

        // Bas : Options, Supprimer, interrupteur
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        if (ext.OptionsPage != null)
        {
            var options = Ui.TextButton("Options", "GhostButton", (_, _) => { _openUrl($"chrome-extension://{ext.Id}/{ext.OptionsPage}"); Close(); });
            options.Height = 30;
            options.Margin = new Thickness(0, 0, 8, 0);
            actions.Children.Add(options);
        }
        var remove = Ui.TextButton(ext.IsBuiltIn ? "Désactiver uBlock" : "Supprimer", "GhostButton", async (_, _) => await RemoveAsync(ext));
        remove.Height = 30;
        actions.Children.Add(remove);

        var toggle = Gx.Toggle(ext.IsEnabled, async on => await SetEnabledAsync(ext, on), ext.IsEnabled ? "Activée" : "Désactivée");

        var bottom = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottom.Children.Add(actions);
        Grid.SetColumn(toggle, 1);
        bottom.Children.Add(toggle);

        var stack = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(description, Dock.Top);
        DockPanel.SetDock(id, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        stack.Children.Add(top);
        stack.Children.Add(description);
        stack.Children.Add(id);
        stack.Children.Add(bottom);

        var card = new Border { Child = stack, Width = 300, Height = 196, Margin = new Thickness(0, 0, 12, 12) };
        card.SetResourceReference(StyleProperty, "GxCard");
        card.Margin = new Thickness(0, 0, 12, 12);
        card.Opacity = ext.IsEnabled ? 1 : 0.6;
        card.MouseEnter += (_, _) => card.SetResourceReference(Border.BorderBrushProperty, "Accent");
        card.MouseLeave += (_, _) => card.SetResourceReference(Border.BorderBrushProperty, "Border");
        return card;
    }

    static ImageSource? LoadIcon(string? path)
    {
        if (path == null || !File.Exists(path)) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 84;
            bmp.StreamSource = new MemoryStream(File.ReadAllBytes(path));
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    async Task SetEnabledAsync(Extensions.Info ext, bool on)
    {
        var profile = _profile();
        if (profile == null) return;
        try { await Extensions.SetEnabledAsync(profile, ext, on); _status.Text = ""; }
        catch (Exception ex) { _status.Text = "Impossible de modifier l'extension : " + ex.Message; Render(); }
    }

    async Task RemoveAsync(Extensions.Info ext)
    {
        var profile = _profile();
        if (profile == null) return;
        var answer = MessageBox.Show(this,
            ext.IsBuiltIn ? "Désactiver uBlock Origin ? (Tu pourras le réactiver dans les Paramètres, section Bloqueur.)"
                          : $"Supprimer l'extension « {ext.Name} » ?",
            "Extensions – Plume", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;
        try { await Extensions.RemoveAsync(profile, ext); _status.Text = $"« {ext.Name} » supprimée."; }
        catch (Exception ex) { _status.Text = "Impossible de supprimer l'extension : " + ex.Message; }
    }
}
