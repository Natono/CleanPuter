using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CleanPuter.Core;

namespace CleanPuter.Pages;

/// <summary>A live figure. Without a percentage it has no bar.</summary>
public sealed record Tile(string Label, string Value, string Detail, double? Percent = null)
{
    public Visibility Bar => Percent == null ? Visibility.Collapsed : Visibility.Visible;
}

public partial class HardwarePage : PageBase
{
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    List<SpecSection> _sections = [];

    protected override Action? Refresher => Load;
    public HardwarePage()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => Live();
        IsVisibleChanged += (_, _) => { _timer.IsEnabled = IsVisible; if (IsVisible) Live(); };
    }

    protected override void FirstShown() => Load();

    async void Load()
    {
        List<SpecSection> found = [];
        await Work("Lecture du matériel…", (p, ct) => { found = Hardware.Read(p, ct); return "Aucun réglage n'est modifié ici."; }, () =>
        {
            int keep = Math.Max(0, Sections.SelectedIndex);
            Sections.ItemsSource = _sections = found;
            Sections.SelectedIndex = Math.Min(keep, found.Count - 1);
        });
    }

    void Live()
    {
        var (used, total) = Hardware.Ram();
        double cpu = Hardware.CpuLoad(), ram = 100.0 * used / total;
        var disk = new DriveInfo(Sys.WinDir[..1]);
        Tiles.ItemsSource = new Tile[]
        {
            new("Processeur", $"{cpu:0} %", $"{Environment.ProcessorCount} processeurs logiques", cpu),
            new("Mémoire", $"{ram:0} %", $"{Fmt.Size(used)} sur {Fmt.Size(total)}", ram),
            new("Disque " + disk.Name.TrimEnd('\\'), $"{100.0 * (disk.TotalSize - disk.AvailableFreeSpace) / disk.TotalSize:0} %", $"{Fmt.Size(disk.AvailableFreeSpace)} libres", 100.0 * (disk.TotalSize - disk.AvailableFreeSpace) / disk.TotalSize),
            new("Allumé depuis", Hardware.Uptime(TimeSpan.FromMilliseconds(Environment.TickCount64)), "Un redémarrage règle bien des lenteurs"),
        };
    }

    void Sections_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Sections.SelectedItem is not SpecSection s) return;
        Heading.Text = s.Title;
        Lines.ItemsSource = s.Items;
        Scroller.ScrollToTop();
    }

    void Copy_Click(object sender, RoutedEventArgs e) => Try(() => Clipboard.SetText(Hardware.ToText(_sections)), "Fiche copiée. Elle contient le numéro de série et les adresses réseau : relis-la avant de la partager.");

    void Export_Click(object sender, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "Texte|*.txt", FileName = "materiel.txt" };
        if (d.ShowDialog() == true) Try(() => File.WriteAllText(d.FileName, Hardware.ToText(_sections)), "Fiche enregistrée. Elle contient le numéro de série et les adresses réseau : relis-la avant de la partager.");
    }
}
