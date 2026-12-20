# 希沃白板-掌上看班-提示脚本

（使用希沃白板监控时的摄像头/麦克风提示角标）

> ⚠️ 仅供学习研究与自有/已授权设备使用，请遵守所在学校/单位的管理规定。

已在 Win10 2004 上实验成功。（因涉及内核提权适配问题，程序使用的是 SYSTEM 级服务保活，
所以有些新 Windows 内核就不能使用这个提权方案，就会蓝屏——就比如笔者的 Win11 25H2。）

## 前置：破解希沃管家的冰点还原

先使用 HugoAura（雨环之光）破解希沃管家的冰点还原。由于众所周知的原因，原 HugoAura 项目
被不可抗力 DMCA 了，但是很快，又出现了新的项目，继承了 HugoAura 的衣钵！（人民的力量是
无限大的嘛）

点名精彩画面：
<https://campus.seewo.com/iot-public/file/?key=iot_doc_seewoServiceUpdateLog>

就是由 blingbling-how 大佬做的 HugoAura 复活、增强版：

- 主项目：<https://github.com/HugoAura-CE/Main-Enhanced>
- 安装器：<https://github.com/Vistaminc/HugoAura-Install>（然后你就会发现不知为何被 404 了）

这里提供一个蓝奏云链接吧，把自用、珍藏的两个安装器放到这里（另附带了一个听说是可以看窥屏的，
忘了当时在哪里下载的，也给大家附上来可以研究研究）：

> <https://wwbem.lanzoum.com/b00b64ydvg> 密码：`93fm`

安装器是：`AuraInstaller-py3-10-x64-v0.0.4-beta-I`，建议直接选择 Pre-Release 最新版，基本都能使用。

安装好后进入希沃管家主页面，点击右上角新增的 HugoAura 图标，在密码选项那里，选择
"任意密码"，再退回首页，点击"冰点还原"→更改冰点还原→管理员密码，然后你就会发现随便输一个
就可以了！

进入页面后，点击"系统盘 C:"将 C 盘的还原关掉，因为项目要修改系统服务，要是不关冰点还原就被
"还原"回去了。当然在关闭后就跟没有还原卡的 PC 没什么区别了，随便安装软件都没有事（但是建议
安装完本服务后将还原恢复，不要安过多的软件，而且你也不知道同学会在"Edge 浏览记录"、"桌面
快捷方式"上面出现什么奇奇怪怪的事情）。

## 程序功能

- 使用希沃白板摄像头（Smart_Camera）的时候，默认在屏幕**右上角**贴边显示 **48×20 px**
  的**绿色**长方形（1080p 基准；4K 屏自动放大为 96×40）。
- 不仅使用 Smart_Camera，并且 `media_capture.exe`（网络上传）/ `rtcRemoteDesktop.exe`
  （远程查看桌面并开启摄像头）也在工作时，提示监控，显示**红色**。
- 不会被遮挡（实测 WPS PPT 不会影响显示），鼠标点不到、不抢焦点。
- 服务名 `SeewoCameraNotice`（任务管理器→服务里可见）。带保活：界面进程被结束后约 1.5 秒
  自动重启；卸载用项目里的 `uninstall.ps1`。
- **Test.exe** 可自定义两种状态下的大小、位置（屏幕四角任意一角）、缩放（含 4K 适配），
  并能实时预览绿/红效果、模拟两种状态实测角标变色。
- 内置 Logs 日志文件夹，每日一份，可查看开始时间点（精确到秒）、开启进程（绿色如
  LuckyRandom.exe-智能抽选，红色就是清一色的 `rtcRemoteDesktop.exe` 和
  `media_capture.exe`），还可详细显示麦克风占用进程和 PID。
- 源码可在解压后的项目文件夹查看，主要靠 C#，还结合了些 VibeCoding。

## 安装方案

| 方式 | 地址 |
| --- | --- |
| 蓝奏云 | <https://wwbem.lanzoum.com/iqBey4kcuzsf?pwd=7t1r> |
| Github Release | <https://github.com/kang-zhongguo/Seewo_camera_natices/releases/latest> |

下载后选择 D 盘的任意目录解压，解压好后进入目录，双击 **一键部署.bat** 即可
（在保证关闭还原、重启不会消失的情况下）。脚本会自动提权：停旧服务 → 编译 → 装服务 → 启动。

日常调整角标大小/位置：双击 `dist\Test.exe` 图形界面调整，或看 `调整角标大小.txt` 手改配置。
状态自检：双击 `自检.bat`。

## 目录说明

```
src\                 C# 源码（检测/角标/服务/测试工具）
dist\                SeewoNotice.exe（主程序）+ Test.exe（测试工具）
build.ps1            编译（系统自带编译器，无需 SDK）
install.ps1 / uninstall.ps1 / 一键部署.bat / 自检.bat
PROGRESS.md          进度与原理教程（检测原理、ETW、共享内存架构都在里面）
内存泄漏修复方案.md   排查结果与分批修复计划
调整角标大小.txt      尺寸/位置/4K 调整方法
```
