using System.IO.Compression;
using System.Text;
using MFYWork.Toolbox.Services;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
string root = Path.Combine(
    Path.GetTempPath(),
    "MFYWork-shell-tests-" + Guid.NewGuid().ToString("N"));

try
{
    CreateTool(root, "good", ValidManifest("good-tool", "Good Tool", "bin/tool.exe"));
    CreateTool(root, "duplicate", ValidManifest("good-tool", "Duplicate Tool", "bin/tool.exe"));
    CreateTool(root, "escape", ValidManifest(
        "escape-tool", "Escape Tool", "bin/../../outside.exe"));

    ToolCatalogResult result = new ToolCatalog(root).Load();
    Assert(
        result.Tools.Count == 1,
        "只有有效工具应被发现；错误：" + String.Join(" | ", result.Errors));
    Assert(result.Tools[0].Manifest.Id == "good-tool", "有效工具 ID 错误");
    Assert(
        result.Errors.Count == 2,
        "重复 ID 和越界路径都应被拒绝；实际错误：" + String.Join(" | ", result.Errors));
    Assert(
        result.Tools[0].EntryPath.EndsWith(
            Path.Combine("bin", "tool.exe"),
            StringComparison.OrdinalIgnoreCase),
        "入口路径解析错误");

    string textPath = Path.Combine(root, "sample.txt");
    File.WriteAllText(textPath, "第一段\r\n\r\n第二段", new UTF8Encoding(false));
    Assert(
        MFYWork.DocumentLoader.Load(textPath) == "第一段　　第二段",
        "UTF-8 TXT 解析错误");

    string gbkPath = Path.Combine(root, "sample-gbk.txt");
    File.WriteAllBytes(gbkPath, Encoding.GetEncoding(936).GetBytes("中文 GBK\r\n第二行"));
    Assert(
        MFYWork.DocumentLoader.Load(gbkPath) == "中文 GBK　　第二行",
        "GBK TXT 解析错误");

    string epubPath = Path.Combine(root, "sample.epub");
    using (FileStream stream = File.Create(epubPath))
    using (ZipArchive archive = new(stream, ZipArchiveMode.Create))
    {
        WriteZipEntry(
            archive,
            "META-INF/container.xml",
            """
            <?xml version="1.0"?>
            <container xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
              <rootfiles>
                <rootfile full-path="OEBPS/content.opf" />
              </rootfiles>
            </container>
            """);
        WriteZipEntry(
            archive,
            "OEBPS/content.opf",
            """
            <?xml version="1.0"?>
            <package xmlns="http://www.idpf.org/2007/opf">
              <manifest>
                <item id="chapter" href="chapter.xhtml" media-type="application/xhtml+xml" />
              </manifest>
              <spine>
                <itemref idref="chapter" />
              </spine>
            </package>
            """);
        WriteZipEntry(
            archive,
            "OEBPS/chapter.xhtml",
            "<html><body><h1>章节</h1><p>正文 &amp; 结束</p></body></html>");
    }
    Assert(
        MFYWork.DocumentLoader.Load(epubPath) == "章节　　正文 & 结束",
        "EPUB 解析错误");

    Assert(
        MFYWork.ContrastColor.ForBackground(System.Drawing.Color.Black).GetBrightness() > 0.8f,
        "深色背景应使用浅色文字");
    Assert(
        MFYWork.ContrastColor.ForBackground(System.Drawing.Color.White).GetBrightness() < 0.2f,
        "浅色背景应使用深色文字");

    Console.WriteLine(
        "PASS: manifest validation, TXT encodings, EPUB parsing, contrast colors");
    return 0;
}
finally
{
    if (Directory.Exists(root))
    {
        Directory.Delete(root, true);
    }
}

static void CreateTool(string root, string folder, string manifest)
{
    string toolDirectory = Path.Combine(root, folder);
    string binDirectory = Path.Combine(toolDirectory, "bin");
    Directory.CreateDirectory(binDirectory);
    File.WriteAllText(Path.Combine(toolDirectory, "tool.json"), manifest);
    File.WriteAllText(Path.Combine(binDirectory, "tool.exe"), "");
}

static string ValidManifest(string id, string name, string entryPath)
{
    return $$"""
    {
      "schemaVersion": 1,
      "id": "{{id}}",
      "name": "{{name}}",
      "description": "Test tool",
      "version": "1.0.0",
      "minToolboxVersion": "1.0.0",
      "category": "Test",
      "entry": {
        "kind": "process",
        "path": "{{entryPath}}",
        "arguments": [],
        "workingDirectory": "."
      },
      "window": {
        "mode": "separate",
        "singleInstance": true,
        "showInTaskbar": true
      }
    }
    """;
}

static void WriteZipEntry(ZipArchive archive, string name, string content)
{
    ZipArchiveEntry entry = archive.CreateEntry(name);
    using StreamWriter writer = new(entry.Open(), new UTF8Encoding(false));
    writer.Write(content);
}

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}
