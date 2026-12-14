using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace CleanPuter.Core;

/// <summary>One line of the sheet. Without a value it is a sub-heading.</summary>
public sealed record Spec(string Label, string? Value = null);

public sealed record SpecSection(string Title, string Icon, string Summary, List<Spec> Items) { public override string ToString() => Title; }

/// <summary>What the machine is made of, read through WMI, the registry and .NET. Read-only.</summary>
public static class Hardware
{
    const string Cim = @"root\cimv2", Wmi = @"root\wmi", Storage = @"root\Microsoft\Windows\Storage";

    sealed class Row : Dictionary<string, object?>
    {
        public string Text(string key) => TryGetValue(key, out var v) ? Convert.ToString(v, CultureInfo.CurrentCulture)?.Trim() ?? "" : "";
        public long Number(string key) => long.TryParse(Text(key), out var n) ? n : 0;
        public string Date(string key) => DateTime.TryParseExact(Text(key).PadRight(8)[..8], "yyyyMMdd", null, DateTimeStyles.None, out var d) ? d.ToString("d") : "";
        /// <summary>Monitors give their names as arrays of character codes.</summary>
        public string Chars(string key) => TryGetValue(key, out var v) && v is Array a ? string.Concat(a.Cast<object>().Select(c => (char)Convert.ToInt32(c)).TakeWhile(c => c != 0)).Trim() : "";
    }

    /// <summary>Empty when the class is missing or reserved to administrators: the sheet then just shows less.</summary>
    static List<Row> Query(string scope, string wql)
    {
        var rows = new List<Row>();
        try
        {
            using var _ = Sys.Com.EnterScope();
            dynamic locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator")!)!;
            foreach (dynamic o in locator.ConnectServer(".", scope).ExecQuery(wql))
            {
                var row = new Row();
                foreach (dynamic p in o.Properties_) row[(string)p.Name] = p.Value;
                rows.Add(row);
            }
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or InvalidCastException) { }
        return rows;
    }

    public static List<SpecSection> Read(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        (string Title, string Icon, Func<(string, List<Spec>)> Build)[] sections =
        [
            ("Ordinateur", "", Computer), ("Processeur", "", Processor), ("Mémoire", "", Memory), ("Carte mère", "", Board), ("Graphismes", "", Graphics),
            ("Stockage", "", Disks), ("Batterie", "", Battery), ("Réseau", "", Network), ("Audio", "", Sound), ("Périphériques", "", Devices),
        ];
        var result = new List<SpecSection>();
        foreach (var s in sections)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report("Lecture : " + s.Title);
            var (summary, items) = s.Build();
            items.RemoveAll(i => i.Value?.Length == 0);
            if (items.Count > 0) result.Add(new(s.Title, s.Icon, summary, items));
        }
        return result;
    }

    public static string ToText(IEnumerable<SpecSection> sections)
    {
        var text = new StringBuilder($"Fiche matérielle CleanPuter, {DateTime.Now:g}\r\n");
        foreach (var s in sections)
        {
            text.Append($"\r\n{s.Title.ToUpper()}\r\n");
            foreach (var i in s.Items) text.Append(i.Value == null ? $"  [{i.Label}]\r\n" : $"  {i.Label} : {i.Value}\r\n");
        }
        return text.ToString();
    }

    static (string, List<Spec>) Computer()
    {
        var os = Query(Cim, "select Caption,Version,OSArchitecture,InstallDate from Win32_OperatingSystem").FirstOrDefault() ?? [];
        var pc = Query(Cim, "select Manufacturer,Model from Win32_ComputerSystem").FirstOrDefault() ?? [];
        var bios = Query(Cim, "select SerialNumber from Win32_BIOS").FirstOrDefault() ?? [];
        using var v = RegistryCleaner.Open(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        using var boot = RegistryCleaner.Open(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        return ($"{pc.Text("Manufacturer")} {pc.Text("Model")}",
        [
            new("Modèle", $"{pc.Text("Manufacturer")} {pc.Text("Model")}".Trim()), new("Nom du PC", Environment.MachineName), new("Numéro de série", bios.Text("SerialNumber")),
            new("Système", os.Text("Caption").Replace("Microsoft ", "")), new("Version", $"{v?.GetValue("DisplayVersion")} (build {Environment.OSVersion.Version.Build}.{v?.GetValue("UBR")})"),
            new("Architecture", os.Text("OSArchitecture")), new("Installé le", os.Date("InstallDate")), new("Allumé depuis", Uptime(up)),
            new("Démarrage sécurisé", boot?.GetValue("UEFISecureBootEnabled") switch { 1 => "Activé", 0 => "Désactivé", _ => "" }),
        ]);
    }

    public static string Uptime(TimeSpan t) => t.TotalDays >= 1 ? $"{(int)t.TotalDays} j {t.Hours} h" : $"{t.Hours} h {t.Minutes:00}";

    static (string, List<Spec>) Processor()
    {
        var items = new List<Spec>(); var name = "";
        foreach (var c in Query(Cim, "select * from Win32_Processor"))
        {
            name = c.Text("Name");
            items.AddRange([new(name), new("Cœurs", c.Text("NumberOfCores")), new("Processeurs logiques", c.Text("NumberOfLogicalProcessors")),
                new("Fréquence de base", $"{c.Number("MaxClockSpeed") / 1000.0:0.0#} GHz"), new("Cache L2", Fmt.Size(c.Number("L2CacheSize") * 1024)), new("Cache L3", Fmt.Size(c.Number("L3CacheSize") * 1024)),
                new("Support", c.Text("SocketDesignation")), new("Identification", c.Text("Description"))]);
        }
        return (name, items);
    }

    static (string, List<Spec>) Memory()
    {
        var sticks = Query(Cim, "select * from Win32_PhysicalMemory");
        long slots = Query(Cim, "select MemoryDevices from Win32_PhysicalMemoryArray").Sum(a => a.Number("MemoryDevices")), total = sticks.Sum(s => s.Number("Capacity"));
        static string Kind(long code) => code switch { 20 => "DDR", 21 => "DDR2", 24 => "DDR3", 26 => "DDR4", 29 => "LPDDR3", 30 => "LPDDR4", 34 => "DDR5", 35 => "LPDDR5", _ => "" };
        // Many laptops report the manufacturer as its JEDEC code.
        static string Maker(string s) => s.StartsWith("80AD") ? "SK hynix" : s.StartsWith("80CE") ? "Samsung" : s.StartsWith("802C") ? "Micron" : s.StartsWith("0198") ? "Kingston" : s;
        var items = new List<Spec> { new("Total", Fmt.Size(total)), new("Emplacements occupés", slots >= sticks.Count ? $"{sticks.Count} sur {slots}" : $"{sticks.Count}") };
        foreach (var s in sticks)
            items.AddRange([new(s.Text("DeviceLocator")), new("Taille", Fmt.Size(s.Number("Capacity"))), new("Type", Kind(s.Number("SMBIOSMemoryType"))),
                new("Vitesse", s.Number("ConfiguredClockSpeed") is > 0 and var mt ? $"{mt} MT/s" : ""), new("Fabricant", Maker(s.Text("Manufacturer"))), new("Référence", s.Text("PartNumber"))]);
        var first = sticks.FirstOrDefault() ?? [];
        return ($"{Fmt.Size(total)} {Kind(first.Number("SMBIOSMemoryType"))}".Trim(), items);
    }

    static (string, List<Spec>) Board()
    {
        var b = Query(Cim, "select * from Win32_BaseBoard").FirstOrDefault() ?? [];
        var bios = Query(Cim, "select * from Win32_BIOS").FirstOrDefault() ?? [];
        return ($"{b.Text("Manufacturer")} {b.Text("Product")}", [new("Fabricant", b.Text("Manufacturer")), new("Modèle", b.Text("Product")), new("Révision", b.Text("Version")),
            new("BIOS"), new("Éditeur", bios.Text("Manufacturer")), new("Version", bios.Text("SMBIOSBIOSVersion")), new("Date", bios.Date("ReleaseDate"))]);
    }

    static (string, List<Spec>) Graphics()
    {
        var items = new List<Spec>(); var names = new List<string>();
        foreach (var g in Query(Cim, "select * from Win32_VideoController"))
        {
            var name = g.Text("Name");
            names.Add(name);
            items.AddRange([new(name), new("Mémoire vidéo", VideoMemory(name) is > 0 and var m ? Fmt.Size(m) : ""),
                new("Affichage", g.Number("CurrentHorizontalResolution") is > 0 and var w ? $"{w} × {g.Text("CurrentVerticalResolution")}, {g.Text("CurrentRefreshRate")} Hz" : ""),
                new("Pilote", $"{g.Text("DriverVersion")} du {g.Date("DriverDate")}")]);
        }
        var sizes = Query(Wmi, "select * from WmiMonitorBasicDisplayParams").ToDictionary(r => r.Text("InstanceName"));
        foreach (var m in Query(Wmi, "select * from WmiMonitorID"))
        {
            var name = m.Chars("UserFriendlyName");
            var s = sizes.GetValueOrDefault(m.Text("InstanceName")) ?? [];
            double w = s.Number("MaxHorizontalImageSize"), h = s.Number("MaxVerticalImageSize");
            items.AddRange([new("Écran " + (name.Length > 0 ? name : $"intégré ou sans nom ({m.Chars("ManufacturerName")} {m.Chars("ProductCodeID")})")),
                new("Diagonale", w > 0 && h > 0 ? $"{Math.Sqrt(w * w + h * h) / 2.54:0.0} pouces" : ""), new("Année", m.Number("YearOfManufacture") is > 1990 and var y ? $"{y}" : "")]);
        }
        return (names.FirstOrDefault() ?? "", items);
    }

    /// <summary>WMI stops counting at 4 GB, the driver's registry key does not.</summary>
    static long VideoMemory(string adapter)
    {
        const string root = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        using var k = RegistryCleaner.Open(RegistryHive.LocalMachine, root);
        foreach (var n in k?.GetSubKeyNames().Where(n => n.Length == 4) ?? [])
        {
            using var d = RegistryCleaner.Open(RegistryHive.LocalMachine, $@"{root}\{n}");
            if (d?.GetValue("DriverDesc") as string == adapter && d.GetValue("HardwareInformation.qwMemorySize") is long size) return size;
        }
        return 0;
    }

    static (string, List<Spec>) Disks()
    {
        var items = new List<Spec>(); long total = 0;
        foreach (var d in Query(Storage, "select * from MSFT_PhysicalDisk"))
        {
            total += d.Number("Size");
            items.AddRange([new(d.Text("FriendlyName")), new("Capacité", Fmt.Size(d.Number("Size"))), new("Type", d.Number("MediaType") switch { 3 => "Disque dur", 4 => "SSD", _ => "" }),
                new("Connexion", d.Number("BusType") switch { 17 => "NVMe", 11 => "SATA", 7 => "USB", 8 => "RAID", 12 => "Carte SD", _ => "" }),
                new("Santé", d.Number("HealthStatus") switch { 0 => "Bonne", 1 => "À surveiller", 2 => "Défaillant : sauvegarde tes données", _ => "Inconnue" }), new("Microprogramme", d.Text("FirmwareVersion"))]);
            if (!Sys.IsAdmin) { items.Add(new("Température et usure", "En mode administrateur seulement")); continue; }
            var path = d.Text("ObjectId").Replace("\\", "\\\\").Replace("\"", "\\\"");
            var r = Query(Storage, $"associators of {{MSFT_PhysicalDisk.ObjectId=\"{path}\"}} where ResultClass = MSFT_StorageReliabilityCounter").FirstOrDefault();
            if (r == null) continue;
            items.AddRange([new("Température", r.Number("Temperature") is > 0 and var t ? $"{t} °C" : ""), new("Usure", r.Text("Wear").Length > 0 ? r.Text("Wear") + " %" : ""),
                new("Heures de fonctionnement", r.Number("PowerOnHours") is > 0 and var hours ? $"{hours:N0}" : "")]);
        }
        items.Add(new("Lecteurs"));
        foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady))
            items.Add(new(d.Name.TrimEnd('\\') + " " + d.VolumeLabel, $"{Fmt.Size(d.AvailableFreeSpace)} libres sur {Fmt.Size(d.TotalSize)}, {d.DriveFormat}"));
        return (Fmt.Size(total), items);
    }

    static (string, List<Spec>) Battery()
    {
        var b = Query(Cim, "select EstimatedChargeRemaining from Win32_Battery").FirstOrDefault();
        if (b == null) return ("", []);
        var s = Query(Wmi, "select * from BatteryStaticData").FirstOrDefault() ?? [];
        long design = s.Number("DesignedCapacity"), full = (Query(Wmi, "select * from BatteryFullChargedCapacity").FirstOrDefault() ?? []).Number("FullChargedCapacity");
        var health = design > 0 && full > 0 ? $"{Math.Min(100, 100.0 * full / design):0} %" : "";
        return (health.Length > 0 ? health + " de sa capacité d'origine" : b.Text("EstimatedChargeRemaining") + " %",
            [new("Charge", b.Text("EstimatedChargeRemaining") + " %"), new("Capacité restante", health), new("Pleine aujourd'hui", full > 0 ? $"{full / 1000.0:0.0} Wh" : ""),
             new("Pleine à l'origine", design > 0 ? $"{design / 1000.0:0.0} Wh" : ""), new("Modèle", s.Text("DeviceName"))]);
    }

    static (string, List<Spec>) Network()
    {
        var items = new List<Spec>(); var main = "";
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
        {
            var ip = n.GetIPProperties();
            string V4(IEnumerable<System.Net.IPAddress> a) => string.Join(", ", a.Where(x => x.AddressFamily == AddressFamily.InterNetwork));
            var gateway = V4(ip.GatewayAddresses.Select(g => g.Address));
            if (main.Length == 0 && gateway.Length > 0) main = n.Name;
            items.AddRange([new($"{n.Name} · {n.Description}"), new("Adresse IP", V4(ip.UnicastAddresses.Select(a => a.Address))), new("Passerelle", gateway), new("DNS", V4(ip.DnsAddresses)),
                new("Vitesse", n.Speed > 0 ? $"{n.Speed / 1e6:N0} Mbit/s" : ""), new("Adresse MAC", string.Join(":", n.GetPhysicalAddress().GetAddressBytes().Select(x => x.ToString("X2"))))]);
        }
        return (main.Length > 0 ? main : "Non connecté", items);
    }

    static (string, List<Spec>) Sound()
    {
        var all = Query(Cim, "select Name,Manufacturer from Win32_SoundDevice");
        return (all.FirstOrDefault()?.Text("Name") ?? "", [.. all.Select(s => new Spec(s.Text("Name"), s.Text("Manufacturer")))]);
    }

    static (string, List<Spec>) Devices()
    {
        (string Class, string Label)[] kinds = [("Camera", "Caméra"), ("Keyboard", "Clavier"), ("Mouse", "Souris"), ("Biometric", "Biométrie"), ("Bluetooth", "Bluetooth"), ("PrintQueue", "Imprimante")];
        var all = Query(Cim, "select Name,PNPClass,ConfigManagerErrorCode from Win32_PnPEntity where Present = true");
        var items = new List<Spec>();
        var broken = all.Where(d => d.Number("ConfigManagerErrorCode") is not (0 or 22 or 45)).ToList(); // 22: disabled on purpose, 45: unplugged
        if (broken.Count > 0) items.Add(new("En erreur"));
        foreach (var d in broken) items.Add(new(d.Text("Name").Length > 0 ? d.Text("Name") : "Périphérique inconnu", $"Code {d.Text("ConfigManagerErrorCode")} du Gestionnaire de périphériques"));
        foreach (var (kind, label) in kinds)
        {
            var names = all.Where(d => d.Text("PNPClass") == kind).Select(d => d.Text("Name")).Distinct().ToList();
            if (names.Count == 0) continue;
            items.Add(new(label));
            items.AddRange(names.Select(n => new Spec(n, "Présent")));
        }
        return (broken.Count == 0 ? "Aucune erreur" : Fmt.Count(broken.Count, "en erreur", "en erreur"), items);
    }

    // ---------------------------------------------------------------- live values

    static long _idle, _total;
    /// <summary>Processor load since the previous call, in percent.</summary>
    public static double CpuLoad()
    {
        if (!Native.GetSystemTimes(out long idle, out long kernel, out long user)) return 0;
        long total = kernel + user, di = idle - _idle, dt = total - _total; // kernel time includes idle time
        (_idle, _total) = (idle, total);
        return dt <= 0 ? 0 : Math.Clamp(100.0 * (dt - di) / dt, 0, 100);
    }

    public static (long Used, long Total) Ram()
    {
        var m = new Native.MemoryStatus { Length = (uint)Marshal.SizeOf<Native.MemoryStatus>() };
        return Native.GlobalMemoryStatusEx(ref m) ? ((long)(m.Total - m.Available), (long)m.Total) : (0, 1);
    }
}

public static partial class Native
{
    [DllImport("kernel32")] public static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [StructLayout(LayoutKind.Sequential)]
    public struct MemoryStatus { public uint Length, Load; public ulong Total, Available, PageTotal, PageAvailable, VirtualTotal, VirtualAvailable, Extended; }
    [DllImport("kernel32")] public static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
