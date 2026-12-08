# ADB LogCat

轻量级 **Windows 桌面** ADB 日志查看器：实时显示 adb 连接的 Android 设备日志，支持按**包名 / 进程 / TAG / 关键字**过滤、按等级分色、并把日志**实时写入指定文本文件**或一键导出。

无需安装 Android Studio，只需 `adb`。核心逻辑（采集、解析、过滤、导出）与界面完全分离，可单独测试。

![运行截图](docs/assets/app-running.png)

---

## 1. 快速开始

**包里有两个版本，任选其一：**

| 包 | 大小 | 适用场景 |
| --- | --- | --- |
| `AdbLogCat-0.1.0-win-x64.zip` | **≈ 0.13 MB** | 机器已装 .NET 9 桌面运行时（开发机常见） |
| `AdbLogCat-0.1.0-win-x64-selfcontained.zip` | ≈ 51 MB | 免安装、免运行时，拷到任何 Win10/11 x64 机器直接跑 |

1. 解压 → 双击 `AdbLogCat.exe`；
2. 用 USB 连上手机，开启「开发者选项 → USB 调试」，手机上点「允许」；
3. 左上角选择设备 → 点 **▶ 开始**。

> 找不到 adb 时，程序会在「设置」里提示；也可以手动指定 `adb.exe` 路径（默认按 `ANDROID_HOME` → `PATH` → `%LOCALAPPDATA%\Android\Sdk\platform-tools` 依次查找）。

**没有手机也能试：** 把「设置 → adb 路径」指向 `tools\AdbLogCat.FakeAdb` 编译出的 `AdbLogCat.FakeAdb.exe`，它会假装成一台设备持续吐日志（见下文“开发与自测”）。

---

## 2. 功能

### 已实现（v0.1）

- **实时日志**：`adb -s <serial> exec-out logcat -v threadtime -T 200 -b main,system,crash`
  - 断线自动重连（指数退避，1→2→4…30 s），状态栏显示重连次数与原因
  - 首屏不刷历史（默认从最近 200 行开始跟随，可在设置里改参数）
- **等级分色**：V 灰 / D 蓝 / I 绿 / W 琥珀 / E 红 / F 紫；错误行带浅红底；崩溃堆栈续行缩进并带左侧色条
- **虚拟化渲染**：自绘 `LogView`，百万级缓冲只渲染视口内的行；5 万行/秒场景仍可滚动
- **过滤**（等级开关 + 表达式，二者 AND）
  - 一行表达式：`pkg:com.example.shop && level>=W && !tag:Noise && (msg~"timeout" || tag:Net)`
  - 支持字段：`pkg` `proc` `tag` `msg` `pid` `tid` `level`；操作符 `:` `=` `!=` `~` `!~` `>=` `<=`；`!`、`&&`、`||`、括号
  - 「正则」「区分大小写」开关；非法表达式实时报错（含列号），不会静默失效
  - 包名过滤自动覆盖其子进程（`com.x:push` / `com.x:remote`）
- **包 / 进程面板**：每 2 秒刷新 PID → 进程名映射，点选即按包名过滤；App 重启换 PID 也能跟上
- **过滤方案**：内置「全部日志 / 仅崩溃 / 网络请求」，一键切换
- **实时落盘**：`⏺ 录制` 边看边写 txt（先写当前缓冲，1 秒 flush，100 MB 自动切分），中英文不乱码，可用 `tail -f` 跟随
- **导出**：`⤓ 导出` 选「当前视图（含过滤）」或「全部缓冲区」，可选 CSV / UTF-8 BOM
- **交互**：暂停（仍在收流与录制，只冻结视图）、清空、跟随滚动开关、选中行复制原文、搜索框内 Ctrl+F 过滤、Ctrl+L 清空、F5 刷新设备
- **设置持久化**：adb 路径、logcat 参数、缓冲行数、字体字号、过滤条件、导出目录、窗口位置

### 尚未实现（下个版本）

- 多设备标签页（当前一次看一台，切换设备会重启日志流）
- 无线 adb（`adb connect` / Android 11+ 配对码）
- 浅色主题（配色已按方案预留，界面仍为深色）
- 全局搜索与命中高亮（目前用「过滤表达式」替代）
- `events` 二进制缓冲区解析

---

## 3. 使用要点

**过滤表达式示例**

| 目标 | 表达式 |
| --- | --- |
| 只看某应用 W 级以上 | `pkg:com.example.shop && level>=W` |
| 全设备崩溃 | `level>=E` |
| 排除噪音 TAG | `!tag:Noise && !tag:Trace` |
| 网络相关 | `tag:OkHttp \|\| tag:Net \|\| msg~"timeout"` |
| 组合 | `(pkg:com.a \|\| pkg:com.b) && level>=I && !msg~"heartbeat"` |

**提示**

- 输入框为空 = 全部日志；等级开关全灭 = 什么都不显示（状态栏会显示命中 0）。
- 视图卡住先看状态栏「已丢弃 N 行」：说明 UI 处理不过来，可调大「每帧最多行数」或减小缓冲。
- 录制中的文件是独占写入的，先停止录制再编辑。

---

## 4. 开发与自测

```powershell
# 构建
dotnet build AdbLogCat.slnx

# 单元测试（49 个）
dotnet run --project tools\AdbLogCat.TestRunner

# 无设备联调：启动假 adb，让程序把它当设备
dotnet run --project tools\AdbLogCat.FakeAdb -- version     # 冒烟
# 在程序「设置」里把 adb 路径指向 tools\AdbLogCat.FakeAdb\bin\Debug\net9.0\AdbLogCat.FakeAdb.exe

# adb / 进程表链路探针（排查“收不到日志 / 进程名空白”）
dotnet run --project tools\AdbLogCat.Probe -- "<adb.exe 路径>"

# 发布
dotnet publish src\AdbLogCat.App -c Release -r win-x64 --self-contained false -o dist\win-x64
dotnet publish src\AdbLogCat.App -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o dist\win-x64-selfcontained
```

> 本仓库的自动化环境里 `dotnet test` 的 testhost 无法创建（受限令牌下无法 OpenProcess 父进程），因此提供 `tools\AdbLogCat.TestRunner` 做进程内测试；正常开发机仍可直接 `dotnet test`。

**诊断日志**：在数据目录放一个 `debug.on` 文件（默认 `%APPDATA%\AdbLogCat\`，不可写时自动落到 exe 旁的 `data\`），程序会把关键链路写进同目录 `debug.log`；崩溃栈写到 `crash.log`。

---

## 5. 工程结构

```
src/AdbLogCat.Core        net9.0，零 UI 依赖（可跨平台复用）
  Adb/         adb 定位、进程封装、logcat 长连接与重连、PID 解析
  Parsing/     threadtime 解析、堆栈续行归并
  Filtering/   过滤表达式树 / DSL 解析 / 等级掩码
  Buffering/   环形缓冲
  Export/      实时落盘（切分/flush）、快照导出
  Config/      设置模型与读写
src/AdbLogCat.App         net9.0-windows，WPF
  Controls/LogView.cs      自绘虚拟化日志视图（表头/选中/滚动条/分色）
  MainWindow.xaml(.cs)     主界面与调度
  SettingsDialog / ExportDialog
tools/AdbLogCat.FakeAdb   假 adb（模拟设备 + 日志流）
tools/AdbLogCat.TestRunner 进程内 xunit 运行器
tools/AdbLogCat.Probe     adb→进程表 链路探针
tests/AdbLogCat.Core.Tests 49 个单元测试
docs/开发方案.md           设计与取舍（评审稿）
docs/界面原型.html         静态界面设计稿
```

**线程模型**：读取线程 → 有界队列（5 万）→ UI 每 50 ms 批量取最多 4000 行 → 过滤 → 环形缓冲（20 万行）→ 自绘视图；磁盘写入独立线程。任何一环慢都不会阻塞采集。

---

## 6. 版本

- **0.1.0** —— 首个可用版本：单设备实时查看、过滤、分色、录制与导出、设置持久化。
