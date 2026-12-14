using System.Windows;
using CleanPuter.Core;

namespace CleanPuter.Pages;

public partial class OptimizerPage : PageBase
{
    protected override Action? Refresher => async () => await Refresh();
    public OptimizerPage() => InitializeComponent();
    protected override async void FirstShown() => await Refresh();

    Task Refresh(string before = "")
    {
        List<BackgroundApp> apps = [];
        return Work("Recherche des applications en arrière-plan…", (_, _) =>
        {
            apps = Optimizer.Find();
            var active = apps.Where(a => a is { Asleep: false, Protected: false }).ToList();
            return before + $"{Fmt.Count(active.Count, "application tourne toute seule", "applications tournent toutes seules")} et occupent {Fmt.Size(active.Sum(a => a.Memory))} de mémoire.";
        }, () => Grid.ItemsSource = apps);
    }

    async Task Apply(Func<BackgroundApp, bool> which, Action<BackgroundApp> action, string done)
    {
        var apps = Grid.SelectedItems.Cast<BackgroundApp>().Where(which).ToList();
        if (apps.Count == 0) { Status = "Choisis dans la liste une application concernée."; return; }
        bool ok = false;
        await Work("Modification…", (_, _) => { foreach (var a in apps) action(a); return done; }, () => ok = true);
        if (ok) await Refresh(done + " ");
    }

    async void Sleep_Click(object sender, RoutedEventArgs e) => await Apply(a => a is { Asleep: false, Protected: false }, Optimizer.Sleep, "En sommeil dès le prochain démarrage.");
    async void Wake_Click(object sender, RoutedEventArgs e) => await Apply(a => a.Asleep, Optimizer.Wake, "Réveillée.");
}
