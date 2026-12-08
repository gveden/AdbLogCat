# ADB LogCat

轻量级 **Windows 桌面** ADB 日志查看器：实时显示 adb 连接的 Android 设备日志，支持**多设备并行标签页**、按**包名 / 进程 / TAG / 关键字**过滤、按等级分色、深浅主题，以及**实时写入文本文件**与一键导出。

无需安装 Android Studio，只需 `adb`。核心逻辑（采集、解析、过滤、导出）与界面完全分离，可单独测试。

![运行截图](docs/assets/v02-dark.png)

---

## 1. 快速开始

**包里有两个版本，任选其一：**

| 包 | 大小 | 适用场景 |
| --- | --- | --- |
| `AdbLogCat-0.3.1-win-x64.zip` | **≈ 0.15 MB** | 机器已装 .NET 9 桌面运行时（开发机常见） |
| `AdbLogCat-0.3.1-win-x64-selfcontained.zip` | ≈ 52 MB | 免安装、免运行时，拷到任何 Win10/11 x64 机器直接跑 |

1. 解压 → 双击 `AdbLogCat.exe`；
2. 用 USB 连上手机，开启「开发者选项 → USB 调试」，手机上点「允许」；
3. 选择设备 → 点 **▶ 开始**，就会打开该设备的日志标签页。

> 找不到 adb 时，程序会提示；也可以手动指定 `adb.exe`（默认按 `ANDROID_HOME` → `PATH` → `%LOCALAPPDATA%\Android\Sdk\platform-tools` 查找）。

**没有手机也能试：** 把「设置 → adb 路径」指向 `tools\AdbLogCat.FakeAdb` 编译出的 `AdbLogCat.FakeAdb.exe`，它会模拟两台设备持续吐日志。

---

## 2. 功能

### 2.1 多设备并行（0.2 新增）

- 每台设备**一个标签页**，各自的采集进程、缓冲、过滤视图互不影响；
- 标签上的圆点表示状态：绿=实时、黄=重连中、灰=已停止、红=失败；
- 切换标签不会中断其它设备的采集；`✕` 或 `Ctrl+W` 关闭单个设备；
- 设备列表点击即切到对应标签；未打开的设备点「开始」新建标签页；
- 暂停 / 清空 / 录制 / 导出都只作用于**当前标签**。

### 2.2 无线调试（0.2 新增）

工具栏 **📶 无线**：

- **Android 11+**：手机「无线调试 → 使用配对码配对设备」→ 填入 IP、配对端口、配对码 → **配对并连接**（自动 `adb pair` + `adb connect`）；
- **Android 10 及以下**：USB 连上后点 **USB 设备开启 TCP/IP**（`adb tcpip 5555` + 自动解析设备 IP），拔线后点 **仅连接**；
- 支持 **断开**（`adb disconnect`）；操作过程与 adb 原始输出都显示在对话框里。

![无线调试](docs/assets/v02-wireless.png)

### 2.3 主题（0.2 新增）

工具栏 🌓 一键切换深色 / 浅色，日志区配色与整个界面同步变化，选择会保存。

![浅色主题](docs/assets/v02-light.png)

### 2.4 日志与过滤（0.1）

- **实时采集**：`adb -s <serial> exec-out logcat -v threadtime -T 200 -b main,system,crash`，断线自动重连（1→2→4…30 s）
- **等级分色**：V 灰 / D 蓝 / I 绿 / W 琥珀 / E 红 / F 紫；错误行浅红底；崩溃堆栈缩进并带色条
- **虚拟化渲染**：自绘 `LogView`，万行/秒仍可滚动，缓冲默认 20 万行
- **行内选择复制**（0.3 新增）：在日志上拖选任意一段文字（可跨行），`Ctrl+C` 只复制选中部分；双击选词；右键菜单提供「复制选中内容 / 复制整行 / 复制可见行 / 全选可见行 / 清除选择」
- **横向滚动**：长日志不再被省略号截断——消息超出宽度时自动出现横向滚动条，可拖动 / `Shift+滚轮` / `←→` 查看完整内容（上限 40000 px，避免个别超长 JSON 把滚动条拉成一根线）
- **过滤**（等级开关 + 表达式，二者 AND）：
  - `pkg:com.example.shop && level>=W && !tag:Noise && (msg~"timeout" || tag:Net)`
  - 字段 `pkg / proc / tag / msg / pid / tid / level`；操作符 `: = != ~ !~ >= <=`；`! && || ()`
  - 「正则」「区分大小写」开关；非法表达式实时报错（含列号）
  - 包名过滤自动覆盖子进程（`com.x:push`、`com.x:remote`）
- **包 / 进程面板**：每 2 秒刷新 PID→进程名，点选即按包名过滤；App 重启换 PID 也能跟上
- **过滤方案**：内置「全部日志 / 仅崩溃 / 网络请求」

![横向滚动：长日志被截断，底部出现滚动条](docs/assets/v02-hscroll.png)

![横向滚动：拖到右侧可见完整 JSON](docs/assets/v02-hscroll-scrolled.png)

![行内选择：拖选一段文字后复制](docs/assets/v03-text-select.png)

### 2.5 留存

- **实时录制**：`⏺ 录制` 边看边写 txt（先写当前缓冲，1 秒 flush，100 MB 自动切分），中英文不乱码，可 `tail -f`
- **导出**：`⤓ 导出` 选「当前视图（含过滤）」或「全部缓冲区」，支持 CSV / UTF-8 BOM

### 2.6 尚未实现

- 全局搜索与命中高亮（用过滤表达式替代）
- `events` 二进制缓冲区解析
- Linux / macOS（Core 层已与 UI 解耦，界面需重写）

---

## 3. 快捷键

| 键 | 动作 |
| --- | --- |
| `Space` | 暂停 / 继续当前标签（焦点不在输入框时） |
| `Ctrl+L` | 清空当前标签缓冲 |
| `Ctrl+F` | 聚焦过滤输入框 |
| `Ctrl+C` | 复制选中文字（没有选区时复制整行） |
| `Ctrl+A` | 全选当前可见行 |
| `Esc` | 清除选择 |
| `Ctrl+W` | 关闭当前标签 |
| `F5` | 刷新设备列表 |
| `Ctrl+滚轮` | 调整字号 |
| `Shift+滚轮` | 日志区横向滚动 |
| `← →` | 日志区横向滚动（选中行后） |
| `↑ ↓ PgUp PgDn Home End` | 在日志区移动选中行 |

**过滤示例**

| 目标 | 表达式 |
| --- | --- |
| 只看某应用 W 级以上 | `pkg:com.example.shop && level>=W` |
| 全设备崩溃 | `level>=E` |
| 排除噪音 TAG | `!tag:Noise && !tag:Trace` |
| 网络相关 | `tag:OkHttp \|\| tag:Net \|\| msg~"timeout"` |

---

## 4. 开发与自测

```powershell
# 构建
dotnet build AdbLogCat.slnx

# 单元测试（49 个）
dotnet run --project tools\AdbLogCat.TestRunner

# 无设备联调：FakeAdb 模拟两台设备（Pixel_7 / Pixel_8_Pro）
dotnet run --project tools\AdbLogCat.FakeAdb -- devices -l
# 在程序「设置」里把 adb 路径指向 tools\AdbLogCat.FakeAdb\bin\Debug\net9.0\AdbLogCat.FakeAdb.exe

# adb / 进程表链路探针
dotnet run --project tools\AdbLogCat.Probe -- "<adb.exe 路径>"

# 发布
dotnet publish src\AdbLogCat.App -c Release -r win-x64 --self-contained false -o dist\win-x64
dotnet publish src\AdbLogCat.App -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o dist\win-x64-selfcontained
```

> 本仓库的自动化环境里 `dotnet test` 的 testhost 无法创建（受限令牌下无法 OpenProcess 父进程），因此提供 `tools\AdbLogCat.TestRunner` 做进程内测试；正常开发机仍可直接 `dotnet test`。

**诊断日志**：在数据目录放一个 `debug.on` 文件（默认 `%APPDATA%\AdbLogCat\`，不可写时自动落到 exe 旁的 `data\`），关键链路会写进同目录 `debug.log`；崩溃栈写到 `crash.log`。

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
  DeviceSession.cs         单设备会话：采集 + 缓冲 + 视图 + 录制
  Themes/                  Dark.xaml / Light.xaml（运行时整体替换）
  MainWindow.xaml(.cs)     多标签主界面与调度
  WirelessDialog           无线配对 / 连接 / tcpip
  SettingsDialog / ExportDialog
tools/AdbLogCat.FakeAdb   假 adb（两台模拟设备 + 无线命令）
tools/AdbLogCat.TestRunner 进程内 xunit 运行器
tools/AdbLogCat.Probe     adb→进程表 链路探针
tests/AdbLogCat.Core.Tests 49 个单元测试
docs/开发方案.md           设计与取舍
docs/界面原型.html         静态界面设计稿
```

**线程模型**：每台设备一个读取线程 → 有界队列（5 万）→ UI 每 50 ms 批量取（每设备最多 4000 行）→ 过滤 → 环形缓冲（20 万行）→ 自绘视图；磁盘写入独立线程。任何一环慢都不会阻塞采集。

---

## 6. 版本历史

**0.3.1**
- 新增应用图标：深色圆角底 + 绿色提示符 + `adb` 等宽字，exe / 窗口标题栏 / 任务栏统一
- `tools/make-icon.py` 可重新生成多分辨率图标（16–256，每档单独渲染）

**0.3.0**
- 日志行内文字选择：拖选任意片段（可跨行）、双击选词，`Ctrl+C` 复制选中内容
- 右键菜单：复制选中内容 / 复制整行 / 复制可见行 / 全选可见行 / 清除选择
- 选区按行连续高亮（跨列无空隙），状态栏提示复制的字数
- 修复：无选区时 `Ctrl+C` 仍复制整行原文（与原行为一致）

**0.2.1**
- 日志区支持横向滚动：长消息不再被省略号截断，出现横向滚动条，可拖动 / `Shift+滚轮` / `←→` 查看
- 修复自绘日志视图的命中测试（点击选中行、拖动滚动条此前可能不生效）
- 新增 `tools/LogViewHarness`：不打开窗口即可渲染日志视图并验证命中测试与横向滚动

**0.2.0**
- 多设备并行标签页：每设备独立采集/缓冲/视图，可分别暂停、录制、关闭
- 无线调试：`adb pair` + `adb connect` + `adb disconnect`，以及 USB 设备 `tcpip 5555` 辅助
- 深/浅主题，运行时可切换并持久化
- 修复：切换设备后「开始」按钮误停当前标签；进程面板不刷新；选中设备在列表里文字对比度不足
- 文档：新增浅色与无线截图

**0.1.0**
- 首个可用版本：单设备实时查看、过滤 DSL、六级配色、录制与导出、设置持久化
