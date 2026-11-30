# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
#
# Opens a project in the editor with this module loaded. Writes UserSettings/MCP.config (a copy of gameconfig.json with
# the module added under the editor) on every launch; gameconfig.json itself isn't changed.
#   run.ps1 -Project <folder> [-Renderer <module>] [-WriteOnly] [other xge arguments]
param(
    [Parameter(Mandatory = $true)] [string] $Project,
    [string] $Renderer,
    [switch] $WriteOnly,
    [Parameter(ValueFromRemainingArguments = $true)] [string[]] $Arguments
)
. (Join-Path $PSScriptRoot 'common.ps1')

$root = Get-ProjectRoot $Project
Assert-Ignored $root
$bin = (Resolve-Path (Join-Path $PSScriptRoot '..\..\gameroot\bin')).ProviderPath
foreach ($file in 'xge.exe', 'xgMCP.CoreCLR.dll', 'xgMCP.Native.dll') {
    if (-not (Test-Path -LiteralPath (Join-Path $bin $file))) { throw "$bin has no $file. Build XGE.slnx first." }
}
$config = Read-JSON (Join-Path $bin 'gameconfig.json')

function Add-Module($modules) {
    foreach ($entry in @($modules.PSObject.Properties)) {
        if ($entry.Name -eq 'editor') {
            if ($entry.Value -is [string]) {
                $path = $entry.Value
                $editor = New-Object PSObject
                Set-Member $editor 'path' $path
                $entry.Value = $editor
            }
            if (-not $entry.Value.children) { Set-Member $entry.Value 'children' (New-Object PSObject) }
            Set-Member $entry.Value.children 'mcp' 'xgMCP.CoreCLR.dll'
            return $true
        }
        if ($entry.Value -isnot [string] -and $entry.Value.children -and (Add-Module $entry.Value.children)) { return $true }
    }
    return $false
}

if (-not (Add-Module $config.ScriptModules)) { throw 'gameconfig.json has no module with the id editor.' }
if ($config.EngineConfig -and $config.EngineConfig.PSObject.Properties['ProjectPath']) { $config.EngineConfig.PSObject.Properties.Remove('ProjectPath') }
if ($Renderer) { Set-Member $config.EngineConfig 'RendererModule' $Renderer }
$path = Join-Path $root 'UserSettings\MCP.config'
Write-JSON $path $config
if ($WriteOnly) { return $path }

$list = @('--config', "`"$path`"", '--project', "`"$root`"") + @($Arguments | Where-Object { $_ })
Start-Process -FilePath (Join-Path $bin 'xge.exe') -ArgumentList $list -WorkingDirectory $bin
