# .\install.ps1 -Client codex,claude-code -Product all -Profile full -WhatIf
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [Parameter(Mandatory = $true)]
    [string[]]$Client,
    [string[]]$Product = @('csibridge'),
    [ValidateSet('minimal', 'modeling', 'analysis', 'results', 'advanced', 'full')]
    [string]$Profile = 'minimal',
    [switch]$ReadOnly,
    [switch]$NoToast,
    [switch]$SkipPlugins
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

function Read-PluginXml([string]$Text) {
    $doc = [Xml.XmlDocument]::new()
    $doc.XmlResolver = $null
    if ($Text.Contains('<!DOCTYPE')) { throw 'Unexpected DTD in CSI plugin settings.' }
    $doc.LoadXml($Text.TrimStart([char]0xFEFF))
    return $doc
}

function Update-PluginList([string]$Text, [string]$Name, [string]$Dll) {
    # CSI stores escaped XML strings inside an escaped ArrayOfString.
    $outer = Read-PluginXml $Text
    $nodes = $outer.SelectNodes('/Settings/PlugIn')
    $blocks = [regex]::Matches($Text, '(?s)<PlugIn>.*?</PlugIn>')
    if ($nodes.Count -ne 1 -or $blocks.Count -ne 1) { throw 'Unsupported CSI PlugIn settings layout.' }
    $list = Read-PluginXml $nodes[0].InnerText
    if ($list.DocumentElement.Name -cne 'ArrayOfString') { throw 'Unsupported plugin list.' }
    $existing = $null
    foreach ($node in $list.SelectNodes('/ArrayOfString/string')) {
        $entry = Read-PluginXml $node.InnerText
        if ($entry.PlugIn.m_name -eq $Name) {
            if ($existing) { throw "Multiple registrations for $Name." }
            if ($entry.PlugIn.ClassID -ne 'S_PlugIn' -or $entry.PlugIn.ClassVersion -ne '2' -or
                !$entry.SelectSingleNode('/PlugIn/m_Path')) { throw "Unexpected record for $Name." }
            $existing = $node
            $record = $entry
        } elseif ($entry.PlugIn.m_Text -eq 'csix MCP') {
            throw 'The csix MCP menu name belongs to another plugin.'
        }
    }
    if (!$existing) {
        $record = Read-PluginXml '<?xml version="1.0" encoding="utf-8"?><PlugIn><ClassID>S_PlugIn</ClassID><ClassVersion>2</ClassVersion><m_name/><m_Path/><m_Text>csix MCP</m_Text><m_found>true</m_found><m_Info/><m_Hide>false</m_Hide></PlugIn>'
        $record.SelectSingleNode('/PlugIn/m_name').InnerText = $Name
        $existing = $list.DocumentElement.AppendChild($list.CreateElement('string'))
    }
    $pathNode = $record.SelectSingleNode('/PlugIn/m_Path')
    if ($pathNode.InnerText -ceq $Dll) { return $Text }
    $pathNode.InnerText = $Dll
    $existing.InnerText = [string][char]0xFEFF + $record.OuterXml
    $nodes[0].InnerText = $list.OuterXml
    # Keep all bytes outside the plugin list, including unrelated preferences.
    $block = $blocks[0]
    return $Text.Remove($block.Index, $block.Length).Insert($block.Index, $nodes[0].OuterXml)
}

function Register-CsiPlugin([string]$App, [int]$Major) {
    $name = "$App.Plugin"
    $dll = Join-Path $PSScriptRoot "$name\$name.dll"
    if (![IO.File]::Exists($dll)) {
        $dll = Join-Path $PSScriptRoot "$name\bin\Release\net8.0-windows\$name.dll"
    }
    $file = Join-Path $env:LOCALAPPDATA "Computers and Structures\$App $Major\${App}v$Major.settings"
    if (![IO.File]::Exists($file)) {
        Write-Host "Skipped $App $Major plugin (no user settings). Open and close the application once, then rerun setup."
        return
    }
    if (![IO.File]::Exists($dll)) { throw "Missing $name.dll. Extract the full ZIP or build $name." }
    if ([Reflection.AssemblyName]::GetAssemblyName($dll).Name -cne $name) { throw "Unexpected assembly in $dll." }
    if (Get-Process -Name $App -ErrorAction SilentlyContinue) { throw "Close $App before registering its plugin." }
    $bytes = [IO.File]::ReadAllBytes($file)
    $text = $utf8.GetString($bytes)
    $updated = Update-PluginList $text $name $dll
    if ($text -ceq $updated) { Write-Host "Already registered: $name"; return }
    if ((Update-PluginList $updated $name $dll) -cne $updated) { throw "Cannot validate $name registration." }
    if (!$PSCmdlet.ShouldProcess($file, "Register $dll")) { return }
    $tmp = Join-Path (Split-Path -Parent $file) ([IO.Path]::GetRandomFileName())
    try {
        [IO.File]::WriteAllText($tmp, $updated, $utf8)
        if ((Get-Process -Name $App -ErrorAction SilentlyContinue) -or
            !$text.Equals($utf8.GetString([IO.File]::ReadAllBytes($file)))) {
            throw "$App settings changed or the application opened. Close it and retry."
        }
        [IO.File]::Replace($tmp, $file, "$file.csix.bak")
        Write-Host "Registered $name in $file"
    } finally {
        if ([IO.File]::Exists($tmp)) { [IO.File]::Delete($tmp) }
    }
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
if (!$SkipPlugins) {
    foreach ($p in $products) {
        try {
            switch ($p) {
                'csibridge' { Register-CsiPlugin CSiBridge 27 }
                'sap2000'   { Register-CsiPlugin SAP2000 27 }
                'etabs'     { Register-CsiPlugin ETABS 22 }
            }
        } catch {
            Write-Warning "Skipped $p plugin. $($_.Exception.Message) COM remains available."
        }
    }
}
if (!$WhatIfPreference) { Write-Host 'Restart the configured clients. Launch csix MCP from the CSI Tools menu to use a registered plugin.' }
