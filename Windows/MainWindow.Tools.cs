using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace Plume;

/// <summary>Outils d'Opera GX : capture de la page (Snapshot) et recherche dans les onglets (Ctrl+Espace).</summary>
public partial class MainWindow
{
    // ───────── Capture de la page ─────────

    async Task TakeSnapshot()
    {
        var tab = _active;
        if (tab?.Browser == null) return;
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Plume");
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, $"Capture {DateTime.Now:yyyy-MM-dd HH.mm.ss}.png");
            var png = await tab.CaptureAsync() ?? throw new InvalidOperationException("la page n'est pas prête");
            using (var stream = new MemoryStream(png))
            {
                await File.WriteAllBytesAsync(file, png);
                var frame = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                try { Clipboard.SetImage(frame); } catch { /* presse-papiers occupé */ }
            }
            ShowToast("Capture copiée et enregistrée dans Images\\Plume");
        }
        catch (Exception ex) { ShowToast("Capture impossible : " + ex.Message); }
    }

    // ───────── Recherche dans les onglets ─────────

    Popup? _tabSearch;

    void OpenTabSearch()
    {
        if (_tabSearch?.IsOpen == true) { _tabSearch.IsOpen = false; return; }

        var box = new TextBox { FontSize = 15, Padding = new Thickness(12, 0, 12, 0), Height = 44, VerticalContentAlignment = VerticalAlignment.Center };
        box.SetResourceReference(StyleProperty, "BareTextBox");
        var list = new ListBox { MaxHeight = 380, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent };
        list.SetResourceReference(ForegroundProperty, "TextMain");
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetCanContentScroll(list, false); // au pixel : suit les doigts

        void Fill()
        {
            var q = box.Text.Trim();
            list.Items.Clear();
            foreach (var tab in _tabs.Where(t => q == "" || t.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                                                 || t.Url.Contains(q, StringComparison.OrdinalIgnoreCase)))
            {
                var title = Ui.Text(tab.Title == "" ? tab.Url : tab.Title, 13.5, "TextMain");
                var url = Ui.Text(tab.Url, 11.5, "TextDim");
                var stack = new StackPanel { Margin = new Thickness(6, 4, 6, 4) };
                stack.Children.Add(title);
                stack.Children.Add(url);
                list.Items.Add(new ListBoxItem { Content = stack, Tag = tab });
            }
            if (list.Items.Count > 0) list.SelectedIndex = 0;
        }

        void Go()
        {
            if (list.SelectedItem is ListBoxItem { Tag: BrowserTab tab }) Select(tab);
            _tabSearch!.IsOpen = false;
        }

        box.TextChanged += (_, _) => Fill();
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && list.SelectedIndex < list.Items.Count - 1) { list.SelectedIndex++; list.ScrollIntoView(list.SelectedItem); e.Handled = true; }
            else if (e.Key == Key.Up && list.SelectedIndex > 0) { list.SelectedIndex--; list.ScrollIntoView(list.SelectedItem); e.Handled = true; }
            else if (e.Key == Key.Enter) { Go(); e.Handled = true; }
            else if (e.Key == Key.Escape) { _tabSearch!.IsOpen = false; e.Handled = true; }
        };
        list.MouseLeftButtonUp += (_, _) => Go();

        var placeholder = Ui.Text("Rechercher dans les onglets ouverts…", 15, "TextDim");
        placeholder.Margin = new Thickness(14, 0, 0, 0);
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        placeholder.IsHitTestVisible = false;
        box.TextChanged += (_, _) => placeholder.Visibility = box.Text == "" ? Visibility.Visible : Visibility.Collapsed;
        var field = new Grid();
        field.Children.Add(box);
        field.Children.Add(placeholder);
        var divider = new Border { Height = 1 };
        divider.SetResourceReference(Border.BackgroundProperty, "Border");

        var stackAll = new StackPanel();
        stackAll.Children.Add(field);
        stackAll.Children.Add(divider);
        stackAll.Children.Add(list);
        var card = new Border { Child = stackAll, Width = 560, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(4) };
        card.SetResourceReference(Border.BackgroundProperty, "BgPanel");
        card.SetResourceReference(Border.BorderBrushProperty, "Accent");
        Ui.PopupFont(card);

        _tabSearch = new Popup
        {
            Child = card, AllowsTransparency = true, PlacementTarget = WebHost, Placement = PlacementMode.Custom,
            StaysOpen = false, PopupAnimation = PopupAnimation.Fade,
        };
        _tabSearch.CustomPopupPlacementCallback = (size, target, _) => new[]
        {
            new CustomPopupPlacement(new Point((target.Width - size.Width) / 2, 60), PopupPrimaryAxis.None),
        };
        Fill();
        _tabSearch.IsOpen = true;
        box.Focus();
        Keyboard.Focus(box);
    }
}
