using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using CleanPuter.Core;
using Forms = System.Windows.Forms;

namespace CleanPuter;

/// <summary>Wraps the page: put directly in a list, WPF would draw the page itself instead of its line.</summary>
public sealed class RunningTask(PageBase page) { public PageBase Page => page; }

/// <summary>Common frame of every page: title, actions, content, then a status line with a stop button.</summary>
public class PageBase : ContentControl
{
    static DependencyProperty Prop(string name, Type type, object? value = null) => DependencyProperty.Register(name, type, typeof(PageBase), new PropertyMetadata(value));
    public static readonly DependencyProperty TitleProperty = Prop(nameof(Title), typeof(string)), SubtitleProperty = Prop(nameof(Subtitle), typeof(string)),
        ActionsProperty = Prop(nameof(Actions), typeof(object)), StatusProperty = Prop(nameof(Status), typeof(string), ""), BusyProperty = Prop(nameof(Busy), typeof(bool), false);

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Subtitle { get => (string)GetValue(SubtitleProperty); set => SetValue(SubtitleProperty, value); }
    public object Actions { get => GetValue(ActionsProperty); set => SetValue(ActionsProperty, value); }
    public string Status { get => (string)GetValue(StatusProperty); set => SetValue(StatusProperty, value); }
    public bool Busy { get => (bool)GetValue(BusyProperty); set => SetValue(BusyProperty, value); }

    /// <summary>Pages with a job in progress, shown in the side menu whatever the current page is.</summary>
    public static ObservableCollection<RunningTask> Running { get; } = [];
    public void Stop() => _cts?.Cancel();

    CancellationTokenSource? _cts;
    bool _shown;

    protected PageBase()
    {
        SetResourceReference(StyleProperty, typeof(PageBase));
        Loaded += (_, _) => { if (!_shown) { _shown = true; FirstShown(); } Shown(); };
    }

    /// <summary>Called once, the first time the page is on screen.</summary>
    protected virtual void FirstShown() { }
    protected virtual void Shown() { }

    /// <summary>Reads the data of the page again. Null when there is nothing to read: the button is then hidden.</summary>
    protected virtual Action? Refresher => null;
    public void RefreshNow() { if (!Busy) Refresher?.Invoke(); }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("PART_Stop") is Button stop) stop.Click += (_, _) => Stop();
        if (GetTemplateChild("PART_Refresh") is Button refresh)
        {
            refresh.Click += (_, _) => RefreshNow();
            refresh.Visibility = Refresher == null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    /// <summary>Runs one job at a time off the UI thread and shows its result, or why it failed, in the status line.</summary>
    protected async Task Work(string status, Func<IProgress<string>, CancellationToken, string> job, Action? done = null)
    {
        if (Busy) return;
        Busy = true; Status = status;
        if (Actions is UIElement a) a.IsEnabled = false;
        _cts = new();
        var task = new RunningTask(this);
        Running.Add(task);
        var progress = new Progress<string>(s => { if (Busy) Status = s; });
        try
        {
            var message = await Task.Run(() => job(progress, _cts.Token));
            done?.Invoke();
            Busy = false; Status = message;
        }
        catch (OperationCanceledException) { Busy = false; Status = "Arrêté."; }
        catch (Exception e) { Busy = false; Status = Sys.Explain(e is AggregateException { InnerException: { } inner } ? inner : e); }
        finally { Running.Remove(task); if (Actions is UIElement b) b.IsEnabled = true; }
    }

    protected void Try(Action action, string? done = null)
    {
        try { action(); if (done != null) Status = done; }
        catch (Exception e) { Status = Sys.Explain(e); }
    }
}

public static class Dialogs
{
    sealed class Owner(nint h) : Forms.IWin32Window { public nint Handle => h; }

    /// <summary>Index of the chosen button, or -1 when cancelled.</summary>
    public static int Ask(string title, string text, params string[] choices)
    {
        var buttons = choices.Select(c => new Forms.TaskDialogButton(c)).ToList();
        var page = new Forms.TaskDialogPage { Caption = "CleanPuter", Heading = title, Text = text, Icon = Forms.TaskDialogIcon.Warning, AllowCancel = true, SizeToContent = true };
        foreach (var b in buttons) page.Buttons.Add(b);
        page.Buttons.Add(Forms.TaskDialogButton.Cancel);
        page.DefaultButton = Forms.TaskDialogButton.Cancel;
        var main = Application.Current.MainWindow is { IsVisible: true } w ? new Owner(new WindowInteropHelper(w).Handle) : null;
        var answer = main == null ? Forms.TaskDialog.ShowDialog(page) : Forms.TaskDialog.ShowDialog(main, page);
        return buttons.IndexOf(answer);
    }

    public static void Error(Exception e) => MessageBox.Show(Sys.Explain(e), "CleanPuter", MessageBoxButton.OK, MessageBoxImage.Error);

    /// <summary>Asks, then deletes. Returns false when cancelled.</summary>
    public static bool Delete(IReadOnlyCollection<string> paths, long size, out bool permanent)
    {
        permanent = false;
        var what = paths.Count == 1 ? paths.First() : Fmt.Count(paths.Count, "élément", "éléments");
        int choice = Ask($"Supprimer {Fmt.Size(size)} ?", what + "\n\nLa corbeille permet de revenir en arrière, mais l'espace n'est libéré qu'une fois vidée.", "Mettre à la corbeille", "Supprimer définitivement");
        permanent = choice == 1;
        return choice >= 0;
    }

    /// <summary>Deletes and returns one message per failure.</summary>
    public static List<string> DeleteAll(IReadOnlyCollection<string> paths, bool permanent, IProgress<string>? progress, CancellationToken ct)
    {
        var errors = paths.Select(p => (p, Why: SafeDelete.WhyBlocked(p))).Where(x => x.Why != null).Select(x => $"{x.p} : {x.Why}").ToList();
        var allowed = paths.Where(p => SafeDelete.WhyBlocked(p) == null).ToList();
        if (!permanent)
        {
            progress?.Report("Envoi à la corbeille…");
            return [.. errors, .. SafeDelete.Recycle(allowed).Select(p => p + " : encore utilisé, ou refusé par Windows")];
        }
        foreach (var p in allowed)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report("Suppression de " + p);
            try { SafeDelete.Permanent(p, Settings.Current.SecurePasses); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { errors.Add($"{p} : {Sys.Explain(e)}"); }
        }
        return errors;
    }

    public static string Summary(int total, List<string> errors) =>
        errors.Count == 0 ? $"{Fmt.Count(total, "élément supprimé", "éléments supprimés")}." : $"{total - errors.Count} sur {total} supprimés. {errors[0]}";
}

/// <summary>Replaces its whole content with a single refresh.</summary>
public sealed class BulkList<T> : ObservableCollection<T>
{
    public void Reset(IEnumerable<T> items)
    {
        var list = items.ToList();
        Items.Clear();
        foreach (var i in list) Items.Add(i);
        OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
    }
}

public sealed class Conv(Func<object?, object> convert) : IValueConverter
{
    public static readonly Conv Size = new(v => v is long n ? n > 0 ? Fmt.Size(n) : "" : "");
    public static readonly Conv Date = new(v => v is DateTime d && d.Year > 1980 ? d.ToLocalTime().ToString("d") : "");
    public static readonly Conv OnOff = new(v => v is true ? "Activé" : "Désactivé");
    public static readonly Conv HasText = new(v => string.IsNullOrEmpty(v as string) ? Visibility.Collapsed : Visibility.Visible);
    public object Convert(object? value, Type t, object p, CultureInfo c) => convert(value);
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>The last disk scan, shared between the map and the suggestions.</summary>
public static class ScanState
{
    public static Node? Root { get; private set; }
    public static int Denied { get; private set; }
    public static event Action? Changed;

    public static void Set(Node? root, int denied) { Root = root; Denied = denied; Changed?.Invoke(); }

    public static string Run(string path, IProgress<string> progress, CancellationToken ct)
    {
        var scanner = new Scanner();
        using var timer = new Timer(_ => progress.Report($"{scanner.Files:N0} fichiers, {Fmt.Size(scanner.Bytes)} · {scanner.Current}"), null, 200, 200);
        var started = System.Diagnostics.Stopwatch.StartNew();
        var root = scanner.Scan(path, ct);
        Application.Current.Dispatcher.Invoke(() => Set(root, scanner.Denied));
        return $"{root.Files:N0} fichiers lus en {started.Elapsed.TotalSeconds:0.0} s." + (scanner.Denied > 0 ? $" {scanner.Denied:N0} dossiers protégés n'ont pas pu être lus." : "");
    }

    /// <summary>Drops from the tree whatever was deleted from the disk.</summary>
    public static void Forget(IEnumerable<Node> nodes)
    {
        foreach (var n in nodes) if (!Path.Exists(n.FullPath)) n.Detach();
        Changed?.Invoke();
    }
}
