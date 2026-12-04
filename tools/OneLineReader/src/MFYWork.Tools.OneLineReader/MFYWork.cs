using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Mutex = System.Threading.Mutex;
using System.Windows.Forms;
using System.Xml;

namespace MFYWork
{
    internal static class Program
    {
        internal const string ReaderWindowTitle = "MFYWork 一行阅读器";
        private static readonly object DiagnosticLock = new object();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string className, string windowName);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);

        [STAThread]
        private static void Main(string[] args)
        {
            LogDiagnostic("PROCESS_START");
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(
                object sender,
                System.Threading.ThreadExceptionEventArgs eventArgs)
            {
                LogDiagnostic("UI_EXCEPTION", eventArgs.Exception);
                MessageBox.Show(
                    "阅读器遇到错误：" + eventArgs.Exception.Message,
                    "MFYWork 一行阅读器",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(
                object sender,
                UnhandledExceptionEventArgs eventArgs)
            {
                LogDiagnostic("UNHANDLED_EXCEPTION", eventArgs.ExceptionObject as Exception);
            };

            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            try
            {
                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            }
            catch
            {
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (Mutex instanceLock = new Mutex(
                true,
                @"Local\MFYWork.Tools.OneLineReader",
                out bool createdNew))
            {
                if (!createdNew)
                {
                    LogDiagnostic("SECOND_INSTANCE_EXIT");
                    IntPtr existingWindow = FindWindow(null, ReaderWindowTitle);
                    if (existingWindow != IntPtr.Zero)
                    {
                        ShowWindow(existingWindow, 9);
                        SetForegroundWindow(existingWindow);
                    }
                    return;
                }
                try
                {
                    Application.Run(new ReaderForm(FindInitialDocument(args)));
                    LogDiagnostic("NORMAL_EXIT");
                }
                catch (Exception exception)
                {
                    LogDiagnostic("STARTUP_EXCEPTION", exception);
                    throw;
                }
            }
        }

        internal static void LogDiagnostic(string eventName, Exception exception = null)
        {
            try
            {
                string dataDirectory = Environment.GetEnvironmentVariable("MFYWORK_DATA_DIR");
                if (String.IsNullOrWhiteSpace(dataDirectory))
                {
                    dataDirectory = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "MFYWork",
                        "tools",
                        "one-line-reader");
                }
                Directory.CreateDirectory(dataDirectory);

                StringBuilder text = new StringBuilder();
                text.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"));
                text.Append(" [");
                text.Append(eventName);
                text.Append("] pid=");
                text.Append(Environment.ProcessId);
                if (exception != null)
                {
                    text.Append(" ");
                    text.Append(exception.GetType().FullName);
                    text.Append(": ");
                    text.Append(exception.Message);
                    text.AppendLine();
                    text.Append(exception.StackTrace);
                }
                text.AppendLine();

                lock (DiagnosticLock)
                {
                    File.AppendAllText(
                        Path.Combine(dataDirectory, "diagnostics.log"),
                        text.ToString(),
                        new UTF8Encoding(false));
                }
            }
            catch
            {
            }
        }

        private static string FindInitialDocument(string[] args)
        {
            if (args == null || args.Length == 0)
            {
                return null;
            }

            int index = String.Equals(args[0], "--open", StringComparison.OrdinalIgnoreCase)
                ? 1
                : 0;
            if (args.Length > index && File.Exists(args[index]))
            {
                return Path.GetFullPath(args[index]);
            }
            return null;
        }
    }

    public static class ContrastColor
    {
        private static readonly Color LightText = Color.FromArgb(244, 244, 244);
        private static readonly Color DarkText = Color.FromArgb(18, 18, 18);

        public static Color ForBackground(Color background)
        {
            double luminance = RelativeLuminance(background);
            double lightContrast = (1.05) / (luminance + 0.05);
            double darkContrast = (luminance + 0.05) / 0.05;
            return lightContrast >= darkContrast ? LightText : DarkText;
        }

        private static double RelativeLuminance(Color color)
        {
            return 0.2126 * LinearChannel(color.R)
                + 0.7152 * LinearChannel(color.G)
                + 0.0722 * LinearChannel(color.B);
        }

        private static double LinearChannel(byte value)
        {
            double channel = value / 255d;
            return channel <= 0.03928
                ? channel / 12.92
                : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }
    }

    public sealed class ReadingPositionStore
    {
        private readonly string _path;
        private readonly Dictionary<string, int> _positions =
            new Dictionary<string, int>(StringComparer.Ordinal);

        public ReadingPositionStore(string path)
        {
            _path = path;
            Load();
        }

        public int GetPosition(string filePath)
        {
            int position;
            return _positions.TryGetValue(GetFileKey(filePath), out position)
                ? Math.Max(0, position)
                : 0;
        }

        public void SetPosition(string filePath, int position)
        {
            _positions[GetFileKey(filePath)] = Math.Max(0, position);
            Save();
        }

        public static string GetFileKey(string filePath)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(
                    Path.GetFullPath(filePath).ToUpperInvariant()));
                StringBuilder result = new StringBuilder(hash.Length * 2);
                foreach (byte item in hash)
                {
                    result.Append(item.ToString("x2"));
                }
                return result.ToString();
            }
        }

        private void Load()
        {
            try
            {
                if (!File.Exists(_path))
                {
                    return;
                }

                string[] lines = File.ReadAllLines(_path, Encoding.UTF8);
                if (lines.Length == 2 && IsHash(lines[0]))
                {
                    int legacyPosition;
                    if (Int32.TryParse(lines[1], out legacyPosition))
                    {
                        _positions[lines[0]] = Math.Max(0, legacyPosition);
                    }
                    return;
                }

                foreach (string line in lines)
                {
                    int separator = line.IndexOf('=');
                    if (separator <= 0 || separator == line.Length - 1)
                    {
                        continue;
                    }
                    string key = line.Substring(0, separator);
                    int position;
                    if (IsHash(key) && Int32.TryParse(line.Substring(separator + 1), out position))
                    {
                        _positions[key] = Math.Max(0, position);
                    }
                }
            }
            catch
            {
            }
        }

        private void Save()
        {
            string directory = Path.GetDirectoryName(_path);
            if (!String.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            List<string> lines = new List<string>();
            foreach (KeyValuePair<string, int> entry in _positions)
            {
                lines.Add(entry.Key + "=" + entry.Value);
            }

            string temporary = _path + ".tmp";
            File.WriteAllLines(temporary, lines.ToArray(), new UTF8Encoding(false));
            File.Move(temporary, _path, true);
        }

        private static bool IsHash(string value)
        {
            if (String.IsNullOrEmpty(value) || value.Length != 64)
            {
                return false;
            }
            foreach (char character in value)
            {
                if (!Uri.IsHexDigit(character))
                {
                    return false;
                }
            }
            return true;
        }
    }

    public sealed class ReaderSearchResult
    {
        public required int Position { get; init; }
        public required string Chapter { get; init; }
        public required string Snippet { get; init; }
        public required double Percentage { get; init; }
    }

    public sealed class ReaderChapter
    {
        public required int Position { get; init; }
        public required string Title { get; init; }
        public required double Percentage { get; init; }
    }

    public static class ReaderSearch
    {
        private const int MaximumResults = 1000;
        private static readonly Regex ChapterRegex = new Regex(
            @"(?:^|　　)((?:第[0-9零〇一二三四五六七八九十百千万两]+[章节回卷篇部集]|序章|楔子|尾声|番外|(?i:chapter\s+\d+))[^　]{0,50})(?=　　|$)",
            RegexOptions.Compiled);

        public static List<ReaderSearchResult> Find(string text, string keyword)
        {
            List<ReaderSearchResult> results = new List<ReaderSearchResult>();
            if (String.IsNullOrEmpty(text) || String.IsNullOrWhiteSpace(keyword))
            {
                return results;
            }

            List<ReaderChapter> chapters = FindChapters(text);
            int searchFrom = 0;
            while (searchFrom < text.Length && results.Count < MaximumResults)
            {
                int position = text.IndexOf(
                    keyword, searchFrom, StringComparison.CurrentCultureIgnoreCase);
                if (position < 0)
                {
                    break;
                }

                results.Add(new ReaderSearchResult
                {
                    Position = position,
                    Chapter = FindChapter(chapters, position),
                    Snippet = BuildSnippet(text, position, keyword.Length),
                    Percentage = text.Length == 0 ? 0d : position * 100d / text.Length
                });
                searchFrom = position + Math.Max(1, keyword.Length);
            }
            return results;
        }

        public static List<ReaderChapter> FindChapters(string text)
        {
            List<ReaderChapter> chapters = new List<ReaderChapter>();
            foreach (Match match in ChapterRegex.Matches(text))
            {
                string title = match.Groups[1].Value.Trim();
                if (title.Length > 60)
                {
                    title = title.Substring(0, 60) + "…";
                }
                int position = match.Groups[1].Index;
                chapters.Add(new ReaderChapter
                {
                    Position = position,
                    Title = title,
                    Percentage = text.Length == 0 ? 0d : position * 100d / text.Length
                });
            }
            return chapters;
        }

        public static string FindChapterTitle(List<ReaderChapter> chapters, int position)
        {
            int low = 0;
            int high = chapters.Count - 1;
            string title = "正文开头";
            while (low <= high)
            {
                int middle = low + (high - low) / 2;
                if (chapters[middle].Position <= position)
                {
                    title = chapters[middle].Title;
                    low = middle + 1;
                }
                else
                {
                    high = middle - 1;
                }
            }
            return title;
        }

        private static string FindChapter(List<ReaderChapter> chapters, int position)
        {
            return FindChapterTitle(chapters, position);
        }

        private static string BuildSnippet(string text, int position, int keywordLength)
        {
            int start = Math.Max(0, position - 42);
            int end = Math.Min(text.Length, position + keywordLength + 72);
            string before = text.Substring(start, position - start);
            string match = text.Substring(position, keywordLength);
            string after = text.Substring(position + keywordLength, end - position - keywordLength);
            string snippet = before + "【" + match + "】" + after;
            snippet = snippet.Replace("\r", " ").Replace("\n", " ").Trim();
            if (start > 0)
            {
                snippet = "…" + snippet;
            }
            if (end < text.Length)
            {
                snippet += "…";
            }
            return snippet;
        }

    }

    public static class DocumentLoader
    {
        private static readonly Regex ScriptAndStyleRegex =
            new Regex(@"(?is)<(script|style|head)\b[^>]*>.*?</\1\s*>", RegexOptions.Compiled);
        private static readonly Regex CommentRegex =
            new Regex(@"(?s)<!--.*?-->", RegexOptions.Compiled);
        private static readonly Regex BreakTagRegex =
            new Regex(@"(?i)<(?:br|/p|/div|/h[1-6]|/li|/tr|/section|/article|/blockquote)\b[^>]*>",
                RegexOptions.Compiled);
        private static readonly Regex TagRegex =
            new Regex(@"(?s)<[^>]+>", RegexOptions.Compiled);
        private static readonly Regex SpaceRegex =
            new Regex(@"[ \t\f\v\u00A0]+", RegexOptions.Compiled);
        private static readonly Regex SeparatorLineRegex =
            new Regex(@"^[=\-*_#~]{3,}$", RegexOptions.Compiled);

        public static string Load(string path)
        {
            if (String.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("文件路径为空。");
            }

            string extension = Path.GetExtension(path);
            string text;
            if (String.Equals(extension, ".txt", StringComparison.OrdinalIgnoreCase))
            {
                text = ReadTextFile(path);
            }
            else if (String.Equals(extension, ".epub", StringComparison.OrdinalIgnoreCase))
            {
                text = ReadEpub(path);
            }
            else
            {
                throw new NotSupportedException("只支持 TXT 和 EPUB。");
            }

            string normalized = NormalizeToSingleLine(text);
            if (String.IsNullOrWhiteSpace(normalized))
            {
                throw new InvalidDataException("文档中没有可显示的正文。");
            }
            return normalized;
        }

        private static string ReadTextFile(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            Encoding encoding = null;
            int start = 0;

            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                encoding = new UTF8Encoding(false, true);
                start = 3;
            }
            else if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                encoding = Encoding.Unicode;
                start = 2;
            }
            else if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                encoding = Encoding.BigEndianUnicode;
                start = 2;
            }

            if (encoding == null)
            {
                try
                {
                    encoding = new UTF8Encoding(false, true);
                    return encoding.GetString(bytes);
                }
                catch (DecoderFallbackException)
                {
                    try
                    {
                        encoding = Encoding.GetEncoding(54936);
                    }
                    catch
                    {
                        encoding = Encoding.GetEncoding(936);
                    }
                }
            }

            return encoding.GetString(bytes, start, bytes.Length - start).TrimStart('\uFEFF');
        }

        private static string ReadEpub(string path)
        {
            using (FileStream stream = File.OpenRead(path))
            using (ZipArchive archive = new ZipArchive(stream, ZipArchiveMode.Read, false, Encoding.UTF8))
            {
                Dictionary<string, ZipArchiveEntry> entries =
                    new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    entries[NormalizeArchivePath(entry.FullName)] = entry;
                }

                List<string> orderedParts = GetSpineParts(entries);
                if (orderedParts.Count == 0)
                {
                    List<string> fallback = new List<string>();
                    foreach (string name in entries.Keys)
                    {
                        if (IsHtmlPart(name))
                        {
                            fallback.Add(name);
                        }
                    }
                    fallback.Sort(StringComparer.OrdinalIgnoreCase);
                    orderedParts = fallback;
                }

                StringBuilder book = new StringBuilder();
                foreach (string partName in orderedParts)
                {
                    ZipArchiveEntry entry;
                    if (!entries.TryGetValue(partName, out entry) || entry.Length == 0)
                    {
                        continue;
                    }

                    string html;
                    using (StreamReader reader = new StreamReader(entry.Open(), Encoding.UTF8, true))
                    {
                        html = reader.ReadToEnd();
                    }

                    string text = HtmlToText(html);
                    if (!String.IsNullOrWhiteSpace(text))
                    {
                        book.AppendLine(text);
                    }
                }

                return book.ToString();
            }
        }

        private static List<string> GetSpineParts(Dictionary<string, ZipArchiveEntry> entries)
        {
            List<string> result = new List<string>();
            try
            {
                ZipArchiveEntry containerEntry;
                if (!entries.TryGetValue("META-INF/container.xml", out containerEntry))
                {
                    return result;
                }

                XmlDocument container = LoadXml(containerEntry);
                string opfPath = null;
                foreach (XmlNode node in container.GetElementsByTagName("*"))
                {
                    XmlElement element = node as XmlElement;
                    if (element != null && element.LocalName == "rootfile")
                    {
                        opfPath = element.GetAttribute("full-path");
                        if (!String.IsNullOrWhiteSpace(opfPath))
                        {
                            break;
                        }
                    }
                }

                if (String.IsNullOrWhiteSpace(opfPath))
                {
                    return result;
                }

                opfPath = NormalizeArchivePath(opfPath);
                ZipArchiveEntry opfEntry;
                if (!entries.TryGetValue(opfPath, out opfEntry))
                {
                    return result;
                }

                XmlDocument opf = LoadXml(opfEntry);
                Dictionary<string, string> manifest =
                    new Dictionary<string, string>(StringComparer.Ordinal);
                List<string> spineIds = new List<string>();

                foreach (XmlNode node in opf.GetElementsByTagName("*"))
                {
                    XmlElement element = node as XmlElement;
                    if (element == null)
                    {
                        continue;
                    }

                    if (element.LocalName == "item")
                    {
                        string id = element.GetAttribute("id");
                        string href = element.GetAttribute("href");
                        if (!String.IsNullOrWhiteSpace(id) && !String.IsNullOrWhiteSpace(href))
                        {
                            manifest[id] = ResolvePartPath(opfPath, href);
                        }
                    }
                    else if (element.LocalName == "itemref")
                    {
                        string idref = element.GetAttribute("idref");
                        if (!String.IsNullOrWhiteSpace(idref))
                        {
                            spineIds.Add(idref);
                        }
                    }
                }

                foreach (string id in spineIds)
                {
                    string part;
                    if (manifest.TryGetValue(id, out part) && IsHtmlPart(part))
                    {
                        result.Add(part);
                    }
                }
            }
            catch
            {
                result.Clear();
            }
            return result;
        }

        private static XmlDocument LoadXml(ZipArchiveEntry entry)
        {
            XmlDocument document = new XmlDocument();
            document.XmlResolver = null;
            using (StreamReader reader = new StreamReader(entry.Open(), Encoding.UTF8, true))
            {
                document.LoadXml(reader.ReadToEnd());
            }
            return document;
        }

        private static string ResolvePartPath(string basePart, string href)
        {
            string cleanHref = href.Split('#')[0];
            int query = cleanHref.IndexOf('?');
            if (query >= 0)
            {
                cleanHref = cleanHref.Substring(0, query);
            }
            cleanHref = Uri.UnescapeDataString(cleanHref).Replace('\\', '/');

            int slash = basePart.LastIndexOf('/');
            string combined = (slash >= 0 ? basePart.Substring(0, slash + 1) : "") + cleanHref;
            if (combined.StartsWith("/", StringComparison.Ordinal))
            {
                combined = combined.Substring(1);
            }

            List<string> parts = new List<string>();
            foreach (string part in combined.Split('/'))
            {
                if (part.Length == 0 || part == ".")
                {
                    continue;
                }
                if (part == "..")
                {
                    if (parts.Count > 0)
                    {
                        parts.RemoveAt(parts.Count - 1);
                    }
                }
                else
                {
                    parts.Add(part);
                }
            }
            return String.Join("/", parts.ToArray());
        }

        private static string NormalizeArchivePath(string path)
        {
            return Uri.UnescapeDataString((path ?? "").Replace('\\', '/')).TrimStart('/');
        }

        private static bool IsHtmlPart(string path)
        {
            return path.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".htm", StringComparison.OrdinalIgnoreCase);
        }

        private static string HtmlToText(string html)
        {
            string value = CommentRegex.Replace(html ?? "", " ");
            value = ScriptAndStyleRegex.Replace(value, " ");
            value = BreakTagRegex.Replace(value, "\n");
            value = TagRegex.Replace(value, " ");
            return WebUtility.HtmlDecode(value);
        }

        private static string NormalizeToSingleLine(string text)
        {
            string value = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace("\0", "");
            string[] lines = value.Split('\n');
            StringBuilder result = new StringBuilder(value.Length);

            foreach (string sourceLine in lines)
            {
                string line = SpaceRegex.Replace(sourceLine, " ").Trim();
                if (line.Length == 0)
                {
                    continue;
                }
                if (SeparatorLineRegex.IsMatch(line))
                {
                    continue;
                }
                if (result.Length > 0)
                {
                    result.Append("　　");
                }
                result.Append(line);
            }
            return result.ToString();
        }
    }

    public sealed class OneLineView : Control
    {
        private const TextFormatFlags DrawFlags =
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding |
            TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
        public const int TextSidePadding = 6;
        private const int MaximumMeasureCharacters = 4096;

        private string _text = "";
        private int _offset;

        public OneLineView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.UserPaint |
                     ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.SizeAll;
            BackColor = Color.Black;
            ForeColor = Color.White;
            Font = new Font("Microsoft YaHei UI", 16f, FontStyle.Regular, GraphicsUnit.Point);
        }

        [System.ComponentModel.DesignerSerializationVisibility(
            System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int Offset
        {
            get { return _offset; }
            set
            {
                if (_text.Length == 0)
                {
                    _offset = 0;
                }
                else
                {
                    _offset = Math.Max(0, Math.Min(value, _text.Length - 1));
                }
                Invalidate();
            }
        }

        public int TextLength
        {
            get { return _text.Length; }
        }

        public string DisplayText
        {
            get { return _text; }
        }

        public int GetPageContentWidth(int maximumWindowWidth)
        {
            using (Graphics graphics = CreateGraphics())
            {
                string value;
                if (_text.Length == 0)
                {
                    value = "右键打开 TXT / EPUB";
                }
                else
                {
                    int end = FindVisibleEnd(
                        graphics,
                        _offset,
                        Math.Max(1, maximumWindowWidth - TextSidePadding * 2));
                    value = _text.Substring(_offset, Math.Max(0, end - _offset));
                }
                return MeasureWidth(graphics, value);
            }
        }

        public int GetVisibleCharacterCount(int maximumWindowWidth)
        {
            if (_text.Length == 0)
            {
                return 0;
            }
            using (Graphics graphics = CreateGraphics())
            {
                int end = FindVisibleEnd(
                    graphics,
                    0,
                    Math.Max(1, maximumWindowWidth - TextSidePadding * 2));
                return Math.Max(1, end);
            }
        }

        public void SetText(string text, int offset)
        {
            _text = text ?? "";
            _offset = _text.Length == 0 ? 0 : Math.Max(0, Math.Min(offset, _text.Length - 1));
            Invalidate();
        }

        public void ClearText()
        {
            _text = "";
            _offset = 0;
            Invalidate();
        }

        public void NextPage()
        {
            if (_text.Length == 0)
            {
                return;
            }
            using (Graphics graphics = CreateGraphics())
            {
                int end = FindVisibleEnd(graphics, _offset);
                int next = Math.Max(_offset + 1, end);
                _offset = Math.Min(next, _text.Length - 1);
            }
            Invalidate();
        }

        public void PreviousPage()
        {
            if (_text.Length == 0 || _offset == 0)
            {
                return;
            }
            using (Graphics graphics = CreateGraphics())
            {
                _offset = FindPageStart(graphics, _offset);
            }
            Invalidate();
        }

        public void GoHome()
        {
            _offset = 0;
            Invalidate();
        }

        public void GoEnd()
        {
            if (_text.Length == 0)
            {
                return;
            }
            using (Graphics graphics = CreateGraphics())
            {
                _offset = FindPageStart(graphics, _text.Length);
            }
            Invalidate();
        }

        public void SeekToFraction(double fraction)
        {
            if (_text.Length == 0)
            {
                return;
            }
            double safe = Math.Max(0d, Math.Min(1d, fraction));
            _offset = Math.Min(_text.Length - 1, (int)(_text.Length * safe));
            Invalidate();
        }

        public int FindNext(string keyword, int startAt)
        {
            if (String.IsNullOrEmpty(keyword) || String.IsNullOrEmpty(_text))
            {
                return -1;
            }
            int start = Math.Max(0, Math.Min(startAt, _text.Length));
            int found = _text.IndexOf(keyword, start, StringComparison.CurrentCultureIgnoreCase);
            if (found < 0 && start > 0)
            {
                found = _text.IndexOf(keyword, 0, StringComparison.CurrentCultureIgnoreCase);
            }
            return found;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            e.Graphics.SmoothingMode = SmoothingMode.None;

            if (_text.Length == 0)
            {
                TextRenderer.DrawText(
                    e.Graphics,
                    "右键打开 TXT / EPUB",
                    Font,
                    new Rectangle(
                        TextSidePadding,
                        0,
                        Math.Max(1, Width - TextSidePadding * 2),
                        Height),
                    Color.FromArgb(150, ForeColor),
                    BackColor,
                    DrawFlags);
                return;
            }

            int end = FindVisibleEnd(e.Graphics, _offset);
            string visible = _text.Substring(_offset, Math.Max(0, end - _offset));
            Rectangle bounds = new Rectangle(
                TextSidePadding,
                0,
                Math.Max(1, Width - TextSidePadding * 2),
                Height);
            TextRenderer.DrawText(e.Graphics, visible, Font, bounds, ForeColor, BackColor, DrawFlags);
        }

        private int AvailableWidth
        {
            get { return Math.Max(1, Width - TextSidePadding * 2); }
        }

        private int MeasureWidth(Graphics graphics, string value)
        {
            if (String.IsNullOrEmpty(value))
            {
                return 0;
            }
            return TextRenderer.MeasureText(
                graphics,
                value,
                Font,
                new Size(Int32.MaxValue, Math.Max(1, Height)),
                DrawFlags).Width;
        }

        private int FindVisibleEnd(Graphics graphics, int start)
        {
            return FindVisibleEnd(graphics, start, AvailableWidth);
        }

        private int FindVisibleEnd(Graphics graphics, int start, int width)
        {
            if (start >= _text.Length)
            {
                return _text.Length;
            }

            int remaining = _text.Length - start;
            int low = 1;
            int high = Math.Min(remaining, MaximumMeasureCharacters);
            int best = 0;
            while (low <= high)
            {
                int middle = low + (high - low) / 2;
                int candidate = SafeBoundary(start, middle, false);
                if (candidate == 0)
                {
                    candidate = SafeBoundary(start, middle, true);
                }

                string value = _text.Substring(start, candidate);
                if (MeasureWidth(graphics, value) <= width)
                {
                    best = Math.Max(best, candidate);
                    low = middle + 1;
                }
                else
                {
                    high = middle - 1;
                }
            }

            if (best == 0)
            {
                best = _text.Length - start > 1 && Char.IsHighSurrogate(_text[start]) ? 2 : 1;
            }
            return Math.Min(_text.Length, start + best);
        }

        private int FindPageStart(Graphics graphics, int end)
        {
            if (end <= 0)
            {
                return 0;
            }

            int low = 0;
            int high = end;
            int best = end;
            int width = AvailableWidth;
            int searchStart = Math.Max(0, end - MaximumMeasureCharacters);
            while (low <= high)
            {
                int middle = low + (high - low) / 2;
                if (middle < searchStart)
                {
                    low = searchStart;
                    continue;
                }
                int candidate = middle;
                while (candidate > 0 && candidate < _text.Length
                    && Char.IsLowSurrogate(_text[candidate]))
                {
                    candidate--;
                }
                string value = _text.Substring(candidate, end - candidate);
                if (MeasureWidth(graphics, value) <= width)
                {
                    best = candidate;
                    high = middle - 1;
                }
                else
                {
                    low = middle + 1;
                }
            }

            if (best >= end)
            {
                best = Math.Max(0, end - 1);
            }
            if (best > 0 && Char.IsLowSurrogate(_text[best]))
            {
                best--;
            }
            return best;
        }

        private int SafeBoundary(int start, int length, bool forceOne)
        {
            int position = start + length;
            if (position <= 0 || position >= _text.Length)
            {
                return length;
            }

            while (position > start && Char.IsLowSurrogate(_text[position]))
            {
                position--;
            }
            int safeLength = position - start;
            if (safeLength == 0 && forceOne)
            {
                safeLength = 1;
                if (_text.Length - start > 1 && Char.IsHighSurrogate(_text[start]))
                {
                    safeLength = 2;
                }
            }
            return safeLength;
        }
    }

    internal sealed class ColorMagnifierForm : Form
    {
        private const int Zoom = 8;
        private const int SampleWidth = 31;
        private const int SampleHeight = 17;
        private const int ImageWidth = SampleWidth * Zoom;
        private const int ImageHeight = SampleHeight * Zoom;
        private const int InfoHeight = 46;
        private const int NoActivate = 0x08000000;
        private const int ToolWindow = 0x00000080;

        private Point _samplePoint;
        private Color _sampleColor = Color.Black;

        public ColorMagnifierForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = Color.FromArgb(24, 27, 32);
            ClientSize = new Size(ImageWidth + 2, ImageHeight + InfoHeight + 2);
            DoubleBuffered = true;
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.UserPaint,
                true);
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                parameters.ExStyle |= NoActivate | ToolWindow;
                return parameters;
            }
        }

        public void UpdateSample(Point screenPoint, Color color)
        {
            _samplePoint = screenPoint;
            _sampleColor = color;
            Location = ChooseLocation(screenPoint);
            if (!Visible)
            {
                Show();
            }
            TopMost = true;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.Clear(Color.FromArgb(24, 27, 32));

            int sourceLeft = _samplePoint.X - SampleWidth / 2;
            int sourceTop = _samplePoint.Y - SampleHeight / 2;
            Rectangle source = new Rectangle(
                sourceLeft, sourceTop, SampleWidth, SampleHeight);
            Rectangle screen = Screen.FromPoint(_samplePoint).Bounds;
            Rectangle visible = Rectangle.Intersect(source, screen);

            if (visible.Width > 0 && visible.Height > 0)
            {
                using (Bitmap capture = new Bitmap(visible.Width, visible.Height))
                {
                    using (Graphics captureGraphics = Graphics.FromImage(capture))
                    {
                        captureGraphics.CopyFromScreen(
                            visible.Location,
                            Point.Empty,
                            visible.Size,
                            CopyPixelOperation.SourceCopy);
                    }

                    int destinationX = 1 + (visible.Left - source.Left) * Zoom;
                    int destinationY = 1 + (visible.Top - source.Top) * Zoom;
                    Rectangle destination = new Rectangle(
                        destinationX,
                        destinationY,
                        visible.Width * Zoom,
                        visible.Height * Zoom);
                    using (System.Drawing.Imaging.ImageAttributes attributes =
                        new System.Drawing.Imaging.ImageAttributes())
                    {
                        attributes.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
                        e.Graphics.InterpolationMode =
                            System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                        e.Graphics.PixelOffsetMode =
                            System.Drawing.Drawing2D.PixelOffsetMode.Half;
                        e.Graphics.DrawImage(
                            capture,
                            destination,
                            0,
                            0,
                            capture.Width,
                            capture.Height,
                            GraphicsUnit.Pixel,
                            attributes);
                    }
                }
            }

            using (Pen gridPen = new Pen(Color.FromArgb(45, 255, 255, 255)))
            {
                for (int x = 0; x <= SampleWidth; x++)
                {
                    int pixelX = 1 + x * Zoom;
                    e.Graphics.DrawLine(gridPen, pixelX, 1, pixelX, ImageHeight + 1);
                }
                for (int y = 0; y <= SampleHeight; y++)
                {
                    int pixelY = 1 + y * Zoom;
                    e.Graphics.DrawLine(gridPen, 1, pixelY, ImageWidth + 1, pixelY);
                }
            }

            int centerX = 1 + (SampleWidth / 2) * Zoom + Zoom / 2;
            int centerY = 1 + (SampleHeight / 2) * Zoom + Zoom / 2;
            using (Pen shadowPen = new Pen(Color.FromArgb(190, 0, 0, 0), 3f))
            using (Pen crosshairPen = new Pen(Color.White, 1f))
            {
                e.Graphics.DrawLine(
                    shadowPen, centerX - 19, centerY, centerX + 19, centerY);
                e.Graphics.DrawLine(
                    shadowPen, centerX, centerY - 19, centerX, centerY + 19);
                e.Graphics.DrawLine(
                    crosshairPen, centerX - 17, centerY, centerX + 17, centerY);
                e.Graphics.DrawLine(
                    crosshairPen, centerX, centerY - 17, centerX, centerY + 17);
            }

            int infoTop = ImageHeight + 2;
            using (SolidBrush swatch = new SolidBrush(_sampleColor))
            {
                e.Graphics.FillRectangle(swatch, 9, infoTop + 9, 26, 26);
            }
            using (Pen swatchBorder = new Pen(Color.FromArgb(190, 255, 255, 255)))
            {
                e.Graphics.DrawRectangle(swatchBorder, 9, infoTop + 9, 25, 25);
            }

            string text = String.Format(
                "RGB({0}, {1}, {2})   #{0:X2}{1:X2}{2:X2}",
                _sampleColor.R,
                _sampleColor.G,
                _sampleColor.B);
            using (Font font = new Font("Consolas", 9f, FontStyle.Bold))
            using (SolidBrush textBrush = new SolidBrush(Color.FromArgb(238, 242, 247)))
            {
                e.Graphics.DrawString(
                    text,
                    font,
                    textBrush,
                    new PointF(44, infoTop + 13));
            }

            using (Pen border = new Pen(Color.FromArgb(130, 145, 165)))
            {
                e.Graphics.DrawRectangle(
                    border,
                    0,
                    0,
                    ClientSize.Width - 1,
                    ClientSize.Height - 1);
            }
        }

        private Point ChooseLocation(Point cursor)
        {
            Rectangle work = Screen.FromPoint(cursor).WorkingArea;
            const int offset = 26;
            int x = cursor.X + offset;
            int y = cursor.Y + offset;
            if (x + Width > work.Right)
            {
                x = cursor.X - Width - offset;
            }
            if (y + Height > work.Bottom)
            {
                y = cursor.Y - Height - offset;
            }
            x = Math.Max(work.Left, Math.Min(x, work.Right - Width));
            y = Math.Max(work.Top, Math.Min(y, work.Bottom - Height));
            return new Point(x, y);
        }
    }

    internal sealed class PromptForm : Form
    {
        private readonly TextBox _input;

        public PromptForm(string title, string label, string initialValue)
        {
            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(390, 132);
            Font = new Font("Microsoft YaHei UI", 9f);

            Label caption = new Label();
            caption.Text = label;
            caption.AutoSize = true;
            caption.Location = new Point(16, 16);
            Controls.Add(caption);

            _input = new TextBox();
            _input.Text = initialValue ?? "";
            _input.Location = new Point(16, 44);
            _input.Width = 358;
            _input.SelectAll();
            Controls.Add(_input);

            Button cancel = new Button();
            cancel.Text = "取消";
            cancel.DialogResult = DialogResult.Cancel;
            cancel.Location = new Point(218, 85);
            cancel.Size = new Size(75, 28);
            Controls.Add(cancel);

            Button ok = new Button();
            ok.Text = "确定";
            ok.DialogResult = DialogResult.OK;
            ok.Location = new Point(299, 85);
            ok.Size = new Size(75, 28);
            Controls.Add(ok);

            AcceptButton = ok;
            CancelButton = cancel;
        }

        public string Value
        {
            get { return _input.Text; }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _input.Focus();
            _input.SelectAll();
        }
    }

    internal sealed class SearchDialog : Form
    {
        private readonly string _text;
        private readonly TextBox _input;
        private readonly ListView _results;
        private readonly Label _summary;
        private readonly Button _jumpButton;

        public SearchDialog(string text, string initialKeyword)
        {
            _text = text ?? "";
            Text = "搜索";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(980, 590);
            Font = new Font("Microsoft YaHei UI", 9f);

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.Padding = new Padding(18, 16, 18, 16);
            root.ColumnCount = 1;
            root.RowCount = 3;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(root);

            TableLayoutPanel searchRow = new TableLayoutPanel();
            searchRow.Dock = DockStyle.Fill;
            searchRow.AutoSize = true;
            searchRow.Margin = new Padding(0, 0, 0, 12);
            searchRow.ColumnCount = 3;
            searchRow.RowCount = 1;
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76f));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100f));
            searchRow.RowStyles.Add(new RowStyle(SizeType.Absolute, 32f));
            root.Controls.Add(searchRow, 0, 0);

            Label caption = new Label();
            caption.Text = "关键词";
            caption.AutoSize = true;
            caption.Anchor = AnchorStyles.Left;
            caption.Margin = new Padding(0, 0, 12, 0);
            searchRow.Controls.Add(caption, 0, 0);

            _input = new TextBox();
            _input.Dock = DockStyle.Fill;
            _input.Margin = new Padding(0, 4, 12, 4);
            _input.Text = initialKeyword ?? "";
            _input.KeyDown += SearchKeyDown;
            searchRow.Controls.Add(_input, 1, 0);

            Button searchButton = new Button();
            searchButton.Text = "搜索";
            searchButton.Dock = DockStyle.Fill;
            searchButton.Margin = new Padding(0, 2, 0, 2);
            searchButton.Click += delegate { PerformSearch(); };
            searchRow.Controls.Add(searchButton, 2, 0);

            _results = new ListView();
            _results.Dock = DockStyle.Fill;
            _results.Margin = new Padding(0);
            _results.View = View.Details;
            _results.FullRowSelect = true;
            _results.HideSelection = false;
            _results.MultiSelect = false;
            _results.Columns.Add("章节", 190);
            _results.Columns.Add("匹配内容", 633);
            _results.Columns.Add("位置", 100);
            _results.DoubleClick += delegate { OpenSelected(); };
            _results.KeyDown += ResultsKeyDown;
            root.Controls.Add(_results, 0, 1);

            TableLayoutPanel footer = new TableLayoutPanel();
            footer.Dock = DockStyle.Fill;
            footer.AutoSize = true;
            footer.Margin = new Padding(0, 12, 0, 0);
            footer.ColumnCount = 3;
            footer.RowCount = 1;
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96f));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96f));
            footer.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
            root.Controls.Add(footer, 0, 2);

            _summary = new Label();
            _summary.Text = "输入关键词开始搜索";
            _summary.AutoEllipsis = true;
            _summary.Dock = DockStyle.Fill;
            _summary.TextAlign = ContentAlignment.MiddleLeft;
            _summary.Margin = new Padding(0, 0, 12, 0);
            footer.Controls.Add(_summary, 0, 0);

            _jumpButton = new Button();
            _jumpButton.Text = "跳转";
            _jumpButton.Enabled = false;
            _jumpButton.Dock = DockStyle.Fill;
            _jumpButton.Margin = new Padding(2);
            _jumpButton.Click += delegate { OpenSelected(); };
            footer.Controls.Add(_jumpButton, 1, 0);

            Button cancelButton = new Button();
            cancelButton.Text = "取消";
            cancelButton.DialogResult = DialogResult.Cancel;
            cancelButton.Dock = DockStyle.Fill;
            cancelButton.Margin = new Padding(2);
            footer.Controls.Add(cancelButton, 2, 0);

            CancelButton = cancelButton;
            Shown += delegate
            {
                _input.Focus();
                _input.SelectAll();
                if (!String.IsNullOrWhiteSpace(_input.Text))
                {
                    PerformSearch();
                }
            };
        }

        public int SelectedPosition { get; private set; } = -1;
        public string SelectedLocation { get; private set; } = "";
        public string Keyword
        {
            get { return _input.Text.Trim(); }
        }

        private void PerformSearch()
        {
            string keyword = _input.Text.Trim();
            _results.BeginUpdate();
            try
            {
                _results.Items.Clear();
                if (keyword.Length == 0)
                {
                    _summary.Text = "请输入关键词";
                    _jumpButton.Enabled = false;
                    return;
                }

                List<ReaderSearchResult> matches = ReaderSearch.Find(_text, keyword);
                foreach (ReaderSearchResult match in matches)
                {
                    ListViewItem item = new ListViewItem(match.Chapter);
                    item.SubItems.Add(match.Snippet);
                    item.SubItems.Add(FormatPercentage(match.Percentage));
                    item.Tag = match;
                    _results.Items.Add(item);
                }

                if (_results.Items.Count > 0)
                {
                    _results.Items[0].Selected = true;
                    _results.Items[0].Focused = true;
                    _jumpButton.Enabled = true;
                }
                else
                {
                    _jumpButton.Enabled = false;
                }
                _summary.Text = matches.Count == 0
                    ? "没有找到匹配内容"
                    : matches.Count >= 1000
                    ? "已显示前 1000 条结果，双击或按回车跳转"
                    : "找到 " + matches.Count + " 条结果，双击或按回车跳转";
            }
            finally
            {
                _results.EndUpdate();
            }
        }

        private void OpenSelected()
        {
            if (_results.SelectedItems.Count == 0)
            {
                return;
            }

            ListViewItem item = _results.SelectedItems[0];
            ReaderSearchResult match = item.Tag as ReaderSearchResult;
            if (match == null)
            {
                return;
            }
            SelectedPosition = match.Position;
            SelectedLocation = match.Chapter + " · " + FormatPercentage(match.Percentage);
            DialogResult = DialogResult.OK;
            Close();
        }

        private static string FormatPercentage(double percentage)
        {
            return percentage < 1d
                ? percentage.ToString("0.0000") + "%"
                : percentage.ToString("0.00") + "%";
        }

        private void SearchKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                PerformSearch();
            }
        }

        private void ResultsKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                OpenSelected();
            }
        }
    }

    internal sealed class JumpDialog : Form
    {
        private readonly string _text;
        private readonly List<ReaderChapter> _chapters;
        private readonly NumericUpDown _percentage;
        private readonly TextBox _chapterFilter;
        private readonly ListView _chapterList;
        private readonly Label _chapterCount;
        private readonly Label _currentLocation;
        private readonly Label _targetPage;
        private readonly int _currentPosition;
        private readonly int _pageCapacity;
        private readonly int _totalPages;
        private bool _updatingChapterList;

        public JumpDialog(string text, int currentPosition, int charactersPerPage)
        {
            _text = text ?? "";
            _currentPosition = Math.Max(0, Math.Min(currentPosition, Math.Max(0, _text.Length - 1)));
            _chapters = ReaderSearch.FindChapters(_text);
            _pageCapacity = Math.Max(1, charactersPerPage);
            _totalPages = Math.Max(1, (_text.Length + _pageCapacity - 1) / _pageCapacity);

            Text = "跳到章节或百分比";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(760, 640);
            Font = new Font("Microsoft YaHei UI", 9f);

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.Padding = new Padding(18, 16, 18, 16);
            root.ColumnCount = 1;
            root.RowCount = 6;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(root);

            TableLayoutPanel percentageRow = new TableLayoutPanel();
            percentageRow.Dock = DockStyle.Fill;
            percentageRow.AutoSize = true;
            percentageRow.Margin = new Padding(0, 0, 0, 8);
            percentageRow.ColumnCount = 4;
            percentageRow.RowCount = 1;
            percentageRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76f));
            percentageRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150f));
            percentageRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112f));
            percentageRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            percentageRow.RowStyles.Add(new RowStyle(SizeType.Absolute, 32f));
            root.Controls.Add(percentageRow, 0, 0);

            Label percentageLabel = new Label();
            percentageLabel.Text = "百分比";
            percentageLabel.AutoSize = true;
            percentageLabel.Anchor = AnchorStyles.Left;
            percentageLabel.Margin = new Padding(0, 0, 12, 0);
            percentageRow.Controls.Add(percentageLabel, 0, 0);

            _percentage = new NumericUpDown();
            _percentage.Dock = DockStyle.Fill;
            _percentage.Minimum = 0m;
            _percentage.Maximum = 100m;
            _percentage.DecimalPlaces = 2;
            _percentage.Increment = 1m;
            _percentage.Margin = new Padding(0, 4, 12, 4);
            _percentage.Value = _text.Length == 0
                ? 0m
                : Math.Min(100m, Math.Round(
                    _currentPosition * 100m / _text.Length,
                    2,
                    MidpointRounding.AwayFromZero));
            _percentage.ValueChanged += delegate { UpdateTargetPage(); };
            _percentage.KeyDown += PercentageKeyDown;
            percentageRow.Controls.Add(_percentage, 1, 0);

            Button percentageButton = new Button();
            percentageButton.Text = "跳转";
            percentageButton.Dock = DockStyle.Fill;
            percentageButton.Margin = new Padding(0, 2, 12, 2);
            percentageButton.Click += delegate { JumpByPercentage(); };
            percentageRow.Controls.Add(percentageButton, 2, 0);

            _targetPage = new Label();
            _targetPage.AutoSize = true;
            _targetPage.Anchor = AnchorStyles.Left;
            _targetPage.Margin = new Padding(12, 0, 0, 0);
            percentageRow.Controls.Add(_targetPage, 3, 0);

            _currentLocation = new Label();
            string currentChapter = ReaderSearch.FindChapterTitle(_chapters, _currentPosition);
            _currentLocation.Text = "当前：" + currentChapter + " · "
                + _percentage.Value.ToString("0.00") + "% · "
                + "第 " + GetPageNumber(_currentPosition) + " / " + _totalPages + " 页";
            _currentLocation.AutoSize = false;
            _currentLocation.AutoEllipsis = false;
            _currentLocation.Dock = DockStyle.Fill;
            _currentLocation.TextAlign = ContentAlignment.MiddleLeft;
            _currentLocation.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            _currentLocation.Margin = new Padding(0, 0, 0, 8);
            root.Controls.Add(_currentLocation, 0, 1);

            Label hint = new Label();
            hint.Text = "输入章节名称或编号筛选，双击或回车跳转。";
            hint.AutoSize = true;
            hint.ForeColor = Color.FromArgb(90, 90, 90);
            hint.Margin = new Padding(0, 0, 0, 10);
            root.Controls.Add(hint, 0, 2);

            TableLayoutPanel chapterRow = new TableLayoutPanel();
            chapterRow.Dock = DockStyle.Fill;
            chapterRow.AutoSize = true;
            chapterRow.Margin = new Padding(0, 0, 0, 8);
            chapterRow.ColumnCount = 2;
            chapterRow.RowCount = 1;
            chapterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76f));
            chapterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            chapterRow.RowStyles.Add(new RowStyle(SizeType.Absolute, 32f));
            root.Controls.Add(chapterRow, 0, 3);

            Label chapterLabel = new Label();
            chapterLabel.Text = "章节";
            chapterLabel.AutoSize = true;
            chapterLabel.Anchor = AnchorStyles.Left;
            chapterLabel.Margin = new Padding(0, 0, 12, 0);
            chapterRow.Controls.Add(chapterLabel, 0, 0);

            _chapterFilter = new TextBox();
            _chapterFilter.Dock = DockStyle.Fill;
            _chapterFilter.Margin = new Padding(0, 4, 0, 4);
            _chapterFilter.TextChanged += delegate { RefreshChapterList(); };
            _chapterFilter.KeyDown += ChapterFilterKeyDown;
            chapterRow.Controls.Add(_chapterFilter, 1, 0);

            _chapterList = new ListView();
            _chapterList.Dock = DockStyle.Fill;
            _chapterList.Margin = new Padding(0);
            _chapterList.View = View.Details;
            _chapterList.FullRowSelect = true;
            _chapterList.HideSelection = false;
            _chapterList.MultiSelect = false;
            _chapterList.Columns.Add("章节名称", 560);
            _chapterList.Columns.Add("全书位置", 120);
            _chapterList.DoubleClick += delegate { JumpByChapter(); };
            _chapterList.KeyDown += ChapterListKeyDown;
            _chapterList.SelectedIndexChanged += delegate { UpdateChapterSelection(); };
            root.Controls.Add(_chapterList, 0, 4);

            TableLayoutPanel footer = new TableLayoutPanel();
            footer.Dock = DockStyle.Fill;
            footer.AutoSize = true;
            footer.Margin = new Padding(0, 12, 0, 0);
            footer.ColumnCount = 3;
            footer.RowCount = 1;
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96f));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96f));
            footer.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
            root.Controls.Add(footer, 0, 5);

            _chapterCount = new Label();
            _chapterCount.AutoEllipsis = true;
            _chapterCount.TextAlign = ContentAlignment.MiddleLeft;
            _chapterCount.Dock = DockStyle.Fill;
            _chapterCount.Margin = new Padding(0, 0, 12, 0);
            footer.Controls.Add(_chapterCount, 0, 0);

            Button chapterButton = new Button();
            chapterButton.Text = "跳转";
            chapterButton.Dock = DockStyle.Fill;
            chapterButton.Margin = new Padding(2);
            chapterButton.Click += delegate { JumpByChapter(); };
            footer.Controls.Add(chapterButton, 1, 0);

            Button cancelButton = new Button();
            cancelButton.Text = "取消";
            cancelButton.DialogResult = DialogResult.Cancel;
            cancelButton.Dock = DockStyle.Fill;
            cancelButton.Margin = new Padding(2);
            footer.Controls.Add(cancelButton, 2, 0);
            CancelButton = cancelButton;

            RefreshChapterList();
            UpdateTargetPage();
            Shown += delegate { _percentage.Focus(); };
        }

        public int SelectedPosition { get; private set; } = -1;
        public string SelectedLocation { get; private set; } = "";

        private void RefreshChapterList()
        {
            string filter = _chapterFilter.Text.Trim();
            _updatingChapterList = true;
            _chapterList.BeginUpdate();
            try
            {
                _chapterList.Items.Clear();
                foreach (ReaderChapter chapter in _chapters)
                {
                    if (filter.Length > 0
                        && !chapter.Title.Contains(
                            filter, StringComparison.CurrentCultureIgnoreCase))
                    {
                        continue;
                    }

                    ListViewItem item = new ListViewItem(chapter.Title);
                    item.SubItems.Add(chapter.Percentage.ToString("0.00") + "%");
                    item.Tag = chapter;
                    _chapterList.Items.Add(item);
                }
            }
            finally
            {
                _chapterList.EndUpdate();
                _updatingChapterList = false;
            }

            _chapterCount.Text = _chapters.Count == 0
                ? "未识别到章节，可使用上方百分比跳转"
                : "共 " + _chapters.Count + " 章，当前显示 " + _chapterList.Items.Count + " 条";

            if (_chapterList.Items.Count == 0)
            {
                return;
            }

            int selected = 0;
            for (int i = 0; i < _chapterList.Items.Count; i++)
            {
                ReaderChapter chapter = _chapterList.Items[i].Tag as ReaderChapter;
                if (chapter != null && chapter.Position <= _currentPosition)
                {
                    selected = i;
                }
            }
            _chapterList.Items[selected].Selected = true;
            _chapterList.Items[selected].Focused = true;
            _chapterList.EnsureVisible(selected);
        }

        private void UpdateChapterSelection()
        {
            if (_updatingChapterList || _chapterList.SelectedItems.Count == 0)
            {
                return;
            }
            ReaderChapter chapter = _chapterList.SelectedItems[0].Tag as ReaderChapter;
            if (chapter != null)
            {
                _percentage.Value = Math.Min(100m, Math.Max(0m,
                    (decimal)Math.Round(
                        chapter.Percentage,
                        2,
                        MidpointRounding.AwayFromZero)));
            }
        }

        private void JumpByPercentage()
        {
            if (_text.Length == 0)
            {
                return;
            }
            int position = Math.Min(
                _text.Length - 1,
                Math.Max(0, (int)Math.Floor(_text.Length * (double)_percentage.Value / 100d)));
            CompleteJump(
                position,
                ReaderSearch.FindChapterTitle(_chapters, position),
                (double)_percentage.Value);
        }

        private void JumpByChapter()
        {
            if (_chapterList.SelectedItems.Count == 0)
            {
                return;
            }
            ReaderChapter chapter = _chapterList.SelectedItems[0].Tag as ReaderChapter;
            if (chapter == null)
            {
                return;
            }
            CompleteJump(chapter.Position, chapter.Title, chapter.Percentage);
        }

        private void CompleteJump(int position, string chapter, double percentage)
        {
            SelectedPosition = position;
            SelectedLocation = chapter + " · " + percentage.ToString("0.00") + "% · "
                + "第 " + GetPageNumber(position) + " / " + _totalPages + " 页";
            DialogResult = DialogResult.OK;
            Close();
        }

        private void UpdateTargetPage()
        {
            int position = _text.Length == 0
                ? 0
                : Math.Min(
                    _text.Length - 1,
                    Math.Max(0, (int)Math.Floor(
                        _text.Length * (double)_percentage.Value / 100d)));
            _targetPage.Text = "目标：第 " + GetPageNumber(position) + " / " + _totalPages + " 页";
        }

        private int GetPageNumber(int position)
        {
            int capacity = Math.Max(1, GetPageCapacity());
            return Math.Max(1, Math.Min(_totalPages, position / capacity + 1));
        }

        private int GetPageCapacity()
        {
            return _pageCapacity;
        }

        private void PercentageKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                JumpByPercentage();
            }
        }

        private void ChapterFilterKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                JumpByChapter();
            }
        }

        private void ChapterListKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                JumpByChapter();
            }
        }
    }

    internal sealed class ReaderForm : Form
    {
        private const int VkLeftButton = 0x01;
        private const int VkEscape = 0x1B;

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int virtualKey);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr window);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr window, IntPtr deviceContext);

        [DllImport("gdi32.dll")]
        private static extern uint GetPixel(IntPtr deviceContext, int x, int y);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(
            IntPtr window,
            IntPtr insertAfter,
            int x,
            int y,
            int width,
            int height,
            uint flags);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        private static readonly IntPtr TopMostWindow = new IntPtr(-1);
        private static readonly IntPtr NotTopMostWindow = new IntPtr(-2);
        private const uint NoMoveNoSizeNoActivate = 0x0001 | 0x0002 | 0x0010;

        private readonly string _stateFolder;
        private readonly string _statePath;
        private readonly string _positionPath;
        private readonly string _recentPath;
        private readonly ReadingPositionStore _positionStore;
        private readonly OneLineView _view;
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _recentMenu;
        private readonly Timer _saveTimer;
        private readonly Timer _colorPickTimer;
        private readonly Timer _adaptiveColorTimer;
        private readonly ToolTip _colorPickTip;
        private readonly ColorMagnifierForm _colorMagnifier;
        private readonly ToolStripMenuItem _adaptiveColorMenu;
        private readonly ToolStripMenuItem _compactWidthMenu;
        private readonly ToolStripMenuItem _showInTaskbarMenu;
        private readonly ToolStripMenuItem _topMostMenu;
        private readonly List<string> _recentFiles = new List<string>();

        private string _currentFile;
        private string _lastSearch = "";
        private Point _dragMouseStart;
        private Point _dragWindowStart;
        private bool _dragging;
        private bool _alwaysOnTop = true;
        private float _opacity = 1f;
        private Font _readerFont;
        private Color _backgroundColor = Color.Black;
        private Color _foregroundColor = Color.White;
        private int _colorPickTarget;
        private bool _colorPickArmed;
        private long _colorPickReadyAt;
        private bool _adaptiveColors = true;
        private bool _compactWidth = true;
        private bool _showInTaskbar = true;
        private int _maximumWindowWidth = 920;

        public ReaderForm() : this(null)
        {
        }

        public ReaderForm(string initialFile)
        {
            _stateFolder = ResolveStateFolder();
            _statePath = Path.Combine(_stateFolder, "state.dat");
            _positionPath = Path.Combine(_stateFolder, "position.dat");
            _recentPath = Path.Combine(_stateFolder, "recent.dat");
            MigrateLegacyState();
            _positionStore = new ReadingPositionStore(_positionPath);

            Text = Program.ReaderWindowTitle;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(920, 38);

            _readerFont = new Font(
                "Microsoft YaHei UI", 16f, FontStyle.Regular, GraphicsUnit.Point);
            _view = new OneLineView();
            _view.Dock = DockStyle.Fill;
            _view.BackColor = _backgroundColor;
            _view.ForeColor = _foregroundColor;
            _view.Font = _readerFont;
            _view.MouseDown += ViewMouseDown;
            _view.MouseMove += ViewMouseMove;
            _view.MouseUp += ViewMouseUp;
            _view.MouseWheel += ViewMouseWheel;
            Controls.Add(_view);

            _recentMenu = new ToolStripMenuItem("最近打开");
            _adaptiveColorMenu = new ToolStripMenuItem("自动适配周围背景");
            _compactWidthMenu = new ToolStripMenuItem("自动收窄窗口");
            _showInTaskbarMenu = new ToolStripMenuItem("在任务栏显示");
            _topMostMenu = new ToolStripMenuItem("窗口置顶");
            _menu = BuildContextMenu();
            _view.ContextMenuStrip = _menu;

            _saveTimer = new Timer();
            _saveTimer.Interval = 1200;
            _saveTimer.Tick += delegate
            {
                _saveTimer.Stop();
                SavePosition();
            };

            _colorPickTimer = new Timer();
            _colorPickTimer.Interval = 40;
            _colorPickTimer.Tick += ColorPickTimerTick;
            _colorPickTip = new ToolTip();
            _colorPickTip.ShowAlways = true;
            _colorMagnifier = new ColorMagnifierForm();

            _adaptiveColorTimer = new Timer();
            _adaptiveColorTimer.Interval = 1800;
            _adaptiveColorTimer.Tick += delegate
            {
                if (_adaptiveColors && !_dragging && _colorPickTarget == 0)
                {
                    ApplyAdaptiveColors(false);
                }
            };

            LoadRecentFiles();
            RefreshRecentMenu();
            LoadState();
            ApplyFontAndHeight(false);
            ApplyColors();
            _adaptiveColorMenu.Checked = _adaptiveColors;
            _compactWidthMenu.Checked = _compactWidth;
            ShowInTaskbar = _showInTaskbar;
            _showInTaskbarMenu.Checked = _showInTaskbar;
            _topMostMenu.Checked = _alwaysOnTop;
            TopMost = _alwaysOnTop;
            Opacity = _opacity;

            FormClosing += ReaderFormFormClosing;
            _view.Focus();
            Shown += delegate
            {
                ApplyFontAndHeight(false);
                ApplyWindowWidth();
                EnsureVisibleOnScreen();
                ApplyTopMost();
                if (_adaptiveColors)
                {
                    ApplyAdaptiveColors(true);
                    _adaptiveColorTimer.Start();
                }
            };

            if (!String.IsNullOrWhiteSpace(initialFile) && File.Exists(initialFile))
            {
                Shown += delegate { OpenDocument(initialFile); };
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyTopMost();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.O))
            {
                OpenDocument();
                return true;
            }
            if (keyData == (Keys.Control | Keys.F))
            {
                Search();
                return true;
            }
            if (keyData == (Keys.Control | Keys.G))
            {
                JumpToLocation();
                return true;
            }
            if (keyData == (Keys.Control | Keys.Shift | Keys.B))
            {
                BeginColorPicking(1);
                return true;
            }
            if (keyData == (Keys.Control | Keys.Shift | Keys.T))
            {
                BeginColorPicking(2);
                return true;
            }
            if (keyData == (Keys.Control | Keys.Add) || keyData == (Keys.Control | Keys.Oemplus))
            {
                ChangeFontSize(1);
                return true;
            }
            if (keyData == (Keys.Control | Keys.Subtract) || keyData == (Keys.Control | Keys.OemMinus))
            {
                ChangeFontSize(-1);
                return true;
            }
            Keys keyCode = keyData & Keys.KeyCode;
            bool withoutModifiers = (keyData & Keys.Modifiers) == Keys.None;
            if (withoutModifiers
                && (keyCode == Keys.Right
                    || keyCode == Keys.Down
                    || keyCode == Keys.D
                    || keyCode == Keys.S
                    || keyCode == Keys.PageDown
                    || keyCode == Keys.Space))
            {
                NextPage();
                return true;
            }
            if (withoutModifiers
                && (keyCode == Keys.Left
                    || keyCode == Keys.Up
                    || keyCode == Keys.A
                    || keyCode == Keys.W
                    || keyCode == Keys.PageUp))
            {
                PreviousPage();
                return true;
            }
            if (keyData == Keys.Home)
            {
                _view.GoHome();
                ApplyWindowWidth();
                SchedulePositionSave();
                return true;
            }
            if (keyData == Keys.End)
            {
                _view.GoEnd();
                ApplyWindowWidth();
                SchedulePositionSave();
                return true;
            }
            if (keyData == Keys.Escape && _colorPickTarget != 0)
            {
                EndColorPicking();
                return true;
            }
            if (keyData == Keys.Escape)
            {
                Close();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private ContextMenuStrip BuildContextMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Font = new Font("Microsoft YaHei UI", 9f);

            ToolStripMenuItem open = new ToolStripMenuItem("打开文档...");
            open.ShortcutKeys = Keys.Control | Keys.O;
            open.Click += delegate { OpenDocument(); };
            menu.Items.Add(open);

            _recentMenu.DropDownOpening += delegate { RefreshRecentMenu(); };
            menu.Items.Add(_recentMenu);

            ToolStripMenuItem search = new ToolStripMenuItem("查找...");
            search.ShortcutKeys = Keys.Control | Keys.F;
            search.Click += delegate { Search(); };
            menu.Items.Add(search);

            ToolStripMenuItem jumpToLocation = new ToolStripMenuItem("跳到章节或百分比...");
            jumpToLocation.ShortcutKeys = Keys.Control | Keys.G;
            jumpToLocation.Click += delegate { JumpToLocation(); };
            menu.Items.Add(jumpToLocation);

            ToolStripMenuItem previous = new ToolStripMenuItem("上一页");
            previous.Click += delegate { PreviousPage(); };
            menu.Items.Add(previous);

            ToolStripMenuItem next = new ToolStripMenuItem("下一页");
            next.Click += delegate { NextPage(); };
            menu.Items.Add(next);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem pickBackground = new ToolStripMenuItem("吸取背景颜色");
            pickBackground.Click += delegate { BeginColorPicking(1); };
            menu.Items.Add(pickBackground);

            ToolStripMenuItem pickForeground = new ToolStripMenuItem("吸取文字颜色");
            pickForeground.Click += delegate { BeginColorPicking(2); };
            menu.Items.Add(pickForeground);

            _adaptiveColorMenu.CheckOnClick = true;
            _adaptiveColorMenu.Checked = _adaptiveColors;
            _adaptiveColorMenu.Click += delegate
            {
                _adaptiveColors = _adaptiveColorMenu.Checked;
                if (_adaptiveColors)
                {
                    ApplyAdaptiveColors(true);
                    _adaptiveColorTimer.Start();
                }
                else
                {
                    _adaptiveColorTimer.Stop();
                }
                SaveState();
            };
            menu.Items.Add(_adaptiveColorMenu);

            ToolStripMenuItem sampleNow = new ToolStripMenuItem("立即重新采样背景");
            sampleNow.Click += delegate
            {
                if (!_adaptiveColors)
                {
                    SetAdaptiveColors(true);
                    ApplyAdaptiveColors(true);
                    SaveState();
                }
                else
                {
                    ApplyAdaptiveColors(true);
                }
            };
            menu.Items.Add(sampleNow);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem background = new ToolStripMenuItem("选择背景颜色...");
            background.Click += delegate { ChooseBackgroundColor(); };
            menu.Items.Add(background);

            ToolStripMenuItem foreground = new ToolStripMenuItem("选择文字颜色...");
            foreground.Click += delegate { ChooseForegroundColor(); };
            menu.Items.Add(foreground);

            ToolStripMenuItem font = new ToolStripMenuItem("字体和字号...");
            font.Click += delegate { ChooseFont(); };
            menu.Items.Add(font);

            ToolStripMenuItem width = new ToolStripMenuItem("窗口宽度...");
            width.Click += delegate { ChooseWidth(); };
            menu.Items.Add(width);

            ToolStripMenuItem centerWindow = new ToolStripMenuItem("窗口移到屏幕中央");
            centerWindow.Click += delegate
            {
                CenterOnPrimaryScreen();
                SaveState();
            };
            menu.Items.Add(centerWindow);

            _compactWidthMenu.CheckOnClick = true;
            _compactWidthMenu.Checked = _compactWidth;
            _compactWidthMenu.Click += delegate
            {
                _compactWidth = _compactWidthMenu.Checked;
                ApplyWindowWidth();
                SaveState();
            };
            menu.Items.Add(_compactWidthMenu);

            ToolStripMenuItem opacity = new ToolStripMenuItem("不透明度");
            int[] values = new int[] { 100, 95, 90, 80 };
            foreach (int value in values)
            {
                int captured = value;
                ToolStripMenuItem item = new ToolStripMenuItem(value + "%");
                item.Click += delegate
                {
                    _opacity = captured / 100f;
                    Opacity = _opacity;
                    SaveState();
                };
                opacity.DropDownItems.Add(item);
            }
            menu.Items.Add(opacity);

            _topMostMenu.CheckOnClick = true;
            _topMostMenu.Checked = _alwaysOnTop;
            _topMostMenu.Click += delegate
            {
                _alwaysOnTop = _topMostMenu.Checked;
                ApplyTopMost();
                SaveState();
            };
            menu.Items.Add(_topMostMenu);

            _showInTaskbarMenu.CheckOnClick = true;
            _showInTaskbarMenu.Checked = _showInTaskbar;
            _showInTaskbarMenu.Click += delegate
            {
                _showInTaskbar = _showInTaskbarMenu.Checked;
                ShowInTaskbar = _showInTaskbar;
                if (Visible)
                {
                    Show();
                }
                SaveState();
            };
            menu.Items.Add(_showInTaskbarMenu);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem close = new ToolStripMenuItem("退出");
            close.Click += delegate { Close(); };
            menu.Items.Add(close);
            return menu;
        }

        private void OpenDocument()
        {
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Title = "打开文档";
                dialog.Filter = "支持的文件 (*.txt;*.epub)|*.txt;*.epub|文本文件 (*.txt)|*.txt|EPUB (*.epub)|*.epub";
                dialog.CheckFileExists = true;
                dialog.Multiselect = false;
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }
                OpenDocument(dialog.FileName);
            }
        }

        private void OpenDocument(string path)
        {
            _saveTimer.Stop();
            SavePosition();
            Cursor previous = Cursor;
            try
            {
                Cursor = Cursors.WaitCursor;
                string text = DocumentLoader.Load(path);
                _currentFile = path;
                _lastSearch = "";
                _view.SetText(text, RestorePosition(path));
                ApplyWindowWidth();
                _view.Focus();
                AddRecentFile(path);
                SchedulePositionSave();
            }
            catch (Exception)
            {
                MessageBox.Show(
                    this,
                    "无法读取这个文档。请确认文件完整，并且是 UTF-8/GB18030 TXT 或标准 EPUB。",
                    "打开失败",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
            finally
            {
                Cursor = previous;
            }
        }

        private void Search()
        {
            if (_view.TextLength == 0)
            {
                return;
            }
            using (SearchDialog dialog = new SearchDialog(_view.DisplayText, _lastSearch))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }
                _lastSearch = dialog.Keyword;
                _view.Offset = dialog.SelectedPosition;
                ApplyWindowWidth();
                _view.Focus();
                SchedulePositionSave();
                _colorPickTip.Show(
                    "已跳转：" + dialog.SelectedLocation,
                    _view,
                    new Point(8, Height + 4),
                    2500);
            }
        }

        private void JumpToLocation()
        {
            if (_view.TextLength == 0)
            {
                return;
            }

            using (JumpDialog dialog = new JumpDialog(
                _view.DisplayText,
                _view.Offset,
                _view.GetVisibleCharacterCount(_maximumWindowWidth)))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }

                _view.Offset = dialog.SelectedPosition;
                ApplyWindowWidth();
                _view.Focus();
                SchedulePositionSave();
                _colorPickTip.Show(
                    "已跳转：" + dialog.SelectedLocation,
                    _view,
                    new Point(8, Height + 4),
                    2500);
            }
        }

        private void NextPage()
        {
            _view.NextPage();
            ApplyWindowWidth();
            SchedulePositionSave();
        }

        private void PreviousPage()
        {
            _view.PreviousPage();
            ApplyWindowWidth();
            SchedulePositionSave();
        }

        private void ChooseBackgroundColor()
        {
            using (ColorDialog dialog = new ColorDialog())
            {
                dialog.FullOpen = true;
                dialog.Color = _backgroundColor;
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    SetAdaptiveColors(false);
                    _backgroundColor = dialog.Color;
                    ApplyColors();
                    SaveState();
                }
            }
        }

        private void ChooseForegroundColor()
        {
            using (ColorDialog dialog = new ColorDialog())
            {
                dialog.FullOpen = true;
                dialog.Color = _foregroundColor;
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    SetAdaptiveColors(false);
                    _foregroundColor = dialog.Color;
                    ApplyColors();
                    SaveState();
                }
            }
        }

        private void BeginColorPicking(int target)
        {
            _colorPickTimer.Stop();
            _colorPickTarget = target;
            _colorPickArmed = false;
            _colorPickReadyAt = DateTime.UtcNow.AddMilliseconds(250).Ticks;
            Cursor = Cursors.Cross;

            string label = target == 1 ? "背景颜色" : "文字颜色";
            _colorPickTip.Show(
                "单击屏幕任意位置吸取" + label + "，按 Esc 取消。",
                _view,
                new Point(8, Height + 4),
                60000);
            Color preview;
            if (TryCaptureScreenColor(Cursor.Position, out preview))
            {
                _colorMagnifier.UpdateSample(Cursor.Position, preview);
            }
            _colorPickTimer.Start();
        }

        private void ColorPickTimerTick(object sender, EventArgs e)
        {
            if (_colorPickTarget == 0)
            {
                _colorPickTimer.Stop();
                return;
            }

            bool escapeDown = (GetAsyncKeyState(VkEscape) & 0x8000) != 0;
            if (escapeDown)
            {
                EndColorPicking();
                return;
            }

            bool leftButtonDown = (GetAsyncKeyState(VkLeftButton) & 0x8000) != 0;
            Point cursorPosition = Cursor.Position;
            Color preview;
            if (TryCaptureScreenColor(cursorPosition, out preview))
            {
                _colorMagnifier.UpdateSample(cursorPosition, preview);
            }
            if (!_colorPickArmed)
            {
                if (DateTime.UtcNow.Ticks >= _colorPickReadyAt && !leftButtonDown)
                {
                    _colorPickArmed = true;
                }
                return;
            }

            if (!leftButtonDown)
            {
                return;
            }

            int target = _colorPickTarget;
            Color picked;
            bool captured = TryCaptureScreenColor(cursorPosition, out picked);
            EndColorPicking();
            if (!captured)
            {
                MessageBox.Show(
                    this, "无法读取屏幕颜色。", "吸取颜色",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (target == 1)
            {
                SetAdaptiveColors(false);
                _backgroundColor = picked;
            }
            else
            {
                SetAdaptiveColors(false);
                _foregroundColor = picked;
            }
            ApplyColors();
            SaveState();
        }

        private void EndColorPicking()
        {
            _colorPickTarget = 0;
            _colorPickArmed = false;
            _colorPickTimer.Stop();
            _colorPickTip.Hide(_view);
            _colorMagnifier.Hide();
            Cursor = Cursors.SizeAll;
        }

        private static bool TryCaptureScreenColor(Point point, out Color color)
        {
            color = Color.Empty;
            IntPtr screen = GetDC(IntPtr.Zero);
            if (screen == IntPtr.Zero)
            {
                return false;
            }
            try
            {
                uint value = GetPixel(screen, point.X, point.Y);
                if (value == UInt32.MaxValue)
                {
                    return false;
                }
                color = Color.FromArgb(
                    (int)(value & 0xFF),
                    (int)((value >> 8) & 0xFF),
                    (int)((value >> 16) & 0xFF));
                return true;
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screen);
            }
        }

        private void ChooseFont()
        {
            using (FontDialog dialog = new FontDialog())
            {
                dialog.Font = _readerFont;
                dialog.ShowColor = false;
                dialog.AllowScriptChange = true;
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    _readerFont.Dispose();
                    _readerFont = (Font)dialog.Font.Clone();
                    ApplyFontAndHeight(true);
                    SaveState();
                }
            }
        }

        private void ChangeFontSize(float delta)
        {
            float size = Math.Max(8f, Math.Min(48f, _readerFont.SizeInPoints + delta));
            if (Math.Abs(size - _readerFont.SizeInPoints) < 0.01f)
            {
                return;
            }
            Font next = new Font(_readerFont.FontFamily, size, _readerFont.Style, GraphicsUnit.Point);
            _readerFont.Dispose();
            _readerFont = next;
            ApplyFontAndHeight(true);
            SaveState();
        }

        private void ChooseWidth()
        {
            using (PromptForm prompt = new PromptForm(
                "窗口最大宽度",
                "输入 80 到 3840 之间的像素值：",
                _maximumWindowWidth.ToString()))
            {
                if (prompt.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }
                int width;
                if (!Int32.TryParse(prompt.Value.Trim(), out width) || width < 80 || width > 3840)
                {
                    MessageBox.Show(
                        this, "宽度需要在 80 到 3840 之间。", "窗口宽度",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                _maximumWindowWidth = width;
                ApplyWindowWidth();
                ApplyAdaptiveColors(true);
                SaveState();
            }
        }

        private void SetAdaptiveColors(bool enabled)
        {
            _adaptiveColors = enabled;
            _adaptiveColorMenu.Checked = enabled;
            if (enabled)
            {
                _adaptiveColorTimer.Start();
            }
            else
            {
                _adaptiveColorTimer.Stop();
            }
        }

        private void ApplyColors()
        {
            BackColor = _backgroundColor;
            _view.BackColor = _backgroundColor;
            _view.ForeColor = _foregroundColor;
            _view.Invalidate();
        }

        private void ApplyWindowWidth()
        {
            if (!_view.IsHandleCreated)
            {
                return;
            }

            int targetWidth = _maximumWindowWidth;
            if (_compactWidth)
            {
                int contentWidth = _view.GetPageContentWidth(_maximumWindowWidth);
                targetWidth = Math.Max(
                    72,
                    Math.Min(
                        _maximumWindowWidth,
                        contentWidth + OneLineView.TextSidePadding * 2 + 2));
            }

            if (ClientSize.Width != targetWidth)
            {
                ClientSize = new Size(targetWidth, ClientSize.Height);
            }

            EnsureVisibleOnScreen();
        }

        private void EnsureVisibleOnScreen()
        {
            Screen screen = Screen.FromRectangle(Bounds);
            Rectangle work = screen.WorkingArea;
            int targetX = Math.Max(work.Left, Math.Min(Left, work.Right - Width));
            int targetY = Math.Max(work.Top, Math.Min(Top, work.Bottom - Height));
            if (targetX != Left || targetY != Top)
            {
                Location = new Point(targetX, targetY);
            }
        }

        private void CenterOnPrimaryScreen()
        {
            Rectangle work = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(
                work.Left + Math.Max(0, (work.Width - Width) / 2),
                work.Top + Math.Max(0, (work.Height - Height) / 2));
        }

        private void ApplyTopMost()
        {
            if (!IsHandleCreated)
            {
                return;
            }
            SetWindowPos(
                Handle,
                _alwaysOnTop ? TopMostWindow : NotTopMostWindow,
                0,
                0,
                0,
                0,
                NoMoveNoSizeNoActivate);
        }

        private void ApplyAdaptiveColors(bool force)
        {
            if (!_adaptiveColors || !Visible)
            {
                return;
            }

            Color background;
            if (!TrySampleSurroundingColor(out background))
            {
                return;
            }

            Color foreground = ContrastColor.ForBackground(background);
            if (!force
                && background.ToArgb() == _backgroundColor.ToArgb()
                && foreground.ToArgb() == _foregroundColor.ToArgb())
            {
                return;
            }

            _backgroundColor = background;
            _foregroundColor = foreground;
            ApplyColors();
        }

        private bool TrySampleSurroundingColor(out Color color)
        {
            color = Color.Empty;
            NativeRect window;
            if (!IsHandleCreated || !GetWindowRect(Handle, out window))
            {
                return false;
            }
            int left = window.Left;
            int top = window.Top;
            int right = window.Right;
            int bottom = window.Bottom;
            int middleY = top + (bottom - top) / 2;
            int middleX = left + (right - left) / 2;

            Point[] points = new Point[]
            {
                new Point(left + 8, top - 3),
                new Point(middleX, top - 3),
                new Point(right - 9, top - 3),
                new Point(left + 8, bottom + 2),
                new Point(middleX, bottom + 2),
                new Point(right - 9, bottom + 2),
                new Point(left - 3, middleY),
                new Point(right + 2, middleY)
            };

            int red = 0;
            int green = 0;
            int blue = 0;
            int count = 0;

            foreach (Point point in points)
            {
                Color sample;
                if (!TryCaptureScreenColor(point, out sample))
                {
                    continue;
                }
                red += sample.R;
                green += sample.G;
                blue += sample.B;
                count++;
            }

            if (count == 0)
            {
                return false;
            }
            color = Color.FromArgb(red / count, green / count, blue / count);
            return true;
        }

        private void ApplyFontAndHeight(bool keepCenter)
        {
            int centerX = Left + Width / 2;
            _view.Font = _readerFont;
            TextFormatFlags measureFlags =
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            int measured = TextRenderer.MeasureText(
                "国Ag",
                _readerFont,
                new Size(Int32.MaxValue, Int32.MaxValue),
                measureFlags).Height;
            // Keep just enough vertical room for antialiasing and descenders.
            int lineHeight = Math.Max(18, measured + 2);
            ClientSize = new Size(Math.Max(80, ClientSize.Width), lineHeight);
            ApplyWindowWidth();
            if (keepCenter)
            {
                Left = centerX - Width / 2;
            }
            _view.Invalidate();
        }

        private void ViewMouseDown(object sender, MouseEventArgs e)
        {
            _view.Focus();
            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                _dragMouseStart = Cursor.Position;
                _dragWindowStart = Location;
            }
        }

        private void ViewMouseMove(object sender, MouseEventArgs e)
        {
            if (_dragging)
            {
                Point now = Cursor.Position;
                Location = new Point(
                    _dragWindowStart.X + now.X - _dragMouseStart.X,
                    _dragWindowStart.Y + now.Y - _dragMouseStart.Y);
            }
        }

        private void ViewMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _dragging = false;
                if (_adaptiveColors)
                {
                    ApplyAdaptiveColors(true);
                }
            }
        }

        private void ViewMouseWheel(object sender, MouseEventArgs e)
        {
            if (e.Delta < 0)
            {
                NextPage();
            }
            else if (e.Delta > 0)
            {
                PreviousPage();
            }
        }

        private void LoadState()
        {
            try
            {
                if (!File.Exists(_statePath))
                {
                    return;
                }

                Dictionary<string, string> values =
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string line in File.ReadAllLines(_statePath, Encoding.UTF8))
                {
                    int separator = line.IndexOf('=');
                    if (separator > 0)
                    {
                        values[line.Substring(0, separator)] = line.Substring(separator + 1);
                    }
                }

                Color parsed;
                string colorValue;
                if (values.TryGetValue("background", out colorValue)
                    && TryParseColor(colorValue, out parsed))
                {
                    _backgroundColor = parsed;
                }
                if (values.TryGetValue("foreground", out colorValue)
                    && TryParseColor(colorValue, out parsed))
                {
                    _foregroundColor = parsed;
                }

                string family;
                float fontSize;
                if (values.TryGetValue("font", out family)
                    && values.TryGetValue("fontSize", out colorValue)
                    && Single.TryParse(colorValue, out fontSize))
                {
                    fontSize = Math.Max(8f, Math.Min(48f, fontSize));
                    _readerFont.Dispose();
                    _readerFont = new Font(family, fontSize, FontStyle.Regular, GraphicsUnit.Point);
                }

                int width;
                if (values.TryGetValue("width", out colorValue)
                    && Int32.TryParse(colorValue, out width))
                {
                    _maximumWindowWidth = Math.Max(80, Math.Min(3840, width));
                    ClientSize = new Size(_maximumWindowWidth, ClientSize.Height);
                }

                float opacity;
                if (values.TryGetValue("opacity", out colorValue)
                    && Single.TryParse(colorValue, out opacity))
                {
                    _opacity = Math.Max(0.5f, Math.Min(1f, opacity));
                }

                bool topmost;
                if (values.TryGetValue("topmost", out colorValue)
                    && Boolean.TryParse(colorValue, out topmost))
                {
                    _alwaysOnTop = topmost;
                }

                bool adaptiveColors;
                if (values.TryGetValue("adaptiveColors", out colorValue)
                    && Boolean.TryParse(colorValue, out adaptiveColors))
                {
                    _adaptiveColors = adaptiveColors;
                }

                bool compactWidth;
                if (values.TryGetValue("compactWidth", out colorValue)
                    && Boolean.TryParse(colorValue, out compactWidth))
                {
                    _compactWidth = compactWidth;
                }

                bool showInTaskbar;
                if (values.TryGetValue("showInTaskbar", out colorValue)
                    && Boolean.TryParse(colorValue, out showInTaskbar))
                {
                    _showInTaskbar = showInTaskbar;
                }

            }
            catch
            {
            }
        }

        private void SaveState()
        {
            try
            {
                Directory.CreateDirectory(_stateFolder);
                StringBuilder data = new StringBuilder();
                data.AppendLine("background=" + ColorToHex(_backgroundColor));
                data.AppendLine("foreground=" + ColorToHex(_foregroundColor));
                data.AppendLine("font=" + _readerFont.FontFamily.Name);
                data.AppendLine("fontSize=" + _readerFont.SizeInPoints.ToString(
                    System.Globalization.CultureInfo.InvariantCulture));
                data.AppendLine("width=" + _maximumWindowWidth);
                data.AppendLine("compactWidth=" + _compactWidth);
                data.AppendLine("showInTaskbar=" + _showInTaskbar);
                data.AppendLine("opacity=" + _opacity.ToString(
                    System.Globalization.CultureInfo.InvariantCulture));
                data.AppendLine("topmost=" + _alwaysOnTop);
                data.AppendLine("adaptiveColors=" + _adaptiveColors);
                File.WriteAllText(_statePath, data.ToString(), new UTF8Encoding(false));
            }
            catch
            {
            }
        }

        private void SchedulePositionSave()
        {
            if (_currentFile == null)
            {
                return;
            }
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        private void SavePosition()
        {
            if (_currentFile == null)
            {
                return;
            }
            try
            {
                _positionStore.SetPosition(_currentFile, _view.Offset);
            }
            catch
            {
            }
        }

        private void LoadRecentFiles()
        {
            _recentFiles.Clear();
            try
            {
                if (!File.Exists(_recentPath))
                {
                    return;
                }

                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string line in File.ReadAllLines(_recentPath, Encoding.UTF8))
                {
                    if (String.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    string path;
                    try
                    {
                        path = Encoding.UTF8.GetString(Convert.FromBase64String(line.Trim()));
                        path = Path.GetFullPath(path);
                    }
                    catch
                    {
                        continue;
                    }

                    if (!seen.Add(path))
                    {
                        continue;
                    }
                    _recentFiles.Add(path);
                    if (_recentFiles.Count >= 10)
                    {
                        break;
                    }
                }
            }
            catch
            {
                _recentFiles.Clear();
            }
        }

        private void AddRecentFile(string path)
        {
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch
            {
                return;
            }

            for (int i = _recentFiles.Count - 1; i >= 0; i--)
            {
                if (String.Equals(_recentFiles[i], fullPath, StringComparison.OrdinalIgnoreCase))
                {
                    _recentFiles.RemoveAt(i);
                }
            }
            _recentFiles.Insert(0, fullPath);
            while (_recentFiles.Count > 10)
            {
                _recentFiles.RemoveAt(_recentFiles.Count - 1);
            }

            SaveRecentFiles();
            RefreshRecentMenu();
        }

        private void RemoveRecentFile(string path)
        {
            for (int i = _recentFiles.Count - 1; i >= 0; i--)
            {
                if (String.Equals(_recentFiles[i], path, StringComparison.OrdinalIgnoreCase))
                {
                    _recentFiles.RemoveAt(i);
                }
            }
            SaveRecentFiles();
            RefreshRecentMenu();
        }

        private void SaveRecentFiles()
        {
            try
            {
                Directory.CreateDirectory(_stateFolder);
                List<string> encoded = new List<string>();
                foreach (string path in _recentFiles)
                {
                    encoded.Add(Convert.ToBase64String(Encoding.UTF8.GetBytes(path)));
                }
                File.WriteAllLines(_recentPath, encoded.ToArray(), new UTF8Encoding(false));
            }
            catch
            {
            }
        }

        private void RefreshRecentMenu()
        {
            _recentMenu.DropDownItems.Clear();
            _recentMenu.DropDown.ShowItemToolTips = true;
            if (_recentFiles.Count == 0)
            {
                ToolStripMenuItem empty = new ToolStripMenuItem("（暂无）");
                empty.Enabled = false;
                _recentMenu.DropDownItems.Add(empty);
                return;
            }

            for (int i = 0; i < _recentFiles.Count; i++)
            {
                string path = _recentFiles[i];
                ToolStripMenuItem item = new ToolStripMenuItem(
                    (i + 1) + ". " + Path.GetFileName(path));
                item.ToolTipText = path;
                item.Tag = path;
                item.Click += delegate(object sender, EventArgs args)
                {
                    ToolStripMenuItem selected = sender as ToolStripMenuItem;
                    string selectedPath = selected == null ? null : selected.Tag as string;
                    if (String.IsNullOrWhiteSpace(selectedPath))
                    {
                        return;
                    }
                    if (!File.Exists(selectedPath))
                    {
                        DialogResult answer = MessageBox.Show(
                            this,
                            "这个文件已经不存在，是否从最近列表中移除？",
                            "最近打开",
                            MessageBoxButtons.YesNo,
                            MessageBoxIcon.Question);
                        if (answer == DialogResult.Yes)
                        {
                            RemoveRecentFile(selectedPath);
                        }
                        return;
                    }
                    OpenDocument(selectedPath);
                };
                _recentMenu.DropDownItems.Add(item);
            }

            _recentMenu.DropDownItems.Add(new ToolStripSeparator());
            ToolStripMenuItem clear = new ToolStripMenuItem("清除最近记录");
            clear.Click += delegate
            {
                _recentFiles.Clear();
                SaveRecentFiles();
                try
                {
                    if (File.Exists(_recentPath))
                    {
                        File.Delete(_recentPath);
                    }
                }
                catch
                {
                }
                RefreshRecentMenu();
            };
            _recentMenu.DropDownItems.Add(clear);
        }

        private int RestorePosition(string path)
        {
            return _positionStore.GetPosition(path);
        }

        private static string ResolveStateFolder()
        {
            string toolData = Environment.GetEnvironmentVariable("MFYWORK_DATA_DIR");
            if (!String.IsNullOrWhiteSpace(toolData))
            {
                return Path.GetFullPath(toolData);
            }
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MFYWork",
                "tools",
                "one-line-reader");
        }

        private void MigrateLegacyState()
        {
            try
            {
                string legacy = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "MFYWork");
                if (String.Equals(
                    Path.GetFullPath(legacy),
                    Path.GetFullPath(_stateFolder),
                    StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                Directory.CreateDirectory(_stateFolder);
                string[] files = new string[] { "state.dat", "position.dat", "recent.dat" };
                foreach (string name in files)
                {
                    string source = Path.Combine(legacy, name);
                    string target = Path.Combine(_stateFolder, name);
                    if (File.Exists(source) && !File.Exists(target))
                    {
                        File.Copy(source, target, false);
                    }
                }
            }
            catch
            {
                // Preserve the old files and continue with defaults if migration is unavailable.
            }
        }

        private static string ColorToHex(Color color)
        {
            return "#" + color.R.ToString("X2") + color.G.ToString("X2")
                + color.B.ToString("X2");
        }

        private static bool TryParseColor(string value, out Color color)
        {
            color = Color.Empty;
            if (String.IsNullOrWhiteSpace(value) || !value.StartsWith("#", StringComparison.Ordinal)
                || value.Length != 7)
            {
                return false;
            }
            try
            {
                color = Color.FromArgb(
                    Convert.ToInt32(value.Substring(1, 2), 16),
                    Convert.ToInt32(value.Substring(3, 2), 16),
                    Convert.ToInt32(value.Substring(5, 2), 16));
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void ReaderFormFormClosing(object sender, FormClosingEventArgs e)
        {
            Program.LogDiagnostic("WINDOW_CLOSING");
            EndColorPicking();
            _saveTimer.Dispose();
            _colorPickTimer.Dispose();
            _adaptiveColorTimer.Dispose();
            _colorPickTip.Dispose();
            _colorMagnifier.Dispose();
            SavePosition();
            SaveState();
        }
    }
}
