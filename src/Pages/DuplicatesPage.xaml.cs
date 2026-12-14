using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using CleanPuter.Core;

namespace CleanPuter.Pages;

public partial class DuplicatesPage : PageBase
{
    readonly ObservableCollection<string> _folders;
    List<DuplicateFile> _all = [];

    protected override Action? Refresher => Search;
    public DuplicatesPage()
    {
        InitializeComponent();
        _folders = new(new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        }.Where(Directory.Exists));
        Folders.ItemsSource = _folders;
        Show();
    }

    void Add_Click(object sender, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.OpenFolderDialog { Multiselect = true };
        if (d.ShowDialog() == true) foreach (var f in d.FolderNames.Except(_folders).ToList()) _folders.Add(f);
    }
    void Remove_Click(object sender, RoutedEventArgs e) { if (Folders.SelectedItem is string f) _folders.Remove(f); }

    void Search_Click(object sender, RoutedEventArgs e) => Search();
    async void Search()
    {
        var roots = _folders.ToList(); long min = long.Parse((string)((ComboBoxItem)MinSize.SelectedItem).Tag);
        if (roots.Count == 0) { Status = "Ajoute au moins un dossier."; return; }
        List<DuplicateFile> found = [];
        await Work("Recherche…", (p, ct) =>
        {
            found = Duplicates.Find(roots, min, p, ct);
            return found.Count == 0 ? "Aucun doublon." : Fmt.Count(found.DistinctBy(f => f.Group).Count(), "groupe de doublons", "groupes de doublons") + ".";
        }, () => { foreach (var f in found) f.PropertyChanged += (_, _) => Count(); _all = found; Show(); });
    }

    void Show()
    {
        var v = new ListCollectionView(_all);
        v.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DuplicateFile.Group)));
        Grid.ItemsSource = v;
        Count();
    }

    void Count()
    {
        long size = _all.Where(f => f.Checked).Sum(f => f.Size);
        DeleteButton.IsEnabled = size > 0;
        DeleteButton.Content = size > 0 ? $"Supprimer {Fmt.Size(size)}" : "Supprimer les copies";
    }

    void Keep(Func<IEnumerable<DuplicateFile>, DuplicateFile?> pick)
    {
        foreach (var g in _all.GroupBy(f => f.Group).ToList())
        {
            var kept = pick(g);
            foreach (var f in g) f.Checked = kept != null && f != kept;
        }
    }
    void KeepOldest_Click(object sender, RoutedEventArgs e) => Keep(g => g.MinBy(f => f.Modified));
    void KeepNewest_Click(object sender, RoutedEventArgs e) => Keep(g => g.MaxBy(f => f.Modified));
    void None_Click(object sender, RoutedEventArgs e) => Keep(_ => null);
    void Grid_DoubleClick(object sender, MouseButtonEventArgs e) { if (Grid.SelectedItem is DuplicateFile f) Try(() => Sys.Reveal(f.FullPath)); }

    async void Delete_Click(object sender, RoutedEventArgs e)
    {
        var files = Duplicates.Deletable(_all); var paths = files.Select(f => f.FullPath).ToList();
        if (paths.Count == 0 || !Dialogs.Delete(paths, files.Sum(f => f.Size), out bool permanent)) return;
        await Work("Suppression…", (p, ct) => Dialogs.Summary(paths.Count, Dialogs.DeleteAll(paths, permanent, p, ct)));
        _all = [.. _all.Where(f => File.Exists(f.FullPath)).GroupBy(f => f.Group).Where(g => g.Count() > 1).SelectMany(g => g)];
        Show();
    }
}
