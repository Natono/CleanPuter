using System.Text;
using System.Windows;
using System.Windows.Controls;
using CleanPuter.Core;

namespace CleanPuter.Pages;

public partial class AppsPage : PageBase
{
    List<InstalledApp> _apps = [];
    protected override Action? Refresher => Refresh;
    public AppsPage() => InitializeComponent();
    protected override void FirstShown() => Refresh();

    async void Refresh() => await Work("Lecture des applications…", (p, _) =>
    {
        _apps = Apps.Installed();
        Dispatcher.Invoke(Show);
        p.Report("Applications du Microsoft Store…");
        _apps = [.. _apps.Concat(Apps.StoreApps()).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
        return Fmt.Count(_apps.Count, "application", "applications") + ".";
    }, Show);

    void Show() => Grid.ItemsSource = _apps.Where(a => a.Name.Contains(Filter.Text, StringComparison.CurrentCultureIgnoreCase) || a.Publisher.Contains(Filter.Text, StringComparison.CurrentCultureIgnoreCase)).ToList();
    void Filter_Changed(object sender, TextChangedEventArgs e) => Show();

    InstalledApp? Selected
    {
        get
        {
            if (Grid.SelectedItem is InstalledApp a) return a;
            Status = "Choisis d'abord une application dans la liste.";
            return null;
        }
    }

    async void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } a || Dialogs.Ask($"Désinstaller {a.Name} ?", a.Package != null ? "L'application et ses données seront retirées." : "Son propre désinstallateur va s'ouvrir.", "Désinstaller") != 0) return;
        await Work("Désinstallation…", (_, _) => { Apps.Uninstall(a); return a.Package != null ? a.Name + " est désinstallé." : "Désinstallateur ouvert. Clique sur Actualiser quand il a fini."; });
    }

    void Repair_Click(object sender, RoutedEventArgs e) { if (Selected is { } a) Try(() => Apps.Repair(a), "Réparation lancée par Windows Installer."); }

    void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } a) return;
        if (a.Package != null) { Status = "Les applications du Microsoft Store ne peuvent pas être renommées."; return; }
        var box = new TextBox { Text = a.Name, Margin = new(0, 0, 0, 16) };
        var ok = new Button { Content = "Renommer", IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
        var w = new Window
        {
            Title = "Renommer dans la liste", Width = 420, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            Owner = Window.GetWindow(this), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new(20), Children = { box, ok } },
        };
        ok.Click += (_, _) => w.DialogResult = true;
        w.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        if (w.ShowDialog() == true && box.Text.Trim().Length > 0) Try(() => Apps.Rename(a, box.Text.Trim()), "Renommé.");
    }

    void Entry_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } a) return;
        if (a.Package != null) { Status = "Les applications du Microsoft Store se retirent avec Désinstaller."; return; }
        if (Dialogs.Ask($"Retirer {a.Name} de la liste ?", "Le programme n'est pas désinstallé : seule son entrée disparaît. Une sauvegarde est créée.", "Retirer") == 0)
            Try(() => { Apps.DeleteEntry(a); _apps.Remove(a); Show(); }, "Entrée retirée.");
    }

    void Export_Click(object sender, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "CSV|*.csv", FileName = "applications.csv" };
        if (d.ShowDialog() != true) return;
        static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        Try(() => File.WriteAllLines(d.FileName, _apps.Select(a => $"{Q(a.Name)};{Q(a.Publisher)};{Q(a.Version)};{a.Source};{a.Installed:yyyy-MM-dd};{a.Size}").Prepend("Nom;Éditeur;Version;Origine;Installé;Octets"), new UTF8Encoding(true)), "Liste enregistrée.");
    }
}
