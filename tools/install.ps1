# Deploys MegabonkVR build output + OpenXR native bits into the game directory.
param(
    [string]$GameDir = "D:\SteamLibrary\steamapps\common\Megabonk"
)
$ErrorActionPreference = "Stop"
$repo = Split-Path $PSScriptRoot -Parent

$pluginOut = Join-Path $repo "src\MegabonkVR\bin\Debug\MegabonkVR.dll"
if (-not (Test-Path $pluginOut)) { throw "Build output not found: $pluginOut (run 'dotnet build' first)" }

$pluginDir = Join-Path $GameDir "BepInEx\plugins\MegabonkVR"
New-Item -ItemType Directory -Force $pluginDir | Out-Null
Copy-Item $pluginOut $pluginDir -Force

# Native OpenXR plugin + subsystem manifest (needed at engine boot)
Copy-Item (Join-Path $repo "libs\native\openxr\UnityOpenXR.dll") (Join-Path $GameDir "Megabonk_Data\Plugins\x86_64\") -Force
Copy-Item (Join-Path $repo "libs\native\openxr\openxr_loader.dll") (Join-Path $GameDir "Megabonk_Data\Plugins\x86_64\") -Force
$subsysDir = Join-Path $GameDir "Megabonk_Data\UnitySubsystems\UnityOpenXR"
New-Item -ItemType Directory -Force $subsysDir | Out-Null
Copy-Item (Join-Path $repo "libs\native\openxr\UnitySubsystemsManifest.json") $subsysDir -Force

Write-Host "Deployed MegabonkVR to $pluginDir"
