using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace CleanPuter.Core;

public static class SafeDelete
{
    static string Folder(Environment.SpecialFolder f) => Environment.GetFolderPath(f);

    static readonly string[] BlockedRoots = new[]
    {
        Sys.WinDir, Folder(Environment.SpecialFolder.ProgramFiles), Folder(Environment.SpecialFolder.ProgramFilesX86),
        Folder(Environment.SpecialFolder.CommonApplicationData), Path.GetDirectoryName(Folder(Environment.SpecialFolder.UserProfile))!,
        Folder(Environment.SpecialFolder.UserProfile), Folder(Environment.SpecialFolder.ApplicationData),
        Folder(Environment.SpecialFolder.LocalApplicationData), Path.Combine(Folder(Environment.SpecialFolder.UserProfile), "AppData"),
        Folder(Environment.SpecialFolder.Desktop), Folder(Environment.SpecialFolder.MyDocuments), Folder(Environment.SpecialFolder.MyPictures),
        Folder(Environment.SpecialFolder.MyMusic), Folder(Environment.SpecialFolder.MyVideos),
        AppContext.BaseDirectory.TrimEnd('\\'),
        // The plain names too: the known folders above may have been moved to OneDrive.
    }.Concat(new[] { "Downloads", "Documents", "Desktop", "Pictures", "Music", "Videos" }.Select(n => Path.Combine(Folder(Environment.SpecialFolder.UserProfile), n))).Where(p => p.Length > 0).ToArray();

    static readonly string[] BlockedNames = ["pagefile.sys", "swapfile.sys", "hiberfil.sys", "System Volume Information", "$Recycle.Bin", "Recovery", "Boot", "EFI", "bootmgr"];

    /// <summary>Null when a user-requested delete is allowed, otherwise the reason it is refused.</summary>
    public static string? WhyBlocked(string path)
    {
        string full;
        try { full = Path.GetFullPath(path).TrimEnd('\\'); }
        catch (ArgumentException) { return "Chemin invalide."; }
        if (full.Length < 4) return "La racine d'un disque ne peut pas être supprimée.";
        if (Under(full, Sys.WinDir)) return "Ce dossier appartient à Windows.";
        if (BlockedRoots.Any(r => Under(r, full))) return "Ce dossier contient des éléments essentiels (Windows, profil ou programmes).";
        var parts = full.Split('\\');
        if (BlockedNames.Contains(parts[1], StringComparer.OrdinalIgnoreCase)) return "Cet élément est géré par Windows.";
        return null;
    }

    public static bool Under(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Sends to the recycle bin. Windows asks before dropping anything too big for it. Returns what is still there.</summary>
    public static List<string> Recycle(IReadOnlyCollection<string> paths)
    {
        var allowed = paths.Where(p => WhyBlocked(p) == null).ToList();
        if (allowed.Count > 0)
            OnSta(() =>
            {
                const ushort allowUndo = 0x40, noConfirm = 0x10, silent = 0x4, noErrorUi = 0x400, warnIfPermanent = 0x4000;
                var op = new Native.FileOp { Func = 3, From = string.Join('\0', allowed) + "\0\0", Flags = allowUndo | noConfirm | silent | noErrorUi | warnIfPermanent };
                Native.SHFileOperationW(ref op);
            });
        return paths.Where(Path.Exists).ToList();
    }

    /// <summary>Permanent delete of a file or folder chosen by the user. Links inside are removed, never followed.</summary>
    public static void Permanent(string path, int passes)
    {
        if (WhyBlocked(path) is { } reason) throw new InvalidOperationException(reason);
        if (Directory.Exists(path)) EraseTree(new DirectoryInfo(path), passes);
        else EraseFile(path, passes);
    }

    static void EraseTree(DirectoryInfo dir, int passes)
    {
        if (dir.LinkTarget == null)
            foreach (var e in dir.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }).ToList())
                if (e is DirectoryInfo d) EraseTree(d, passes); else EraseFile(e.FullName, passes);
        dir.Attributes = FileAttributes.Directory;
        dir.Delete(false);
    }

    public static void EraseFile(string path, int passes)
    {
        var info = new FileInfo(path);
        if ((info.Attributes & FileAttributes.ReadOnly) != 0) info.Attributes = FileAttributes.Normal;
        if (passes > 0 && info.Length > 0 && info.LinkTarget == null) Overwrite(info, passes);
        File.Delete(path);
    }

    static void Overwrite(FileInfo info, int passes)
    {
        using var s = new FileStream(info.FullName, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.WriteThrough);
        // Another name still points at this data: overwriting would destroy a file the user is keeping.
        if (!Native.GetFileInformationByHandle(s.SafeFileHandle, out var id) || id.Links > 1) return;
        var buffer = new byte[1 << 20];
        for (int pass = 0; pass < passes; pass++)
        {
            s.Position = 0;
            for (long left = s.Length; left > 0;)
            {
                int n = (int)Math.Min(left, buffer.Length);
                RandomNumberGenerator.Fill(buffer.AsSpan(0, n));
                s.Write(buffer, 0, n);
                left -= n;
            }
            s.Flush(true);
        }
    }

    public static void OnSta(Action work)
    {
        Exception? error = null;
        var t = new Thread(() => { try { work(); } catch (Exception e) { error = e; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start(); t.Join();
        if (error != null) throw new InvalidOperationException(error.Message, error);
    }
}
