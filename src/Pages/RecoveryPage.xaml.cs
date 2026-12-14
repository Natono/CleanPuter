using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using CleanPuter.Core;

namespace CleanPuter.Pages;

public sealed record FileKind(string Label, params string[] Exts) { public override string ToString() => Label; }

public partial class RecoveryPage : PageBase
{
    List<LostFile> _all = [];
    string _drive = ""; int _search, _preview;
    readonly BulkList<LostFile> _shown = [];

    protected override Action? Refresher => () => { LoadDrives(); if (_drive.Length > 0) Scan(); };
    public RecoveryPage()
    {
        InitializeComponent();
        Files.ItemsSource = _shown;
        LoadDrives();
        Kind.ItemsSource = new FileKind[]
        {
            new("Tous les types"), new("Images", "jpg", "jpeg", "png", "gif", "bmp", "webp", "heic", "tif", "tiff", "psd", "svg", "cr2", "nef", "arw", "dng"),
            new("Vidéos", "mp4", "mov", "avi", "mkv", "webm", "wmv", "m4v", "mts"), new("Musique et sons", "mp3", "wav", "flac", "m4a", "ogg", "wma", "aac"),
            new("Documents", "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "odt", "ods", "odp", "txt", "rtf", "csv", "md", "msg", "pst"), new("Archives", "zip", "7z", "rar", "gz", "tar", "iso"),
        };
        Kind.SelectedIndex = 0;
        NeedAdmin.Visibility = Sys.IsAdmin ? Visibility.Collapsed : Visibility.Visible;
    }

    void LoadDrives()
    {
        var keep = (Drives.SelectedItem as DriveChoice)?.Path;
        Drives.ItemsSource = DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable)
            .Select(d => new DriveChoice(d.Name, $"{d.Name.TrimEnd('\\')} {d.VolumeLabel} ({d.DriveFormat})")).ToList();
        Drives.SelectedIndex = Math.Max(0, Drives.Items.Cast<DriveChoice>().ToList().FindIndex(d => d.Path == keep));
    }

    void Admin_Click(object sender, RoutedEventArgs e) => ((App)Application.Current).RestartAsAdmin(Title);

    void Scan_Click(object sender, RoutedEventArgs e) => Scan();
    async void Scan()
    {
        if (Drives.SelectedItem is not DriveChoice d) return;
        bool deep = Deep.IsChecked == true; var found = new List<LostFile>();
        await Work("Ouverture du disque…", (p, ct) =>
        {
            using var v = new RawVolume(d.Path);
            string end = "";
            try
            {
                if (v.IsNtfs) found.AddRange(Recovery.FromTable(v, d.Path, p, ct));
                if (deep || !v.IsNtfs) Recovery.FromContent(v, found, p, ct); // other file systems keep no usable trace of deleted files here
            }
            catch (OperationCanceledException) when (found.Count > 0) { end = " Recherche arrêtée avant la fin."; }
            int good = found.Count(f => f.State != LostState.Lost);
            return $"{Fmt.Count(found.Count, "fichier supprimé", "fichiers supprimés")}, dont {good:N0} à tenter." + end + (good == 0 && !deep ? " Essaie l'analyse approfondie." : "");
        }, () =>
        {
            _all = [.. found.OrderBy(f => f.State).ThenByDescending(f => f.When)];
            _drive = d.Path;
            foreach (var f in _all) f.PropertyChanged += (_, _) => RestoreButton.IsEnabled = _all.Any(x => x.Checked);
            RestoreButton.IsEnabled = false;
            Welcome.Visibility = Visibility.Collapsed; Results.Visibility = Visibility.Visible;
            Filter();
        });
    }

    void Filter()
    {
        var text = Search.Text.Trim(); var exts = (Kind.SelectedItem as FileKind)?.Exts ?? []; bool hide = HideLost.IsChecked == true;
        _shown.Reset(_all.Where(f => (!hide || f.State != LostState.Lost) && (exts.Length == 0 || exts.Contains(f.Ext))
            && (text.Length == 0 || f.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase) || f.Folder.Contains(text, StringComparison.CurrentCultureIgnoreCase))));
    }
    void Filter_Click(object sender, RoutedEventArgs e) => Filter();
    void Kind_Changed(object sender, SelectionChangedEventArgs e) => Filter();
    async void Search_Changed(object sender, TextChangedEventArgs e)
    {
        int id = ++_search;
        await Task.Delay(250);
        if (id == _search) Filter();
    }

    async void Files_Changed(object sender, SelectionChangedEventArgs e)
    {
        int id = ++_preview;
        Preview.Source = null; NoPreview.Visibility = Visibility.Visible;
        if (Files.SelectedItem is not LostFile f) { FileName.Text = FileDetail.Text = ""; return; }
        FileName.Text = f.Name;
        FileDetail.Text = $"{Fmt.Size(f.Size)} · {f.StateText}\n{f.Folder}";
        NoPreview.Text = "Pas d'aperçu pour ce fichier.";
        if (f.Ext is not ("jpg" or "jpeg" or "png" or "gif" or "bmp" or "webp" or "tif" or "tiff" or "heic") || f.Size > 50 << 20) return;
        var drive = _drive;
        var image = await Task.Run(() =>
        {
            try
            {
                using var v = new RawVolume(drive);
                var s = new MemoryStream();
                Recovery.Extract(v, f, s);
                s.Position = 0;
                var b = new BitmapImage();
                b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.DecodePixelWidth = 480; b.StreamSource = s; b.EndInit();
                b.Freeze();
                return b;
            }
            catch (Exception) { return null; } // whatever is left on the disk may be anything: no picture, no message
        });
        if (id != _preview) return;
        if (image == null) { NoPreview.Text = "Image illisible : son contenu est sans doute abîmé."; return; }
        Preview.Source = image; NoPreview.Visibility = Visibility.Collapsed;
    }

    async void Restore_Click(object sender, RoutedEventArgs e)
    {
        var files = _all.Where(f => f.Checked).ToList();
        if (files.Count == 0) return;
        var d = new Microsoft.Win32.OpenFolderDialog { Title = "Où enregistrer les fichiers récupérés ?" };
        if (d.ShowDialog() != true) return;
        var folder = d.FolderName;
        if (string.Equals(Path.GetPathRoot(Path.GetFullPath(folder)), _drive, StringComparison.OrdinalIgnoreCase)
            && Dialogs.Ask("Enregistrer sur le même disque ?", $"Tu récupères des fichiers de {_drive} vers {folder}. La copie peut écraser ceux que tu n'as pas encore récupérés. Une clé USB ou un autre disque est plus sûr.", "Enregistrer quand même") != 0) return;
        await Work("Récupération…", (p, ct) =>
        {
            using var v = new RawVolume(_drive);
            var errors = Recovery.Save(v, files, folder, p, ct);
            return $"{Fmt.Count(files.Count - errors.Count, "fichier enregistré", "fichiers enregistrés")} dans {folder}. Ouvre-les pour vérifier leur contenu." + (errors.Count > 0 ? " " + errors[0] : "");
        });
    }
}
