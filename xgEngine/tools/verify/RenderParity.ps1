# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
#
# Checks the render feature ABI across its three sides:
# - every XG_Render* export of xgScriptNative.dll is bound in xgSharedKit.Managed (LibraryImport EntryPoint), and
#   nothing managed binds an export that's gone;
# - the setup and command tables (XG_RenderSetupApi, XG_RenderCommandApi in xgRenderPass.h) have the same entries in
#   the same order in their managed mirrors (SetupApi, CommandApi), and the C++ wrapper (xgRenderPass.hpp) calls each;
# - every XG_Render* struct of xgRenderPass.h has an XG_RenderSizeOf case and a managed size for RenderLayout.Validate.
# Usage: powershell -File tools\verify\RenderParity.ps1 [-Dll ..\gameroot\bin\xgScriptNative.dll]
param([string]$Dll = "")

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path))
if (-not $Dll) { $Dll = Join-Path $root "..\gameroot\bin\xgScriptNative.dll" }

$installer = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"
$vs = & "$installer\vswhere.exe" -latest -property installationPath
$dumpbin = Get-ChildItem "$vs\VC\Tools\MSVC" -Recurse -Filter dumpbin.exe | Where-Object { $_.FullName -match "Hostx64\\x64" } | Select-Object -First 1
$exports = & $dumpbin.FullName /nologo /exports $Dll |
    Select-String -Pattern "^\s+\d+\s+[0-9A-F]+\s+[0-9A-F]+\s+(XG_Render\w+)" |
    ForEach-Object { $_.Matches[0].Groups[1].Value } | Sort-Object -Unique

$managedFiles = Get-ChildItem (Join-Path $root "xgSharedKit.Managed") -Filter *.cs
$managedSource = ($managedFiles | ForEach-Object { Get-Content $_.FullName -Raw }) -join "`n"
$managed = [regex]::Matches($managedSource, 'EntryPoint\s*=\s*"(XG_Render\w+)"') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique

$header = Get-Content (Join-Path $root "xgBase\public\xgRenderPass.h") -Raw
$wrapper = Get-Content (Join-Path $root "xgBase\public\xgRenderPass.hpp") -Raw
$featuresSource = Get-Content (Join-Path $root "xgSharedKit.Managed\RenderFeatures.cs") -Raw
$interop = Get-Content (Join-Path $root "xgScriptNative\interop\xgRenderInterop.cpp") -Raw

function Get-Body([string]$source, [string]$pattern) {
    $match = [regex]::Match($source, $pattern)
    if (-not $match.Success) { return $null }
    $start = $source.IndexOf("{", $match.Index)
    $depth = 0
    for ($i = $start; $i -lt $source.Length; $i++) {
        if ($source[$i] -eq "{") { $depth++ }
        elseif ($source[$i] -eq "}") { $depth--; if ($depth -eq 0) { return $source.Substring($start, $i - $start) } }
    }
    return $null
}

$problems = @()
$missingManaged = $exports | Where-Object { $managed -notcontains $_ }
$staleManaged = $managed | Where-Object { $exports -notcontains $_ }
if ($missingManaged) { $problems += "exported but not bound in xgSharedKit.Managed: $($missingManaged -join ', ')" }
if ($staleManaged) { $problems += "bound in xgSharedKit.Managed but not exported: $($staleManaged -join ', ')" }

$tableEntries = 0
foreach ($table in @(@{ Native = "XG_RenderSetupApi"; Managed = "SetupApi" }, @{ Native = "XG_RenderCommandApi"; Managed = "CommandApi" })) {
    $nativeBody = Get-Body $header "struct\s+$($table.Native)\s*\{"
    $managedBody = Get-Body $featuresSource "struct\s+$($table.Managed)\s*\{"
    if (-not $nativeBody -or -not $managedBody) { $problems += "$($table.Native): table not found"; continue }
    $nativeEntries = @([regex]::Matches($nativeBody, '\(\s*\*\s*(\w+)\s*\)') | ForEach-Object { $_.Groups[1].Value })
    $managedEntries = @([regex]::Matches($managedBody, 'delegate\*[^;]*>\s+(\w+)\s*;') | ForEach-Object { $_.Groups[1].Value })
    $tableEntries += $nativeEntries.Count
    if (($nativeEntries -join ",") -ne ($managedEntries -join ",")) {
        $problems += "$($table.Native) entries differ from managed $($table.Managed): native [$($nativeEntries -join ', ')], managed [$($managedEntries -join ', ')]"
    }
    $unwrapped = $nativeEntries | Where-Object { $wrapper -notmatch "(->|\.)$_\s*\(" }
    if ($unwrapped) { $problems += "$($table.Native) entries never called by xgRenderPass.hpp: $($unwrapped -join ', ')" }
}

$structs = @([regex]::Matches($header, '(?m)^\s*struct\s+(XG_Render\w+)\s*\r?\n\s*\{') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
$sized = @([regex]::Matches($interop, 'sizeof\((XG_Render\w+)\)') | ForEach-Object { $_.Groups[1].Value })
$managedSized = @([regex]::Matches($featuresSource, '"(XG_Render\w+)",\s*sizeof\(') | ForEach-Object { $_.Groups[1].Value })
$unsized = $structs | Where-Object { $sized -notcontains $_ }
$unchecked = $structs | Where-Object { $managedSized -notcontains $_ }
if ($unsized) { $problems += "structs without an XG_RenderSizeOf case: $($unsized -join ', ')" }
if ($unchecked) { $problems += "structs without a managed size in RenderFeatures.ManagedSizes: $($unchecked -join ', ')" }

"exports: $($exports.Count), managed bindings: $($managed.Count), table entries: $tableEntries, ABI structs: $($structs.Count)"
if ($problems) { $problems; exit 1 }
"parity OK"
