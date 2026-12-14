using System.Text.RegularExpressions;

namespace CleanPuter.Core;

public sealed class Rule : Item
{
    public required string Id { get; init; }
    public required string Group { get; init; }
    public required string Name { get; init; }
    public bool App { get; init; }
    /// <summary>Paths with wildcards. "\**" means everything below, "\**\*.log" a mask at any depth.</summary>
    public string[] Targets { get; init; } = [];
    public bool Default { get; init; }
    public bool Admin { get; init; }
    /// <summary>Skipped while this process runs.</summary>
    public string? Process { get; init; }
    public string? Warning { get; init; }
    /// <summary>Temp folders: keep files less than a day old (if the setting is on) and remove emptied folders.</summary>
    public bool Temp { get; init; }
    /// <summary>For anything that is not a list of files. Argument: true to clean, false to count.</summary>
    public Func<bool, (int Count, long Bytes)>? Special { get; init; }
    /// <summary>Databases edited by Special, never deleted as files.</summary>
    public string[] Databases { get; init; } = [];

    public string Hint => string.Join(" ", new[] { Warning, Admin && !Sys.IsAdmin ? "Nécessite le mode administrateur." : null }.Where(s => s != null));
    public bool HasHint => Hint.Length > 0;
    public string HintIcon => Hint.Length > 0 ? "" : "";
}

public sealed record Junk(string Path, long Size);

public sealed class CleanResult
{
    public required Rule Rule { get; init; }
    public List<Junk> Files { get; } = [];
    public int Count { get; set; }
    public long Bytes { get; set; }
    public int Failed { get; set; }
    public string? Skipped { get; set; }
    public string Title => $"{Rule.Group} · {Rule.Name}";
    public string Detail => Skipped ?? (Failed > 0 ? $"{Count:N0} éléments, {Failed:N0} encore utilisés" : Fmt.Count(Count, "élément", "éléments"));
}

public static class Cleaner
{
    static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static readonly List<Rule> Rules = Build().Where(IsPresent).ToList();

    static Cleaner()
    {
        foreach (var r in Rules) r.Checked = Settings.Current.Rules.GetValueOrDefault(r.Id, r.Default);
    }

    public static void SaveSelection()
    {
        foreach (var r in Rules)
            if (r.Checked == r.Default) Settings.Current.Rules.Remove(r.Id); else Settings.Current.Rules[r.Id] = r.Checked;
        Settings.Current.Save();
    }

    public static List<CleanResult> Process(IEnumerable<Rule> rules, bool clean, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var results = new List<CleanResult>();
        foreach (var rule in rules)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"{rule.Group} · {rule.Name}");
            var r = new CleanResult { Rule = rule };
            results.Add(r);
            if (rule.Process != null && Sys.IsRunning(rule.Process)) { r.Skipped = $"Ignoré : ferme {rule.Group} d'abord"; continue; }
            try
            {
                if (rule.Special != null) (r.Count, r.Bytes) = rule.Special(clean);
                foreach (var f in Find(rule))
                {
                    ct.ThrowIfCancellationRequested();
                    if (clean)
                        try { SafeDelete.EraseFile(f.Path, Settings.Current.SecurePasses); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { r.Failed++; continue; }
                    r.Files.Add(f); r.Count++; r.Bytes += f.Size;
                }
                if (clean && rule.Temp) foreach (var t in rule.Targets.SelectMany(PerUser)) RemoveEmpty(t);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
            {
                r.Skipped = "Ignoré : " + Sys.Explain(e);
            }
        }
        return results;
    }

    static bool Excluded(string path) => Settings.Current.Exclude.Any(x => SafeDelete.Under(path, x));

    static List<Junk> Find(Rule rule)
    {
        var limit = rule.Temp && Settings.Current.KeepRecentTemp ? DateTime.UtcNow.AddDays(-1) : DateTime.MaxValue;
        return rule.Targets.SelectMany(PerUser).Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(Enumerate)
            .Where(f => f.LastWriteTimeUtc < limit && f.CreationTimeUtc < limit && !Excluded(f.FullName))
            .Select(f => new Junk(f.FullName, f.Length)).DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static IEnumerable<string> PerUser(string target)
    {
        if (!target.Contains("%LocalAppData%") && !target.Contains("%AppData%") && !target.Contains("%UserProfile%"))
            return [Environment.ExpandEnvironmentVariables(target)];
        return (Settings.Current.AllUsers ? Profiles() : [Home]).Select(h => target
            .Replace("%LocalAppData%", h == Home ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) : h + @"\AppData\Local")
            .Replace("%AppData%", h == Home ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) : h + @"\AppData\Roaming")
            .Replace("%UserProfile%", h));
    }

    static List<string> Profiles()
    {
        using var list = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        return (list?.GetSubKeyNames() ?? []).Where(s => s.StartsWith("S-1-5-21-") || s.StartsWith("S-1-12-1-"))
            .Select(s => { using var k = list!.OpenSubKey(s); return k?.GetValue("ProfileImagePath") as string; })
            .OfType<string>().Append(Home).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static IEnumerable<FileInfo> Enumerate(string target)
    {
        int deep = target.IndexOf(@"\**", StringComparison.Ordinal);
        string dirs = deep >= 0 ? target[..deep] : Path.GetDirectoryName(target) ?? "";
        string mask = deep >= 0 ? target[(deep + 3)..].TrimStart('\\') : Path.GetFileName(target);
        var options = new EnumerationOptions { RecurseSubdirectories = deep >= 0, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var dir in Expand(dirs))
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles(mask.Length == 0 ? "*" : mask, options))
                yield return f;
    }

    static IEnumerable<string> Expand(string pattern)
    {
        var parts = pattern.Split('\\');
        IEnumerable<string> found = [parts[0] + "\\"];
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var p in parts.Skip(1).Where(p => p.Length > 0))
            found = p.Contains('*')
                ? found.Where(Directory.Exists).SelectMany(d => Directory.EnumerateDirectories(d, p, options))
                : found.Select(d => Path.Combine(d, p));
        return found.Where(Directory.Exists);
    }

    static void RemoveEmpty(string target)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var root in Expand(target[..^3]))
            foreach (var d in new DirectoryInfo(root).EnumerateDirectories("*", options).OrderByDescending(d => d.FullName.Length).ToList())
                try { if (d.CreationTimeUtc < DateTime.UtcNow.AddDays(-1) && !Excluded(d.FullName)) d.Delete(false); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* not empty or in use */ }
    }

    static bool IsPresent(Rule r)
    {
        var paths = r.Targets.Concat(r.Databases).ToList();
        return paths.Count == 0 || paths.SelectMany(PerUser).Any(t =>
        {
            int star = t.IndexOf('*');
            return Directory.Exists(Path.GetDirectoryName(star < 0 ? t : t[..star] + "x"));
        });
    }

    // ---------------------------------------------------------------- catalogue

    static IEnumerable<Rule> Build()
    {
        const string sys = "Système", exp = "Explorateur", adv = "Avancé";
        static Rule Win(string id, string group, string name, bool on, params string[] targets) => new() { Id = "win." + id, Group = group, Name = name, Default = on, Targets = targets };

        yield return new() { Id = "win.temp", Group = sys, Name = "Fichiers temporaires", Default = true, Temp = true, Targets = [@"%LocalAppData%\Temp\**"] };
        yield return new() { Id = "win.systemp", Group = sys, Name = "Fichiers temporaires de Windows", Default = true, Temp = true, Admin = true, Targets = [@"%WinDir%\Temp\**"] };
        yield return new()
        {
            Id = "win.bin", Group = sys, Name = "Corbeille", Warning = "Après ça, plus moyen de récupérer un fichier supprimé.",
            Special = clean =>
            {
                var i = new Native.BinInfo { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.BinInfo>() };
                Native.SHQueryRecycleBinW(null, ref i);
                if (clean && i.Items > 0) Native.SHEmptyRecycleBinW(0, null, 7);
                return ((int)i.Items, i.Bytes);
            },
        };
        yield return Win("dumps", sys, "Rapports de plantage", true, @"%LocalAppData%\CrashDumps\*", @"%LocalAppData%\Microsoft\Windows\WER\**", @"%ProgramData%\Microsoft\Windows\WER\ReportArchive\**", @"%ProgramData%\Microsoft\Windows\WER\ReportQueue\**");
        yield return new() { Id = "win.memdump", Group = sys, Name = "Images mémoire après écran bleu", Default = true, Admin = true, Targets = [@"%WinDir%\MEMORY.DMP", @"%WinDir%\Minidump\*.dmp", @"%WinDir%\LiveKernelReports\**\*.dmp"] };
        yield return new() { Id = "win.logs", Group = sys, Name = "Journaux de Windows", Default = true, Admin = true, Targets = [@"%WinDir%\Logs\**\*.log", @"%WinDir%\Logs\**\*.cab", @"%WinDir%\Panther\**\*.log", @"%WinDir%\*.log", @"%WinDir%\inf\*.log"] };
        yield return new() { Id = "win.delivery", Group = sys, Name = "Optimisation de la distribution", Default = true, Admin = true, Targets = [@"%WinDir%\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache\**", @"%WinDir%\SoftwareDistribution\DeliveryOptimization\**"] };
        yield return Win("shaders", sys, "Cache de shaders", true, @"%LocalAppData%\D3DSCache\**", @"%LocalAppData%\NVIDIA\DXCache\**", @"%LocalAppData%\NVIDIA\GLCache\**", @"%LocalAppData%\AMD\DxCache\**");
        yield return Win("inet", sys, "Cache Internet de Windows", true, @"%LocalAppData%\Microsoft\Windows\INetCache\**");
        yield return new() { Id = "win.dns", Group = sys, Name = "Cache DNS", Special = clean => { if (clean) Native.DnsFlushResolverCache(); return (1, 0); } };
        yield return new() { Id = "win.clip", Group = sys, Name = "Presse-papiers", Special = clean => { if (clean && Native.OpenClipboard(0)) { Native.EmptyClipboard(); Native.CloseClipboard(); } return (1, 0); } };

        yield return Win("thumbs", exp, "Miniatures", true, @"%LocalAppData%\Microsoft\Windows\Explorer\thumbcache_*.db");
        yield return Win("recent", exp, "Documents récents", false, @"%AppData%\Microsoft\Windows\Recent\*.lnk");
        yield return new() { Id = "win.jump", Group = exp, Name = "Listes de raccourcis", Warning = "Efface aussi les éléments épinglés à l'Accès rapide.", Targets = [@"%AppData%\Microsoft\Windows\Recent\AutomaticDestinations\*", @"%AppData%\Microsoft\Windows\Recent\CustomDestinations\*"] };
        yield return new() { Id = "win.run", Group = exp, Name = "Historique Exécuter et barre d'adresse", Special = clean => ClearValues(clean, @"Software\Microsoft\Windows\CurrentVersion\Explorer\RunMRU", @"Software\Microsoft\Windows\CurrentVersion\Explorer\TypedPaths") };
        yield return new() { Id = "win.lnk", Group = exp, Name = "Raccourcis cassés", Default = true, Special = BrokenShortcuts };

        yield return new() { Id = "win.update", Group = adv, Name = "Téléchargements Windows Update", Admin = true, Warning = "À éviter si une mise à jour attend un redémarrage.", Targets = [@"%WinDir%\SoftwareDistribution\Download\**"] };
        yield return new() { Id = "win.prefetch", Group = adv, Name = "Prefetch", Admin = true, Warning = "Les programmes seront un peu plus lents au prochain lancement.", Targets = [@"%WinDir%\Prefetch\*.pf"] };
        yield return new() { Id = "win.events", Group = adv, Name = "Journaux d'événements", Admin = true, Warning = "Utiles pour diagnostiquer une panne.", Special = EventLogs };
        yield return new() { Id = "win.custom", Group = adv, Name = "Mes fichiers et dossiers (Réglages)", Warning = "Supprime le contenu des dossiers ajoutés dans les réglages.", Special = Custom };

        (string Id, string Name, string Root, string Exe)[] chromium =
        [
            ("chrome", "Google Chrome", @"%LocalAppData%\Google\Chrome\User Data", "chrome"),
            ("edge", "Microsoft Edge", @"%LocalAppData%\Microsoft\Edge\User Data", "msedge"),
            ("brave", "Brave", @"%LocalAppData%\BraveSoftware\Brave-Browser\User Data", "brave"),
            ("vivaldi", "Vivaldi", @"%LocalAppData%\Vivaldi\User Data", "vivaldi"),
            ("opera", "Opera", @"%AppData%\Opera Software\Opera Stable", "opera"),
        ];
        foreach (var b in chromium)
        {
            string[] In(params string[] files) => [.. new[] { "Default", "Profile *" }.SelectMany(p => files.Select(f => $@"{b.Root}\{p}\{f}"))];
            Rule R(string id, string name, bool on, string[] targets, string? warn = null) => new() { Id = $"{b.Id}.{id}", Group = b.Name, Name = name, Default = on, App = true, Process = b.Exe, Targets = targets, Warning = warn };
            string[] extra = b.Id == "opera" ? [@"%LocalAppData%\Opera Software\Opera Stable\*\Cache\**", @"%LocalAppData%\Opera Software\Opera Stable\*\Code Cache\**"] : [];
            yield return R("cache", "Cache", true, [.. In(@"Cache\**", @"Code Cache\**", @"GPUCache\**", @"DawnGraphiteCache\**", @"DawnWebGPUCache\**", @"Service Worker\CacheStorage\**", @"Service Worker\ScriptCache\**"),
                $@"{b.Root}\ShaderCache\**", $@"{b.Root}\GrShaderCache\**", $@"{b.Root}\Crashpad\reports\**", .. extra]);
            yield return R("history", "Historique et téléchargements", false, In("History", "History-journal", "Visited Links", "Top Sites", "Top Sites-journal", "Shortcuts", "Network Action Predictor"));
            yield return Db(b.Id, b.Name, b.Exe, "cookies", "Cookies", [.. In(@"Network\Cookies"), .. In("Cookies")], "cookies", "host_key", "Te déconnecte des sites, sauf ceux à conserver (Réglages).");
            yield return Db(b.Id, b.Name, b.Exe, "forms", "Saisies de formulaires", In("Web Data"), "autofill", null, null);
            yield return R("session", "Session (onglets ouverts)", false, In(@"Sessions\**"));
            yield return R("passwords", "Mots de passe enregistrés", false, In("Login Data", "Login Data-journal", "Login Data For Account", "Login Data For Account-journal"), "Irréversible : tous les mots de passe enregistrés dans ce navigateur sont perdus.");
        }

        const string ff = @"%AppData%\Mozilla\Firefox\Profiles\*", ffl = @"%LocalAppData%\Mozilla\Firefox\Profiles\*";
        static Rule Fox(string id, string name, bool on, params string[] t) => new() { Id = "firefox." + id, Group = "Firefox", Name = name, Default = on, App = true, Process = "firefox", Targets = t };
        yield return Fox("cache", "Cache", true, ffl + @"\cache2\**", ffl + @"\startupCache\**", ffl + @"\thumbnails\**", ff + @"\crashes\**", ff + @"\minidumps\**");
        yield return Db("firefox", "Firefox", "firefox", "cookies", "Cookies", [ff + @"\cookies.sqlite"], "moz_cookies", "host", "Te déconnecte des sites, sauf ceux à conserver (Réglages).");
        yield return Db("firefox", "Firefox", "firefox", "history", "Historique", [ff + @"\places.sqlite"], "moz_historyvisits", null, null, "DELETE FROM moz_inputhistory; DELETE FROM moz_places WHERE foreign_count=0;");
        yield return Fox("forms", "Saisies de formulaires", false, ff + @"\formhistory.sqlite");
        yield return Fox("session", "Session (onglets ouverts)", false, ff + @"\sessionstore*", ff + @"\sessionstore-backups\**");

        (string Id, string Name, string? Exe, bool On, string[] Paths)[] apps =
        [
            ("vscode", "Visual Studio Code", "Code", true, Electron(@"%AppData%\Code", @"CachedExtensionVSIXs\**", @"CachedData\**", @"logs\**")),
            ("cursor", "Cursor", "Cursor", true, Electron(@"%AppData%\Cursor", @"CachedData\**", @"logs\**")),
            ("teams", "Microsoft Teams", "ms-teams", true, [@"%LocalAppData%\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\*\Cache\**", @"%LocalAppData%\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\*\Code Cache\**", @"%LocalAppData%\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\Logs\**", .. Electron(@"%AppData%\Microsoft\Teams")]),
            ("discord", "Discord", "Discord", true, Electron(@"%AppData%\discord")),
            ("slack", "Slack", "slack", true, Electron(@"%AppData%\Slack", @"logs\**", @"Service Worker\CacheStorage\**")),
            ("spotify", "Spotify", "Spotify", true, [@"%LocalAppData%\Spotify\Data\**", @"%LocalAppData%\Spotify\Browser\Cache\**"]),
            ("notion", "Notion", "Notion", true, Electron(@"%AppData%\Notion")),
            ("postman", "Postman", "Postman", true, Electron(@"%AppData%\Postman", @"logs\**")),
            ("figma", "Figma", "Figma", true, Electron(@"%AppData%\Figma\DesktopProfile\v*")),
            ("github", "GitHub Desktop", "GitHubDesktop", true, Electron(@"%AppData%\GitHub Desktop", @"logs\**")),
            ("zoom", "Zoom", "Zoom", true, [@"%AppData%\Zoom\logs\**"]),
            ("steam", "Steam", "steam", true, [@"%LocalAppData%\Steam\htmlcache\Cache\**", @"%LocalAppData%\Steam\htmlcache\*\Cache\**", @"%ProgramFiles(x86)%\Steam\logs\*", @"%ProgramFiles(x86)%\Steam\dumps\*"]),
            ("epic", "Epic Games", "EpicGamesLauncher", true, [@"%LocalAppData%\EpicGamesLauncher\Saved\webcache*\**", @"%LocalAppData%\EpicGamesLauncher\Saved\Logs\**"]),
            ("office", "Microsoft Office", null, false, [@"%AppData%\Microsoft\Office\Recent\*", @"%LocalAppData%\Microsoft\Office\16.0\WebServiceCache\**"]),
            ("acrobat", "Adobe Acrobat", "Acrobat", true, [@"%LocalAppData%\Adobe\Acrobat\*\Cache\**"]),
            ("adobe", "Adobe (cache média)", null, false, [@"%AppData%\Adobe\Common\Media Cache Files\**", @"%AppData%\Adobe\Common\Media Cache\**"]),
            ("vlc", "VLC", "vlc", true, [@"%AppData%\vlc\art\**", @"%AppData%\vlc\crashdump\**"]),
            ("java", "Java", null, true, [@"%UserProfile%\AppData\LocalLow\Sun\Java\Deployment\cache\**"]),
            ("jetbrains", "JetBrains", null, true, [@"%LocalAppData%\JetBrains\*\log\**"]),
            ("vs", "Visual Studio", "devenv", true, [@"%LocalAppData%\Microsoft\VisualStudio\*\ComponentModelCache\**", @"%AppData%\Microsoft\VisualStudio\*\ActivityLog*", @"%LocalAppData%\Microsoft\VSApplicationInsights\**"]),
            ("npm", "npm", null, true, [@"%LocalAppData%\npm-cache\_cacache\**", @"%LocalAppData%\npm-cache\_logs\**"]),
            ("yarn", "Yarn", null, true, [@"%LocalAppData%\Yarn\Cache\**"]),
            ("pip", "pip", null, true, [@"%LocalAppData%\pip\Cache\**"]),
            ("nuget", "NuGet", null, true, [@"%LocalAppData%\NuGet\v3-cache\**"]),
            ("rdp", "Bureau à distance", "mstsc", true, [@"%LocalAppData%\Microsoft\Terminal Server Client\Cache\*"]),
        ];
        foreach (var a in apps)
            yield return new() { Id = "app." + a.Id, Group = a.Name, Name = a.Id == "office" ? "Documents récents et cache" : "Cache et journaux", App = true, Default = a.On, Process = a.Exe, Targets = a.Paths };

        static string[] Electron(string root, params string[] more) =>
            [.. new[] { @"Cache\**", @"Code Cache\**", @"GPUCache\**", @"Crashpad\reports\**" }.Concat(more).Select(p => root + "\\" + p)];
    }

    // ---------------------------------------------------------------- special rules

    static Rule Db(string id, string group, string process, string kind, string name, string[] files, string table, string? hostColumn, string? warning, string extraSql = "") => new()
    {
        Id = $"{id}.{kind}", Group = group, Name = name, App = true, Process = process, Warning = warning, Databases = files,
        Special = clean =>
        {
            int count = 0; long freed = 0;
            foreach (var f in files.SelectMany(PerUser).SelectMany(Enumerate))
            {
                long before = f.Length;
                count += ClearTable(f.FullName, table, hostColumn == null ? "" : " WHERE NOT (" + KeepFilter(hostColumn) + ")", extraSql, clean);
                if (clean) freed += before - new FileInfo(f.FullName).Length;
            }
            return (count, Math.Max(0, freed));
        },
    };

    public static int ClearTable(string file, string table, string where, string extraSql, bool clean)
    {
        using var db = new Sqlite(file, clean);
        int count = int.Parse(db.Column($"SELECT count(*) FROM {table}{where}")[0]);
        if (clean) db.Exec($"PRAGMA secure_delete=ON; DELETE FROM {table}{where}; {extraSql} VACUUM;");
        return count;
    }

    static readonly Regex Domain = new(@"^[a-z0-9-]+(\.[a-z0-9-]+)+$", RegexOptions.IgnoreCase);
    public static bool IsDomain(string s) => Domain.IsMatch(s);

    public static string KeepFilter(string column) => string.Join(" OR ", Settings.Current.KeepCookies.Where(IsDomain)
        .Select(d => $"{column}='{d}' OR {column} LIKE '%.{d}'").DefaultIfEmpty("0"));

    /// <summary>Cookie domains found in every browser that is closed.</summary>
    public static List<string> CookieDomains()
    {
        const string chromium = "SELECT DISTINCT host_key FROM cookies";
        (string Glob, string Sql)[] stores =
        [
            (@"%LocalAppData%\Google\Chrome\User Data\*\Network\Cookies", chromium), (@"%LocalAppData%\Microsoft\Edge\User Data\*\Network\Cookies", chromium),
            (@"%LocalAppData%\BraveSoftware\Brave-Browser\User Data\*\Network\Cookies", chromium), (@"%LocalAppData%\Vivaldi\User Data\*\Network\Cookies", chromium),
            (@"%AppData%\Opera Software\Opera Stable\*\Network\Cookies", chromium), (@"%AppData%\Mozilla\Firefox\Profiles\*\cookies.sqlite", "SELECT DISTINCT host FROM moz_cookies"),
        ];
        var hosts = new List<string>();
        foreach (var s in stores)
            foreach (var f in PerUser(s.Glob).SelectMany(Enumerate))
                try { using var db = new Sqlite(f.FullName, false); hosts.AddRange(db.Column(s.Sql)); }
                catch (IOException) { /* browser open: the file is locked */ }
        return [.. hosts.Select(h => h.TrimStart('.')).Select(h => h.StartsWith("www.") ? h[4..] : h).Distinct().Order()];
    }

    static (int, long) ClearValues(bool clean, params string[] keys)
    {
        int n = 0;
        foreach (var path in keys)
        {
            using var k = Registry.CurrentUser.OpenSubKey(path, clean);
            foreach (var v in k?.GetValueNames() ?? []) { n++; if (clean) k!.DeleteValue(v, false); }
        }
        return (n, 0);
    }

    static (int, long) BrokenShortcuts(bool clean)
    {
        string[] roots = [Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory) + @"\*.lnk", @"%AppData%\Microsoft\Windows\Start Menu\**\*.lnk"];
        int n = 0; long size = 0;
        SafeDelete.OnSta(() =>
        {
            using var _ = Sys.Com.EnterScope();
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            foreach (var f in roots.SelectMany(PerUser).SelectMany(Enumerate).Where(f => !Excluded(f.FullName)).ToList())
            {
                string target;
                try { target = shell.CreateShortcut(f.FullName).TargetPath; }
                catch (Exception e) when (e is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException) { continue; }
                if (!Sys.IsMissing(target)) continue;
                n++; size += f.Length;
                if (clean) File.Delete(f.FullName);
            }
        });
        return (n, size);
    }

    static (int, long) EventLogs(bool clean)
    {
        var logs = Sys.Run("wevtutil.exe", ["el"]).Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (!clean) return (logs.Length, 0);
        if (!Sys.IsAdmin) throw new UnauthorizedAccessException();
        return (logs.Count(l => Sys.Run("wevtutil.exe", ["cl", l]).Code == 0), 0);
    }

    static (int, long) Custom(bool clean)
    {
        int n = 0; long size = 0;
        foreach (var path in Settings.Current.Include.Where(p => SafeDelete.WhyBlocked(p) == null))
        {
            IEnumerable<FileInfo> files = Directory.Exists(path) ? Enumerate(path + @"\**") : File.Exists(path) ? [new FileInfo(path)] : [];
            foreach (var f in files.Where(f => !Excluded(f.FullName)).ToList())
            {
                long length = f.Length;
                if (clean)
                    try { SafeDelete.EraseFile(f.FullName, Settings.Current.SecurePasses); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                n++; size += length;
            }
        }
        return (n, size);
    }
}
