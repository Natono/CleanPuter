using System.Collections;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static System.Buffers.Binary.BinaryPrimitives;

namespace CleanPuter.Core;

public enum LostState { Good, Partial, Lost }

/// <summary>A run of clusters. A negative Lcn is a hole that reads as zeros.</summary>
public readonly record struct Extent(long Lcn, long Count);

public sealed class LostFile : Item
{
    public required string Name { get; set; }
    public string Folder { get; set; } = "";
    public long Size { get; init; }
    public DateTime? Modified { get; init; }
    public DateTime? Deleted { get; set; }
    public List<Extent> Extents { get; init; } = [];
    /// <summary>Very small files live inside the file table itself.</summary>
    public byte[]? Resident { get; init; }
    public LostState State { get; set; }
    public string StateText { get; set; } = "Bon";
    public DateTime? When => Deleted ?? Modified;
    public string Ext => Path.GetExtension(Name).TrimStart('.').ToLowerInvariant();
}

/// <summary>Raw, strictly read-only access to a volume (or to an image file of one).</summary>
public sealed class RawVolume : IDisposable
{
    readonly SafeFileHandle _h;
    public bool IsNtfs { get; }
    public int Cluster { get; } = 512;
    public long Clusters { get; }
    /// <summary>Position of cluster 0: the start of the volume on NTFS, after the tables on FAT.</summary>
    public long Start { get; }
    public int RecordSize { get; }
    public long MftLcn { get; }
    readonly BitArray? _used;
    const int Align = 4096;

    public RawVolume(string path)
    {
        bool drive = path.Length <= 3;
        _h = Native.CreateFileW(drive ? $@"\\.\{path[0]}:" : path, 0x80000000, 7, 0, 3, 0, 0);
        if (_h.IsInvalid)
        {
            int code = Marshal.GetLastPInvokeError();
            throw code == 5 ? new UnauthorizedAccessException() : new System.ComponentModel.Win32Exception(code);
        }
        try
        {
            var boot = new byte[Align];
            Read(0, boot);
            IsNtfs = boot.AsSpan(3, 8).SequenceEqual("NTFS    "u8);
            if (IsNtfs)
            {
                int perCluster = boot[0x0D] > 128 ? 1 << (256 - boot[0x0D]) : boot[0x0D], record = (sbyte)boot[0x40];
                Cluster = ReadUInt16LittleEndian(boot.AsSpan(0x0B)) * perCluster;
                if (Cluster is < 256 or > 1 << 21) throw new InvalidDataException("Ce disque NTFS est illisible.");
                Clusters = ReadInt64LittleEndian(boot.AsSpan(0x28)) / perCluster;
                MftLcn = ReadInt64LittleEndian(boot.AsSpan(0x30));
                RecordSize = record > 0 ? record * Cluster : 1 << -record;
                if (RecordSize is < 512 or > 65536) throw new InvalidDataException("Ce disque NTFS est illisible.");
            }
            else if (drive)
            {
                if (!Native.GetDiskFreeSpaceW(path[0] + @":\", out uint sectors, out uint bytes, out _, out _)) throw new System.ComponentModel.Win32Exception();
                Cluster = (int)(sectors * bytes);
                var origin = new byte[8];
                if (Native.DeviceIoControl(_h, 0x90234, null, 0, origin, origin.Length, out _, 0)) Start = ReadInt64LittleEndian(origin) * bytes;
            }
            else Clusters = new FileInfo(path).Length / Cluster;
            if (drive) { _used = LoadBitmap(); Clusters = _used.Length; }
        }
        catch { _h.Dispose(); throw; }
    }

    public RawVolume(string path, BitArray used) : this(path) => _used = used;

    /// <summary>FSCTL_GET_VOLUME_BITMAP: asked to Windows, so it works on NTFS, FAT and exFAT alike.</summary>
    BitArray LoadBitmap()
    {
        const int moreData = 234;
        var head = new byte[24];
        if (!Native.DeviceIoControl(_h, 0x9006F, new byte[8], 8, head, head.Length, out _, 0) && Marshal.GetLastPInvokeError() is var code and not moreData) throw new System.ComponentModel.Win32Exception(code);
        long count = ReadInt64LittleEndian(head.AsSpan(8));
        var all = new byte[16 + (count + 7) / 8 + 8];
        if (!Native.DeviceIoControl(_h, 0x9006F, new byte[8], 8, all, all.Length, out _, 0)) throw new System.ComponentModel.Win32Exception();
        return new BitArray(all[16..]) { Length = (int)count };
    }

    public bool IsFree(long cluster) => _used == null || cluster >= 0 && cluster < _used.Length && !_used[(int)cluster];

    /// <summary>Volumes only accept aligned reads. What lies past the end comes back as zeros.</summary>
    public void Read(long offset, Span<byte> into)
    {
        into.Clear();
        long first = offset & ~(Align - 1L), last = (offset + into.Length + Align - 1) & ~(Align - 1L);
        bool direct = first == offset && last == offset + into.Length;
        var buffer = direct ? into : new byte[last - first];
        int done = 0;
        while (done < buffer.Length)
        {
            int n = RandomAccess.Read(_h, buffer[done..], first + done);
            if (n <= 0) break;
            done += n;
        }
        if (!direct) buffer.Slice((int)(offset - first), into.Length).CopyTo(into);
    }

    /// <summary>Reads inside a file described by its extents.</summary>
    public void Read(List<Extent> extents, long offset, Span<byte> into)
    {
        into.Clear();
        long at = 0;
        foreach (var e in extents)
        {
            long length = e.Count * Cluster;
            if (offset < at + length)
            {
                int n = (int)Math.Min(into.Length, at + length - offset);
                if (e.Lcn >= 0) Read(Start + e.Lcn * Cluster + offset - at, into[..n]);
                into = into[n..]; offset += n;
                if (into.Length == 0) return;
            }
            at += length;
        }
    }

    public void Dispose() => _h.Dispose();
}

/// <summary>Finds deleted files in the NTFS file table, or anywhere in the free space by the shape of their content, and copies them out.</summary>
public static class Recovery
{
    // ---------------------------------------------------------------- NTFS file table

    sealed class Record
    {
        public ushort Sequence; public bool InUse, IsDir; public long Base; public string? Name; public ulong Parent; public DateTime? Modified;
        public bool HasData, HasList, Unreadable; public long Size; public byte[]? Resident; public List<(long Vcn, List<Extent> Extents)> Pieces = []; public List<(uint Type, long Record)> List = [];
        public List<Extent> Extents => [.. Pieces.OrderBy(p => p.Vcn).SelectMany(p => p.Extents)];
    }

    sealed record Folder(string Name, ulong Parent, ushort Sequence, bool InUse);
    const ulong IndexMask = 0xFFFFFFFFFFFF;

    /// <summary>Sectors end with a check number whose real bytes are kept in the header. False for anything but a sane record.</summary>
    static bool Repair(Span<byte> r)
    {
        if (!r[..4].SequenceEqual("FILE"u8)) return false;
        int table = ReadUInt16LittleEndian(r[4..]), count = ReadUInt16LittleEndian(r[6..]);
        if (count < 2 || table + count * 2 > r.Length || (count - 1) * 512 > r.Length) return false;
        for (int i = 1; i < count; i++)
        {
            var end = r.Slice(i * 512 - 2, 2);
            if (!end.SequenceEqual(r.Slice(table, 2))) return false;
            r.Slice(table + i * 2, 2).CopyTo(end);
        }
        return true;
    }

    static DateTime? Time(long fileTime) => fileTime > 0 && fileTime < 2650467743999999999 ? DateTime.FromFileTimeUtc(fileTime) : null;

    static Record Parse(ReadOnlySpan<byte> r, RawVolume v)
    {
        ushort flags = ReadUInt16LittleEndian(r[0x16..]);
        var rec = new Record { Sequence = ReadUInt16LittleEndian(r[0x10..]), InUse = (flags & 1) != 0, IsDir = (flags & 2) != 0, Base = (long)(ReadUInt64LittleEndian(r[0x20..]) & IndexMask) };
        int bestName = -1;
        for (int p = ReadUInt16LittleEndian(r[0x14..]); p + 24 <= r.Length;)
        {
            uint type = ReadUInt32LittleEndian(r[p..]); long length = ReadUInt32LittleEndian(r[(p + 4)..]);
            if (type == 0xFFFFFFFF || length < 24 || p + length > r.Length) break;
            var a = r.Slice(p, (int)length);
            p += (int)length;
            bool resident = a[8] == 0, named = a[9] != 0;
            ReadOnlySpan<byte> value = default;
            if (resident)
            {
                long size = ReadUInt32LittleEndian(a[0x10..]); int at = ReadUInt16LittleEndian(a[0x14..]);
                if (at + size > a.Length) continue;
                value = a.Slice(at, (int)size);
            }
            else if (a.Length < 0x40) continue;

            if (type == 0x10 && value.Length >= 16) rec.Modified = Time(ReadInt64LittleEndian(value[8..]));
            else if (type == 0x30 && value.Length >= 0x42 && value.Length >= 0x42 + value[0x40] * 2)
            {
                int rank = value[0x41] switch { 1 or 3 => 2, 0 => 1, _ => 0 }; // prefers the long name to the 8.3 one
                if (rank <= bestName) continue;
                bestName = rank;
                rec.Parent = ReadUInt64LittleEndian(value);
                rec.Name = Encoding.Unicode.GetString(value.Slice(0x42, value[0x40] * 2));
            }
            else if (type == 0x20)
            {
                rec.HasList = true;
                if (!resident)
                {
                    var bytes = new byte[Math.Clamp(ReadInt64LittleEndian(a[0x30..]), 0, 1 << 20)];
                    v.Read(Runs(a, v), 0, bytes);
                    value = bytes;
                }
                for (int e = 0; e + 0x18 <= value.Length;)
                {
                    int size = ReadUInt16LittleEndian(value[(e + 4)..]);
                    if (size < 0x18) break;
                    if (value[e + 6] == 0) rec.List.Add((ReadUInt32LittleEndian(value[e..]), (long)(ReadUInt64LittleEndian(value[(e + 0x10)..]) & IndexMask)));
                    e += size;
                }
            }
            else if (type == 0x80 && !named)
            {
                rec.HasData = true;
                rec.Unreadable |= (ReadUInt16LittleEndian(a[0x0C..]) & 0x40FF) != 0; // compressed or encrypted
                if (resident) { rec.Resident = value.ToArray(); rec.Size = value.Length; continue; }
                long vcn = ReadInt64LittleEndian(a[0x10..]);
                if (vcn == 0) rec.Size = ReadInt64LittleEndian(a[0x30..]);
                rec.Pieces.Add((vcn, Runs(a, v)));
            }
        }
        return rec;
    }

    static List<Extent> Runs(ReadOnlySpan<byte> a, RawVolume v)
    {
        var runs = new List<Extent>(); long lcn = 0;
        for (int p = ReadUInt16LittleEndian(a[0x20..]); p < a.Length && a[p] != 0;)
        {
            int lengthBytes = a[p] & 15, offsetBytes = a[p] >> 4;
            if (lengthBytes is 0 or > 8 || offsetBytes > 8 || p + 1 + lengthBytes + offsetBytes > a.Length) break;
            long Number(ReadOnlySpan<byte> b) { long n = b.Length > 0 && (b[^1] & 0x80) != 0 ? -1 : 0; for (int i = b.Length - 1; i >= 0; i--) n = n << 8 | b[i]; return n; }
            long count = Number(a.Slice(p + 1, lengthBytes));
            lcn += Number(a.Slice(p + 1 + lengthBytes, offsetBytes));
            if (count <= 0 || count > v.Clusters || offsetBytes > 0 && (lcn < 0 || lcn + count > v.Clusters)) break;
            runs.Add(new(offsetBytes == 0 ? -1 : lcn, count));
            p += 1 + lengthBytes + offsetBytes;
        }
        return runs;
    }

    static Record? ReadRecord(RawVolume v, List<Extent> mft, long index)
    {
        var r = new byte[v.RecordSize];
        v.Read(mft, index * v.RecordSize, r);
        return Repair(r) ? Parse(r, v) : null;
    }

    /// <summary>A very fragmented file keeps the rest of its map in other records.</summary>
    static void Complete(RawVolume v, List<Extent> mft, Record rec, long index)
    {
        foreach (var other in rec.List.Where(l => l.Type == 0x80 && l.Record != index).Select(l => l.Record).Distinct())
            if (ReadRecord(v, mft, other) is { HasData: true } part && part.Base == index && part.InUse == rec.InUse)
            {
                rec.HasData = true; rec.Unreadable |= part.Unreadable;
                rec.Pieces.AddRange(part.Pieces);
                if (part.Size > 0) rec.Size = part.Size;
            }
    }

    /// <summary>Files deleted from an NTFS volume whose entry has not been reused yet.</summary>
    public static List<LostFile> FromTable(RawVolume v, string root, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var mft = new List<Extent> { new(v.MftLcn, Math.Max(1, (v.RecordSize + v.Cluster - 1) / v.Cluster)) };
        var self = ReadRecord(v, mft, 0) ?? throw new InvalidDataException("La table des fichiers de ce disque est illisible.");
        if (self.Pieces.Count > 0) mft = self.Extents;
        Complete(v, mft, self, 0);
        mft = self.Extents;

        var folders = new Dictionary<long, Folder>();
        var found = new List<(LostFile File, ulong Parent)>();
        var bin = new Dictionary<(long, string), (string Path, DateTime? When)>(); // what the recycle bin knew about each $R file
        long total = self.Size / v.RecordSize; int batch = Math.Max(1, (4 << 20) / v.RecordSize);
        var buffer = new byte[batch * v.RecordSize];
        for (long i = 0; i < total; i += batch)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"Lecture de la table des fichiers : {100 * i / total} %, {found.Count:N0} fichiers supprimés");
            v.Read(mft, i * v.RecordSize, buffer);
            for (int k = 0; k < batch && i + k < total; k++)
            {
                var r = buffer.AsSpan(k * v.RecordSize, v.RecordSize);
                int flags = r[0x16] & 3;
                if (flags == 1 || !Repair(r)) continue; // a file that still exists
                long index = i + k;
                var rec = Parse(r, v);
                if (rec.Base != 0 || rec.Name == null) continue;
                if (rec.IsDir) { folders[index] = new(rec.Name, rec.Parent, rec.Sequence, rec.InUse); continue; }
                if (rec.HasList) Complete(v, mft, rec, index);
                if (!rec.HasData || rec.Unreadable || rec.Size <= 0) continue;
                var extents = rec.Extents;
                if (rec.Name.StartsWith("$I") && rec.Size < 4096)
                {
                    var info = rec.Resident ?? new byte[rec.Size];
                    if (rec.Resident == null) v.Read(extents, 0, info);
                    if (BinEntry(info) is { } entry) { bin[((long)(rec.Parent & IndexMask), rec.Name[2..])] = entry; continue; }
                }
                found.Add((new() { Name = rec.Name, Size = rec.Size, Modified = rec.Modified, Resident = rec.Resident, Extents = extents }, rec.Parent));
            }
        }

        string PathOf(ulong reference, int depth)
        {
            long index = (long)(reference & IndexMask); ushort sequence = (ushort)(reference >> 48);
            if (index == 5) return root;
            // Deleting a folder adds one to its number: any other gap means the entry now belongs to another folder.
            if (depth > 100 || !folders.TryGetValue(index, out var f) || f.Sequence != sequence && (f.InUse || f.Sequence != (ushort)(sequence + 1))) return "(dossier disparu)";
            return f.Name.StartsWith("$R") && bin.TryGetValue(((long)(f.Parent & IndexMask), f.Name[2..]), out var original) ? original.Path : Path.Combine(PathOf(f.Parent, depth + 1), f.Name);
        }

        foreach (var (file, parent) in found)
        {
            if (file.Name.StartsWith("$R") && bin.TryGetValue(((long)(parent & IndexMask), file.Name[2..]), out var original))
            {
                file.Name = Path.GetFileName(original.Path); file.Folder = Path.GetDirectoryName(original.Path) ?? root; file.Deleted = original.When;
            }
            else file.Folder = PathOf(parent, 0);
        }
        var files = found.Select(f => f.File).ToList();
        Judge(v, files, progress, ct);
        return files;
    }

    /// <summary>The $I companion of a recycled file: version, size, deletion time, then the original path.</summary>
    static (string, DateTime?)? BinEntry(byte[] b)
    {
        if (b.Length < 28 || ReadInt64LittleEndian(b) is not (1 or 2)) return null;
        int start = ReadInt64LittleEndian(b) == 1 ? 24 : 28;
        var path = Encoding.Unicode.GetString(b, start, (b.Length - start) & ~1).Split('\0')[0];
        return path.Length > 3 && path[1] == ':' ? (path, Time(ReadInt64LittleEndian(b.AsSpan(16)))) : null;
    }

    // ---------------------------------------------------------------- can it still be read?

    static readonly Dictionary<string, byte[][]> Signatures = new()
    {
        ["jpg"] = [[0xFF, 0xD8, 0xFF]], ["jpeg"] = [[0xFF, 0xD8, 0xFF]], ["png"] = [[0x89, 0x50, 0x4E, 0x47]], ["gif"] = ["GIF8"u8.ToArray()], ["bmp"] = ["BM"u8.ToArray()], ["webp"] = ["RIFF"u8.ToArray()],
        ["wav"] = ["RIFF"u8.ToArray(), "RF64"u8.ToArray()], ["avi"] = ["RIFF"u8.ToArray()], ["zip"] = ["PK"u8.ToArray()], ["docx"] = ["PK"u8.ToArray(), [0xD0, 0xCF]], ["xlsx"] = ["PK"u8.ToArray(), [0xD0, 0xCF]],
        ["pptx"] = ["PK"u8.ToArray(), [0xD0, 0xCF]], ["odt"] = ["PK"u8.ToArray()], ["ods"] = ["PK"u8.ToArray()], ["7z"] = ["7z"u8.ToArray()], ["rar"] = ["Rar!"u8.ToArray()], ["exe"] = ["MZ"u8.ToArray()], ["dll"] = ["MZ"u8.ToArray()],
        ["mkv"] = [[0x1A, 0x45, 0xDF, 0xA3]], ["webm"] = [[0x1A, 0x45, 0xDF, 0xA3]], ["msi"] = [[0xD0, 0xCF]],
    };

    /// <summary>Two tests: are the clusters still free, and does the start of the file still look like the file.</summary>
    static void Judge(RawVolume v, List<LostFile> files, IProgress<string>? progress, CancellationToken ct)
    {
        var head = new byte[v.Cluster]; int done = 0;
        foreach (var f in files.OrderBy(f => f.Extents.Count > 0 ? f.Extents[0].Lcn : 0))
        {
            ct.ThrowIfCancellationRequested();
            if (done++ % 500 == 0) progress?.Report($"Vérification du contenu : {100L * done / files.Count} %");
            if (f.Resident != null) continue;
            long needed = (f.Size + v.Cluster - 1) / v.Cluster, free = 0, mapped = 0;
            foreach (var e in f.Extents)
            {
                mapped += e.Count;
                if (e.Lcn < 0) { free += e.Count; continue; }
                for (long c = e.Lcn; c < e.Lcn + e.Count; c++) if (v.IsFree(c)) free++;
            }
            if (mapped < needed || free < mapped) (f.State, f.StateText) = free == 0 ? (LostState.Lost, "Écrasé") : (LostState.Partial, $"Partiel ({100 * Math.Min(free, needed) / needed} %)");
            if (f.State == LostState.Lost || f.Extents[0].Lcn < 0) continue;
            v.Read(f.Extents, 0, head);
            var start = head.AsSpan(0, (int)Math.Min(head.Length, f.Size));
            if (!start.ContainsAnyExcept((byte)0)) (f.State, f.StateText) = (LostState.Lost, "Vidé par le disque");
            else if (Signatures.TryGetValue(f.Ext, out var expected) && !Any(expected, start) || f.Ext == "pdf" && start.IndexOf("%PDF"u8) < 0) (f.State, f.StateText) = (LostState.Lost, "Remplacé");
        }
        static bool Any(byte[][] signatures, ReadOnlySpan<byte> start) { foreach (var s in signatures) if (start.StartsWith(s)) return true; return false; }
    }

    // ---------------------------------------------------------------- search by content

    /// <summary>Buffered view of the free space that starts at one cluster.</summary>
    sealed class Window(RawVolume v, long start, long limit)
    {
        readonly byte[] _buffer = new byte[1 << 16]; long _at = -1;
        public long Limit => limit;
        public int At(long p)
        {
            if (p < 0 || p >= limit) return -1;
            long block = p & ~0xFFFFL;
            if (block != _at) { v.Read(start + block, _buffer); _at = block; }
            return _buffer[p - block];
        }
        public long Number(long p, int bytes, bool big) { long n = 0; for (int i = 0; i < bytes; i++) { int b = At(big ? p + i : p + bytes - 1 - i); if (b < 0) return -1; n = n << 8 | (uint)b; } return n; }
        public string Text(long p, int length) => string.Concat(Enumerable.Range(0, length).Select(i => (char)Math.Max(0, At(p + i))));
        public long Find(string text, long from, long to)
        {
            var pattern = Encoding.ASCII.GetBytes(text); var block = new byte[1 << 16];
            to = Math.Min(to, limit);
            for (long p = from; p < to; p += block.Length - pattern.Length + 1)
            {
                var part = block.AsSpan(0, (int)Math.Min(block.Length, to - p));
                v.Read(start + p, part);
                if (part.IndexOf(pattern) is >= 0 and var i) return p + i;
            }
            return -1;
        }
    }

    /// <summary>
    /// Reads all the free space and keeps what has both the start and the structure of a known format. Works on any file system, including formatted cards.
    /// shortcut: a fragmented file comes out cut or not at all, rebuild fragments only if this proves too weak.
    /// </summary>
    public static void FromContent(RawVolume v, List<LostFile> found, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var known = found.Where(f => f.State != LostState.Lost && f.Extents.Count > 0).Select(f => f.Extents[0].Lcn).ToHashSet();
        int batch = Math.Max(1, (4 << 20) / v.Cluster), count = 0;
        var buffer = new byte[batch * v.Cluster];
        for (long c = 0; c < v.Clusters;)
        {
            while (c < v.Clusters && !v.IsFree(c)) c++;
            long end = c;
            while (end < v.Clusters && v.IsFree(end)) end++;
            for (; c < end; c += batch)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report($"Recherche par contenu : {100 * c / v.Clusters} %, {count:N0} fichiers trouvés");
                int n = (int)Math.Min(batch, end - c);
                v.Read(v.Start + c * v.Cluster, buffer.AsSpan(0, n * v.Cluster));
                for (int i = 0; i < n; i++)
                {
                    var head = buffer.AsSpan(i * v.Cluster, 16);
                    if (!Candidate(head) || known.Contains(c + i)) continue;
                    if (Measure(new Window(v, v.Start + (c + i) * v.Cluster, (end - c - i) * v.Cluster)) is not var (ext, size) || size <= 0) continue;
                    found.Add(new() { Name = $"{++count:00000}.{ext}", Folder = "Retrouvé par son contenu", Size = size, Extents = [new(c + i, (size + v.Cluster - 1) / v.Cluster)] });
                }
            }
            c = end;
        }
    }

    static bool Candidate(ReadOnlySpan<byte> h) => h[0] switch
    {
        0xFF => h[1] == 0xD8 && h[2] == 0xFF, 0x89 => h[1..4].SequenceEqual("PNG"u8), (byte)'%' => h.StartsWith("%PDF"u8), (byte)'P' => h.StartsWith("PK\x03\x04"u8),
        (byte)'R' => h.StartsWith("RIFF"u8), (byte)'7' => h.StartsWith("7z\xBC\xAF\x27\x1C"u8) || h[1] == 'z' && h[2] == 0xBC && h[3] == 0xAF, 0 => h.Slice(4, 4).SequenceEqual("ftyp"u8), _ => false,
    };

    /// <summary>Follows the structure of the format to its end. Null when it does not hold together.</summary>
    static (string Ext, long Size)? Measure(Window w)
    {
        const long max = 256L << 20;
        switch (w.At(0))
        {
            case 0x89:
                for (long p = 8; ;)
                {
                    long length = w.Number(p, 4, true);
                    if (length is < 0 or > max) return null;
                    var type = w.Text(p + 4, 4);
                    if (!type.All(char.IsAsciiLetter)) return null;
                    p += length + 12;
                    if (type == "IEND") return p <= w.Limit ? ("png", p) : null;
                }
            case 0xFF:
                for (long p = 2; ;)
                {
                    if (w.At(p) != 0xFF) return null;
                    int marker = w.At(p + 1);
                    if (marker == 0xD9) return ("jpg", p + 2);
                    if (marker < 0xC0 || marker == 0xFF) return null;
                    long length = w.Number(p + 2, 2, true);
                    if (length < 2) return null;
                    p += 2 + length;
                    if (marker != 0xDA) continue;
                    // Image data: runs until a marker that is neither an escaped 0xFF nor a restart.
                    while (p < Math.Min(w.Limit, max) && !(w.At(p) == 0xFF && w.At(p + 1) is not (0 or >= 0xD0 and <= 0xD7 or 0xFF))) p++;
                }
            case '%':
            {
                long last = w.Find("%%EOF", 0, max);
                // Each later edit of a PDF adds its own ending.
                for (long next = last; next >= 0; next = w.Find("%%EOF", next + 5, next + (1 << 20))) last = next;
                if (last < 0) return null;
                last += 5;
                while (w.At(last) is '\r' or '\n') last++;
                return ("pdf", last);
            }
            case 'P':
                for (long p = w.Find("PK\x05\x06", 4, max); p >= 0; p = w.Find("PK\x05\x06", p + 4, max))
                {
                    long size = w.Number(p + 12, 4, false), at = w.Number(p + 16, 4, false);
                    if (at + size != p) continue;
                    string ext = w.Find("word/", at, p) >= 0 ? "docx" : w.Find("xl/", at, p) >= 0 ? "xlsx" : w.Find("ppt/", at, p) >= 0 ? "pptx" : "zip";
                    return (ext, p + 22 + Math.Max(0, w.Number(p + 20, 2, false)));
                }
                return null;
            case 'R':
            {
                var kind = w.Text(8, 4) switch { "WAVE" => "wav", "AVI " => "avi", "WEBP" => "webp", _ => null };
                long size = w.Number(4, 4, false) + 8;
                return kind != null && size > 12 && size <= w.Limit ? (kind, size) : null;
            }
            case '7':
            {
                long next = w.Number(12, 8, false), size = w.Number(20, 8, false), end = 32 + next + size;
                return next > 0 && size > 0 && end > 32 && end <= w.Limit ? ("7z", end) : null;
            }
            default:
            {
                var brand = w.Text(8, 4); bool index = false, data = false; long p = 0;
                while (p < w.Limit)
                {
                    long size = w.Number(p, 4, true); var type = w.Text(p + 4, 4);
                    if (size == 1) size = w.Number(p + 8, 8, true);
                    if (size < 8 || type is not ("ftyp" or "moov" or "mdat" or "free" or "skip" or "wide" or "moof" or "mfra" or "uuid" or "meta" or "sidx" or "styp" or "udta" or "pnot") || size > w.Limit - p) break;
                    index |= type is "moov" or "meta"; data |= type == "mdat";
                    p += size;
                }
                return index && data ? (brand switch { "qt  " => "mov", "M4A " => "m4a", "heic" or "heix" or "mif1" => "heic", _ => "mp4" }, p) : null;
            }
        }
    }

    // ---------------------------------------------------------------- copy

    public static void Extract(RawVolume v, LostFile f, Stream into, CancellationToken ct = default)
    {
        if (f.Resident != null) { into.Write(f.Resident); return; }
        var buffer = new byte[1 << 20];
        for (long p = 0; p < f.Size; p += buffer.Length)
        {
            ct.ThrowIfCancellationRequested();
            var part = buffer.AsSpan(0, (int)Math.Min(buffer.Length, f.Size - p));
            v.Read(f.Extents, p, part);
            into.Write(part);
        }
    }

    /// <summary>Copies the files into a folder, never over an existing one. Returns one message per failure.</summary>
    public static List<string> Save(RawVolume v, IReadOnlyCollection<LostFile> files, string folder, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var errors = new List<string>(); int done = 0;
        foreach (var f in files)
        {
            progress?.Report($"Copie {++done} sur {files.Count} : {f.Name}");
            // The name comes from a raw disk: it must not be able to point anywhere else.
            var name = string.Concat(f.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).TrimEnd('.', ' ');
            if (name.Length == 0) name = "sans nom";
            var target = Path.Combine(folder, name);
            for (int i = 2; Path.Exists(target); i++) target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}");
            try
            {
                using (var s = new FileStream(target, FileMode.CreateNew)) Extract(v, f, s, ct);
                if (f.Modified is { } m) File.SetLastWriteTimeUtc(target, m);
            }
            catch (OperationCanceledException) { File.Delete(target); throw; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { errors.Add($"{f.Name} : {Sys.Explain(e)}"); }
        }
        return errors;
    }
}

public static partial class Native
{
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("kernel32", SetLastError = true)]
    public static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[]? input, int inputSize, byte[] output, int outputSize, out int returned, nint overlapped);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool GetDiskFreeSpaceW(string root, out uint sectorsPerCluster, out uint bytesPerSector, out uint free, out uint total);
}
