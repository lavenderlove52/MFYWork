# MFYWork 多工具架构

## 结论

- 主界面统一称为“MFYWork 工具箱”，技术上采用 **C# + .NET 10 LTS + WPF**。
- 每个工具作为独立进程运行，不把不同语言实现的 DLL 加载进主界面。
- 主界面扫描工具清单并生成工具卡片；增加工具通常不需要重新编译主界面。
- 一行阅读器继续使用 WinForms，但已经迁移到 .NET 10 SDK 项目。
- 只有明确要求同时支持 macOS/Linux 时，才改为 Avalonia；现阶段 WPF 的长期维护成本更低。

这台机器已经安装：

- .NET SDK 10.0.202
- Microsoft.WindowsDesktop.App 10.0.6

因此不需要再安装 WPF 开发依赖。发布给其他电脑时可选择：

1. 内部受管理电脑：要求安装 .NET Desktop Runtime 10，产物较小，多个工具共享同一个运行时。
2. 无安装环境：发布 self-contained 单文件，不要求目标电脑安装 .NET，但每个程序会增大到几十 MB。
3. 当前仅追求极小的 Windows 单文件：可以暂留 .NET Framework 4.8，但不建议作为新工具集的长期基础。

## 候选技术比较

| 方案 | 优势 | 代价 | 适用判断 |
|---|---|---|---|
| C# + .NET 10 + WPF | Windows 桌面成熟、开发效率高、LTS、自带 JSON/进程/加密能力 | 需要 Desktop Runtime；自包含发布较大 | **本项目推荐** |
| C# + WinUI 3 | 现代 Fluent 外观、微软新桌面路线 | Windows App SDK 和打包模型更复杂，版本兼容问题更多 | 有明确 Fluent UI 要求时再选 |
| C# + Avalonia | C# 生态且跨 Windows/macOS/Linux | 引入第三方框架，包体和调试链更重 | 明确要求跨平台时选 |
| Electron | 前端开发快、跨平台 | 内存和安装体积大、运行时更新面大 | 不推荐作为轻量工具集默认底座 |
| Tauri | Web UI、体积较小 | Rust/Web 双技术栈，Windows 集成仍需额外维护 | 团队已有前端和 Rust 能力时考虑 |
| C++ + Win32/Qt | 原生、性能高、可做到小体积 | 多工具 UI 开发和维护成本最高；Qt 还有依赖问题 | 仅用于确需原生性能的单工具 |
| Python + Tkinter/PyQt | 开发快、算法生态好 | 运行时和打包复杂，桌面体验与内存控制较弱 | 适合作为独立数据处理工具 |

## 为什么不用单进程插件

把所有工具都做成 C# DLL 插件，看起来最紧凑，但会带来这些问题：

- 工具只能使用 C#/.NET，无法自然混用其他语言。
- 一个工具崩溃可能让主界面一起退出。
- 所有工具被绑定到同一个运行时和依赖版本。
- 不受信任或写错的插件可以直接访问主界面内存和权限。
- 工具升级、降级和单独发布变得困难。

独立进程方案牺牲少量启动时间和内存，换来语言自由、故障隔离和独立升级，对长期工具集合更合适。

## 推荐目录

```text
MFYWork/
├─ MFYWork.slnx
├─ global.json
├─ Directory.Build.props
├─ .gitignore
├─ README.md
├─ contracts/
│  ├─ tool-manifest.schema.json
│  └─ tool-cli.md
├─ docs/
│  ├─ architecture.md
│  ├─ tool-manifest.example.json
│  └─ adr/
├─ src/
│  ├─ MFYWork.Toolbox/
│  │  ├─ MFYWork.Toolbox.csproj
│  │  ├─ App.xaml
│  │  ├─ App.xaml.cs
│  │  ├─ Views/
│  │  ├─ ViewModels/
│  │  ├─ Services/
│  │  └─ Assets/
│  └─ MFYWork.Contracts/
│     └─ MFYWork.Contracts.csproj
├─ tools/
│  └─ OneLineReader/
│     ├─ tool.json
│     ├─ README.md
│     ├─ assets/
│     ├─ src/
│     │  └─ MFYWork.Tools.OneLineReader/
│     │     ├─ MFYWork.Tools.OneLineReader.csproj
│     │     └─ MFYWork.cs
│     └─ tests/
├─ tests/
│  └─ MFYWork.Toolbox.SmokeTests/
├─ scripts/
│  ├─ build.ps1
│  └─ test.ps1
└─ artifacts/
   └─ app/
```

`artifacts/` 是构建输出，不提交源码仓库。旧版 `dist/MFYWork.exe` 暂时保留作为回退，不是新架构的启动入口。

## 主界面职责

主界面只做以下事情：

- 扫描 `tools/*/tool.json`。
- 展示工具名称、说明、图标、版本和分类。
- 启动工具并观察进程是否退出。
- 提供搜索、最近使用和基础设置。
- 把统一的主题配置和独立数据目录传给工具。
- 记录启动失败、版本不兼容和进程退出状态。

主界面不负责：

- 加载工具 DLL。
- 解析小说、图片、表格等具体业务文件。
- 替工具管理第三方依赖。
- 下载并自动执行来源不明的工具。
- 绕过任务管理器、录屏或系统安全审计。

## 工具协议

第一版只使用本地清单和进程启动，不急着引入 HTTP、数据库或复杂 RPC。

每个工具有稳定的工具 ID，例如：

```text
one-line-reader
image-batch-converter
markdown-cleaner
```

每个工具目录包含 `tool.json`，示例见
[tool-manifest.example.json](tool-manifest.example.json)。

启动时，主界面向工具提供：

- `MFYWORK_TOOL_ID`：工具 ID。
- `MFYWORK_DATA_DIR`：该工具独立的数据目录。
- `MFYWORK_THEME_FILE`：共享主题文件路径。
- 可选命令行参数，例如要打开的文件路径。

只有需要长连接时才使用 Windows Named Pipe + JSON Lines。工具与主界面之间不开放 localhost HTTP 端口，减少网络暴露面。

## 混合语言边界

独立进程方案允许如下组合：

- C#：主界面、Windows 桌面工具、共享清单模型。
- Python：批处理、文本分析、快速内部工具；依赖必须随工具打包，不能要求全局环境碰巧可用。
- C++/Rust：高性能算法、必须原生实现或需要极小体积的工具。
- PowerShell：企业环境内的自动化工具；需要明确执行策略和签名要求。
- Web 技术：只有在交互复杂、确实需要 Web UI 时使用；不选 Electron 作为默认桌面壳。

主界面只认清单和进程，不关心工具内部语言。工具也不应假定自己总能内嵌进主界面窗口。

## 数据目录

运行数据放在：

```text
%LOCALAPPDATA%\MFYWork\
├─ shell\
│  ├─ settings.json
│  └─ recent-tools.json
├─ themes\
│  └─ user-theme.json
└─ tools\
   ├─ one-line-reader\
   │  ├─ state.json
   │  └─ recent.json
   └─ <tool-id>\
```

每个工具约定只读写自己的目录。独立进程不是安全沙箱，同一 Windows 账户下的程序仍可能访问其他文件。需要共享的数据由工具箱通过明确定义的格式传递。

## 版本与发布

- 工具箱和 `MFYWork.Contracts` 使用语义化版本。
- 每个工具独立版本化。
- 清单包含 `minToolboxVersion`，避免旧工具箱启动不兼容工具。
- 每个工具单独产出压缩包或可执行文件。
- 第二阶段加入 CI：工具箱、单元测试、各工具构建和打包分开完成。
- 清单中不写绝对路径；工具路径必须位于自身目录内，防止路径穿越。

## 分阶段实施

### 阶段 1：主界面骨架

- 建立 .NET 10 WPF 工具箱。
- 增加工具清单模型、扫描器和卡片列表。
- 支持启动一个测试工具并跟踪退出状态。

### 阶段 2：迁移一行阅读器

- 已完成独立 `.csproj`、`tool.json`、.NET 10 迁移和数据目录兼容。
- 保持现有 TXT/EPUB、扫描取色、最近文件和阅读位置功能。
- 后续再把单文件源码拆分为文档解析、绘制、取色和状态存储模块。

### 阶段 3：用第二个工具验证架构

- 新增一个语言不同的简单工具，验证清单、独立进程、数据目录和主题传递。
- 只有实际出现跨工具实时交互需求时，再加入 Named Pipe 协议。

## 语言选择的最终判断

如果产品明确只面向 Windows，C# 是当前最平衡的选择：

- 桌面 UI 开发效率高。
- .NET 10 是 LTS，工具链和调试成熟。
- 框架依赖发布和自包含发布都可行。
- 能通过进程协议接纳任何其他语言。

如果以后必须支持 Linux/macOS，保留 C# 但把 UI 改为 Avalonia。如果只需要一个非常小的单文件工具，C++ 更合适；如果一个工具以数据处理为主，Python 更合适。它们是工具级选择，不需要成为整个平台的一选一决定。
