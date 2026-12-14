using System.Windows;
using CleanPuter.Core;

namespace CleanPuter.Pages;

public partial class BrowsersPage : PageBase
{
    List<string> _domains = [];
    protected override Action? Refresher => Load;
    public BrowsersPage() => InitializeComponent();

    protected override void Shown() => Load();
    async void Load()
    {
        List<BrowserExtension> list = [];
        await Work("Lecture des navigateurs…", (_, _) =>
        {
            list = Extensions.Find(); _domains = Cleaner.CookieDomains();
            return Fmt.Count(list.Count, "extension", "extensions") + ". Les cookies d'un navigateur ouvert ne peuvent pas être lus.";
        }, () => { Grid.ItemsSource = list; Show(); });
    }

    void Show()
    {
        var keep = Settings.Current.KeepCookies;
        Kept.ItemsSource = keep.Order().ToList();
        Found.ItemsSource = _domains.Where(d => !keep.Any(k => d == k || d.EndsWith("." + k))).ToList();
    }

    void Keep_Click(object sender, RoutedEventArgs e)
    {
        var typed = Domain.Text.Trim().ToLowerInvariant();
        if (typed.Length > 0 && !Cleaner.IsDomain(typed)) { Status = "Écris un nom de site, par exemple exemple.fr."; return; }
        var add = Found.SelectedItems.Cast<string>().Concat(typed.Length > 0 ? [typed] : []).Where(Cleaner.IsDomain).ToList();
        Try(() => { Settings.Current.KeepCookies = [.. Settings.Current.KeepCookies.Union(add)]; Settings.Current.Save(); }, "Liste enregistrée.");
        Domain.Clear(); Show();
    }

    void Drop_Click(object sender, RoutedEventArgs e)
    {
        var drop = Kept.SelectedItems.Cast<string>().ToList();
        Try(() => { Settings.Current.KeepCookies.RemoveAll(drop.Contains); Settings.Current.Save(); }, "Liste enregistrée.");
        Show();
    }

    void Manage_Click(object sender, RoutedEventArgs e)
    {
        if (Grid.SelectedItem is BrowserExtension x) Try(() => Extensions.Manage(x), $"Si le navigateur ouvre une page vide, colle cette adresse : {x.ManageUrl}");
        else Status = "Choisis une extension.";
    }
}
