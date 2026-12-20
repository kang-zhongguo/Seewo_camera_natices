# 希沃摄像头/麦克风使用提示角标 — 进度与教程

> 最后更新：2026-12-20
> 项目路径：`D:\Seewo_camera_natices`（当前开发副本：`D:\Docs\AI脚本与常用工具\Seewo_camera_natices`，日志目录跟随 dist 里的 exe 所在项目推导）

---

## 1. 这个项目是做什么的

在 **1080p 屏幕**右上角显示一个 **48×20 像素**的实心横长方形角标，**无文字**，
`margin=0` 紧贴屏幕右上角，并根据希沃（Seewo）软件对摄像头、麦克风的使用情况变色：

> 尺寸以 1080p 为设计基准。其他分辨率按 `屏幕高度 / 1080` 等比缩放
> （4K 2160p 上为 96×40，视觉占比与 1080p 的 48×20 一致）。

| 条件 | 表现 |
| --- | --- |
| 摄像头被占用（任意程序） | 显示 **绿色** 48×20 横长方形 |
| 摄像头 + 麦克风同时被占用，**并且**有 seewo 相关进程（名字或路径含 `seewo`，如 `capture`）正在上传数据 | 显示 **红色** 48×20 横长方形 |
| 其他任何情况 | **不显示**（完全隐藏，不留黑块） |

附加特性：

- 无托盘图标、无任务栏图标、不抢焦点、鼠标可穿透（点不到它）。
- 默认对屏幕录制/截图**隐身**（`WDA_EXCLUDEFROMCAPTURE`），希沃录屏看不到这个角标。
- 以 Windows 服务（SYSTEM）常驻，负责检测 + 拉起界面进程；界面进程被杀后约 1.5 秒内自动重启。

---

## 2. 当前进度

| # | 模块 | 文件 | 状态 |
| --- | --- | --- | --- |
| 1 | P/Invoke 声明（窗口/GDI/WTS/ETW） | `src/Native.cs` | ✅ 完成 |
| 2 | 配置(INI)/日志/绘图工具 | `src/Util.cs` | ✅ 完成 |
| 3 | 服务与界面共享状态（共享内存） | `src/State.cs` | ✅ 完成 |
| 4 | ETW 网络发送量统计（按 PID / 远端 IP） | `src/NetCounter.cs` | ✅ 完成 |
| 5 | 摄像头/麦克风/上传 检测逻辑 | `src/Detector.cs` | ✅ 完成 |
| 6 | 角标窗口（分层透明 + 48×20 纯色横长方形） | `src/Overlay.cs` | ✅ 完成 |
| 7 | Windows 服务（看门狗 + 跨会话拉起 UI） | `src/Service.cs` | ✅ 完成 |
| 8 | 程序入口（--service/--ui/--standalone/--dump/--render/--monitor/--fake） | `src/Program.cs` | ✅ 完成 |
| 9 | 应用清单（DPI 感知） | `src/app.manifest` | ✅ 完成 |
| 10 | 编译脚本 | `build.ps1` | ✅ 完成 |
| 11 | 安装/卸载/一键部署 | `install.ps1` / `uninstall.ps1` / `一键部署.bat` | ✅ 完成 |
| 12 | 编译验证 + 角标截图验收 | `dist\SeewoNotice.exe` | ✅ 完成 |
| 13 | 实机验证（服务 RUNNING，UI 会话 1） | — | ✅ 完成 |
| 14 | 纯色横长方形角标（48×20、贴边、无文字、默认无黑块） | `src/Overlay.cs` | ✅ 完成 |
| 15 | 按天日志 `Logs\yyyy-MM-dd.log`（精确到秒） | `src/Util.cs` | ✅ 完成 |
| 16 | 一键自检 `自检.bat` + `selfcheck.ps1` | `自检.bat` | ✅ 完成 |
| 17 | 角标四角位置 + scaleOverride 缩放覆盖 + 配置热加载 | `src/Util.cs` / `src/Overlay.cs` | ✅ 完成 |
| 18 | 测试工具 `Test.exe`（位置/尺寸/4K/预览/状态模拟） | `src/Test.cs` | ✅ 完成 |
| 19 | 内存泄漏排查方案（**待审阅，未实施**） | `内存泄漏修复方案.md` | ⏳ 待审阅 |

### 已确认的环境事实（实测）

- 系统：Windows 10 19041（64 位），**没有 .NET SDK**，只有 .NET Framework 4.8 的
  `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`（**只支持 C# 5 语法**）。
  → 代码全部使用 C# 5 语法（不能用字符串插值、`?.`、`nameof` 等）。
- `EnableLUA=1` + `ConsentPromptBehaviorAdmin=0`（“不提示直接提升”），
  所以 `Start-Process -Verb RunAs` 可以**静默提权**，安装/自检脚本无需人工点 UAC。
- 当前登录用户 `seewo` 在会话 1（console），有 1 个交互会话。
- 本机屏幕：**1920×1080**（DPI 缩放 150%）。设计基准是 1080p，
  实际渲染尺寸 = `宽/高 × 屏幕高度 / 1080`，所以本机 48×20 就是物理 48×20 像素。
- 小窗口会被 Windows 最小追踪尺寸（约 112×27）撑大，
  已在 `Overlay.WndProc` 重写 `WM_GETMINMAXINFO` 允许 1×1。
- 服务 `SeewoCameraNotice` 已安装并 RUNNING；UI 进程由服务在会话 1 拉起。
- 自检命令：`SeewoNotice.exe --selftest`，结果写 `selftest.txt`（21 项）。
- 日常日志：`D:\Seewo_camera_natices\Logs\yyyy-MM-dd.log`，一天一个，精确到秒。
- 一键状态检查：双击 `D:\Seewo_camera_natices\自检.bat`。

---

## 3. 工作原理（为什么这样设计）

### 3.1 摄像头/麦克风“是否被占用”

Windows 在每次应用打开摄像头/麦克风时，会写入注册表：

```
HKLM 或 HKU\<SID>\SOFTWARE\Microsoft\Windows\CurrentVersion\
    CapabilityAccessManager\ConsentStore\webcam\...
    CapabilityAccessManager\ConsentStore\microphone\...
```

每个应用一个子键（打包应用是包名；桌面程序在 `NonPackaged\` 下，路径里的 `\` 写成 `#`），
包含两个 `QWORD`：

- `LastUsedTimeStart`：开始使用的时间（FILETIME）
- `LastUsedTimeStop`：结束使用的时间；**`0` 表示仍在使用中**

判定规则（`Detector.CheckConsent`）：

1. `Start != 0 && Stop == 0` → 候选“使用中”。
2. `Start` 早于本次开机时间（`GetTickCount64` 推算）→ 判定为上次关机残留，忽略。
3. `NonPackaged` 条目：把 `#` 还原成 `\`，要求该 exe 进程**仍在运行**，否则忽略。
   （防止程序崩溃/强杀后 Stop 永远为 0 造成误报）
4. 同时扫描 `HKLM` 和 `HKU\S-1-5-*` 所有已加载用户配置单元。

### 3.2 “正在上传”怎么判断

用 **ETW**（`Microsoft-Windows-Kernel-Network` 提供程序）拿到**按进程**的发送字节数。
实测该提供程序的事件 ID（已用 `logman` + `tracerpt` 在本机抓包确认）：

| 事件 ID | 含义 |
| --- | --- |
| 10 | TCPv4 发送 N 字节 |
| 26 | TCPv6 发送 N 字节 |
| 42 | UDPv4 发送 N 字节 |
| 58 | UDPv6 发送 N 字节 |

事件负载：偏移 0 = `PID (UINT32)`，偏移 4 = `size (UINT32)`，
偏移 8 = 远端地址（IPv4 4 字节 / IPv6 16 字节），回环地址直接排除。

`NetCounter` 用 8 个 1 秒桶做滑动窗口，`GetRate(pid, N)` 返回最近 N 秒的平均发送速率
（字节/秒），`GetTopIps(pid, N, 3)` 返回同一窗口内按速率排序的远端 IP。
默认 **≥ 16384 B/s 视为正在上传**（可配置）。

> 为什么不用 `netstat`/`Get-NetTCPConnection`：它只能看到“有连接”，
> 而希沃会长期保持到云端的连接（如 `111.0.40.146:443`、`47.99.159.125:8883`），
> 会导致一直误判为“上传中”。必须看**实际字节流量**。

### 3.3 为什么是“服务 + 界面”两个进程

Windows 服务运行在**会话 0**，不能显示窗口；而角标必须画在用户桌面（会话 1）。
所以：

- **服务**（SYSTEM）：做全部检测（读注册表、开 ETW 会话需要管理员权限），
  把结果写进**全局共享内存** `Global\SeewoCameraNotice.v3`；
  同时用 `WTSQueryUserToken` + `CreateProcessAsUser` 在用户会话里拉起界面进程，
  并每 1.5 秒检查一次，被杀就重启。
- **界面**：只读共享内存 + 画角标，**不需要管理员权限**。

共享内存 ACL：`Everyone` 只读，`Administrators`/`SYSTEM` 完全控制。

### 3.4 状态位（`NoticeState.Flags`）

| 位 | 含义 |
| --- | --- |
| `0x01` Camera | 摄像头占用中 |
| `0x02` Mic | 麦克风占用中 |
| `0x04` Upload | 有 seewo 进程正在上传 |
| `0x08` Seewo | 检测到 seewo 相关进程 |
| `0x10` EtwOk | ETW 会话正常 |
| `0x20` Red | 满足“红色”条件 |

界面显示规则：**只有 `Camera` 位为 1 才显示**；`Red` 为 1 显示红色，否则绿色。
状态超过 6 秒未更新（服务挂了）→ 自动隐藏。

### 3.5 尺寸、位置与 1080p 基准

`config.ini` 的 `width=48` / `height=20` 表示 **1080p 屏幕上的 48×20 像素**，
`margin=0` 表示贴边。`position` 决定贴到哪个角（默认 `topright`）。

```
scale   = 屏幕高度 / 1080（scaleOverride>0 时改用该值，可强制 2.0 预演 4K）
实际宽 = round(width × scale)
实际高 = round(height × scale)
位置   = 按四角计算：topright=(右-宽-m, 上+m) topleft=(左+m, 上+m)
                       bottomright=(右-宽-m, 下-高-m) bottomleft=(左+m, 下-高-m)
```

| 屏幕 | 实际角标 | 右上角坐标 (margin=0) |
| --- | --- | --- |
| 1920×1080（本机） | 48×20 | 1872, 0 |
| 3840×2160 | 96×40 | 3744, 0 |

角标窗口每 2 秒检查一次 `config.ini` 修改时间，变化则**热加载**
width/height/margin/position/scaleOverride（Test 工具保存后约 2 秒生效，无需重启服务）。
检测参数（[detect] 段）仍需重启服务。

`height <= 40` 走紧凑模式：**整块纯色填充，无圆角、无光晕、无文字**；
若 `label2` 非空，才会在色块上叠加 3×5 像素文字。更大的 height 走原来的卡片布局。

没有 Camera 状态时窗口**完全不显示**（`SetVisibleCore` 阻止 `Application.Run` 自动弹出），
不会在右上角留下黑块。

Windows 会把小于 ~112×27 的窗口撑大，`Overlay.WndProc` 已重写
`WM_GETMINMAXINFO` 把最小追踪尺寸改成 1×1。

### 3.6 自检（--selftest / 自检.bat）

逻辑自检（结果写 `C:\ProgramData\SeewoCameraNotice\selftest.txt`，21 项）：

```
SeewoNotice.exe --selftest
```

覆盖：配置默认值（48×20 / margin 0 / 无文字 / 分辨率模式关闭）→ 1080p/4K 布局数学 →
48×20 绿/红纯色横长方形渲染 → 共享内存（服务在跑时只读，避免干扰实时状态）→
ETW 会话 → 摄像头/麦克风检测 Poll → ConsentStore 枚举 → 按天日志格式 → badge 变色日志格式。

状态检查（双击 `自检.bat`，会自动提权）：
服务是否 RUNNING、服务/界面进程是否在、48×20 贴边配置、exe 时间、
当天日志是否存在且时间精确到秒、最后再跑一遍 `--selftest`。

### 3.7 日志内容（`D:\Seewo_camera_natices\Logs\yyyy-MM-dd.log`）

一天一个文件，时间精确到秒。角标每次变色都会写一行，包含摄像头/麦克风占用进程、
Seewo 上传进程、速率和远端 IP：

```
2026-12-04 12:44:17 [INFO] badge=HIDDEN camera=- camPid=0 mic=- micPid=0 upload=- upPid=0 upBps=0 upIp=- flags=0x18
2026-12-04 12:45:30 [INFO] badge=GREEN camera=media_capture.exe camPid=13644 mic=media_capture.exe micPid=13644 upload=SeewoCore upPid=4424 upBps=67 upIp=101.37.44.92(67B/s) flags=0x1B
2026-12-04 12:45:35 [INFO] badge=RED camera=media_capture.exe camPid=13644 mic=media_capture.exe micPid=13644 upload=SeewoCore upPid=4424 upBps=45178 upIp=101.37.44.92(45178B/s) flags=0x3F
2026-12-04 12:46:10 [INFO] badge=HIDDEN camera=- camPid=0 mic=- micPid=0 upload=- upPid=0 upBps=0 upIp=- flags=0x18
```

- `badge=GREEN` / `badge=RED` / `badge=HIDDEN`：绿/红/隐藏切换。
- `camera=` / `mic=`：实际占用摄像头/麦克风的进程名和 PID。
- `upload=` / `upBps=`：发送速率最高的 Seewo 相关进程和字节/秒。
- `upIp=`：该进程最近的远端 IP（按发送速率排序，最多 3 个，括号内是该 IP 的速率）。
  IP 来自 ETW `Microsoft-Windows-Kernel-Network` 的发送事件；回环地址已排除。
- 只有变色或可见状态下的占用进程变化才写一行，不会每 400ms 刷屏。

### 3.8 测试工具 Test.exe（`dist\Test.exe`，双击运行，无需装服务）

与 `SeewoNotice.exe` 共享同一套 `Config/State/Overlay/Native` 代码（`src\Test.cs` + 共享模块单独编译成单文件）。

界面功能：

| 区域 | 功能 |
| --- | --- |
| 当前状态 | 实时显示服务状态、角标进程、绿/红/隐藏、flags 解码、占用进程 PID/速率（读共享内存，Everyone 可读） |
| 显示位置 | 左上/右上/左下/右下 四选一 + 贴边距离 margin |
| 尺寸 | 宽/高（1080p 基准），显示本机实际渲染像素 |
| 分辨率适配 | 自动（屏幕高/1080）或强制倍率（2.0 = 4K 2160p 效果，可在 1080p 上预演） |
| 角标预览 | 绿/红两块按当前尺寸实际渲染的放大预览 |
| **[Test] 按钮**（窗口最右侧） | 展开模拟面板：选 `Smart_Camera 占用`（绿）或 `Seewo 正在上传`（红），设时长后开始模拟 |

模拟测试原理（`Test.exe --fake red|green --seconds N` 无界面模式）：

1. 工具先静默提权 `sc stop SeewoCameraNotice`（目标机 UAC 配置为不提示）。
2. 提权运行自身的 `--fake` 模式，每 400ms 向 `Global\SeewoCameraNotice.v3` 写入假状态
   （写共享内存需要管理员；角标进程**不重启**，直接读到模拟状态并变色）。
3. 时长结束或点"停止模拟"→ 杀掉模拟进程 + `sc start SeewoCameraNotice` 恢复真实检测。
   兜底：即使中途关掉工具，watcher 线程也会把服务拉回来。

保存配置：`保存配置` 只写文件（尺寸/位置热加载）；`保存并重启服务生效` 会重启服务并重建角标进程（检测参数生效）。

---

## 4. 目录结构（目标）

```
D:\Seewo_camera_natices\
├─ src\
│   ├─ Native.cs        P/Invoke
│   ├─ Util.cs          配置/日志/绘图工具
│   ├─ State.cs         共享内存结构体与读写
│   ├─ NetCounter.cs    ETW 按进程/远端 IP 的发送量统计
│   ├─ Detector.cs      摄像头/麦克风/上传检测
│   ├─ Overlay.cs       角标窗口 + 纯色横长方形绘制
│   ├─ Service.cs       Windows 服务 + 看门狗
│   ├─ Program.cs       入口/命令行
│   ├─ Test.cs          测试工具入口（与共享模块编译成 Test.exe）
│   └─ app.manifest     DPI 感知清单
├─ dist\
│   ├─ SeewoNotice.exe  编译产物（单文件）
│   ├─ Test.exe         配置与模拟测试工具（单文件）
│   └─ preview\         --render 输出的预览 PNG
├─ Logs\                运行日志：yyyy-MM-dd.log（一天一个，精确到秒）
├─ build.ps1            编译（同时产出 SeewoNotice.exe + Test.exe）
├─ install.ps1          安装服务（自动提权，先停旧服务再编译）
├─ uninstall.ps1        卸载
├─ 一键部署.bat         双击即编译+装服务+启动
├─ 自检.bat             双击检查服务/进程/配置/日志并跑 selftest
├─ selfcheck.ps1        自检实现（由 自检.bat 调用）
├─ 调整角标大小.txt      改 width/height/margin/position 的方法（推荐用 Test.exe）
├─ 内存泄漏修复方案.md    排查结果 + 分批修复计划（待审阅，未实施）
├─ PROGRESS.md          本文件（进度 + 教程）
└─ README.md            使用说明（可省）
```

运行时数据目录：`C:\ProgramData\SeewoCameraNotice\`

```
config.ini          配置
selftest.txt        --selftest 结果
Logs\               实际日志在 D:\Seewo_camera_natices\Logs\yyyy-MM-dd.log
```

---

## 5. 构建教程

> 不需要安装任何 SDK，用系统自带的 .NET Framework 4.8 编译器。

```powershell
cd D:\Seewo_camera_natices
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

产物：`D:\Seewo_camera_natices\dist\SeewoNotice.exe`

手工编译命令等价于：

```powershell
& 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe' `
  /nologo /target:winexe /platform:anycpu /optimize+ /debug- `
  /out:"dist\SeewoNotice.exe" `
  /win32manifest:"src\app.manifest" `
  /reference:System.dll,System.Core.dll,System.Drawing.dll,System.Windows.Forms.dll,System.ServiceProcess.dll,System.Xml.dll `
  src\*.cs
```

---

## 6. 安装 / 卸载教程

### 一键部署（推荐，双击即可）

双击 `D:\Seewo_camera_natices\一键部署.bat`

脚本会自动提权 → 停旧服务 → 编译 → 重置 48×20 配置 → 装服务 → 启动。

### 安装（等价命令行）

```powershell
cd D:\Seewo_camera_natices
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

安装脚本会：

1. 先停止并删除旧服务、结束残留 UI 进程（否则 exe 被占用，编译无法覆盖）。
2. 编译。
3. 删除旧配置并生成默认 48×20 / 纯色横长方形 / `margin=0` 配置。
4. `sc create SeewoCameraNotice`（LocalSystem、自动启动、延迟启动）。
5. 配置失败自动重启：`sc failure ... restart/1000` ×3。
6. 收紧服务 ACL：只有 SYSTEM / Administrators 能停止或删除。
7. 加 Defender 排除目录（避免自编译程序被误杀）。
8. 启动服务 → 服务在用户会话拉起角标。
9. 创建 `D:\Seewo_camera_natices\Logs` 并打印当天日志末尾。

### 查看状态 / 一键自检

```powershell
# 推荐：双击 自检.bat（自动提权，检查服务/进程/配置/日志 + 跑 selftest）
.\自检.bat

# 或手工：
sc.exe query SeewoCameraNotice
Get-Content D:\Seewo_camera_natices\Logs\2026-12-04.log -Tail 50
```

### 卸载

```powershell
cd D:\Seewo_camera_natices
powershell -ExecutionPolicy Bypass -File .\uninstall.ps1
```

### 临时手动运行（调试用，不装服务）

```powershell
# 逻辑自检（21 项 PASS/FAIL，写 selftest.txt）
.\dist\SeewoNotice.exe --selftest

# 检测 + 角标一起跑（需要管理员，否则 ETW 上传检测不可用）
.\dist\SeewoNotice.exe --standalone

# 只跑界面（需要服务在跑）
.\dist\SeewoNotice.exe --ui

# 打印一次检测结果到 C:\ProgramData\SeewoCameraNotice\dump.txt
.\dist\SeewoNotice.exe --dump

# 把绿色/红色角标渲染成 PNG 方便看效果
.\dist\SeewoNotice.exe --render C:\Users\seewo\Desktop\badge
```

---

## 7. 配置说明（`C:\ProgramData\SeewoCameraNotice\config.ini`）

```ini
[ui]
label1=                  ; 留空不显示（紧凑模式不用这行）
label2=                  ; 留空 = 纯色实心长方形；填 0x0000 才会叠加像素字
width=48                 ; 宽(1080p 基准像素)
height=20                ; 高(1080p 基准像素)；<=40 走纯色紧凑模式
margin=0                 ; 距所选两条屏幕边的空隙；0 = 贴边
position=topright        ; 显示位置: topright/topleft/bottomright/bottomleft
scaleOverride=0.0        ; 0=自动(屏幕高/1080)；>0 强制倍率(如 2.0 = 4K 效果)
opacity=255              ; 背景不透明度 0-255
hideFromCapture=1        ; 1=录屏/截图看不到角标
showStatus=0             ; 1=显示底部状态小字（仅 height>40）
font=Microsoft YaHei
statusGreen=摄像
statusRed=摄像·麦克·上传
showResolution=0         ; 1=只显示分辨率文字；0=纯色横长方形（默认）

[detect]
pollMs=400               ; 检测间隔(毫秒)
camera=1
mic=1
upload=1
uploadBytesPerSec=16384  ; 判定"正在上传"的阈值(字节/秒)
windowSeconds=3          ; 统计最近 N 秒
processKeywords=seewo;capture   ; 进程名/路径含任一关键字即算 seewo 进程
redRequiresCamera=1
redRequiresMic=1
redRequiresUpload=1
```

修改 [ui] 的尺寸/位置/缩放：角标约 2 秒内自动热加载，不用重启。
修改 [detect] 检测参数需重启服务：

```powershell
sc.exe stop SeewoCameraNotice
sc.exe start SeewoCameraNotice
```

---

## 8. 排错

| 现象 | 排查 |
| --- | --- |
| 角标一直不出现 | `sc query SeewoCameraNotice` 是否 RUNNING；看 `D:\Seewo_camera_natices\Logs\当天.log`；确认 `HKU\...\webcam\...` 里有 `LastUsedTimeStop=0` |
| 一直是绿色，从不变红 | 日志里 `EtwOk` 是否为 true（ETW 需要 SYSTEM/管理员）；`uploadBytesPerSec` 阈值是否过高 |
| 一直是红色 | 阈值过低，调大 `uploadBytesPerSec`；或 `processKeywords` 太宽（如 `capture` 会匹配 OBS 等录屏软件） |
| 角标太大/太小 | 改 `config.ini` 的 `width` / `height`（1080p 基准）；默认 48×20，改完重启服务 |
| 角标没有贴边 | 确认 `margin=0`；`showResolution=0`；`label2=` 留空 |
| 平时右上角有黑块 | 已用 `SetVisibleCore` 阻止无状态时显示；若仍有，重启服务并看日志 `badge pushed` |
| 服务能起但看不到角标 | 服务拉不起 UI（`WTSQueryUserToken` 失败），看日志 `UI launch failed err=` |
| 角标挡不住/被录进去 | `hideFromCapture=1` 需要 Win10 2004+；旧系统会自动降级为普通置顶窗口 |
| 装了没生效 | 确认杀软没拦截，看 `D:\Seewo_camera_natices\Logs\当天.log` |

---

## 9. 已知边界 / 刻意没做的

- **没有内核驱动**。真正的“内核级保活/防杀”需要 EV 签名的驱动，无法自签加载
  （除非开测试模式，会破坏系统安全性），因此采用“服务 + 自动重启 + 收紧 ACL”的等效方案。
- **没有把进程标记为 CriticalProcess**。`RtlSetProcessIsCritical` 能让进程杀不掉，
  但杀它会导致**整机蓝屏**，风险过大，刻意不实现。
- 对抗 **SYSTEM 级**的对手（如果希沃服务以 SYSTEM 运行）在用户态无法做到绝对防杀，
  只能做到“被杀后快速重启”。
- 摄像头检测依赖 Windows 的 ConsentStore。极少数直接用内核设备接口、不经过
  CapabilityAccessManager 的程序可能检测不到。

---

## 10. 下一步（本文件会持续更新）

- [x] 20×20 只显示 `0x0000`（像素字体 + WM_GETMINMAXINFO 突破最小窗口）
- [x] 尺寸以 1080p 为基准，高分辨率等比缩放
- [x] `一键部署.bat` 双击部署
- [x] 服务安装并 RUNNING，UI 会话 1 拉起
- [x] ETW level=0xFF 修复丢事件
- [x] `WS_EX_LAYERED` 延后设置，`WDA_EXCLUDEFROMCAPTURE` 生效
- [x] `--selftest` 21 项全过（配置/布局/渲染/共享内存/检测/ETW/注册表/日志）
- [x] 还原为 48×20 纯色横长方形，`margin=0` 贴右上角
- [x] 无摄像头状态时完全不显示，默认不留黑块
- [x] 日志改为 `D:\Seewo_camera_natices\Logs\yyyy-MM-dd.log`，一天一个，精确到秒
- [x] 日志记录绿/红/隐藏切换、摄像头/麦克风进程名、Seewo 上传速率和远端 IP
- [x] `自检.bat` 一键检查服务/进程/配置/日志/selftest
- [x] 新建 `调整角标大小.txt`，写明 width/height/margin 修改方法
- [x] 角标可贴屏幕四角任意一角（`position=`），margin 沿所选边生效
- [x] 4K 适配：自动按屏幕高/1080 缩放（48×20→96×40）；`scaleOverride=2.0` 可在 1080p 上强制预演 4K
- [x] 角标热加载 [ui] 配置（约 2 秒生效，无需重启服务）
- [x] `Test.exe` 配置与模拟测试工具（位置/尺寸/4K 预览/绿红模拟，`--fake` 无界面模式）
- [x] `build.ps1` 同时产出 SeewoNotice.exe + Test.exe
- [ ] **审阅 `内存泄漏修复方案.md`，确认后分批实施（P1 红模式重绘节流优先）**
- [ ] 实机开摄像头 / 麦克风 + 上传，确认绿/红切换
- [ ] 实机 4K 屏验证自动缩放与 Test.exe 模拟流程
