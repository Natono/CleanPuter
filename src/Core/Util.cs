using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace CleanPuter.Core;

public class Item : INotifyPropertyChanged
{
    bool _checked;
    public bool Checked { get => _checked; set { if (_checked != value) { _checked = value; Raise(); } } }
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}

public static class Fmt
{
    static readonly string[] Units = ["o", "Ko", "Mo", "Go", "To"];
    public static string Size(long bytes)
    {
        double v = bytes; int i = 0;
        while (Math.Abs(v) >= 1024 && i < Units.Length - 1) { v /= 1024; i++; }
        return v.ToString(i == 0 || v >= 100 ? "0" : "0.0") + " " + Units[i];
    }

    public static string Count(long n, string one, string many) => $"{n:N0} {(n > 1 ? many : one)}";
}

public static class Sys
{
    /// <summary>Held around every "dynamic" COM call: .NET shares the type description between threads, and one releasing it breaks the others.</summary>
    public static readonly Lock Com = new();

    public static readonly bool IsAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    public static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CleanPuter");
    public static readonly string BackupDir = Path.Combine(DataDir, "Sauvegardes");
    public static readonly string WinDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    static Sys() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>Runs a console tool hidden and returns its exit code and output.</summary>
    public static (int Code, string Output) Run(string exe, string[] args, Encoding? encoding = null, CancellationToken ct = default)
    {
        encoding ??= Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = encoding, StandardErrorEncoding = encoding,
        };
        foreach (var a in args) info.ArgumentList.Add(a);
        using var p = Process.Start(info)!;
        using var _ = ct.Register(() => { try { p.Kill(true); } catch (InvalidOperationException) { } });
        var err = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        ct.ThrowIfCancellationRequested();
        return (p.ExitCode, output + err.Result);
    }

    public static string RunChecked(string exe, params string[] args)
    {
        var (code, output) = Run(exe, args);
        if (code == 5) throw new UnauthorizedAccessException();
        if (code != 0) throw new InvalidOperationException($"{exe} a échoué (code {code}) : {output.Trim()}");
        return output;
    }

    /// <summary>Windows PowerShell 5.1: needed for the restore point cmdlets, which PowerShell 7 dropped.</summary>
    public static string PowerShell(string script)
    {
        script = "$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=[Text.Encoding]::UTF8;try{" + script + "}catch{[Console]::Error.WriteLine($_.Exception.Message);exit 1}";
        var (code, output) = Run("powershell.exe", ["-NoProfile", "-NonInteractive", "-EncodedCommand",
            Convert.ToBase64String(Encoding.Unicode.GetBytes(script))], Encoding.UTF8);
        return code == 0 ? output : throw new InvalidOperationException(output.Trim());
    }

    public static void Open(string target, string args = "") =>
        Process.Start(new ProcessStartInfo(target, args) { UseShellExecute = true })?.Dispose();

    public static void Reveal(string path) => Open("explorer.exe", $"/select,\"{path}\"");

    /// <summary>Splits a registry-style command line, including unquoted paths with spaces.</summary>
    public static (string Exe, string Args) SplitCommand(string? command)
    {
        var c = Environment.ExpandEnvironmentVariables(command ?? "").Trim();
        if (c.StartsWith(@"\??\")) c = c[4..];
        if (c.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) c = WinDir + c[11..];
        if (c.StartsWith('"'))
        {
            int end = c.IndexOf('"', 1);
            return end < 0 ? (c.Trim('"'), "") : (c[1..end], c[(end + 1)..].Trim());
        }
        if (File.Exists(c)) return (c, "");
        for (int i = c.IndexOf(' '); i > 0; i = c.IndexOf(' ', i + 1))
            if (File.Exists(c[..i])) return (c[..i], c[(i + 1)..].Trim());
        int exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0) return (c[..(exe + 4)], c[(exe + 4)..].Trim());
        int space = c.IndexOf(' ');
        return space < 0 ? (c, "") : (c[..space], c[(space + 1)..].Trim());
    }

    /// <summary>True only when Windows positively says the file is not there. Anything doubtful counts as present.</summary>
    public static bool IsMissing(string? path)
    {
        path = Environment.ExpandEnvironmentVariables(path ?? "").Trim().Trim('"');
        if (path.Length < 4 || path[1] != ':' || path[2] != '\\' || path.IndexOfAny(['*', '?', '<', '>', '|', '%', '"']) >= 0) return false;
        try
        {
            var drive = new DriveInfo(path[..1]);
            if (drive.DriveType != DriveType.Fixed || !drive.IsReady) return false;
        }
        catch (Exception e) when (e is ArgumentException or IOException) { return false; }
        // 32-bit entries are redirected by Windows, so the other bitness counts as present too.
        return NotFound(path)
            && NotFound(path.Replace(@"\System32\", @"\SysWOW64\", StringComparison.OrdinalIgnoreCase))
            && NotFound(path.Replace(@"\Program Files\", @"\Program Files (x86)\", StringComparison.OrdinalIgnoreCase));
    }

    static bool NotFound(string path) =>
        Native.GetFileAttributesW(@"\\?\" + path.Replace('/', '\\')) == uint.MaxValue && Marshal.GetLastPInvokeError() is 2 or 3;

    public static string Publisher(string exe)
    {
        try { return File.Exists(exe) ? FileVersionInfo.GetVersionInfo(exe).CompanyName?.Trim() ?? "" : ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    public static bool IsRunning(string process)
    {
        var found = Process.GetProcessesByName(process);
        foreach (var p in found) p.Dispose();
        return found.Length > 0;
    }

    public static string Explain(Exception e) => e switch
    {
        UnauthorizedAccessException or System.Security.SecurityException or Win32Exception { NativeErrorCode: 5 }
            => "Accès refusé. Relance CleanPuter en administrateur pour cette action.",
        Win32Exception { NativeErrorCode: 1223 } => "Action annulée.",
        _ => e.Message,
    };
}

public static partial class Native
{
    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint GetFileAttributesW(string path);
    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint GetCompressedFileSizeW(string path, out uint high);
    [LibraryImport("dnsapi")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool DnsFlushResolverCache();
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool OpenClipboard(nint owner);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool EmptyClipboard();
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool CloseClipboard();
    [LibraryImport("srclient")] public static partial int SRRemoveRestorePoint(int sequence);

    [StructLayout(LayoutKind.Sequential)] public struct BinInfo { public uint Size; public long Bytes; public long Items; }
    [LibraryImport("shell32", StringMarshalling = StringMarshalling.Utf16)] public static partial int SHQueryRecycleBinW(string? root, ref BinInfo info);
    [LibraryImport("shell32", StringMarshalling = StringMarshalling.Utf16)] public static partial int SHEmptyRecycleBinW(nint owner, string? root, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    public struct FileInfoByHandle
    {
        public uint Attributes; public uint C1, C2, A1, A2, W1, W2; public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32", SetLastError = true)]
    public static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle h, out FileInfoByHandle info);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct FileOp
    {
        public nint Hwnd; public uint Func; public string From; public string? To; public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Aborted; public nint Mappings; public string? Title;
    }
    [DllImport("shell32", CharSet = CharSet.Unicode)] public static extern int SHFileOperationW(ref FileOp op);
}
