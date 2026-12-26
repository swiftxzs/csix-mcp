using CSiBridge.Mcp;
using System.Diagnostics;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tomlyn;
using Tomlyn.Model;
using System.Xml.Linq;

internal static class InstallerChecks
{
    private static void Check(bool ok, string msg)
    {
        if (!ok) throw new Exception(msg);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "install.ps1")))
            dir = dir.Parent;
        return dir?.FullName ?? Directory.GetCurrentDirectory();
    }

    private static (int ExitCode, string Output) RunPs(string shell, string scriptPath, string[] args, Dictionary<string, string> envOverrides, int timeoutSec = 45)
    {
        var psi = new ProcessStartInfo(shell)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(scriptPath);
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var kv in envOverrides) psi.Environment[kv.Key] = kv.Value;

        using var proc = Process.Start(psi) ?? throw new Exception($"Failed to launch {shell}");
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(timeoutSec * 1000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException($"{shell} timed out running {scriptPath}");
        }
        return (proc.ExitCode, stdoutTask.Result + stderrTask.Result);
    }

    private static void RunDotnet(string[] args, int timeoutSec = 120)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi) ?? throw new Exception("Failed to launch dotnet");
        var outText = proc.StandardOutput.ReadToEndAsync();
        var errText = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(timeoutSec * 1000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("dotnet timed out");
        }
        if (proc.ExitCode != 0)
            throw new Exception($"dotnet {string.Join(' ', args)} failed ({proc.ExitCode}):\n{outText.Result}\n{errText.Result}");
    }

    private static Dictionary<string, Dictionary<string, object?>> ParseTomlTables(string text)
    {
        var result = new Dictionary<string, Dictionary<string, object?>>();
        void Visit(TomlTable table, string path)
        {
            var fields = result[path] = new();
            foreach (var (key, value) in table)
            {
                if (value is TomlTable child) Visit(child, path.Length == 0 ? key : $"{path}.{key}");
                else fields[key] = value is TomlArray array ? array.Cast<string>().ToList() : value;
            }
        }
        Visit(TomlSerializer.Deserialize<TomlTable>(text) ?? new TomlTable(), "");
        return result;
    }

    private static bool SeqEq(List<string>? a, string[] b) =>
        a is not null && a.Count == b.Length && a.SequenceEqual(b);

    public static void RunInstallerTests(string? installerPathArg = null)
    {
        var root = FindRepoRoot();
        var installer = installerPathArg is not null ? Path.GetFullPath(installerPathArg) : Path.Combine(root, "install.ps1");
        var shell = Environment.GetEnvironmentVariable("TEST_POWERSHELL") ?? "powershell.exe";
        string[] products = ["csibridge", "sap2000", "etabs"];

        var temp = Directory.CreateTempSubdirectory("csix config ");
        try
        {
            var home = temp.FullName;
            var codex = Path.Combine(home, ".codex", "config.toml");
            var claude = Path.Combine(home, ".claude.json");
            string[] options = ["-Client", "codex,claude-code", "-Product", "all", "-Profile", "full"];

            void Install(string[] opts, bool expectSuccess = true)
            {
                var env = new Dictionary<string, string>
                {
                    ["USERPROFILE"] = home,
                    ["APPDATA"] = Path.Combine(home, "Roaming"),
                    ["LOCALAPPDATA"] = Path.Combine(home, "Local")
                };
                var (rc, output) = RunPs(shell, installer, opts, env);
                Check((rc == 0) == expectSuccess, $"Expected success={expectSuccess}, rc={rc}\n{output}");
            }

            Install([.. options, "-WhatIf"]);
            Check(!File.Exists(codex) && !File.Exists(claude), "WhatIf created config files");

            Install(options);
            var codexTables = ParseTomlTables(File.ReadAllText(codex, Encoding.UTF8));
            var claudeRoot = JsonNode.Parse(File.ReadAllText(claude, Encoding.UTF8))!.AsObject();
            var servers = claudeRoot["mcpServers"]!.AsObject();

            Check(servers.Count == products.Length && codexTables.Keys.Count(k => k.StartsWith("mcp_servers.")) == products.Length,
                "Unexpected server entries");
            foreach (var p in products)
            {
                var key = "csi-" + p;
                var tomlSec = codexTables["mcp_servers." + key];
                var jsonSec = servers[key]!.AsObject();
                var expectedArgs = new[] { "--product", p, "--profile", "full", "--tool-timeout-sec", "300" };

                var tomlCmd = (string)tomlSec["command"]!;
                Check(File.Exists(tomlCmd) && Path.GetFileName(tomlCmd) == "csix.exe", "Invalid codex command");
                Check(SeqEq(tomlSec["args"] as List<string>, expectedArgs), "Invalid codex args");

                var jsonCmd = (string)jsonSec["command"]!;
                Check(File.Exists(jsonCmd) && Path.GetFileName(jsonCmd) == "csix.exe", "Invalid claude command");
                var jsonArgs = jsonSec["args"]!.AsArray().Select(x => (string)x!).ToList();
                Check(SeqEq(jsonArgs, expectedArgs), "Invalid claude args");
                Check((string?)jsonSec["type"] == "stdio", "Expected stdio type");
            }

            var original = """
                # retained
                [mcp_servers.csi-sap2000] # legacy
                command = 'python'
                args = [
                    "old.py",
                ]
                enabled = false
                [mcp_servers.csi-sap2000.env]
                EXAMPLE = "one"
                [projects.'C:\My Models']
                trust_level = "trusted"
                [mcp_servers.other]
                command = 'other'
                args = ["keep"]

                """;
            File.WriteAllText(codex, original, new UTF8Encoding(false));
            var oldJson = """{"other":{"keep":[1,2]},"mcpServers":{"csix-etabs":{"command":"uv","env":{"KEY":"value"}},"untouched":{"command":"other"}}}""";
            File.WriteAllText(claude, oldJson, new UTF8Encoding(false));

            Install([.. options, "-ReadOnly", "-NoToast"]);
            var updated = ParseTomlTables(File.ReadAllText(codex, Encoding.UTF8));
            Check((string?)updated["projects.C:\\My Models"]["trust_level"] == "trusted", "Projects table lost");
            Check(SeqEq(updated["mcp_servers.other"]["args"] as List<string>, ["keep"]), "Other server modified");
            Check((string?)updated["mcp_servers.csi-sap2000.env"]["EXAMPLE"] == "one", "Sap env lost");
            Check((bool?)updated["mcp_servers.csi-sap2000"]["enabled"] == false, "Sap enabled flag lost");
            var sapArgs = (List<string>)updated["mcp_servers.csi-sap2000"]["args"]!;
            Check(sapArgs[^2] == "--read-only" && sapArgs[^1] == "--no-toast", "Missing read-only/no-toast flags");

            var data = JsonNode.Parse(File.ReadAllText(claude, Encoding.UTF8))!.AsObject();
            Check(JsonNode.DeepEquals(data["other"], JsonNode.Parse("""{"keep":[1,2]}""")), "Claude other lost");
            Check((string?)data["mcpServers"]!["untouched"]!["command"] == "other", "Claude untouched lost");
            Check((string?)data["mcpServers"]!["csix-etabs"]!["env"]!["KEY"] == "value", "Claude csix-etabs env lost");
            Check(!data["mcpServers"]!.AsObject().ContainsKey("csi-etabs"), "Duplicate csi-etabs created");
            Check(File.ReadAllText(codex + ".csix.bak", Encoding.UTF8) == original, "Codex backup mismatch");

            Check(JsonNode.DeepEquals(JsonNode.Parse(File.ReadAllText(claude + ".csix.bak")), JsonNode.Parse(oldJson)), "Claude backup mismatch");
            var beforeCodex = File.ReadAllBytes(codex);
            var beforeClaude = File.ReadAllBytes(claude);
            Install([.. options, "-ReadOnly", "-NoToast"]);
            Check(beforeCodex.SequenceEqual(File.ReadAllBytes(codex)) && beforeClaude.SequenceEqual(File.ReadAllBytes(claude)), "Install not idempotent");

            Install(["-Client", "codex,claude-code", "-Product", "etabs,csibridge"]);
            var entries = ParseTomlTables(File.ReadAllText(codex, Encoding.UTF8));
            foreach (var name in new[] { "mcp_servers.csi-sap2000", "mcp_servers.csi-sap2000.env" })
                Check(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(updated[name]), JsonSerializer.SerializeToNode(entries[name])), "Unselected server changed");
            Check(((List<string>)entries["mcp_servers.csi-etabs"]["args"]!)[3] == "minimal", "Expected minimal profile");

            Install(["-Client", "claude,antigravity,cursor,vscode", "-Product", "sap2000"]);

            // Unified single-server installation (-Unified)
            var unifiedHome = Path.Combine(home, "unified-test");
            Directory.CreateDirectory(unifiedHome);
            var uEnv = new Dictionary<string, string>
            {
                ["USERPROFILE"] = unifiedHome,
                ["APPDATA"] = Path.Combine(unifiedHome, "Roaming"),
                ["LOCALAPPDATA"] = Path.Combine(unifiedHome, "Local")
            };
            var (uRc, uOut) = RunPs(shell, installer, ["-Client", "codex,claude-code,cursor,vscode", "-Product", "all", "-Profile", "compact", "-Unified", "-SkipPlugins"], uEnv);
            Check(uRc == 0, $"Unified install failed: {uOut}");
            var uCodex = ParseTomlTables(File.ReadAllText(Path.Combine(unifiedHome, ".codex", "config.toml"), Encoding.UTF8));
            Check(uCodex.ContainsKey("mcp_servers.csi-all") && !uCodex.ContainsKey("mcp_servers.csi-etabs"), "Expected single csi-all server");
            var uArgs = (List<string>)uCodex["mcp_servers.csi-all"]["args"]!;
            Check(uArgs.Contains("all") && uArgs.Contains("compact"), "Expected --product all --profile compact");
            var uCursor = JsonNode.Parse(File.ReadAllText(Path.Combine(unifiedHome, ".cursor", "mcp.json"), Encoding.UTF8))!["mcpServers"]!.AsObject();
            Check(uCursor.ContainsKey("csix-all") && !uCursor.ContainsKey("csix-etabs"), "Expected single Cursor csix-all server");
            var uVscode = JsonNode.Parse(File.ReadAllText(Path.Combine(unifiedHome, "Roaming", "Code", "User", "mcp.json"), Encoding.UTF8))!["servers"]!.AsObject();
            Check(uVscode.ContainsKey("csix-all") && (string?)uVscode["csix-all"]!["type"] == "stdio", "Expected VS Code servers.csix-all stdio entry");
            var desktop = Path.Combine(home, "Roaming", "Claude", "claude_desktop_config.json");
            var gemini = Path.Combine(home, ".gemini", "config", "mcp_config.json");
            var cursor = Path.Combine(home, ".cursor", "mcp.json");
            var vscode = Path.Combine(home, "Roaming", "Code", "User", "mcp.json");
            Check(JsonNode.Parse(File.ReadAllText(desktop, Encoding.UTF8))!["mcpServers"]!.AsObject().ContainsKey("csix-sap2000"), "Desktop missing csix-sap2000");
            Check((int?)JsonNode.Parse(File.ReadAllText(gemini, Encoding.UTF8))!["mcpServers"]!["csix-sap2000"]!["timeoutSeconds"] == 600, "Gemini missing timeoutSeconds");
            Check(JsonNode.Parse(File.ReadAllText(cursor, Encoding.UTF8))!["mcpServers"]!.AsObject().ContainsKey("csix-sap2000"), "Cursor missing csix-sap2000");
            var vsEntry = JsonNode.Parse(File.ReadAllText(vscode, Encoding.UTF8))!["servers"]!["csix-sap2000"]!.AsObject();
            Check((string?)vsEntry["type"] == "stdio" && File.Exists((string?)vsEntry["command"]), "VS Code missing stdio csix-sap2000");

            var longArgs = new[] { "-Client", "codex,claude-code,antigravity", "-BridgeLongRun", "-SkipPlugins" };
            void CheckLong(string gateway, int clientLimit)
            {
                var tables = ParseTomlTables(File.ReadAllText(codex));
                var bridge = tables["mcp_servers.csi-csibridge"];
                Check((long)bridge["tool_timeout_sec"]! == clientLimit, "Codex deadline");
                var anti = JsonNode.Parse(File.ReadAllText(gemini))!["mcpServers"]!["csix-csibridge"]!;
                var code = JsonNode.Parse(File.ReadAllText(claude))!["mcpServers"]!["csi-csibridge"]!;
                Check((int)anti["timeoutSeconds"]! == clientLimit, "Antigravity deadline");
                foreach (var args in new[] { (List<string>)bridge["args"]!,
                    anti["args"]!.AsArray().Select(x => (string)x!).ToList(),
                    code["args"]!.AsArray().Select(x => (string)x!).ToList() })
                    Check(args[args.IndexOf("--tool-timeout-sec")+1] == gateway &&
                        (gateway == "1800" || args.Contains("--no-toast")), "Gateway deadline or custom args");
            }
            Install(longArgs);
            CheckLong("1800", 2100);
            var afterLong = ParseTomlTables(File.ReadAllText(codex));
            foreach (var product in new[] { "sap2000", "etabs" })
            {
                var key = "mcp_servers.csi-" + product;
                Check(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(entries[key]),
                    JsonSerializer.SerializeToNode(afterLong[key])), "Other product changed in long-run mode");
            }
            var files = new[] { codex, claude, gemini };
            foreach (var file in files) File.WriteAllText(file, File.ReadAllText(file)
                .Replace("2100", "900").Replace("\"1800\"", "\"800\",\"--no-toast\""));
            Install(longArgs);
            CheckLong("800", 900);
            var saved = files.Select(File.ReadAllText).ToArray();
            Install(longArgs);
            Check(saved.SequenceEqual(files.Select(File.ReadAllText)), "Custom settings changed on repeat");
            foreach (var file in files) File.WriteAllText(file, file == codex ? "" : "{}");
            Install(longArgs);
            CheckLong("1800", 2100);
            Install(["-Client", "codex,claude-code,antigravity", "-SkipPlugins"]);
            Install(longArgs);
            CheckLong("1800", 2100);

            // Invalid second config must not cause partial install
            File.WriteAllText(claude, "{invalid", new UTF8Encoding(false));
            beforeCodex = File.ReadAllBytes(codex);
            Install(options, expectSuccess: false);
            Check(beforeCodex.SequenceEqual(File.ReadAllBytes(codex)), "Invalid second config caused a partial installation");
            Check(File.ReadAllText(claude, Encoding.UTF8) == "{invalid", "Invalid claude file modified");

            // Directory blocking second write forces rollback
            File.Delete(claude);
            Directory.CreateDirectory(claude);
            Install(options, expectSuccess: false);
            Check(beforeCodex.SequenceEqual(File.ReadAllBytes(codex)), "Rollback failed for existing codex file");

            File.Delete(codex);
            Install(options, expectSuccess: false);
            Check(!File.Exists(codex), "Rollback failed to remove newly created codex file");

            Console.WriteLine($"Installer checks passed with {shell}");
        }
        finally
        {
            try { temp.Delete(recursive: true); } catch { }
        }
    }

    public static void RunPluginBuildAndRegistrationTests()
    {
        var root = FindRepoRoot();
        var targets = new Dictionary<string, string>
        {
            ["CSiBridge"] = "CSiBridge1",
            ["SAP2000"] = "SAP2000v1",
            ["ETABS"] = "ETABSv1"
        };

        var temp = Directory.CreateTempSubdirectory("csix-contracts-");
        try
        {
            var work = temp.FullName;
            var package = Path.Combine(work, "test & install");
            Directory.CreateDirectory(Path.Combine(package, "csix"));
            File.WriteAllBytes(Path.Combine(package, "csix", "csix.exe"), []);
            File.Copy(Path.Combine(root, "install.ps1"), Path.Combine(package, "install.ps1"));

            foreach (var rel in new[] { "CSiBridge.Mcp/PluginEndpoint.cs", "CSiBridge.Plugin/cPlugin.cs", "CSiBridge.Plugin/InProcessInvoker.cs" })
            {
                var destPath = Path.Combine(work, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                File.Copy(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)), destPath);
            }

            foreach (var (product, api) in targets)
            {
                var plugin = product + ".Plugin";
                var dest = Path.Combine(work, plugin);
                Directory.CreateDirectory(dest);
                File.Copy(Path.Combine(root, plugin, plugin + ".csproj"), Path.Combine(dest, plugin + ".csproj"));

                var stub = Path.Combine(work, api);
                Directory.CreateDirectory(stub);
                File.WriteAllText(Path.Combine(stub, api + ".csproj"),
                    "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>");
                File.WriteAllText(Path.Combine(stub, "Contracts.cs"), $$"""
                    namespace {{api}};
                    public interface cSapModel { }
                    public interface cPluginCallback { void Finish(int errorFlag); }
                    public interface cPluginContract {
                        void Main(ref cSapModel model, ref cPluginCallback callback);
                        int Info(ref string text);
                    }
                    """);

                RunDotnet(["build", stub, "-c", "Release"]);
                var stubBin = Path.Combine(stub, "bin", "Release", "net8.0");
                RunDotnet(["build", dest, "-c", "Release", "-warnaserror", $"-p:{product.ToUpperInvariant()}_DIR={stubBin}"]);

                var output = Path.Combine(dest, "bin", "Release", "net8.0-windows");
                Check(File.Exists(Path.Combine(output, plugin + ".dll")), $"Missing {plugin}.dll");
                Check(!File.Exists(Path.Combine(output, api + ".dll")), $"{plugin} redistributed {api}.dll");

                Directory.CreateDirectory(Path.Combine(package, plugin));
                File.Copy(Path.Combine(output, plugin + ".dll"), Path.Combine(package, plugin, plugin + ".dll"));
                Console.WriteLine($"{product} plugin compiled without redistributing the API");
            }

            RunPluginRegistrationTests(Path.Combine(package, "install.ps1"));
        }
        finally
        {
            try { temp.Delete(recursive: true); } catch { }
        }
    }

    private static byte[] MakeSettingsFixture(params string[] entries)
    {
        var sb = new StringBuilder();
        foreach (var item in entries)
            sb.Append("<string>").Append(SecurityElement.Escape("\uFEFF" + item)).Append("</string>");
        var body = sb.Length > 0
            ? "<ArrayOfString xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" + sb + "</ArrayOfString>"
            : "<ArrayOfString xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />";
        body = "<?xml version=\"1.0\" encoding=\"utf-16\"?>\r\n" + body;
        var xml = "\uFEFF<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Settings>\r\n  <PlugIn>" +
                  SecurityElement.Escape(body) + "</PlugIn>\r\n  <Other>橋 &amp; test</Other>\r\n</Settings>";
        return Encoding.UTF8.GetBytes(xml);
    }

    private static List<XElement> ReadPluginRecords(string file)
    {
        var data = File.ReadAllBytes(file);
        Check(data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF, "Missing UTF-8 BOM");
        var suffix = Encoding.UTF8.GetBytes("\r\n  <Other>橋 &amp; test</Other>\r\n</Settings>");
        Check(data.AsSpan(data.Length - suffix.Length).SequenceEqual(suffix), "Trailing XML corrupted");

        var outer = XElement.Parse(Encoding.UTF8.GetString(data, 3, data.Length - 3));
        Check(outer.Element("PlugIn")!.Value.Contains("\n  <string>"), "CSI requires indented plugin entries");
        var inner = XElement.Parse(outer.Element("PlugIn")!.Value);
        return inner.Elements("string").Select(el => XElement.Parse(el.Value.TrimStart('\uFEFF'))).ToList();
    }

    public static void RunPluginRegistrationTests(string installer)
    {
        var shells = new List<string>();
        if (FindOnPath("pwsh.exe")) shells.Add("pwsh.exe");
        shells.Add("powershell.exe");

        var apps = new Dictionary<string, int> { ["CSiBridge"] = 27, ["SAP2000"] = 27, ["ETABS"] = 22 };

        foreach (var shell in shells)
        {
            var temp = Directory.CreateTempSubdirectory("csix-settings-");
            try
            {
                var home = temp.FullName;
                var wrapper = Path.Combine(home, "registration.ps1");
                File.WriteAllText(wrapper, """
                    function Get-Process([string]$Name) {
                        if ($Name -eq $env:TEST_RUNNING_CSI) { return $true }
                    }
                    if ($args -contains '-PluginsOnly') { & $env:TEST_INSTALLER @args }
                    else { & $env:TEST_INSTALLER -Client codex @args }
                    """, new UTF8Encoding(false));

                bool allowInvalid = false;
                void Run(string[] extra, string product = "all", string running = "")
                {
                    var env = new Dictionary<string, string>
                    {
                        ["USERPROFILE"] = home,
                        ["APPDATA"] = Path.Combine(home, "Roaming"),
                        ["LOCALAPPDATA"] = Path.Combine(home, "Local"),
                        ["TEST_INSTALLER"] = installer,
                        ["TEST_RUNNING_CSI"] = running
                    };
                    var (rc, output) = RunPs(shell, wrapper, ["-Product", product, .. extra], env, 40);
                    if (rc != 0 || (output.Contains("WARNING", StringComparison.Ordinal) && !allowInvalid && running.Length == 0))
                        throw new Exception(output);
                }

                var files = new Dictionary<string, string>();
                foreach (var (app, ver) in apps)
                {
                    var p = Path.Combine(home, "Local", "Computers and Structures", $"{app} {ver}", $"{app}v{ver}.settings");
                    Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                    files[app] = p;
                }

                Run([]);
                Check(files.Values.All(p => !File.Exists(p)), "Created settings file when none existed");

                var third = "<PlugIn><m_name>Other.Plugin</m_name><m_Text>Other</m_Text></PlugIn>";
                var old = "<PlugIn><ClassID>S_PlugIn</ClassID><ClassVersion>2</ClassVersion>" +
                          "<m_name>CSiBridge.Plugin</m_name><m_Path>old.dll</m_Path>" +
                          "<m_Text>My custom label</m_Text><m_Hide>false</m_Hide></PlugIn>";
                var original = new Dictionary<string, byte[]>
                {
                    ["CSiBridge"] = MakeSettingsFixture(third, old),
                    ["SAP2000"] = MakeSettingsFixture(third),
                    ["ETABS"] = MakeSettingsFixture()
                };
                foreach (var (app, p) in files) File.WriteAllBytes(p, original[app]);

                Run(["-WhatIf"]);
                Run(["-SkipPlugins"]);
                Check(files.All(kv => File.ReadAllBytes(kv.Value).SequenceEqual(original[kv.Key])), "WhatIf/SkipPlugins modified settings");

                Run([], product: "etabs", running: "ETABS");
                Check(File.ReadAllBytes(files["ETABS"]).SequenceEqual(original["ETABS"]), "Modified running ETABS");

                Run([], product: "etabs");
                Check(ReadPluginRecords(files["ETABS"]).Count == 1, "ETABS plugin not registered");
                Check(File.ReadAllBytes(files["CSiBridge"]).SequenceEqual(original["CSiBridge"]), "Touched CSiBridge");
                Check(File.ReadAllBytes(files["SAP2000"]).SequenceEqual(original["SAP2000"]), "Touched SAP2000");

                Run([]);
                var beforeAll = files.Values.Select(File.ReadAllBytes).ToList();
                Run([]);
                Check(beforeAll.Zip(files.Values.Select(File.ReadAllBytes)).All(p => p.First.SequenceEqual(p.Second)), "Registration not idempotent");

                var installerDir = Path.GetDirectoryName(installer)!;
                foreach (var (app, p) in files)
                {
                    Check(File.ReadAllBytes(p + ".csix.bak").SequenceEqual(original[app]), $"Backup mismatch for {app}");
                    var items = ReadPluginRecords(p);
                    if (app != "ETABS")
                    {
                        Check(XNode.DeepEquals(items[0], XElement.Parse(third)), $"Third-party plugin lost in {app}");
                        items.RemoveAt(0);
                    }
                    Check(items.Count == 1, $"Expected 1 csix plugin entry in {app}");
                    var entry = items[0];
                    Check(entry.Element("m_name")?.Value == app + ".Plugin", "Wrong m_name");
                    Check(entry.Element("ClassVersion")?.Value == (app == "ETABS" ? "1" : "2"), "Wrong ClassVersion");
                    Check(entry.Element("m_Text")?.Value == (app == "CSiBridge" ? "My custom label" : "csix MCP"), "Wrong m_Text");
                    Check(entry.Element("m_found")?.Value == "true", "Wrong m_found");
                    Check(entry.Element("m_Hide")?.Value == "false", "Wrong m_Hide");
                    Check(Path.GetFullPath(entry.Element("m_Path")!.Value) == Path.GetFullPath(Path.Combine(installerDir, $"{app}.Plugin", $"{app}.Plugin.dll")), "Wrong m_Path");
                }

                foreach (var (app, path) in files)
                {
                    var entry = ReadPluginRecords(path).Last();
                    entry.SetElementValue("m_found", "false");
                    entry.SetElementValue("m_Hide", "true");
                    entry.SetElementValue("ClassVersion", "2");
                    if (app == "SAP2000") entry.SetElementValue("m_Path", "old.dll");
                    File.WriteAllBytes(path, MakeSettingsFixture(entry.ToString(SaveOptions.DisableFormatting)));
                }
                Run([]);
                foreach (var (app, path) in files)
                {
                    var entry = ReadPluginRecords(path).Single();
                    Check(entry.Element("m_found")?.Value == "true" && entry.Element("m_Hide")?.Value == "true" &&
                        entry.Element("ClassVersion")?.Value == (app == "ETABS" ? "1" : "2") &&
                        Path.GetFullPath(entry.Element("m_Path")!.Value) == Path.Combine(installerDir, $"{app}.Plugin", $"{app}.Plugin.dll"), $"Repair failed for {app}");
                }

                // Force rollback across clients and plugins by blocking ETABS backup path with a directory
                var config = Path.Combine(home, ".codex", "config.toml");
                var userSettings = File.ReadAllBytes(config);
                Run(["-PluginsOnly", "-UnhidePlugins"]);
                Check(File.ReadAllBytes(config).SequenceEqual(userSettings), "Plugin-only repair touched Codex");
                foreach (var file in files.Values)
                    Check(ReadPluginRecords(file).Single().Element("m_Hide")?.Value == "false", "Plugin remained hidden");
                foreach (var product in ProductConfig.All)
                {
                    var file = files[product.DisplayName];
                    var originalEntry = ReadPluginRecords(file).Single();
                    var guard = RegistrationGuard.Capture(product,file,()=>false)
                        ?? throw new Exception("Registration snapshot missing");
                    Check(RegistrationGuard.Capture(product,file,()=>true) == null,"Captured an active application");
                    // SAP2000 and ETABS clear m_found on a normal exit. The plugin still loads at the next start.
                    var installed = File.ReadAllText(file);
                    var cleared = installed.Replace("m_found&amp;gt;true","m_found&amp;gt;false");
                    Check(cleared != installed,"Could not clear m_found");
                    File.WriteAllText(file,cleared,new UTF8Encoding(true));
                    var closed = ReadPluginRecords(file).Single();
                    var status = ConfigurationDoctor.CheckPlugin(file,product);
                    Check(status is { registered: true, visible: true },"Doctor rejected a plugin after a normal exit");
                    var afterExit = RegistrationGuard.Capture(product,file,()=>false)
                        ?? throw new Exception("No registration snapshot after a normal exit");
                    File.WriteAllBytes(file,MakeSettingsFixture());
                    Check(afterExit.Restore()=="restored" && XNode.DeepEquals(ReadPluginRecords(file).Single(),closed),
                        "Did not recover an entry removed after a normal exit");
                    closed.SetElementValue("m_Path",Path.Combine(home,product.DisplayName + ".Plugin.dll"));
                    File.WriteAllBytes(file,MakeSettingsFixture(closed.ToString()));
                    Check(ConfigurationDoctor.CheckPlugin(file,product) is { registered: false, ok: false } &&
                        RegistrationGuard.Capture(product,file,()=>false) == null,"Accepted a missing plugin DLL");
                    var missing = new XElement(originalEntry);
                    missing.SetElementValue("m_found","false");
                    missing.Element("m_Info")?.RemoveNodes();
                    File.WriteAllBytes(file,MakeSettingsFixture(missing.ToString(SaveOptions.DisableFormatting)));
                    Check(guard.Restore()=="restored" && XNode.DeepEquals(ReadPluginRecords(file).Single(),originalEntry),
                        "Did not recover missing discovery info");
                    File.WriteAllBytes(file,MakeSettingsFixture());
                    Check(guard.Restore()=="restored" && XNode.DeepEquals(ReadPluginRecords(file).Single(),originalEntry),
                        "Did not recover removed registration");
                    var changed = MakeSettingsFixture(third);
                    File.WriteAllBytes(file,changed);
                    Check(guard.Restore().StartsWith("skipped") && File.ReadAllBytes(file).SequenceEqual(changed),
                        "Overwrote changed third-party plugin");
                }
                File.Delete(config);
                foreach (var (app, p) in files) File.WriteAllBytes(p, original[app]);
                var blocked = files["ETABS"] + ".csix.bak";
                File.Delete(blocked);
                Directory.CreateDirectory(blocked);
                try
                {
                    Run([]);
                    throw new Exception("Expected backup failure");
                }
                catch (Exception ex) when (ex.Message.Contains("Rolled back", StringComparison.Ordinal)) { }
                Check(!File.Exists(config), "Codex config not rolled back");
                Check(files.All(kv => File.ReadAllBytes(kv.Value).SequenceEqual(original[kv.Key])), "Plugin settings not rolled back");
                Directory.Delete(blocked);

                allowInvalid = true;
                var brokenList = new[]
                {
                    MakeSettingsFixture(old, old),
                    Encoding.UTF8.GetBytes("<Settings>"),
                    Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(MakeSettingsFixture()).Replace("PlugIn", "Unknown"))
                };
                int idx = 0;
                foreach (var (app, p) in files)
                {
                    File.WriteAllBytes(p, brokenList[idx]);
                    original[app] = brokenList[idx++];
                }
                Run([]);
                Check(files.All(kv => File.ReadAllBytes(kv.Value).SequenceEqual(original[kv.Key])), "Corrupted settings were overwritten");

                // Dynamic CSI major version discovery (e.g. ETABS 23)
                allowInvalid = false;
                var etabs23 = Path.Combine(home, "Local", "Computers and Structures", "ETABS 23", "ETABSv23.settings");
                Directory.CreateDirectory(Path.GetDirectoryName(etabs23)!);
                File.WriteAllBytes(etabs23, MakeSettingsFixture());
                File.Delete(files["ETABS"]);
                Run(["-PluginsOnly"], product: "etabs");
                Check(ReadPluginRecords(etabs23).Count == 1, "Dynamic ETABS 23 plugin not registered");

                Console.WriteLine($"Plugin registration checks passed with {shell}");
            }
            finally
            {
                try { temp.Delete(recursive: true); } catch { }
            }
        }
    }

    private static bool FindOnPath(string exe)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        return pathEnv.Split(Path.PathSeparator).Any(d => !string.IsNullOrWhiteSpace(d) && File.Exists(Path.Combine(d.Trim(), exe)));
    }
}
