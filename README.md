# ExplorerABC

给 Windows 11 文件资源管理器加一条通讯录式的字母索引栏。

它只在 **「详细信息」视图 + 按「名称」排序（升序或降序）** 时出现：点一下或按住上下拖动，会跳到并自动选中该首字母的第一个文件；同一个字母有多段时，再点一次循环到下一段。它不是文件管理器，不接管文件列表，也不会改你的排序或视图。

![名称升序，点 A 选中 apple-01.txt](docs/screenshots/demo-name-asc.png)

![名称降序，点 B 选中 北京.txt](docs/screenshots/demo-name-desc.png)

| 按「类型」排序时隐藏（不改排序） | 平铺视图时隐藏 |
| --- | --- |
| ![按类型排序时隐藏](docs/screenshots/demo-sort-type-hidden.png) | ![平铺视图时隐藏](docs/screenshots/demo-view-tiles-hidden.png) |

非置顶：其他窗口盖在文件夹窗口上面时，索引栏会被正常遮挡，不会被顶到最前。

![其他窗口遮挡索引栏](docs/screenshots/demo-zorder-covered.png)

> 截图使用虚构的演示文件夹（AlphaFolder、apple-01.txt、北京.txt 等），不包含个人目录。

## 规则

- 只显示当前文件夹里实际存在的首字母；空位不保留。数字、符号和其他字符归入 `#`，没有对应项时不显示 `#`。
- 文件夹和文件都参与索引；目标是文件：同一字母先选文件所在的段，没有文件时才选文件夹。同一字母有多段时，再点/再次拖到该字母循环。
- 默认按文件名升序；英文不区分大小写；中文按 Windows 名称排序的拼音顺序归类（例如 照片 → Z、厦门 → S、重庆 → Z）。
- **显示条件**：只在「详细信息」+「名称」升序/降序时显示。换成类型、日期等排序或其它查看方式会自动隐藏；切回后恢复。工具不会强制把排序改回名称。
- 跳转默认自动选中目标；加 `--no-select` 则只滚动、不改选区。
- 非置顶：有别的窗口盖在文件夹窗口上面时，索引栏会被正常遮挡；不抢焦点。
- 窗口移动/缩放时实时跟随；贴在文件名右侧的空白处，窗口太窄或列表太矮时隐藏。
- 跟随系统浅色/深色主题；高 DPI 适配。

## 安装

1. 在 [Releases](https://github.com/huwenzhangyv/ExplorerABC/releases/latest) 下载 `ExplorerABC-v1.5.0-win-x64.zip` 并解压（免安装、自带运行时，需要 64 位 Windows 11）。
2. 运行 `install.ps1` 安装（创建桌面/开始菜单快捷方式，并复制到 `%LOCALAPPDATA%\Programs\ExplorerABC`）：

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
   ```

   也可以直接双击 `ExplorerABC.exe` 免安装运行。想安装时直接开启开机自启，可加 `-StartWithWindows`；安装后也可以在托盘右键里随时开关。
3. 卸载：运行 `uninstall.ps1`（默认连同日志和开机自启项一起删除；加 `-KeepData` 保留日志）。

启动后打开任意文件夹，切到「详细信息」并按「名称」排序（升序或降序），右侧就会出现字母栏。若没看到：

- 当前不是「详细信息」或不是按「名称」排序 → 切回来即可出现（工具不会改你的设置）。
- 文件夹窗口不在前台、被最小化，或窗口太窄/太矮 → 栏会隐藏。
- 首次启动会解压脚本并做初始化；大文件夹第一次读取也会慢一点。

## 使用

- **点击字母**：跳到并选中该字母的第一个目标；同字母有多段时继续点击循环。
- **按住字母上下拖动**：经过的字母实时跳转，松手停在当前字母。
- **按住后向左/右拖出索引栏**：取消这次拖动（按下时已经发生的选中会保留）。
- **托盘图标右键**：刷新索引 / **开机自启**（勾选开关）/ 退出。
- **开机自启**：在任务栏右下角「隐藏的图标」里找到 ExplorerABC 托盘图标，右键勾选「开机自启」；再点一次取消。它写入当前用户注册表 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`，不需要管理员权限；卸载时会自动清理。

命令行参数：

| 参数 | 作用 |
| --- | --- |
| `--no-select` | 只滚动，不改变选中 |
| `--hwnd <十进制窗口句柄>` | 只挂到指定资源管理器窗口（调试用） |
| `--state-file <路径>` | 额外写出运行状态 JSON（调试用） |

## 构建

需要 .NET 8 SDK（Windows Desktop）。

```powershell
dotnet build src\ExplorerABC\ExplorerABC.csproj -c Release
dotnet test  tests\ExplorerABC.Tests\ExplorerABC.Tests.csproj -c Release
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\publish.ps1
```

- 自包含单文件发布到 `dist\ExplorerABC-v<版本>-win-x64\` 与同名 `.zip`。
- 单元测试覆盖首字母归类、文件优先目标与循环、名称升/降序判定和显示门控。
- 项目结构：`src\ExplorerABC`（WPF 叠加层 + 托盘 + 常驻 PowerShell 桥，负责读取资源管理器的视图/滚动/选中）；`tests`；`scripts`；`docs\screenshots`。

## 已知限制

- 仅适配 Windows 11 自带的文件资源管理器（开发与验证环境为 10.0.26300）；其他 Win11 版本、浅色主题、多显示器/混合 DPI 未完整验证。
- 依赖资源管理器的无障碍（UI Automation）与外壳接口读取列表、滚动和选中；系统版本差异或第三方扩展可能影响表现。
- 仅支持「详细信息」+「名称」升序/降序；其他排序或查看方式不显示。
- 中文按 Windows 名称排序归类，多音字跟随系统（如 重庆/长度 归 Z、厦门 归 S），不是严格的标准拼音。
- 目标在列表末尾时无法置顶，会滚到底并用气泡提示目标名称。
- 非置顶：其他窗口盖住文件夹窗口时索引栏也会被遮住；若把资源管理器设为「始终置顶」，索引栏可能被压在下面。
- 切换文件夹 / 增删改名 / 改变排序或视图后会重建索引；大文件夹首次读取可能有可感知的延迟。
- 只支持每屏一个资源管理器窗口在前台时跟随；多个窗口并排时只跟随当前激活的那个。

## 许可证

[MIT](LICENSE)
