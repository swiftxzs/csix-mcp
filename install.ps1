# .\install.ps1 -Client codex,claude-code -Product all -Profile full -WhatIf
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [Parameter(Mandatory = $true, ParameterSetName = 'Clients')]
    [string[]]$Client,
    [Parameter(Mandatory = $true, ParameterSetName = 'Plugins')]
    [switch]$PluginsOnly,
    [switch]$UnhidePlugins,
    [string[]]$Product = @('csibridge'),
    [ValidateSet('minimal', 'compact', 'modeling', 'analysis', 'results', 'advanced', 'full')]
    [string]$Profile = 'minimal',
    [switch]$ReadOnly,
    [switch]$NoToast,
    [Parameter(ParameterSetName = 'Clients')]
    [switch]$SkipPlugins,
    [Parameter(ParameterSetName = 'Clients')]
    [switch]$BridgeLongRun,
    [Parameter(ParameterSetName = 'Clients')]
    [switch]$Unified,
    [switch]$PruneOldVersions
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
    cursor = Join-Path $env:USERPROFILE '.cursor\mcp.json'
    vscode = Join-Path $env:APPDATA 'Code\User\mcp.json'
}
$clients = if ($PluginsOnly) { @() } else { @($Client -split ',' | ForEach-Object { $_.Trim().ToLowerInvariant() } | Select-Object -Unique) }
foreach ($c in $clients) {
    if (!$paths.ContainsKey($c)) { throw "Unknown client '$c'. Use codex, claude-code, claude, antigravity, cursor or vscode." }
}
$allProducts = 'csibridge','sap2000','etabs'
$products = @($Product -split ',' | ForEach-Object { $_.Trim().ToLowerInvariant() } | Select-Object -Unique)
foreach ($p in $products) {
    if ($p -ne 'all' -and $p -notin $allProducts) { throw "Unknown product '$p'." }
}
if ('all' -in $products) { $products = $allProducts }
$clientProducts = if ($Unified) { @('all') } else { $products }
if ($BridgeLongRun -and ('csibridge' -in $products -or $Unified)) {
    Write-Warning 'Long-run mode treats 300s gateway and 600s client values as installer defaults, even if explicitly set. Review custom settings before applying.'
}

$profileSpecified = $PSBoundParameters.ContainsKey('Profile')
function Get-GatewayArguments([string]$Target, [string[]]$Previous) {
    $long = $BridgeLongRun -and ($Target -eq 'csibridge' -or $Target -eq 'all')
    $deadline = if ($long) { '1800' } else { '300' }
    if ($long -and $Previous.Count) {
        $values = @($Previous)
        $productIndex = [array]::IndexOf($values,'--product')
        if ($productIndex -lt 0 -or $productIndex -ne [array]::LastIndexOf($values,'--product') -or $values[$productIndex+1] -ne $Target) {
            throw 'Cannot safely merge CSiBridge arguments. Check --product before using -BridgeLongRun.'
        }
        foreach ($flag in '--profile','--tool-timeout-sec') {
            $index = [array]::IndexOf($values,$flag)
            if ($index -ne [array]::LastIndexOf($values,$flag) -or $index -eq ($values.Count-1)) {
                throw "Ambiguous $flag in existing CSiBridge arguments."
            }
            if ($flag -eq '--profile') {
                if (!$profileSpecified) { continue }
                $value = $Profile.ToLowerInvariant()
            } else {
                $value = $deadline
                if ($index -ge 0 -and $values[$index+1] -notin '300','1800') {
                    Write-Warning 'Keeping custom gateway deadline. Check the client limit before running batches.'
                    continue
                }
            }
            if ($index -lt 0) { $values += @($flag,$value) } else { $values[$index+1] = $value }
        }
        if ($ReadOnly -and $values -notcontains '--read-only') { $values += '--read-only' }
        if ($NoToast -and $values -notcontains '--no-toast') { $values += '--no-toast' }
        return $values
    }
    '--product', $Target, '--profile', $Profile.ToLowerInvariant(), '--tool-timeout-sec', $deadline
    if ($ReadOnly) { '--read-only' }
    if ($NoToast) { '--no-toast' }
}

function Update-CodexConfig([string]$Text) {
    $nl = if ($Text.Contains("`r`n")) { "`r`n" } else { "`n" }
    # JSON double-quoted paths also escape Windows backslashes correctly in TOML.
    $command = 'command = ' + (ConvertTo-Json -InputObject $exe -Compress)
    foreach ($p in $clientProducts) {
        $long = $BridgeLongRun -and ($p -eq 'csibridge' -or $p -eq 'all')
        $limit = if ($long) { 2100 } else { 600 }
        $arguments = 'args = ' + (ConvertTo-Json -InputObject @(Get-GatewayArguments $p) -Compress)
        # Stop at the next table, including nested server settings such as .env.
        $pattern = '(?ms)^[ \t]*\[\s*mcp_servers\s*\.\s*["'']?csix?-' + $p +
            '["'']?\s*\][ \t]*(?:#[^\r\n]*)?\r?$(?<body>.*?)(?=^[ \t]*\[\[?[ \t]*[\w"''-]+[^\r\n]*\][ \t]*(?:#[^\r\n]*)?\r?$|\z)'
        $sections = [regex]::Matches($Text, $pattern)
        if ($sections.Count -gt 1) { throw "Multiple Codex entries for $p. Consolidate them before installing." }
        if (!$sections.Count) {
            if ($Text.Length) { $Text = $Text.TrimEnd() + $nl + $nl }
            $Text += @("[mcp_servers.csi-$p]", $command, $arguments, 'startup_timeout_sec = 30',
                "tool_timeout_sec = $limit", '') -join $nl
            continue
        }
        $body = $sections[0].Groups['body']
        if ($body.Value -match '(?m)^\s*url\s*=') { throw "Codex entry for $p uses a URL." }
        $updated = $body.Value
        if ($long) {
            $setting = [regex]::Match($updated, '(?m)^[ \t]*tool_timeout_sec[ \t]*=[ \t]*([^\s#]+)')
            if (!$setting.Success -and $updated -match '(?m)^[ \t]*["'']tool_timeout_sec["'']\s*=') {
                throw 'Use an unquoted tool_timeout_sec key before applying -BridgeLongRun.'
            }
            if (!$setting.Success) { $updated = $nl + 'tool_timeout_sec = 2100' + $updated }
            elseif ($setting.Groups[1].Value -eq '600') {
                $updated = $updated.Remove($setting.Groups[1].Index,3).Insert($setting.Groups[1].Index,'2100')
            } elseif ($setting.Groups[1].Value -ne '2100') { Write-Warning 'Keeping custom Codex timeout. Check it against the gateway deadline.' }
        }
        foreach ($field in 'command','args') {
            $line = if ($field -eq 'command') { $command } else { $arguments }
            $value = if ($field -eq 'command') { '[^\r\n]+' } else { '\[[^\]]*\][ \t]*(?:#[^\r\n]*)?' }
            $match = [regex]::Match($updated, '(?m)^[ \t]*' + $field + '[ \t]*=[ \t]*' + $value + '(?=\r?$)')
            if ($match.Success) {
                if ($long -and $field -eq 'args') {
                    # Installer arrays use JSON-compatible TOML. Fail safely on unsupported syntax.
                    $array = $match.Value.Substring($match.Value.IndexOf('['))
                    $previous = @((ConvertFrom-Json -InputObject $array.Substring(0,$array.LastIndexOf(']')+1)))
                    $line = 'args = ' + (ConvertTo-Json -InputObject @(Get-GatewayArguments $p $previous) -Compress)
                }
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
    $rootKey = if ($ClientName -eq 'vscode') { 'servers' } else { 'mcpServers' }
    if (!$cfg.PSObject.Properties[$rootKey]) {
        $cfg | Add-Member -NotePropertyName $rootKey -NotePropertyValue ([pscustomobject]@{})
    }
    $servers = $cfg.$rootKey
    if ($servers -isnot [pscustomobject]) { throw "Expected $rootKey to be a JSON object." }
    foreach ($p in $clientProducts) {
        $names = @("csi-$p","csix-$p" | Where-Object { $servers.PSObject.Properties[$_] })
        if ($names.Count -gt 1) { throw "Multiple entries for $p. Consolidate them before installing." }
        $name = if ($names.Count) { $names[0] } elseif ($ClientName -eq 'claude-code') { "csi-$p" } else { "csix-$p" }
        if (!$names.Count) { $servers | Add-Member -NotePropertyName $name -NotePropertyValue ([pscustomobject]@{}) }
        $entry = $servers.$name
        if ($entry -isnot [pscustomobject] -or $entry.url) { throw "Expected a local stdio server for $name." }
        $entry | Add-Member -Force -NotePropertyName command -NotePropertyValue $exe
        $entry | Add-Member -Force -NotePropertyName args -NotePropertyValue @(Get-GatewayArguments $p $entry.args)
        if ($ClientName -in 'claude-code','vscode') { $entry | Add-Member -Force -NotePropertyName type -NotePropertyValue 'stdio' }
        if ($ClientName -eq 'antigravity') {
            $long = $BridgeLongRun -and ($p -eq 'csibridge' -or $p -eq 'all')
            if ($null -eq $entry.timeoutSeconds -or ($long -and $entry.timeoutSeconds -eq 600)) {
                $limit = if ($long) { 2100 } else { 600 }
                $entry | Add-Member -Force -NotePropertyName timeoutSeconds -NotePropertyValue $limit
            } elseif ($long -and $entry.timeoutSeconds -ne 2100) { Write-Warning 'Keeping custom Antigravity timeout. Check it against the gateway deadline.' }
        } elseif ($BridgeLongRun -and $p -eq 'csibridge') {
            Write-Warning "Client deadline unknown for $ClientName. Allow more time than the gateway deadline."
        }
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
    # ETABS 22 discards the v2 records used by SAP2000 and CSiBridge 27.
    $version = if ($Name -eq 'ETABS.Plugin') { '1' } else { '2' }
    $existing = $null
    foreach ($node in $list.SelectNodes('/ArrayOfString/string')) {
        $entry = Read-PluginXml $node.InnerText
        if ($entry.PlugIn.m_name -eq $Name) {
            if ($existing) { throw "Multiple registrations for $Name." }
            if ($entry.PlugIn.ClassID -ne 'S_PlugIn' -or ($entry.PlugIn.ClassVersion -ne '2' -and $entry.PlugIn.ClassVersion -ne $version) -or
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
    # Repair stale discovery flags after validating the DLL, including same-path reinstalls.
    $found = $record.SelectSingleNode('/PlugIn/m_found')
    $versionNode = $record.SelectSingleNode('/PlugIn/ClassVersion')
    $info = $record.SelectSingleNode('/PlugIn/m_Info')
    $needsInfo = $version -eq '1' -and $info -and !$info.InnerText
    $compact = $version -eq '1' -and !$nodes[0].InnerText.Contains([char]10)
    $hide = $record.SelectSingleNode('/PlugIn/m_Hide')
    $show = $UnhidePlugins -and (!$hide -or $hide.InnerText -cne 'false')
    if ($show) {
        if (!$hide) { $hide = $record.DocumentElement.AppendChild($record.CreateElement('m_Hide')) }
        $hide.InnerText = 'false'
    }
    if (!$show -and !$compact -and $pathNode.InnerText -ceq $Dll -and $found -and $found.InnerText -ceq 'true' -and
        $versionNode.InnerText -eq $version -and !$needsInfo) { return $Text }
    $versionNode.InnerText = $version
    if ($needsInfo) { $info.InnerText = 'ETABS MCP in-process host for csix (local named pipe)' }
    if (!$found) {
        $found = $record.DocumentElement.AppendChild($record.CreateElement('m_found'))
    }
    $found.InnerText = 'true'
    $pathNode.InnerText = $Dll
    $existing.InnerText = [string][char]0xFEFF + $record.OuterXml
    # Match CSI's indented UTF-16 string serialization inside the outer UTF-8 file.
    $writer = [IO.StringWriter]::new()
    try {
        $list.Save($writer)
        $nodes[0].InnerText = $writer.ToString()
    } finally { $writer.Dispose() }
    # Keep all bytes outside the plugin list, including unrelated preferences.
    $block = $blocks[0]
    return $Text.Remove($block.Index, $block.Length).Insert($block.Index, $nodes[0].OuterXml)
}

function Get-PluginSettingsFiles([string]$App) {
    $root = Join-Path $env:LOCALAPPDATA 'Computers and Structures'
    if (!(Test-Path -LiteralPath $root -PathType Container)) { return @() }
    $pattern = "^$([regex]::Escape($App)) (\d+)$"
    $found = foreach ($dir in Get-ChildItem -LiteralPath $root -Directory) {
        if ($dir.Name -match $pattern) {
            $major = [int]$Matches[1]
            $file = Join-Path $dir.FullName "${App}v$major.settings"
            if ([IO.File]::Exists($file)) {
                [pscustomobject]@{ Major = $major; Path = $file }
            }
        }
    }
    return @($found | Sort-Object Major -Descending)
}

function Get-PluginChange([string]$App) {
    $name = "$App.Plugin"
    $dll = Join-Path $PSScriptRoot "$name\$name.dll"
    if (![IO.File]::Exists($dll)) {
        $dll = Join-Path $PSScriptRoot "$name\bin\Release\net8.0-windows\$name.dll"
    }
    $targets = @(Get-PluginSettingsFiles $App)
    if (!$targets.Count) {
        Write-Host "Skipped $App plugin (no user settings). Open and close the application once, then rerun setup."
        return
    }
    if (![IO.File]::Exists($dll)) { throw "Missing $name.dll. Extract the full ZIP or build $name." }
    if ([Reflection.AssemblyName]::GetAssemblyName($dll).Name -cne $name) { throw "Unexpected assembly in $dll." }
    if (Get-Process -Name $App -ErrorAction SilentlyContinue) { throw "Close $App before registering its plugin." }
    foreach ($target in $targets) {
        $file = $target.Path
        $bytes = [IO.File]::ReadAllBytes($file)
        $text = $utf8.GetString($bytes)
        $updated = Update-PluginList $text $name $dll
        if ($text -ceq $updated) { Write-Host "Already registered: $name ($($target.Major))"; continue }
        if ((Update-PluginList $updated $name $dll) -cne $updated) { throw "Cannot validate $name registration." }
        [pscustomobject]@{ Path = $file; Original = $bytes; New = $updated; App = $App; Action = "Register $dll" }
    }
}

function Test-FileContent([string]$Path, [byte[]]$Expected) {
    return [IO.File]::Exists($Path) -and
        [Convert]::ToBase64String([IO.File]::ReadAllBytes($Path)).Equals([Convert]::ToBase64String($Expected))
}

$utf8 = [Text.UTF8Encoding]::new($false, $true)
Write-Host "Using gateway: $exe"
# Validate every selected configuration before writing the first one.
$changes = foreach ($c in $clients) {
    $path = $paths[$c]
    $exists = [IO.File]::Exists($path)
    $original = $null
    if ($exists) { $original = [IO.File]::ReadAllBytes($path) }
    $old = if ($exists) { $utf8.GetString($original).TrimStart([char]0xFEFF) } else { '' }
    $new = if ($c -eq 'codex') { Update-CodexConfig $old } else { Update-JsonConfig $old $c }
    if ($old -ceq $new) { Write-Host "Already configured: $path"; continue }
    [pscustomobject]@{ Path = $path; Original = $original; New = $new; App = $null
        Action = "Configure $($products -join ', ') ($Profile)" }
}
$plugins = if (!$SkipPlugins) {
    foreach ($p in $products) {
        try {
            switch ($p) {
                'csibridge' { Get-PluginChange CSiBridge }
                'sap2000'   { Get-PluginChange SAP2000 }
                'etabs'     { Get-PluginChange ETABS }
            }
        } catch {
            if ($PluginsOnly) { throw }
            Write-Warning "Skipped $p plugin. $($_.Exception.Message) COM remains available."
        }
    }
}

# Journal only completed writes. Never roll back over a subsequent external edit.
$written = [Collections.Stack]::new()
try {
    foreach ($change in (@($changes) + @($plugins))) {
        if (!$change) { continue }
        $path = $change.Path
        if (!$PSCmdlet.ShouldProcess($path, $change.Action)) { continue }
        $dir = Split-Path -Parent $path
        [IO.Directory]::CreateDirectory($dir) | Out-Null
        $tmp = Join-Path $dir ([IO.Path]::GetRandomFileName())
        try {
            [IO.File]::WriteAllText($tmp, $change.New, $utf8)
            if ($change.App -and (Get-Process -Name $change.App -ErrorAction SilentlyContinue)) {
                throw "$($change.App) opened during installation. Close it and retry."
            }
            if ($null -ne $change.Original) {
                if (!(Test-FileContent $path $change.Original)) { throw "$path changed during installation. Retry." }
                [IO.File]::Replace($tmp, $path, "$path.csix.bak")
            } else {
                [IO.File]::Move($tmp, $path)
            }
            $written.Push($change)
            Write-Host "Updated $path"
        } finally {
            if ([IO.File]::Exists($tmp)) { [IO.File]::Delete($tmp) }
        }
    }
} catch {
    $failure = $_
    while ($written.Count) {
        $change = $written.Pop()
        $path = $change.Path
        try {
            if (!(Test-FileContent $path ($utf8.GetBytes($change.New)))) { throw 'File changed externally' }
            if ($change.App -and (Get-Process -Name $change.App -ErrorAction SilentlyContinue)) {
                throw 'Application is running'
            }
            if ($null -eq $change.Original) {
                [IO.File]::Delete($path)
            } else {
                $backup = "$path.csix.bak"
                if (!(Test-FileContent $backup $change.Original)) { throw 'Backup changed' }
                $discard = Join-Path (Split-Path -Parent $path) ([IO.Path]::GetRandomFileName())
                [IO.File]::Replace($backup, $path, $discard)
                [IO.File]::Delete($discard)
            }
            Write-Host "Rolled back $path"
        } catch {
            Write-Warning "Could not roll back $path. $($_.Exception.Message)"
        }
    }
    throw $failure
}
if ($PruneOldVersions) {
    $currentName = Split-Path -Leaf $PSScriptRoot
    $parentDir = Split-Path -Parent $PSScriptRoot
    if ($currentName -match '^v\d+\.\d+\.\d+$' -and $parentDir -and (Test-Path -LiteralPath $parentDir -PathType Container)) {
        $inUse = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($cfgPath in $paths.Values) {
            if ([IO.File]::Exists($cfgPath)) {
                $raw = [IO.File]::ReadAllText($cfgPath, $utf8)
                foreach ($m in [regex]::Matches($raw, 'v\d+\.\d+\.\d+')) { $null = $inUse.Add($m.Value) }
            }
        }
        foreach ($app in 'CSiBridge','SAP2000','ETABS') {
            foreach ($sf in Get-PluginSettingsFiles $app) {
                $raw = [IO.File]::ReadAllText($sf.Path, $utf8)
                foreach ($m in [regex]::Matches($raw, 'v\d+\.\d+\.\d+')) { $null = $inUse.Add($m.Value) }
            }
        }
        foreach ($proc in Get-Process -Name 'csix' -ErrorAction SilentlyContinue) {
            try {
                $procPath = $proc.MainModule.FileName
                if ($procPath -match '(v\d+\.\d+\.\d+)[\\/]') { $null = $inUse.Add($Matches[1]) }
            } catch {}
        }
        foreach ($dir in Get-ChildItem -LiteralPath $parentDir -Directory) {
            if ($dir.Name -notmatch '^v\d+\.\d+\.\d+$') { continue }
            if ($dir.Name -ieq $currentName -or $inUse.Contains($dir.Name)) { continue }
            if ($PSCmdlet.ShouldProcess($dir.FullName, 'Remove unused older csix version')) {
                Remove-Item -LiteralPath $dir.FullName -Recurse -Force
                Write-Host "Pruned old version: $($dir.FullName)"
            }
        }
    }
}
if (!$WhatIfPreference) { Write-Host 'Restart the configured clients. Launch csix MCP from the CSI Tools menu to use a registered plugin.' }
