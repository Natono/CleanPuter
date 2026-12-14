using System.Windows;
using CleanPuter.Core;

namespace CleanPuter.Pages;

public partial class UpdatesPage : PageBase
{
    List<AppUpdate> _updates = [];
    protected override Action? Refresher => Refresh;
    public UpdatesPage() => InitializeComponent();
    protected override void FirstShown() => Refresh();
    void All_Click(object sender, RoutedEventArgs e) => _updates.ForEach(u => u.Checked = true);

    async void Refresh() => await Work("Recherche des mises à jour…", (_, ct) =>
    {
        _updates = Apps.Updates(ct);
        Apps.FindIcons(_updates);
        return _updates.Count == 0 ? "Tout est à jour." : Fmt.Count(_updates.Count, "mise à jour disponible", "mises à jour disponibles") + ".";
    }, () => Grid.ItemsSource = _updates);

    async void Update_Click(object sender, RoutedEventArgs e)
    {
        var todo = _updates.Where(u => u.Checked).ToList();
        if (todo.Count == 0) { Status = "Coche au moins une application."; return; }
        if (Dialogs.Ask($"Mettre à jour {Fmt.Count(todo.Count, "application", "applications")} ?", "Ferme-les d'abord. En continuant, tu acceptes les conditions de licence de leurs éditeurs.", "Mettre à jour") != 0) return;
        await Work("Mise à jour…", (p, ct) =>
        {
            int ok = 0;
            foreach (var u in todo)
            {
                p.Report($"Mise à jour de {u.Name}…");
                u.State = "En cours…";
                bool done = false;
                try { done = Apps.Update(u, ct); if (done) ok++; }
                finally { u.State = done ? "À jour" : "Échec"; u.Checked = !done; }
            }
            return $"{ok} sur {todo.Count} mises à jour.";
        });
    }
}
