# Seewo Camera Notice - 自检脚本（由 自检.bat 调用）
$ErrorActionPreference = 'SilentlyContinue'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$svc  = 'SeewoCameraNotice'
$exe  = Join-Path $root 'dist\SeewoNotice.exe'
$dataDir = Join-Path $env:ProgramData 'SeewoCameraNotice'
$ini = Join-Path $dataDir 'config.ini'
$logDir = Join-Path $root 'Logs'
$today = (Get-Date).ToString('yyyy-MM-dd')
$log = Join-Path $logDir ($today + '.log')
$selftest = Join-Path $dataDir 'selftest.txt'

$script:pass = 0
$script:fail = 0

function Check([string]$name, [bool]$ok, [string]$detail) {
    if ($ok) { $script:pass++; $tag = 'PASS'; $color = 'Green' }
    else     { $script:fail++; $tag = 'FAIL'; $color = 'Red' }
    Write-Host ("[{0}] {1}  {2}" -f $tag, $name, $detail) -ForegroundColor $color
}

function Section([string]$title) {
    Write-Host ''
    Write-Host ("=== " + $title + " ===") -ForegroundColor Cyan
}

Write-Host '============================================================' -ForegroundColor Cyan
Write-Host '  Seewo Camera Notice - 自检 / 状态检查' -ForegroundColor Cyan
Write-Host ("  时间: " + (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')) -ForegroundColor Cyan
Write-Host '============================================================' -ForegroundColor Cyan

# ---------------------------------------------------------------- 1. 服务
Section '1. 服务状态'
$scText = (& sc.exe query $svc 2>$null | Out-String)
if ($scText -match 'STATE\s*:\s*\d+\s+(\w+)') { $svcState = $matches[1] } else { $svcState = 'NOT_FOUND' }
Check 'service' ($svcState -eq 'RUNNING') ("state=" + $svcState)

# ---------------------------------------------------------------- 2. 进程
Section '2. 进程状态'
$all = @(Get-Process -Name 'SeewoNotice' -ErrorAction SilentlyContinue)
$svcProc = @($all | Where-Object { $_.SessionId -eq 0 })
$uiProc  = @($all | Where-Object { $_.SessionId -ne 0 })
$svcPids = ($svcProc | ForEach-Object { [string]$_.Id }) -join ','
$uiPids  = ($uiProc  | ForEach-Object { [string]$_.Id + '@s' + $_.SessionId }) -join ','
Check 'service process' ($svcProc.Count -ge 1) ("pid=" + $svcPids)
Check 'overlay UI' ($uiProc.Count -ge 1) ("pid=" + $uiPids)

# ---------------------------------------------------------------- 3. 配置
Section '3. 角标配置'
if (Test-Path $ini) {
    $cfgText = Get-Content $ini -Raw -Encoding UTF8
    function CfgVal([string]$key) {
        # 只允许行内空格，避免空值把下一行注释吞进来
        $pat = '(?m)^[ \t]*' + [regex]::Escape($key) + '[ \t]*=[ \t]*(.*?)[ \t]*$'
        if ($cfgText -match $pat) { return ([string]$matches[1]).Trim() }
        return $null
    }
    $width = CfgVal 'width'
    $height = CfgVal 'height'
    $margin = CfgVal 'margin'
    $label2 = CfgVal 'label2'
    $showRes = CfgVal 'showResolution'

    Check 'width=48' ($width -eq '48') ("width=" + $width + " (1080p 基准)")
    Check 'height=20' ($height -eq '20') ("height=" + $height + " (横长方形)")
    Check 'margin=0 贴边' ($margin -eq '0') ("margin=" + $margin)
    Check 'label2 为空（纯色长方形）' ([string]::IsNullOrWhiteSpace($label2)) ("label2='" + $label2 + "'")
    Check 'showResolution=0' ($showRes -eq '0') ("showResolution=" + $showRes)
} else {
    Check 'config.ini' $false ("missing: " + $ini)
}

# ---------------------------------------------------------------- 4. 程序与日志
Section '4. 程序与日志'
if (Test-Path $exe) {
    $fi = Get-Item $exe
    Check 'exe' $true ($fi.FullName + "  " + $fi.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss') + "  " + $fi.Length + " bytes")
} else {
    Check 'exe' $false ("missing: " + $exe)
}

$testExe = Join-Path $root 'dist\Test.exe'
if (Test-Path $testExe) {
    $tfi = Get-Item $testExe
    Check 'test exe' $true ($tfi.FullName + "  " + $tfi.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss') + "  " + $tfi.Length + " bytes")
} else {
    Check 'test exe' $false ("missing: " + $testExe)
}

New-Item -ItemType Directory -Force -Path $logDir | Out-Null
Check 'log dir' (Test-Path $logDir) $logDir
if (Test-Path $log) {
    $lines = @(Get-Content $log -Encoding UTF8)
    $last = '(empty)'
    if ($lines.Count -gt 0) { $last = [string]$lines[-1] }
    $fmtOk = ($last -match '^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} \[')
    Check 'daily log' ($lines.Count -gt 0) ($log + "  lines=" + $lines.Count)
    Check 'second precision' $fmtOk $last
    Write-Host '--- 最近 15 行日志 ---' -ForegroundColor DarkGray
    $lines | Select-Object -Last 15 | ForEach-Object { Write-Host ('  ' + $_) -ForegroundColor DarkGray }
} else {
    Check 'daily log' $false ("not yet: " + $log)
}

# ---------------------------------------------------------------- 5. 逻辑自检
Section '5. 逻辑自检 (--selftest)'
if (Test-Path $exe) {
    Start-Process -FilePath $exe -ArgumentList '--selftest' -Wait -WindowStyle Hidden
    if (Test-Path $selftest) {
        $st = Get-Content $selftest -Raw -Encoding UTF8
        Write-Host $st
        if ($st -match 'result:\s*(\d+)\s*passed,\s*(\d+)\s*failed') {
            $p = [int]$matches[1]
            $f = [int]$matches[2]
            Check 'selftest' ($f -eq 0) ("passed=" + $p + " failed=" + $f)
        } else {
            Check 'selftest' $false ("cannot parse: " + $selftest)
        }
    } else {
        Check 'selftest' $false ("missing: " + $selftest)
    }
}

# ---------------------------------------------------------------- 汇总
Write-Host ''
Write-Host '============================================================' -ForegroundColor Cyan
$summaryColor = 'Red'
if ($script:fail -eq 0) { $summaryColor = 'Green' }
Write-Host ("结果: {0} PASS / {1} FAIL" -f $script:pass, $script:fail) -ForegroundColor $summaryColor
if ($script:fail -eq 0) {
    Write-Host '状态正常：服务运行中，角标 48x20 横长方形贴边，日志按天写入（精确到秒）。' -ForegroundColor Green
} else {
    Write-Host '存在问题，请查看上面 FAIL 项、日志和 selftest.txt。' -ForegroundColor Red
}
Write-Host '============================================================' -ForegroundColor Cyan

exit $script:fail
