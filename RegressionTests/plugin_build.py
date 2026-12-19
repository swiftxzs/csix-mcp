"""Compile the three real plugin projects against minimal test-only contracts in a scratch tree."""
from pathlib import Path
from tempfile import TemporaryDirectory
import shutil
import subprocess
import sys

root = Path(__file__).resolve().parents[1]
targets = {"CSiBridge": "CSiBridge1", "SAP2000": "SAP2000v1", "ETABS": "ETABSv1"}

with TemporaryDirectory(prefix="csix-contracts-") as folder:
    work = Path(folder)
    package = work / "test & install"
    (package / "csix").mkdir(parents=True)
    (package / "csix/csix.exe").touch()  # The installer must never launch the gateway.
    shutil.copyfile(root / "install.ps1", package / "install.ps1")
    for name in ("CSiBridge.Mcp/PluginEndpoint.cs", "CSiBridge.Plugin/cPlugin.cs",
                 "CSiBridge.Plugin/InProcessInvoker.cs"):
        (work / name).parent.mkdir(exist_ok=True)
        shutil.copyfile(root / name, work / name)

    for product, api in targets.items():
        plugin = product + ".Plugin"
        dest = work / plugin
        dest.mkdir(exist_ok=True)
        shutil.copyfile(root / plugin / (plugin + ".csproj"), dest / (plugin + ".csproj"))
        stub = work / api
        stub.mkdir()
        (stub / (api + ".csproj")).write_text(
            '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>'
            '<TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>')
        (stub / "Contracts.cs").write_text(f"""
namespace {api};
public interface cSapModel {{ }}
public interface cPluginCallback {{ void Finish(int errorFlag); }}
public interface cPluginContract {{
    void Main(ref cSapModel model, ref cPluginCallback callback);
    int Info(ref string text);
}}
""")
        subprocess.run(["dotnet", "build", str(stub), "-c", "Release"], check=True)
        directory = stub / "bin/Release/net8.0"
        subprocess.run(["dotnet", "build", str(dest), "-c", "Release", "-warnaserror",
                        f"-p:{product.upper()}_DIR={directory}"], check=True)
        output = dest / "bin/Release/net8.0-windows"
        assert (output / (plugin + ".dll")).is_file()
        assert not (output / (api + ".dll")).exists()
        (package / plugin).mkdir()
        shutil.copyfile(output / (plugin + ".dll"), package / plugin / (plugin + ".dll"))
        print(f"{product} plugin compiled without redistributing the API")

    subprocess.run([sys.executable, str(root / "RegressionTests/plugin_registration.py"),
                    str(package / "install.ps1")], check=True)
