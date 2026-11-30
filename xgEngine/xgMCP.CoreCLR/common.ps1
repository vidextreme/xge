# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
# Shared by run.ps1, connect.ps1 and headers.ps1 (Windows PowerShell 5.1 and later).

$ErrorActionPreference = 'Stop'

function Get-ProjectRoot([string] $project) {
    $root = (Resolve-Path -LiteralPath $project).ProviderPath.TrimEnd('\')
    if (@(Get-ChildItem -LiteralPath $root -Filter *.xgproject -File).Count -eq 0) {
        throw "$root has no .xgproject file."
    }
    return $root
}

# Access tokens live in UserSettings, so nothing is written there unless git ignores it.
function Assert-Ignored([string] $root) {
    $file = Join-Path $root '.gitignore'
    $ignored = $false
    if (Test-Path -LiteralPath $file) {
        foreach ($raw in [IO.File]::ReadAllLines($file)) {
            $line = $raw.Trim()
            if ($line -match '^!/?UserSettings') { $ignored = $false }
            elseif ($line.Trim('/') -in 'UserSettings', 'UserSettings/*', 'UserSettings/**') { $ignored = $true }
        }
    }
    if (-not $ignored) {
        throw "$file doesn't list UserSettings/, where access tokens are kept. Add that line first."
    }
}

function Get-Owner {
    $sha = [Security.Cryptography.SHA256]::Create()
    $text = "$([Environment]::MachineName)|$([Environment]::UserName)".ToLowerInvariant()
    return (($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($text)) | ForEach-Object { $_.ToString('x2') }) -join '')
}

function New-Token {
    $bytes = New-Object byte[] 32
    $random = [Security.Cryptography.RandomNumberGenerator]::Create()
    $random.GetBytes($bytes)
    return (($bytes | ForEach-Object { $_.ToString('x2') }) -join '')
}

function ConvertTo-JSONString([string] $text) {
    $out = New-Object Text.StringBuilder
    [void] $out.Append('"')
    foreach ($c in $text.ToCharArray()) {
        $code = [int] $c
        if ($c -eq '"' -or $c -eq '\') { [void] $out.Append('\').Append($c) }
        elseif ($code -lt 32) { [void] $out.Append('\u' + $code.ToString('x4')) }
        else { [void] $out.Append($c) }
    }
    return $out.Append('"').ToString()
}

# The project's JSON style: two spaces, one key per line, CRLF.
function Format-JSON($value, [string] $indent = '') {
    $next = $indent + '  '
    if ($null -eq $value) { return 'null' }
    if ($value -is [string]) { return ConvertTo-JSONString $value }
    if ($value -is [bool]) { if ($value) { return 'true' } else { return 'false' } }
    if ($value -is [Collections.IList]) {
        if ($value.Count -eq 0) { return '[]' }
        $items = foreach ($item in $value) { $next + (Format-JSON $item $next) }
        return "[`r`n" + (@($items) -join ",`r`n") + "`r`n$indent]"
    }
    if ($value -is [Management.Automation.PSCustomObject]) {
        $members = foreach ($p in $value.PSObject.Properties) { $next + (ConvertTo-JSONString $p.Name) + ': ' + (Format-JSON $p.Value $next) }
        if (@($members).Count -eq 0) { return '{}' }
        return "{`r`n" + (@($members) -join ",`r`n") + "`r`n$indent}"
    }
    return [Convert]::ToString($value, [Globalization.CultureInfo]::InvariantCulture)
}

function Read-JSON([string] $path) {
    try {
        $value = [IO.File]::ReadAllText($path) | ConvertFrom-Json
    }
    catch {
        throw "$path can't be read and was left as it is: $($_.Exception.Message)"
    }
    if ($value -isnot [Management.Automation.PSCustomObject]) { throw "$path isn't a JSON object. It was left as it is." }
    return $value
}

# Replaces the file in one step, so a reader never sees half of it.
function Write-JSON([string] $path, $value) {
    [void] [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
    $temp = "$path.new"
    [IO.File]::WriteAllText($temp, (Format-JSON $value) + "`r`n", (New-Object Text.UTF8Encoding $false))
    if (Test-Path -LiteralPath $path) { [IO.File]::Replace($temp, $path, [NullString]::Value) } else { [IO.File]::Move($temp, $path) }
}

function Set-Member($object, [string] $name, $value) {
    $object | Add-Member -NotePropertyName $name -NotePropertyValue $value -Force
}

# Below the range the system hands out for outgoing connections (49152 and up), so the port stays available.
function Get-FreePort {
    $random = New-Object Random
    for ($i = 0; $i -lt 200; $i++) {
        $port = $random.Next(47000, 49000)
        $listener = New-Object Net.Sockets.TcpListener ([Net.IPAddress]::Loopback), $port
        try {
            $listener.Start()
            $listener.Stop()
            return $port
        }
        catch [Net.Sockets.SocketException] { }
    }
    throw 'No free port was found between 47000 and 48999.'
}
