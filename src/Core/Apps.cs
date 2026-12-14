using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace CleanPuter.Core;

public sealed class InstalledApp : Item
{
    public required string Name { get; set; }
    public string Publisher { get; init; } = "";
    public string Version { get; init; } = "";
    public DateTime? Installed { get; init; }
    public long Size { get; init; }
    public string Uninstall { get; init; } = "";
    public string? MsiCode { get; init; }
    public string? Package { get; init; }
    public RegistryHive Hive { get; init; }
    public string KeyPath { get; init; } = "";
    public string IconPath { get; init; } = "";
    public string Source => Package != null ? "Microsoft Store" : "Bureau";
}

public sealed class AppUpdate : Item
{
    public required string Name { get; init; }
    public required string Id { get; init; }
    public required string Current { get; init; }
    public required string Available { get; init; }
    public string IconPath { get; set; } = "";
    string _state = "";
    public string State { get => _state; set { _state = value; Raise(); } }
}

public static class Apps
{
    public static List<InstalledApp> Installed()
    {
        var list = new List<InstalledApp>();
        const string path = @"Microsoft\Windows\CurrentVersion\Uninstall";
        foreach (var (hive, root) in new[] { (RegistryHive.LocalMachine, @"SOFTWARE\" + path), (RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\" + path), (RegistryHive.CurrentUser, @"SOFTWARE\" + path) })
        {
            using var keys = RegistryCleaner.Open(hive, root);
            foreach (var id in keys?.GetSubKeyNames() ?? [])
            {
                using var k = RegistryCleaner.Open(hive, $"{root}\\{id}");
                if (k?.GetValue("DisplayName") is not string { Length: > 0 } name || k.GetValue("SystemComponent") is 1 || k.GetValue("ParentKeyName") != null) continue;
                bool msi = k.GetValue("WindowsInstaller") is 1 && Guid.TryParse(id, out _);
                list.Add(new()
                {
                    Name = name, Publisher = k.GetValue("Publisher")?.ToString() ?? "", Version = k.GetValue("DisplayVersion")?.ToString() ?? "",
                    Installed = DateTime.TryParseExact(k.GetValue("InstallDate")?.ToString(), "yyyyMMdd", null, DateTimeStyles.None, out var d) ? d : null,
                    Size = k.GetValue("EstimatedSize") is int kb ? (uint)kb * 1024L : 0,
                    Uninstall = k.GetValue("UninstallString")?.ToString() ?? "", MsiCode = msi ? id : null, Hive = hive, KeyPath = $"{root}\\{id}", IconPath = IconOf(k, name, msi ? id : null),
                });
            }
        }
        return [.. list.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>The declared icon, else the installer's, else the program that looks most like the app, else its uninstaller.</summary>
    static string IconOf(RegistryKey k, string name, string? msi)
    {
        static bool There(string? s) => s is { Length: > 0 } && File.Exists(AppIcon.Split(s).File);
        var declared = k.GetValue("DisplayIcon")?.ToString();
        if (There(declared)) return declared!;
        if (msi != null)
        {
            // Windows Installer files its products under the same code with its digits shuffled.
            var d = Guid.Parse(msi).ToString("N").ToUpperInvariant(); int[] groups = [8, 4, 4, 2, 2, 2, 2, 2, 2, 2, 2]; int at = 0;
            var packed = string.Concat(groups.Select(g => { var part = new string([.. d.Substring(at, g).Reverse()]); at += g; return part; }));
            foreach (var (hive, root) in new[] { (RegistryHive.LocalMachine, @"SOFTWARE\Classes\Installer\Products\"), (RegistryHive.CurrentUser, @"Software\Microsoft\Installer\Products\") })
            {
                using var p = RegistryCleaner.Open(hive, root + packed);
                if (p?.GetValue("ProductIcon")?.ToString() is { } icon && There(icon)) return icon;
            }
        }
        var folder = k.GetValue("InstallLocation")?.ToString()?.Trim('"') ?? "";
        if (folder.Length > 3 && !folder.StartsWith(@"\\") && Directory.Exists(folder))
            try
            {
                var exe = new DirectoryInfo(folder).EnumerateFiles("*.exe").Where(f => !f.Name.StartsWith("unins", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => name.Replace(" ", "").Contains(Path.GetFileNameWithoutExtension(f.Name), StringComparison.OrdinalIgnoreCase)).ThenByDescending(f => f.Length).FirstOrDefault();
                if (exe != null) return exe.FullName;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var uninstaller = Sys.SplitCommand(k.GetValue("UninstallString")?.ToString()).Exe;
        return SafeDelete.Under(uninstaller, Sys.WinDir) || Path.GetFileName(uninstaller).StartsWith("msiexec", StringComparison.OrdinalIgnoreCase) ? "" : uninstaller;
    }

    /// <summary>A Store app declares one logo, shipped in many sizes next to the declared name.</summary>
    static string StoreIcon(string folder)
    {
        try
        {
            var manifest = XDocument.Load(Path.Combine(folder, "AppxManifest.xml"));
            var logo = manifest.Descendants().Attributes("Square44x44Logo").FirstOrDefault()?.Value ?? manifest.Descendants().FirstOrDefault(e => e.Name.LocalName == "Logo")?.Value;
            if (logo == null) return "";
            var file = new FileInfo(Path.Combine(folder, logo));
            return file.Directory!.EnumerateFiles(Path.GetFileNameWithoutExtension(file.Name) + "*" + file.Extension)
                .OrderBy(f => f.Name.Contains("contrast", StringComparison.OrdinalIgnoreCase)) // high-contrast versions are plain silhouettes
                .ThenByDescending(f => f.Name.Contains("altform-unplated", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(f => f.Name.Contains("targetsize-48", StringComparison.OrdinalIgnoreCase)).ThenByDescending(f => f.Length).FirstOrDefault()?.FullName ?? "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException or ArgumentException) { return ""; }
    }

    /// <summary>winget only gives names, sometimes cut short: the icon is the one of the installed app with that name.</summary>
    public static void FindIcons(List<AppUpdate> updates)
    {
        var installed = Installed().Where(a => a.IconPath.Length > 0).ToList();
        foreach (var u in updates)
        {
            var name = u.Name.TrimEnd('…', ' ');
            u.IconPath = (installed.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? installed.FirstOrDefault(a => name.Length > 3 && a.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase)))?.IconPath ?? "";
        }
    }

    public static List<InstalledApp> StoreApps()
    {
        var json = Sys.PowerShell("@(Get-AppxPackage -PackageTypeFilter Main | Where-Object { -not $_.NonRemovable -and $_.SignatureKind -ne 'System' } | ForEach-Object { [pscustomobject]@{ n=[string]$_.Name; v=[string]$_.Version; f=[string]$_.PackageFullName; p=[string]$_.Publisher; l=[string]$_.InstallLocation } }) | ConvertTo-Json -Compress");
        if (string.IsNullOrWhiteSpace(json)) return [];
        using var doc = JsonDocument.Parse(json);
        var items = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : [doc.RootElement];
        return [.. items.Select(e => new InstalledApp
        {
            Name = e.GetProperty("n").GetString()!, Version = e.GetProperty("v").GetString()!, Package = e.GetProperty("f").GetString(), IconPath = StoreIcon(e.GetProperty("l").GetString()!),
            Publisher = e.GetProperty("p").GetString()!.Split(',').Select(p => p.Trim()).FirstOrDefault(p => p.StartsWith("O="))?[2..].Trim('"') ?? "",
        })];
    }

    public static void Uninstall(InstalledApp app)
    {
        if (app.Package != null) { Sys.PowerShell($"Remove-AppxPackage -Package '{app.Package.Replace("'", "''")}'"); return; }
        if (app.MsiCode != null) { Sys.Open("msiexec.exe", "/x " + app.MsiCode); return; }
        var (exe, args) = Sys.SplitCommand(app.Uninstall);
        if (exe.Length == 0) throw new InvalidOperationException("Ce programme ne fournit pas de désinstallateur.");
        Sys.Open(exe, args);
    }

    public static void Repair(InstalledApp app) =>
        Sys.Open("msiexec.exe", "/f " + (app.MsiCode ?? throw new InvalidOperationException("Seuls les programmes installés avec Windows Installer peuvent être réparés.")));

    public static void Rename(InstalledApp app, string name)
    {
        using var k = RegistryCleaner.Open(app.Hive, app.KeyPath, true) ?? throw new IOException("Cette entrée n'existe plus.");
        k.SetValue("DisplayName", name);
        app.Name = name;
        app.Raise(nameof(app.Name));
    }

    public static void DeleteEntry(InstalledApp app)
    {
        var (count, errors, _) = RegistryCleaner.Fix([new RegIssue("", app.Name, app.Hive, app.KeyPath)]);
        if (count == 0) throw new InvalidOperationException(errors.FirstOrDefault() ?? "Entrée introuvable.");
    }

    // ---------------------------------------------------------------- updates, through winget

    public static List<AppUpdate> Updates(CancellationToken ct = default) =>
        ParseWinget(Sys.Run("winget.exe", ["upgrade", "--include-unknown", "--accept-source-agreements", "--disable-interactivity"], Encoding.UTF8, ct).Output);

    /// <summary>winget has no machine-readable output: the columns are found from the position of the header titles.</summary>
    public static List<AppUpdate> ParseWinget(string output)
    {
        var result = new List<AppUpdate>();
        var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).Select(l => l[(l.LastIndexOf('\r') + 1)..]).ToList();
        int[]? cols = null;
        for (int i = 0; i < lines.Count; i++)
        {
            if (i > 0 && lines[i].Length > 20 && lines[i].All(c => c == '-'))
            {
                cols = [.. System.Text.RegularExpressions.Regex.Matches(lines[i - 1], @"\S+").Select(m => m.Index)];
                // Header: name, id, version, available, source (the last one is absent when there is a single source).
                if (cols.Length < 4) cols = null;
                continue;
            }
            if (cols == null) continue;
            if (lines[i].Length <= cols[3] || lines[i][cols[1] - 1] != ' ') { cols = null; continue; }
            string Col(int c) => lines[i][cols[c]..(c + 1 < cols.Length ? Math.Min(cols[c + 1], lines[i].Length) : lines[i].Length)].Trim();
            if (Col(1) is { Length: > 0 } id && !id.Contains(' ')) result.Add(new() { Name = Col(0), Id = id, Current = Col(2), Available = Col(3) });
        }
        return result;
    }

    public static bool Update(AppUpdate app, CancellationToken ct)
    {
        string[] args = ["upgrade", "--id", app.Id, "--exact", "--silent", "--include-unknown", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"];
        return Sys.Run("winget.exe", args, Encoding.UTF8, ct).Code == 0;
    }
}

public sealed class BrowserExtension
{
    public required string Browser { get; init; }
    public required string Profile { get; init; }
    public required string Name { get; init; }
    public required string Version { get; init; }
    public string Description { get; init; } = "";
    public string Access { get; init; } = "";
    public string IconPath { get; init; } = "";
    public required string ManageExe { get; init; }
    public required string ManageUrl { get; init; }
}

public static class Extensions
{
    public static List<BrowserExtension> Find()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var list = new List<BrowserExtension>();
        foreach (var (browser, root, exe, scheme) in new[]
        {
            ("Google Chrome", local + @"\Google\Chrome\User Data", "chrome.exe", "chrome"), ("Microsoft Edge", local + @"\Microsoft\Edge\User Data", "msedge.exe", "edge"),
            ("Brave", local + @"\BraveSoftware\Brave-Browser\User Data", "brave.exe", "brave"), ("Vivaldi", local + @"\Vivaldi\User Data", "vivaldi.exe", "vivaldi"),
            ("Opera", roaming + @"\Opera Software\Opera Stable", "opera.exe", "opera"),
        })
            foreach (var manifest in Cleaner.Enumerate(root + @"\*\Extensions\*\*\manifest.json"))
                try
                {
                    var version = manifest.Directory!; var id = version.Parent!.Name;
                    using var doc = JsonDocument.Parse(File.ReadAllText(manifest.FullName), new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                    var m = doc.RootElement;
                    string Text(string p) => Localize(m.TryGetProperty(p, out var v) ? v.GetString() ?? "" : "", m, version.FullName);
                    if (m.TryGetProperty("theme", out _)) continue;
                    list.Add(new() { Browser = browser, Profile = version.Parent.Parent!.Parent!.Name, Name = Text("name"), Version = Text("version"), Description = Text("description"), Access = AccessOf(m), IconPath = IconOf(m, version.FullName), ManageExe = exe, ManageUrl = $"{scheme}://extensions/?id={id}" });
                }
                catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException) { /* half-updated extension */ }

        foreach (var file in Cleaner.Enumerate(roaming + @"\Mozilla\Firefox\Profiles\*\extensions.json"))
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file.FullName));
                foreach (var a in doc.RootElement.GetProperty("addons").EnumerateArray().Where(a => a.GetProperty("type").GetString() == "extension" && a.GetProperty("location").GetString()?.StartsWith("app-") == true && a.GetProperty("location").GetString() is not ("app-builtin" or "app-system-defaults" or "app-builtin-addons")))
                    list.Add(new() { Browser = "Firefox", Profile = file.Directory!.Name, Name = a.GetProperty("defaultLocale").GetProperty("name").GetString() ?? "", Version = a.GetProperty("version").GetString() ?? "", Access = a.GetProperty("active").GetBoolean() ? "" : "Désactivée", ManageExe = "firefox.exe", ManageUrl = "about:addons" });
            }
            catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or InvalidOperationException) { }
        return [.. list.DistinctBy(e => (e.Browser, e.Profile, e.Name)).OrderBy(e => e.Browser).ThenBy(e => e.Name)];
    }

    static string IconOf(JsonElement m, string folder)
    {
        if (!m.TryGetProperty("icons", out var icons) || icons.ValueKind != JsonValueKind.Object) return "";
        var best = icons.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String).OrderBy(p => Math.Abs((int.TryParse(p.Name, out int n) ? n : 0) - 48)).Select(p => p.Value.GetString()).FirstOrDefault();
        if (best == null) return "";
        var file = Path.GetFullPath(Path.Combine(folder, best.TrimStart('/', '\\')));
        return SafeDelete.Under(file, folder) ? file : "";
    }

    static string AccessOf(JsonElement m)
    {
        var all = new[] { "permissions", "host_permissions" }.SelectMany(p => m.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!) : []).ToList();
        return all.Any(p => p is "<all_urls>" or "*://*/*" or "https://*/*" or "http://*/*") ? "Lit toutes les pages visitées" : all.Any(p => p.Contains("://")) ? "Lit certains sites" : "Aucun site";
    }

    static string Localize(string text, JsonElement manifest, string folder)
    {
        if (!text.StartsWith("__MSG_")) return text;
        var key = text[6..].TrimEnd('_');
        foreach (var lang in new[] { "fr", manifest.TryGetProperty("default_locale", out var d) ? d.GetString()! : "en", "en" })
        {
            var file = Path.Combine(folder, "_locales", lang, "messages.json");
            if (!File.Exists(file)) continue;
            using var doc = JsonDocument.Parse(File.ReadAllText(file), new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            foreach (var p in doc.RootElement.EnumerateObject())
                if (p.Name.Equals(key, StringComparison.OrdinalIgnoreCase) && p.Value.TryGetProperty("message", out var msg)) return msg.GetString() ?? text;
        }
        return text;
    }

    public static void Manage(BrowserExtension e) => Sys.Open(e.ManageExe, e.ManageUrl);
}
