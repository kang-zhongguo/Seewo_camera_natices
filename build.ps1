# 编译 SeewoNotice.exe + Test.exe（使用系统自带 .NET Framework 4.8 编译器，无需 SDK）
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src  = Join-Path $root 'src'
$dist = Join-Path $root 'dist'
$csc  = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'

if (-not (Test-Path $csc)) { throw "找不到编译器: $csc" }
if (-not (Test-Path $src)) { throw "找不到源码目录: $src" }

New-Item -ItemType Directory -Force -Path $dist | Out-Null

# 主程序：排除 Test.cs（它有自己的 Main）
$files = Get-ChildItem -Path $src -Filter '*.cs' |
    Where-Object { $_.Name -ne 'Test.cs' } |
    Sort-Object Name |
    ForEach-Object { $_.FullName }
if ($files.Count -eq 0) { throw "src 下没有 .cs 文件" }

$refs = @(
    '/reference:System.dll'
    '/reference:System.Core.dll'
    '/reference:System.Drawing.dll'
    '/reference:System.Windows.Forms.dll'
    '/reference:System.ServiceProcess.dll'
    '/reference:System.Xml.dll'
)

function Invoke-Csc([string]$outPath, [string[]]$sourceFiles) {
    $args2 = @(
        '/nologo'
        '/target:winexe'
        '/platform:anycpu'
        '/optimize+'
        '/debug-'
        "/out:$outPath"
        "/win32manifest:$(Join-Path $src 'app.manifest')"
    ) + $refs + $sourceFiles
    & $csc $args2
    if ($LASTEXITCODE -ne 0) { throw "编译失败 (exit $LASTEXITCODE): $outPath" }
    $info = Get-Item $outPath
    Write-Host ("OK -> {0}  ({1:N0} 字节)" -f $info.FullName, $info.Length)
}

Write-Host "编译 SeewoNotice.exe（$($files.Count) 个源文件）..."
Invoke-Csc (Join-Path $dist 'SeewoNotice.exe') $files

# 测试工具：Test.cs + 共享模块（State/Util/Overlay/Native）
$testFiles = @(
    (Join-Path $src 'Test.cs'),
    (Join-Path $src 'State.cs'),
    (Join-Path $src 'Util.cs'),
    (Join-Path $src 'Overlay.cs'),
    (Join-Path $src 'Native.cs')
)
foreach ($f in $testFiles) {
    if (-not (Test-Path $f)) { throw "缺少源文件: $f" }
}

Write-Host "编译 Test.exe ..."
Invoke-Csc (Join-Path $dist 'Test.exe') $testFiles
