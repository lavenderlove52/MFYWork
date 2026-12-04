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

    string separatorPath = Path.Combine(root, "separator.txt");
    File.WriteAllText(
        separatorPath,
        "==========================================================\r\n正文标题",
        new UTF8Encoding(false));
    Assert(
        MFYWork.DocumentLoader.Load(separatorPath) == "正文标题",
        "装饰分隔线应被忽略");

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

    using (MFYWork.OneLineView largeTextView = new())
    {
        largeTextView.Size = new System.Drawing.Size(1000, 27);
        largeTextView.Font = new System.Drawing.Font("Microsoft YaHei UI", 12f);
        largeTextView.SetText(new string('=', 1_000_000), 0);
        int pageWidth = largeTextView.GetPageContentWidth(1000);
        Assert(pageWidth > 100 && pageWidth <= 1000, "大型文本的单行宽度测量失败");
    }

    string positionsPath = Path.Combine(root, "positions.dat");
    MFYWork.ReadingPositionStore positions = new(positionsPath);
    string firstBook = Path.Combine(root, "book-one.txt");
    string secondBook = Path.Combine(root, "book-two.txt");
    positions.SetPosition(firstBook, 123);
    positions.SetPosition(secondBook, 987);
    MFYWork.ReadingPositionStore reloadedPositions = new(positionsPath);
    Assert(reloadedPositions.GetPosition(firstBook) == 123, "第一本书的阅读位置未保存");
    Assert(reloadedPositions.GetPosition(secondBook) == 987, "第二本书的阅读位置未保存");

    const string searchText =
        "正文　　第一章 开始　　这里有关键词。　　第二章 后续　　关键词第二次出现。";
    var searchResults = MFYWork.ReaderSearch.Find(searchText, "关键词");
    var chapters = MFYWork.ReaderSearch.FindChapters(searchText);
    Assert(chapters.Count == 2, "章节列表数量错误");
    Assert(chapters[0].Title.Contains("第一章"), "第一章未识别");
    Assert(chapters[1].Title.Contains("第二章"), "第二章未识别");
    Assert(
        chapters[0].Percentage < chapters[1].Percentage,
        "章节百分比顺序错误");
    Assert(searchResults.Count == 2, "搜索结果数量错误");
    Assert(searchResults[0].Chapter.Contains("第一章"), "第一条搜索结果章节错误");
    Assert(searchResults[1].Chapter.Contains("第二章"), "第二条搜索结果章节错误");
    Assert(
        searchResults[0].Percentage < searchResults[1].Percentage,
        "搜索结果的百分比顺序错误");
    Assert(
        searchResults[0].Snippet.Contains("【关键词】"),
        "搜索摘要没有标记匹配词");

    Console.WriteLine(
        "PASS: manifests, text parsing, contrast colors, large text, positions, search");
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
