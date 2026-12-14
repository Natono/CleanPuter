using System.Security.Cryptography;

namespace CleanPuter.Core;

public sealed class DuplicateFile(string path, long size, DateTime modified, int group) : Item
{
    public string FullPath => path;
    public string Name => Path.GetFileName(path);
    public string Folder => Path.GetDirectoryName(path) ?? "";
    public long Size => size;
    public DateTime Modified => modified;
    public int Group => group;
    public string GroupTitle { get; set; } = "";
}

public static class Duplicates
{
    /// <summary>Groups of files with byte-identical content (size, then first 64 KB, then full SHA-256).</summary>
    public static List<DuplicateFile> Find(IEnumerable<string> roots, long minSize, IProgress<string> progress, CancellationToken ct)
    {
        var bySize = new Dictionary<long, List<Node>>();
        foreach (var root in roots.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            progress.Report("Lecture de " + root);
            foreach (var f in new Scanner().Scan(root, ct).AllFiles().Where(f => !f.CloudOnly && f.Size >= minSize))
                (bySize.TryGetValue(f.Size, out var l) ? l : bySize[f.Size] = []).Add(f);
        }
        var result = new List<DuplicateFile>(); int group = 0, done = 0;
        var candidates = bySize.Values.Where(l => l.Count > 1).ToList();
        foreach (var sameSize in candidates)
        {
            ct.ThrowIfCancellationRequested();
            progress.Report($"Comparaison {++done} / {candidates.Count} : {sameSize[0].Name}");
            // Overlapping roots give the same path twice, and hard links are one single file under two names.
            var files = sameSize.Select(n => (Node: n, n.FullPath)).Where(f => SafeDelete.WhyBlocked(f.FullPath) == null)
                .DistinctBy(f => f.FullPath, StringComparer.OrdinalIgnoreCase)
                .Select(f => (f.Node, f.FullPath, Id: Identity(f.FullPath))).Where(f => f.Id != null).DistinctBy(f => f.Id).ToList();
            var same = files.GroupBy(f => Hash(f.FullPath, 1 << 16, ct)).Where(g => g.Key != null && g.Count() > 1)
                .SelectMany(g => g.GroupBy(f => Hash(f.FullPath, long.MaxValue, ct))).Where(g => g.Key != null && g.Count() > 1);
            foreach (var g in same)
            {
                group++;
                foreach (var f in g.OrderBy(f => f.Node.Modified))
                    result.Add(new(f.FullPath, f.Node.Size, f.Node.Modified.ToLocalTime(), group)
                    { GroupTitle = $"{g.Count()} copies identiques de {Fmt.Size(f.Node.Size)} ({Fmt.Size(f.Node.Size * (g.Count() - 1))} à récupérer)" });
            }
        }
        return [.. result.GroupBy(r => r.Group).OrderByDescending(g => g.First().Size * (g.Count() - 1)).SelectMany(g => g)];
    }

    /// <summary>The checked files, minus one per group when every copy of that group was checked.</summary>
    public static List<DuplicateFile> Deletable(IEnumerable<DuplicateFile> all) =>
        [.. all.GroupBy(f => f.Group).SelectMany(g =>
            g.Any(f => !f.Checked && File.Exists(f.FullPath)) ? g.Where(f => f.Checked) : g.Where(f => f.Checked).Skip(1))];

    public static bool SameContent(string a, string b, CancellationToken ct = default) =>
        Hash(a, long.MaxValue, ct) is { } h && h == Hash(b, long.MaxValue, ct);

    static string? Identity(string path)
    {
        try
        {
            using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Native.GetFileInformationByHandle(h, out var i) ? $"{i.Volume}:{i.IndexHigh}:{i.IndexLow}" : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    static string? Hash(string path, long limit, CancellationToken ct)
    {
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[(int)Math.Min(limit, 1 << 20)];
            for (int n; limit > 0 && (n = s.Read(buffer, 0, (int)Math.Min(limit, buffer.Length))) > 0; limit -= n)
            {
                ct.ThrowIfCancellationRequested();
                sha.AppendData(buffer, 0, n);
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
