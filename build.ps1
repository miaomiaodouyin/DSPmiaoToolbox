# 编译 DSPMiaoToolbox（四合一合并模组）。离线：Roslyn csc + 本机游戏程序集 + BepInEx 核心。
# 用法：
#   powershell -ExecutionPolicy Bypass -File build.ps1 -Deploy      # 另部署到 r2modman 指定档案
param(
    [string]$GameDir = "E:\SteamLibrary\steamapps\common\Dyson Sphere Program",
    [string]$BepInExCore = "",
    [string]$OutDir = "",
    [string]$Root = "",
    [switch]$Deploy,
    [string]$ProfilePlugins = "",
    # SimHook 本地仿真构建：把 simhook\ 里的测试钩子（PetTestHook 等）编进 DSPMiaoToolbox-sim.dll，
    # 仅供仿真器 invoke 验证（harness PetCubeInfo/PetCubeShot 多角度截图），不打包 zip、不上架 Thunderstore
    [switch]$SimHook
)

$ErrorActionPreference = "Stop"

if (-not $Root) { $Root = if ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).Path } }
if (-not $OutDir) { $OutDir = Join-Path $Root "dist" }

function Find-GameDir {
    param([string]$Explicit)
    $cands = @()
    if ($Explicit) { $cands += $Explicit }
    $cands += @(
        'E:\SteamLibrary\steamapps\common\Dyson Sphere Program',
        'E:\Steam\steamapps\common\Dyson Sphere Program',
        'D:\Steam\steamapps\common\Dyson Sphere Program',
        'C:\Program Files (x86)\Steam\steamapps\common\Dyson Sphere Program',
        'G:\Steam\steamapps\common\Dyson Sphere Program'
    )
    foreach ($c in $cands) {
        # 必须有 InputLegacyModule（KeyCode / Input 类所在，旧版游戏无此模块）
        if ($c -and (Test-Path -LiteralPath (Join-Path $c 'DSPGAME_Data\Managed\UnityEngine.InputLegacyModule.dll'))) { return $c }
    }
    throw "Game folder (with UnityEngine.InputLegacyModule.dll) not found. Pass -GameDir."
}

function Find-BepInExCore {
    param([string]$Game, [string]$Explicit)
    $cands = @()
    if ($Explicit) { $cands += $Explicit }
    $r2 = Join-Path $env:APPDATA 'r2modmanPlus-local\DysonSphereProgram\profiles'
    if (Test-Path -LiteralPath $r2) {
        $cands += (Get-ChildItem -LiteralPath $r2 -Directory | ForEach-Object { Join-Path $_.FullName 'BepInEx\core' })
    }
    $cands += (Join-Path $Game 'BepInEx\core')
    foreach ($c in $cands) {
        if ($c -and (Test-Path -LiteralPath (Join-Path $c '0Harmony.dll'))) { return $c }
    }
    throw 'BepInEx core (0Harmony.dll) not found. Pass -BepInExCore.'
}

$game = Find-GameDir -Explicit $GameDir
$core = Find-BepInExCore -Game $game -Explicit $BepInExCore
$md = Join-Path $game 'DSPGAME_Data\Managed'

# 编译器优先工作区自包含便携 SDK（模组工具\dotnet-sdk-8），系统 dotnet 兜底
$toolsRoot = Join-Path (Split-Path $Root -Parent) '模组工具'
$portableSdk = Join-Path $toolsRoot 'dotnet-sdk-8'
$portableDotnet = Join-Path $portableSdk 'dotnet.exe'
$dotnetExe = "dotnet"
if (Test-Path -LiteralPath $portableDotnet) { $dotnetExe = $portableDotnet }

$csc = $null
if (Test-Path -LiteralPath $portableSdk) {
    $csc = Get-ChildItem (Join-Path $portableSdk 'sdk') -Directory -ErrorAction SilentlyContinue |
           Sort-Object { [version]$_.Name } -Descending |
           ForEach-Object { Join-Path $_.FullName 'Roslyn\bincore\csc.dll' } |
           Where-Object { Test-Path -LiteralPath $_ } |
           Select-Object -First 1
}
if (-not $csc) {
    $csc = Get-ChildItem "C:\Program Files\dotnet\sdk" -Directory -ErrorAction SilentlyContinue |
           Sort-Object { [version]$_.Name } -Descending |
           ForEach-Object { Join-Path $_.FullName 'Roslyn\bincore\csc.dll' } |
           Where-Object { Test-Path -LiteralPath $_ } |
           Select-Object -First 1
}
if (-not $csc) { throw "找不到 Roslyn 编译器 csc.dll（便携 SDK 或系统 .NET SDK 均未找到）" }

Write-Host "Game    : $game"
Write-Host "BepInEx : $core"
Write-Host "Roslyn  : $csc"

$refNames = @(
    'mscorlib.dll', 'netstandard.dll', 'System.dll', 'System.Core.dll',
    'Assembly-CSharp.dll',
    'UnityEngine.dll', 'UnityEngine.CoreModule.dll', 'UnityEngine.IMGUIModule.dll',
    'UnityEngine.InputLegacyModule.dll', 'UnityEngine.InputModule.dll',
    'UnityEngine.TextRenderingModule.dll', 'UnityEngine.PhysicsModule.dll',
    'UnityEngine.UI.dll',
    'UnityEngine.UIModule.dll',
    'UnityEngine.AnimationModule.dll',
    'UnityEngine.ScreenCaptureModule.dll'
    'UnityEngine.ImageConversionModule.dll'
)
$refs = @()
foreach ($n in $refNames) {
    $p = Join-Path $md $n
    if (Test-Path -LiteralPath $p) { $refs += ('-r:' + $p) } else { Write-Warning "missing game reference: $p" }
}
foreach ($n in @('BepInEx.dll', '0Harmony.dll', 'MonoMod.Utils.dll')) {
    $p = Join-Path $core $n
    if (Test-Path -LiteralPath $p) { $refs += ('-r:' + $p) }
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$outName = if ($SimHook) { "DSPMiaoToolbox-sim.dll" } else { "DSPMiaoToolbox.dll" }
$out = Join-Path $OutDir $outName
if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Force }

$sources = Get-ChildItem -LiteralPath (Join-Path $Root 'src') -Filter '*.cs' -Recurse | ForEach-Object { $_.FullName }
if ($SimHook) {
    $hookDir = Join-Path $Root 'simhook'
    if (-not (Test-Path -LiteralPath $hookDir)) { throw "SimHook requested but simhook\ not found: $hookDir" }
    $sources += Get-ChildItem -LiteralPath $hookDir -Filter '*.cs' -Recurse | ForEach-Object { $_.FullName }
    Write-Host "SimHook : enabled (simhook\ included -> $outName, NOT packaged for Thunderstore)"
}

# ---- 版本号单一来源：manifest.json → 生成版本特性（UI 标题读程序集版本，永远与发布号同步）----
# 注意：本脚本直接调 csc 而非 MSBuild，csproj 的 <Version> 不会生效，必须在这里生成。
$manifestPathVer = Join-Path $Root "manifest.json"
$manifestForVer = Get-Content $manifestPathVer -Raw -Encoding UTF8 | ConvertFrom-Json
$verNo = [string]$manifestForVer.version_number
$verCs = Join-Path $OutDir "AssemblyVersion.g.cs"
$verNumeric = ($verNo -replace '[^0-9.]', '')
$verSrc = "using System.Reflection;" + [Environment]::NewLine +
          "[assembly: AssemblyVersion(`"$verNumeric.0`")]" + [Environment]::NewLine +
          "[assembly: AssemblyFileVersion(`"$verNumeric.0`")]" + [Environment]::NewLine +
          "[assembly: AssemblyInformationalVersion(`"$verNo`")]" + [Environment]::NewLine
[System.IO.File]::WriteAllText($verCs, $verSrc, (New-Object System.Text.UTF8Encoding($false)))
$sources += $verCs
Write-Host "Version : $verNo (from manifest.json -> AssemblyVersion.g.cs)"

$argList = @("exec", $csc, "-nologo", "-noconfig", "-nostdlib+", "-target:library",
             "-optimize+", "-langversion:7.3", "-codepage:65001", "-out:$out")
if ($SimHook) { $argList += "-define:SIMHOOK" }   # 仿真钩子字段/分支只在 sim DLL 里存在
foreach ($r in $refs) { $argList += $r }
$argList += $sources

& $dotnetExe @argList
if ($LASTEXITCODE -ne 0) { throw "编译失败（exit $LASTEXITCODE）" }

# ---- 打包 staging + zip（Thunderstore / r2modman 格式）----
# SimHook 仿真构建跳过打包：sim DLL 绝不出现在发布 zip 里（Thunderstore 合规）
if (-not $SimHook) {
$manifestPath = Join-Path $Root "manifest.json"
$manifest = Get-Content $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$pluginName = $manifest.name
$version = $manifest.version_number

# ---- 乱码守门（2026-12-17 实锤：manifest description 被按 GBK 误转过一次，Thunderstore 页面直接
#      显示 mojibake；README 带 BOM 也被 Thunderstore 拒收。打包前统一检查，命中即失败，杜绝重复上传）----
$mojibakePattern = '[濡欏宸ュ叿绠娥鎶栭煶娴嬭瘯鈥锟]'
foreach ($f in @('manifest.json', 'README.md')) {
    $p = Join-Path $Root $f
    if (-not (Test-Path -LiteralPath $p)) { continue }
    $bytes = [System.IO.File]::ReadAllBytes($p)
    if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) {
        throw "$f 带 UTF-8 BOM，Thunderstore 会拒收——请先去 BOM 再打包"
    }
    $txt = [System.IO.File]::ReadAllText($p, [System.Text.Encoding]::UTF8)
    if ($txt -match $mojibakePattern) {
        throw "$f 疑似中文乱码（命中 mojibake 特征字），请检查编码后再打包"
    }
}
Write-Host "乱码守门：manifest.json / README.md 编码 OK"

$staging = Join-Path $OutDir "staging"
# staging 必须干净：残留的旧文件（例如上一版 dll）会被一起打进 zip
if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
New-Item -ItemType Directory -Force -Path $staging | Out-Null
$pluginDir = Join-Path $staging "BepInEx\plugins\$pluginName"
New-Item -ItemType Directory -Force -Path $pluginDir | Out-Null

Copy-Item $out $pluginDir -Force
Copy-Item (Join-Path $Root "manifest.json") $staging -Force
# README 原样复制（不加 BOM）：Thunderstore 上传校验会拒绝带 BOM 的 README.md
# （历史背景：曾给 README 补 BOM 防 r2modman 按 GBK 解码乱码，但 r2modman 安装包显示的 README
#  来自 Thunderstore 网站而非本地 zip，补 BOM 得不偿失——2026-12-12 上传 4.3.0 时实锤被拒）。
Copy-Item (Join-Path $Root "README.md") $staging -Force
Copy-Item (Join-Path $Root "icon.png") $staging -Force
# LICENSE / 第三方声明随包分发（MIT 要求保留 Soar 的版权声明，见 THIRD-PARTY-NOTICES）
foreach ($f in 'LICENSE', 'THIRD-PARTY-NOTICES') {
    $src = Join-Path $Root $f
    if (Test-Path -LiteralPath $src) { Copy-Item $src $staging -Force }
}

$zip = Join-Path $OutDir ("{0}-{1}.zip" -f $pluginName, $version)
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }

# Thunderstore / r2modman 标准格式：条目路径一律正斜杠、不含无用的空目录条目。
# Compress-Archive 在 Windows 上会写出 "BepInEx\plugins\..." 这样的反斜杠路径条目，
# 上传到 Thunderstore 或交给 r2modman 解压时容易踩路径解析的坑，所以这里直接用 ZipArchive 写。
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$zipStream = [System.IO.File]::Open($zip, [System.IO.FileMode]::Create)
$archive = New-Object System.IO.Compression.ZipArchive($zipStream, [System.IO.Compression.ZipArchiveMode]::Create)

function Add-ZipPath([System.IO.Compression.ZipArchive]$ar, [string]$rootDir, [string]$relPath) {
    $abs = Join-Path $rootDir $relPath
    if (-not (Test-Path -LiteralPath $abs)) { return }
    if (Test-Path -LiteralPath $abs -PathType Container) {
        Get-ChildItem -LiteralPath $abs -Recurse -File | ForEach-Object {
            $entry = $_.FullName.Substring($rootDir.Length).TrimStart('\', '/').Replace('\', '/')
            [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $ar, $_.FullName, $entry, [System.IO.Compression.CompressionLevel]::Optimal)
        }
    }
    else {
        $entry = $relPath.Replace('\', '/')
        [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $ar, $abs, $entry, [System.IO.Compression.CompressionLevel]::Optimal)
    }
}

foreach ($item in @('BepInEx', 'manifest.json', 'README.md', 'icon.png', 'LICENSE', 'THIRD-PARTY-NOTICES')) {
    Add-ZipPath -ar $archive -rootDir $staging -relPath $item
}
$archive.Dispose()
$zipStream.Dispose()
} # end if (-not $SimHook)

# ---- 可选：部署到 r2modman profile，方便直接进游戏测试 ----
# 4.2.33 实锤：用户实际游戏 = E:\SteamLibrary 直接 Steam 装的原版游戏 + BepInEx（junction 自 profiles\lianji）。
# 旧默认（Default profile）从不是用户加载的档案。默认部署 lianji，并部署为 r2modman 嵌入布局
# plugins\miaomiaodouyin-DSPMiaoToolbox\DSPMiaoToolbox\（与用户现有安装一致，避免双份同 GUID）。
if ($Deploy) {
    if (-not $ProfilePlugins) {
        $r2 = Join-Path $env:APPDATA 'r2modmanPlus-local\DysonSphereProgram\profiles'
        $ProfilePlugins = Join-Path (Join-Path $r2 'lianji') 'BepInEx\plugins\Unknown-DSPMiaoToolbox\DSPMiaoToolbox'
    }
    New-Item -ItemType Directory -Force -Path $ProfilePlugins | Out-Null
    # 统一部署文件名 DSPMiaoToolbox.dll（sim 构建的 DSPMiaoToolbox-sim.dll 也要改名，插件按目录内 dll 名加载）
    Copy-Item $out (Join-Path $ProfilePlugins 'DSPMiaoToolbox.dll') -Force
    Write-Host "已部署到：$ProfilePlugins"
}

Write-Host ""
Write-Host "已生成：$out"
if (-not $SimHook) { Write-Host "已打包：$zip" }
$outItems = @((Get-Item $out))
if ((-not $SimHook) -and (Test-Path -LiteralPath $zip)) { $outItems += (Get-Item $zip) }
$outItems
