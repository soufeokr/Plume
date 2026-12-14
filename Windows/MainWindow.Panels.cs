using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Plume;

/// <summary>
/// Messageries de la barre latérale, comme dans Opera GX (WhatsApp, Discord, Telegram…) : chacune s'ouvre dans
/// une fenêtre flottante au-dessus de la page, reste connectée, et affiche le nombre de messages non lus.
/// </summary>
public partial class MainWindow
{
    public sealed record SitePanelInfo(string Key, string Name, string Url, string Color, string Letter);

    public static readonly SitePanelInfo[] SitePanels =
    {
        new("whatsapp", "WhatsApp", "https://web.whatsapp.com/", "#25D366", "W"),
        new("discord", "Discord", "https://discord.com/app", "#5865F2", "D"),
        new("telegram", "Telegram", "https://web.telegram.org/a/", "#229ED9", "T"),
        new("messenger", "Messenger", "https://www.messenger.com/", "#0084FF", "M"),
        new("instagram", "Instagram", "https://www.instagram.com/direct/inbox/", "#E1306C", "I"),
        new("x", "X (Twitter)", "https://x.com/", "#16181C", "X"),
        new("bluesky", "Bluesky", "https://bsky.app/", "#1185FE", "B"),
        new("twitch", "Twitch", "https://www.twitch.tv/", "#9146FF", "T"),
        new("slack", "Slack", "https://app.slack.com/client", "#4A154B", "S"),
    };

    readonly Dictionary<string, WebPanelView> _sitePanels = new();
    readonly Dictionary<string, (Button Button, TextBlock Label, Border Count)> _panelButtons = new();
    StackPanel? _panelStrip;

    /// <summary>Crée les boutons des messageries choisies (sous GX Control).</summary>
    internal void RenderSidebarPanels()
    {
        if (_panelStrip == null)
        {
            _panelStrip = new StackPanel();
            DockPanel.SetDock(_panelStrip, Dock.Top);
            TabPanel.Children.Insert(TabPanel.Children.IndexOf(ControlButton) + 1, _panelStrip);
        }
        _panelStrip.Children.Clear();
        _panelButtons.Clear();

        foreach (var info in SitePanels.Where(p => App.Settings.SidebarPanels.Contains(p.Key)))
        {
            var p = info;
            var badge = new Border
            {
                Width = 18, Height = 18, CornerRadius = new CornerRadius(5), ClipToBounds = true,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(p.Color)),
                Child = new TextBlock { Text = p.Letter, Foreground = Brushes.White, FontSize = 10.5, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            ServiceIcons.Apply(badge, p.Url, App.Settings.GxMessengerIcons); // logo du service (d'une couleur façon GX, ou d'origine)
            var count = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(5, 0, 5, 0), Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
            count.SetResourceReference(Border.BackgroundProperty, "Accent");
            count.Child = new TextBlock { FontSize = 10.5, FontWeight = FontWeights.Bold };
            ((TextBlock)count.Child).SetResourceReference(TextBlock.ForegroundProperty, "OnAccent");
            DockPanel.SetDock(count, Dock.Right);
            var label = new TextBlock { Text = p.Name, Margin = new Thickness(10, 0, 0, 0), FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
            var dock = new DockPanel();
            dock.Children.Add(badge);
            dock.Children.Add(count);
            dock.Children.Add(label);

            var button = new Button { Content = dock, Height = 36, ToolTip = p.Name, HorizontalContentAlignment = MusicButton.HorizontalContentAlignment, HorizontalAlignment = MusicButton.HorizontalAlignment, Margin = MusicButton.Margin };
            button.SetResourceReference(StyleProperty, "TextButton");
            button.Click += (_, _) => ToggleSitePanel(p.Key);
            label.Visibility = MusicLabel.Visibility;
            _panelButtons[p.Key] = (button, label, count);
            _panelStrip.Children.Add(button);
        }

        // Messageries retirées : fermées pour libérer la mémoire
        foreach (var key in _sitePanels.Keys.Where(k => !App.Settings.SidebarPanels.Contains(k)).ToList())
        {
            _sitePanels[key].Close();
            _sitePanels.Remove(key);
            if (_flyouts.Remove("panel:" + key, out var fly)) fly.Close();
        }
        ArrangeGxSidebar();
    }

    /// <summary>Repli de la barre latérale : les messageries suivent la disposition du bouton Music Player.</summary>
    void LayoutSidebarPanels()
    {
        foreach (var (button, label, _) in _panelButtons.Values)
        {
            button.HorizontalAlignment = MusicButton.HorizontalAlignment;
            button.HorizontalContentAlignment = MusicButton.HorizontalContentAlignment;
            button.Margin = MusicButton.Margin;
            label.Visibility = MusicLabel.Visibility;
        }
    }

    void ToggleSitePanel(string key)
    {
        var info = SitePanels.FirstOrDefault(p => p.Key == key);
        if (info == null || _fullscreen) return;
        var id = "panel:" + key;
        if (_flyouts.TryGetValue(id, out var existing))
        {
            if (existing.IsVisible) { existing.Hide(); return; }
            if ((DateTime.UtcNow - existing.HiddenAt).TotalMilliseconds < 300) return;
        }
        else
        {
            var view = new WebPanelView();
            _sitePanels[key] = view;
            view.TitleChanged += title => UpdateUnread(key, title);
            var fly = new FlyoutWindow(this, info.Name, "I_Chat", view, 480, 720, resizable: true) { Area = WebHost };
            // Barre du panneau, comme dans Opera GX : retour, actualiser, son, ouvrir en onglet
            fly.AddHeaderButton("I_Back", "Retour", () => view.GoBack());
            fly.AddHeaderButton("I_Reload", "Actualiser", () => view.Reload());
            Button? mute = null;
            mute = fly.AddHeaderButton("I_Volume", "Couper le son du panneau", () =>
            {
                view.SetMuted(!view.IsMuted);
                mute!.Content = Ui.Icon(view.IsMuted ? "I_Mute" : "I_Volume", "IcoSm");
                mute.ToolTip = view.IsMuted ? "Rétablir le son du panneau" : "Couper le son du panneau";
            });
            fly.AddHeaderButton("I_External", "Ouvrir dans un onglet", () =>
            {
                var url = view.View?.Address;
                _ = NewTab(string.IsNullOrEmpty(url) ? info.Url : url);
                fly.Hide();
            });
            _flyouts[id] = fly;
        }
        ShowFlyout(id);
        _ = _sitePanels[key].EnsureAsync(info.Url, ShouldBlockInMusic, url => NewTab(url));
    }

    void UpdateUnread(string key, string title)
    {
        if (!_panelButtons.TryGetValue(key, out var entry)) return;
        var m = Regex.Match(title ?? "", @"^\((\d+)\+?\)|\b(\d+)\s+(?:message|unread|non lu)", RegexOptions.IgnoreCase);
        var text = m.Success ? (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value) : "";
        ((TextBlock)entry.Count.Child).Text = text;
        entry.Count.Visibility = text != "" && text != "0" ? Visibility.Visible : Visibility.Collapsed;
    }
}
