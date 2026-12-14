using System.ComponentModel;
using System.IO.Enumeration;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CleanPuter.Core;

namespace CleanPuter.Pages;

public sealed class TreeRow(Node node, int depth, bool open)
{
    public Node Node => node;
    public Thickness Indent => new(depth * 16 + 4, 0, 0, 0);
    public string Arrow => open ? "" : "";
    public Visibility ArrowVisibility => node.Children is { Length: > 0 } ? Visibility.Visible : Visibility.Hidden;
    public string Icon => node.IsDir ? "" : node.CloudOnly ? "" : "";
    public Brush Color => node.IsDir ? (Brush)Application.Current.FindResource("TextFillColorSecondaryBrush") : Palette.BrushOf(node.Ext);
    double Share => node.Parent is { Size: > 0 } p ? (double)node.Size / p.Size : 1;
    public double ShareWidth => Math.Round(Share * 52);
    public string ShareText => Share.ToString("P0");
    public override string ToString() => node.Name;
}

public sealed record FileType(string Ext, long Size, int Count)
{
    public string Label => Ext.Length == 0 ? "(sans extension)" : Ext;
    public Brush Color => Palette.BrushOf(Ext);
}

public sealed record Crumb(Node Node, string Label, Visibility Arrow) { public override string ToString() => Label; }

public sealed record DriveChoice(string Path, string Label) { public override string ToString() => Label; }

public partial class DiskPage : PageBase
{
    readonly BulkList<TreeRow> _rows = [];
    readonly HashSet<Node> _open = [];
    Node? _lastRoot;
    string _sort = "Size"; bool _ascending, _syncing; int _search;

    protected override Action? Refresher => () => { LoadDrives(); if (ScanState.Root is { } r) Scan(r.Name); };
    public DiskPage()
    {
        InitializeComponent();
        Tree.ItemsSource = _rows;
        LoadDrives();
        Map.Picked += Select;
        Map.Opened += Zoom;
        Map.Hovered += n => ShowPath(n ?? Current);
        Map.MenuAsked += _ => Tree.ContextMenu!.IsOpen = true;
        Tree.ContextMenu = BuildMenu();
        Tree.SizeChanged += (_, e) =>
        {
            FilesColumn.Visibility = e.NewSize.Width >= 500 ? Visibility.Visible : Visibility.Collapsed;
            DateColumn.Visibility = e.NewSize.Width >= 600 ? Visibility.Visible : Visibility.Collapsed;
        };
        ScanState.Changed += OnScan;
        OnScan();
    }

    void LoadDrives()
    {
        var keep = (Drives.SelectedItem as DriveChoice)?.Path;
        Drives.ItemsSource = DriveInfo.GetDrives().Where(d => d.IsReady).Select(d => new DriveChoice(d.Name, $"{d.Name.TrimEnd('\\')}  {Fmt.Size(d.AvailableFreeSpace)} libres sur {Fmt.Size(d.TotalSize)}")).ToList();
        Drives.SelectedIndex = Math.Max(0, Drives.Items.Cast<DriveChoice>().ToList().FindIndex(d => d.Path == keep));
    }

    Node? Current => (Tree.SelectedItem as TreeRow)?.Node;
    List<Node> Selection => [.. Tree.SelectedItems.Cast<TreeRow>().Select(r => r.Node).Where(n => n != ScanState.Root)];

    void Scan_Click(object sender, RoutedEventArgs e) { if (Drives.SelectedItem is DriveChoice d) Scan(d.Path); }
    void Folder_Click(object sender, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.OpenFolderDialog { Title = "Dossier à analyser" };
        if (d.ShowDialog() == true) Scan(d.FolderName);
    }

    async void Scan(string path) => await Work("Lecture du disque…", (p, ct) => ScanState.Run(path, p, ct));

    void OnScan()
    {
        if (ScanState.Root is not { } root) return;
        if (_lastRoot != root) { _open.Clear(); _open.Add(root); _lastRoot = root; }
        Welcome.Visibility = Visibility.Collapsed; Results.Visibility = Visibility.Visible;
        var types = root.AllFiles().GroupBy(f => f.Ext).Select(g => new FileType(g.Key, g.Sum(f => f.Size), g.Count())).OrderByDescending(t => t.Size).ToList();
        Palette.Assign(types.Select(t => t.Ext));
        Types.ItemsSource = types;
        Legend.ItemsSource = types.Take(8).ToList();
        Zoom(Map.Root is { } zoomed && zoomed.IsUnder(root) ? zoomed : root);
        Rebuild();
        Find();
    }

    // ---------------------------------------------------------------- tree

    IEnumerable<Node> Sorted(Node n)
    {
        IEnumerable<Node> kids = n.Children!;
        if (_sort == "Size" && !_ascending) return kids; // already in that order
        Func<Node, IComparable> key = _sort switch { "Name" => c => c.Name, "Files" => c => c.Files, "Modified" => c => c.Modified, _ => c => c.Size };
        return _ascending ? kids.OrderBy(key) : kids.OrderByDescending(key);
    }

    void Rebuild(Node? select = null)
    {
        if (ScanState.Root is not { } root) return;
        select ??= Current;
        var list = new List<TreeRow>();
        void Add(Node n, int depth)
        {
            bool open = n.IsDir && _open.Contains(n);
            list.Add(new(n, depth, open));
            if (open) foreach (var c in Sorted(n)) Add(c, depth + 1);
        }
        Add(root, 0);
        _syncing = true;
        _rows.Reset(list);
        _syncing = false;
        Tree.SelectedItem = select == null ? null : list.FirstOrDefault(r => r.Node == select);
    }

    void Select(Node n)
    {
        bool hidden = false;
        for (var p = n.Parent; p != null; p = p.Parent) hidden |= _open.Add(p);
        if (hidden) Rebuild(n); else Tree.SelectedItem = _rows.FirstOrDefault(r => r.Node == n);
        if (Tree.SelectedItem is { } row) Tree.ScrollIntoView(row);
    }

    void Toggle(Node n) { if (!_open.Remove(n)) _open.Add(n); Rebuild(); }
    void Toggle_Click(object sender, RoutedEventArgs e) => Toggle(((TreeRow)((FrameworkElement)sender).DataContext).Node);

    void Tree_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not TreeRow r || e.ChangedButton != MouseButton.Left) return;
        if (r.Node.IsDir) Toggle(r.Node); else Try(() => Sys.Reveal(r.Node.FullPath));
    }

    void Tree_Sorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        _ascending = _sort == e.Column.SortMemberPath ? !_ascending : e.Column.SortMemberPath == "Name";
        _sort = e.Column.SortMemberPath;
        foreach (var c in Tree.Columns) c.SortDirection = null;
        e.Column.SortDirection = _ascending ? ListSortDirection.Ascending : ListSortDirection.Descending;
        Rebuild();
    }

    void Tree_KeyDown(object sender, KeyEventArgs e)
    {
        if (Current is not { } n) return;
        if (e.Key == Key.Right && n.IsDir && !_open.Contains(n)) Toggle(n);
        else if (e.Key == Key.Left && _open.Contains(n)) Toggle(n);
        else if (e.Key == Key.Left && n.Parent != null) Select(n.Parent);
        else if (e.Key == Key.Delete) Delete(Selection);
        else if (e.Key == Key.Enter) Try(() => Sys.Reveal(n.FullPath));
        else return;
        e.Handled = true;
    }

    void Tree_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        Map.Selected = Current;
        ShowPath(Current);
        ZoomIn.IsEnabled = Current != null;
        DeleteButton.IsEnabled = Selection.Count > 0;
    }

    void ShowPath(Node? n) { if (n != null && !Busy) Status = $"{n.FullPath}  ·  {Fmt.Size(n.Size)}"; }

    // ---------------------------------------------------------------- map, types, search

    void Zoom(Node? n)
    {
        if (n == null || ScanState.Root == null) return;
        Map.Root = n.IsDir ? n : n.Parent;
        ZoomOut.IsEnabled = Map.Root != ScanState.Root;
        var path = new List<Node>();
        for (var p = Map.Root; p != null; p = p.Parent) path.Insert(0, p);
        // Long paths keep the root and the last folders; what is skipped hides behind "…".
        Crumbs.ItemsSource = path.Where((_, i) => i == 0 || i >= path.Count - 3).Select((p, i) =>
            new Crumb(p, i == 1 && path.Count > 4 ? "…" : p.Name, i == 0 ? Visibility.Collapsed : Visibility.Visible)).ToList();
    }
    void Crumb_Click(object sender, RoutedEventArgs e) => Zoom(((Crumb)((FrameworkElement)sender).DataContext).Node);
    void Legend_Click(object sender, RoutedEventArgs e)
    {
        var t = ((FrameworkElement)sender).DataContext;
        Types.SelectedItem = Types.SelectedItem == t ? null : t;
    }
    void ZoomIn_Click(object sender, RoutedEventArgs e) => Zoom(Current);
    void ZoomOut_Click(object sender, RoutedEventArgs e) => Zoom(Map.Root?.Parent);
    void Types_SelectionChanged(object sender, SelectionChangedEventArgs e) => Map.Highlight = (Types.SelectedItem as FileType)?.Ext;

    async void Search_Changed(object sender, TextChangedEventArgs e)
    {
        int id = ++_search;
        await Task.Delay(250);
        if (id == _search) Find();
    }

    async void Find()
    {
        int id = ++_search; var text = Search.Text.Trim();
        if (ScanState.Root is not { } root) return;
        var pattern = text.IndexOfAny(['*', '?']) >= 0 ? text : $"*{text}*";
        var found = await Task.Run(() => root.AllFiles().Where(f => text.Length == 0 || FileSystemName.MatchesSimpleExpression(pattern, f.Name)).OrderByDescending(f => f.Size).Take(300).ToList());
        if (id == _search) Found.ItemsSource = found;
    }

    void Found_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (Found.SelectedItem is Node n && n.IsUnder(ScanState.Root!)) Select(n); }
    void Found_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete) return;
        e.Handled = true;
        Delete([.. Found.SelectedItems.Cast<Node>()]);
    }

    // ---------------------------------------------------------------- actions

    ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();
        void Item(string header, Action<Node> action)
        {
            var i = new MenuItem { Header = header };
            i.Click += (_, _) => { if (Current is { } n) Try(() => action(n)); };
            menu.Items.Add(i);
        }
        Item("Ouvrir", n => Sys.Open(n.FullPath));
        Item("Afficher dans l'Explorateur", n => Sys.Reveal(n.FullPath));
        Item("Ouvrir un terminal ici", n => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe")
        { WorkingDirectory = (n.IsDir ? n : n.Parent!).FullPath, UseShellExecute = true })?.Dispose());
        Item("Copier le chemin", n => Clipboard.SetText(n.FullPath));
        menu.Items.Add(new Separator());
        Item("Zoomer dans la carte", Zoom);
        Item("Relire ce dossier", n => Rescan(n.IsDir ? n : n.Parent!));
        Item("Compresser (NTFS)", n =>
        {
            if (!n.IsDir || SafeDelete.WhyBlocked(n.FullPath) != null) { Status = "Choisis un dossier ordinaire, hors de Windows et des dossiers essentiels."; return; }
            if (Dialogs.Ask("Compresser ce dossier ?", n.FullPath + "\n\nLes fichiers restent utilisables normalement, avec un accès un peu plus lent.", "Compresser") == 0) DiskTools.Compress(n.FullPath);
        });
        menu.Items.Add(new Separator());
        Item("Supprimer…", _ => Delete(Selection));
        return menu;
    }

    async void Rescan(Node n)
    {
        Node? fresh = null;
        await Work("Relecture…", (_, ct) => { fresh = new Scanner().Scan(n.FullPath, ct); return "Dossier relu."; }, () => { n.ReplaceWith(fresh!); ScanState.Forget([]); });
    }

    void Delete_Click(object sender, RoutedEventArgs e) => Delete(Selection);

    async void Delete(List<Node> nodes)
    {
        // A file inside a selected folder goes with the folder.
        nodes = [.. nodes.Where(n => !nodes.Any(o => o != n && n.IsUnder(o)))];
        if (nodes.Count == 0 || Busy) return;
        var paths = nodes.Select(n => n.FullPath).ToList();
        if (paths.Select(SafeDelete.WhyBlocked).FirstOrDefault(w => w != null) is { } why) { Status = why; return; }
        if (!Dialogs.Delete(paths, nodes.Sum(n => n.Size), out bool permanent)) return;
        await Work("Suppression…", (p, ct) =>
        {
            try { return Dialogs.Summary(paths.Count, Dialogs.DeleteAll(paths, permanent, p, ct)); }
            finally { Dispatcher.Invoke(() => ScanState.Forget(nodes)); }
        });
    }

    async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (ScanState.Root is not { } root) { Status = "Lance d'abord une analyse."; return; }
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "CSV|*.csv", FileName = "cleanputer.csv" };
        if (d.ShowDialog() != true) return;
        await Work("Export…", (_, ct) =>
        {
            using var w = new StreamWriter(d.FileName, false, new UTF8Encoding(true));
            w.WriteLine("Chemin;Type;Octets;Fichiers;Modifié");
            void Write(Node n, string path)
            {
                ct.ThrowIfCancellationRequested();
                w.WriteLine($"\"{path}\";{(n.IsDir ? "Dossier" : "Fichier")};{n.Size};{n.Files};{n.Modified.ToLocalTime():yyyy-MM-dd HH:mm}");
                foreach (var c in n.Children ?? []) Write(c, Path.Combine(path, c.Name));
            }
            Write(root, root.FullPath);
            return "Liste enregistrée : " + d.FileName;
        });
    }
}
