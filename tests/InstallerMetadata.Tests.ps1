[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$passed = 0

function Check([bool]$Value, [string]$Name) {
    if (-not $Value) { throw "FAIL $Name" }
    $script:passed++
    Write-Host "PASS $Name"
}

$project = [xml][IO.File]::ReadAllText((Join-Path $repo 'gui\HNAUnlocker.csproj'))
$minimum = $project.SelectSingleNode('/Project/PropertyGroup/TargetPlatformMinVersion').InnerText
$setup = [IO.File]::ReadAllText((Join-Path $repo 'installer\HNAUnlocker.iss'))
$setupMinimum = [regex]::Match($setup, '(?m)^MinVersion=(10\.0\.\d+)\r?$').Groups[1].Value
Check ([version]$minimum -eq [version]'10.0.19045.0' -and
    ([version]$minimum).ToString(3) -ceq $setupMinimum) 'Installer and app both allow Windows 10 22H2'
Check ($setup -match '(?m)^OutputBaseFilename=HNAUnlocker-\{#AppVersion\}-win-x64-Setup\r?$' -and
    @([regex]::Matches($setup, '(?m)^OutputBaseFilename=')).Count -eq 1) 'Uses one canonical x64 installer for manual downloads and automatic updates'
Write-Host "Installer metadata tests: $passed passed, 0 failed."
