# MFYWork 工具集

MFYWork 是一个 Windows 本地工具集合。`MFYWork 工具箱` 用 WPF 展示工具清单，具体工具在独立进程中运行，因此可以使用不同语言。

## 当前内容

- `src/MFYWork.Toolbox`：MFYWork 工具箱，负责扫描、展示、启动和观察工具进程。
- `src/MFYWork.Contracts`：工具箱使用的 C# 清单模型。
- `contracts/`：语言无关的 JSON Schema 和工具进程契约。
- `tools/OneLineReader`：一行 TXT/EPUB 阅读器。

架构与语言选择说明：[docs/architecture.md](docs/architecture.md)。

## 构建

需要 .NET 10 SDK 和 Windows Desktop Runtime。

```powershell
.\build.ps1
```

构建结果：

```text
artifacts/app/
├─ MFYWork.Toolbox.exe
└─ tools/
   └─ one-line-reader/
      ├─ tool.json
      └─ bin/
         └─ MFYWork.Tools.OneLineReader.exe
```

运行 `artifacts/app/MFYWork.Toolbox.exe`。工具箱只启动工具并观察进程退出；不承诺聚焦或强制关闭工具窗口。

## 添加工具

在 `tools/<工具名>/tool.json` 声明工具，并把发布后的可执行文件放在该目录的子目录中。入口路径必须是相对路径，不能越出工具目录。格式参考：

- [contracts/tool-manifest.schema.json](contracts/tool-manifest.schema.json)
- [contracts/tool-cli.md](contracts/tool-cli.md)
- [docs/tool-manifest.example.json](docs/tool-manifest.example.json)

工具可以使用 C#、Python、C++、Rust 或其他语言，但必须自行提供可执行启动器。

## 测试

```powershell
.\scripts\test.ps1
```

测试覆盖工具清单发现、路径穿越拒绝、重复 ID 拒绝和发布布局。
