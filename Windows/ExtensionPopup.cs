using System.Windows;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Plume;

/// <summary>
/// Petite fenêtre qui affiche la page d'une extension, comme quand on clique sur son icône dans Chrome.
/// WebView2 ne dessine pas lui-même les fenêtres des extensions : Plume s'en charge.
/// </summary>
public class ExtensionPopup : Window
{
    readonly WebView2 _web = new() { DefaultBackgroundColor = System.Drawing.Color.FromArgb(14, 12, 21) };
    readonly Func<CoreWebView2NewWindowRequestedEventArgs, Task> _newWindow;

    public ExtensionPopup(string title, Func<CoreWebView2NewWindowRequestedEventArgs, Task> newWindow)
    {
        _newWindow = newWindow;
        Title = title;
        Width = 400;
        Height = 600;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Content = _web;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    public async Task OpenAsync(CoreWebView2Environment env, string url)
    {
        Show();
        try
        {
            await _web.EnsureCoreWebView2Async(env);
        }
        catch
        {
            Close();
            return;
        }

        var core = _web.CoreWebView2;
        // L'extension ferme sa fenêtre elle-même (window.close())
        core.WindowCloseRequested += (_, _) => Close();
        // Liens ouverts par l'extension (connexion, réglages…) : dans un onglet de Plume
        core.NewWindowRequested += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            try { await _newWindow(e); }
            finally { deferral.Complete(); }
        };
        core.DocumentTitleChanged += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(core.DocumentTitle)) Title = core.DocumentTitle;
        };
        core.Navigate(url);
        _web.Focus();
    }

    protected override void OnClosed(EventArgs e)
    {
        _web.Dispose();
        base.OnClosed(e);
    }
}
