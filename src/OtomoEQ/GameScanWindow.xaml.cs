using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using OtomoEQ.Core;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace OtomoEQ;

/// <summary>Lists installed games and adds the ticked ones to profiles.</summary>
sealed partial class GameScanWindow : Window
{
    internal sealed class Row(Game game, Profile? owner)
    {
        public Game Game { get; } = game;
        public bool Chosen { get; set; }
        public bool Free => owner is null;
        public string Detail => string.Join(", ", Game.Exes.Select(Path.GetFileName)) + (owner is null ? $"  ({(Game.Source == "Windows" ? "seen by Windows" : Game.Source)})" : $"  (already in {owner.Name})");
        public override string ToString() => Game.Name;
    }
    sealed record Target(string Text, Profile? Profile);

    readonly TrayApp _host;
    readonly CancellationTokenSource _cancel = new();
    readonly List<Row> _rows = [];

    public GameScanWindow(TrayApp host, Func<List<Game>>? scan = null)
    {
        _host = host;
        InitializeComponent();
        TargetBox.ItemsSource = host.Profiles.Profiles.Where(p => p != host.Profiles.Default)
            .Select(p => new Target(p.Name, p)).Prepend(new("A new profile for each game", null)).ToList();
        TargetBox.SelectedIndex = 0;
        GameList.ItemsSource = _rows;
        CollectionViewSource.GetDefaultView(_rows).Filter = r => FilterBox.Text.Trim() is var t
            && (((Row)r).Game.Name.Contains(t, StringComparison.CurrentCultureIgnoreCase) || ((Row)r).Game.Exes.Any(e => e.Contains(t, StringComparison.OrdinalIgnoreCase)));
        Loaded += async (_, _) =>
        {
            await Scan(scan ?? (() => GameScan.All((done, all) => Dispatcher.BeginInvoke(() => { if (!FolderButton.IsEnabled) StatusText.Text = $"Looking through {all} games... {done * 100 / Math.Max(1, all)}%"; }), _cancel.Token)));
            if (IsActive) FilterBox.Focus(); // focusing a control would also bring the window to the front
        };
        Closed += (_, _) => _cancel.Cancel();
    }

    async Task Scan(Func<List<Game>> find)
    {
        FolderButton.IsEnabled = false;
        StatusText.Text = "Looking for games...";
        string? problem = null;
        int before = _rows.Count;
        try
        {
            foreach (var g in await Task.Run(find))
                if (!_rows.Any(r => r.Game.Folder.Equals(g.Folder, StringComparison.OrdinalIgnoreCase)))
                    _rows.Add(new(g, g.Exes.Select(_host.Owner).FirstOrDefault(o => o is not null)));
        }
        catch (OperationCanceledException) { return; } // the window was closed
        catch (Exception e) { problem = e is AggregateException { InnerException: { } inner } ? inner.Message : e.Message; }
        if (_cancel.IsCancellationRequested) return;
        _rows.Sort((a, b) => string.Compare(a.Game.Name, b.Game.Name, StringComparison.CurrentCultureIgnoreCase));
        FolderButton.IsEnabled = true;
        CollectionViewSource.GetDefaultView(_rows).Refresh();
        StatusText.Text = problem is not null ? "The scan stopped early: " + problem
            : _rows.Count == before ? (before == 0 ? "No games found. Try scanning the folder where you keep them." : "Nothing new in that folder.")
            : $"Found {_rows.Count} games. Tick the ones you want a profile for.";
    }

    async void Folder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a game's folder, or a folder that holds several games" };
        if (dialog.ShowDialog(this) == true) await Scan(() => GameScan.InFolder(dialog.FolderName, _cancel.Token));
    }

    void Filter_TextChanged(object sender, TextChangedEventArgs e)
    {
        FilterHint.Visibility = FilterBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        CollectionViewSource.GetDefaultView(_rows).Refresh();
    }

    void Game_Click(object sender, RoutedEventArgs e) => ShowCount();

    void GameList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || GameList.SelectedItem is not Row { Free: true } row || e.OriginalSource is not ListBoxItem) return;
        row.Chosen = !row.Chosen;
        GameList.Items.Refresh();
        ShowCount();
        e.Handled = true;
    }

    internal void ShowCount()
    {
        int n = _rows.Count(r => r.Chosen);
        AddButton.IsEnabled = n > 0;
        AddButton.Content = n switch { 0 => "Add", 1 => "Add 1 game", _ => $"Add {n} games" };
    }

    void Add_Click(object sender, RoutedEventArgs e)
    {
        AddChosen();
        Close();
    }

    internal void AddChosen() => _host.AddGames(_rows.Where(r => r.Chosen).Select(r => r.Game), ((Target)TargetBox.SelectedItem).Profile);
    internal IReadOnlyList<Row> Rows => _rows;
}
