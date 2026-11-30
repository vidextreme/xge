# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
#
# Adds a connection to the project's UserSettings/MCP.json and prints its id and address, never its token.
#   connect.ps1 -Project <folder> -Name <name> [-Profile "Read Only" | "Ask First" | "Editor"]
param(
    [Parameter(Mandatory = $true)] [string] $Project,
    [Parameter(Mandatory = $true)] [string] $Name,
    [string] $Profile = 'Ask First'
)
. (Join-Path $PSScriptRoot 'common.ps1')

$root = Get-ProjectRoot $Project
Assert-Ignored $root
$Name = $Name.Trim()
if ($Name.Length -eq 0) { throw 'Enter a name.' }
$file = Join-Path $root 'UserSettings\MCP.json'
$settings = if (Test-Path -LiteralPath $file) { Read-JSON $file } else { New-Object PSObject }

if ($settings.owner -and $settings.owner -ne (Get-Owner)) {
    throw "$file was made on another machine or by another user. Open the project once with the module loaded to reset it, or delete the file."
}
if (-not $settings.version) { Set-Member $settings 'version' 1 }
if (-not $settings.owner) { Set-Member $settings 'owner' (Get-Owner) }
if (-not $settings.port) { Set-Member $settings 'port' (Get-FreePort) }
$connections = @($settings.connections | Where-Object { $_ })
if ($connections | Where-Object { $_.name -eq $Name }) { throw "A connection named $Name already exists." }

$known = @('Read Only', 'Ask First', 'Editor') + @($settings.profiles | Where-Object { $_ } | ForEach-Object { $_.name })
if ($known -notcontains $Profile) { throw "Unknown profile $Profile. Expected: $($known -join ', ')." }

$id = [Guid]::NewGuid().ToString('N').Substring(0, 12)
$connection = New-Object PSObject
Set-Member $connection 'id' $id
Set-Member $connection 'name' $Name
Set-Member $connection 'autoConnect' $true
Set-Member $connection 'profile' $Profile
Set-Member $connection 'token' (New-Token)
Set-Member $connection 'created' ([DateTime]::UtcNow.ToString('s') + 'Z')
Set-Member $settings 'connections' ([object[]] ($connections + $connection))
Write-JSON $file $settings

"Added $Name"
"Id: $id"
"Address: http://127.0.0.1:$($settings.port)/mcp"
