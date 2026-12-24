using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CSiBridge.Mcp;

public sealed class UpdateCheckResult
{
    public string CurrentVersion { get; set; } = "";
    public string? LatestVersion { get; set; }
    public string? ReleaseUrl { get; set; }
    public bool UpdateAvailable { get; set; }
    public string Status { get; set; } = "not_checked"; // not_checked | up_to_date | update_available | unavailable
    public string? CheckedAtUtc { get; set; }
}

/// <summary>
/// Read-only GitHub Release update checker (12h local cache, 3s timeout, never blocks or auto-installs).
/// </summary>
public sealed class UpdateChecker
{
    private const string RepoApiUrl = "https://api.github.com/repos/swiftxzs/etabs-sap2000-csibridge-mcp/releases/latest";
    private readonly string _currentVersion;
    private readonly string _cachePath;
    private readonly string _legacyCachePath;

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(3)
    };

    static UpdateChecker()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd($"csix-mcp/{Program.AppVersion}");
        Http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public UpdateChecker(string currentVersion)
    {
        _currentVersion = currentVersion.TrimStart('v', 'V');
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _cachePath = Path.Combine(localApp, "csix", "update_check.json");
        _legacyCachePath = Path.Combine(localApp, "csi-mcp", "update_check.json");
    }

    public async Task<UpdateCheckResult> CheckAsync(bool forceRefresh = false)
    {
        if (!forceRefresh && TryReadFreshCache(out var cached))
        {
            cached.CurrentVersion = _currentVersion;
            cached.UpdateAvailable = IsNewer(cached.LatestVersion, _currentVersion);
            cached.Status = cached.LatestVersion is null
                ? "unavailable"
                : (cached.UpdateAvailable ? "update_available" : "up_to_date");
            return cached;
        }

        try
        {
            using var resp = await Http.GetAsync(RepoApiUrl);
            if (!resp.IsSuccessStatusCode)
                return Unavailable();

            var body = await resp.Content.ReadAsStringAsync();
            var node = JsonNode.Parse(body) as JsonObject;
            var tag = node?["tag_name"]?.GetValue<string>()?.TrimStart('v', 'V');
            var url = node?["html_url"]?.GetValue<string>() ?? "https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/releases/latest";
            if (string.IsNullOrWhiteSpace(tag))
                return Unavailable();

            bool newer = IsNewer(tag, _currentVersion);
            var result = new UpdateCheckResult
            {
                CurrentVersion = _currentVersion,
                LatestVersion = tag,
                ReleaseUrl = url,
                UpdateAvailable = newer,
                Status = newer ? "update_available" : "up_to_date",
                CheckedAtUtc = DateTimeOffset.UtcNow.ToString("O")
            };

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
                File.WriteAllText(_cachePath, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }

            return result;
        }
        catch
        {
            return Unavailable();
        }
    }

    public UpdateCheckResult NotChecked() => new()
    {
        CurrentVersion = _currentVersion,
        Status = "not_checked"
    };

    private UpdateCheckResult Unavailable() => new()
    {
        CurrentVersion = _currentVersion,
        Status = "unavailable",
        CheckedAtUtc = DateTimeOffset.UtcNow.ToString("O")
    };

    private bool TryReadFreshCache(out UpdateCheckResult cached)
    {
        cached = null!;
        var path = File.Exists(_cachePath) ? _cachePath : (File.Exists(_legacyCachePath) ? _legacyCachePath : null);
        if (path is null) return false;
        try
        {
            var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(path);
            if (age > TimeSpan.FromHours(12)) return false;
            var loaded = JsonSerializer.Deserialize<UpdateCheckResult>(File.ReadAllText(path));
            if (loaded is null) return false;
            cached = loaded;
            return true;
        }
        catch { return false; }
    }

    private static bool IsNewer(string? latest, string current)
    {
        if (string.IsNullOrWhiteSpace(latest)) return false;
        if (Version.TryParse(latest, out var lv) && Version.TryParse(current, out var cv))
            return lv > cv;
        return !string.Equals(latest, current, StringComparison.OrdinalIgnoreCase);
    }
}
