param(
    [string]$GameManagedDir = ""
)

$ErrorActionPreference = "Stop"

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "csc.exe nao encontrado em $csc"
}

if ([string]::IsNullOrWhiteSpace($GameManagedDir)) {
    $candidates = @(
        "D:\SteamLibrary\steamapps\common\ATOM RPG\AtomRPG_x64_Data\Managed",
        "C:\Program Files (x86)\Steam\steamapps\common\ATOM RPG\AtomRPG_x64_Data\Managed",
        "E:\SteamLibrary\steamapps\common\ATOM RPG\AtomRPG_x64_Data\Managed"
    )
    foreach ($c in $candidates) {
        if (Test-Path $c) {
            $GameManagedDir = $c
            break
        }
    }
}

if ([string]::IsNullOrWhiteSpace($GameManagedDir) -or -not (Test-Path $GameManagedDir)) {
    throw "Pasta Managed do ATOM RPG nao encontrada. Passe o caminho via: .\build.ps1 -GameManagedDir 'D:\...\AtomRPG_x64_Data\Managed'"
}

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$atomGameDll = Join-Path (Split-Path -Parent $scriptDir) "ref\AtomGame_live.dll"
if (-not (Test-Path $atomGameDll)) {
    $atomGameDll = Join-Path $GameManagedDir "AtomGame.dll"
}

$harmonyDll = Join-Path $scriptDir "Libs\0Harmony.dll"
if (-not (Test-Path $harmonyDll)) {
    throw "0Harmony.dll nao encontrado em $harmonyDll"
}

$releaseDir = Join-Path $scriptDir "Release"
$presetsDir = Join-Path $releaseDir "presets"
New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null
New-Item -ItemType Directory -Force -Path $presetsDir | Out-Null

$outDll = Join-Path $releaseDir "UniversalWeaponModFramework.dll"
$srcFiles = @(
    (Join-Path $scriptDir "Runtime\UniversalWeaponModConfig.cs"),
    (Join-Path $scriptDir "Runtime\UniversalWeaponModPatcher.cs"),
    (Join-Path $scriptDir "Runtime\UniversalWeaponModHarmony.cs"),
    (Join-Path $scriptDir "Runtime\ModEntryPoint.cs")
)

$refs = @(
    $atomGameDll,
    $harmonyDll,
    (Join-Path $GameManagedDir "netstandard.dll"),
    (Join-Path $GameManagedDir "UnityEngine.dll"),
    (Join-Path $GameManagedDir "UnityEngine.CoreModule.dll"),
    (Join-Path $GameManagedDir "UnityEngine.MathematicsModule.dll"),
    (Join-Path $GameManagedDir "UnityEngine.JSONSerializeModule.dll"),
    (Join-Path $GameManagedDir "UnityEngine.AssetBundleModule.dll")
) | Where-Object { Test-Path $_ }

$argsList = @("/target:library", "/optimize+", "/out:$outDll")
foreach ($r in $refs) {
    $argsList += "/r:$r"
}
# Embed 0Harmony.dll directly inside UniversalWeaponModFramework.dll so the mod deploys as 1 clean DLL.
$argsList += "/resource:$harmonyDll,UniversalWeaponModFramework.Embedded.0Harmony.dll"
$argsList += $srcFiles

Write-Host "Compilando $outDll usando $GameManagedDir ..."
& $csc @argsList
if ($LASTEXITCODE -ne 0) {
    throw "Falha na compilacao (codigo $LASTEXITCODE)"
}

$sampleConfig = Join-Path $releaseDir "weapon_mods_config.json"
if (-not (Test-Path $sampleConfig)) {
    $emptyJson = @"
{
    "SchemaVersion": 1,
    "PackName": "UniversalWeaponModConfig",
    "Weapons": []
}
"@
    [System.IO.File]::WriteAllText($sampleConfig, $emptyJson, [System.Text.Encoding]::UTF8)
}

Write-Host "Sucesso! Mod standalone gerado em: $outDll"
Get-Item $outDll | Select-Object Name, Length, LastWriteTime | Format-Table -AutoSize
