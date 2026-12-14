using System.Windows;
using System.Windows.Controls;
using CleanPuter.Core;

namespace CleanPuter.Pages;

public partial class SystemPage : PageBase
{
    protected override Action? Refresher => Load;
    public SystemPage() => InitializeComponent();

    protected override void Shown() => Load();
    async void Load()
    {
        int keep = Math.Max(0, DriveList.SelectedIndex);
        DriveList.ItemsSource = DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable)
            .Select(d => new DriveChoice(d.Name, $"{d.Name.TrimEnd('\\')}  {d.VolumeLabel}  ({Fmt.Size(d.TotalSize)})")).ToList();
        DriveList.SelectedIndex = Math.Min(keep, DriveList.Items.Count - 1);
        if (Sys.IsAdmin) await Reload();
        else Status = "Les points de restauration et la plupart des outils de disque demandent le mode administrateur.";
    }

    Task Reload(string before = "")
    {
        List<RestorePoint> list = [];
        return Work("Lecture des points de restauration…", (_, _) => { list = Restore.List(); return before + Fmt.Count(list.Count, "point de restauration", "points de restauration") + "."; }, () => Points.ItemsSource = list);
    }

    bool NeedsAdmin()
    {
        if (!Sys.IsAdmin) Status = "Passe d'abord en mode administrateur, avec le bouton en bas à gauche.";
        return !Sys.IsAdmin;
    }

    char Drive => ((DriveChoice)DriveList.SelectedItem).Path[0];
    void Drive_Changed(object sender, SelectionChangedEventArgs e) => WipeAll.IsEnabled = DriveList.SelectedItem != null && Drive != Sys.WinDir[0];

    async void Create_Click(object sender, RoutedEventArgs e)
    {
        if (NeedsAdmin()) return;
        string message = "";
        await Work("Création du point…", (_, _) => message = Restore.Create() ? "Point créé. " : "Windows a ignoré la demande : il n'accepte qu'un point par 24 h. ");
        if (message.Length > 0) await Reload(message);
    }

    async void Delete_Click(object sender, RoutedEventArgs e)
    {
        var list = Points.SelectedItems.Cast<RestorePoint>().ToList();
        if (NeedsAdmin() || list.Count == 0 || Dialogs.Ask($"Supprimer {Fmt.Count(list.Count, "point", "points")} de restauration ?", "Tu ne pourras plus revenir à ces dates. C'est définitif.", "Supprimer") != 0) return;
        bool ok = false;
        await Work("Suppression…", (_, _) => { list.ForEach(Restore.Delete); return ""; }, () => ok = true);
        if (ok) await Reload("Supprimé. ");
    }

    void Restore_Click(object sender, RoutedEventArgs e) => Try(() => Sys.Open("rstrui.exe"));
    void Optimize_Click(object sender, RoutedEventArgs e) { if (!NeedsAdmin()) Try(() => DiskTools.Optimize(Drive)); }
    void Components_Click(object sender, RoutedEventArgs e) { if (!NeedsAdmin()) Try(DiskTools.CleanComponents); }

    void WipeFree_Click(object sender, RoutedEventArgs e)
    {
        if (Dialogs.Ask($"Effacer l'espace libre de {Drive}: ?", "Tes fichiers actuels ne sont pas touchés, mais ceux déjà supprimés ne pourront plus être récupérés. Cela peut durer des heures et use un peu les SSD.", "Effacer l'espace libre") == 0)
            Try(() => DiskTools.WipeFreeSpace(Drive));
    }

    void WipeAll_Click(object sender, RoutedEventArgs e)
    {
        if (NeedsAdmin()) return;
        if (Dialogs.Ask($"Détruire TOUT le contenu de {Drive}: ?", $"{DriveList.SelectedItem}\n\nC'est irréversible. Windows te demandera ensuite de taper le nom du volume pour confirmer.", $"Détruire le contenu de {Drive}:") == 0)
            Try(() => DiskTools.WipeDrive(Drive));
    }
}
