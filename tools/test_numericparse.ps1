# 单元测试：NumericParse（数字输入归一化 + 解析）。
# 直接编译 src/NumericParse.cs + 生成的测试 Main 为独立 exe 后运行，
# 保证测的就是发货代码本身。用法：
#   powershell -ExecutionPolicy Bypass -File tools\test_numericparse.ps1
param(
    [string]$Root = "",
    [string]$OutDir = ""
)
$ErrorActionPreference = "Stop"
if (-not $Root) { $Root = if ($PSScriptRoot) { Split-Path $PSScriptRoot -Parent } else { (Get-Location).Path } }
if (-not $OutDir) { $OutDir = Join-Path $Root "dist\_np-test" }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$csc = Get-ChildItem "C:\Program Files\dotnet\sdk" -Directory -ErrorAction SilentlyContinue |
       Sort-Object { [version]$_.Name } -Descending |
       ForEach-Object { Join-Path $_.FullName 'Roslyn\bincore\csc.dll' } |
       Where-Object { Test-Path -LiteralPath $_ } |
       Select-Object -First 1
if (-not $csc) { throw "找不到 Roslyn 编译器 csc.dll，请安装 .NET SDK" }

$src = Join-Path $Root 'src\NumericParse.cs'
$main = Join-Path $OutDir 'TestMain.g.cs'
$dll = Join-Path $OutDir 'NumericParseTest.dll'

# 测试主体：Check(条件, 名称)；数值用 Δ 容差比较
$mainSrc = @'
using System;
using DSPBlueprintOffset;
static class TestMain
{
    static int _fail;
    static void Check(bool ok, string name)
    {
        if (!ok) { _fail++; Console.WriteLine("FAIL  " + name); }
        else Console.WriteLine("pass  " + name);
    }
    static void F(string input, float expect, string name)
    {
        float v;
        bool ok = NumericParse.TryParseFloat4(input, out v);
        Check(ok && Math.Abs(v - expect) < 1e-6f,
            string.Format("{0}  (got ok={1} v={2})", name, ok, v));
    }
    static void Fbad(string input, string name)
    {
        float v;
        Check(!NumericParse.TryParseFloat4(input, out v), name);
    }
    static void I(string input, int expect, string name)
    {
        int v;
        bool ok = NumericParse.TryParseInt(input, out v);
        Check(ok && v == expect, string.Format("{0}  (got ok={1} v={2})", name, ok, v));
    }
    static void Ibad(string input, string name)
    {
        int v;
        Check(!NumericParse.TryParseInt(input, out v), name);
    }
    static int Main()
    {
        // ---- 基本合法输入 ----
        F("0.25", 0.25f, "plain 0.25");
        F("-1.5", -1.5f, "plain -1.5");
        F("+3.2", 3.2f, "leading plus");
        F("  0.25  ", 0.25f, "trim spaces");
        F("1e2", 100f, "exponent");
        F("5", 5f, "integer");
        F("0.12345", 0.1235f, "round4 away-from-zero");

        // ---- 本次反馈的 bug：手滑多敲一个小数点 ----
        F("0..25", 0.25f, "double dot 0..25 -> 0.25");
        F("5..", 5f, "trailing double dot");

        // ---- 中文输入法常见全角写法 ----
        F("0。25", 0.25f, "ideographic full stop U+3002");
        F("0．25", 0.25f, "fullwidth dot U+FF0E");
        F("０.２５", 0.25f, "fullwidth digits");
        F("５。", 5f, "fullwidth digit + full stop");
        F("−1.5", -1.5f, "unicode minus U+2212");
        F("－1.5", -1.5f, "fullwidth minus U+FF0D");
        F("０.２５", 0.25f, "fullwidth digits again");

        // ---- 复制粘贴带来的不可见字符 ----
        F("0.25\u200B", 0.25f, "trailing ZWSP U+200B");
        F("0.\uFEFF25", 0.25f, "BOM inside number");
        F("0\u00AD.25", 0.25f, "soft hyphen inside");
        F("\u20600.5", 0.5f, "word joiner leading");

        // ---- 必须仍然拒绝（不做危险的静默改值）----
        Fbad("1.234.5", "two separate dots rejected");
        Fbad("0.25。", "content + trailing full stop rejected");
        Fbad("0，25", "fullwidth comma not a decimal point");
        Fbad("0·25", "middle dot not a decimal point");
        Fbad("", "empty");
        Fbad("   ", "spaces only");
        Fbad(null, "null");
        Fbad("abc", "letters");
        Fbad("1000001", "over magnitude limit");
        Fbad("NaN", "NaN literal");
        Fbad("0.25\u2026", "ellipsis tail rejected");

        // ---- 整数解析 ----
        I("2", 2, "int plain");
        I("２", 2, "int fullwidth digit");
        I("-3", -3, "int negative");
        I(" 7 ", 7, "int trim");
        Ibad("2..5", "int rejects double dot");
        Ibad(null, "int null");
        Ibad("2.5", "int rejects decimal");

        // ---- DescribeRaw：不可见字符显式标出 ----
        string d1 = NumericParse.DescribeRaw("0.\u200B25");
        Check(d1 == "0.\\u200b25", "DescribeRaw escapes ZWSP: " + d1);
        Check(NumericParse.DescribeRaw(null) == "(空)", "DescribeRaw null -> (空)");
        Check(NumericParse.DescribeRaw("0..25") == "0..25", "DescribeRaw keeps visible text");

        // ---- NormalizeInput：不碰 CJK 单位后缀（传送带定高用）----
        Check(NumericParse.NormalizeInput("3.5米") == "3.5米", "CJK suffix kept");
        Check(NumericParse.NormalizeInput("1.234.5") == "1.234.5", "separate dots unchanged");
        Check(NumericParse.NormalizeInput("４格") == "4格", "fullwidth digit + CJK suffix");

        Console.WriteLine(_fail == 0 ? "ALL PASS" : (_fail + " FAILED"));
        return _fail == 0 ? 0 : 1;
    }
}
'@
[System.IO.File]::WriteAllText($main, $mainSrc, (New-Object System.Text.UTF8Encoding($false)))

$refDir = Get-ChildItem "C:\Program Files\dotnet\sdk" -Directory | Sort-Object { [version]$_.Name } -Descending |
          ForEach-Object { Join-Path $_.FullName 'ref' } | Where-Object { Test-Path (Join-Path $_ 'netstandard.dll') } | Select-Object -First 1
if (-not $refDir) { throw "找不到 netstandard ref 程序集" }

# 编译成带入口点的纯 IL 程序集（/target:exe，文件名用 .dll），
# 配 runtimeconfig.json 用 dotnet exec 运行
$out = @("exec", $csc, "/nologo", "/noconfig", "/nostdlib+", "/target:exe", "/optimize+", "/langversion:7.3", "/codepage:65001", "/out:$dll")
foreach ($r in @('netstandard.dll','System.Runtime.dll','System.dll','System.Core.dll')) {
    $p = Join-Path $refDir $r
    if (Test-Path $p) { $out += "/r:$p" }
}
$out += "`"$src`""
$out += "`"$main`""
& dotnet @out
if ($LASTEXITCODE -ne 0) { throw "测试编译失败（exit $LASTEXITCODE）" }

# 生成 runtimeconfig.json 让 dotnet 能跑这个 dll
$rc = Join-Path $OutDir 'NumericParseTest.runtimeconfig.json'
[System.IO.File]::WriteAllText($rc, @'
{
  "runtimeOptions": {
    "tfm": "net8.0",
    "framework": { "name": "Microsoft.NETCore.App", "version": "8.0.0" }
  }
}
'@, (New-Object System.Text.UTF8Encoding($false)))

& dotnet "$dll"
exit $LASTEXITCODE
