using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using CleanPuter.Core;
using Forms = System.Windows.Forms;

namespace CleanPuter;

public partial class App : Application
{
    static Mutex? _single;
    static EventWaitHandle? _wake;
    Forms.NotifyIcon? _tray;
    readonly DispatcherTimer _browserTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    readonly DispatcherTimer _junkTimer = new() { Interval = TimeSpan.FromMinutes(30) };
    readonly HashSet<string> _openBrowsers = [];

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Contains("--clean"))
        {
            Cleaner.Process(Cleaner.Rules.Where(r => r.Checked && (!r.Admin || Sys.IsAdmin)), true);
            Shutdown();
            return;
        }
        _single = new Mutex(true, @"Local\CleanPuter", out bool first);
        if (!first)
        {
            try { EventWaitHandle.OpenExisting(@"Local\CleanPuter.Wake").Set(); }
            catch (Exception x) when (x is WaitHandleCannotBeOpenedException or UnauthorizedAccessException) { }
            Shutdown();
            return;
        }
        _wake = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\CleanPuter.Wake");
        ThreadPool.RegisterWaitForSingleObject(_wake, (_, _) => Dispatcher.Invoke(() => ShowMain()), null, -1, false);

        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(System.Windows.Markup.XmlLanguage.GetLanguage(System.Globalization.CultureInfo.CurrentCulture.IetfLanguageTag)));
        Forms.Application.EnableVisualStyles();
        DispatcherUnhandledException += (_, x) => { x.Handled = true; Dialogs.Error(x.Exception); };
        _browserTimer.Tick += (_, _) => WatchBrowsers();
        _junkTimer.Tick += (_, _) => WatchJunk();
        ApplyMonitoring();
        if (!e.Args.Contains("--tray") || !Settings.Current.Monitor)
            ShowMain(e.Args.FirstOrDefault(a => a.StartsWith("--page="))?[7..]);
    }

    public void ShowMain(string? page = null)
    {
        MainWindow ??= NewWindow();
        MainWindow.Show();
        if (MainWindow.WindowState == WindowState.Minimized) MainWindow.WindowState = WindowState.Normal;
        MainWindow.Activate();
        if (page != null) ((MainWindow)MainWindow).Go(page);
    }

    MainWindow NewWindow()
    {
        var w = new MainWindow();
        w.Closing += (_, e) =>
        {
            if (Settings.Current.Monitor) { e.Cancel = true; w.Hide(); }
            else Quit();
        };
        return w;
    }

    void Quit() { _tray?.Dispose(); _tray = null; Shutdown(); }

    public void RestartAsAdmin(string? page = null)
    {
        _single?.Dispose(); // lets the elevated copy take over
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, page == null ? "" : $"\"--page={page}\"") { UseShellExecute = true, Verb = "runas" })?.Dispose();
            Quit();
        }
        catch (System.ComponentModel.Win32Exception) { _single = new Mutex(true, @"Local\CleanPuter"); }
    }

    // ---------------------------------------------------------------- real-time monitoring

    public void ApplyMonitoring()
    {
        bool on = Settings.Current.Monitor;
        _browserTimer.IsEnabled = on && Settings.Current.BrowserClosed > 0;
        _junkTimer.IsEnabled = on;
        if (!on) { _tray?.Dispose(); _tray = null; return; }
        if (_tray != null) return;
        using var icon = GetResourceStream(new Uri("app.ico", UriKind.Relative)).Stream;
        _tray = new() { Icon = new System.Drawing.Icon(icon), Text = "CleanPuter", Visible = true, ContextMenuStrip = new() };
        _tray.ContextMenuStrip.Items.Add("Ouvrir CleanPuter", null, (_, _) => ShowMain());
        _tray.ContextMenuStrip.Items.Add("Nettoyer maintenant", null, async (_, _) => await AutoClean(Cleaner.Rules.Where(r => r.Checked)));
        _tray.ContextMenuStrip.Items.Add("Quitter", null, (_, _) => Quit());
        _tray.DoubleClick += (_, _) => ShowMain();
        _tray.BalloonTipClicked += (_, _) => ShowMain("Nettoyage");
    }

    void Notify(string title, string text) => _tray?.ShowBalloonTip(5000, title, text, Forms.ToolTipIcon.None);

    async Task AutoClean(IEnumerable<Rule> rules)
    {
        var list = rules.ToList();
        var done = await Task.Run(() => Cleaner.Process(list, true));
        Notify("Nettoyage terminé", $"{Fmt.Size(done.Sum(r => r.Bytes))} libérés.");
    }

    async void WatchJunk()
    {
        var rules = Cleaner.Rules.Where(r => r.Checked).ToList();
        long size = await Task.Run(() => Cleaner.Process(rules, false).Sum(r => r.Bytes));
        if (size < Settings.Current.MonitorMb * 1024L * 1024) return;
        if (Settings.Current.MonitorCleans) await AutoClean(rules);
        else Notify($"{Fmt.Size(size)} à nettoyer", "Clique pour voir le détail.");
    }

    async void WatchBrowsers()
    {
        foreach (var group in Cleaner.Rules.Where(r => r.Id.Split('.')[0] is "chrome" or "edge" or "brave" or "vivaldi" or "opera" or "firefox").GroupBy(r => r.Process!))
        {
            if (Sys.IsRunning(group.Key)) { _openBrowsers.Add(group.Key); continue; }
            if (!_openBrowsers.Remove(group.Key)) continue;
            var name = group.First().Group;
            if (Settings.Current.BrowserClosed == 2) await AutoClean(group.Where(r => r.Checked));
            else Notify($"{name} est fermé", "Clique pour nettoyer ses traces.");
        }
    }
}
