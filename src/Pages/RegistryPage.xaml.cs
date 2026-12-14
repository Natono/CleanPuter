using System.Windows;
using CleanPuter.Core;

namespace CleanPuter.Pages;

public partial class RegistryPage : PageBase
{
    List<RegIssue> _issues = [];
    protected override Action? Refresher => async () => await Scan();
    public RegistryPage() => InitializeComponent();

    async void Scan_Click(object sender, RoutedEventArgs e) => await Scan();

    Task Scan(string before = "") => Work("Lecture du registre…", (p, ct) =>
    {
        _issues = RegistryCleaner.Scan(p, ct);
        return before + (_issues.Count == 0 ? "Aucun problème trouvé." : Fmt.Count(_issues.Count, "entrée orpheline", "entrées orphelines") + ". Les composants COM ne sont pas cochés d'office.");
    }, () => Grid.ItemsSource = _issues);

    void All_Click(object sender, RoutedEventArgs e) => _issues.ForEach(i => i.Checked = true);
    void None_Click(object sender, RoutedEventArgs e) => _issues.ForEach(i => i.Checked = false);
    void Backups_Click(object sender, RoutedEventArgs e) => Try(() => { Directory.CreateDirectory(Sys.BackupDir); Sys.Open(Sys.BackupDir); });

    async void Fix_Click(object sender, RoutedEventArgs e)
    {
        var todo = _issues.Where(i => i.Checked).ToList();
        if (todo.Count == 0) { Status = "Coche au moins une entrée."; return; }
        if (Dialogs.Ask($"Corriger {Fmt.Count(todo.Count, "entrée", "entrées")} ?", "Une sauvegarde est créée avant. Pour tout remettre, double-clique dessus dans le dossier Sauvegardes.", "Corriger") != 0) return;
        string summary = "";
        await Work("Correction…", (_, _) =>
        {
            var (done, errors, _) = RegistryCleaner.Fix(todo);
            return summary = $"{Fmt.Count(done, "entrée corrigée", "entrées corrigées")}." + (errors.Count > 0 ? $" {errors.Count} conservées : {errors[0]} " : " ");
        });
        if (summary.Length > 0) await Scan(summary);
    }
}
