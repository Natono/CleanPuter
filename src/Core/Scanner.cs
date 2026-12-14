using System.IO.Enumeration;

namespace CleanPuter.Core;

/// <summary>A file or folder of the scanned tree. Folders carry the totals of everything below them.</summary>
public sealed class Node
{
    public required string Name { get; init; }
    public Node? Parent { get; set; }
    /// <summary>Null for a file. Sorted by size, biggest first.</summary>
    public Node[]? Children { get; set; }
    /// <summary>Bytes really used on disk.</summary>
    public long Size { get; set; }
    public int Files { get; set; }
    public DateTime Modified { get; set; }
    /// <summary>Latest of created, modified and accessed.</summary>
    public DateTime Used { get; init; }
    public bool CloudOnly { get; init; }

    public bool IsDir => Children != null;
    public string FullPath => Parent == null ? Name : Path.Combine(Parent.FullPath, Name);
    public string Ext => IsDir ? "" : Path.GetExtension(Name).ToLowerInvariant();
    public Node? Child(string name) => Children?.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public IEnumerable<Node> AllFiles()
    {
        var stack = new Stack<Node>([this]);
        while (stack.TryPop(out var n))
            if (n.Children == null) yield return n;
            else foreach (var c in n.Children) stack.Push(c);
    }

    /// <summary>True for the node itself or anything still below it (a deleted node is no longer under its parent).</summary>
    public bool IsUnder(Node other)
    {
        for (var n = this; n != null; n = n.Parent)
        {
            if (n == other) return true;
            if (n.Parent?.Children?.Contains(n) == false) return false;
        }
        return false;
    }

    public void Detach()
    {
        if (Parent?.Children == null || !Parent.Children.Contains(this)) return;
        Parent.Children = Parent.Children.Where(c => c != this).ToArray();
        Parent.Add(-Size, -Files);
    }

    /// <summary>Replaces the content after a rescan, keeping the totals of the parents right.</summary>
    public void ReplaceWith(Node fresh)
    {
        long size = fresh.Size - Size; int files = fresh.Files - Files;
        Children = fresh.Children;
        foreach (var c in Children ?? []) c.Parent = this;
        Modified = fresh.Modified;
        Add(size, files);
    }

    void Add(long size, int files)
    {
        for (var n = this; n != null; n = n.Parent)
        {
            n.Size += size; n.Files += files;
            if (n.Parent?.Children is { } siblings) n.Parent.Children = [.. siblings.OrderByDescending(c => c.Size)];
        }
    }
}

public sealed class Scanner
{
    static readonly EnumerationOptions Options = new() { AttributesToSkip = 0, IgnoreInaccessible = false };
    long _files, _bytes; int _denied;
    public long Files => Interlocked.Read(ref _files);
    public long Bytes => Interlocked.Read(ref _bytes);
    public int Denied => _denied;
    public string Current { get; private set; } = "";

    public Node Scan(string path, CancellationToken ct = default)
    {
        var root = new Node { Name = Path.GetFullPath(path), Children = [] };
        Fill(root, root.Name, ct);
        return root;
    }

    void Fill(Node dir, string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Current = path;
        var children = new List<Node>();
        try
        {
            children.AddRange(new FileSystemEnumerable<Node>(path, Create, Options)
            {
                // Junctions and symlinks would be counted twice. OneDrive folders are reparse points too but have no link target.
                ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory
                    || (e.Attributes & FileAttributes.ReparsePoint) == 0 || !IsLink(e.ToFullPath()),
            });
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            Interlocked.Increment(ref _denied);
        }

        var folders = children.Where(c => c.IsDir).ToList();
        if (folders.Count > 0)
            Parallel.ForEach(folders, new ParallelOptions { CancellationToken = ct }, f => Fill(f, Path.Combine(path, f.Name), ct));

        long size = 0; int files = 0; var modified = DateTime.MinValue;
        foreach (var c in children)
        {
            c.Parent = dir; size += c.Size; files += c.Files;
            if (c.Modified > modified) modified = c.Modified;
        }
        children.Sort((a, b) => b.Size.CompareTo(a.Size));
        dir.Children = [.. children];
        dir.Size = size; dir.Files = files; dir.Modified = modified;
        Interlocked.Add(ref _files, children.Count - folders.Count);
        Interlocked.Add(ref _bytes, children.Where(c => !c.IsDir).Sum(c => c.Size));
    }

    static bool IsLink(string path)
    {
        try { return new DirectoryInfo(path).LinkTarget != null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    static Node Create(ref FileSystemEntry e)
    {
        if (e.IsDirectory) return new Node { Name = e.FileName.ToString(), Children = [] };
        const FileAttributes recall = (FileAttributes)0x400000;
        bool cloud = (e.Attributes & (recall | FileAttributes.Offline)) != 0;
        DateTime m = e.LastWriteTimeUtc.UtcDateTime, a = e.LastAccessTimeUtc.UtcDateTime, c = e.CreationTimeUtc.UtcDateTime;
        return new Node
        {
            Name = e.FileName.ToString(), Files = 1, CloudOnly = cloud, Modified = m,
            Used = m > a ? (m > c ? m : c) : (a > c ? a : c),
            Size = cloud ? 0 : SizeOnDisk(ref e),
        };
    }

    // shortcut: assumes 4 KB clusters and counts hard links once per name (WinSxS looks bigger than it is), read the MFT if exact totals matter.
    static long SizeOnDisk(ref FileSystemEntry e)
    {
        if ((e.Attributes & (FileAttributes.Compressed | FileAttributes.SparseFile)) != 0)
        {
            uint low = Native.GetCompressedFileSizeW(@"\\?\" + e.ToFullPath(), out uint high);
            if (low != uint.MaxValue || System.Runtime.InteropServices.Marshal.GetLastPInvokeError() == 0) return ((long)high << 32) | low;
        }
        return (e.Length + 4095) & ~4095L;
    }
}
