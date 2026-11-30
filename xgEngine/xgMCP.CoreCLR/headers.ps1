# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
#
# Prints the request headers of a connection as JSON, for clients that run a command to get them.
#   headers.ps1 -Project <folder> -Connection <id>
param(
    [Parameter(Mandatory = $true)] [string] $Project,
    [Parameter(Mandatory = $true)] [string] $Connection
)
. (Join-Path $PSScriptRoot 'common.ps1')

$settings = Read-JSON (Join-Path (Get-ProjectRoot $Project) 'UserSettings\MCP.json')
$found = @($settings.connections | Where-Object { $_.id -eq $Connection })
if ($found.Count -ne 1) { throw "There is no connection $Connection." }
[Console]::Out.Write('{"Authorization":' + (ConvertTo-JSONString "Bearer $($found[0].token)") + '}')
