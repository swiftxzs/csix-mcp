# One-command installer for csibridge-mcp (wires up Antigravity, Claude Desktop, and/or OpenAI Codex)
# Usage:
#   powershell -ExecutionPolicy Bypass -File .\install.ps1 -WhatIf -Client antigravity,claude,codex
#   powershell -ExecutionPolicy Bypass -File .\install.ps1 -Client antigravity,claude

[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string[]]$Client = @(),
    [ValidateSet('csibridge', 'sap2000', 'etabs')]
    [string]$Product = 'csibridge',
    [ValidateSet('minimal', 'modeling', 'analysis', 'results', 'full')]
    [string]$Profile = 'minimal',
    [switch]$ReadOnly,
    [switch]$NoToast
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$exe = Join-Path $root 'CSiBridge.Mcp\bin\Release\net10.0-windows\CSiBridge.Mcp.exe'
if (-not (Test-Path $exe)) {
    $altExe = Join-Path $root 'CSiBridge.Mcp\CSiBridge.Mcp.exe'
    if (Test-Path $altExe) { $exe = $altExe }
}
if (-not (Test-Path $exe)) {
    throw "CSiBridge.Mcp.exe not found. Run 'dotnet build CSiBridge.Mcp\CSiBridge.Mcp.csproj -c Release' first or extract a Release ZIP."
}

$argsList = @('--product', $Product, '--profile', $Profile, '--tool-timeout-sec', '300')
if ($ReadOnly) { $argsList += '--read-only' }
if ($NoToast)  { $argsList += '--no-toast' }
$serverName = "csi-$Product"

Write-Host "Using gateway: $exe"
Write-Host "Args: $($argsList -join ' ')"

function Upsert-JsonMcpConfig([string]$Path, [bool]$IncludeTimeout) {
    $dir = Split-Path -Parent $Path
    $cfg = if (Test-Path $Path) { Get-Content -Raw $Path | ConvertFrom-Json } else { [pscustomobject]@{} }
    if (-not $cfg.mcpServers) { $cfg | Add-Member -NotePropertyName mcpServers -NotePropertyValue ([pscustomobject]@{}) }

    $entry = [ordered]@{
        command = $exe
        args = $argsList
    }
    if ($IncludeTimeout) { $entry.timeoutSeconds = 600 }

    if ($PSCmdlet.ShouldProcess($Path, "Write '$serverName' MCP server entry")) {
        New-Item -ItemType Directory -Force $dir | Out-Null
        $cfg.mcpServers | Add-Member -Force -NotePropertyName $serverName -NotePropertyValue ([pscustomobject]$entry)
        $cfg | ConvertTo-Json -Depth 10 | Set-Content -Encoding utf8 $Path
        Write-Host "Updated $Path"
    }
}

foreach ($c in ($Client | ForEach-Object { $_.Split(',') } | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ })) {
    switch ($c) {
        'antigravity' {
            $p = Join-Path $env:USERPROFILE '.gemini\config\mcp_config.json'
            Upsert-JsonMcpConfig $p $true
        }
        'claude' {
            $p = Join-Path $env:APPDATA 'Claude\claude_desktop_config.json'
            Upsert-JsonMcpConfig $p $false
        }
        'codex' {
            $p = Join-Path $env:USERPROFILE '.codex\config.toml'
            $dir = Split-Path -Parent $p
            $block = @"

[mcp_servers.csi-csibridge]
command = '$exe'
args = [$(($argsList | ForEach-Object { "`"$_`"" }) -join ', ')]
startup_timeout_sec = 30
tool_timeout_sec = 600
"@
            if ($PSCmdlet.ShouldProcess($p, "Append [mcp_servers.csi-csibridge] block")) {
                New-Item -ItemType Directory -Force $dir | Out-Null
                $existing = if (Test-Path $p) { Get-Content -Raw $p } else { '' }
                if ($existing -notmatch '\[mcp_servers\.csi-csibridge\]') {
                    Add-Content -Encoding utf8 -Path $p -Value $block
                    Write-Host "Updated $p"
                } else {
                    Write-Host "Skipped $p (csi-csibridge block already exists)"
                }
            }
        }
        default {
            Write-Warning "Unknown client '$c'. Supported: antigravity, claude, codex"
        }
    }
}

Write-Host "Done. Restart your AI client to pick up csi-csibridge."
