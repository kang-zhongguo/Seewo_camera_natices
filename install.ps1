# 安装 SeewoCameraNotice 服务（自动静默提权）
param(
    [switch]$SkipBuild,
    [switch]$NoDefenderExclusion
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe  = Join-Path $root 'dist\SeewoNotice.exe'
$svc  = 'SeewoCameraNotice'

# ---------------------------------------------------------------- 提权
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Host '需要管理员权限，正在提权 ...'
    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', ('"' + $MyInvocation.MyCommand.Path + '"'))
    if ($SkipBuild) { $argList += '-SkipBuild' }
    Start-Process -FilePath 'powershell.exe' -ArgumentList $argList -Verb RunAs -Wait
    exit 0
}

# ---------------------------------------------------------------- 停止旧服务/界面
# 必须先停掉正在运行的 exe，否则 Windows 会锁定文件导致编译覆盖失败。
Write-Host "停止旧服务 ..."
& sc.exe stop $svc 2>$null | Out-Null
& sc.exe delete $svc 2>$null | Out-Null
Start-Sleep -Milliseconds 800
Get-Process -Name 'SeewoNotice' -ErrorAction SilentlyContinue |
    ForEach-Object { try { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue } catch { } }
Start-Sleep -Milliseconds 300

# ---------------------------------------------------------------- 编译
if (-not $SkipBuild -or -not (Test-Path $exe)) {
    & (Join-Path $root 'build.ps1')
}
if (-not (Test-Path $exe)) { throw "编译产物不存在: $exe" }

# ---------------------------------------------------------------- 数据/日志目录
$dataDir = Join-Path $env:ProgramData 'SeewoCameraNotice'
New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
$logDir = Join-Path $root 'Logs'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null

# 强制使用 48x20 / 纯色横长方形 / 贴边 的默认配置（删掉旧配置再让程序重写）
$ini = Join-Path $dataDir 'config.ini'
if (Test-Path $ini) { Remove-Item $ini -Force }

# 生成默认配置（--render 会顺带触发 Config.Load/Save）
$previewDir = Join-Path $root 'dist\preview'
New-Item -ItemType Directory -Force -Path $previewDir | Out-Null
Start-Process -FilePath $exe -ArgumentList '--render', ('"' + $previewDir + '"') -Wait

# ---------------------------------------------------------------- 服务
Write-Host "创建服务 $svc ..."

$binPath = '"' + $exe + '" --service'
& sc.exe create $svc binPath= $binPath start= auto obj= LocalSystem DisplayName= 'Seewo Camera Notice' | Out-Null
if ($LASTEXITCODE -ne 0) { throw "sc create 失败 ($LASTEXITCODE)" }

& sc.exe description $svc '希沃摄像头/麦克风使用提示角标：检测 + 常驻看门狗' | Out-Null

# 崩溃/被杀后自动重启（1 秒后重试，最多 3 次）
& sc.exe failure $svc reset= 0 actions= restart/1000/restart/1000/restart/1000 | Out-Null
& sc.exe failureflag $svc 1 | Out-Null

# 延迟自动启动，避免开机争抢资源
& sc.exe config $svc start= delayed-auto | Out-Null

# 收紧 ACL：只有 SYSTEM / Administrators 能停止或删除服务
$sddl = 'D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)S:(AU;FA;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;WD)'
& sc.exe sdset $svc $sddl | Out-Null

# ---------------------------------------------------------------- 杀软排除（可选）
if (-not $NoDefenderExclusion) {
    try {
        Add-MpPreference -ExclusionPath $root -ErrorAction Stop
        Write-Host "已添加 Defender 排除目录: $root"
    } catch {
        Write-Host ("Defender 排除跳过: " + $_.Exception.Message)
    }
}

# ---------------------------------------------------------------- 启动
Write-Host "启动服务 ..."
# 结束残留的界面进程，避免旧尺寸角标留在屏幕上
Get-Process -Name 'SeewoNotice' -ErrorAction SilentlyContinue |
    Where-Object { $_.SessionId -ne 0 } |
    ForEach-Object { try { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue } catch { } }

& sc.exe start $svc | Out-Null
Start-Sleep -Seconds 3

Write-Host ''
& sc.exe query $svc
Write-Host ''
$log = Join-Path $logDir ((Get-Date).ToString('yyyy-MM-dd') + '.log')
if (Test-Path $log) {
    Write-Host "--- 最近日志: $log ---"
    Get-Content $log -Tail 20 -Encoding UTF8
}
Write-Host ''
Write-Host "完成。配置: $(Join-Path $dataDir 'config.ini')"
Write-Host "日志目录: $logDir（一天一个 yyyy-MM-dd.log）"
