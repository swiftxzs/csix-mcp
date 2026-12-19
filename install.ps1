# .\install.ps1 -Client codex,claude-code -Product all -Profile full -WhatIf
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [Parameter(Mandatory = $true)]
    [string[]]$Client,
    [string[]]$Product = @('csibridge'),
    [ValidateSet('minimal', 'modeling', 'analysis', 'results', 'full')]
    [string]$Profile = 'minimal',
    [switch]$ReadOnly,
    [switch]$NoToast
)

$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'csix\csix.exe'
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) {
    $exe = Join-Path $PSScriptRoot 'CSiBridge.Mcp\bin\Release\net10.0-windows\csix.exe'
    if (!(Test-Path -LiteralPath $exe -PathType Leaf)) {
        throw 'Extract the release ZIP or build CSiBridge.Mcp in Release mode first.'
    }
}

$paths = @{
    codex = Join-Path $env:USERPROFILE '.codex\config.toml'
    'claude-code' = Join-Path $env:USERPROFILE '.claude.json'
    claude = Join-Path $env:APPDATA 'Claude\claude_desktop_config.json'
    antigravity = Join-Path $env:USERPROFILE '.gemini\config\mcp_config.json'
}
$clients = @($Client -split ',' | ForEach-Object { $_.Trim().ToLowerInvariant() } | Select-Object -Unique)
foreach ($c in $clients) {
    if (!$paths.ContainsKey($c)) { throw "Unknown client '$c'. Use codex, claude-code, claude or antigravity." }
}
$allProducts = 'csibridge','sap2000','etabs'
$products = @($Product -split ',' | ForEach-Object { $_.Trim().ToLowerInvariant() } | Select-Object -Unique)
foreach ($p in $products) {
    if ($p -ne 'all' -and $p -notin $allProducts) { throw "Unknown product '$p'." }
}
if ('all' -in $products) { $products = $allProducts }

function Get-GatewayArguments([string]$Target) {
    '--product', $Target, '--profile', $Profile.ToLowerInvariant(), '--tool-timeout-sec', '300'
    if ($ReadOnly) { '--read-only' }
    if ($NoToast) { '--no-toast' }
}

function Update-CodexConfig([string]$Text) {
    $nl = if ($Text.Contains("`r`n")) { "`r`n" } else { "`n" }
    # JSON double-quoted paths also escape Windows backslashes correctly in TOML.
    $command = 'command = ' + (ConvertTo-Json -InputObject $exe -Compress)
    foreach ($p in $products) {
        $arguments = 'args = ' + (ConvertTo-Json -InputObject @(Get-GatewayArguments $p) -Compress)
        # Stop at the next table, including nested server settings such as .env.
        $pattern = '(?ms)^[ \t]*\[\s*mcp_servers\s*\.\s*["'']?csix?-' + $p +
            '["'']?\s*\][ \t]*(?:#[^\r\n]*)?\r?$(?<body>.*?)(?=^[ \t]*\[\[?[ \t]*[\w"''-]+[^\r\n]*\][ \t]*(?:#[^\r\n]*)?\r?$|\z)'
        $sections = [regex]::Matches($Text, $pattern)
        if ($sections.Count -gt 1) { throw "Multiple Codex entries for $p. Consolidate them before installing." }
        if (!$sections.Count) {
            if ($Text.Length) { $Text = $Text.TrimEnd() + $nl + $nl }
            $Text += @("[mcp_servers.csi-$p]", $command, $arguments, 'startup_timeout_sec = 30',
                'tool_timeout_sec = 600', '') -join $nl
            continue
        }
        $body = $sections[0].Groups['body']
        if ($body.Value -match '(?m)^\s*url\s*=') { throw "Codex entry for $p uses a URL." }
        $updated = $body.Value
        foreach ($field in 'command','args') {
            $line = if ($field -eq 'command') { $command } else { $arguments }
            $value = if ($field -eq 'command') { '[^\r\n]+' } else { '\[[^\]]*\][ \t]*(?:#[^\r\n]*)?' }
            $match = [regex]::Match($updated, '(?m)^[ \t]*' + $field + '[ \t]*=[ \t]*' + $value + '(?=\r?$)')
            if ($match.Success) {
                $updated = $updated.Remove($match.Index, $match.Length).Insert($match.Index, $line)
            } elseif ($updated -match "(?m)^\s*$field\s*=") {
                throw "Unsupported $field format for $p. Check the existing Codex entry."
            } else {
                $updated = $nl + $line + $updated
            }
        }
        $Text = $Text.Remove($body.Index, $body.Length).Insert($body.Index, $updated)
    }
    return $Text
}

function Update-JsonConfig([string]$Text, [string]$ClientName) {
    if ([string]::IsNullOrWhiteSpace($Text)) { $Text = '{}' }
    if (!$Text.TrimStart().StartsWith('{')) { throw 'Expected a JSON object.' }
    $options = @{}
    if ((Get-Command ConvertFrom-Json).Parameters.ContainsKey('DateKind')) { $options.DateKind = 'String' }
    $cfg = ConvertFrom-Json -InputObject $Text @options
    if (!$cfg.PSObject.Properties['mcpServers']) {
        $cfg | Add-Member -NotePropertyName mcpServers -NotePropertyValue ([pscustomobject]@{})
    }
    $servers = $cfg.mcpServers
    if ($servers -isnot [pscustomobject]) { throw 'Expected mcpServers to be a JSON object.' }
    foreach ($p in $products) {
        $names = @("csi-$p","csix-$p" | Where-Object { $servers.PSObject.Properties[$_] })
        if ($names.Count -gt 1) { throw "Multiple entries for $p. Consolidate them before installing." }
        $name = if ($names.Count) { $names[0] } elseif ($ClientName -eq 'claude-code') { "csi-$p" } else { "csix-$p" }
        if (!$names.Count) { $servers | Add-Member -NotePropertyName $name -NotePropertyValue ([pscustomobject]@{}) }
        $entry = $servers.$name
        if ($entry -isnot [pscustomobject] -or $entry.url) { throw "Expected a local stdio server for $name." }
        $entry | Add-Member -Force -NotePropertyName command -NotePropertyValue $exe
        $entry | Add-Member -Force -NotePropertyName args -NotePropertyValue @(Get-GatewayArguments $p)
        if ($ClientName -eq 'claude-code') { $entry | Add-Member -Force -NotePropertyName type -NotePropertyValue 'stdio' }
        if ($ClientName -eq 'antigravity') { $entry | Add-Member -Force -NotePropertyName timeoutSeconds -NotePropertyValue 600 }
    }
    return (ConvertTo-Json -InputObject $cfg -Depth 100 -WarningAction Stop) + [Environment]::NewLine
}

$utf8 = [Text.UTF8Encoding]::new($false, $true)
Write-Host "Using gateway: $exe"
foreach ($c in $clients) {
    $path = $paths[$c]
    $exists = [IO.File]::Exists($path)
    $old = if ($exists) { [IO.File]::ReadAllText($path, $utf8) } else { '' }
    $new = if ($c -eq 'codex') { Update-CodexConfig $old } else { Update-JsonConfig $old $c }
    if ($old -ceq $new) { Write-Host "Already configured: $path"; continue }
    if (!$PSCmdlet.ShouldProcess($path, "Configure $($products -join ', ') ($Profile)")) { continue }
    $dir = Split-Path -Parent $path
    [IO.Directory]::CreateDirectory($dir) | Out-Null
    $tmp = Join-Path $dir ([IO.Path]::GetRandomFileName())
    try {
        [IO.File]::WriteAllText($tmp, $new, $utf8)
        if ($exists) {
            if ([IO.File]::ReadAllText($path, $utf8) -cne $old) { throw "$path changed during installation. Retry." }
            [IO.File]::Replace($tmp, $path, "$path.csix.bak")
        } else {
            [IO.File]::Move($tmp, $path)
        }
    } finally {
        if ([IO.File]::Exists($tmp)) { [IO.File]::Delete($tmp) }
    }
    Write-Host "Updated $path"
}
if (!$WhatIfPreference) { Write-Host 'Restart the configured clients to load the changes.' }
