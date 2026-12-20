# 卸载 SeewoCameraNotice 服务（自动静默提权）
param(
    [switch]$Purge
)

$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$svc  = 'SeewoCameraNotice'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Host '需要管理员权限，正在提权 ...'
    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', ('"' + $MyInvocation.MyCommand.Path + '"'))
    if ($Purge) { $argList += '-Purge' }
    Start-Process -FilePath 'powershell.exe' -ArgumentList $argList -Verb RunAs -Wait
    exit 0
}

Write-Host "停止服务 $svc ..."
& sc.exe stop $svc 2>$null | Out-Null
Start-Sleep -Seconds 2

Write-Host "删除服务 $svc ..."
& sc.exe delete $svc 2>$null | Out-Null
Start-Sleep -Milliseconds 500

# 结束残留的界面进程（服务进程在会话 0，已随服务停止）
Get-Process -Name 'SeewoNotice' -ErrorAction SilentlyContinue |
    Where-Object { $_.SessionId -ne 0 } |
    ForEach-Object { try { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue } catch { } }

if ($Purge) {
    $dataDir = Join-Path $env:ProgramData 'SeewoCameraNotice'
    if (Test-Path $dataDir) {
        Write-Host "删除数据目录 $dataDir ..."
        Remove-Item -Recurse -Force $dataDir -ErrorAction SilentlyContinue
    }
    try {
        Remove-MpPreference -ExclusionPath $root -ErrorAction SilentlyContinue
    } catch { }
}

Write-Host '卸载完成。'
