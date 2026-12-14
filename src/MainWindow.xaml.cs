using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CleanPuter.Core;
using CleanPuter.Pages;

namespace CleanPuter;

/// <summary>A class, not a record: its hash must not change once the page is created, or the list loses the selection.</summary>
public sealed class NavItem(string title, string icon, string group, Func<PageBase> create)
{
    public string Title => title;
    public string Icon => icon;
    public string Group => group;
    public PageBase Page => field ??= create();
    public override string ToString() => title; // read out by screen readers
}

public partial class MainWindow : Window
{
    readonly List<NavItem> _items =
    [
        new("Bilan", "", "Analyser", () => new HealthPage()),
        new("Carte du disque", "", "Analyser", () => new DiskPage()),
        new("Suggestions", "", "Analyser", () => new SuggestionsPage()),
        new("Doublons", "", "Analyser", () => new DuplicatesPage()),
        new("Nettoyage", "", "Nettoyer", () => new CleanPage()),
        new("Récupération", "\uE81C", "Nettoyer", () => new RecoveryPage()),
        new("Registre", "", "Nettoyer", () => new RegistryPage()),
        new("Applications", "", "Optimiser", () => new AppsPage()),
        new("Mises à jour", "", "Optimiser", () => new UpdatesPage()),
        new("Démarrage", "", "Optimiser", () => new StartupPage()),
        new("Mise en sommeil", "", "Optimiser", () => new OptimizerPage()),
        new("Matériel", "\uE7F8", "Système", () => new HardwarePage()),
        new("Pilotes", "", "Système", () => new DriversPage()),
        new("Navigateurs", "", "Système", () => new BrowsersPage()),
        new("Disques et restauration", "", "Système", () => new SystemPage()),
        new("Réglages", "", "Système", () => new SettingsPage()),
    ];

    void Stop_Click(object sender, RoutedEventArgs e) => ((RunningTask)((FrameworkElement)sender).DataContext).Page.Stop();
    void Task_Click(object sender, RoutedEventArgs e) => Go(((RunningTask)((FrameworkElement)sender).DataContext).Page.Title);

    public MainWindow()
    {
        InitializeComponent();
        var view = new ListCollectionView(_items);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(NavItem.Group)));
        Nav.ItemsSource = view;
        Nav.SelectedIndex = 0;
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.F5) { (Host.Content as PageBase)?.RefreshNow(); e.Handled = true; } };
        Tasks.ItemsSource = PageBase.Running;
        PageBase.Running.CollectionChanged += (_, _) => TaskbarItemInfo.ProgressState = PageBase.Running.Count > 0 ? System.Windows.Shell.TaskbarItemProgressState.Indeterminate : System.Windows.Shell.TaskbarItemProgressState.None;
        if (Sys.IsAdmin) Admin.Visibility = Visibility.Collapsed;
    }

    public void Go(string title) { if (_items.FirstOrDefault(i => i.Title == title) is { } item) Nav.SelectedItem = item; }
    public static void Navigate(string title) => ((MainWindow)Application.Current.MainWindow).Go(title);

    void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (Nav.SelectedItem is NavItem i) Host.Content = i.Page; }
    void Admin_Click(object sender, RoutedEventArgs e) => ((App)Application.Current).RestartAsAdmin();
}
