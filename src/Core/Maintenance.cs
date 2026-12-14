using System.Globalization;
using System.Text.Json;

namespace CleanPuter.Core;

public sealed class Driver
{
    public required string Device { get; init; }
    public required string Category { get; init; }
    public required string Provider { get; init; }
    public required string Version { get; init; }
    public DateTime? Date { get; init; }
}

public sealed class DriverUpdate : Item
{
    public required string Title { get; init; }
    public required string Detail { get; init; }
    public long Size { get; init; }
    public required string UpdateId { get; init; }
}

/// <summary>Drivers through Windows Update: the only source signed and matched to the machine by Microsoft.</summary>
public static class Drivers
{
    public static List<Driver> Installed()
    {
        var list = new List<Driver>();
        const string root = @"SYSTEM\CurrentControlSet\Control\Class";
        using var classes = RegistryCleaner.Open(RegistryHive.LocalMachine, root);
        foreach (var guid in classes?.GetSubKeyNames() ?? [])
        {
            using var c = RegistryCleaner.Open(RegistryHive.LocalMachine, $"{root}\\{guid}");
            foreach (var n in c?.GetSubKeyNames().Where(s => s.Length == 4 && s.All(char.IsDigit)) ?? [])
            {
                using var k = RegistryCleaner.Open(RegistryHive.LocalMachine, $"{root}\\{guid}\\{n}");
                var provider = k?.GetValue("ProviderName")?.ToString() ?? "";
                if (k?.GetValue("DriverDesc") is not string device || provider.Length == 0 || provider == "Microsoft") continue;
                list.Add(new()
                {
                    Device = device, Provider = provider, Version = k.GetValue("DriverVersion")?.ToString() ?? "", Category = c!.GetValue("Class")?.ToString() ?? "",
                    Date = DateTime.TryParse(k.GetValue("DriverDate")?.ToString(), CultureInfo.InvariantCulture, out var d) ? d : null,
                });
            }
        }
        return [.. list.DistinctBy(d => (d.Device, d.Version)).OrderBy(d => d.Date)];
    }

    static dynamic Session() => Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session")!)!;

    static dynamic Search(dynamic session)
    {
        const int tooManyRoundTrips = unchecked((int)0x80244010); // big company servers answer in several goes: asking again resumes
        for (int attempt = 1; ; attempt++)
            try { return session.CreateUpdateSearcher().Search("IsInstalled=0 and Type='Driver' and IsHidden=0"); }
            catch (System.Runtime.InteropServices.COMException e) when (e.HResult == tooManyRoundTrips && attempt < 3) { }
            catch (System.Runtime.InteropServices.COMException e)
            { throw new InvalidOperationException($"Windows Update n'a pas répondu correctement (erreur 0x{e.HResult:X8}). Réessaie plus tard, ou passe par les paramètres de Windows.", e); }
    }

    public static List<DriverUpdate> Updates()
    {
        var list = new List<DriverUpdate>();
        dynamic found = Search(Session());
        foreach (dynamic u in found.Updates)
            list.Add(new() { Title = u.Title, Detail = $"{u.DriverManufacturer} · {(DateTime)u.DriverVerDate:d}", Size = (long)(decimal)u.MaxDownloadSize, UpdateId = u.Identity.UpdateID, Checked = true });
        return list;
    }

    /// <summary>Returns true when Windows asks for a restart.</summary>
    public static bool Install(IReadOnlyCollection<string> ids)
    {
        if (!Sys.IsAdmin) throw new UnauthorizedAccessException();
        dynamic session = Session();
        dynamic todo = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.UpdateColl")!)!;
        foreach (dynamic u in Search(session).Updates)
            if (ids.Contains((string)u.Identity.UpdateID))
            {
                if (!(bool)u.EulaAccepted) u.AcceptEula();
                todo.Add(u);
            }
        dynamic download = session.CreateUpdateDownloader();
        download.Updates = todo;
        download.Download();
        dynamic installer = session.CreateUpdateInstaller();
        installer.Updates = todo;
        dynamic result = installer.Install();
        if ((int)result.ResultCode != 2) throw new InvalidOperationException($"Windows Update n'a pas tout installé (code {(int)result.ResultCode}).");
        return (bool)result.RebootRequired;
    }

    public static void Backup(string folder) => Sys.RunChecked("pnputil.exe", "/export-driver", "*", folder);
}

public sealed record RestorePoint(int Sequence, string Description, DateTime Created);

public static class Restore
{
    public static List<RestorePoint> List()
    {
        var json = Sys.PowerShell("@(Get-ComputerRestorePoint | ForEach-Object { [pscustomobject]@{ s=$_.SequenceNumber; d=$_.Description; c=$_.ConvertToDateTime($_.CreationTime).ToString('o') } }) | ConvertTo-Json -Compress");
        if (string.IsNullOrWhiteSpace(json)) return [];
        using var doc = JsonDocument.Parse(json);
        var items = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : [doc.RootElement];
        return [.. items.Select(e => new RestorePoint(e.GetProperty("s").GetInt32(), e.GetProperty("d").GetString() ?? "", e.GetProperty("c").GetDateTime())).OrderByDescending(p => p.Created)];
    }

    /// <summary>False when Windows ignored the request (it allows one point per 24 h by default).</summary>
    public static bool Create()
    {
        int before = List().FirstOrDefault()?.Sequence ?? 0;
        Sys.PowerShell($"Checkpoint-Computer -Description 'CleanPuter {DateTime.Now:yyyy-MM-dd HH:mm}' -RestorePointType MODIFY_SETTINGS -WarningAction SilentlyContinue");
        return (List().FirstOrDefault()?.Sequence ?? 0) > before;
    }

    public static void Delete(RestorePoint p)
    {
        int code = Native.SRRemoveRestorePoint(p.Sequence);
        if (code != 0) throw new System.ComponentModel.Win32Exception(code);
    }
}

/// <summary>Long disk jobs run by Windows' own tools in a visible console, where they show progress and can be stopped.</summary>
public static class DiskTools
{
    static void Console(string title, string command) => Sys.Open("cmd.exe", $"/k title CleanPuter - {title} & {command}");

    public static void WipeFreeSpace(char drive) => Console("Effacement de l'espace libre", $@"cipher /w:{drive}:\");

    /// <summary>format.com then asks for the current volume label before touching anything: a second lock after ours.</summary>
    public static void WipeDrive(char drive)
    {
        if (char.ToUpperInvariant(drive) == char.ToUpperInvariant(Sys.WinDir[0])) throw new InvalidOperationException("Le disque de Windows ne peut pas être effacé.");
        Console("Effacement du lecteur", $"format {drive}: /FS:NTFS /P:1");
    }

    public static void Optimize(char drive) => Console("Optimisation", $"defrag {drive}: /O /U /V");
    public static void CleanComponents() => Console("Composants Windows", "dism /Online /Cleanup-Image /StartComponentCleanup");
    public static void Compress(string folder) => Console("Compression NTFS", $"compact /c /s:\"{folder}\" /i /q");
}

public static class Schedule
{
    const string TaskName = "CleanPuter - nettoyage";

    public static void Set(string frequency, int day, TimeSpan time)
    {
        var args = new List<string> { "/Create", "/F", "/TN", TaskName, "/TR", $"\"{Environment.ProcessPath}\" --clean", "/SC", frequency, "/ST", time.ToString(@"hh\:mm") };
        if (frequency == "WEEKLY") args.AddRange(["/D", new[] { "MON", "TUE", "WED", "THU", "FRI", "SAT", "SUN" }[day]]);
        if (frequency == "MONTHLY") args.AddRange(["/D", "1"]);
        Sys.RunChecked("schtasks.exe", [.. args]);
    }

    public static void Remove() { if (Exists()) Sys.RunChecked("schtasks.exe", "/Delete", "/F", "/TN", TaskName); }
    public static bool Exists() => Sys.Run("schtasks.exe", ["/Query", "/TN", TaskName]).Code == 0;

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static void AtLogon(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey, true);
        if (on) k.SetValue("CleanPuter", $"\"{Environment.ProcessPath}\" --tray"); else k.DeleteValue("CleanPuter", false);
    }
}
