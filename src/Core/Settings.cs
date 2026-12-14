using System.Text.Json;

namespace CleanPuter.Core;

public sealed class Settings
{
    public Dictionary<string, bool> Rules { get; set; } = [];
    public List<string> Include { get; set; } = [];
    public List<string> Exclude { get; set; } = [];
    public List<string> KeepCookies { get; set; } = ["google.com", "microsoft.com", "live.com", "microsoftonline.com", "github.com"];
    public List<string> IgnoredSuggestions { get; set; } = [];
    public int SecurePasses { get; set; }
    public bool KeepRecentTemp { get; set; } = true;
    public bool AllUsers { get; set; }
    public bool Monitor { get; set; }
    public int MonitorMb { get; set; } = 1000;
    public bool MonitorCleans { get; set; }
    /// <summary>0 nothing, 1 notify, 2 clean.</summary>
    public int BrowserClosed { get; set; }
    /// <summary>App name → ids of the startup entries that were on before it was put to sleep.</summary>
    public Dictionary<string, List<string>> Asleep { get; set; } = [];

    static readonly string FilePath = Path.Combine(Sys.DataDir, "settings.json");
    static Settings? _current;
    public static Settings Current => _current ??= Load();

    static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(); }
        catch (JsonException)
        {
            File.Move(FilePath, FilePath + ".illisible", true); // keep it: it holds the list of apps put to sleep
            return new();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Sys.DataDir);
        File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(FilePath + ".tmp", FilePath, true);
    }
}
