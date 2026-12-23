param(
    [string]$WorkspaceFolder,
    [string]$GameRoot = "D:\OtherGames\SPT5.0.X\SPT-5.0.X"
)

$ErrorActionPreference = "Stop"

$refDir = Join-Path $WorkspaceFolder "Ref"
if (-not (Test-Path $refDir)) {
    New-Item -ItemType Directory -Path $refDir -Force | Out-Null
}

# SPT 5.0 后 BepInEx/Unity/游戏/SPTushonka 程序集统一改走 NuGet（见 nuget.config 与各 csproj），
# Ref 只保留各插件仍在引用的少量程序集：
#   - ConfigurationManager：来自 SPT 自带插件目录；
#   - UnityEngine.AudioModule??? BepInEx\interop?Assistant ????
#   - Fika.Core：来自 Fika 插件目录（MCS Fika 联机适配使用）；
#   - DrakiaXYZ-BigBrain：第三方依赖，保持手工放于 Ref。
$fileRelativePaths = @(
    "BepInEx\plugins\sptushonka\ConfigurationManager\ConfigurationManager.dll",
    "BepInEx\plugins\sptushonka\ConfigurationManager\ConfigurationManager.xml",
    "BepInEx\interop\UnityEngine.AudioModule.dll",
    "BepInEx\plugins\Fika\Fika.Core.dll"
)

$copiedCount = 0
$missingFiles = @()

foreach ($relativePath in $fileRelativePaths) {
    $fullPath = Join-Path $GameRoot $relativePath
    if (Test-Path $fullPath) {
        Copy-Item $fullPath $refDir -Force
        Write-Host "Copied: $relativePath"
        $copiedCount++
    } else {
        Write-Host "Warning: $relativePath not found"
        $missingFiles += $relativePath
    }
}

Write-Host "`nCopy complete: $copiedCount/$($fileRelativePaths.Count) files copied to $refDir"

if ($missingFiles.Count -gt 0) {
    Write-Host "`nMissing files:" -ForegroundColor Yellow
    $missingFiles | ForEach-Object { Write-Host "  - $_" -ForegroundColor Yellow }
}
