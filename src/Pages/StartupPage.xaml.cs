using System.Windows;
using System.Windows.Controls;
using CleanPuter.Core;

namespace CleanPuter.Pages;

public partial class StartupPage : PageBase
{
    List<AutoStart> _all = [];

    protected override Action? Refresher => Refresh;
    public StartupPage()
    {
        InitializeComponent();
        Kinds.ItemsSource = new[] { Startup.Programs, Startup.Tasks, Startup.Services, Startup.Menus };
        Kinds.SelectedIndex = 0;
    }

    protected override void FirstShown() => Refresh();

    async void Refresh() => await Work("Lecture…", (_, _) =>
    {
        _all = Startup.All();
        return $"{Fmt.Count(_all.Count(a => a.Enabled), "élément actif", "éléments actifs")} sur {_all.Count}, hors Windows.";
    }, Show);

    void Show() => Grid.ItemsSource = _all.Where(a => a.Kind == (string)Kinds.SelectedItem).OrderByDescending(a => a.Enabled).ThenBy(a => a.Name).ToList();
    void Kinds_Changed(object sender, SelectionChangedEventArgs e) => Show();

    List<AutoStart> Selected => [.. Grid.SelectedItems.Cast<AutoStart>()];

    void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowToggle();
    void ShowToggle()
    {
        Toggle.IsEnabled = Selected.Count > 0;
        Toggle.Content = Selected.Count == 0 || Selected.Any(a => a.Enabled) ? "Désactiver" : "Activer";
    }

    async void Toggle_Click(object sender, RoutedEventArgs e)
    {
        var items = Selected; bool on = !items.Any(a => a.Enabled);
        await Work("Modification…", (_, _) =>
        {
            foreach (var a in items) a.Set(on);
            return $"{Fmt.Count(items.Count, "élément", "éléments")} {(on ? "réactivé(s)" : "désactivé(s)")}, au prochain démarrage.";
        });
        ShowToggle();
    }

    async void Delete_Click(object sender, RoutedEventArgs e)
    {
        var items = Selected.Where(a => a.Delete != null).ToList();
        if (items.Count == 0) { Status = "Choisis un programme ou une tâche. Les services et le menu contextuel se désactivent seulement."; return; }
        if (Dialogs.Ask($"Supprimer {Fmt.Count(items.Count, "entrée", "entrées")} ?", string.Join("\n", items.Take(8).Select(a => a.Name)) + "\n\nUne sauvegarde est créée. Le programme lui-même n'est pas supprimé.", "Supprimer") != 0) return;
        await Work("Suppression…", (_, _) => { foreach (var a in items) { a.Delete!(); _all.Remove(a); } return "Entrées supprimées."; });
        Show();
    }
}
