using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using CleanPuter.Core;

namespace CleanPuter.Pages;

public partial class SuggestionsPage : PageBase
{
    List<Suggestion> _all = [];
    Node? _seen;
    protected override Action? Refresher => Scan;
    public SuggestionsPage() => InitializeComponent();

    protected override async void Shown() { if (ScanState.Root != null && ScanState.Root != _seen) await Analyse(); }

    void Scan_Click(object sender, RoutedEventArgs e) => Scan();
    async void Scan()
    {
        var drive = Path.GetPathRoot(ScanState.Root?.Name ?? Sys.WinDir)!;
        bool ok = false;
        await Work("Lecture du disque…", (p, ct) => ScanState.Run(drive, p, ct), () => ok = true);
        if (ok) await Analyse();
    }

    async Task Analyse()
    {
        var root = ScanState.Root!;
        List<string> ignored = [.. Settings.Current.IgnoredSuggestions, .. Settings.Current.Exclude];
        List<Suggestion> found = [];
        await Work("Recherche de ce qui ne sert plus…", (_, ct) =>
        {
            found = new Suggester(root, ignored, DateTime.UtcNow).Run(ct);
            return found.Count == 0 ? "Rien d'inutile trouvé." : $"{Fmt.Size(found.Sum(s => s.Size))} à examiner, dont {Fmt.Size(found.Where(s => s.Level == Confidence.Safe).Sum(s => s.Size))} sans risque.";
        }, () =>
        {
            _all = found; _seen = root;
            foreach (var i in _all.SelectMany(s => s.Items)) i.PropertyChanged += (_, _) => Count();
            foreach (var s in _all) s.Items = [.. s.Items.OrderByDescending(i => i.Size)];
            Show();
        });
    }

    void Show(string? select = null)
    {
        var view = new ListCollectionView(_all);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Suggestion.LevelText)));
        List.ItemsSource = view;
        List.SelectedItem = _all.FirstOrDefault(s => s.Id == select) ?? _all.FirstOrDefault();
        ShowCurrent();
        Empty.Visibility = _all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text = "Rien d'inutile trouvé. Ton disque est bien rangé.";
        ScanButton.Content = "Refaire l'analyse";
        Count();
    }

    List<SuggestedItem> Checked => [.. _all.SelectMany(s => s.Items).Where(i => i.Checked)];

    void Count()
    {
        long size = Checked.Sum(i => i.Size);
        DeleteButton.IsEnabled = size > 0;
        DeleteButton.Content = size > 0 ? $"Supprimer {Fmt.Size(size)}" : "Supprimer la sélection";
    }

    Suggestion? Current => List.SelectedItem as Suggestion;
    void List_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowCurrent();
    void ShowCurrent()
    {
        Detail.DataContext = null; Detail.DataContext = Current;
        Detail.Visibility = Current == null ? Visibility.Collapsed : Visibility.Visible;
        Items.ItemsSource = Current?.Items.ToList();
    }

    void All_Click(object sender, RoutedEventArgs e) => Current?.Items.ForEach(i => i.Checked = true);
    void None_Click(object sender, RoutedEventArgs e) => Current?.Items.ForEach(i => i.Checked = false);
    void Items_DoubleClick(object sender, MouseButtonEventArgs e) { if (Items.SelectedItem is SuggestedItem i) Try(() => Sys.Reveal(i.FullPath)); }

    void Ignore_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } s) return;
        Try(() => { Settings.Current.IgnoredSuggestions.Add(s.Id); Settings.Current.Save(); }, $"« {s.Title} » ne sera plus proposé.");
        _all.Remove(s);
        Show();
    }

    async void Action_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { Action: { } action } s) return;
        if (s.Id == "hiber" && Dialogs.Ask("Désactiver la veille prolongée ?", "Le démarrage rapide de Windows sera désactivé aussi. Pour revenir en arrière : powercfg /hibernate on.", "Désactiver") != 0) return;
        await Work("Action en cours…", (_, _) => { action(); return "C'est fait."; });
    }

    async void Delete_Click(object sender, RoutedEventArgs e)
    {
        var items = Checked;
        var paths = items.Select(i => i.FullPath).ToList();
        if (!Dialogs.Delete(paths, items.Sum(i => i.Size), out bool permanent)) return;
        var selected = Current?.Id;
        await Work("Suppression…", (p, ct) =>
        {
            try { return Dialogs.Summary(paths.Count, Dialogs.DeleteAll(paths, permanent, p, ct)) + (permanent ? "" : " Vide la corbeille pour libérer l'espace."); }
            finally
            {
                Dispatcher.Invoke(() =>
                {
                    ScanState.Forget(items.Select(i => i.Node));
                    foreach (var s in _all) s.Items.RemoveAll(i => !Path.Exists(i.FullPath));
                    _all.RemoveAll(s => s.HasItems && s.Items.Count == 0);
                    Show(selected);
                });
            }
        });
    }
}
