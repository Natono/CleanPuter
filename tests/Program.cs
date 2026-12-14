// Self-checks of the logic that could lose data. Everything happens in a temporary folder and a throwaway registry key.
using System.Runtime.InteropServices;
using CleanPuter;
using CleanPuter.Core;
using Microsoft.Win32;

int failed = 0;
void Check(string name, bool ok) { Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {name}"); if (!ok) failed++; }
void Write(string path, int size, DateTime? when = null, byte seed = 1)
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    var data = new byte[size]; new Random(seed).NextBytes(data);
    File.WriteAllBytes(path, data);
    if (when is { } d) { File.SetCreationTimeUtc(path, d); File.SetLastWriteTimeUtc(path, d); File.SetLastAccessTimeUtc(path, d); }
}

var tmp = Path.Combine(Path.GetTempPath(), "CleanPuterTests-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(tmp);
var now = DateTime.UtcNow; var old = now.AddDays(-400);
const int Mo = 1 << 20;
try
{
    // ---- protected places
    var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    foreach (var p in new[] { @"C:\", @"C:\Windows", @"C:\Windows\System32\x.dll", @"c:\windows\", @"C:\Program Files", @"C:\Users", home, home + @"\AppData", home + @"\Documents", home + @"\Documents\..\..", @"C:\pagefile.sys", AppContext.BaseDirectory })
        Check("refused: " + p, SafeDelete.WhyBlocked(p) != null);
    Check("allowed: ordinary folder", SafeDelete.WhyBlocked(tmp) == null);
    Check("Under does not match a sibling", !SafeDelete.Under(@"C:\foobar", @"C:\foo"));

    // ---- command lines
    var exe = tmp + @"\with space\app.exe"; Write(exe, 10);
    Check("quoted command", Sys.SplitCommand($"\"{exe}\" /S") == (exe, "/S"));
    Check("unquoted command with spaces", Sys.SplitCommand($"{exe} /S /x") == (exe, "/S /x"));
    Check("missing unquoted command", Sys.SplitCommand(@"C:\No Where\un.exe /S") == (@"C:\No Where\un.exe", "/S"));

    // ---- missing files: only a certain absence counts
    Check("missing file", Sys.IsMissing(tmp + @"\nope.dll"));
    Check("present file", !Sys.IsMissing(exe));
    foreach (var p in new[] { "shell32.dll", @"\\server\share\x.dll", @"Q:\x.dll", "", @"%NOPE%\x.dll" }) Check($"not called missing: '{p}'", !Sys.IsMissing(p));

    // ---- scan
    Write(tmp + @"\scan\a\one.bin", 5000); Write(tmp + @"\scan\a\two.bin", 100); Write(tmp + @"\scan\three.txt", 9000);
    Directory.CreateSymbolicLinkOrJunction(tmp + @"\scan\loop", tmp + @"\scan");
    var root = new Scanner().Scan(tmp + @"\scan");
    Check("scan totals, junction not followed", root is { Files: 3, Size: 8192 + 4096 + 12288 });
    Check("biggest first", root.Children![0].Size >= root.Children[1].Size);
    root.Child("a")!.Child("one.bin")!.Detach();
    Check("detach updates every parent", root is { Files: 2, Size: 4096 + 12288 } && root.Child("a")!.Size == 4096);
    root.Child("a")!.ReplaceWith(new Scanner().Scan(tmp + @"\scan\a"));
    Check("rescan restores the totals", root is { Files: 3, Size: 8192 + 4096 + 12288 } && root.Child("a")!.Child("one.bin")!.FullPath == tmp + @"\scan\a\one.bin");

    var image = new TreemapRenderer(200, 120, null).Render(root);
    long Area(Node n) => (long)image.Rects[n].Width * image.Rects[n].Height;
    Check("treemap fills the surface", image.Owner.Count(o => o < 0) < 200 * 120 / 50);
    Check("treemap areas follow the sizes", Math.Abs(Area(root.Child("three.txt")!) / (200.0 * 120) - 0.5) < 0.03);

    // ---- deletion never follows a junction
    Write(tmp + @"\keep\precious.txt", 10); Directory.CreateDirectory(tmp + @"\trash");
    Directory.CreateSymbolicLinkOrJunction(tmp + @"\trash\link", tmp + @"\keep");
    SafeDelete.Permanent(tmp + @"\trash", 0);
    Check("junction target survives", !Directory.Exists(tmp + @"\trash") && File.Exists(tmp + @"\keep\precious.txt"));

    // ---- secure delete must not scramble another name of the same file
    Write(tmp + @"\hard\a.bin", 5000); var before = File.ReadAllBytes(tmp + @"\hard\a.bin");
    Fs.CreateHardLinkW(tmp + @"\hard\b.bin", tmp + @"\hard\a.bin", 0);
    SafeDelete.EraseFile(tmp + @"\hard\b.bin", 3);
    Check("hard-linked file intact after secure delete", !File.Exists(tmp + @"\hard\b.bin") && File.ReadAllBytes(tmp + @"\hard\a.bin").SequenceEqual(before));

    // ---- duplicates
    Write(tmp + @"\dup\a.bin", 200_000, old, 7); Write(tmp + @"\dup\sub\b.bin", 200_000, now, 7); Write(tmp + @"\dup\c.bin", 200_000, now, 8);
    Fs.CreateHardLinkW(tmp + @"\dup\a-link.bin", tmp + @"\dup\a.bin", 0);
    var almost = File.ReadAllBytes(tmp + @"\dup\a.bin"); almost[^1] ^= 1; File.WriteAllBytes(tmp + @"\dup\almost.bin", almost);
    var dups = Duplicates.Find([tmp + @"\dup", tmp + @"\dup\sub"], 1000, new Progress<string>(), default);
    Check("only true copies, hard links and last-byte changes excluded", dups.Count == 2 && dups.Any(d => d.Name == "b.bin"));
    foreach (var d in dups) d.Checked = true;
    Check("one copy always stays", Duplicates.Deletable(dups).Count == 1);

    // ---- wildcards
    Check("mask at any depth", Cleaner.Enumerate(tmp + @"\dup\**\*.bin").Count() == 5);
    Check("wildcard folder", Cleaner.Enumerate(tmp + @"\d*p\sub\*").Count() == 1);

    // ---- cookies: the kept sites stay
    var db = tmp + @"\Cookies";
    using (var s = new Sqlite(db, true, true)) s.Exec("CREATE TABLE cookies(host_key TEXT); INSERT INTO cookies VALUES('.google.com'),('mail.google.com'),('google.com'),('notgoogle.com'),('.ads.net');");
    Settings.Current.KeepCookies = ["google.com", "x' OR 1=1 --"];
    int n = Cleaner.ClearTable(db, "cookies", " WHERE NOT (" + Cleaner.KeepFilter("host_key") + ")", "", true);
    using (var s = new Sqlite(db, false)) Check("cookies of kept sites stay, others go", n == 2 && s.Column("SELECT host_key FROM cookies").Count == 3);

    // ---- winget table
    var table = "  - \r   \\ \r\nNom                 ID                Version  Disponible Source\r\n--------------------------------------------------------------------\r\n7-Zip 24 (x64)      7zip.7zip         24.01    25.00      winget\r\nMon app à moi       Foo.Bar           < 1.0    2.0        winget\r\n2 mises à niveau disponibles.\r\n";
    var ups = Apps.ParseWinget(table);
    Check("winget output", ups.Count == 2 && ups[0] is { Name: "7-Zip 24 (x64)", Id: "7zip.7zip", Current: "24.01", Available: "25.00" } && ups[1].Id == "Foo.Bar");

    // ---- registry: what is removed can be put back exactly
    const string key = @"Software\CleanPuterTests";
    using (var k = Registry.CurrentUser.CreateSubKey(key + @"\Sub \ é"))
    {
        k.SetValue("", "default"); k.SetValue("a\"b\\c", @"C:\x ""y"""); k.SetValue("n", 42); k.SetValue("q", 1L << 40, RegistryValueKind.QWord); k.SetValue("b", new byte[] { 1, 2, 255 });
        k.SetValue("e", "%TEMP%\\é", RegistryValueKind.ExpandString); k.SetValue("m", new[] { "un", "deux" }); k.SetValue("l", "two\r\nlines");
    }
    string Dump()
    {
        using var k = Registry.CurrentUser.OpenSubKey(key + @"\Sub \ é");
        return k == null ? "" : string.Join("|", k.GetValueNames().Order().Select(v => $"{v}={k.GetValueKind(v)}:{k.GetValue(v, null, RegistryValueOptions.DoNotExpandEnvironmentNames) switch { byte[] b => Convert.ToHexString(b), string[] a => string.Join(",", a), var o => o }}"));
    }
    var reference = Dump();
    var (done, errors, backup) = RegistryCleaner.Fix([new RegIssue("", "", RegistryHive.CurrentUser, key)]);
    Check("registry key removed", done == 1 && errors.Count == 0 && Dump() == "");
    Check("registry backup restores it identically", Sys.Run("reg.exe", ["import", backup]).Code == 0 && Dump() == reference && reference.Length > 0);
    Registry.CurrentUser.DeleteSubKeyTree(key, false);
    File.Delete(backup);

    // ---- suggestions
    var h = tmp + @"\home";
    void Project(string name, DateTime when, string deps = "node_modules", params string[] files)
    {
        Write($@"{h}\{name}\{deps}\x.bin", 2 * Mo, when);
        foreach (var f in files) Write($@"{h}\{name}\{f}", 10, when);
    }
    Project("idle", old, "node_modules", "package.json", "package-lock.json");
    Project("active", now, "node_modules", "package.json", "package-lock.json");
    Project("tool", old, "node_modules", "package.json");                   // an installed tool: no lock file, no repository
    Project(@"nvm\node_modules\npm", old, "node_modules", "package.json", "package-lock.json");
    Project("photos", old, "bin", "holiday.txt");                           // a "bin" folder that is not a .NET project
    Project("net", old, "bin", "app.csproj");
    Write(h + @"\AppData\Local\npm-cache\c.bin", 2 * Mo, old);
    foreach (var v in new[] { "app-1.9.0", "app-1.10.0" }) Write($@"{h}\AppData\Local\Chatty\{v}\c.exe", 2 * Mo, old);
    Write(h + @"\AppData\Local\Chatty\Update.exe", 10, old);
    Write(h + @"\Downloads\setup.exe", 2 * Mo, old); Write(h + @"\Downloads\new.exe", 2 * Mo, now);
    Write(h + @"\Downloads\pack.zip", 2 * Mo, now); Write(h + @"\Downloads\pack\f.bin", 3 * Mo, now); Write(h + @"\Downloads\other.zip", 2 * Mo, now); Write(h + @"\Downloads\other\f.txt", 10, now);
    Write(h + @"\oracle.dmp", 2 * Mo, old); Write(h + @"\crash.dmp", 2 * Mo, old); using (var s = File.OpenWrite(h + @"\crash.dmp")) s.Write("MDMP"u8); File.SetLastWriteTimeUtc(h + @"\crash.dmp", old);
    Write(h + @"\Downloads\film.mkv", 2 * Mo, now, 3); Write(h + @"\Downloads\film (1).mkv", 2 * Mo, now, 3); Write(h + @"\Downloads\film (2).mkv", 2 * Mo, now, 4);
    var found = new Suggester(new Scanner().Scan(h), [], now, h).Run();
    string Of(string id) => string.Join(",", (found.FirstOrDefault(s => s.Id == id)?.Items ?? []).Select(i => Path.GetRelativePath(h, i.FullPath)).Order());
    Check("idle projects: " + Of("build.idle"), Of("build.idle") == @"idle\node_modules,net\bin");
    Check("active project kept apart, unchecked", Of("build.active") == @"active\node_modules" && found.First(s => s.Id == "build.active").Items.All(i => !i.Checked));
    Check("older app version only: " + Of("oldversions"), Of("oldversions") == @"AppData\Local\Chatty\app-1.9.0");
    Check("package cache", Of("devcache") == @"AppData\Local\npm-cache");
    Check("old installers", Of("installers") == @"Downloads\setup.exe");
    Check("extracted archive", Of("extracted") == @"Downloads\pack.zip");
    Check("database dump is not a crash report: " + Of("crash"), Of("crash") == "crash.dmp");
    Check("identical copy only: " + Of("copies"), Of("copies") == @"Downloads\film (1).mkv");
    Check("excluded folder", new Suggester(new Scanner().Scan(h), [h + @"\idle"], now, h).Run().First(s => s.Id == "build.idle").Items.Count == 1);

    RecoveryTests.Run(Check, tmp);

    Check("icon with a number", AppIcon.Split(@"""C:\a, b\x.exe"",-101") == (@"C:\a, b\x.exe", -101));
    Check("icon with a comma in its path", AppIcon.Split(@"C:\a, b\x.exe") == (@"C:\a, b\x.exe", 0));
    Check("icon of a program", AppIcon.Read(Environment.SystemDirectory + @"\shell32.dll,3") is { Width: > 0 });
    var broken = Path.Combine(tmp, "broken.png"); File.WriteAllText(broken, "not an image");
    Check("damaged or missing icon", AppIcon.Read(broken) == null && AppIcon.Read(tmp + @"\none.exe") == null);

    // Two pages may read the same Windows component at once.
    string? clash = null;
    Parallel.For(0, 40, i => { try { if (i % 2 == 0) Startup.GetPrograms().Count(); else Startup.GetTasks(); } catch (Exception e) { clash = e.Message; } });
    Check("startup entries read by several pages at once: " + clash, clash == null);

    Check("product folder", Optimizer.Product(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + @"\Google\Drive\x\y.exe")?.EndsWith(@"\Google\Drive") == true);
}
finally { SafeDelete.Permanent(tmp, 0); }

// ---- every page builds and lays out (nothing is shown, no scan is started)
SafeDelete.OnSta(() =>
{
    var app = new App(); app.InitializeComponent();
    foreach (var type in typeof(App).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(PageBase))))
        try
        {
            var page = (PageBase)Activator.CreateInstance(type)!;
            page.Measure(new(1000, 700)); page.Arrange(new(0, 0, 1000, 700));
            Check("page " + type.Name, true);
            var refresh = page.Template.FindName("PART_Refresh", page) as System.Windows.Controls.Button;
            Check("refresh button " + type.Name, refresh != null && (refresh.Visibility == System.Windows.Visibility.Visible) == (type.Name != "SettingsPage"));
        }
        catch (Exception e) { Check($"page {type.Name}: {e.GetBaseException().Message}\n{e.GetBaseException().StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("CleanPuter"))}", false); }
});
Console.WriteLine(failed == 0 ? "\nAll good." : $"\n{failed} failed.");
return failed;

static partial class Fs
{
    [DllImport("kernel32", CharSet = CharSet.Unicode)] public static extern bool CreateHardLinkW(string link, string target, nint security);

    extension(Directory)
    {
        /// <summary>Junctions need no privilege, unlike symbolic links.</summary>
        public static void CreateSymbolicLinkOrJunction(string link, string target) => Sys.RunChecked("cmd.exe", "/c", "mklink", "/J", link, target);
    }
}
