using System.Collections.ObjectModel;
using System.Windows;
using CleanPuter.Core;

namespace CleanPuter.Pages;

public sealed record HealthCard(string Icon, string Title, string Text, string Action, string Page);

public partial class HealthPage : PageBase
{
    readonly ObservableCollection<HealthCard> _cards = [];
    long _junk;

    protected override Action? Refresher => Refresh;
    public HealthPage() { InitializeComponent(); Cards.ItemsSource = _cards; }
    protected override void FirstShown() => Refresh();
    void Card_Click(object sender, RoutedEventArgs e) => MainWindow.Navigate(((HealthCard)((FrameworkElement)sender).DataContext).Page);

    void ShowDisk()
    {
        var d = new DriveInfo(Sys.WinDir[..1]);
        FreeText.Text = Fmt.Size(d.AvailableFreeSpace) + " libres";
        DiskText.Text = $"sur {Fmt.Size(d.TotalSize)}, disque {d.Name.TrimEnd('\\')}";
        UsedColumn.Width = new(Math.Max(0, d.TotalSize - d.TotalFreeSpace - _junk), GridUnitType.Star);
        JunkColumn.Width = _junk > 0 ? new(_junk, GridUnitType.Star) : new(0);
        FreeColumn.Width = new(d.TotalFreeSpace, GridUnitType.Star);
    }

    static List<Rule> Selection() => [.. Cleaner.Rules.Where(r => r.Checked && (!r.Admin || Sys.IsAdmin))];

    async void Refresh()
    {
        if (Busy) return;
        _junk = 0; _cards.Clear(); ShowDisk();
        CleanButton.IsEnabled = false; CleanButton.Content = "Analyse en cours…";
        var rules = Selection();
        void Card(HealthCard c) => Dispatcher.Invoke(() => _cards.Add(c));
        await Work("Recherche des fichiers inutiles…", (p, ct) =>
        {
            var junk = Cleaner.Process(rules, false, p, ct);
            Dispatcher.Invoke(() =>
            {
                _junk = junk.Sum(r => r.Bytes); ShowDisk();
                CleanButton.IsEnabled = _junk > 0;
                CleanButton.Content = _junk > 0 ? $"Nettoyer {Fmt.Size(_junk)}" : "Rien à nettoyer";
            });
            var open = junk.Where(r => r.Skipped != null && r.Rule.Process != null).Select(r => r.Rule.Group).Distinct().ToList();
            if (open.Count > 0) Card(new("", "Des applications sont ouvertes", $"Leurs caches ne sont pas comptés : {string.Join(", ", open)}.", "Voir le détail", "Nettoyage"));

            bool scanned = ScanState.Root != null;
            Card(new("", scanned ? "Suggestions prêtes" : "Trouver les gros fichiers inutiles",
                "Vieux projets, installateurs, copies, fichiers oubliés : une analyse complète du disque les repère.", scanned ? "Voir" : "Analyser", "Suggestions"));

            p.Report("Programmes au démarrage…");
            int on = Startup.GetPrograms().Count(s => s.Enabled);
            Card(new("", Fmt.Count(on, "programme se lance au démarrage", "programmes se lancent au démarrage"),
                on > 6 ? "C'est beaucoup. Désactiver ceux que tu n'utilises pas tous les jours accélère l'ouverture de session." : "C'est raisonnable.", "Gérer", "Démarrage"));

            p.Report("Traces de navigation…");
            int cookies = Cleaner.Process(Cleaner.Rules.Where(r => r.Id.EndsWith(".cookies")), false, null, ct).Where(r => r.Skipped == null).Sum(r => r.Count);
            if (cookies > 0) Card(new("", Fmt.Count(cookies, "cookie enregistré", "cookies enregistrés"), "Hors sites à conserver, dans les navigateurs fermés. À toi de choisir ce qui part.", "Choisir", "Nettoyage"));

            p.Report("Mises à jour des applications…");
            try
            {
                int updates = Apps.Updates(ct).Count;
                Card(new("", updates == 0 ? "Applications à jour" : Fmt.Count(updates, "application à mettre à jour", "applications à mettre à jour"),
                    updates == 0 ? "Rien à faire." : "Les mises à jour corrigent souvent des failles de sécurité.", "Voir", "Mises à jour"));
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Card(new("", "Mises à jour non vérifiées", "winget, l'outil d'installation de Windows, n'a pas répondu.", "Voir", "Mises à jour"));
            }
            return "Bilan terminé.";
        });
        if (!CleanButton.IsEnabled && _junk == 0) CleanButton.Content = "Rien à nettoyer";
    }

    async void Clean_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) { Status = "Attends la fin du bilan."; return; }
        var rules = Selection();
        var risky = rules.Where(r => r.Warning != null).Select(r => $"• {r.Group} · {r.Name} : {r.Warning}").ToList();
        if (risky.Count > 0 && Dialogs.Ask("Nettoyer la sélection ?", string.Join("\n", risky), "Nettoyer") != 0) return;
        await Work("Nettoyage…", (p, ct) =>
        {
            long freed = Cleaner.Process(rules, true, p, ct).Sum(r => r.Bytes);
            return Fmt.Size(freed) + " libérés. Les fichiers encore utilisés ont été laissés.";
        }, () => { _junk = 0; ShowDisk(); CleanButton.IsEnabled = false; CleanButton.Content = "C'est propre"; });
    }
}
