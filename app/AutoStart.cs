using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace CodexCamera
{
    static class AutoStart
    {
        internal const string CameraMutex = "Local\\CodexCamera.UserSession.v1";
        internal const string StopCameraEvent = "Local\\CodexCamera.StopCamera.v1";
        const string WatchMutex = "Local\\CodexCamera.Watcher.v1";
        static readonly string PauseFile = Path.Combine(Program.WorkDir, "paused-codex-session.txt");

        internal static void Run()
        {
            bool first;
            using (var mutex = new Mutex(true, WatchMutex, out first))
            {
                if (!first) return;
                Application.Run(new WatchContext());
            }
        }
        internal static void PauseCurrentSession()
        {
            try
            {
                File.WriteAllText(PauseFile, HostSession(), new UTF8Encoding(false));
                Program.Log("Camera paused for current Codex session");
            }
            catch (Exception e) { Program.Log("Pause setting failed: " + e.Message); }
        }
        internal static void Resume()
        {
            try { if (File.Exists(PauseFile)) File.Delete(PauseFile); } catch { }
        }
        internal static string HostSession()
        {
            var keys = new List<string>();
            foreach (string name in new[] { "ChatGPT", "Codex" })
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    using (p)
                    {
                        try
                        {
                            if (p.MainWindowHandle == IntPtr.Zero || p.SessionId != Process.GetCurrentProcess().SessionId) continue;
                            string path = p.MainModule.FileName;
                            // 仅跟随本机 Codex 应用，排除普通 ChatGPT 和无窗口的 CLI 进程。
                            if (path.IndexOf("\\OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) < 0 && !name.Equals("Codex", StringComparison.OrdinalIgnoreCase)) continue;
                            keys.Add(p.Id + ":" + p.StartTime.ToUniversalTime().Ticks + ":" + p.MainWindowHandle);
                        }
                        catch { }
                    }
                }
            }
            keys.Sort(StringComparer.Ordinal);
            return string.Join(";", keys);
        }
        internal static bool CameraRunning()
        {
            try { using (Mutex.OpenExisting(CameraMutex)) return true; }
            catch (WaitHandleCannotBeOpenedException) { return false; }
        }
        static bool IsPaused(string session)
        {
            try { return File.Exists(PauseFile) && File.ReadAllText(PauseFile, Encoding.UTF8) == session; }
            catch { return false; }
        }
        internal static void RequestCameraExit()
        {
            try { using (var signal = EventWaitHandle.OpenExisting(StopCameraEvent)) signal.Set(); }
            catch (WaitHandleCannotBeOpenedException) { }
        }

        sealed class WatchContext : ApplicationContext
        {
            readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
            DateTime nextLaunch = DateTime.MinValue;
            string previousSession = null;
            internal WatchContext()
            {
                timer.Interval = 2000;
                timer.Tick += Tick;
                timer.Start();
                Program.Log("Independent watcher started; pid=" + Process.GetCurrentProcess().Id);
                Tick(this, EventArgs.Empty);
            }
            void Tick(object sender, EventArgs e)
            {
                try
                {
                    string session = HostSession();
                    if (session != previousSession)
                    {
                        Program.Log(session.Length == 0 ? "Watcher: Codex closed or no window" : "Watcher: Codex session detected " + session);
                        previousSession = session;
                    }
                    if (session.Length == 0)
                    {
                        // Codex 不运行时只保留检测器，相机进程也退出。
                        if (CameraRunning()) RequestCameraExit();
                        return;
                    }
                    if (IsPaused(session) || CameraRunning() || DateTime.UtcNow < nextLaunch) return;
                    nextLaunch = DateTime.UtcNow.AddSeconds(8);
                    var info = new ProcessStartInfo(Application.ExecutablePath, "--managed") { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Program.BaseDir };
                    using (var camera = Process.Start(info)) Program.Log("Watcher launched camera; pid=" + camera.Id);
                }
                catch (Exception ex) { nextLaunch = DateTime.UtcNow.AddSeconds(15); Program.Log("Watcher retry: " + ex.Message); }
            }
            protected override void Dispose(bool disposing)
            {
                if (disposing) { timer.Stop(); timer.Dispose(); }
                base.Dispose(disposing);
            }
        }
    }
}
