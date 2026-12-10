# 09 打包与分发

> 目标：换一台电脑也能双击就用，不必装 .NET SDK。

## 1. 产物

`tools/pack.ps1` 会产出两样东西，都在 `dist/`（已被 `.gitignore` 排除，不进仓库）：

| 产物 | 大小 | 用途 |
| :--- | :--- | :--- |
| `dist/CockpitShell/CockpitShell.exe` | ~50 MB | 副屏外壳，**自包含单文件**，目标机不需要 .NET 运行时 |
| `dist/CockpitBridge-0.1.0.zip` | ~95 KB | 游戏内插件包（dll + manifest + ui），解压进 Dalamud 插件目录 |

```powershell
# 全部打包
pwsh -File tools\pack.ps1

# 只打外壳
pwsh -File tools\pack.ps1 -SkipPlugin
```

## 2. 目标机怎么装

### 2.1 插件（数据来源）

1. 解压 zip 到下面任一目录：
   - `%APPDATA%\XIVLauncherCN\installedPlugins\CockpitBridge\0.1.0.0\`
   - 或 `%APPDATA%\XIVLauncherCN\devplugins\CockpitBridge\`
2. 游戏内 `/xlplugins` 启用 **MS-HUD Cockpit Bridge**
3. 日志出现 `[MS-HUD] Bridge 已启动: http://127.0.0.1:3799x/ui/debug.html` 即成功

### 2.2 外壳

1. 把 `CockpitShell.exe` 拷到任意目录
2. 双击运行；首次会写到 `%APPDATA%\CockpitShell\settings.json`
3. WebView2 的用户数据固定在 `%APPDATA%\CockpitShell\WebView2`，**不会**在 exe 旁边生成 `EBWebView`，所以发布目录可以只放一个文件
3. 设置项：
   - `ScreenDevice`：目标显示器（`\\.\DISPLAY2` 之类），空则自动挑非主屏
   - `GuardCursor`：光标锁（默认开）
   - `Port`：桥接端口，0 表示自动探测

## 3. 端口约定
- 插件在 **37990–37999** 内挑一个空闲端口，配置文件里存 `Port`
- 外壳启动时探测 `--port=` 参数 → 配置里的端口 → 扫描整个区间
- **每个导航前都会重新探测**，导航失败会自动重新扫描并重试一次
- 插件侧用 `ReuseAddress` 绑定，避免上个会话留下的 `TIME_WAIT` 把端口挤走

## 4. 依赖

| 依赖 | 说明 |
| :--- | :--- |
| WebView2 Runtime | Windows 11 自带；Win10 需装 Evergreen Runtime（微软官网） |
| .NET 运行时 | **不需要**，exe 是自包含的 |
| 游戏 / Dalamud | 只有插件需要；外壳单独跑起来只显示占位数据 |

## 5. 已知限制

- **单文件 exe 首次启动会解压**到 `%TEMP%\.net\`，冷启动约 1–2 秒
- 杀软可能对自解压单文件误报，必要时改用 `--self-contained true`（多文件）发布
- 外壳与插件通过本机回环通信，**不监听外网**（`IPAddress.Loopback`）
- 插件不在运行时，外壳显示空白/离线，属正常
