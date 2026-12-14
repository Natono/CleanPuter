using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using CleanPuter.Core;

namespace CleanPuter.Pages;

public partial class SettingsPage : PageBase
{
    readonly bool _ready;

    public SettingsPage()
    {
        InitializeComponent();
        var s = Settings.Current;
        Day.ItemsSource = new[] { "lundi", "mardi", "mercredi", "jeudi", "vendredi", "samedi", "dimanche" };
        Monitor.IsChecked = s.Monitor; MonitorMb.Text = s.MonitorMb.ToString(); MonitorAction.SelectedIndex = s.MonitorCleans ? 1 : 0; BrowserClosed.SelectedIndex = s.BrowserClosed;
        KeepRecent.IsChecked = s.KeepRecentTemp; AllUsers.IsChecked = s.AllUsers;
        Passes.SelectedItem = Passes.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.SecurePasses.ToString()) ?? Passes.Items[0];
        ShowLists();
        _ready = true;
    }

    protected override async void FirstShown() => await Work("", (_, _) => Schedule.Exists() ? "Un nettoyage programmé est actif." : "Aucun nettoyage programmé.");

    void ShowLists() { Include.ItemsSource = Settings.Current.Include.ToList(); Exclude.ItemsSource = Settings.Current.Exclude.ToList(); }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        if (!int.TryParse(MonitorMb.Text, out int mb) || mb < 1) { Status = "Le seuil doit être un nombre de mégaoctets."; return; }
        Try(() =>
        {
            var s = Settings.Current;
            bool changed = s.Monitor != (Monitor.IsChecked == true);
            s.Monitor = Monitor.IsChecked == true; s.MonitorMb = mb; s.MonitorCleans = MonitorAction.SelectedIndex == 1; s.BrowserClosed = BrowserClosed.SelectedIndex;
            s.KeepRecentTemp = KeepRecent.IsChecked == true; s.AllUsers = AllUsers.IsChecked == true; s.SecurePasses = int.Parse((string)((ComboBoxItem)Passes.SelectedItem).Tag);
            s.Save();
            if (changed) Schedule.AtLogon(s.Monitor);
            ((App)Application.Current).ApplyMonitoring();
        }, "Enregistré.");
    }

    void Frequency_Changed(object sender, SelectionChangedEventArgs e) { if (Day != null) Day.Visibility = Frequency.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed; }

    async void Schedule_Click(object sender, RoutedEventArgs e)
    {
        var frequency = (string?)((ComboBoxItem)Frequency.SelectedItem).Tag; int day = Day.SelectedIndex;
        if (!TimeSpan.TryParseExact(Time.Text.Trim(), @"h\:mm", CultureInfo.InvariantCulture, out var time)) { Status = "Écris l'heure sous la forme 12:30."; return; }
        await Work("Planification…", (_, _) =>
        {
            if (frequency == null) { Schedule.Remove(); return "Nettoyage programmé arrêté."; }
            Schedule.Set(frequency, day, time);
            return "Nettoyage programmé enregistré.";
        });
    }

    void AddTo(List<string> list, bool include)
    {
        var d = new Microsoft.Win32.OpenFolderDialog();
        if (d.ShowDialog() != true || list.Contains(d.FolderName)) return;
        if (include && SafeDelete.WhyBlocked(d.FolderName) is { } why) { Status = why; return; }
        list.Add(d.FolderName);
        Try(Settings.Current.Save, "Enregistré.");
        ShowLists();
    }

    void RemoveFrom(List<string> list, ListBox box)
    {
        if (box.SelectedItem is not string f) return;
        list.Remove(f);
        Try(Settings.Current.Save, "Enregistré.");
        ShowLists();
    }

    void AddInclude_Click(object sender, RoutedEventArgs e) => AddTo(Settings.Current.Include, true);
    void RemoveInclude_Click(object sender, RoutedEventArgs e) => RemoveFrom(Settings.Current.Include, Include);
    void AddExclude_Click(object sender, RoutedEventArgs e) => AddTo(Settings.Current.Exclude, false);
    void RemoveExclude_Click(object sender, RoutedEventArgs e) => RemoveFrom(Settings.Current.Exclude, Exclude);
    void Unignore_Click(object sender, RoutedEventArgs e) => Try(() => { Settings.Current.IgnoredSuggestions.Clear(); Settings.Current.Save(); }, "Toutes les suggestions reviendront à la prochaine analyse.");
}
