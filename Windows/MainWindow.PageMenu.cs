using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CefSharp;

namespace Plume;

/// <summary>Clic droit dans une page : menu de Plume (liens, images, texte, champs de saisie, page).</summary>
public partial class MainWindow
{
    DispatcherTimer? _audioWatch;

    /// <summary>Le moteur ne signale pas le son des pages : on le vérifie toutes les 2 secondes.</summary>
    void StartAudioWatch()
    {
        bool busy = false;
        int turn = 0;
        _audioWatch = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, async (_, _) =>
        {
            if (busy) return; // la vérification précédente n'est pas finie
            busy = true;
            // Onglets cachés et muets : une fois sur cinq (toutes les 10 s), pas toutes les 2 s
            bool all = turn++ % 5 == 0;
            try { await Task.WhenAll(_tabs.Where(t => t.IsReady && (all || t.IsActive || t.IsPlayingAudio)).ToList().Select(t => t.RefreshAudioAsync())); }
            catch { }
            finally { busy = false; }
        }, Dispatcher);
        _audioWatch.Start();
    }

    sealed class PageMenuHandler : IContextMenuHandler
    {
        readonly MainWindow _window;
        public PageMenuHandler(MainWindow window) => _window = window;

        // Le modèle est gardé (vidé, le moteur n'afficherait aucun menu) : RunContextMenu le remplace par celui de Plume
        public void OnBeforeContextMenu(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, IContextMenuParams parameters, IMenuModel model) { }

        public bool OnContextMenuCommand(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, IContextMenuParams parameters,
            CefMenuCommand commandId, CefEventFlags eventFlags) => false;

        public void OnContextMenuDismissed(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame) { }

        public bool RunContextMenu(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, IContextMenuParams parameters,
            IMenuModel model, IRunContextMenuCallback callback)
        {
            // Les paramètres ne vivent que pendant l'appel : on copie ce qui sert
            string frameKey = "", frameUrl = "";
            try { if (frame is { IsValid: true } && !frame.IsMain) { frameKey = frame.Identifier ?? ""; frameUrl = frame.Url ?? ""; } } catch { }
            var info = new MenuInfo(parameters.LinkUrl ?? "", parameters.SourceUrl ?? "", parameters.SelectionText ?? "",
                parameters.IsEditable, parameters.MediaType == ContextMenuMediaType.Image, parameters.PageUrl ?? "", frameKey, frameUrl);
            if (!callback.IsDisposed) callback.Cancel();
            Engine.OnUi(() => _window.ShowPageMenu(browser, info));
            return true;
        }
    }

    sealed record MenuInfo(string Link, string Source, string Selection, bool Editable, bool Image, string Page, string FrameKey = "", string FrameUrl = "");

    void ShowPageMenu(IBrowser browser, MenuInfo info)
    {
        var menu = new ContextMenu { MinWidth = 240 };
        void Add(string header, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            item.Click += (_, _) => { try { action(); } catch { } };
            menu.Items.Add(item);
        }
        void Separator() { if (menu.Items.Count > 0 && menu.Items[^1] is not System.Windows.Controls.Separator) menu.Items.Add(new System.Windows.Controls.Separator()); }
        IFrame? Focused() { try { return browser.FocusedFrame ?? browser.MainFrame; } catch { return null; } }
        bool web(string u) => u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || u.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

        if (web(info.Link))
        {
            Add("Ouvrir le lien dans un nouvel onglet", () => _ = NewTab(info.Link, activate: false));
            Add("Ouvrir le lien dans un onglet privé", () => _ = NewTab(info.Link, isPrivate: true));
            Add("Copier l'adresse du lien", () => Clipboard.SetText(info.Link));
            Separator();
        }
        if (info.Image && web(info.Source))
        {
            Add("Ouvrir l'image dans un nouvel onglet", () => _ = NewTab(info.Source, activate: false));
            Add("Enregistrer l'image…", () => browser.GetHost()?.StartDownload(info.Source));
            Add("Copier l'adresse de l'image", () => Clipboard.SetText(info.Source));
            Separator();
        }
        if (info.Editable)
        {
            Add("Annuler", () => Focused()?.Undo());
            Separator();
            Add("Couper", () => Focused()?.Cut(), info.Selection != "");
            Add("Copier", () => Focused()?.Copy(), info.Selection != "");
            Add("Coller", () => Focused()?.Paste());
            Add("Tout sélectionner", () => Focused()?.SelectAll());
            Separator();
        }
        else if (info.Selection != "")
        {
            var text = info.Selection.Trim();
            var shown = text.Length > 24 ? text[..24] + "…" : text;
            Add("Copier", () => Focused()?.Copy());
            Add($"Rechercher « {shown} »", () => _ = NewTab(App.Settings.SearchUrl + Uri.EscapeDataString(text)));
            Separator();
        }
        if (info.Link == "" && !info.Image && !info.Editable && info.Selection == "")
        {
            Add("Précédent", () => _active?.GoBack(), _active?.CanGoBack == true);
            Add("Suivant", () => _active?.GoForward(), _active?.CanGoForward == true);
            Add("Actualiser", () => _active?.Reload());
            Separator();
            Add("Capture de la page", () => _ = TakeSnapshot());
            Add("Imprimer…", () => _active?.Print());
            Separator();
        }
        try
        {
            int frameId = 0;
            if (info.FrameKey != "" && _active != null)
                using (var f = browser.GetFrameByIdentifier(info.FrameKey)) frameId = Math.Max(0, FrameIds.Of(_active.ExtId, f));
            ExtensionMenus.AddTo(menu, new ExtensionMenus.Target(_active, info.Page, info.FrameUrl != "" ? info.FrameUrl : info.Page, frameId,
                info.Link, info.Source, info.Selection, info.Editable, info.Image));
            Separator();
        }
        catch { }
        Add("Inspecter (Ctrl+Maj+I)", () => _active?.ShowDevTools());
        menu.IsOpen = true;
    }
}
