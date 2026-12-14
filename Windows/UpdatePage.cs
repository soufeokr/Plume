using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Plume;

/// <summary>
/// « Mise à jour et récupération », copie de la page d'Opera GX : un cadre octogonal au centre avec le logo,
/// « VOTRE VERSION EST / LVL n / CORE », l'état de la recherche et le bouton de mise à jour, puis la récupération
/// (réinitialiser les réglages), sur le fond GX avec le titre géant en filigrane.
/// </summary>
public sealed class UpdatePage : Border
{
    readonly MainWindow _main;
    readonly TextBlock _status;
    readonly Border _button;
    readonly TextBlock _buttonText;
    UpdateInfo? _pending;
    bool _busy;

    public UpdatePage(MainWindow main)
    {
        _main = main;
        GxShell.ApplyPalette(this);
        SetResourceReference(BackgroundProperty, "BgDeep");
        SetResourceReference(TextElement.ForegroundProperty, "TextMain");
        SetResourceReference(TextElement.FontFamilyProperty, "UiFont");

        var root = new Grid();
        root.Children.Add(new GxBackdrop());

        // Titre géant en filigrane, coupé par le bas de la page
        var watermark = new TextBlock
        {
            Text = "MISE À JOUR ET RÉCUPÉRATION", FontSize = 150, FontWeight = FontWeights.Bold, Opacity = 0.05,
            VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, -40),
            TextWrapping = TextWrapping.NoWrap, IsHitTestVisible = false,
        };
        watermark.SetResourceReference(TextBlock.FontFamilyProperty, "GxFont");
        watermark.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
        root.Children.Add(new Viewbox { Child = watermark, Stretch = Stretch.UniformToFill, VerticalAlignment = VerticalAlignment.Bottom, Height = 170, IsHitTestVisible = false, Opacity = 1, ClipToBounds = true });

        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 60, 0, 60) };

        // Cadre octogonal
        var frame = new Grid { Width = 230, Height = 330, HorizontalAlignment = HorizontalAlignment.Center };
        var octagon = new Path
        {
            Data = Geometry.Parse("M60,0 H170 L230,60 V270 L170,330 H60 L0,270 V60 Z"), StrokeThickness = 2, Stretch = Stretch.Fill,
        };
        octagon.SetResourceReference(Shape.StrokeProperty, "GxTrack");
        octagon.Fill = new LinearGradientBrush(Color.FromRgb(0x20, 0x26, 0x24), Color.FromRgb(0x10, 0x13, 0x12), 90);
        frame.Children.Add(octagon);
        var corners = new Path
        {
            Data = Geometry.Parse("M40,10 L60,-8 H170 L190,10 M40,320 L60,338 H170 L190,320"), StrokeThickness = 5, Stretch = Stretch.None,
            Margin = new Thickness(0, 0, 0, 0), Opacity = 0.9,
        };
        corners.SetResourceReference(Shape.StrokeProperty, "GxTrack");
        frame.Children.Add(corners);

        var inside = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(16) };
        var logo = new ContentControl { Content = Logo.Create(ThemeManager.Current, ThemeManager.Accent, 42, withBackground: false), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 28) };
        inside.Children.Add(logo);
        inside.Children.Add(Center(Head("VOTRE VERSION EST", 9.5, "TextDim")));
        var lvl = Head("LVL " + Updater.Current.Build, 46, "Accent");
        lvl.Margin = new Thickness(0, -2, 0, 0);
        inside.Children.Add(Center(lvl));
        inside.Children.Add(Center(Head("CORE : " + CefSharp.Cef.ChromiumVersion, 11, "Accent")));
        _status = Ui.Text(Updater.CannotUpdateReason() ?? "Plume récupère lui-même la dernière version publiée.", 12, "TextMain");
        _status.TextWrapping = TextWrapping.Wrap;
        _status.TextAlignment = TextAlignment.Center;
        _status.MaxWidth = 190;
        _status.Margin = new Thickness(0, 18, 0, 18);
        inside.Children.Add(Center(_status));
        _buttonText = Ui.Text("Vérifier les mises à jour", 12, "TextMain");
        _button = GrayButton(_buttonText, async () => await CheckOrInstall());
        inside.Children.Add(Center(_button));
        frame.Children.Add(inside);
        stack.Children.Add(frame);

        // Récupération
        var help = Ui.Text("Si le navigateur ne fonctionne pas correctement, la réinitialisation peut aider. Tes favoris, ton historique, " +
                           "tes onglets et tes connexions aux sites sont gardés : seuls les réglages reviennent à ceux d'origine.", 13, "TextMain");
        help.TextWrapping = TextWrapping.Wrap;
        help.TextAlignment = TextAlignment.Center;
        help.MaxWidth = 460;
        help.Margin = new Thickness(0, 40, 0, 16);
        stack.Children.Add(Center(help));
        stack.Children.Add(Center(GrayButton(Ui.Text("Récupérer…", 12, "TextMain"), () => SettingsWindow.ResetSettings(this, _main))));

        var report = new TextBlock { FontSize = 12.5, Margin = new Thickness(0, 60, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        report.Inlines.Add(new Run("Quelque chose ne fonctionne pas ? Dites-le-nous "));
        var link = new Hyperlink(new Run("ici")) { Cursor = Cursors.Hand };
        link.SetResourceReference(TextElement.ForegroundProperty, "Accent");
        link.Click += (_, _) => _ = _main.GxOpenUrlTab("https://github.com/soufeokr/Plume/issues");
        report.Inlines.Add(link);
        report.Inlines.Add(new Run("."));
        stack.Children.Add(report);

        var scroll = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        GxShell.SmoothScroll(scroll);
        root.Children.Add(scroll);
        Child = root;
    }

    static FrameworkElement Center(FrameworkElement e) { e.HorizontalAlignment = HorizontalAlignment.Center; return e; }

    static TextBlock Head(string text, double size, string brush)
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = FontWeights.Bold };
        t.SetResourceReference(TextBlock.FontFamilyProperty, "GxFont");
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    static Border GrayButton(TextBlock text, Action click)
    {
        text.VerticalAlignment = VerticalAlignment.Center;
        text.HorizontalAlignment = HorizontalAlignment.Center;
        var b = new Border
        {
            Child = text, Height = 30, Padding = new Thickness(18, 0, 18, 0), Cursor = Cursors.Hand,
            Background = new SolidColorBrush(Color.FromRgb(0x4C, 0x57, 0x54)), CornerRadius = new CornerRadius(1),
        };
        b.MouseEnter += (_, _) => b.Opacity = 0.85;
        b.MouseLeave += (_, _) => b.Opacity = 1;
        b.MouseLeftButtonUp += (_, _) => { GxSounds.Play("CLICK"); click(); };
        return b;
    }

    async Task CheckOrInstall()
    {
        if (_busy) return;
        if (Updater.CannotUpdateReason() is { } reason) { _status.Text = reason; return; }
        _busy = true;
        _button.Opacity = 0.5;
        try
        {
            if (_pending == null)
            {
                _status.Text = "Recherche de mises à jour…";
                var latest = await Updater.LatestAsync(CancellationToken.None);
                if (latest == null) _status.Text = "Aucune version publiée pour l'instant.";
                else if (latest.Version <= Updater.Current) _status.Text = $"Plume est à jour (version {Updater.Current}).";
                else
                {
                    _pending = latest;
                    _status.Text = $"La version {latest.Version} est disponible.";
                    _buttonText.Text = $"Installer la {latest.Version}";
                }
            }
            else
            {
                var progress = new Progress<double>(p => _status.Text = $"Téléchargement… {p:P0}");
                _status.Text = "Téléchargement…";
                var staging = await Task.Run(() => Updater.DownloadAsync(_pending, progress, CancellationToken.None));
                _status.Text = "Installation…";
                await Task.Run(() => Updater.Install(staging));
                _status.Text = "Mise à jour installée : Plume redémarre…";
                Updater.Restart();
                _main.Close();
            }
        }
        catch (Exception ex)
        {
            _status.Text = ex is UnauthorizedAccessException
                ? "Plume ne peut pas écrire dans son dossier (protégé par Windows). Déplace Plume dans un dossier à toi, puis réessaie."
                : ex.Message;
        }
        finally { _busy = false; _button.Opacity = 1; }
    }
}
