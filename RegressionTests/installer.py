"""Headless installer tests. Requires Python 3.11+ on Windows."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import tomllib

root = Path(__file__).resolve().parents[1]
installer = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else root / "install.ps1"
shell = os.environ.get("TEST_POWERSHELL", "pwsh.exe")
products = ("csibridge", "sap2000", "etabs")


def install(home, *options, success=True):
    env = dict(os.environ, USERPROFILE=str(home), APPDATA=str(home / "Roaming"),
               LOCALAPPDATA=str(home / "Local"))
    result = subprocess.run(
        [shell, "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
         "-File", str(installer), *options],
        env=env, capture_output=True, timeout=45,
    )
    assert (result.returncode == 0) == success, (result.stdout, result.stderr)


with tempfile.TemporaryDirectory(prefix="csix config ") as folder:
    home = Path(folder)
    codex = home / ".codex/config.toml"
    claude = home / ".claude.json"
    options = ("-Client", "codex,claude-code", "-Product", "all", "-Profile", "full")
    install(home, *options, "-WhatIf")
    assert not codex.exists() and not claude.exists()
    install(home, *options)
    fresh = tomllib.loads(codex.read_text("utf8"))["mcp_servers"]
    servers = json.loads(claude.read_text("utf8"))["mcpServers"]
    assert set(fresh) == set(servers) == {"csi-" + p for p in products}
    for p in products:
        key = "csi-" + p
        for entry in (fresh[key], servers[key]):
            assert Path(entry["command"]).is_file()
            assert Path(entry["command"]).name == "csix.exe"
            assert entry["args"] == ["--product", p, "--profile", "full", "--tool-timeout-sec", "300"]
        assert servers[key]["type"] == "stdio"

    original = """# retained
[mcp_servers.csi-sap2000] # legacy
command = 'python'
args = [
    "old.py",
]
enabled = false
[mcp_servers.csi-sap2000.env]
EXAMPLE = "one"
[projects.'C:\\My Models']
trust_level = "trusted"
[mcp_servers.other]
command = 'other'
args = ["keep"]
"""
    codex.write_text(original, encoding="utf8")
    old = {"other": {"keep": [1, 2]}, "mcpServers": {
        "csix-etabs": {"command": "uv", "env": {"KEY": "value"}},
        "untouched": {"command": "other"}}}
    claude.write_text(json.dumps(old), encoding="utf8")
    install(home, *options, "-ReadOnly", "-NoToast")
    updated = tomllib.loads(codex.read_text("utf8"))
    assert updated["projects"] == tomllib.loads(original)["projects"]
    assert updated["mcp_servers"]["other"]["args"] == ["keep"]
    sap = updated["mcp_servers"]["csi-sap2000"]
    assert sap["env"]["EXAMPLE"] == "one" and sap["enabled"] is False
    assert sap["args"][-2:] == ["--read-only", "--no-toast"]
    data = json.loads(claude.read_text("utf8"))
    assert data["other"] == old["other"]
    assert data["mcpServers"]["untouched"] == old["mcpServers"]["untouched"]
    assert data["mcpServers"]["csix-etabs"]["env"] == {"KEY": "value"}
    assert "csi-etabs" not in data["mcpServers"]
    assert Path(str(codex) + ".csix.bak").read_text("utf8") == original
    assert json.loads(Path(str(claude) + ".csix.bak").read_text("utf8")) == old
    before = (codex.read_bytes(), claude.read_bytes())
    install(home, *options, "-ReadOnly", "-NoToast")
    assert before == (codex.read_bytes(), claude.read_bytes())
    install(home, "-Client", "codex,claude-code", "-Product", "etabs,csibridge")
    entries = tomllib.loads(codex.read_text("utf8"))["mcp_servers"]
    assert entries["csi-sap2000"] == sap
    assert entries["csi-etabs"]["args"][3] == "minimal"
    install(home, "-Client", "claude,antigravity", "-Product", "sap2000")
    desktop = home / "Roaming/Claude/claude_desktop_config.json"
    gemini = home / ".gemini/config/mcp_config.json"
    assert "csix-sap2000" in json.loads(desktop.read_text("utf8"))["mcpServers"]
    assert json.loads(gemini.read_text("utf8"))["mcpServers"]["csix-sap2000"]["timeoutSeconds"] == 600
    claude.write_text("{invalid", encoding="utf8")
    before = codex.read_bytes()
    install(home, *options, success=False)
    assert codex.read_bytes() == before, "Invalid second config caused a partial installation"
    assert claude.read_text("utf8") == "{invalid"
    # An existing directory blocks the second write after the first has succeeded.
    claude.unlink()
    claude.mkdir()
    install(home, *options, success=False)
    assert codex.read_bytes() == before
    codex.unlink()
    install(home, *options, success=False)
    assert not codex.exists()
print("Installer checks passed with", shell)
