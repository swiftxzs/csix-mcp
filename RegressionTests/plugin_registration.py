"""Exercise offline CSI plugin registration in isolated user profiles."""
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
from xml.sax.saxutils import escape

installer = Path(sys.argv[1]).resolve()
apps = {"CSiBridge": 27, "SAP2000": 27, "ETABS": 22}


def fixture(*entries):
    strings = ''.join('<string>' + escape('\ufeff' + item) + '</string>' for item in entries)
    body = '<ArrayOfString xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" />'
    if strings:
        body = body[:-3] + '>' + strings + '</ArrayOfString>'
    body = '<?xml version="1.0" encoding="utf-16"?>\r\n' + body
    return ('\ufeff<?xml version="1.0" encoding="utf-8"?>\r\n<Settings>\r\n  <PlugIn>' +
            escape(body) + '</PlugIn>\r\n  <Other>橋 &amp; test</Other>\r\n</Settings>').encode()


def records(file):
    data = file.read_bytes()
    assert data.startswith(b'\xef\xbb\xbf')
    assert data.endswith(b'\r\n  <Other>' + '橋 &amp; test</Other>\r\n</Settings>'.encode())
    return [ET.fromstring(item.text) for item in ET.fromstring(ET.fromstring(data).findtext("PlugIn"))]


def check(shell, home):
    # Process checks must reflect the isolated profile, even on a workstation
    # where the real desktop apps are open.
    wrapper = home / "registration.ps1"
    wrapper.write_text("""
function Get-Process([string]$Name) {
    if ($Name -eq $env:TEST_RUNNING_CSI) { return $true }
}
& $env:TEST_INSTALLER -Client codex @args
""", encoding="utf8")

    def run(*options, product="all", running=""):
        env = dict(os.environ, USERPROFILE=str(home), APPDATA=str(home / "Roaming"),
                   LOCALAPPDATA=str(home / "Local"), TEST_INSTALLER=str(installer),
                   TEST_RUNNING_CSI=running)
        result = subprocess.run([shell, "-NoProfile", "-NonInteractive", "-ExecutionPolicy",
                                 "Bypass", "-File", str(wrapper),
                                 "-Product", product, *options], env=env, timeout=40,
                                stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        if result.returncode or (b"WARNING" in result.stdout and not invalid and not running):
            raise AssertionError(result.stdout)

    invalid = False
    files = {}
    for app, version in apps.items():
        path = home / "Local/Computers and Structures" / f"{app} {version}" / f"{app}v{version}.settings"
        path.parent.mkdir(parents=True)
        files[app] = path
    run()
    assert all(not path.exists() for path in files.values())
    third = '<PlugIn><m_name>Other.Plugin</m_name><m_Text>Other</m_Text></PlugIn>'
    old = ('<PlugIn><ClassID>S_PlugIn</ClassID><ClassVersion>2</ClassVersion>'
           '<m_name>CSiBridge.Plugin</m_name><m_Path>old.dll</m_Path>'
           '<m_Text>My custom label</m_Text><m_Hide>false</m_Hide></PlugIn>')
    original = {"CSiBridge": fixture(third, old), "SAP2000": fixture(third), "ETABS": fixture()}
    for app, path in files.items():
        path.write_bytes(original[app])
    run("-WhatIf")
    run("-SkipPlugins")
    assert all(path.read_bytes() == original[app] for app, path in files.items())
    run(product="etabs", running="ETABS")
    assert files["ETABS"].read_bytes() == original["ETABS"]
    run(product="etabs")
    assert len(records(files["ETABS"])) == 1
    assert all(files[p].read_bytes() == original[p] for p in ("CSiBridge", "SAP2000"))
    run()
    before = [path.read_bytes() for path in files.values()]
    run()
    assert before == [path.read_bytes() for path in files.values()]
    for app, path in files.items():
        assert Path(str(path) + ".csix.bak").read_bytes() == original[app]
        items = records(path)
        if app != "ETABS":
            assert ET.tostring(items.pop(0)) == ET.tostring(ET.fromstring(third))
        entry, = items
        assert "\n  <string>" in ET.fromstring(path.read_bytes()).findtext("PlugIn")
        assert entry.findtext("m_name") == app + ".Plugin"
        assert entry.findtext("ClassVersion") == ("1" if app == "ETABS" else "2")
        assert entry.findtext("m_Text") == ("My custom label" if app == "CSiBridge" else "csix MCP")
        assert entry.findtext("m_found") == "true"
        assert entry.findtext("m_Hide") == "false"
        assert Path(entry.findtext("m_Path")) == installer.parent / f"{app}.Plugin/{app}.Plugin.dll"
    for app, path in files.items():
        entry = records(path)[-1]
        if app == "ETABS":
            entry.find("ClassVersion").text = "2"
        entry.find("m_found").text = "false"
        entry.find("m_Hide").text = "true"
        if app == "SAP2000":
            entry.find("m_Path").text = "old.dll"
        path.write_bytes(fixture(ET.tostring(entry, encoding="unicode")))
    run()
    for app, path in files.items():
        entry, = records(path)
        assert entry.findtext("m_found") == "true"
        assert entry.findtext("m_Hide") == "true"
        assert entry.findtext("ClassVersion") == ("1" if app == "ETABS" else "2")
        assert Path(entry.findtext("m_Path")) == installer.parent / f"{app}.Plugin/{app}.Plugin.dll"
    # Block the last plugin backup to force rollback across clients and plugins.
    config = home / ".codex/config.toml"
    config.unlink()
    for app, path in files.items():
        path.write_bytes(original[app])
    blocked = Path(str(files["ETABS"]) + ".csix.bak")
    blocked.unlink()
    blocked.mkdir()
    try:
        run()
    except AssertionError as exc:
        assert b"Rolled back" in exc.args[0], exc
    else:
        raise AssertionError("Expected backup failure")
    assert not config.exists()
    assert all(path.read_bytes() == original[app] for app, path in files.items())
    blocked.rmdir()
    invalid = True
    for app, broken in zip(apps, (fixture(old, old), b"<Settings>", fixture().replace(b'PlugIn', b'Unknown'))):
        files[app].write_bytes(broken)
        original[app] = broken
    run()
    assert all(path.read_bytes() == original[app] for app, path in files.items())
    print("Plugin registration checks passed with", shell)


for executable in ("pwsh.exe", "powershell.exe"):
    with tempfile.TemporaryDirectory(prefix="csix-settings-") as folder:
        check(executable, Path(folder))
