using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Wallpaper3D
{
    // Masaüstü simgelerinin arkasına yerleşen çocuk pencere.
    // Kendi iş parçacığında yaşar: Explorer'ın penceresine bağlı çocuk pencere, iki iş parçacığının girdi kuyruğunu
    // birleştirir. Arayüz iş parçacığı bir an meşgul olsa (görsel yükleme vb.) masaüstünün sağ tık menüsü de beklerdi.
    class DesktopWindow : NativeWindow
    {
        public volatile bool NeedsRedraw = true;
        public const int WM_CLOSEHOST = 0x8001;   // WM_APP + 1: pencereyi kendi iş parçacığında kapat

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case 0x0014: m.Result = (IntPtr)1; return;               // WM_ERASEBKGND
                case 0x000F: ValidateRect(Handle, IntPtr.Zero); NeedsRedraw = true; return; // WM_PAINT
                case 0x0021: m.Result = (IntPtr)3; return;               // WM_MOUSEACTIVATE -> MA_NOACTIVATE
                case 0x0084: m.Result = (IntPtr)(-1); return;            // WM_NCHITTEST -> HTTRANSPARENT: tıklamalar simgelere gitsin
                case WM_CLOSEHOST: DestroyHandle(); PostQuitMessage(0); return;
            }
            base.WndProc(ref m);
        }

        [DllImport("user32.dll")] static extern bool ValidateRect(IntPtr h, IntPtr r);
        [DllImport("user32.dll")] static extern void PostQuitMessage(int code);
    }

    // Canlı (hareketli) duvar kağıdı: pencereyi masaüstüne takar ve ayrı bir iş parçacığında çizer.
    class LiveWallpaper : IDisposable
    {
        DesktopWindow host;
        Thread thread, winThread;
        volatile bool running;
        readonly object sync = new object();

        class Pending { public int Monitor; public Bitmap Photo, Depth, Layer, BgDepth, Caption; public float Strength, Focus; public bool Provisional; }
        readonly List<Pending> pending = new List<Pending>();
        readonly Dictionary<int, float[]> paramUpdates = new Dictionary<int, float[]>();

        public volatile FxSettings Fx = new FxSettings();
        public volatile bool Invert, ShowDepth;
        public volatile bool PauseOnBattery = true, PauseOnFullscreen = true;
        public volatile int FpsCap;                  // 0 otomatik (hareket 60, ortam 30), 30, 60
        public volatile string QualityMode = "auto"; // auto, high, balanced
        public DateTime PauseUntil = DateTime.MinValue;
        public volatile string PauseReason;           // null: çalışıyor; "full", "battery", "user"
        public volatile float AvgFrameMs;
        public volatile int CaptionPos;              // masaüstü yazısının köşesi (0 kapalı)
        public volatile int Quality = 1;
        public string AttachMode { get; private set; }
        public string LastError { get; private set; }
        public bool IsRunning { get { return running; } }
        public string Layout { get; private set; }

        public bool HostAlive { get { var h = host; return h != null && h.Handle != IntPtr.Zero && W32.IsWindow(h.Handle); } }

        public IntPtr TestParent { get; set; }   // yalnızca testler: masaüstü yerine verilen pencereye bağlan

        [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
        IntPtr parentHandle;

        // Masaüstündeki yerimiz hâlâ doğru mu? Explorer uykudan dönüşte, oturum açılırken ya da Windows
        // başlangıcında masaüstü katmanlarını yeniden kurabilir: pencere yaşar ama arkada kalır ya da bağı kopar.
        // null: her şey yolunda; "reordered": sıra düzeltildi; başka bir metin: yeniden bağlanmak gerekiyor.
        public string CheckPlacement()
        {
            var h = host;
            if (h == null || h.Handle == IntPtr.Zero || !W32.IsWindow(h.Handle)) return "host destroyed";
            if (!W32.IsWindowVisible(h.Handle)) return "host hidden";
            IntPtr parent = GetParent(h.Handle);
            if (parent != parentHandle || !W32.IsWindow(parent)) return "parent changed";
            if (AttachMode == "progman")
            {
                IntPtr pm = W32.FindWindow("Progman", null);
                if (pm == IntPtr.Zero) return null;                   // Explorer henüz hazır değil: sonra yeniden bakılır
                if (pm != parent) return "progman recreated";
                // üstten alta: önce simge katmanı (SHELLDLL_DefView), sonra biz, en altta statik duvar kağıdı (WorkerW)
                IntPtr defView = W32.FindWindowEx(pm, IntPtr.Zero, "SHELLDLL_DefView", null);
                bool sawDefView = false;
                for (IntPtr c = GetWindow(pm, 5 /*GW_CHILD*/); c != IntPtr.Zero; c = GetWindow(c, 2 /*GW_HWNDNEXT*/))
                {
                    if (c == defView) { sawDefView = true; continue; }
                    if (c == h.Handle)
                    {
                        if (defView == IntPtr.Zero || sawDefView) return null;
                        // simgelerin üstüne çıkmışız (masaüstü tıklamaları/sağ tık bize gelirdi): simgelerin altına in
                        W32.SetWindowPos(h.Handle, defView, 0, 0, 0, 0, W32.SWP_NOMOVE | W32.SWP_NOSIZE | W32.SWP_NOACTIVATE);
                        h.NeedsRedraw = true;
                        return "reordered";
                    }
                    if (W32.ClassOf(c) == "WorkerW")
                    {
                        // statik duvar kağıdı katmanı üstümüze çıkmış: kendimizi yeniden simgelerin hemen altına al
                        W32.SetWindowPos(h.Handle, defView != IntPtr.Zero ? defView : IntPtr.Zero, 0, 0, 0, 0, W32.SWP_NOMOVE | W32.SWP_NOSIZE | W32.SWP_NOACTIVATE);
                        h.NeedsRedraw = true;
                        return "reordered";
                    }
                }
                return null;
            }
            return W32.IsWindowVisible(parent) ? null : "workerw hidden";
        }

        // monitör düzeninin imzası: yalnızca gerçekten değiştiğinde yeniden başlatmak için
        public static string LayoutSignature()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var s in Screen.AllScreens) sb.Append(s.Bounds.ToString()).Append(";");
            return sb.ToString();
        }

        // UI iş parçacığından çağrılır.
        public void Start()
        {
            if (running) return;
            Layout = LayoutSignature();
            var virt = SystemInformation.VirtualScreen;
            string mode = "workerw";
            IntPtr parent = TestParent != IntPtr.Zero ? TestParent : FindDesktopParent(out mode);
            if (parent == IntPtr.Zero) throw new Exception("desktop window not found");
            AttachMode = mode;
            parentHandle = parent;

            var pt = new W32.POINT { X = virt.X, Y = virt.Y };
            W32.MapWindowPoints(IntPtr.Zero, parent, ref pt, 1);

            var cp = new CreateParams
            {
                Caption = "Atmos Live",
                Parent = parent,
                X = pt.X, Y = pt.Y, Width = virt.Width, Height = virt.Height,
                Style = W32.WS_CHILD | W32.WS_VISIBLE | W32.WS_CLIPSIBLINGS | W32.WS_CLIPCHILDREN,
                // progman: katmanlı + saydam (WS_EX_TRANSPARENT) pencere tıklamaları alttaki simge katmanına geçirir
                ExStyle = W32.WS_EX_NOACTIVATE | (mode == "progman" ? W32.WS_EX_LAYERED | W32.WS_EX_TRANSPARENT : 0)
            };
            // pencere kendi ileti döngüsü olan ayrı bir iş parçacığında kurulur (bkz. DesktopWindow)
            Exception createError = null;
            DesktopWindow created = null;
            var ready = new ManualResetEvent(false);
            winThread = new Thread(() =>
            {
                winThreadId = GetCurrentThreadId();
                try
                {
                    created = new DesktopWindow();
                    created.CreateHandle(cp);
                    if (mode == "progman")
                    {
                        // Windows 11 24H2+: Progman yönlendirme yüzeyi kullanmadığı için katmanlı çocuk pencere gerekir
                        W32.SetLayeredWindowAttributes(created.Handle, 0, 255, 0x2);
                        IntPtr defView = W32.FindWindowEx(parent, IntPtr.Zero, "SHELLDLL_DefView", null);
                        if (defView != IntPtr.Zero)
                            W32.SetWindowPos(created.Handle, defView, 0, 0, 0, 0, W32.SWP_NOMOVE | W32.SWP_NOSIZE | W32.SWP_NOACTIVATE);
                    }
                }
                catch (Exception ex) { createError = ex; }
                ready.Set();
                if (createError != null) return;
                MSG msg;
                while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref msg); DispatchMessage(ref msg); }
            }) { IsBackground = true, Name = "Atmos desktop window" };
            winThread.Start();
            ready.WaitOne();
            if (createError != null) { winThread = null; throw createError; }
            host = created;

            running = true;
            LastError = null;
            thread = new Thread(RenderLoop) { IsBackground = true, Name = "Atmos render" };
            thread.Start();
            Store.Log("live start: " + mode + " " + Layout);
        }

        public void Stop()
        {
            if (!running && host == null) return;
            running = false;
            if (thread != null) { thread.Join(3000); thread = null; }
            if (host != null)
            {
                // pencere yalnızca kendi iş parçacığında yok edilebilir; Explorer pencereyi zaten yok ettiyse döngüyü bitir
                if (host.Handle != IntPtr.Zero) PostMessage(host.Handle, DesktopWindow.WM_CLOSEHOST, IntPtr.Zero, IntPtr.Zero);
                else PostThreadMessage(winThreadId, 0x0012 /*WM_QUIT*/, IntPtr.Zero, IntPtr.Zero);
                if (winThread != null && !winThread.Join(3000)) Store.Log("live: window thread did not exit");
                host = null;
            }
            winThread = null;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int ptX, ptY; }
        [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr h, uint min, uint max);
        [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG msg);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, int msg, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        volatile uint winThreadId;

        public void Dispose() { Stop(); }

        // monitor = -1: tüm monitörler. Bitmap'lerin sahipliği bu sınıfa geçer.
        public void SetImage(int monitor, Bitmap photo, Bitmap depth, float strength, float focus, Bitmap layer = null, Bitmap bgDepth = null, Bitmap caption = null, bool provisional = false)
        {
            lock (sync)
            {
                for (int i = pending.Count - 1; i >= 0; i--)
                    if (pending[i].Monitor == monitor || monitor == -1)
                    {
                        DisposeP(pending[i]);
                        pending.RemoveAt(i);
                    }
                pending.Add(new Pending { Monitor = monitor, Photo = photo, Depth = depth, Layer = layer, BgDepth = bgDepth, Caption = caption, Strength = strength, Focus = focus, Provisional = provisional });
            }
        }

        // yazının tasarlanacağı yükseklik: en yüksek monitör
        public static int CaptionRefHeight() { int h = 0; foreach (var s in Screen.AllScreens) h = Math.Max(h, s.Bounds.Height); return Math.Max(480, h); }

        static void DisposeP(Pending p)
        {
            p.Photo.Dispose(); p.Depth.Dispose();
            if (p.Layer != null) p.Layer.Dispose();
            if (p.BgDepth != null) p.BgDepth.Dispose();
            if (p.Caption != null) p.Caption.Dispose();
        }

        public void SetParams(int monitor, float strength, float focus)
        {
            lock (sync) paramUpdates[monitor] = new[] { strength, focus };
            Redraw();
        }

        public void Redraw() { var h = host; if (h != null) h.NeedsRedraw = true; }

        // Explorer masaüstünü kurdu mu? (Progman ve simgeleri taşıyan SHELLDLL_DefView var mı)
        public static bool DesktopReady()
        {
            IntPtr progman = W32.FindWindow("Progman", null);
            if (progman == IntPtr.Zero) return false;
            if (W32.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero) return true;
            bool found = false;
            W32.EnumWindows((top, l) =>
            {
                if (W32.FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero) { found = true; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        static IntPtr FindDesktopParent(out string mode)
        {
            IntPtr progman = W32.FindWindow("Progman", null);
            IntPtr res;
            // Explorer'dan duvar kağıdı katmanını (WorkerW) oluşturmasını iste
            W32.SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(1), 0, 1000, out res);
            W32.SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, 0, 1000, out res);

            if (W32.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null) != IntPtr.Zero)
            {
                mode = "progman"; // Windows 11 24H2 ve sonrası
                return progman;
            }
            IntPtr worker = IntPtr.Zero;
            W32.EnumWindows((top, l) =>
            {
                if (W32.FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                    worker = W32.FindWindowEx(IntPtr.Zero, top, "WorkerW", null);
                return true;
            }, IntPtr.Zero);
            mode = "workerw";
            return worker != IntPtr.Zero ? worker : progman;
        }

        // Normal (statik) Windows duvar kağıdını ayarlar; path null ise mevcut olanı yeniden çizdirir.
        public static void SetStaticWallpaper(string path)
        {
            try
            {
                if (path == null)
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop"))
                        path = k == null ? null : k.GetValue("WallPaper") as string;
                    Native.SystemParametersInfo(0x14, 0, path ?? "", 0);
                    return;
                }
                using (var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", true))
                {
                    k.SetValue("WallpaperStyle", "10");
                    k.SetValue("TileWallpaper", "0");
                }
                Native.SystemParametersInfo(0x14, 0, path, 0x01 | 0x02);
            }
            catch { }
        }

        class Mon
        {
            public Rectangle Bounds, Work;
            public float X, Y;
            public GLImage Cur, Prev;
            public double FadeStart = -10;
            public bool Covered;
        }

        // ---- örtülme: tüm üst düzey pencereler içinde monitörün çalışma alanını tamamen kaplayan var mı ----
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int idx);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
        static readonly HashSet<string> ShellClasses = new HashSet<string>
            { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "SHELLDLL_DefView", "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow" };

        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        static readonly uint selfPid = (uint)Process.GetCurrentProcess().Id;
        string lastCoverLog = "";

        // Bir monitör ancak büyütülmüş ya da tam ekran, tıklamayı geçirmeyen gerçek bir pencereyle örtülüyse duraklar
        // (saydam bindirmeler, bildirimler, araç pencereleri sayılmaz).
        void UpdateCovered(List<Mon> mons, IntPtr self)
        {
            foreach (var m in mons) m.Covered = false;
            var who = new System.Text.StringBuilder();
            W32.EnumWindows((h, l) =>
            {
                if (!W32.IsWindowVisible(h) || IsIconic(h)) return true;
                int ex = GetWindowLong(h, -20);
                if ((ex & (W32.WS_EX_TOOLWINDOW | 0x20 /*TRANSPARENT*/ | W32.WS_EX_NOACTIVATE)) != 0) return true;
                int cloaked;
                if (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                string cls = W32.ClassOf(h);
                if (ShellClasses.Contains(cls)) return true;
                // Atmos'un kendi penceresi (ayarlar büyütülmüşken) masaüstünü "örtmüş" sayılmaz
                uint pid; GetWindowThreadProcessId(h, out pid);
                if (pid == selfPid) return true;
                W32.RECT r;
                if (!W32.GetWindowRect(h, out r)) return true;
                bool zoomed = IsZoomed(h);
                foreach (var m in mons)
                {
                    bool full = r.Left <= m.Bounds.Left && r.Top <= m.Bounds.Top && r.Right >= m.Bounds.Right && r.Bottom >= m.Bounds.Bottom;
                    bool max = zoomed && r.Left <= m.Work.Left + 16 && r.Top <= m.Work.Top + 16 && r.Right >= m.Work.Right - 16 && r.Bottom >= m.Work.Bottom - 16;
                    if (full || max)
                    {
                        // gizlilik: günlüğe yalnızca pencere sınıfı yazılır (başlıklar tarayıcı sekmesi vb. içerebilir)
                        if (!m.Covered) who.Append(cls).Append(' ').Append(full ? "fullscreen" : "maximized").Append("; ");
                        m.Covered = true;
                    }
                }
                return true;
            }, IntPtr.Zero);
            string s = who.ToString();
            if (s != lastCoverLog) { lastCoverLog = s; Store.Log("covered by: " + (s == "" ? "(none)" : s)); }
        }
        internal static bool OnBattery()
        {
            try { return SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline; }
            catch { return false; }
        }

        void RenderLoop()
        {
            GLView view = null;
            var mons = new List<Mon>();
            var all = new HashSet<GLImage>();
            try
            {
                view = new GLView(host.Handle);
                var virt = SystemInformation.VirtualScreen;
                foreach (var s in Screen.AllScreens) mons.Add(new Mon { Bounds = s.Bounds, Work = s.WorkingArea });

                var clock = Stopwatch.StartNew();
                double last = 0, lastFrame = -1, lastCover = -1, lastPower = -1;
                const double FadeSec = 1.2;
                var frame = new RenderFrame();
                int measured = 0; double measureSum = 0; int frameNo = 0;
                bool onBattery = false, imagesChanged = false;
                var newImages = new List<Pending>();
                var newParams = new List<KeyValuePair<int, float[]>>();

                while (running)
                {
                    double now = clock.Elapsed.TotalSeconds;
                    // kuyruktakiler kilidin içinde yalnızca alınır; dokulara yükleme (büyük fotoğrafta onlarca ms) kilidin dışında yapılır,
                    // böylece arayüz iş parçacığı (SetParams / SetImage) beklemez
                    lock (sync)
                    {
                        if (pending.Count > 0) { newImages.AddRange(pending); pending.Clear(); }
                        if (paramUpdates.Count > 0) { newParams.AddRange(paramUpdates); paramUpdates.Clear(); }
                    }
                    foreach (var p in newImages)
                    {
                        try
                        {
                            var img = view.CreateImage(p.Photo, p.Depth, true, p.Layer, p.BgDepth);
                            img.Strength = p.Strength; img.Focus = p.Focus; img.Provisional = p.Provisional;
                            view.SetCaption(img, p.Caption, CaptionRefHeight());
                            all.Add(img);
                            for (int i = 0; i < mons.Count; i++)
                            {
                                if (p.Monitor != -1 && p.Monitor != i) continue;
                                mons[i].Prev = mons[i].Cur;
                                mons[i].Cur = img;
                                mons[i].FadeStart = now;
                            }
                        }
                        finally { DisposeP(p); }
                        imagesChanged = true;
                    }
                    newImages.Clear();
                    foreach (var kv in newParams)
                        for (int i = 0; i < mons.Count; i++)
                            if ((kv.Key == -1 || kv.Key == i) && mons[i].Cur != null)
                            { mons[i].Cur.Strength = kv.Value[0]; mons[i].Cur.Focus = kv.Value[1]; }
                    newParams.Clear();

                    float dt = (float)Math.Min(0.1, now - last);
                    last = now;
                    var fx = Fx;
                    if (PauseOnFullscreen && now - lastCover > 0.5) { lastCover = now; UpdateCovered(mons, host.Handle); }
                    if (!PauseOnFullscreen) foreach (var m in mons) m.Covered = false;
                    // güç durumu saniyede bir sorulur (her döngüde sormak boşuna sistem çağrısı)
                    if (now - lastPower > 1.0) { lastPower = now; onBattery = OnBattery(); }
                    bool battery = PauseOnBattery && onBattery;
                    bool userPaused = DateTime.Now < PauseUntil;

                    W32.POINT c;
                    W32.GetCursorPos(out c);

                    bool anyVisible = false, moving = false, fading = false;
                    float a = 1f - (float)Math.Exp(-dt * 4.5);
                    bool followMouse = fx.Camera == 1 || fx.Camera == 3;
                    foreach (var m in mons)
                    {
                        if (m.Prev != null && now - m.FadeStart < FadeSec) fading = true;
                        if (m.Covered) continue;
                        anyVisible = true;
                        if (battery || userPaused || !followMouse) continue;
                        float tx = (c.X - (m.Bounds.Left + m.Bounds.Width / 2f)) / (m.Bounds.Width / 2f);
                        float ty = (c.Y - (m.Bounds.Top + m.Bounds.Height / 2f)) / (m.Bounds.Height / 2f);
                        tx = Math.Max(-1, Math.Min(1, tx));
                        ty = Math.Max(-1, Math.Min(1, ty));
                        if (Invert) { tx = -tx; ty = -ty; }
                        float nx = m.X + (tx - m.X) * a, ny = m.Y + (ty - m.Y) * a;
                        if (Math.Abs(nx - m.X) > 0.0004f || Math.Abs(ny - m.Y) > 0.0004f) moving = true;
                        m.X = nx; m.Y = ny;
                    }


                    PauseReason = !anyVisible ? "full" : battery ? "battery" : userPaused ? "user" : null;
                    bool animate = fx.Animated && anyVisible && !battery && !userPaused;
                    bool dirty = moving || fading || host.NeedsRedraw || animate;
                    int fps = FpsCap > 0 ? FpsCap : (moving || fading ? 60 : 30);
                    double minInterval = 1.0 / Math.Max(10, fps);

                    if (dirty && (now - lastFrame) >= minInterval * 0.95)
                    {
                        lastFrame = now;
                        host.NeedsRedraw = false;
                        bool measure = (++frameNo % 30) == 0;
                        var t0 = clock.Elapsed.TotalMilliseconds;
                        view.MakeCurrent();
                        view.Clear(virt.Width, virt.Height);
                        frame.Fx = fx;
                        frame.Time = now;
                        frame.ShowDepth = ShowDepth;
                        frame.Quality = QualityMode == "balanced" ? 0 : QualityMode == "high" ? 1 : Quality;
                        foreach (var m in mons)
                        {
                            int vx = m.Bounds.Left - virt.Left;
                            int vy = virt.Bottom - m.Bounds.Bottom;
                            frame.MX = m.X; frame.MY = m.Y;
                            frame.CapPos = CaptionPos;
                            frame.CapInsetTop = m.Work.Top - m.Bounds.Top;
                            frame.CapInsetBottom = m.Bounds.Bottom - m.Work.Bottom;
                            double fade = (now - m.FadeStart) / FadeSec;
                            bool mf = m.Prev != null && fade < 1.0;
                            if (mf)
                            {
                                frame.Alpha = 1f;
                                view.Draw(m.Prev, vx, vy, m.Bounds.Width, m.Bounds.Height, frame);
                            }
                            frame.Alpha = mf ? (float)(0.5 - 0.5 * Math.Cos(Math.PI * fade)) : 1f;
                            view.Draw(m.Cur, vx, vy, m.Bounds.Width, m.Bounds.Height, frame);
                            if (!mf && m.Prev != null) { m.Prev = null; imagesChanged = true; }
                        }
                        if (measure)
                        {
                            // kare süresi ölçümü (dikey eşitleme beklemesi hariç); zayıf ekran kartında kaliteyi düşür
                            GL.glFinish();
                            measureSum += clock.Elapsed.TotalMilliseconds - t0; measured++;
                            if (measured >= 4)
                            {
                                AvgFrameMs = (float)(measureSum / measured);
                                if (QualityMode == "auto")
                                {
                                    if (Quality == 1 && AvgFrameMs > 13) { Quality = 0; Store.Log("render quality -> balanced (" + AvgFrameMs.ToString("0.0") + " ms)"); }
                                    else if (Quality == 0 && AvgFrameMs < 4) Quality = 1;
                                }
                                measured = 0; measureSum = 0;
                            }
                        }
                        view.Swap();

                        // artık hiçbir monitörde görünmeyen dokuları bırak (yalnızca yeni görsel geldiğinde ya da geçiş bittiğinde)
                        if (imagesChanged)
                        {
                            imagesChanged = false;
                            var used = new HashSet<GLImage>();
                            foreach (var m in mons) { if (m.Cur != null) used.Add(m.Cur); if (m.Prev != null) used.Add(m.Prev); }
                            all.RemoveWhere(img => { if (used.Contains(img)) return false; view.DeleteImage(img); return true; });
                        }
                    }
                    else if (PauseReason != null) Thread.Sleep(120);   // duraklatılmışken (tam ekran, pil, kullanıcı) seyrek uyan
                    else if (dirty)
                    {
                        // sıradaki kareye kadar uyu (eskiden 2 ms'de bir boşuna uyanıyordu)
                        int ms = (int)((lastFrame + minInterval * 0.95 - clock.Elapsed.TotalSeconds) * 1000);
                        Thread.Sleep(Math.Max(1, Math.Min(20, ms)));
                    }
                    else Thread.Sleep(20);
                }
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Store.Log("live error: " + ex);
                running = false;
            }
            finally
            {
                if (view != null)
                {
                    try { foreach (var img in all) view.DeleteImage(img); } catch { }
                    view.Dispose();
                }
            }
        }
    }
}
