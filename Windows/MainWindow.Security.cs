using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;

namespace Plume;

/// <summary>Sécurité : cadenas et infos du site, onglets privés, effacement des données.</summary>
public partial class MainWindow
{
    const CoreWebView2BrowsingDataKinds BrowsingData =
        CoreWebView2BrowsingDataKinds.AllSite | CoreWebView2BrowsingDataKinds.DiskCache |
        CoreWebView2BrowsingDataKinds.BrowsingHistory | CoreWebView2BrowsingDataKinds.DownloadHistory;

    bool _dataClearedOnExit;

    // ───────── Cadenas de la barre d'adresse ─────────

    void UpdateSiteIndicator(BrowserTab tab)
    {
        string glyph, tip, color = "TextDim";
        bool warn = false;
        if (tab.RawUrl.Contains("/https-warning.html"))
        {
            glyph = ""; tip = "Ce site ne propose pas de connexion sécurisée"; color = "Warning";
        }
        else if (tab.IsInternalPage)
        {
            glyph = tab.IsPrivate ? "" : "";
            tip = tab.IsPrivate ? "Onglet privé" : "Rechercher ou saisir une adresse";
            if (tab.IsPrivate) color = "Accent";
        }
        else if (tab.IsSecure)
        {
            glyph = ""; tip = "Connexion sécurisée";
        }
        else if (tab.RawUrl.StartsWith("http:", StringComparison.OrdinalIgnoreCase))
        {
            glyph = ""; tip = "Connexion non sécurisée"; color = "Warning"; warn = true;
        }
        else
        {
            glyph = ""; tip = "Fichier ou page locale";
        }

        SiteIcon.Text = glyph;
        SiteIcon.SetResourceReference(ForegroundProperty, color);
        SiteText.Visibility = warn ? Visibility.Visible : Visibility.Collapsed;
        SiteButton.ToolTip = tip + "\n(cliquer pour plus d'informations)";
    }

    void SiteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_active == null) return;
        BuildSitePanel(_active);
        SitePopup.IsOpen = true;
    }

    void BuildSitePanel(BrowserTab tab)
    {
        SitePanel.Children.Clear();
        var host = HostOf(tab.Url);
        bool http = tab.RawUrl.StartsWith("http:", StringComparison.OrdinalIgnoreCase) || tab.RawUrl.Contains("/https-warning.html");

        string glyph, title, text, color;
        if (tab.IsInternalPage && !http)
        {
            glyph = ""; color = "Accent"; title = "Page de Plume";
            text = "Cette page est intégrée à Plume : rien n'est envoyé sur Internet.";
        }
        else if (tab.IsSecure)
        {
            glyph = ""; color = "Accent"; title = "Connexion sécurisée";
            text = "Les informations envoyées à ce site (mots de passe, cartes bancaires…) sont chiffrées. " +
                   "Cela ne garantit pas que le site lui-même est digne de confiance.";
        }
        else if (http)
        {
            glyph = ""; color = "Warning"; title = "Connexion non sécurisée";
            text = "Ne saisis aucune information sensible sur ce site : elle circulerait en clair sur le réseau.";
        }
        else
        {
            glyph = ""; color = "TextDim"; title = "Page locale";
            text = "Cette page est un fichier de ton ordinateur.";
        }

        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 4) };
        var icon = new TextBlock { Text = glyph, FontSize = 18, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        icon.SetResourceReference(TextBlock.ForegroundProperty, color);
        head.Children.Add(icon);
        head.Children.Add(new TextBlock
        {
            Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        SitePanel.Children.Add(head);

        if (host != null)
            SitePanel.Children.Add(new TextBlock { Text = host, FontSize = 12, Margin = new Thickness(2, 0, 0, 6), TextTrimming = TextTrimming.CharacterEllipsis });
        SitePanel.Children.Add(Dim(text, new Thickness(2, 0, 0, 10)));

        if (tab.IsPrivate)
            SitePanel.Children.Add(Dim("Onglet privé : l'historique, les cookies et le cache de cet onglet sont effacés quand tu fermes le dernier onglet privé.",
                                       new Thickness(2, 0, 0, 10)));

        if (!tab.IsInternalPage)
        {
            var stats = $"{tab.BlockedCount} pub{(tab.BlockedCount > 1 ? "s" : "")} et traqueurs bloqués";
            if (tab.BlockedPopups > 0) stats += $" · {tab.BlockedPopups} pop-up{(tab.BlockedPopups > 1 ? "s" : "")} bloquée{(tab.BlockedPopups > 1 ? "s" : "")}";
            SitePanel.Children.Add(Dim(stats, new Thickness(2, 0, 0, 8)));
        }

        SitePanel.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 2, 0, 6) }.WithBackground("Border"));

        if (host != null && !tab.IsInternalPage)
            SitePanel.Children.Add(SiteAction("", "Supprimer les cookies de ce site", async () =>
            {
                SitePopup.IsOpen = false;
                var n = await DeleteSiteCookies(tab, host);
                MessageBox.Show(n == 0 ? "Aucun cookie à supprimer pour ce site."
                                       : $"{n} cookie{(n > 1 ? "s" : "")} supprimé{(n > 1 ? "s" : "")}. La page va être rechargée.",
                                "Plume", MessageBoxButton.OK, MessageBoxImage.Information);
                if (n > 0) tab.WebView.CoreWebView2?.Reload();
            }));

        SitePanel.Children.Add(SiteAction("", "Effacer les données de navigation…", () =>
        {
            SitePopup.IsOpen = false;
            ClearDataButton_Click(ClearDataButton, new RoutedEventArgs());
        }));

        SitePanel.Children.Add(SiteAction(App.Settings.HttpsOnly ? "" : "",
            App.Settings.HttpsOnly ? "HTTPS automatique : activé" : "HTTPS automatique : désactivé", () =>
            {
                App.Settings.HttpsOnly = !App.Settings.HttpsOnly;
                App.Settings.Save();
                BuildSitePanel(tab);
            }, "Ouvre les sites en HTTPS (chiffré) quand c'est possible, et prévient quand ça ne l'est pas"));
    }

    static TextBlock Dim(string text, Thickness margin)
    {
        var t = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = margin, LineHeight = 17 };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        return t;
    }

    Button SiteAction(string glyph, string label, Action action, string? tooltip = null)
    {
        var icon = new TextBlock { Text = glyph, FontSize = 14, Width = 26, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        icon.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(icon);
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });

        var button = new Button { Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, ToolTip = tooltip };
        button.SetResourceReference(StyleProperty, "TextButton");
        button.Click += (_, _) => action();
        return button;
    }

    static async Task<int> DeleteSiteCookies(BrowserTab tab, string host)
    {
        var core = tab.WebView.CoreWebView2;
        if (core == null) return 0;
        var manager = core.CookieManager;
        var bare = host.StartsWith("www.") ? host[4..] : host;
        int count = 0;
        var seen = new HashSet<string>();
        foreach (var url in new[] { $"https://{host}/", $"http://{host}/", $"https://{bare}/", $"https://www.{bare}/" })
        {
            foreach (var cookie in await manager.GetCookiesAsync(url))
            {
                if (!seen.Add($"{cookie.Domain}|{cookie.Path}|{cookie.Name}")) continue;
                manager.DeleteCookie(cookie);
                count++;
            }
        }
        return count;
    }

    // ───────── Onglets privés ─────────

    async void PrivateTabButton_Click(object sender, RoutedEventArgs e) => await NewPrivateTab();

    Task<BrowserTab> NewPrivateTab() => NewTab(HomeUrl(true), isPrivate: true);

    // ───────── Effacement des données ─────────

    /// <summary>Profil principal (partagé par tous les onglets non privés).</summary>
    CoreWebView2Profile? MainProfile =>
        _tabs.Where(t => !t.IsPrivate).Select(t => t.WebView.CoreWebView2).FirstOrDefault(c => c != null)?.Profile
        ?? _music?.CoreWebView2?.Profile;

    void ClearDataButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = "Effacer historique, cookies et cache :", IsEnabled = false });
        menu.Items.Add(MakeItem("La dernière heure", async () => await ClearBrowsingData(TimeSpan.FromHours(1), "de la dernière heure")));
        menu.Items.Add(MakeItem("Les dernières 24 heures", async () => await ClearBrowsingData(TimeSpan.FromDays(1), "des dernières 24 heures")));
        menu.Items.Add(MakeItem("Tout", async () => await ClearBrowsingData(null, "")));
        menu.Items.Add(new Separator());

        var onExit = new MenuItem { Header = "Tout effacer à la fermeture de Plume", IsCheckable = true, IsChecked = App.Settings.ClearDataOnExit };
        onExit.Click += (_, _) => { App.Settings.ClearDataOnExit = onExit.IsChecked; App.Settings.Save(); UpdateClearDataButton(); };
        menu.Items.Add(onExit);

        menu.PlacementTarget = ClearDataButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Right;
        menu.IsOpen = true;
    }

    async Task ClearBrowsingData(TimeSpan? period, string periodText)
    {
        var profile = MainProfile;
        if (profile == null) return;
        var what = period == null ? "tout l'historique, tous les cookies et tout le cache" : $"l'historique, les cookies et le cache {periodText}";
        if (MessageBox.Show($"Effacer {what} ?\n\nTu seras déconnecté des sites concernés (y compris du lecteur de musique). " +
                            "Les favoris et les extensions sont conservés.",
                            "Plume", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        try
        {
            if (period == null) await profile.ClearBrowsingDataAsync(BrowsingData);
            else await profile.ClearBrowsingDataAsync(BrowsingData, DateTime.Now - period.Value, DateTime.Now);
            _closedUrls.Clear();
            _active?.WebView.CoreWebView2?.Reload();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Impossible d'effacer les données : " + ex.Message, "Plume", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void UpdateClearDataButton()
    {
        ClearDataButton.Tag = App.Settings.ClearDataOnExit ? "on" : null;
        ClearDataButton.ToolTip = App.Settings.ClearDataOnExit
            ? "Effacer les données de navigation (Ctrl+Maj+Suppr)\nTout est effacé à la fermeture de Plume"
            : "Effacer les données de navigation (Ctrl+Maj+Suppr)";
    }

    /// <summary>
    /// Fermeture avec « tout effacer » : on retarde la fermeture le temps d'effacer.
    /// Renvoie true si la fermeture doit être annulée pour l'instant.
    /// </summary>
    bool ClearDataBeforeClosing()
    {
        if (!App.Settings.ClearDataOnExit || _dataClearedOnExit) return false;
        var profile = MainProfile;
        if (profile == null) return false;
        _dataClearedOnExit = true;
        Hide();
        _ = Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                var clear = profile.ClearBrowsingDataAsync(BrowsingData);
                await Task.WhenAny(clear, Task.Delay(5000));
            }
            catch { }
            Close();
        });
        return true;
    }
}

static class BorderExtensions
{
    public static Border WithBackground(this Border border, string resourceKey)
    {
        border.SetResourceReference(Border.BackgroundProperty, resourceKey);
        return border;
    }
}
