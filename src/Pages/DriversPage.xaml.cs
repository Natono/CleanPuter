using System.Windows;
using CleanPuter.Core;

namespace CleanPuter.Pages;

public partial class DriversPage : PageBase
{
    List<DriverUpdate> _updates = [];
    protected override Action? Refresher => Load;
    public DriversPage() => InitializeComponent();

    protected override void FirstShown() => Load();
    async void Load()
    {
        List<Driver> list = [];
        await Work("Lecture des pilotes…", (_, _) =>
        {
            list = Drivers.Installed();
            return Fmt.Count(list.Count, "pilote", "pilotes") + " hors Microsoft. Clique sur Rechercher pour les mises à jour.";
        }, () => Installed.ItemsSource = list);
    }

    async void Search_Click(object sender, RoutedEventArgs e) => await Work("Windows Update cherche, ça peut prendre plusieurs minutes…", (_, ct) =>
    {
        _updates = Task.Run(Drivers.Updates).WaitAsync(ct).GetAwaiter().GetResult(); // a Windows Update search cannot be interrupted: stop waiting for it
        return _updates.Count == 0 ? "Tes pilotes sont à jour selon Windows Update." : Fmt.Count(_updates.Count, "mise à jour trouvée", "mises à jour trouvées") + ".";
    }, () => Updates.ItemsSource = _updates);

    async void Install_Click(object sender, RoutedEventArgs e)
    {
        var ids = _updates.Where(u => u.Checked).Select(u => u.UpdateId).ToList();
        if (ids.Count == 0) { Status = "Lance une recherche et coche au moins un pilote."; return; }
        if (Dialogs.Ask($"Installer {Fmt.Count(ids.Count, "pilote", "pilotes")} ?", "Sauvegarde les pilotes ou crée un point de restauration avant. L'écran peut clignoter. En continuant, tu acceptes les licences des fabricants.", "Installer") != 0) return;
        await Work("Téléchargement et installation…", (_, _) => Drivers.Install(ids) ? "Installé. Redémarre le PC pour terminer." : "Installé.");
    }

    async void Backup_Click(object sender, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.OpenFolderDialog { Title = "Où enregistrer les pilotes ?" };
        if (d.ShowDialog() == true) await Work("Copie des pilotes…", (_, _) => { Drivers.Backup(d.FolderName); return "Pilotes enregistrés dans " + d.FolderName; });
    }
}
