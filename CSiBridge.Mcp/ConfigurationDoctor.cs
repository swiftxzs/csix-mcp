using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Tomlyn;
using Tomlyn.Model;

namespace CSiBridge.Mcp;

internal static class ConfigurationDoctor
{
    static readonly string[] AllClients = ["Codex", "Claude Code", "Claude Desktop", "Antigravity", "Cursor", "VS Code"];

    static string? VersionOf(string? path) => File.Exists(path)
        ? FileVersionInfo.GetVersionInfo(path).ProductVersion?.Split('+')[0] : null;

    internal static string? Warning(int gateway, double? client) =>
        client is > 0 && (gateway == 0 || client <= gateway)
            ? "Client may stop the operation before the gateway responds." : null;

    static string Limit(double? seconds) => seconds switch { null => "unknown", 0 => "disabled", _ => "limited" };

    internal static object Inspect(int activeGateway, string? userProfile = null, string? localAppData = null, string? appData = null)
    {
        var home = userProfile ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = localAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = appData ?? (userProfile != null ? Path.Combine(userProfile, "Roaming") : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        var clients = new List<object>();
        var plugins = new List<object>();
        var activePlugins = new List<object>();
        var running = new List<object>();
        var errors = new List<string>();
        var warnings = new List<string>();

        bool TryInspectClientEntry(string client, string key, bool optional)
        {
            try
            {
                bool csixPrimary = client is "Antigravity" or "Claude Desktop" or "Cursor" or "VS Code";
                var name = (csixPrimary ? "csix-" : "csi-") + key;
                double? clientLimit = null;
                string? command;
                string[] args;
                bool enabled;
                if (client == "Codex")
                {
                    var path = Path.Combine(home, ".codex", "config.toml");
                    if (optional && !File.Exists(path)) return false;
                    var config = TomlSerializer.Deserialize<TomlTable>(File.ReadAllText(path)) ?? new TomlTable();
                    if (!config.TryGetValue("mcp_servers", out var srvObj) || srvObj is not TomlTable servers)
                    {
                        if (optional) return false;
                        throw new InvalidDataException();
                    }
                    var legacy = "csix-" + key;
                    if (!servers.ContainsKey(name) && !servers.ContainsKey(legacy))
                    {
                        if (optional) return false;
                        throw new KeyNotFoundException();
                    }
                    var entry = (TomlTable)servers[servers.ContainsKey(name) ? name : legacy];
                    if (entry.TryGetValue("tool_timeout_sec", out var limit) && limit is long or double)
                        clientLimit = Convert.ToDouble(limit, CultureInfo.InvariantCulture);
                    command = (string)entry["command"];
                    args = ((TomlArray)entry["args"]).Cast<string>().ToArray();
                    enabled = !entry.TryGetValue("enabled", out var on) || on is true;
                    if (servers.ContainsKey(name) && servers.ContainsKey(legacy)) errors.Add($"{client} duplicate alias for {key}");
                }
                else
                {
                    var path = client switch
                    {
                        "Antigravity" => Path.Combine(home, ".gemini", "config", "mcp_config.json"),
                        "Claude Desktop" => Path.Combine(roaming, "Claude", "claude_desktop_config.json"),
                        "Cursor" => Path.Combine(home, ".cursor", "mcp.json"),
                        "VS Code" => Path.Combine(roaming, "Code", "User", "mcp.json"),
                        _ => Path.Combine(home, ".claude.json")
                    };
                    var rootKey = client == "VS Code" ? "servers" : "mcpServers";
                    if ((csixPrimary || optional) && !File.Exists(path)) return false;
                    var servers = JsonNode.Parse(File.ReadAllText(path))?[rootKey];
                    if (servers == null)
                    {
                        if (optional) return false;
                        throw new InvalidDataException();
                    }
                    var alias = (csixPrimary ? "csi-" : "csix-") + key;
                    var entry = servers[name] ?? servers[alias];
                    if ((csixPrimary || optional) && entry == null) return false;
                    if (entry == null) throw new InvalidDataException();
                    if (client == "Antigravity") clientLimit = (double?)entry["timeoutSeconds"];
                    command = (string?)entry["command"];
                    args = entry["args"]!.AsArray().Select(n => (string)n!).ToArray();
                    enabled = (bool?)entry["disabled"] != true;
                    if (servers[name] != null && servers[alias] != null) errors.Add($"{client} duplicate alias for {key}");
                }
                string? Option(string opt) => Array.LastIndexOf(args, opt) is >= 0 and var i ? args.ElementAtOrDefault(i + 1) : null;
                var profile = Option("--profile") ?? "full";
                var version = VersionOf(command);
                var prodOpt = Option("--product");
                bool prodOk = key == "all" ? prodOpt is "all" or "auto" : prodOpt == key;
                bool ok = enabled && version == Program.AppVersion && prodOk &&
                    string.Equals(Path.GetFileName(command), "csix.exe", StringComparison.OrdinalIgnoreCase);
                var gateway = args.Contains("--tool-timeout-sec") ? int.Parse(Option("--tool-timeout-sec")!, CultureInfo.InvariantCulture) : 300;
                if (gateway < 0 || clientLimit < 0 || clientLimit is double value && !double.IsFinite(value))
                    throw new InvalidDataException();
                if (Warning(gateway, clientLimit) is string warning) warnings.Add($"{client} {key}: {warning}");
                clients.Add(new { client, product = key, enabled, version, profile,
                    gateway_timeout_sec = gateway, gateway_limit = Limit(gateway),
                    client_timeout_sec = clientLimit, client_limit = Limit(clientLimit), read_only = args.Contains("--read-only"), ok });
                if (!ok) errors.Add($"{client} {key}: check executable, version, enabled state and product");
                return true;
            }
            catch (Exception ex)
            {
                if (optional) return false;
                errors.Add($"{client} {key}: missing or invalid registration ({ex.GetType().Name})");
                return false;
            }
        }

        var unifiedClients = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var client in AllClients)
            if (TryInspectClientEntry(client, "all", optional: true))
                unifiedClients.Add(client);

        foreach (var app in ProductConfig.All)
        {
            foreach (var client in AllClients)
            {
                if (unifiedClients.Contains(client)) continue;
                TryInspectClientEntry(client, app.Key, optional: client is not ("Codex" or "Claude Code"));
            }
            try
            {
                var files = FindAllSettingsFiles(app, local);
                if (files.Length == 0) throw new FileNotFoundException("No CSI settings file found");
                foreach (var (major, file) in files)
                {
                    try
                    {
                        var plugin = CheckPlugin(file, app, major);
                        plugins.Add(plugin);
                        if (!plugin.ok) errors.Add($"{app.Key} v{major}: check plugin version, registration and visibility");
                    }
                    catch (Exception ex) { errors.Add($"{app.Key} v{major}: missing or invalid plugin registration ({ex.GetType().Name})"); }
                }
            }
            catch (Exception ex) { errors.Add($"{app.Key}: missing or invalid plugin registration ({ex.GetType().Name})"); }
            foreach (var live in CsiBridgeCom.DiscoverPluginInstances(app))
            {
                bool match = live.PluginVersion is null || live.PluginVersion == Program.AppVersion;
                activePlugins.Add(new { product = app.Key, pid = live.Pid, version = live.PluginVersion ?? "unknown", ok = match });
                if (!match) errors.Add($"Restart {app.DisplayName} (PID {live.Pid}): loaded plugin v{live.PluginVersion} differs from gateway v{Program.AppVersion}");
            }
        }
        foreach (var process in Process.GetProcessesByName("csix"))
            using (process)
            {
                try
                {
                    var version = VersionOf(process.MainModule?.FileName);
                    running.Add(new { pid = process.Id, version });
                    if (version != Program.AppVersion) errors.Add($"Check gateway PID {process.Id} version");
                }
                catch (Exception) { errors.Add("Unable to inspect a gateway process"); }
            }
        return new
        {
            gateway = Program.AppVersion,
            active_gateway_timeout_sec = activeGateway,
            active_gateway_limit = Limit(activeGateway),
            warnings,
            clients,
            plugins,
            active_plugins = activePlugins,
            running,
            errors,
            scope = "User configurations only. Check project overrides separately. Process list includes this gateway. No live connection or plugin invocation."
        };
    }

    internal static (int Major, string Path)[] FindAllSettingsFiles(ProductConfig app, string? localAppData = null)
    {
        var local = localAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var root = Path.Combine(local, "Computers and Structures");
        if (Directory.Exists(root))
        {
            var pattern = new System.Text.RegularExpressions.Regex($"^{System.Text.RegularExpressions.Regex.Escape(app.DisplayName)} (\\d+)$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var matches = Directory.EnumerateDirectories(root, app.DisplayName + " *")
                .Select(d => (Dir: d, Match: pattern.Match(Path.GetFileName(d))))
                .Where(x => x.Match.Success && int.TryParse(x.Match.Groups[1].Value, CultureInfo.InvariantCulture, out _))
                .Select(x => (Major: int.Parse(x.Match.Groups[1].Value, CultureInfo.InvariantCulture),
                    Path: Path.Combine(x.Dir, $"{app.DisplayName}v{x.Match.Groups[1].Value}.settings")))
                .Where(x => File.Exists(x.Path))
                .OrderByDescending(x => x.Major)
                .ToArray();
            if (matches.Length > 0) return matches;
        }
        int fallback = app.IsEtabs ? 22 : 27;
        var legacy = Path.Combine(root, $"{app.DisplayName} {fallback}", $"{app.DisplayName}v{fallback}.settings");
        return File.Exists(legacy) ? [(fallback, legacy)] : [];
    }

    internal static string? FindSettingsFile(ProductConfig app, string? localAppData = null)
    {
        var all = FindAllSettingsFiles(app, localAppData);
        return all.Length > 0 ? all[0].Path : null;
    }

    internal sealed record PluginStatus(string product, string? version, bool visible, bool registered, bool ok, int? csi_major = null);

    internal static PluginStatus CheckPlugin(string file, ProductConfig app, int? csiMajor = null)
    {
        var outer = XElement.Load(file);
        var list = XElement.Parse(outer.Elements("PlugIn").Single().Value.TrimStart('\uFEFF'));
        var entry = list.Elements("string").Select(x => XElement.Parse(x.Value.TrimStart('\uFEFF')))
            .Single(e => string.Equals(e.Element("m_name")?.Value, app.DisplayName + ".Plugin", StringComparison.OrdinalIgnoreCase));
        var path = entry.Element("m_Path")?.Value;
        var version = VersionOf(path);
        bool visible = entry.Element("m_Hide")?.Value == "false";
        // m_found is not a load status. SAP2000 and ETABS clear it on a normal exit and still load the plugin next time.
        bool registered = File.Exists(path) &&
            entry.Element("ClassVersion")?.Value == (app.IsEtabs ? "1" : "2") &&
            string.Equals(Path.GetFileName(path), app.DisplayName + ".Plugin.dll", StringComparison.OrdinalIgnoreCase);
        return new(app.Key, version, visible, registered, registered && visible && version == Program.AppVersion, csiMajor);
    }
}
