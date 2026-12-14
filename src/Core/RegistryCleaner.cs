using System.Text;
using System.Text.RegularExpressions;

namespace CleanPuter.Core;

/// <summary>An entry pointing to something that no longer exists. Value null means the whole key goes.</summary>
public sealed class RegIssue(string category, string problem, RegistryHive hive, string path, string? value = null) : Item
{
    public string Category => category;
    public string Problem => problem;
    public RegistryHive Hive => hive;
    public string KeyPath => path;
    public string? Value => value;
    public string Location => $"{(hive == RegistryHive.LocalMachine ? "HKLM" : "HKCU")}\\{path}{(value == null ? "" : " → " + (value.Length == 0 ? "(par défaut)" : value))}";
}

public static partial class RegistryCleaner
{
    const string Win = @"SOFTWARE\Microsoft\Windows\CurrentVersion", Win32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion";
    const RegistryHive LM = RegistryHive.LocalMachine, CU = RegistryHive.CurrentUser;

    public static List<RegIssue> Scan(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var found = new List<RegIssue>();
        (string Name, Func<IEnumerable<RegIssue>> Find)[] checks =
        [
            ("DLL partagées manquantes", SharedDlls), ("Chemins d'applications", AppPaths), ("Programmes au démarrage", RunEntries),
            ("Désinstallations orphelines", Uninstallers), ("Polices introuvables", Fonts), ("Dossiers d'installation", InstallerFolders),
            ("Noms en cache (MUI)", MuiCache), ("Sons manquants", Sounds), ("Extensions de fichiers vides", EmptyExtensions),
            ("Composants COM et ActiveX", Com), ("Bibliothèques de types", TypeLibs),
        ];
        foreach (var (name, find) in checks)
        {
            progress?.Report(name);
            foreach (var i in find())
            {
                ct.ThrowIfCancellationRequested();
                // Windows itself ships with a few dangling COM entries: shown, but not selected for the user.
                i.Checked = i.Category is not ("Composants COM et ActiveX" or "Bibliothèques de types");
                found.Add(i);
            }
        }
        return found;
    }

    /// <summary>Saves every entry to a .reg file, then removes them. If the save fails nothing is removed.</summary>
    public static (int Fixed, List<string> Errors, string Backup) Fix(IReadOnlyCollection<RegIssue> issues)
    {
        var errors = new List<string>();
        var backup = NewBackupPath("registre");
        var saved = new List<RegIssue>();
        using (var w = new StreamWriter(backup, false, Encoding.Unicode))
        {
            w.WriteLine("Windows Registry Editor Version 5.00");
            foreach (var i in issues)
                if (Export(w, i.Hive, i.KeyPath, i.Value)) saved.Add(i); else errors.Add(i.Location + " : sauvegarde impossible, entrée conservée");
        }
        int done = 0;
        foreach (var i in saved)
            try { Delete(i.Hive, i.KeyPath, i.Value); done++; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
            { errors.Add(i.Location + " : " + Sys.Explain(e)); }
        return (done, errors, backup);
    }

    public static string NewBackupPath(string prefix)
    {
        Directory.CreateDirectory(Sys.BackupDir);
        return Path.Combine(Sys.BackupDir, $"{prefix}-{DateTime.Now:yyyy-MM-dd-HHmmss-fff}.reg");
    }

    public static RegistryKey? Open(RegistryHive hive, string path, bool write = false)
    {
        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        try { return root.OpenSubKey(path, write); }
        catch (Exception e) when (!write && e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    static void Delete(RegistryHive hive, string path, string? value)
    {
        if (value != null)
        {
            using var k = Open(hive, path, true);
            k?.DeleteValue(value, false);
            return;
        }
        int cut = path.LastIndexOf('\\');
        using var parent = Open(hive, path[..cut], true);
        parent?.DeleteSubKeyTree(path[(cut + 1)..], false);
    }

    // ---------------------------------------------------------------- .reg export

    /// <summary>False when something could not be written faithfully: the caller must then keep the entry.</summary>
    public static bool Export(TextWriter w, RegistryHive hive, string path, string? onlyValue)
    {
        using var key = Open(hive, path);
        if (key == null) return false;
        var text = new StringWriter();
        try { if (!WriteKey(text, key, onlyValue)) return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
        w.Write(text);
        return true;
    }

    static bool WriteKey(TextWriter w, RegistryKey key, string? onlyValue)
    {
        w.WriteLine();
        w.WriteLine($"[{key.Name}]");
        foreach (var name in onlyValue != null ? [onlyValue] : key.GetValueNames())
        {
            if (key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not { } data) return false;
            var text = Encode(data, key.GetValueKind(name));
            if (text == null || name.Any(char.IsControl)) return false;
            w.WriteLine($"{(name.Length == 0 ? "@" : $"\"{Escape(name)}\"")}={text}");
        }
        if (onlyValue != null) return true;
        foreach (var sub in key.GetSubKeyNames())
        {
            using var k = key.OpenSubKey(sub);
            if (k == null || !WriteKey(w, k, null)) return false;
        }
        return true;
    }

    static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    static string? Encode(object data, RegistryValueKind kind)
    {
        static string Hex(byte[] b) => string.Join(',', b.Select(x => x.ToString("x2")));
        static byte[] Utf16(string s) => Encoding.Unicode.GetBytes(s + "\0");
        return kind switch
        {
            RegistryValueKind.String => ((string)data).Any(char.IsControl) ? "hex(1):" + Hex(Utf16((string)data)) : $"\"{Escape((string)data)}\"",
            RegistryValueKind.ExpandString => "hex(2):" + Hex(Utf16((string)data)),
            RegistryValueKind.MultiString => "hex(7):" + Hex(Utf16(string.Concat(((string[])data).Select(s => s + "\0")))),
            RegistryValueKind.DWord => $"dword:{(int)data:x8}",
            RegistryValueKind.QWord => "hex(b):" + Hex(BitConverter.GetBytes((long)data)),
            RegistryValueKind.Binary => "hex:" + Hex((byte[])data),
            RegistryValueKind.None => "hex(0):" + Hex((byte[])data),
            _ => null,
        };
    }

    // ---------------------------------------------------------------- checks

    static IEnumerable<RegIssue> SharedDlls() => ValueNames(LM, Win + @"\SharedDLLs").Concat(ValueNames(LM, Win32 + @"\SharedDLLs"))
        .Where(v => !IsWindowsFile(v.Name) && Sys.IsMissing(v.Name)).Select(v => new RegIssue("DLL partagées manquantes", v.Name, LM, v.Path, v.Name));

    static IEnumerable<(string Path, string Name)> ValueNames(RegistryHive hive, string path)
    {
        using var k = Open(hive, path);
        foreach (var n in k?.GetValueNames() ?? []) yield return (path, n);
    }

    static IEnumerable<(string Path, string Name)> SubKeys(RegistryHive hive, string path)
    {
        using var k = Open(hive, path);
        foreach (var n in k?.GetSubKeyNames() ?? []) yield return ($"{path}\\{n}", n);
    }

    static string Read(RegistryHive hive, string path, string value = "")
    {
        using var k = Open(hive, path);
        return k?.GetValue(value) as string ?? "";
    }

    static readonly (RegistryHive Hive, string Path)[] Both = [(LM, Win), (LM, Win32), (CU, Win)];

    static IEnumerable<RegIssue> AppPaths() =>
        from b in Both
        from k in SubKeys(b.Hive, b.Path + @"\App Paths")
        let target = Sys.SplitCommand(Read(b.Hive, k.Path)).Exe
        where Sys.IsMissing(target)
        select new RegIssue("Chemins d'applications", $"{k.Name} : {target} n'existe plus", b.Hive, k.Path);

    static IEnumerable<RegIssue> RunEntries() =>
        from b in Both
        from v in ValueNames(b.Hive, b.Path + @"\Run")
        let target = Sys.SplitCommand(Read(b.Hive, v.Path, v.Name)).Exe
        where Sys.IsMissing(target)
        select new RegIssue("Programmes au démarrage", $"{v.Name} : {target} n'existe plus", b.Hive, v.Path, v.Name);

    static IEnumerable<RegIssue> Uninstallers() =>
        from b in Both
        from k in SubKeys(b.Hive, b.Path + @"\Uninstall")
        let command = Sys.SplitCommand(Read(b.Hive, k.Path, "UninstallString")).Exe
        where Sys.IsMissing(command)
        select new RegIssue("Désinstallations orphelines", $"{(Read(b.Hive, k.Path, "DisplayName") is { Length: > 0 } n ? n : k.Name)} : le désinstallateur n'existe plus", b.Hive, k.Path);

    static IEnumerable<RegIssue> Fonts() =>
        from v in ValueNames(LM, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts")
        let file = Read(LM, v.Path, v.Name)
        where Sys.IsMissing(file)
        select new RegIssue("Polices introuvables", $"{v.Name} : {file}", LM, v.Path, v.Name);

    static IEnumerable<RegIssue> InstallerFolders() =>
        from v in ValueNames(LM, Win + @"\Installer\Folders")
        where !IsWindowsFile(v.Name) && Sys.IsMissing(v.Name.TrimEnd('\\'))
        select new RegIssue("Dossiers d'installation", v.Name, LM, v.Path, v.Name);

    static IEnumerable<RegIssue> MuiCache() =>
        from v in ValueNames(CU, @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache")
        let exe = Regex.Replace(v.Name, @"\.(FriendlyAppName|ApplicationCompany)$", "")
        where exe != v.Name && Sys.IsMissing(exe)
        select new RegIssue("Noms en cache (MUI)", exe, CU, v.Path, v.Name);

    static IEnumerable<RegIssue> Sounds() =>
        from app in SubKeys(CU, @"AppEvents\Schemes\Apps")
        from ev in SubKeys(CU, app.Path)
        let path = ev.Path + @"\.Current"
        let file = Read(CU, path)
        where Sys.IsMissing(file)
        select new RegIssue("Sons manquants", $"{ev.Name} : {file}", CU, path, "");

    static IEnumerable<RegIssue> EmptyExtensions()
    {
        foreach (var (path, name) in SubKeys(CU, @"Software\Classes").Where(k => k.Name.StartsWith('.')))
        {
            using var k = Open(CU, path);
            if (k is { ValueCount: 0, SubKeyCount: 0 }) yield return new("Extensions de fichiers vides", $"{name} n'est associé à rien", CU, path);
        }
    }

    static IEnumerable<RegIssue> Com()
    {
        foreach (var (hive, root) in new[] { (LM, @"SOFTWARE\Classes\CLSID"), (LM, @"SOFTWARE\Classes\WOW6432Node\CLSID"), (CU, @"Software\Classes\CLSID"), (CU, @"Software\Classes\WOW6432Node\CLSID") })
            foreach (var (path, name) in SubKeys(hive, root))
            {
                string dll = Read(hive, path + @"\InprocServer32"), exe = Sys.SplitCommand(Read(hive, path + @"\LocalServer32")).Exe;
                string target = dll.Length > 0 ? dll : exe;
                if (target.Length == 0 || dll.Length > 0 && exe.Length > 0 || IsWindowsFile(target) || !Sys.IsMissing(target)) continue;
                var label = Read(hive, path);
                yield return new("Composants COM et ActiveX", $"{(label.Length > 0 ? label : name)} : {target}", hive, path);
            }
    }

    static IEnumerable<RegIssue> TypeLibs()
    {
        foreach (var (hive, root) in new[] { (LM, @"SOFTWARE\Classes\TypeLib"), (CU, @"Software\Classes\TypeLib") })
            foreach (var lib in SubKeys(hive, root))
                foreach (var version in SubKeys(hive, lib.Path))
                {
                    var files = SubKeys(hive, version.Path).SelectMany(l => new[] { "win32", "win64" }.Select(p => Read(hive, $"{l.Path}\\{p}")))
                        .Where(f => f.Length > 0).Select(f => ResourceIndex().Replace(f, "")).ToList();
                    if (files.Count > 0 && files.All(f => !IsWindowsFile(f) && Sys.IsMissing(f)))
                        yield return new("Bibliothèques de types", $"{(Read(hive, version.Path) is { Length: > 0 } n ? n : lib.Name)} : {files[0]}", hive, version.Path);
                }
    }

    static bool IsWindowsFile(string path) => SafeDelete.Under(Environment.ExpandEnvironmentVariables(path).Trim('"'), Sys.WinDir);

    [GeneratedRegex(@"\\\d+$")] private static partial Regex ResourceIndex();
}
