using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;

namespace CodexCamera
{
    static class Program
    {
        internal static readonly string BaseDir = AppDomain.CurrentDomain.BaseDirectory;
        internal static readonly string WorkDir = Path.GetFullPath(Path.Combine(BaseDir, "..", "work"));
        internal static bool TestUi;
        [STAThread]
        static void Main(string[] args)
        {
            Native.EnableDpi();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Directory.CreateDirectory(WorkDir);
            TestUi = args.Contains("--test-ui");
            if (args.Length > 0 && args[0] == "--self-test") { SelfTest.Run(); return; }
            if (args.Length > 0 && args[0] == "--diagnose") { Diagnose(); return; }
            if (args.Contains("--watch")) { AutoStart.Run(); return; }
            if (!args.Contains("--managed")) AutoStart.Resume();
            bool first;
            using (var mutex = new Mutex(true, AutoStart.CameraMutex, out first))
            {
                if (!first) return;
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log("UI error: " + e.Exception.Message); };
                Application.Run(new CameraForm());
            }
        }
        internal static void Log(string value)
        {
            try { File.AppendAllText(Path.Combine(WorkDir, "camera.log"), DateTime.Now.ToString("s") + " " + value + Environment.NewLine, new UTF8Encoding(false)); } catch { }
        }
        static void Diagnose()
        {
            var lines = new List<string>();
            lines.Add("Foreground=" + Native.GetForegroundWindow() + "; target=" + Native.IsTargetWindow(Native.GetForegroundWindow()));
            foreach (var p in Process.GetProcesses().Where(p => p.ProcessName.Equals("ChatGPT", StringComparison.OrdinalIgnoreCase) || p.ProcessName.Equals("Codex", StringComparison.OrdinalIgnoreCase)))
            {
                if (p.MainWindowHandle == IntPtr.Zero) continue;
                try
                {
                    var t = Locator.Find(p.MainWindowHandle);
                    lines.Add(t == null ? "No unique Codex composer: " + p.Id : "Composer located; hwnd=" + t.Window + "; edit=" + t.EditRect + "; anchor=" + t.Anchor + "; dpi=" + t.Scale);
                }
                catch (Exception e) { lines.Add(e.GetType().Name + ": " + e.Message); }
            }
            File.WriteAllLines(Path.Combine(WorkDir, "diagnostic.txt"), lines, new UTF8Encoding(false));
        }
    }

    sealed class Target
    {
        internal IntPtr Window;
        internal uint ProcessId;
        internal AutomationElement Editor;
        internal int[] RuntimeId;
        internal string DocumentName;
        internal Rectangle WindowRect, EditRect;
        internal Point Anchor;
        internal double Scale;
        internal int AttachmentCount;
        internal bool IsDot;
        internal DateTime Observed;
        internal bool SameConversation(Target other)
        {
            return other != null && Window == other.Window && ProcessId == other.ProcessId && DocumentName == other.DocumentName && IsDot == other.IsDot && RuntimeId.SequenceEqual(other.RuntimeId);
        }
    }

    static class ComposerLayout
    {
        internal static bool IsLegacyToolbar(Rectangle editor, Rectangle button)
        {
            return button.Left >= editor.Left - 35 && button.Left < editor.Right && button.Top >= editor.Bottom - 15 && button.Top < editor.Bottom + 180;
        }
        internal static bool IsDotAttachment(Rectangle editor, Rectangle button, double scale)
        {
            return IsLegacyToolbar(editor, button) || (button.Left < editor.Left && button.Right >= editor.Left - 80 * scale && button.Right <= editor.Left + 10 * scale
                && button.Bottom >= editor.Top - 12 * scale && button.Top <= editor.Bottom + 12 * scale);
        }
        internal static Point Anchor(Rectangle add, Rectangle permission, double scale, bool dot)
        {
            int size = (int)Math.Round(28 * scale);
            if (dot) return new Point(add.Left - size - (int)(5 * scale), add.Top + (add.Height - size) / 2);
            Rectangle anchor = permission.IsEmpty ? add : permission;
            return new Point(anchor.Right + (int)(5 * scale), add.Top + (add.Height - size) / 2);
        }
    }
    static class Locator
    {
        static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        internal static async Task<T> Query<T>(Func<T> query, int timeout)
        {
            if (!await Gate.WaitAsync(0)) throw new InvalidOperationException("输入框正在重新定位，请稍后再试。");
            var job = Task.Run(delegate { try { return query(); } finally { Gate.Release(); } });
            if (await Task.WhenAny(job, Task.Delay(timeout)) != job) throw new TimeoutException("聊天输入框暂时没有响应，请稍后重试。");
            return await job;
        }
        internal static Target Find(IntPtr hwnd)
        {
            if (!Native.IsTargetWindow(hwnd) || Native.IsIconic(hwnd)) return null;
            var root = AutomationElement.FromHandle(hwnd);
            var edits = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
            if (edits.Count == 0)
            {
                Native.WakeAccessibility(hwnd);
                Thread.Sleep(100);
                edits = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
            }
            var buttons = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
            var visibleButtons = new List<AutomationElement>();
            var seenButtons = new HashSet<string>();
            bool codex = false, dotProfile = false;
            foreach (AutomationElement b in buttons)
            {
                if (!seenButtons.Add(string.Join(",", b.GetRuntimeId())) || b.Current.IsOffscreen) continue;
                visibleButtons.Add(b);
                string n = b.Current.Name ?? "";
                if ((n.Contains("当前模式") || n.Contains("current mode") || n.Contains("Switch mode")) && n.IndexOf("Codex", StringComparison.OrdinalIgnoreCase) >= 0) codex = true;
                if ((n.StartsWith("打开 ") && n.EndsWith(" 的个人资料")) || (n.StartsWith("Open ", StringComparison.OrdinalIgnoreCase) && n.EndsWith(" profile", StringComparison.OrdinalIgnoreCase))) dotProfile = true;
            }
            // dot 页面要求专属个人资料入口，再核对唯一消息编辑框和左侧附件按钮。
            bool dot = dotProfile;
            var candidates = new List<AutomationElement>();
            var seenEditors = new HashSet<string>();
            foreach (AutomationElement e in edits)
            {
                var c = e.Current;
                bool richEditor = (c.ClassName ?? "").Split(' ').Contains("ProseMirror");
                bool dotEditor = dot && (c.Name == "消息" || c.Name == "Message");
                if (c.IsEnabled && !c.IsOffscreen && c.IsKeyboardFocusable && (richEditor || dotEditor) && seenEditors.Add(string.Join(",", e.GetRuntimeId()))) candidates.Add(e);
            }
            if (candidates.Count != 1) return null;
            var editor = candidates[0];
            var er = Rect(editor.Current.BoundingRectangle);
            if (er.Width < 120 || er.Height < 15) return null;
            double scale = Native.WindowDpi(hwnd) / 96.0;
            Rectangle add = Rectangle.Empty, permission = Rectangle.Empty;
            int attachments = 0;
            foreach (AutomationElement b in visibleButtons)
            {
                string n = b.Current.Name ?? "";
                var r = Rect(b.Current.BoundingRectangle);
                bool near = dot ? ComposerLayout.IsDotAttachment(er, r, scale) : ComposerLayout.IsLegacyToolbar(er, r);
                if (near && (n == "添加文件等内容" || n == "Add files and more" || n == "Add files")) add = r;
                if (!dot && near && (n == "更改权限" || n == "Change permissions")) permission = r;
                int margin = dot ? (int)(100 * scale) : 40;
                int above = dot ? (int)(400 * scale) : 260;
                if (r.Left >= er.Left - margin && r.Right <= er.Right + margin && r.Bottom <= er.Bottom + 150 && r.Top >= er.Top - above && (n.Contains("移除") || n.Contains("删除附件") || n.StartsWith("Remove", StringComparison.OrdinalIgnoreCase))) attachments++;
            }
            if (add.IsEmpty || (!dot && !codex && permission.IsEmpty)) return null;
            string documentName = "";
            var ancestor = editor;
            for (int i = 0; i < 24 && ancestor != null; i++)
            {
                if (ancestor.Current.ControlType == ControlType.Document) { documentName = ancestor.Current.Name ?? ""; break; }
                ancestor = TreeWalker.ControlViewWalker.GetParent(ancestor);
            }
            if (documentName.Length == 0) return null;
            Native.RECT wr;
            Native.GetWindowRect(hwnd, out wr);
            uint pid; Native.GetWindowThreadProcessId(hwnd, out pid);
            var anchor = ComposerLayout.Anchor(add, permission, scale, dot);
            return new Target { Window = hwnd, ProcessId = pid, Editor = editor, RuntimeId = editor.GetRuntimeId(), DocumentName = documentName,
                WindowRect = wr.ToRectangle(), EditRect = er, Anchor = anchor, Scale = scale, IsDot = dot, AttachmentCount = attachments, Observed = DateTime.UtcNow };
        }
        internal static bool FocusIsEditor(Target target)
        {
            if (Native.GetForegroundWindow() != target.Window) return false;
            var e = AutomationElement.FocusedElement;
            bool found = false;
            for (int i = 0; i < 24 && e != null; i++)
            {
                if (Automation.Compare(e, target.Editor)) found = true;
                if (e.Current.ControlType == ControlType.Document) return found && (e.Current.Name ?? "") == target.DocumentName;
                e = TreeWalker.ControlViewWalker.GetParent(e);
            }
            return false;
        }
        static Rectangle Rect(System.Windows.Rect r) { return r.IsEmpty ? Rectangle.Empty : Rectangle.FromLTRB((int)Math.Round(r.Left), (int)Math.Round(r.Top), (int)Math.Round(r.Right), (int)Math.Round(r.Bottom)); }
    }

    sealed class CameraForm : Form
    {
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ToolTip tip = new ToolTip();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly EventWaitHandle stopSignal = new EventWaitHandle(false, EventResetMode.AutoReset, AutoStart.StopCameraEvent);
        Target target;
        bool scanning, busy, dragging, hover, pressed;
        DateTime nextScan = DateTime.MinValue;
        Point mouseStart, locationStart;
        Point offset = Point.Empty;
        string settings = Path.Combine(Program.BaseDir, "camera-position.txt");
        bool dotPosition;
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { var p = base.CreateParams; p.ExStyle |= 0x08000000; if (!Program.TestUi) p.ExStyle |= 0x00000080; return p; }
        }
        internal CameraForm()
        {
            Text = "Codex / dot 小相机"; AccessibleName = "截图并添加到当前对话";
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = Program.TestUi; TopMost = true;
            StartPosition = FormStartPosition.Manual; Size = new Size(42, 42); Location = new Point(-2000, -2000);
            BackColor = Color.FromArgb(51, 51, 51); DoubleBuffered = true;
            Cursor = Cursors.Hand;
            try { var parts = File.ReadAllText(settings, Encoding.UTF8).Split(','); offset = new Point(int.Parse(parts[0]), int.Parse(parts[1])); } catch { }
            menu.Items.Add("截图并添加到当前对话", null, async delegate { await CaptureAsync(); });
            menu.Items.Add("恢复默认位置", null, delegate { offset = Point.Empty; SavePosition(); nextScan = DateTime.MinValue; });
            menu.Items.Add("退出小相机（下次打开 Codex 恢复）", null, delegate { AutoStart.PauseCurrentSession(); Close(); });
            ContextMenuStrip = menu;
            tray.Icon = MakeIcon(); tray.Text = "Codex 小相机：框选后自动添加图片"; tray.ContextMenuStrip = menu; tray.Visible = true;
            tray.DoubleClick += delegate { tray.ShowBalloonTip(3000, "Codex 小相机", "切回 Codex 或 dot 对话即可看到相机。单击截图；拖动改变位置；右键退出。", ToolTipIcon.Info); };
            tip.SetToolTip(this, "截图并添加到当前对话\n拖动可调整位置 · 右键退出");
            timer.Interval = 140; timer.Tick += Tick; timer.Start();
            Shown += delegate { Hide(); };
            FormClosed += delegate { timer.Stop(); tray.Visible = false; tray.Dispose(); tip.Dispose(); stopSignal.Dispose(); };
            Program.Log("Started");
        }
        void SavePosition()
        {
            try { File.WriteAllText(settings, offset.X + "," + offset.Y, new UTF8Encoding(false)); } catch { }
        }
        async void Tick(object sender, EventArgs e)
        {
            if (stopSignal.WaitOne(0)) { Program.Log("Camera exited by lifecycle controller"); Close(); return; }
            if (busy || dragging || menu.Visible) return;
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == Handle && target != null) fg = target.Window;
            if (!Native.IsTargetWindow(fg) || Native.IsIconic(fg)) { if (Visible) Hide(); return; }
            if (target != null && target.Window == fg && DateTime.UtcNow - target.Observed < TimeSpan.FromSeconds(4)) Place(target);
            else if (Visible) Hide();
            if (scanning || DateTime.UtcNow < nextScan) return;
            scanning = true; nextScan = DateTime.UtcNow.AddMilliseconds(850);
            try
            {
                var found = await Locator.Query(delegate { return Locator.Find(fg); }, 2200);
                if (Native.GetForegroundWindow() == fg && !busy) { target = found; if (found == null) Hide(); else Place(found); }
            }
            catch { if (target == null || DateTime.UtcNow - target.Observed > TimeSpan.FromSeconds(4)) Hide(); }
            finally { scanning = false; }
        }
        void Place(Target t)
        {
            if (dotPosition != t.IsDot)
            {
                dotPosition = t.IsDot;
                settings = Path.Combine(Program.BaseDir, dotPosition ? "dot-camera-position.txt" : "camera-position.txt");
                offset = Point.Empty;
                try { var parts = File.ReadAllText(settings, Encoding.UTF8).Split(','); offset = new Point(int.Parse(parts[0]), int.Parse(parts[1])); } catch { }
            }
            Native.RECT wr; if (!Native.GetWindowRect(t.Window, out wr)) return;
            int size = (int)Math.Round(28 * t.Scale);
            Size = new Size(size, size);
            int x = t.Anchor.X + wr.Left - t.WindowRect.Left + (int)(offset.X * t.Scale);
            int y = t.Anchor.Y + wr.Top - t.WindowRect.Top + (int)(offset.Y * t.Scale);
            Location = new Point(Math.Max(wr.Left, Math.Min(x, wr.Right - size)), Math.Max(wr.Top, Math.Min(y, wr.Bottom - size)));
            if (!Visible) { Show(); Program.Log("Button shown at " + Location); }
            Native.SetWindowPos(Handle, new IntPtr(-1), Left, Top, Width, Height, 0x0010 | 0x0040);
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0021) { m.Result = new IntPtr(3); return; }
            base.WndProc(ref m);
        }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { pressed = true; mouseStart = Cursor.Position; locationStart = Location; Capture = true; }
            base.OnMouseDown(e);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (pressed)
            {
                var delta = new Point(Cursor.Position.X - mouseStart.X, Cursor.Position.Y - mouseStart.Y);
                if (Math.Abs(delta.X) + Math.Abs(delta.Y) > 7) dragging = true;
                if (dragging) Location = new Point(locationStart.X + delta.X, locationStart.Y + delta.Y);
            }
            base.OnMouseMove(e);
        }
        protected override async void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && pressed)
            {
                pressed = false; Capture = false;
                if (dragging && target != null)
                {
                    offset.Offset((int)Math.Round((Left - locationStart.X) / target.Scale), (int)Math.Round((Top - locationStart.Y) / target.Scale));
                    SavePosition(); dragging = false;
                }
                else { dragging = false; await CaptureAsync(); }
            }
            base.OnMouseUp(e);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.Clear(hover ? Color.FromArgb(71, 71, 71) : BackColor);
            e.Graphics.ScaleTransform(Width / 28f, Height / 28f);
            DrawCamera(e.Graphics, Color.FromArgb(238, 238, 238));
        }
        static void DrawCamera(Graphics g, Color color)
        {
            using (var p = new Pen(color, 1.5f))
            using (var path = new GraphicsPath())
            {
                path.AddLines(new PointF[] { new PointF(5, 9), new PointF(9, 9), new PointF(11, 6.5f), new PointF(17, 6.5f), new PointF(19, 9), new PointF(23, 9), new PointF(23, 21), new PointF(5, 21), new PointF(5, 9) });
                p.LineJoin = LineJoin.Round; g.DrawPath(p, path); g.DrawEllipse(p, 10, 11, 8, 8);
            }
        }
        static Icon MakeIcon()
        {
            using (var bitmap = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bitmap))
            {
                g.Clear(Color.FromArgb(50, 50, 50)); g.ScaleTransform(32f / 28, 32f / 28); DrawCamera(g, Color.White);
                IntPtr icon = bitmap.GetHicon(); var result = (Icon)Icon.FromHandle(icon).Clone(); Native.DestroyIcon(icon); return result;
            }
        }
        async Task CaptureAsync()
        {
            if (busy || target == null) return;
            busy = true;
            Bitmap selection = null;
            try
            {
                // 点击时重新锁定窗口、任务及编辑器；不使用过期位置粘贴。
                IntPtr hwnd = target.Window;
                if (Native.GetForegroundWindow() == Handle) Native.SetForegroundWindow(hwnd);
                if (Native.GetForegroundWindow() != hwnd) throw new InvalidOperationException("请先切回要添加图片的对话。");
                Hide();
                while (scanning) await Task.Delay(40);
                Target original = await Locator.Query(delegate { return Locator.Find(hwnd); }, 3000);
                if (original == null) throw new InvalidOperationException("当前页面没有可用的聊天输入框。");
                await Task.Delay(160);
                Native.FlushDesktop();
                Rectangle desktop = SystemInformation.VirtualScreen;
                using (var frozen = new Bitmap(desktop.Width, desktop.Height, PixelFormat.Format24bppRgb))
                {
                    using (Graphics g = Graphics.FromImage(frozen)) g.CopyFromScreen(desktop.Location, Point.Empty, desktop.Size, CopyPixelOperation.SourceCopy);
                    using (var selector = new SelectionForm(frozen, desktop))
                    {
                        if (selector.ShowDialog() != DialogResult.OK) { Native.SetForegroundWindow(original.Window); Program.Log("Capture cancelled"); return; }
                        if (SystemInformation.VirtualScreen != desktop) throw new InvalidOperationException("显示器布局发生变化，请重新截图。");
                        selection = frozen.Clone(selector.Selection, PixelFormat.Format24bppRgb);
                    }
                }
                // 拖选结束后，由本次用户点击恢复原窗口；不允许跳到其他 Codex 窗口。
                Native.SetForegroundWindow(original.Window);
                await Task.Delay(160);
                DateTime focusDeadline = DateTime.UtcNow.AddMilliseconds(2600);
                var current = await Locator.Query(delegate
                {
                    var now = Locator.Find(original.Window);
                    if (!original.SameConversation(now)) throw new InvalidOperationException("原对话已切换，已停止自动添加。");
                    if (Native.GetForegroundWindow() != original.Window) throw new InvalidOperationException("无法恢复原聊天窗口。");
                    if (DateTime.UtcNow > focusDeadline) throw new TimeoutException("输入框定位超时，请重试。");
                    now.Editor.SetFocus();
                    return now;
                }, 3000);
                for (int i = 0; i < 30 && Native.KeysHeld(); i++) await Task.Delay(50);
                if (Native.KeysHeld()) throw new InvalidOperationException("请松开 Ctrl、Alt、Shift 等按键后重试。");
                await Task.Delay(100);
                using (var png = new MemoryStream())
                {
                    selection.Save(png, ImageFormat.Png); png.Position = 0;
                    var data = new DataObject(); data.SetData(DataFormats.Bitmap, true, selection); data.SetData("PNG", false, png);
                    Clipboard.SetDataObject(data, true, 6, 70);
                }
                bool focused = await Locator.Query(delegate { return Locator.FocusIsEditor(current); }, 1800);
                if (!focused) throw new InvalidOperationException("未能确认输入框焦点，已停止自动粘贴。");
                // 只注入粘贴，不清除草稿，也不发送回车。
                if (Native.GetForegroundWindow() != current.Window || Native.KeysHeld()) throw new InvalidOperationException("窗口焦点发生变化，未执行粘贴。");
                if (!Native.Paste()) throw new InvalidOperationException("系统未接受粘贴按键，请重试。");
                Program.Log("Paste injected; target=" + current.Window + "; image=" + selection.Width + "x" + selection.Height);
                bool verified = false;
                for (int i = 0; i < 4; i++)
                {
                    await Task.Delay(350);
                    try
                    {
                        var after = await Locator.Query(delegate { return Locator.Find(current.Window); }, 1800);
                        if (after != null && current.DocumentName == after.DocumentName && after.AttachmentCount > current.AttachmentCount) { verified = true; break; }
                    }
                    catch { break; }
                }
                Program.Log(verified ? "Attachment verified" : "Paste sent; attachment UI not confirmed");
                if (!verified) tray.ShowBalloonTip(2500, "已向对话输入框粘贴图片", "请查看输入框中的图片预览；本工具不会发送消息。", ToolTipIcon.Info);
            }
            catch (Exception e)
            {
                Program.Log("Capture failed: " + e.Message);
                string extra = "";
                if (selection != null)
                {
                    try
                    {
                        string dir = Path.Combine(Program.WorkDir, "recovery"); Directory.CreateDirectory(dir);
                        string path = Path.Combine(dir, "截图-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png");
                        selection.Save(path, ImageFormat.Png); extra = "\n截图已暂存：" + path;
                    }
                    catch { extra = "\n截图暂存失败，请重试。"; }
                }
                tray.ShowBalloonTip(5000, "截图尚未自动加入对话", e.Message + extra, ToolTipIcon.Warning);
            }
            finally { if (selection != null) selection.Dispose(); busy = false; nextScan = DateTime.MinValue; }
        }
    }

    sealed class SelectionForm : Form
    {
        readonly Bitmap frozen;
        readonly Rectangle desktop;
        Point start, current;
        bool selecting;
        internal Rectangle Selection { get; private set; }
        internal SelectionForm(Bitmap image, Rectangle bounds)
        {
            frozen = image; desktop = bounds;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = Program.TestUi; TopMost = true; DoubleBuffered = true;
            StartPosition = FormStartPosition.Manual; Bounds = bounds; AutoScaleMode = AutoScaleMode.None;
            Text = "Codex 截图选区"; Cursor = Cursors.Cross; KeyPreview = true;
            Shown += delegate { Native.SetWindowPos(Handle, new IntPtr(-1), desktop.Left, desktop.Top, desktop.Width, desktop.Height, 0x0040); if (ClientSize != frozen.Size) { DialogResult = DialogResult.Cancel; Close(); return; } Activate(); };
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.DrawImageUnscaled(frozen, 0, 0);
            using (var shade = new SolidBrush(Color.FromArgb(110, 0, 0, 0))) g.FillRectangle(shade, ClientRectangle);
            var r = Geometry.Normalize(start, current, frozen.Size);
            if (selecting && r.Width > 0 && r.Height > 0)
            {
                g.DrawImage(frozen, r, r, GraphicsUnit.Pixel);
                using (var pen = new Pen(Color.FromArgb(111, 184, 255), 2)) g.DrawRectangle(pen, r);
            }
            string text = selecting ? r.Width + " × " + r.Height + "    松开鼠标，自动加入对话    Esc 取消" : "拖动框选截图，松开后自动加入当前对话    ·    Esc 或右键取消";
            Point pointer = PointToClient(Cursor.Position);
            int x = Math.Max(12, Math.Min(pointer.X + 16, Width - 640));
            int y = Math.Max(12, Math.Min(pointer.Y + 26, Height - 55));
            using (var bg = new SolidBrush(Color.FromArgb(240, 35, 38, 43))) g.FillRectangle(bg, x, y, 620, 37);
            using (var font = new Font("Microsoft YaHei UI", 11)) g.DrawString(text, font, Brushes.White, x + 10, y + 8);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) { DialogResult = DialogResult.Cancel; Close(); return; }
            if (e.Button == MouseButtons.Left) { start = current = e.Location; selecting = true; Capture = true; Invalidate(); }
        }
        protected override void OnMouseMove(MouseEventArgs e) { current = e.Location; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || !selecting) return;
            Capture = false; Selection = Geometry.Normalize(start, e.Location, frozen.Size);
            if (Selection.Width < 3 || Selection.Height < 3) { selecting = false; Invalidate(); return; }
            DialogResult = DialogResult.OK; Close();
        }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); } }
    }

    static class Geometry
    {
        internal static Rectangle Normalize(Point a, Point b, Size bounds)
        {
            int l = Math.Min(bounds.Width, Math.Max(0, Math.Min(a.X, b.X))), t = Math.Min(bounds.Height, Math.Max(0, Math.Min(a.Y, b.Y)));
            int r = Math.Max(0, Math.Min(bounds.Width, Math.Max(a.X, b.X))), d = Math.Max(0, Math.Min(bounds.Height, Math.Max(a.Y, b.Y)));
            return Rectangle.FromLTRB(Math.Min(l, r), Math.Min(t, d), Math.Max(l, r), Math.Max(t, d));
        }
    }

    static class Native
    {
        [StructLayout(LayoutKind.Sequential)] internal struct RECT { internal int Left, Top, Right, Bottom; internal Rectangle ToRectangle() { return Rectangle.FromLTRB(Left, Top, Right, Bottom); } }
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] internal static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern bool DestroyIcon(IntPtr icon);
        [DllImport("dwmapi.dll")] static extern int DwmFlush();
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint objectId, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object result);
        [DllImport("user32.dll")] static extern uint SendInput(uint count, INPUT[] inputs, int size);
        [StructLayout(LayoutKind.Sequential)] internal struct INPUT { internal uint type; internal INPUTUNION union; }
        [StructLayout(LayoutKind.Explicit)] internal struct INPUTUNION { [FieldOffset(0)] internal KEYBDINPUT keyboard; [FieldOffset(0)] internal MOUSEINPUT mouse; }
        [StructLayout(LayoutKind.Sequential)] internal struct KEYBDINPUT { internal ushort vk, scan; internal uint flags, time; internal UIntPtr extra; }
        [StructLayout(LayoutKind.Sequential)] internal struct MOUSEINPUT { internal int dx, dy; internal uint data, flags, time; internal UIntPtr extra; }
        internal static void EnableDpi() { try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { SetProcessDPIAware(); } }
        internal static uint WindowDpi(IntPtr hwnd) { try { return GetDpiForWindow(hwnd); } catch { return 96; } }
        internal static void FlushDesktop() { try { DwmFlush(); } catch { } }
        internal static bool IsTargetWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return false;
            try { uint pid; GetWindowThreadProcessId(hwnd, out pid); string n = Process.GetProcessById((int)pid).ProcessName; return n.Equals("ChatGPT", StringComparison.OrdinalIgnoreCase) || n.Equals("Codex", StringComparison.OrdinalIgnoreCase); } catch { return false; }
        }
        internal static void WakeAccessibility(IntPtr hwnd)
        {
            object accessible = null;
            try
            {
                Guid iid = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
                if (AccessibleObjectFromWindow(hwnd, 0xFFFFFFFC, ref iid, out accessible) == 0 && accessible != null)
                {
                    try { accessible.GetType().InvokeMember("accChildCount", System.Reflection.BindingFlags.GetProperty, null, accessible, null); } catch { }
                }
            }
            finally { if (accessible != null && Marshal.IsComObject(accessible)) Marshal.ReleaseComObject(accessible); }
        }
        internal static bool KeysHeld() { return new int[] { 0x10, 0x11, 0x12, 0x5B, 0x5C, 0x01 }.Any(k => (GetAsyncKeyState(k) & 0x8000) != 0); }
        static INPUT Key(ushort key, bool up) { return new INPUT { type = 1, union = new INPUTUNION { keyboard = new KEYBDINPUT { vk = key, flags = up ? 2u : 0u } } }; }
        internal static bool Paste()
        {
            var keys = new[] { Key(0x11, false), Key(0x56, false), Key(0x56, true), Key(0x11, true) };
            if (SendInput(4, keys, Marshal.SizeOf(typeof(INPUT))) == 4) return true;
            SendInput(2, new[] { Key(0x56, true), Key(0x11, true) }, Marshal.SizeOf(typeof(INPUT))); return false;
        }
    }

    static class SelfTest
    {
        internal static void Run()
        {
            var lines = new List<string>();
            Check(Geometry.Normalize(new Point(100, 90), new Point(20, 10), new Size(200, 200)) == new Rectangle(20, 10, 80, 80), "反向拖选", lines);
            Check(Geometry.Normalize(new Point(-20, -10), new Point(250, 260), new Size(200, 200)) == new Rectangle(0, 0, 200, 200), "截图边界裁剪", lines);
            Check(Marshal.SizeOf(typeof(Native.INPUT)) == (IntPtr.Size == 8 ? 40 : 28), "SendInput 原生结构大小", lines);
            using (var source = new Bitmap(100, 80, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(source)) { g.Clear(Color.Navy); g.FillRectangle(Brushes.Coral, 10, 10, 30, 20); }
                using (var crop = source.Clone(new Rectangle(10, 10, 30, 20), PixelFormat.Format24bppRgb)) Check(crop.Width == 30 && crop.Height == 20 && crop.GetPixel(5, 5).ToArgb() == Color.Coral.ToArgb(), "裁剪像素内容", lines);
            }
            var legacyEditor = new Rectangle(600, 900, 800, 100);
            var legacyAdd = new Rectangle(610, 1020, 42, 42);
            var legacyPermission = new Rectangle(900, 1020, 100, 42);
            Check(ComposerLayout.IsLegacyToolbar(legacyEditor, legacyAdd), "保留 Codex 下方附件入口", lines);
            Check(ComposerLayout.Anchor(legacyAdd, legacyPermission, 1.5, false) == new Point(1007, 1020), "保留 Codex 权限右侧位置", lines);
            var dotEditor = new Rectangle(620, 1140, 900, 36);
            var dotAdd = new Rectangle(570, 1137, 42, 42);
            Check(ComposerLayout.IsDotAttachment(dotEditor, dotAdd, 1.5), "dot 同行左侧附件入口", lines);
            Check(ComposerLayout.IsDotAttachment(legacyEditor, legacyAdd, 1.5), "dot 附图后下方工具栏", lines);
            Check(ComposerLayout.IsDotAttachment(new Rectangle(620, 1080, 900, 96), dotAdd, 1.5), "dot 多行输入框", lines);
            Check(!ComposerLayout.IsDotAttachment(dotEditor, new Rectangle(10, 20, 42, 42), 1.5), "排除远处按钮", lines);
            Check(!ComposerLayout.IsDotAttachment(dotEditor, new Rectangle(1000, 1137, 42, 42), 1.5), "排除输入框右侧按钮", lines);
            Check(ComposerLayout.Anchor(dotAdd, Rectangle.Empty, 1.5, true) == new Point(521, 1137), "dot 相机不遮挡编辑框", lines);
            File.WriteAllLines(Path.Combine(Program.WorkDir, "self-test.txt"), lines, new UTF8Encoding(false));
        }
        static void Check(bool ok, string name, List<string> lines) { lines.Add((ok ? "PASS " : "FAIL ") + name); if (!ok) throw new Exception(name); }
    }
}
