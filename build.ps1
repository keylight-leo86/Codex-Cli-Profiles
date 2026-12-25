param(
    [string]$OutputName = 'CodexCliProfileManager.exe',
    [switch]$BuildTests
)

$ErrorActionPreference = 'Stop'
$projectDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$srcDir = Join-Path $projectDir 'src'
$testsDir = Join-Path $projectDir 'tests'
$manifest = Join-Path $projectDir 'app.manifest'
$icon = Join-Path $projectDir 'app.ico'
$assemblyInfo = Join-Path $srcDir 'AssemblyInfo.cs'
$catalog = Join-Path $srcDir 'openai-model-capabilities.json'
$catalogResource = "/resource:$catalog,CodexCliProfileManager.openai-model-capabilities.json"

if (-not $OutputName.EndsWith('.exe', [StringComparison]::OrdinalIgnoreCase)) {
    $OutputName = "$OutputName.exe"
}
$output = Join-Path $projectDir $OutputName

# 优先使用 64 位 Framework 编译器，找不到时回退 32 位。
$compilerCandidates = @(
    (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'),
    (Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe')
)
$compiler = $compilerCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $compiler) {
    throw "找不到 C# 编译器（已尝试 Framework64/Framework v4.0.30319）。"
}

$references = @(
    '/reference:System.dll',
    '/reference:System.Core.dll',
    '/reference:System.Drawing.dll',
    '/reference:System.IO.Compression.dll',
    '/reference:System.IO.Compression.FileSystem.dll',
    '/reference:System.Runtime.Serialization.dll',
    '/reference:System.Security.dll',
    '/reference:System.Windows.Forms.dll'
)

$sources = Get-ChildItem -Path $srcDir -Filter '*.cs' | Sort-Object Name | ForEach-Object { $_.FullName }
if ($sources.Count -eq 0) {
    throw "src 目录中没有找到源文件：$srcDir"
}

if (-not (Test-Path -LiteralPath $manifest)) {
    throw "找不到应用程序清单：$manifest"
}
if (-not (Test-Path -LiteralPath $icon)) {
    throw "找不到应用程序图标：$icon"
}
# 守护：清单必须纯 ASCII。无 BOM 的清单若含非 ASCII 字节，
# Windows SxS 加载器会按 ANSI 解析，导致“并行配置不正确”启动错误。
$manifestBytes = [System.IO.File]::ReadAllBytes($manifest)
$nonAsciiCount = @($manifestBytes | Where-Object { $_ -gt 127 }).Count
if ($nonAsciiCount -gt 0) {
    throw "app.manifest 必须是纯 ASCII（发现 $nonAsciiCount 个非 ASCII 字节，会导致 SxS 启动错误）"
}

# 守护：app.manifest 与 AssemblyInfo.cs 的四段版本号必须保持一致。
$manifestText = [System.Text.Encoding]::ASCII.GetString($manifestBytes)
$assemblyText = [System.IO.File]::ReadAllText($assemblyInfo, [System.Text.Encoding]::UTF8)
$manifestVersionMatch = [regex]::Match($manifestText, '<assemblyIdentity\b[^>]*\bversion="([^"]+)"')
$assemblyVersionMatch = [regex]::Match($assemblyText, '\[assembly:\s*AssemblyVersion\("([^"]+)"\)\]')
if ($manifestVersionMatch.Success -and $assemblyVersionMatch.Success -and
    $manifestVersionMatch.Groups[1].Value -ne $assemblyVersionMatch.Groups[1].Value) {
    throw "版本号不一致：app.manifest=$($manifestVersionMatch.Groups[1].Value)，AssemblyInfo.cs=$($assemblyVersionMatch.Groups[1].Value)"
}

Write-Output "编译器：$compiler"
Write-Output "输出：  $output"

$compileOut = $output
$swappedRunningExe = $false
if (Test-Path -LiteralPath $output) {
    try {
        $fs = [System.IO.File]::Open($output, [System.IO.FileMode]::Open, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
        $fs.Close()
    } catch {
        $compileOut = "$output.new"
        $swappedRunningExe = $true
    }
}

& $compiler /nologo /optimize+ /target:winexe /platform:anycpu /codepage:65001 `
    /out:$compileOut `
    /win32manifest:$manifest `
    /win32icon:$icon `
    $catalogResource `
    $references `
    $sources

if ($LASTEXITCODE -ne 0) {
    if ($swappedRunningExe -and (Test-Path -LiteralPath $compileOut)) {
        Remove-Item -LiteralPath $compileOut -Force -ErrorAction SilentlyContinue
    }
    throw "编译失败，退出码：$LASTEXITCODE"
}

if ($swappedRunningExe) {
    $oldBackup = "$output.old"
    Remove-Item -LiteralPath $oldBackup -Force -ErrorAction SilentlyContinue
    Move-Item -LiteralPath $output -Destination $oldBackup -Force
    Move-Item -LiteralPath $compileOut -Destination $output -Force
    Write-Output "检测到旧实例正在运行，已通过原地重命名（.old）完成热替换：$output"
} else {
    Write-Output "已生成：$output"
}

if ($BuildTests) {
    $testSources = $sources | Where-Object { (Split-Path -Leaf $_) -ne 'Program.cs' }
    $testRunner = Join-Path $testsDir 'TestRunner.cs'
    if (-not (Test-Path -LiteralPath $testRunner)) {
        throw "找不到测试入口：$testRunner"
    }
    $testOutput = Join-Path $testsDir 'test.exe'
    & $compiler /nologo /optimize+ /target:exe /platform:anycpu /codepage:65001 `
        /out:$testOutput `
        $catalogResource `
        $references `
        ($testSources + $testRunner)

    if ($LASTEXITCODE -ne 0) {
        throw "测试编译失败，退出码：$LASTEXITCODE"
    }
    Write-Output "已生成：$testOutput"

    & $testOutput
    if ($LASTEXITCODE -ne 0) {
        throw "测试未全部通过，退出码：$LASTEXITCODE"
    }
}
