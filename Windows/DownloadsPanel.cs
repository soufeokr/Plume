using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Plume;

/// <summary>Contenu de la fenêtre flottante « Téléchargements ».</summary>
public class DownloadsPanel : DockPanel
{
    readonly DownloadManager _mgr;
    readonly StackPanel _list = new() { Margin = new Thickness(12, 10, 12, 10) };
    readonly TextBlock _empty;
    readonly Dictionary<DownloadItem, Row> _rows = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    bool _dirty = true;

    public DownloadsPanel(DownloadManager mgr)
    {
        _mgr = mgr;

        var folderButton = Ui.TextButton("Ouvrir le dossier", "GhostButton", (_, _) => DownloadManager.OpenFolder());
        var clearButton = Ui.TextButton("Vider la liste", "GhostButton", (_, _) => _mgr.ClearFinished());
        clearButton.Margin = new Thickness(8, 0, 0, 0);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 10, 12, 0) };
        bar.Children.Add(folderButton);
        bar.Children.Add(clearButton);
        SetDock(bar, Dock.Top);

        _empty = Ui.Text("Aucun téléchargement pour l'instant.", 12.5, "TextDim");
        _empty.Margin = new Thickness(0, 20, 0, 0);
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _list.Children.Add(_empty);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list };
        Children.Add(bar);
        Children.Add(scroll);

        _mgr.Changed += () => _dirty = true;
        // Le rafraîchissement ne tourne que quand la fenêtre est visible
        _timer.Tick += (_, _) => { if (_dirty) Refresh(); };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { Refresh(); _timer.Start(); } else _timer.Stop();
        };
    }

    public void Refresh()
    {
        _dirty = false;

        foreach (var gone in _rows.Keys.Where(k => !_mgr.Items.Contains(k)).ToList())
        {
            _list.Children.Remove(_rows[gone].Root);
            _rows.Remove(gone);
        }
        foreach (var item in _mgr.Items)
            if (!_rows.ContainsKey(item))
            {
                var row = new Row(item, _mgr);
                _rows[item] = row;
            }

        // ordre : le plus récent en haut
        int pos = 0;
        foreach (var item in _mgr.Items)
        {
            var row = _rows[item];
            if (_list.Children.IndexOf(row.Root) != pos)
            {
                _list.Children.Remove(row.Root);
                _list.Children.Insert(pos, row.Root);
            }
            row.Update();
            pos++;
        }
        _empty.Visibility = _mgr.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    sealed class Row
    {
        public Border Root { get; }
        readonly DownloadItem _item;
        readonly DownloadManager _mgr;
        readonly TextBlock _name, _status;
        readonly System.Windows.Controls.ProgressBar _bar;
        readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        DownloadStatus? _builtFor;

        public Row(DownloadItem item, DownloadManager mgr)
        {
            _item = item;
            _mgr = mgr;
            _name = Ui.Text(item.FileName, 13, "TextMain", weight: FontWeights.SemiBold);
            _name.ToolTip = item.Source;
            _status = Ui.Text("", 11.5, "TextDim");
            _bar = new System.Windows.Controls.ProgressBar { Maximum = 1, Margin = new Thickness(0, 8, 0, 6) };
            _bar.SetResourceReference(FrameworkElement.StyleProperty, "GxProgress");

            var stack = new StackPanel();
            stack.Children.Add(_name);
            stack.Children.Add(_bar);
            stack.Children.Add(_status);
            stack.Children.Add(_buttons);
            _buttons.Margin = new Thickness(0, 6, 0, 0);

            Root = Ui.Card(stack);
        }

        public void Update()
        {
            _name.Text = _item.FileName;
            _bar.Value = _item.Total > 0 ? _item.Progress : (_item.Status == DownloadStatus.Done ? 1 : 0);
            _bar.IsIndeterminate = false;
            _bar.Visibility = _item.Status is DownloadStatus.Done or DownloadStatus.Cancelled ? Visibility.Collapsed : Visibility.Visible;

            _status.Text = _item.Status switch
            {
                DownloadStatus.Active =>
                    $"{Ui.Size(_item.Received)}{(_item.Total > 0 ? " / " + Ui.Size(_item.Total) : "")}  ·  {Ui.Speed(_item.Speed)}" +
                    (_item.SecondsLeft is double s ? $"  ·  {Ui.Duration(s)}" : ""),
                DownloadStatus.Paused => $"En pause  ·  {Ui.Size(_item.Received)}{(_item.Total > 0 ? " / " + Ui.Size(_item.Total) : "")}",
                DownloadStatus.Done => $"Terminé  ·  {Ui.Size(_item.Total > 0 ? _item.Total : _item.Received)}",
                DownloadStatus.Cancelled => "Annulé",
                _ => "Échec du téléchargement",
            };

            if (_builtFor != _item.Status) { BuildButtons(); _builtFor = _item.Status; }
        }

        void BuildButtons()
        {
            _buttons.Children.Clear();
            switch (_item.Status)
            {
                case DownloadStatus.Active:
                    _buttons.Children.Add(Ui.IconButton("I_Pause", "Pause", (_, _) => _mgr.Pause(_item), 28));
                    _buttons.Children.Add(Ui.IconButton("I_Close", "Annuler", (_, _) => _mgr.Cancel(_item), 28));
                    break;
                case DownloadStatus.Paused:
                    _buttons.Children.Add(Ui.IconButton("I_Play", "Reprendre", (_, _) => _mgr.Resume(_item), 28));
                    _buttons.Children.Add(Ui.IconButton("I_Close", "Annuler", (_, _) => _mgr.Cancel(_item), 28));
                    break;
                case DownloadStatus.Done:
                    _buttons.Children.Add(Ui.IconButton("I_External", "Ouvrir le fichier", (_, _) => DownloadManager.OpenFile(_item), 28));
                    _buttons.Children.Add(Ui.IconButton("I_Folder", "Afficher dans le dossier", (_, _) => DownloadManager.ShowInFolder(_item), 28));
                    _buttons.Children.Add(Ui.IconButton("I_Trash", "Retirer de la liste", (_, _) => _mgr.Remove(_item), 28));
                    break;
                default:
                    _buttons.Children.Add(Ui.IconButton("I_Trash", "Retirer de la liste", (_, _) => _mgr.Remove(_item), 28));
                    break;
            }
        }
    }
}
