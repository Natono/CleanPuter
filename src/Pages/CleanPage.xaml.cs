using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using CleanPuter.Core;

namespace CleanPuter.Pages;

public partial class CleanPage : PageBase
{
    bool _resetting;

    protected override Action? Refresher => async () => await Run(false);
    public CleanPage()
    {
        InitializeComponent();
        WindowsRules.ItemsSource = Grouped(Cleaner.Rules.Where(r => !r.App));
        AppRules.ItemsSource = Grouped(Cleaner.Rules.Where(r => r.App));
        foreach (var r in Cleaner.Rules) r.PropertyChanged += (_, _) => { if (!_resetting) Try(Cleaner.SaveSelection); };
    }

    static ListCollectionView Grouped(IEnumerable<Rule> rules)
    {
        var v = new ListCollectionView(rules.ToList());
        v.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Rule.Group)));
        return v;
    }

    void Default_Click(object sender, RoutedEventArgs e)
    {
        _resetting = true;
        foreach (var r in Cleaner.Rules) r.Checked = r.Default;
        _resetting = false;
        Try(Cleaner.SaveSelection, "Sélection conseillée rétablie.");
    }

    async void Analyse_Click(object sender, RoutedEventArgs e) => await Run(false);

    async void Clean_Click(object sender, RoutedEventArgs e)
    {
        var risky = Cleaner.Rules.Where(r => r.Checked && r.Warning != null).Select(r => $"• {r.Group} · {r.Name} : {r.Warning}").ToList();
        var text = "Les fichiers effacés ici ne passent pas par la corbeille." + (risky.Count > 0 ? "\n\n" + string.Join("\n", risky) : "");
        if (Dialogs.Ask("Nettoyer la sélection ?", text, "Nettoyer") == 0) await Run(true);
    }

    async Task Run(bool clean)
    {
        var rules = Cleaner.Rules.Where(r => r.Checked).ToList();
        if (rules.Count == 0) { Status = "Coche au moins un élément."; return; }
        List<CleanResult> results = [];
        await Work(clean ? "Nettoyage…" : "Analyse…", (p, ct) =>
        {
            results = Cleaner.Process(rules, clean, p, ct);
            return clean ? "Nettoyage terminé. Les fichiers encore utilisés ont été laissés." : "Analyse terminée, rien n'a été supprimé.";
        }, () =>
        {
            Total.Text = Fmt.Size(results.Sum(r => r.Bytes)) + (clean ? " libérés" : " à libérer");
            int skipped = results.Count(r => r.Skipped != null);
            TotalText.Text = Fmt.Count(results.Sum(r => r.Count), "élément", "éléments") + (skipped > 0 ? $", {Fmt.Count(skipped, "catégorie ignorée", "catégories ignorées")}" : "");
            Results.ItemsSource = results.Where(r => r.Count > 0 || r.Skipped != null || r.Failed > 0).OrderByDescending(r => r.Bytes).ToList();
            Results.SelectedIndex = 0;
        });
    }

    void Results_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        Files.ItemsSource = (Results.SelectedItem as CleanResult)?.Files.OrderByDescending(f => f.Size).ToList();
    void Files_DoubleClick(object sender, MouseButtonEventArgs e) { if (Files.SelectedItem is Junk j) Try(() => Sys.Reveal(j.Path)); }
}
