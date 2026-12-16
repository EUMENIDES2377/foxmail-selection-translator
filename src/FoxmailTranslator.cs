using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Automation;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Foxmail 选区翻译")]
[assembly: System.Reflection.AssemblyVersion("1.4.0.0")]

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        bool first;
        using (var instance = new Mutex(true, @"Local\FoxmailSelectionTranslator", out first))
        {
            if (!first) return;
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var palette = new TranslatePalette())
            {
                try { Application.Run(palette); }
                finally { OfflineWorker.Stop(); }
            }
        }
    }
}

internal sealed class TranslatePalette : Form
{
    private readonly Button translate = new Button();
    private readonly Label info = new Label();
    private readonly Button settings = new Button();
    private readonly System.Windows.Forms.Timer visibilityTimer = new System.Windows.Forms.Timer { Interval = 400 };
    private IntPtr previousWindow;
    private IntPtr lastForeground;
    private Action pendingResult;

    internal TranslatePalette()
    {
        Text = "Foxmail 选区翻译";
        AccessibleName = Text;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        ShowInTaskbar = true;
        MinimizeBox = true;
        MaximizeBox = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        Font = new Font("Microsoft YaHei UI", 10f);
        ClientSize = new Size(208, 82);
        var area = Screen.PrimaryScreen.WorkingArea;
        Location = new Point(area.Right - Width - 38, area.Bottom - Height - 38);

        translate.Text = "翻译成中文";
        translate.SetBounds(12, 9, 126, 37);
        translate.Click += TranslateClicked;
        settings.Text = "设置";
        settings.SetBounds(144, 9, 52, 37);
        settings.Click += (sender, args) =>
        {
            OnlineSettings.Edit(this);
            OfflineWorker.WarmIfEnabled();
        };
        info.AutoEllipsis = true;
        info.Text = "在 Foxmail 框选文字";
        info.SetBounds(12, 49, 184, 25);
        info.TextAlign = ContentAlignment.MiddleCenter;
        Controls.Add(translate);
        Controls.Add(settings);
        Controls.Add(info);
        visibilityTimer.Tick += KeepVisible;
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override void OnShown(EventArgs args)
    {
        base.OnShown(args);
        KeepVisible(this, EventArgs.Empty);
        visibilityTimer.Start();
        OfflineWorker.WarmIfEnabled();
    }

    protected override void OnResize(EventArgs args)
    {
        base.OnResize(args);
        if (!IsHandleCreated || IsIconic(Handle)) return;
        lastForeground = IntPtr.Zero;
        if (pendingResult == null) return;
        BeginInvoke((Action)(() =>
        {
            if (IsDisposed || IsIconic(Handle) || pendingResult == null) return;
            var show = pendingResult;
            pendingResult = null;
            show();
        }));
    }

    protected override void OnFormClosed(FormClosedEventArgs args)
    {
        visibilityTimer.Stop();
        base.OnFormClosed(args);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) visibilityTimer.Dispose();
        base.Dispose(disposing);
    }

    private void KeepVisible(object sender, EventArgs args)
    {
        if (!IsHandleCreated || !Enabled || Disposing || IsDisposed) return;

        var foreground = FoxmailSelection.GetForegroundWindow();
        bool hidden = !IsWindowVisible(Handle);
        bool minimized = IsIconic(Handle);
        if (minimized || (!hidden && foreground == lastForeground)) return;
        lastForeground = foreground;

        const uint noMoveNoSize = 0x0001 | 0x0002;
        const uint noActivateOrOwnerReorder = 0x0010 | 0x0200;
        const uint showWindow = 0x0040;
        SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0,
            noMoveNoSize | noActivateOrOwnerReorder | showWindow); // HWND_TOPMOST
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
            return parameters;
        }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0021) // WM_MOUSEACTIVATE
        {
            message.Result = (IntPtr)3; // MA_NOACTIVATE, deliver the mouse click
            return;
        }
        if (message.Msg == 0x0006) // WM_ACTIVATE
        {
            bool active = (message.WParam.ToInt64() & 0xffff) != 0;
            previousWindow = active ? message.LParam : IntPtr.Zero;
        }
        base.WndProc(ref message);
    }

    private async void TranslateClicked(object sender, EventArgs args)
    {
        if (!translate.Enabled || pendingResult != null) return;
        var foreground = FoxmailSelection.GetForegroundWindow();
        var window = foreground == Handle ? previousWindow : foreground;
        translate.Enabled = false;
        settings.Enabled = false;
        info.Text = "正在读取选区…";
        try
        {
            if (foreground == Handle && FoxmailSelection.IsFoxmailWindow(window))
            {
                // Explicit activation via the taskbar can take focus away from the selected mail.
                FoxmailSelection.SetForegroundWindow(window);
                await Task.Delay(100);
            }
            string source = await FoxmailSelection.Read(window, Handle);
            if (String.IsNullOrWhiteSpace(source))
            {
                Present(() => MessageBox.Show(this, "请先选中要翻译的文字", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Information));
                return;
            }

            info.Text = "正在翻译…";
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45)))
            {
                var result = await TranslationService.Translate(source, timeout.Token);
                Present(() => ShowTranslation(result));
            }
        }
        catch (OperationCanceledException)
        {
            ShowError("翻译服务响应超时，请稍后重试。");
        }
        catch (HttpRequestException)
        {
            ShowError("无法连接 Google 翻译，请检查网络后重试。");
        }
        catch (InvalidOperationException error)
        {
            ShowError(error.Message);
        }
        catch (Exception)
        {
            ShowError("无法读取选区或处理译文，请在 Foxmail 正文重新选中文字后重试。");
        }
        finally
        {
            if (!IsDisposed)
            {
                info.Text = "在 Foxmail 框选文字";
                translate.Enabled = true;
                settings.Enabled = true;
            }
        }
    }

    private void ShowError(string message)
    {
        Present(() => MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning));
    }

    private void Present(Action show)
    {
        if (IsDisposed) return;
        if (IsIconic(Handle)) pendingResult = show;
        else show();
    }

    private void ShowTranslation(Translation result)
    {
        using (var popup = new Form())
        {
            popup.Text = "简体中文译文";
            popup.StartPosition = FormStartPosition.CenterScreen;
            popup.TopMost = true;
            popup.MinimizeBox = false;
            popup.Font = Font;
            popup.ClientSize = new Size(590, 300);
            popup.MinimumSize = new Size(360, 220);

            var heading = new Label { Text = result.Service + "  ·  自动识别：" + result.Languages +
                (String.IsNullOrEmpty(result.OnlineFailure) ? "" : Environment.NewLine + result.OnlineFailure),
                Dock = DockStyle.Top, Height = String.IsNullOrEmpty(result.OnlineFailure) ? 30 : 54,
                TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
            var body = new TextBox
            {
                AccessibleName = "简体中文译文", Multiline = true, ReadOnly = true,
                Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, Text = result.Text,
                BackColor = SystemColors.Window, Font = new Font("Microsoft YaHei UI", 12f)
            };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44,
                FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 6, 0, 0) };
            var close = new Button { Text = "关闭", DialogResult = DialogResult.Cancel };
            var copy = new Button { Text = "复制中文", Width = 100 };
            var copied = new Label { AutoSize = true, Margin = new Padding(0, 6, 8, 0) };
            copy.Click += (sender, args) =>
            {
                try
                {
                    Clipboard.SetDataObject(result.Text, true, 5, 60);
                    copied.Text = "已复制";
                }
                catch (ExternalException)
                {
                    copied.Text = "剪贴板正忙，请重试";
                }
            };
            buttons.Controls.AddRange(new Control[] { close, copy, copied });
            popup.Padding = new Padding(14, 5, 14, 4);
            popup.Controls.Add(body);
            popup.Controls.Add(heading);
            popup.Controls.Add(buttons);
            popup.CancelButton = close;
            popup.ActiveControl = copy;
            popup.ShowDialog(this);
        }
    }
}

internal static class FoxmailSelection
{
    [DllImport("user32.dll")]
    internal static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetForegroundWindow(IntPtr window);

    internal static bool IsFoxmailWindow(IntPtr window)
    {
        uint processId;
        if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out processId) == 0)
            return false;

        using (var process = Process.GetProcessById((int)processId))
            return String.Equals(process.ProcessName, "Foxmail", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly SemaphoreSlim UiaWorker = new SemaphoreSlim(1, 1);

    internal static async Task<string> Read(IntPtr window, IntPtr owner)
    {
        if (GetForegroundWindow() != window || !IsFoxmailWindow(window))
            throw new InvalidOperationException("请切回 Foxmail 邮件正文，选中文字后直接点击浮窗。");

        if (!UiaWorker.Wait(0))
            throw new InvalidOperationException("Foxmail 正文暂未响应，请稍后重新框选。");

        var read = Task.Run(() =>
        {
            try { return ReadDocument(window); }
            catch (ElementNotAvailableException) { return null; }
            finally { UiaWorker.Release(); }
        });
        if (await Task.WhenAny(read, Task.Delay(900)) != read)
            throw new InvalidOperationException("读取 Foxmail 正文超时，请重新框选后再试。");
        var selection = await read;
        if (selection == null || GetForegroundWindow() != window)
            throw new InvalidOperationException("未能定位 Foxmail 正文，请在邮件正文重新框选后再试。");
        // Rich copy retains the mail renderer's paragraph and list structure. A valid
        // UIA text range remains available when the renderer does not provide a fresh copy.
        return await FoxmailClipboard.ReadSelection(window, owner) ?? selection;
    }

    private static string ReadDocument(IntPtr window)
    {
        var current = AutomationElement.FocusedElement;
        bool document = false;
        TextPattern textPattern = null;
        while (current != null)
        {
            if (current.Current.IsPassword) return null;
            var type = current.Current.ControlType;
            if (!document && (type == ControlType.List || type == ControlType.DataGrid))
                return null;
            document |= type == ControlType.Document;
            object pattern;
            if (type == ControlType.Document && textPattern == null &&
                current.TryGetCurrentPattern(TextPattern.Pattern, out pattern))
                textPattern = (TextPattern)pattern;
            if (current.Current.NativeWindowHandle == window.ToInt32())
            {
                if (!document) return null;
                if (textPattern == null) return "";
                string selected = String.Join(Environment.NewLine, textPattern.GetSelection()
                    .Select(range => range.GetText(12001)).Where(value => !String.IsNullOrWhiteSpace(value)));
                if (selected.Length > 12000)
                    throw new InvalidOperationException("所选文字超过 12,000 字符，请分段翻译。");
                return selected;
            }

            current = TreeWalker.RawViewWalker.GetParent(current);
        }
        return null;
    }
}

internal static class FoxmailClipboard
{
    private const uint UnicodeText = 13;
    private const int MaxSelection = 12000;

    internal static async Task<string> ReadSelection(IntPtr window, IntPtr owner)
    {
        // Copy is an explicit fallback for Foxmail renderers without a UIA text selection provider.
        // Check focus again after the snapshot so a switch to another app never gets a Ctrl+C.
        using (var saved = new ClipboardSnapshot())
        {
            for (var attempt = 0; !OpenClipboard(owner); attempt++)
            {
                if (attempt == 5) throw new InvalidOperationException("剪贴板正忙，请重试。");
                await Task.Delay(30);
            }

            uint before;
            try
            {
                saved.Capture();
                before = GetClipboardSequenceNumber();
            }
            finally
            {
                CloseClipboard();
            }

            if (FoxmailSelection.GetForegroundWindow() != window ||
                GetClipboardSequenceNumber() != before)
                throw new InvalidOperationException("读取前窗口或剪贴板已变化，请重新框选。");

            if (new[] { 0x10, 0x11, 0x12, 0x5b, 0x5c }.Any(key => GetAsyncKeyState(key) < 0))
                throw new InvalidOperationException("请松开键盘修饰键，再点击翻译。");

            var keys = new[] { Key(0x11, false), Key(0x43, false), Key(0x43, true), Key(0x11, true) };
            if (SendInput((uint)keys.Length, keys, Marshal.SizeOf(typeof(Input))) != keys.Length)
                throw new InvalidOperationException("Foxmail 未能复制选区，请重试。");

            // Foxmail updates the clipboard asynchronously. An unchanged sequence is never a selection.
            var wait = Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < 1250)
            {
                if (GetClipboardSequenceNumber() != before && OpenClipboard(owner))
                {
                    try
                    {
                        if (!FoxmailSelection.IsFoxmailWindow(GetClipboardOwner()))
                            throw new InvalidOperationException("复制时剪贴板被另一程序更新，请重新框选。");
                        string text = ReadUnicodeText();
                        if (!String.IsNullOrEmpty(text))
                            text = SelectionLayout.RestoreListMarkers(text, ReadClipboardHtml());
                        saved.Restore();
                        if (FoxmailSelection.GetForegroundWindow() != window)
                            throw new InvalidOperationException("读取时切换了窗口，请重新框选。");
                        if (text != null && text.Length > MaxSelection)
                            throw new InvalidOperationException("所选文字超过 12,000 字符，请分段翻译。");
                        return text;
                    }
                    finally
                    {
                        CloseClipboard();
                    }
                }
                await Task.Delay(25);
            }
            return null;
        }
    }

    private static string ReadClipboardHtml()
    {
        var handle = GetClipboardData(RegisterClipboardFormat("HTML Format"));
        if (handle == IntPtr.Zero || GlobalSize(handle).ToUInt64() > 262144) return null;
        var address = GlobalLock(handle);
        if (address == IntPtr.Zero) return null;
        try
        {
            var buffer = new byte[(int)GlobalSize(handle).ToUInt64()];
            Marshal.Copy(address, buffer, 0, buffer.Length);
            string html = Encoding.UTF8.GetString(buffer).TrimEnd('\0');
            const string open = "<!--StartFragment-->";
            int start = html.IndexOf(open, StringComparison.OrdinalIgnoreCase);
            int end = html.IndexOf("<!--EndFragment-->", StringComparison.OrdinalIgnoreCase);
            return start >= 0 && end >= start + open.Length
                ? html.Substring(start + open.Length, end - start - open.Length) : null;
        }
        finally { GlobalUnlock(handle); }
    }

    private static string ReadUnicodeText()
    {
        var handle = GetClipboardData(UnicodeText);
        if (handle == IntPtr.Zero) return null;
        var address = GlobalLock(handle);
        if (address == IntPtr.Zero) return null;
        try
        {
            int limit = (int)Math.Min((ulong)MaxSelection + 1, GlobalSize(handle).ToUInt64() / 2);
            int length = 0;
            while (length < limit && Marshal.ReadInt16(address, length * 2) != 0) length++;
            return Marshal.PtrToStringUni(address, length);
        }
        finally
        {
            GlobalUnlock(handle);
        }
    }

    private sealed class ClipboardSnapshot : IDisposable
    {
        private readonly Dictionary<uint, IntPtr> formats = new Dictionary<uint, IntPtr>();

        internal void Capture()
        {
            uint format = 0;
            while ((format = EnumClipboardFormats(format)) != 0)
            {
                if (format == 0x80 || (format >= 0x200 && format < 0x400))
                    throw new InvalidOperationException("当前剪贴板格式无法暂存，请先复制一段普通文字后再翻译。");

                var handle = GetClipboardData(format);
                var copy = handle == IntPtr.Zero ? IntPtr.Zero : OleDuplicateData(handle, (ushort)format, 0);
                if (copy == IntPtr.Zero)
                    throw new InvalidOperationException("暂时无法保留剪贴板内容，请重试。");
                formats.Add(format, copy);
            }
        }

        internal void Restore()
        {
            if (!EmptyClipboard()) return;
            foreach (uint format in formats.Keys.ToArray())
            {
                if (SetClipboardData(format, formats[format]) != IntPtr.Zero)
                    formats.Remove(format); // Windows now owns this handle.
            }
        }

        public void Dispose()
        {
            foreach (var item in formats)
            {
                if (item.Key == 2 || item.Key == 9 || item.Key == 0x82)
                    DeleteObject(item.Value);
                else if (item.Key == 14 || item.Key == 0x8e)
                    DeleteEnhMetaFile(item.Value);
                else
                {
                    if (item.Key == 3 || item.Key == 0x83)
                    {
                        var pict = GlobalLock(item.Value);
                        if (pict != IntPtr.Zero)
                        {
                            DeleteMetaFile(Marshal.ReadIntPtr(pict, IntPtr.Size == 8 ? 16 : 12));
                            GlobalUnlock(item.Value);
                        }
                    }
                    GlobalFree(item.Value);
                }
            }
            formats.Clear();
        }
    }

    private static Input Key(ushort virtualKey, bool release)
    {
        return new Input
        {
            Type = 1,
            Data = new InputData { Keyboard = new KeyboardInput
                { VirtualKey = virtualKey, Flags = release ? 2u : 0u } }
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input { internal uint Type; internal InputData Data; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] internal KeyboardInput Keyboard;
        [FieldOffset(0)] internal MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        internal ushort VirtualKey, ScanCode;
        internal uint Flags, Time;
        internal UIntPtr Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        internal int X, Y;
        internal uint Data, Flags, Time;
        internal UIntPtr Extra;
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")] private static extern uint EnumClipboardFormats(uint format);
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("ole32.dll")] private static extern IntPtr OleDuplicateData(IntPtr source, ushort format, uint flags);
    [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr handle);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
    [DllImport("gdi32.dll")] private static extern bool DeleteMetaFile(IntPtr handle);
    [DllImport("gdi32.dll")] private static extern bool DeleteEnhMetaFile(IntPtr handle);
}

internal sealed class Translation
{
    internal string Text;
    internal string Languages;
    internal string Service;
    internal string OnlineFailure;
}

internal static class TranslationService
{
    private const string Currency = @"(?i:US\$|CA\$|A\$|HK\$|USD|EUR|RMB|CNY|GBP|RUB|JPY|CAD|AUD|MXN|BRL|HKD|SGD|AED|SAR|INR|руб\.?)|[$€£¥₽₹]";
    private const string Amount = @"\d+(?:[.,]\d+)*(?:[ \u00a0\u202f]\d{3}(?:[.,]\d+)*)?";
    private const string Code = @"[A-Za-z0-9]+(?:[./×-][A-Za-z0-9]+)*";
    private static readonly Regex Protected = new Regex(
        @"(?<![\p{L}\p{N}])(?:(?:" + Currency + @")[ \u00a0\u202f]*" + Amount +
        "|" + Amount + @"[ \u00a0\u202f]*(?:" + Currency + @")" +
        @"|(?i:Incoterms)(?:[ \u00a0]+20\d{2})?" +
        @"|(?i:ECE|UNECE)[ \u00a0]+R[ \u00a0]*\d+(?:[.-]\d+)*" +
        @"|(?i:EXW|FCA|FAS|FOB|CFR|CNF|C&F|CIF|CPT|CIP|DAP|DPU|DDP|DAT|DDU|FCL|LCL|LATU|T/T|L/C)" +
        @"|(?=" + Code + @"(?=$|[^A-Za-z0-9]))(?=[A-Za-z0-9./×-]*\d)" + Code +
        @"|[A-Z]{2,}(?:[-/][A-Z]{2,})*)(?![\p{L}\p{N}])",
        RegexOptions.CultureInvariant);
    private static readonly Dictionary<string, string> LanguageNames = new Dictionary<string, string>
    {
        { "ru", "俄语" }, { "en", "英语" }, { "es", "西班牙语" }, { "zh-CN", "简体中文" },
        { "zh-TW", "繁体中文" }, { "fr", "法语" }, { "pt", "葡萄牙语" }, { "de", "德语" },
        { "ar", "阿拉伯语" }, { "ja", "日语" }, { "ko", "韩语" }, { "it", "意大利语" }
    };

    internal static string LanguageName(string code)
    {
        if (String.IsNullOrWhiteSpace(code)) return "未识别";
        string name;
        return LanguageNames.TryGetValue(code, out name) ? name : code;
    }

    internal static async Task<Translation> Translate(string source, CancellationToken cancellation)
    {
        var lines = SelectionLayout.Split(source);
        var settings = OnlineSettings.Load();
        string failure = null;
        if (settings.OnlineEnabled)
        {
            using (var online = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                online.CancelAfter(TimeSpan.FromSeconds(18));
                try { return await OnlineTranslation.Translate(lines, Protected, settings, online.Token).ConfigureAwait(false); }
                catch (HttpRequestException) { failure = "无法连接在线翻译服务，请检查网络和接口地址。"; }
                catch (OperationCanceledException)
                {
                    cancellation.ThrowIfCancellationRequested();
                    failure = "在线翻译服务响应超时。";
                }
                catch (InvalidOperationException error) { failure = error.Message; }
            }
            if (!settings.UseOfflineFallback) throw new InvalidOperationException(failure);
        }

        Translation local;
        try { local = await TranslateLocally(lines, cancellation).ConfigureAwait(false); }
        catch (InvalidOperationException error)
        {
            throw new InvalidOperationException(String.Join(" ", new[] { failure, error.Message }.Where(value => value != null)));
        }
        if (local == null)
            throw new InvalidOperationException((failure == null ? "" : failure + " ") + "Argos 离线翻译仅支持英语、俄语和西班牙语。");
        local.Service = "离线翻译 · Argos";
        local.OnlineFailure = failure;
        return local;
    }

    private static async Task<Translation> TranslateLocally(string[] parts, CancellationToken cancellation)
    {
        var rows = parts.Select(line =>
        {
            string prefix = SelectionLayout.GetPrefix(line);
            string body = line.Substring(prefix.Length);
            return new
            {
                prefix,
                text = body,
                spans = Protected.Matches(body).Cast<Match>().Select(match => new
                {
                    start = Encoding.UTF32.GetByteCount(body.Substring(0, match.Index)) / 4,
                    end = Encoding.UTF32.GetByteCount(body.Substring(0, match.Index + match.Length)) / 4
                }).ToArray()
            };
        }).ToArray();

        var serializer = new JavaScriptSerializer();
        string output = await OfflineWorker.Request(serializer.Serialize(rows), cancellation).ConfigureAwait(false);
        var result = serializer.Deserialize<Dictionary<string, string>>(output);
        string translation;
        if (!result.TryGetValue("translation", out translation)) return null;
        return new Translation { Text = translation, Languages = LanguageName(result["language"]) };
    }
}

internal static class OfflineWorker
{
    private static readonly SemaphoreSlim Requests = new SemaphoreSlim(1, 1);
    private static readonly object Lifecycle = new object();
    private static Process worker;
    private static bool stopped;

    internal static void WarmIfEnabled()
    {
        Task.Run(async () =>
        {
            try
            {
                var settings = OnlineSettings.Load();
                if (settings.OnlineEnabled && !settings.UseOfflineFallback) return;
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45)))
                    await Request("null", timeout.Token).ConfigureAwait(false);
            }
            catch (InvalidOperationException) { }
            catch (OperationCanceledException) { }
        });
    }

    internal static async Task<string> Request(string json, CancellationToken cancellation)
    {
        await Requests.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            Process process;
            lock (Lifecycle)
            {
                cancellation.ThrowIfCancellationRequested();
                if (stopped) throw new OperationCanceledException();
                if (worker != null && worker.HasExited) DropWorker();
                if (worker == null) worker = Start();
                process = worker;
            }
            using (cancellation.Register(() =>
            {
                lock (Lifecycle)
                {
                    if (worker == process) Kill(process);
                }
            }))
            {
                byte[] input = Encoding.UTF8.GetBytes(json + "\n");
                var pipe = process.StandardInput.BaseStream;
                await pipe.WriteAsync(input, 0, input.Length, cancellation).ConfigureAwait(false);
                await pipe.FlushAsync(cancellation).ConfigureAwait(false);
                string output = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                if (output == null)
                    throw new IOException("The translation worker exited.");
                return output;
            }
        }
        catch (Exception error)
        {
            lock (Lifecycle) DropWorker();
            cancellation.ThrowIfCancellationRequested();
            if (!(error is IOException || error is System.ComponentModel.Win32Exception)) throw;
            throw new InvalidOperationException("本地翻译运行库未能完成请求，请重试或检查程序目录。", error);
        }
        finally { Requests.Release(); }
    }

    private static Process Start()
    {
        string directory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "翻译运行库");
        string runtime = Path.Combine(directory, "python.exe");
        string script = Path.Combine(directory, "translate.py");
        if (!File.Exists(runtime) || !File.Exists(script))
            throw new InvalidOperationException("缺少「翻译运行库」，请将完整运行库放在程序旁边。");
        var process = Process.Start(new ProcessStartInfo(runtime, "-B \"" + script + "\" --worker")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = directory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8
        });
        process.BeginErrorReadLine();
        return process;
    }

    internal static void Stop()
    {
        lock (Lifecycle)
        {
            stopped = true;
            // Killing unblocks any pending pipe read. Its request owns disposal.
            if (worker == null) return;
            if (Requests.Wait(0))
            {
                try { DropWorker(); }
                finally { Requests.Release(); }
            }
            else Kill(worker);
        }
    }

    private static void DropWorker()
    {
        if (worker == null) return;
        Kill(worker);
        worker.Dispose();
        worker = null;
    }

    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
