using System.Text.RegularExpressions;

namespace CleanPuter.Core;

public enum Confidence { Safe, Likely, Review }

public sealed class SuggestedItem(Node node, string note) : Item
{
    public Node Node => node;
    public string FullPath { get; } = node.FullPath;
    public string Note => note;
    public long Size => node.Size;
}

public sealed class Suggestion
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Why { get; init; }
    public required string Icon { get; init; }
    public required Confidence Level { get; init; }
    public List<SuggestedItem> Items { get; set; } = [];
    /// <summary>Set when Windows itself must do the cleaning: no file is deleted by us.</summary>
    public string? ActionLabel { get; init; }
    public Action? Action { get; init; }
    public long FixedSize { get; init; }
    public long Size => Action != null ? FixedSize : Items.Sum(i => i.Size);
    public bool HasItems => Action == null;
    public string LevelText => Level switch { Confidence.Safe => "Sans risque", Confidence.Likely => "Sûrement inutile", _ => "À vérifier" };
    public string CountText => HasItems ? Fmt.Count(Items.Count, "élément", "éléments") : "Géré par Windows";
}

/// <summary>Looks at a scanned tree and explains what is probably not useful any more.</summary>
public sealed class Suggester(Node root, IReadOnlyCollection<string> ignored, DateTime now, string? home = null)
{
    readonly string _home = home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    string Local => _home + @"\AppData\Local";
    string Roaming => _home + @"\AppData\Roaming";
    readonly Dictionary<string, Suggestion> _found = [];
    readonly HashSet<string> _claimed = new(StringComparer.OrdinalIgnoreCase);
    const long Mo = 1 << 20;

    public List<Suggestion> Run(CancellationToken ct = default)
    {
        KnownPlaces();
        Walk(root, root.FullPath, ct);
        Copies(ct);
        return [.. _found.Values.Where(s => s.Size >= Mo).OrderBy(s => s.Level).ThenByDescending(s => s.Size)];
    }

    void Add(string id, string title, string why, string icon, Confidence level, Node node, string note)
    {
        if (node.Size == 0) return;
        var path = node.FullPath;
        if (SafeDelete.WhyBlocked(path) != null || ignored.Contains(id) || ignored.Any(i => SafeDelete.Under(path, i))) return;
        // A file must never be counted twice: the first rule that claims a folder wins.
        for (var n = node; n != null; n = n.Parent) if (_claimed.Contains(n.FullPath)) return;
        _claimed.Add(path);
        if (!_found.TryGetValue(id, out var s)) _found[id] = s = new() { Id = id, Title = title, Why = why, Icon = icon, Level = level };
        s.Items.Add(new(node, note) { Checked = level == Confidence.Safe });
    }

    string Age(DateTime d)
    {
        int days = (int)(now - d).TotalDays;
        return days < 1 ? "aujourd'hui" : days < 60 ? $"il y a {Fmt.Count(days, "jour", "jours")}" : days < 730 ? $"il y a {days / 30} mois" : $"il y a {days / 365} ans";
    }

    bool Older(DateTime d, int days) => (now - d).TotalDays > days;

    Node? At(string path)
    {
        if (!SafeDelete.Under(path, root.Name)) return null;
        Node? n = root;
        foreach (var part in path[root.Name.TrimEnd('\\').Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            if ((n = n.Child(part)) == null) return null;
        return n;
    }

    void KnownPlaces()
    {
        (string Path, string Name)[] caches =
        [
            (Local + @"\npm-cache", "npm"), (Local + @"\pnpm-cache", "pnpm"), (Local + @"\Yarn\Cache", "Yarn"), (_home + @"\.bun\install\cache", "Bun"),
            (Local + @"\pip\Cache", "pip"), (Local + @"\uv\cache", "uv"), (Local + @"\pypoetry\Cache\cache", "Poetry"),
            (_home + @"\.nuget\packages", "NuGet"), (Local + @"\NuGet\v3-cache", "NuGet HTTP"),
            (_home + @"\.gradle\caches", "Gradle"), (_home + @"\.cargo\registry", "Cargo"), (_home + @"\go\pkg\mod", "Go"), (Local + @"\go-build", "Go (compilation)"),
            (Local + @"\electron\Cache", "Electron"), (Local + @"\electron-builder\Cache", "electron-builder"), (Local + @"\node-gyp\Cache", "node-gyp"), (Local + @"\Composer\files", "Composer"),
        ];
        foreach (var (path, name) in caches)
            if (At(path) is { } n) Add("devcache", "Caches de gestionnaires de paquets", "Des copies de paquets déjà téléchargés. Tes outils les rechargent tout seuls au besoin, avec une connexion Internet.", "", Confidence.Safe, n, name);

        if (At(_home + @"\.m2\repository") is { } maven)
            Add("maven", "Dépôt Maven local", "Retéléchargeable, sauf les paquets que tu as installés toi-même avec mvn install.", "\uE7B8", Confidence.Review, maven, "Maven");

        foreach (var (path, name) in new[] { (Local + @"\ms-playwright", "Playwright"), (Local + @"\Cypress\Cache", "Cypress"), (_home + @"\.cache\puppeteer", "Puppeteer") })
            if (At(path) is { } n) Add("testbrowsers", "Navigateurs de test", "Des navigateurs complets téléchargés par des outils de test. À réinstaller avec l'outil si tu t'en sers encore.", "", Confidence.Likely, n, name);

        foreach (var (path, name) in new[] { (_home + @"\.cache\huggingface", "Hugging Face"), (_home + @"\.ollama\models", "Ollama"), (_home + @"\.lmstudio\models", "LM Studio"), (_home + @"\.cache\torch", "PyTorch") })
            if (At(path) is { } n) Add("aimodels", "Modèles d'IA téléchargés", "Souvent plusieurs gigaoctets par modèle. Retéléchargeables, mais c'est long.", "", Confidence.Review, n, name);

        foreach (var p in new[] { Local + @"\CrashDumps", Local + @"\Microsoft\Windows\WER" })
            if (At(p) is { } n) Crash(n, "Vidages mémoire");

        var drive = Path.GetPathRoot(root.Name)!;
        foreach (var name in new[] { "NVIDIA", "AMD", "Intel", "SWSetup", "Dell" })
            if (At(drive + name) is { IsDir: true } n && Older(n.Modified, 30))
                Add("drivers", "Restes d'installation de pilotes", "Les installateurs se décompressent ici puis oublient de ranger. Les pilotes installés n'en dépendent pas.", "", Confidence.Likely, n, "Modifié " + Age(n.Modified));

        foreach (var p in new[] { Roaming + @"\Apple Computer\MobileSync\Backup", _home + @"\Apple\MobileSync\Backup" })
            foreach (var b in At(p)?.Children ?? [])
                Add("iphone", "Sauvegardes d'iPhone ou d'iPad", "Garde au moins la plus récente si tu n'utilises pas iCloud.", "", Confidence.Review, b, "Sauvegarde faite " + Age(b.Modified));

        // Squirrel-style apps (Discord, Slack, GitHub Desktop…) keep the previous versions next to the current one.
        foreach (var app in At(Local)?.Children?.Where(c => c.Child("Update.exe") != null) ?? [])
        {
            var versions = app.Children!.Where(c => c.IsDir && c.Name.StartsWith("app-", StringComparison.OrdinalIgnoreCase))
                .Select(c => (Node: c, V: Version.TryParse(c.Name[4..].Split('-')[0], out var v) ? v : null)).Where(c => c.V != null).OrderByDescending(c => c.V).ToList();
            foreach (var old in versions.Skip(1))
                Add("oldversions", "Anciennes versions d'applications", "L'application s'est mise à jour en gardant la version précédente. Seule la plus récente sert.", "", Confidence.Likely, old.Node, $"{app.Name} : remplacée par la {versions[0].V}");
        }

        if (At(drive + "hiberfil.sys") is { } hiber && !ignored.Contains("hiber"))
            _found["hiber"] = new()
            {
                Id = "hiber", Title = "Veille prolongée", Icon = "", Level = Confidence.Review, FixedSize = hiber.Size,
                Why = "Windows réserve ce fichier pour la veille prolongée et le démarrage rapide. Si tu n'utilises ni l'un ni l'autre, tu peux la désactiver.",
                ActionLabel = "Désactiver", Action = () => Sys.RunChecked("powercfg.exe", "/hibernate", "off"),
            };
        if (At(drive + "Windows.old") is { } previous && !ignored.Contains("winold"))
            _found["winold"] = new()
            {
                Id = "winold", Title = "Ancienne version de Windows", Icon = "", Level = Confidence.Likely, FixedSize = previous.Size,
                Why = "Elle ne sert qu'à revenir en arrière après une mise à jour. Windows la supprime proprement depuis ses réglages.",
                ActionLabel = "Ouvrir les réglages", Action = () => Sys.Open("ms-settings:storagesense"),
            };
    }

    void Crash(Node n, string note) => Add("crash", "Rapports de plantage", "Ils servent aux développeurs des logiciels qui ont planté, pas à toi.", "", Confidence.Safe, n, note);

    void Walk(Node dir, string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (dir.Children == null || dir.Size < Mo || path.Equals(Sys.WinDir, StringComparison.OrdinalIgnoreCase)) return;
        // A node_modules that is not a project's own belongs to an installed tool: what is inside must stay.
        if (dir.Name is "$Recycle.Bin" or "System Volume Information" or "WindowsApps" or "Windows.old" or "node_modules") return;

        bool inApps = path.Contains(@":\Program Files", StringComparison.OrdinalIgnoreCase) || path.Contains(@":\ProgramData", StringComparison.OrdinalIgnoreCase)
            || SafeDelete.Under(path, _home + @"\AppData") || SafeDelete.Under(path, _home + @"\.vscode") || SafeDelete.Under(path, _home + @"\.cursor");
        foreach (var c in dir.Children)
        {
            if (!c.IsDir) { if (!inApps) LooseFile(dir, c, path); continue; }
            if (inApps || Rebuildable(dir, c) is not { } how) { Walk(c, Path.Combine(path, c.Name), ct); continue; }
            if (c.Size < Mo) continue;
            var active = dir.Children.Where(o => o != c && (!o.IsDir || Rebuildable(dir, o) == null)).Select(o => o.Modified).DefaultIfEmpty(c.Modified).Max();
            var note = $"{how} · projet modifié {Age(active)}";
            if (Older(active, 90))
                Add("build.idle", "Projets de code en sommeil", "Dépendances et fichiers compilés de projets intouchés depuis 3 mois. Une commande suffit pour les recréer, ton code n'est pas concerné.", "", Confidence.Safe, c, note);
            else
                Add("build.active", "Projets de code actifs", "Même chose, mais tu travailles encore sur ces projets : il faudra tout régénérer avant de les relancer.", "", Confidence.Review, c, note);
        }
    }

    /// <summary>How to recreate a generated folder, judged by the project files next to it. Null when it is not one.</summary>
    static string? Rebuildable(Node parent, Node dir)
    {
        bool Has(params string[] files) => files.Any(f => parent.Child(f) is { IsDir: false });
        bool HasExt(params string[] exts) => parent.Children!.Any(c => !c.IsDir && exts.Contains(c.Ext));
        bool InRepo() { for (var n = parent; n != null; n = n.Parent) if (n.Child(".git") != null) return true; return false; }
        return dir.Name.ToLowerInvariant() switch
        {
            // An installed tool also ships package.json + node_modules, but neither a lock file nor a repository.
            "node_modules" when Has("package.json") && (Has("package-lock.json", "yarn.lock", "pnpm-lock.yaml", "bun.lock", "bun.lockb") || InRepo()) => "npm install",
            ".next" or ".nuxt" or ".turbo" or ".parcel-cache" or ".angular" or ".svelte-kit" when Has("package.json") => "npm run build",
            "bin" or "obj" when HasExt(".csproj", ".fsproj", ".vbproj") => "dotnet build",
            ".vs" when HasExt(".sln", ".slnx") => "cache de Visual Studio",
            "target" when Has("Cargo.toml") => "cargo build",
            "target" when Has("pom.xml") => "mvn package",
            "build" or ".gradle" when Has("build.gradle", "build.gradle.kts") => "gradle build",
            "build" or ".dart_tool" when Has("pubspec.yaml") => "flutter build",
            "venv" or ".venv" when dir.Child("pyvenv.cfg") != null => "environnement Python à recréer",
            "library" when parent.Child("Assets") != null && parent.Child("ProjectSettings") != null => "cache Unity",
            "deriveddatacache" or "intermediate" when HasExt(".uproject") => "cache Unreal",
            _ => null,
        };
    }

    void LooseFile(Node dir, Node f, string dirPath)
    {
        if (f.CloudOnly) return;
        switch (f.Ext)
        {
            case ".crdownload" or ".part" or ".partial" when Older(f.Modified, 7):
                Add("partial", "Téléchargements interrompus", "Des morceaux de fichiers jamais terminés, inutilisables tels quels.", "", Confidence.Safe, f, Age(f.Modified)); return;
            case ".exe" or ".msi" or ".msix" or ".msixbundle" when Older(f.Modified, 30) && SafeDelete.Under(dirPath, _home + @"\Downloads"):
                Add("installers", "Installateurs déjà utilisés", "Téléchargés il y a plus d'un mois. Une fois le logiciel installé, ils ne servent plus.", "", Confidence.Likely, f, "Téléchargé " + Age(f.Modified)); return;
            case ".zip" or ".rar" or ".7z" or ".tar" or ".gz" when dir.Child(Path.GetFileNameWithoutExtension(f.Name)) is { IsDir: true } extracted && extracted.Size >= f.Size * 0.9:
                Add("extracted", "Archives déjà extraites", "Un dossier du même nom existe juste à côté : l'archive fait double emploi.", "", Confidence.Likely, f, "Extraite dans le même dossier"); return;
            case ".iso" or ".img" when Older(f.Used, 60):
                Add("iso", "Images disque", "Elles servent une fois, pour installer un système ou un logiciel.", "", Confidence.Likely, f, "Utilisée " + Age(f.Used)); return;
            case ".dmp" or ".mdmp" when Older(f.Modified, 7) && IsCrashDump(f.FullPath):
                Crash(f, Age(f.Modified)); return;
            case ".log" or ".etl" when f.Size > 20 * Mo:
                Add("logs", "Gros journaux", "Des fichiers de suivi qui grossissent sans limite.", "", Confidence.Likely, f, "Écrit " + Age(f.Modified)); return;
            case ".bak" or ".old" or ".tmp" when f.Size > 10 * Mo && Older(f.Used, 60):
                Add("backups", "Vieilles copies de secours", "Des fichiers .bak, .old ou .tmp. Certains sont de vraies sauvegardes, par exemple de bases de données : vérifie avant.", "", Confidence.Review, f, "Utilisé " + Age(f.Used)); return;
            case ".vhdx" or ".vmdk" or ".vdi" when Older(f.Used, 180):
                Add("vm", "Machines virtuelles oubliées", "Pas démarrées depuis six mois.", "", Confidence.Review, f, "Utilisée " + Age(f.Used)); return;
        }
        if (f.Size > 300 * Mo && Older(f.Used, 365))
            Add("forgotten", "Gros fichiers oubliés", "Plus de 300 Mo et pas ouverts depuis plus d'un an.", "", Confidence.Review, f, "Utilisé " + Age(f.Used));
    }

    /// <summary>Databases such as Oracle also export to .dmp: only the signature tells them apart.</summary>
    static bool IsCrashDump(string path)
    {
        try
        {
            using var s = File.OpenRead(path);
            Span<byte> head = stackalloc byte[4];
            return s.ReadAtLeast(head, 4, false) == 4 && (head.SequenceEqual("MDMP"u8) || head.SequenceEqual("PAGE"u8));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    static readonly string[] KnownFolders = [.. new[] { Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.MyMusic }
        .Select(Environment.GetFolderPath).Where(f => f.Length > 3)]; // may live in OneDrive

    static readonly Regex CopyName = new(@"^(.+?)(?: \(\d+\)| - (?:Copie|Copy)(?: \(\d+\))?)(\.[^.]+)?$", RegexOptions.IgnoreCase);

    /// <summary>"photo (1).jpg" next to "photo.jpg", kept only when the content is really identical.</summary>
    void Copies(CancellationToken ct)
    {
        foreach (var start in new[] { "Downloads", "Documents", "Desktop", "Pictures", "Videos", "Music" }.Select(f => _home + "\\" + f).Concat(home == null ? KnownFolders : []).Distinct(StringComparer.OrdinalIgnoreCase).Select(At).OfType<Node>())
            foreach (var f in start.AllFiles().Where(f => f.Size >= Mo && !f.CloudOnly))
                if (CopyName.Match(f.Name) is { Success: true } m && f.Parent!.Child(m.Groups[1].Value + m.Groups[2].Value) is { IsDir: false, CloudOnly: false } original
                    && original.Size == f.Size && !_claimed.Contains(original.FullPath) && Duplicates.SameContent(f.FullPath, original.FullPath, ct))
                    Add("copies", "Copies en double", "Contenu identique à celui de l'original, qui reste en place juste à côté.", "", Confidence.Safe, f, "Copie de " + original.Name);
    }
}
