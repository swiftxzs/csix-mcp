# Packages the gateway and the three product plugins without CSI binaries.
# and optionally publishes a GitHub Release via `gh release create`.
#
# Usage:
#   .\release.ps1 -Version 1.3.0
#   .\release.ps1 -Version 1.3.0 -Publish

param(
    [Parameter(Mandatory = $true)]
    [string]$Version,
    [switch]$Publish
)

$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+$') { throw 'Expected version x.y.z' }
$ProgressPreference = 'SilentlyContinue'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = $PSScriptRoot
$dist = Join-Path $root 'dist'
$stage = Join-Path $dist "release-v$Version"
$zipPath = Join-Path $dist "csix-v$Version-win-x64.zip"
$shaPath = "$zipPath.sha256"

New-Item -ItemType Directory -Force $dist | Out-Null
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }

Write-Host "Building csix and CSI plugins (Release)..."
dotnet build (Join-Path $root 'CSiBridge.Mcp\CSiBridge.Mcp.csproj') -c Release
if ($LASTEXITCODE -ne 0) { throw "CSiBridge.Mcp build failed" }

foreach ($plugin in 'CSiBridge.Plugin','SAP2000.Plugin','ETABS.Plugin') {
    dotnet build (Join-Path $root "$plugin\$plugin.csproj") -c Release
    if ($LASTEXITCODE -ne 0) { throw "$plugin build failed" }
    $pluginStage = Join-Path $stage $plugin
    New-Item -ItemType Directory -Force $pluginStage | Out-Null
    Copy-Item -LiteralPath (Join-Path $root "$plugin\bin\Release\net8.0-windows\$plugin.dll") -Destination $pluginStage
    Copy-Item -LiteralPath (Join-Path $root "$plugin\bin\Release\net8.0-windows\$plugin.deps.json") -Destination $pluginStage
}

$mcpStage = Join-Path $stage 'csix'
New-Item -ItemType Directory -Force $mcpStage | Out-Null

Copy-Item (Join-Path $root 'CSiBridge.Mcp\bin\Release\net10.0-windows\*') $mcpStage -Exclude '*.pdb'
Copy-Item (Join-Path $root 'CSiBridge.Mcp\SKILL.md') $mcpStage
Copy-Item (Join-Path $root 'README.md'), (Join-Path $root 'LICENSE'), (Join-Path $root 'install.ps1') $stage
Copy-Item (Join-Path $root 'docs') (Join-Path $stage 'docs') -Recurse

foreach ($name in 'csix','CSiBridge.Plugin','SAP2000.Plugin','ETABS.Plugin') {
    $built = (Get-Item -LiteralPath (Join-Path $stage "$name/$name.dll")).VersionInfo.ProductVersion
    if (($built -split '\+')[0] -ne $Version) { throw "$name version $built does not match $Version" }
}

if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
$zip = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    $stagePrefix = (Resolve-Path $stage).Path.TrimEnd('\') + '\'
    foreach ($file in Get-ChildItem -LiteralPath $stage -Recurse -File) {
        $entryName = $file.FullName.Substring($stagePrefix.Length).Replace('\', '/')
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $zip, $file.FullName, $entryName, [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
} finally {
    $zip.Dispose()
}

$hash = (Get-FileHash -Algorithm SHA256 $zipPath).Hash.ToLowerInvariant()
"$hash  $(Split-Path -Leaf $zipPath)" | Set-Content -Encoding ascii $shaPath

Write-Host "Packaged: $zipPath"
Write-Host "SHA256:   $hash"

if ($Publish) {
    $tag = "v$Version"
    $assets = @($zipPath, $shaPath)

    gh release create $tag @assets --title "csix-mcp $tag" --generate-notes
    if ($LASTEXITCODE -ne 0) { throw "gh release create failed" }
    Write-Host "Published GitHub Release $tag"
}
