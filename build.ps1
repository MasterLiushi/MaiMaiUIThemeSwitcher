param(
    [string]$LibsDir = (Join-Path $PSScriptRoot "Libs"),
    [string]$MelonDir = "",
    [string]$ManagedDir = "",
    [string]$OutDir = (Join-Path $PSScriptRoot "bin\Release")
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($MelonDir)) { $MelonDir = $LibsDir }
if ([string]::IsNullOrWhiteSpace($ManagedDir)) { $ManagedDir = $LibsDir }

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "csc.exe not found at $csc"
}

$melonDll = Join-Path $MelonDir "MelonLoader.dll"
$harmonyDll = Join-Path $MelonDir "0Harmony.dll"
if (-not (Test-Path $melonDll)) { throw "MelonLoader.dll not found in $MelonDir (please copy required DLLs into Libs/)" }
if (-not (Test-Path $harmonyDll)) { throw "0Harmony.dll not found in $MelonDir (please copy required DLLs into Libs/)" }
if (-not (Test-Path (Join-Path $ManagedDir "Assembly-CSharp.dll"))) { throw "Assembly-CSharp.dll not found in $ManagedDir (please copy required DLLs into Libs/)" }

if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }
$outDll = Join-Path $OutDir "MaiMaiUIThemeSwitcher.dll"

$sources = @(
    (Join-Path $PSScriptRoot "MaiMaiUIThemeSwitcherMod.cs"),
    (Join-Path $PSScriptRoot "Config\TomlConfig.cs"),
    (Join-Path $PSScriptRoot "Assets\UnityAssetsReader.cs"),
    (Join-Path $PSScriptRoot "Assets\ThemeLayoutMetadata.cs"),
    (Join-Path $PSScriptRoot "Assets\VisualBundleBuilder.cs"),
    (Join-Path $PSScriptRoot "Assets\ThemeAssetPack.cs"),
    (Join-Path $PSScriptRoot "Runtime\UiSwapper.cs"),
    (Join-Path $PSScriptRoot "Runtime\VisualPrefabHydrator.cs"),
    (Join-Path $PSScriptRoot "Runtime\BackgroundSwapper.cs"),
    (Join-Path $PSScriptRoot "Runtime\AudioSwapper.cs"),
    (Join-Path $PSScriptRoot "Runtime\ThemeController.cs"),
    (Join-Path $PSScriptRoot "Patches\GameHooks.cs")
)

$refs = @(
    $melonDll,
    $harmonyDll,
    (Join-Path $ManagedDir "Assembly-CSharp.dll"),
    (Join-Path $ManagedDir "Assembly-CSharp-firstpass.dll"),
    (Join-Path $ManagedDir "UnityEngine.dll"),
    (Join-Path $ManagedDir "UnityEngine.CoreModule.dll"),
    (Join-Path $ManagedDir "UnityEngine.AnimationModule.dll"),
    (Join-Path $ManagedDir "UnityEngine.AssetBundleModule.dll"),
    (Join-Path $ManagedDir "UnityEngine.DirectorModule.dll"),
    (Join-Path $ManagedDir "UnityEngine.Timeline.dll"),
    (Join-Path $ManagedDir "UnityEngine.UI.dll"),
    (Join-Path $ManagedDir "UnityEngine.UIModule.dll")
)

$argsList = @(
    "/nologo",
    "/target:library",
    "/optimize+",
    "/warn:4",
    "/out:$outDll"
)
foreach ($r in $refs) { $argsList += "/reference:$r" }
foreach ($s in $sources) { $argsList += $s }

Write-Host "Compiling MaiMaiUIThemeSwitcher.dll..."
& $csc @argsList
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

Write-Host "Build succeeded: $outDll"
