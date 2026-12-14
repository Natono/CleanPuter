using System.Collections;
using System.IO.Compression;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CleanPuter.Core;

/// <summary>Deleted-file recovery, checked on a tiny NTFS volume written by hand: a real one would need administrator rights.</summary>
static class RecoveryTests
{
    const int Cluster = 4096, Rec = 1024;

    public static void Run(Action<string, bool> check, string tmp)
    {
        var jpg = Image(new JpegBitmapEncoder()); var png = Image(new PngBitmapEncoder());

        // ---- NTFS: the file table is split in two (clusters 4-7, then 20-27), so are the files
        var disk = new byte[200 * Cluster]; var used = new BitArray(200);
        "NTFS    "u8.CopyTo(disk.AsSpan(3));
        BitConverter.TryWriteBytes(disk.AsSpan(0x0B), (ushort)512); disk[0x0D] = 8;
        BitConverter.TryWriteBytes(disk.AsSpan(0x28), 200L * 8); BitConverter.TryWriteBytes(disk.AsSpan(0x30), 4L); disk[0x40] = unchecked((byte)-10);
        void Put(long cluster, byte[] data, int from = 0, int count = int.MaxValue) => data.AsSpan(from, Math.Min(count, data.Length - from)).CopyTo(disk.AsSpan((int)cluster * Cluster));
        void Record(int index, ushort seq, int flags, long baseRecord, params byte[][] attributes)
        {
            var r = new byte[Rec];
            "FILE"u8.CopyTo(r);
            BitConverter.TryWriteBytes(r.AsSpan(4), (ushort)0x30); BitConverter.TryWriteBytes(r.AsSpan(6), (ushort)3);
            BitConverter.TryWriteBytes(r.AsSpan(0x10), seq); BitConverter.TryWriteBytes(r.AsSpan(0x14), (ushort)0x38); BitConverter.TryWriteBytes(r.AsSpan(0x16), (ushort)flags); BitConverter.TryWriteBytes(r.AsSpan(0x20), baseRecord);
            int p = 0x38;
            foreach (var a in attributes) { a.CopyTo(r, p); p += a.Length; }
            BitConverter.TryWriteBytes(r.AsSpan(p), 0xFFFFFFFF);
            for (int s = 1; s <= 2; s++) { r.AsSpan(s * 512 - 2, 2).CopyTo(r.AsSpan(0x30 + s * 2)); r[s * 512 - 2] = 0x77; r[s * 512 - 1] = 0x01; }
            r[0x30] = 0x77; r[0x31] = 0x01;
            int cluster = index < 16 ? 4 + index / 4 : 20 + (index - 16) / 4;
            r.CopyTo(disk, cluster * Cluster + index % 4 * Rec);
        }
        static byte[] Resident(int type, byte[] value)
        {
            var a = new byte[(0x18 + value.Length + 7) & ~7];
            BitConverter.TryWriteBytes(a, type); BitConverter.TryWriteBytes(a.AsSpan(4), a.Length); BitConverter.TryWriteBytes(a.AsSpan(0x10), value.Length); a[0x14] = 0x18;
            value.CopyTo(a, 0x18);
            return a;
        }
        static byte[] Name(string name, long parent, ushort parentSeq)
        {
            var v = new byte[0x42 + name.Length * 2];
            BitConverter.TryWriteBytes(v, parent | (long)parentSeq << 48); v[0x40] = (byte)name.Length; v[0x41] = 1;
            Encoding.Unicode.GetBytes(name).CopyTo(v, 0x42);
            return Resident(0x30, v);
        }
        static byte[] Data(long size, long vcn, params (int Count, int Delta)[] runs)
        {
            var a = new byte[0x40 + ((runs.Length * 4 + 1 + 7) & ~7)];
            BitConverter.TryWriteBytes(a, 0x80); BitConverter.TryWriteBytes(a.AsSpan(4), a.Length); a[8] = 1; BitConverter.TryWriteBytes(a.AsSpan(0x10), vcn); a[0x20] = 0x40; BitConverter.TryWriteBytes(a.AsSpan(0x30), size);
            int p = 0x40;
            foreach (var (count, delta) in runs) { a[p++] = 0x21; a[p++] = (byte)count; BitConverter.TryWriteBytes(a.AsSpan(p), (short)delta); p += 2; }
            return a;
        }
        static byte[] ListEntry(int type, long vcn, long record)
        {
            var e = new byte[0x20];
            BitConverter.TryWriteBytes(e, type); e[4] = 0x20; BitConverter.TryWriteBytes(e.AsSpan(8), vcn); BitConverter.TryWriteBytes(e.AsSpan(0x10), record);
            return e;
        }
        static byte[] BinInfo(string path)
        {
            var b = new byte[28 + path.Length * 2 + 2];
            b[0] = 2; BitConverter.TryWriteBytes(b.AsSpan(16), new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc).ToFileTimeUtc()); BitConverter.TryWriteBytes(b.AsSpan(24), path.Length + 1);
            Encoding.Unicode.GetBytes(path).CopyTo(b, 28);
            return b;
        }

        var random = new byte[5 * Cluster + 100]; new Random(7).NextBytes(random);
        Record(0, 1, 1, 0, Name("$MFT", 5, 5), Data(48 * Rec, 0, (4, 4), (8, 16)));
        Record(5, 5, 3, 0, Name(".", 5, 5));
        Record(17, 3, 3, 0, Name("Photos", 5, 5));
        Record(18, 8, 2, 0, Name("Vieux", 17, 3));                                       // deleted folder: its number went from 7 to 8
        Record(19, 9, 3, 0, Name("Autre", 5, 5));                                        // an entry since reused by another folder
        int first = Cluster; Put(60, jpg, 0, first); Put(50, jpg, first);
        int rest = (jpg.Length - first + Cluster - 1) / Cluster;
        Record(20, 2, 0, 0, Name("vacances.jpg", 17, 3), Data(jpg.Length, 0, (1, 60), (rest, -10)));
        Record(21, 2, 0, 0, Name("note.txt", 18, 7), Resident(0x80, "bonjour"u8.ToArray()));
        Put(80, random); for (int c = 82; c < 84; c++) used[c] = true;
        Record(22, 2, 0, 0, Name("moitié.bin", 19, 2), Data(random.Length, 0, (6, 80)));
        Record(23, 2, 0, 0, Name("vide.png", 17, 3), Data(9000, 0, (3, 90)));
        Record(24, 2, 0, 0, Name("autre.pdf", 17, 3), Data(9000, 0, (3, 80)));
        Record(25, 2, 0, 0, Name("$IABC.txt", 19, 9), Resident(0x80, BinInfo(@"C:\Users\moi\budget.txt")));
        Record(26, 2, 0, 0, Name("$RABC.txt", 19, 9), Resident(0x80, "1 + 1"u8.ToArray()));
        Record(27, 2, 1, 0, Name("vivant.txt", 17, 3), Resident(0x80, "là"u8.ToArray()));
        Record(28, 2, 0, 0, Resident(0x20, [.. ListEntry(0x30, 0, 28), .. ListEntry(0x80, 0, 28), .. ListEntry(0x80, 2, 29)]), Name("éclaté.bin", 5, 5), Data(random.Length, 0, (2, 100)));
        Record(29, 2, 0, 28, Data(0, 2, (4, 120)));
        Put(100, random, 0, 2 * Cluster); Put(120, random, 2 * Cluster);
        var image = Path.Combine(tmp, "ntfs.img"); File.WriteAllBytes(image, disk);

        using (var v = new RawVolume(image, used))
        {
            var files = Recovery.FromTable(v, @"C:\");
            LostFile? Get(string name) => files.SingleOrDefault(f => f.Name == name);
            byte[] Bytes(string name) { var s = new MemoryStream(); Recovery.Extract(v, Get(name)!, s); return s.ToArray(); }
            check("recovery: only deleted files are listed: " + string.Join(", ", files.Select(f => f.Name)), files.Count == 7 && Get("vivant.txt") == null);
            check("recovery: fragmented photo comes back identical", Get("vacances.jpg") is { State: LostState.Good, Folder: @"C:\Photos" } && Bytes("vacances.jpg").SequenceEqual(jpg));
            check("recovery: tiny file, deleted folder", Get("note.txt") is { State: LostState.Good, Folder: @"C:\Photos\Vieux" } && Bytes("note.txt").SequenceEqual("bonjour"u8.ToArray()));
            check("recovery: partly overwritten, folder entry reused: " + Get("moitié.bin")?.StateText, Get("moitié.bin") is { State: LostState.Partial, Folder: "(dossier disparu)" });
            check("recovery: wiped by the drive", Get("vide.png")?.StateText == "Vidé par le disque");
            check("recovery: content replaced by something else", Get("autre.pdf")?.State == LostState.Lost);
            check("recovery: emptied recycle bin gives the original name back", Get("budget.txt") is { Folder: @"C:\Users\moi", Deleted: not null });
            check("recovery: map spread over two records", Get("éclaté.bin")?.State == LostState.Good && Bytes("éclaté.bin").SequenceEqual(random));

            var output = Path.Combine(tmp, "out"); Directory.CreateDirectory(output); File.WriteAllText(Path.Combine(output, "note.txt"), "déjà là");
            var evil = new LostFile { Name = @"..\..\evil.txt", Size = 2, Resident = [1, 2] };
            var errors = Recovery.Save(v, [Get("note.txt")!, evil], output);
            check("recovery: never overwrites, never leaves the folder", errors.Count == 0 && File.ReadAllText(Path.Combine(output, "note.txt")) == "déjà là" && File.ReadAllText(Path.Combine(output, "note (2).txt")) == "bonjour" && Directory.GetFiles(output).Length == 3);
        }

        // ---- search by content, on something that is not NTFS
        var zip = new MemoryStream();
        using (var z = new ZipArchive(zip, ZipArchiveMode.Create, true))
            foreach (var n in new[] { "[Content_Types].xml", "word/document.xml" }) using (var s = z.CreateEntry(n).Open()) s.Write(random, 0, 3000);
        var pdf = "%PDF-1.4\nblah %%EOF\nupdate\n%%EOF\n"u8.ToArray();
        var wav = new byte[3000]; "RIFF"u8.CopyTo(wav); BitConverter.TryWriteBytes(wav.AsSpan(4), 2992); "WAVE"u8.CopyTo(wav.AsSpan(8));
        byte[] Box(string type, int size) { var b = new byte[size]; System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(b, size); Encoding.ASCII.GetBytes(type).CopyTo(b, 4); return b; }
        var ftyp = Box("ftyp", 24); "isom"u8.CopyTo(ftyp.AsSpan(8));
        byte[] mp4 = [.. ftyp, .. Box("moov", 700), .. Box("mdat", 5000)];
        byte[][] parts = [jpg, png, zip.ToArray(), pdf, wav, mp4, jpg[..(jpg.Length / 2)]];
        var card = new MemoryStream(); var noise = new byte[2048]; new Random(3).NextBytes(noise); noise[0] = 1;
        foreach (var p in parts) { card.Write(p); card.Write(new byte[512 - card.Length % 512]); card.Write(noise); }
        var cardFile = Path.Combine(tmp, "card.img"); File.WriteAllBytes(cardFile, card.ToArray());
        using (var v = new RawVolume(cardFile))
        {
            var files = new List<LostFile>();
            Recovery.FromContent(v, files);
            check("content search: formats found: " + string.Join(", ", files.Select(f => f.Ext)), files.Select(f => f.Ext).SequenceEqual(["jpg", "png", "docx", "pdf", "wav", "mp4"]));
            check("content search: every file comes back identical", files.Zip(parts).All(x => { var s = new MemoryStream(); Recovery.Extract(v, x.First, s); return s.ToArray().AsSpan().SequenceEqual(x.Second); }));
        }
    }

    static byte[] Image(BitmapEncoder encoder)
    {
        var pixels = new byte[120 * 120 * 3]; new Random(5).NextBytes(pixels);
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(120, 120, 96, 96, PixelFormats.Rgb24, null, pixels, 360)));
        var s = new MemoryStream(); encoder.Save(s);
        return s.ToArray();
    }
}
