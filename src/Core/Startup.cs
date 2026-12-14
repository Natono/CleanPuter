using System.Diagnostics;
using System.Text.RegularExpressions;

namespace CleanPuter.Core;

/// <summary>Something that starts or hooks in by itself. Set <see cref="Switch"/> to turn it on or off.</summary>
public sealed class AutoStart : Item
{
    public required string Kind { get; init; }
    public required string Name { get; init; }
    public required string Id { get; init; }
    public string Command { get; init; } = "";
    public string Exe { get; init; } = "";
    public string IconPath => Exe;
    public string Publisher { get; init; } = "";
    public string Scope { get; init; } = "";
    public bool Enabled { get; set; }
    public required Action<bool> Switch { get; init; }
    public Action? Delete { get; init; }

    public void Set(bool on) { Switch(on); Enabled = on; Raise(nameof(Enabled)); }
}

public static class Startup
{
    public const string Programs = "Programmes", Tasks = "Tâches planifiées", Services = "Services", Menus = "Menu contextuel";
    const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run", Run32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    const RegistryHive LM = RegistryHive.LocalMachine, CU = RegistryHive.CurrentUser;

    public static List<AutoStart> All() => [.. GetPrograms(), .. GetTasks(), .. GetServices(), .. GetMenus()];
    public static List<AutoStart> Background() => [.. GetPrograms(), .. GetTasks(), .. GetServices()];

    // ---------------------------------------------------------------- programs (same switch as the Task Manager)

    public static IEnumerable<AutoStart> GetPrograms()
    {
        foreach (var (hive, run, approved, scope) in new[] { (CU, Run, "Run", "Utilisateur"), (LM, Run, "Run", "Tous"), (LM, Run32, "Run32", "Tous") })
        {
            using var k = RegistryCleaner.Open(hive, run);
            foreach (var name in k?.GetValueNames().Where(n => n.Length > 0) ?? [])
            {
                var command = k!.GetValue(name)?.ToString() ?? "";
                var exe = Sys.SplitCommand(command).Exe;
                yield return new()
                {
                    Kind = Programs, Name = name, Id = $"run|{hive}|{run}|{name}", Command = command, Exe = exe, Publisher = Sys.Publisher(exe), Scope = scope,
                    Enabled = IsApproved(hive, approved, name), Switch = on => Approve(hive, approved, name, on),
                    Delete = () =>
                    {
                        using (var w = new StreamWriter(RegistryCleaner.NewBackupPath("demarrage"), false, System.Text.Encoding.Unicode))
                        {
                            w.WriteLine("Windows Registry Editor Version 5.00");
                            if (!RegistryCleaner.Export(w, hive, run, name)) throw new IOException("Sauvegarde impossible : l'entrée est conservée.");
                        }
                        using var key = RegistryCleaner.Open(hive, run, true);
                        key?.DeleteValue(name, false);
                    },
                };
            }
        }
        foreach (var (hive, folder, scope) in new[] { (CU, Environment.SpecialFolder.Startup, "Utilisateur"), (LM, Environment.SpecialFolder.CommonStartup, "Tous") })
        {
            var dir = new DirectoryInfo(Environment.GetFolderPath(folder));
            if (!dir.Exists) continue;
            foreach (var f in dir.EnumerateFiles().Where(f => f.Name != "desktop.ini"))
            {
                var exe = ShortcutTarget(f.FullName);
                yield return new()
                {
                    Kind = Programs, Name = Path.GetFileNameWithoutExtension(f.Name), Id = $"folder|{hive}|{f.Name}", Command = f.FullName, Exe = exe, Publisher = Sys.Publisher(exe), Scope = scope,
                    Enabled = IsApproved(hive, "StartupFolder", f.Name), Switch = on => Approve(hive, "StartupFolder", f.Name, on),
                    Delete = () => { if (SafeDelete.Recycle([f.FullName]).Count > 0) throw new UnauthorizedAccessException(); },
                };
            }
        }
    }

    static string ShortcutTarget(string path)
    {
        if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return path;
        string target = "";
        SafeDelete.OnSta(() => { lock (Sys.Com) { dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!; target = shell.CreateShortcut(path).TargetPath; } });
        return target;
    }

    static bool IsApproved(RegistryHive hive, string list, string name)
    {
        using var k = RegistryCleaner.Open(hive, Approved + list);
        return k?.GetValue(name) is not byte[] { Length: > 0 } b || (b[0] & 1) == 0;
    }

    static void Approve(RegistryHive hive, string list, string name, bool on)
    {
        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var k = root.CreateSubKey(Approved + list, true);
        var data = new byte[12];
        data[0] = (byte)(on ? 2 : 3);
        if (!on) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
        k.SetValue(name, data, RegistryValueKind.Binary);
    }

    // ---------------------------------------------------------------- scheduled tasks

    public static List<AutoStart> GetTasks()
    {
        using var _ = Sys.Com.EnterScope();
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
        service.Connect();
        var list = new List<AutoStart>();
        Read(service.GetFolder("\\"));
        return list;

        void Read(dynamic folder)
        {
            foreach (dynamic task in folder.GetTasks(1))
            {
                string command = "";
                try { foreach (dynamic action in task.Definition.Actions) if ((int)action.Type == 0) { command = $"\"{((string)action.Path).Trim('"')}\" {(string?)action.Arguments}".Trim(); break; } }
                catch (Exception e) when (e is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or IOException) { }
                var exe = Sys.SplitCommand(command).Exe;
                string path = task.Path;
                list.Add(new()
                {
                    Kind = Tasks, Name = (string)task.Name, Id = "task|" + path, Command = command, Exe = exe, Publisher = Sys.Publisher(exe), Scope = path[..path.LastIndexOf('\\')],
                    Enabled = (bool)task.Enabled,
                    Switch = on => Sys.RunChecked("schtasks.exe", "/Change", "/TN", path, on ? "/ENABLE" : "/DISABLE"),
                    Delete = () =>
                    {
                        var xml = Sys.RunChecked("schtasks.exe", "/Query", "/TN", path, "/XML");
                        File.WriteAllText(Path.ChangeExtension(RegistryCleaner.NewBackupPath("tache"), ".xml"), xml);
                        Sys.RunChecked("schtasks.exe", "/Delete", "/TN", path, "/F");
                    },
                });
            }
            foreach (dynamic sub in folder.GetFolders(0))
                if ((string)sub.Path != @"\Microsoft") Read(sub); // Windows' own tasks stay out of reach
        }
    }

    // ---------------------------------------------------------------- services

    public static IEnumerable<AutoStart> GetServices()
    {
        using var root = RegistryCleaner.Open(LM, @"SYSTEM\CurrentControlSet\Services");
        foreach (var name in root?.GetSubKeyNames() ?? [])
        {
            using var k = RegistryCleaner.Open(LM, @"SYSTEM\CurrentControlSet\Services\" + name);
            if (k?.GetValue("Type") is not int type || (type & 0x30) == 0 || k.GetValue("Start") is not int start || start is not (2 or 3)) continue;
            var command = k.GetValue("ImagePath")?.ToString() ?? "";
            var exe = Sys.SplitCommand(command).Exe;
            if (SafeDelete.Under(exe, Sys.WinDir)) continue;
            var publisher = Sys.Publisher(exe);
            if (publisher.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase)) continue;
            bool delayed = k.GetValue("DelayedAutostart") is 1;
            var display = k.GetValue("DisplayName")?.ToString();
            yield return new()
            {
                Kind = Services, Name = display is { Length: > 0 } && display[0] != '@' ? display : name, Id = "service|" + name, Command = command, Exe = exe, Publisher = publisher,
                Scope = start == 2 ? "Automatique" : "Manuel", Enabled = start == 2,
                // Manual rather than disabled: another program that really needs the service can still start it.
                Switch = on => Sys.RunChecked("sc.exe", "config", name, "start=", on ? delayed ? "delayed-auto" : "auto" : "demand"),
            };
        }
    }

    // ---------------------------------------------------------------- right-click menu

    public static IEnumerable<AutoStart> GetMenus()
    {
        const string blocked = @"Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked";
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (type, label) in new[] { ("*", "Fichiers"), ("AllFilesystemObjects", "Fichiers et dossiers"), ("Directory", "Dossiers"), ("Folder", "Dossiers"), (@"Directory\Background", "Fond de dossier"), ("Drive", "Disques") })
            foreach (var hive in new[] { CU, LM })
            {
                var basePath = $@"Software\Classes\{type}";
                using var handlers = RegistryCleaner.Open(hive, basePath + @"\shellex\ContextMenuHandlers");
                foreach (var name in handlers?.GetSubKeyNames() ?? [])
                {
                    using var h = RegistryCleaner.Open(hive, $@"{basePath}\shellex\ContextMenuHandlers\{name}");
                    var clsid = name.StartsWith('{') ? name : h?.GetValue("")?.ToString() ?? "";
                    if (!Guid.TryParse(clsid, out _) || !seen.Add(clsid)) continue;
                    using var server = RegistryCleaner.Open(LM, $@"Software\Classes\CLSID\{clsid}\InprocServer32") ?? RegistryCleaner.Open(CU, $@"Software\Classes\CLSID\{clsid}\InprocServer32");
                    var dll = Environment.ExpandEnvironmentVariables(server?.GetValue("")?.ToString() ?? "").Trim('"');
                    if (dll.Length == 0 || SafeDelete.Under(dll, Sys.WinDir)) continue;
                    using var b = RegistryCleaner.Open(CU, blocked);
                    yield return new()
                    {
                        Kind = Menus, Name = name.StartsWith('{') ? Path.GetFileNameWithoutExtension(dll) : name, Id = "menu|" + clsid, Command = dll, Exe = dll, Publisher = Sys.Publisher(dll), Scope = label,
                        Enabled = b?.GetValue(clsid) == null,
                        Switch = on =>
                        {
                            using var key = Registry.CurrentUser.CreateSubKey(blocked, true);
                            if (on) key.DeleteValue(clsid, false); else key.SetValue(clsid, name);
                        },
                    };
                }
                using var verbs = RegistryCleaner.Open(hive, basePath + @"\shell");
                foreach (var name in verbs?.GetSubKeyNames() ?? [])
                {
                    var path = $@"{basePath}\shell\{name}";
                    using var v = RegistryCleaner.Open(hive, path);
                    using var c = RegistryCleaner.Open(hive, path + @"\command");
                    var command = c?.GetValue("")?.ToString() ?? "";
                    var exe = Sys.SplitCommand(command).Exe;
                    if (command.Length == 0 || SafeDelete.Under(exe, Sys.WinDir) || !exe.Contains('\\')) continue;
                    var title = v?.GetValue("")?.ToString();
                    yield return new()
                    {
                        Kind = Menus, Name = title is { Length: > 0 } && title[0] != '@' ? title.Replace("&", "") : name, Id = $"verb|{hive}|{path}", Command = command, Exe = exe, Publisher = Sys.Publisher(exe), Scope = label,
                        Enabled = v?.GetValue("LegacyDisable") == null,
                        Switch = on =>
                        {
                            using var key = RegistryCleaner.Open(hive, path, true) ?? throw new IOException("Cette entrée n'existe plus.");
                            if (on) key.DeleteValue("LegacyDisable", false); else key.SetValue("LegacyDisable", "");
                        },
                    };
                }
            }
    }
}

/// <summary>An application seen through everything it leaves running in the background.</summary>
public sealed class BackgroundApp : Item
{
    public required string Name { get; init; }
    public required string Folder { get; init; }
    public string IconPath { get; init; } = "";
    public required string Publisher { get; init; }
    public required List<AutoStart> Entries { get; init; }
    public long Memory { get; init; }
    public int Processes { get; init; }
    public bool Asleep { get; init; }
    public bool Protected { get; init; }
    public string State => Protected ? "Protégée" : Asleep ? "En sommeil" : "Active";
    public string Summary => string.Join(", ", Entries.GroupBy(e => e.Kind).Select(g => g.Key switch
    {
        Startup.Programs => Fmt.Count(g.Count(), "lancement au démarrage", "lancements au démarrage"),
        Startup.Tasks => Fmt.Count(g.Count(), "tâche planifiée", "tâches planifiées"),
        _ => Fmt.Count(g.Count(), "service", "services"),
    }));
}

/// <summary>Puts apps to sleep: their automatic launches are switched off and remembered, so waking them restores exactly the same state.</summary>
public static class Optimizer
{
    static readonly string[] Security = ["defender", "antivirus", "security", "crowdstrike", "sentinel", "sophos", "eset", "kaspersky", "bitdefender", "norton", "mcafee", "trellix", "avast", "avg", "malwarebytes", "trend micro", "zscaler", "cisco", "fortinet", "forti", "palo alto", "globalprotect", "cortex", "tanium", "carbon black", "checkpoint", "check point", "withsecure", "f-secure", "qualys", "netskope", "ivanti", "pulse secure", "tailscale", "wireguard", "openvpn", "vpn", "bitlocker", "cleanputer"];

    static readonly Regex SecurityWord = new(@"\b(" + string.Join('|', Security.Select(Regex.Escape)) + ")", RegexOptions.IgnoreCase); // whole-word start: "eset" must not match "Preset"
    static bool IsSecurity(string text) => SecurityWord.IsMatch(text);

    public static List<BackgroundApp> Find()
    {
        var entries = Startup.Background().Select(e => (Entry: e, Key: Product(e.Exe))).Where(e => e.Key != null).GroupBy(e => e.Key!, StringComparer.OrdinalIgnoreCase);
        var running = new List<(string Path, long Memory)>();
        foreach (var p in Process.GetProcesses())
            using (p)
                try { if (p.MainModule?.FileName is { } f) running.Add((f, p.WorkingSet64)); }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { /* protected process */ }

        return entries.Select(g =>
        {
            var mine = running.Where(r => SafeDelete.Under(r.Path, g.Key)).ToList();
            var list = g.Select(e => e.Entry).ToList();
            var publisher = list.Select(e => e.Publisher).FirstOrDefault(p => p.Length > 0) ?? "";
            var name = g.Key.Contains(@"\WindowsApps\") ? Path.GetFileName(g.Key).Split('_')[0] : Path.GetFileName(g.Key);
            return new BackgroundApp
            {
                Name = name, Folder = g.Key, IconPath = mine.OrderByDescending(m => m.Memory).Select(m => m.Path).FirstOrDefault() ?? list[0].Exe, Publisher = publisher, Entries = list, Processes = mine.Count, Memory = mine.Sum(m => m.Memory),
                Asleep = Settings.Current.Asleep.ContainsKey(g.Key),
                Protected = IsSecurity(g.Key) || IsSecurity(publisher),
            };
        }).Where(a => a.Asleep || a.Entries.Any(e => e.Enabled)).OrderBy(a => a.Protected).ThenBy(a => a.Asleep).ThenByDescending(a => a.Memory).ToList();
    }

    /// <summary>C:\Program Files\Vendor or C:\Program Files\Vendor\Product for vendors with several products.</summary>
    public static string? Product(string exe)
    {
        string[] roots = [.. new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.CommonApplicationData }
            .Select(Environment.GetFolderPath)];
        foreach (var root in roots.Prepend(roots[2] + @"\Programs").Where(r => SafeDelete.Under(exe, r)))
        {
            var parts = exe[(root.Length + 1)..].Split('\\');
            int depth = parts[0].ToLowerInvariant() is "microsoft" or "google" or "common files" or "adobe" or "jetbrains" or "package cache" or "windowsapps" ? 2 : 1;
            return parts.Length > depth ? root + "\\" + string.Join('\\', parts.Take(depth)) : null;
        }
        return null;
    }

    public static void Sleep(BackgroundApp app)
    {
        if (app.Protected) throw new InvalidOperationException("Cette application protège ton PC : elle reste active.");
        var on = app.Entries.Where(e => e.Enabled).ToList();
        // Remember first: if the app crashes half way, waking up still restores everything.
        Settings.Current.Asleep[app.Folder] = [.. on.Select(e => e.Id)];
        Settings.Current.Save();
        var done = new List<AutoStart>();
        try { foreach (var e in on) { e.Set(false); done.Add(e); } }
        catch
        {
            foreach (var e in done) e.Set(true);
            Settings.Current.Asleep.Remove(app.Folder);
            Settings.Current.Save();
            throw;
        }
    }

    public static void Wake(BackgroundApp app)
    {
        var ids = Settings.Current.Asleep.GetValueOrDefault(app.Folder) ?? [];
        foreach (var e in app.Entries.Where(e => ids.Contains(e.Id))) e.Set(true);
        Settings.Current.Asleep.Remove(app.Folder);
        Settings.Current.Save();
    }
}
