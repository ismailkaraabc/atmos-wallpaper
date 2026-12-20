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
    // Çağıran iş parçacığını monitör başına DPI farkındalığına (v2) alır. Süreç zaten öyleyse etkisizdir.
    // Süreç farkındalığı başka bir yazılım yüzünden kurulamadıysa (sistem farkındalığında kalır) Windows farklı
    // ölçekli monitörlerin koordinatlarını büyütülmüş verir; masaüstü penceresi ise Explorer'ın çocuğu olduğu için
    // gerçek pikselle çizilir: o monitörde görsel büyümüş ve kesik görünür. Monitör okuma, pencere kurma ve çizim
    // bu yüzden her zaman bu bağlamda yapılır.
    struct DpiScope : IDisposable
    {
        [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
        IntPtr old;
        public static DpiScope Enter()
        {
            var s = new DpiScope();
            try { s.old = SetThreadDpiAwarenessContext(new IntPtr(-4)); } catch { }
            return s;
        }
        public void Dispose()
        {
            if (old != IntPtr.Zero) try { SetThreadDpiAwarenessContext(old); } catch { }
            old = IntPtr.Zero;
        }
    }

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

        class Pending
        {
            public int Monitor; public Bitmap Photo, Depth, Layer, BgDepth, Caption; public float Strength, Focus; public bool Provisional;
            public TexSource Source;      // yüklemeye hazır hâli (SetImage'ı çağıran iş parçacığında kurulur)
            public ImageUpload Upload;      // dokulara yükleme başladıysa
        }
        readonly List<Pending> pending = new List<Pending>();
        readonly Dictionary<int, float[]> paramUpdates = new Dictionary<int, float[]>();

        public volatile FxSettings Fx = new FxSettings();
        public volatile bool Invert, ShowDepth;
        public volatile bool PauseOnBattery = true, PauseOnFullscreen = true;
        public volatile int FpsCap;                  // 0 otomatik (hareket 60, ortam 30), 30, 60
        public volatile string QualityMode = "auto"; // auto, high, balanced, low
        public DateTime PauseUntil = DateTime.MinValue;
        public volatile string PauseReason;           // null: çalışıyor; "full", "battery", "user"
        public volatile float AvgFrameMs;
        public volatile int CaptionPos;              // masaüstü yazısının köşesi (0 kapalı)
        public volatile int Quality = 1;
        public volatile bool SessionLocked;          // oturum kilitli: masaüstü görünmüyor, çizilmez
        public volatile float Fps;                   // son saniyede çizilen kare sayısı (tanılama)
        public string AttachMode { get; private set; }
        public string LastError { get; private set; }
        public bool IsRunning { get { return running; } }
        public string Layout { get; private set; }

        public IntPtr HostHandle { get { var h = host; return h == null ? IntPtr.Zero : h.Handle; } }
        public bool HostAlive { get { var h = host; return h != null && h.Handle != IntPtr.Zero && W32.IsWindow(h.Handle); } }

        public IntPtr TestParent { get; set; }   // yalnızca testler: masaüstü yerine verilen pencereye bağlan

        [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
        IntPtr parentHandle;

        // Masaüstündeki yerimiz hâlâ doğru mu? Explorer uykudan dönüşte, oturum açılırken ya da Windows
        // başlangıcında masaüstü katmanlarını yeniden kurabilir: pencere yaşar ama arkada kalır ya da bağı kopar.
        // null: her şey yolunda; "reordered": sıra düzeltildi; başka bir metin: yeniden bağlanmak gerekiyor.
        public string CheckPlacement() { using (DpiScope.Enter()) return CheckPlacementCore(); }

        string CheckPlacementCore()
        {
            var h = host;
            if (h == null || h.Handle == IntPtr.Zero || !W32.IsWindow(h.Handle)) return "host destroyed";
            if (!W32.IsWindowVisible(h.Handle)) return "host hidden";
            IntPtr parent = GetParent(h.Handle);
            if (parent != parentHandle || !W32.IsWindow(parent)) return "parent changed";
            if (TestParent == IntPtr.Zero)
            {
                // ekran olayı kaçmış olabilir (ör. takma biriminde): sanal ekran başlangıçtakinden farklıysa yeniden kurulmalı
                Rectangle nowVirt;
                ReadMonitors(out nowVirt);
                if (nowVirt != virtRect) return "virtual screen changed " + virtRect + " -> " + nowVirt;
                // pencere kurulduğu yerde mi? (Explorer masaüstünü yeniden düzenlerken çocuk pencereleri kaydırabilir)
                W32.RECT r;
                if (W32.GetWindowRect(h.Handle, out r) && (r.Left != createdRect.Left || r.Top != createdRect.Top || r.Right != createdRect.Right || r.Bottom != createdRect.Bottom))
                {
                    var pt = new W32.POINT { X = virtRect.X, Y = virtRect.Y };
                    W32.MapWindowPoints(IntPtr.Zero, parent, ref pt, 1);
                    W32.SetWindowPos(h.Handle, IntPtr.Zero, pt.X, pt.Y, virtRect.Width, virtRect.Height, W32.SWP_NOACTIVATE | 0x4 /*NOZORDER*/);
                    h.NeedsRedraw = true;
                    Store.Log("live: window moved (" + r.Left + "," + r.Top + " " + (r.Right - r.Left) + "x" + (r.Bottom - r.Top) + ") -> restored");
                    W32.GetWindowRect(h.Handle, out createdRect);   // geri alınamıyorsa her denetimde yeniden denenmesin
                }
            }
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

        // yalnızca testler: gerçek ekranlar yerine bu dikdörtgenler monitör sayılır (tek ekranda çok monitör sınaması)
        public static Rectangle[] TestScreens;
        public volatile int TestCoverMask;           // yalnızca testler: bit n = n. monitör örtülü sayılsın

        static List<Mon> ReadMonitors(out Rectangle virt)
        {
            var list = new List<Mon>();
            if (TestScreens != null)
            {
                virt = Rectangle.Empty;
                foreach (var r in TestScreens) { list.Add(new Mon { Bounds = r, Work = r }); virt = virt.IsEmpty ? r : Rectangle.Union(virt, r); }
                return list;
            }
            // Monitör dikdörtgenleri gerçek pikselle okunur (bkz. DpiScope). Sıra Screen.AllScreens ile aynı kalır:
            // arayüzdeki monitör numaraları ona göredir.
            var real = new Dictionary<string, MONITORINFOEX>(StringComparer.OrdinalIgnoreCase);
            using (DpiScope.Enter())
            {
                try
                {
                    EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr mon, IntPtr dc, ref W32.RECT rc, IntPtr data) =>
                    {
                        var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf(typeof(MONITORINFOEX)) };
                        if (GetMonitorInfo(mon, ref mi) && mi.szDevice != null) real[mi.szDevice] = mi;
                        return true;
                    }, IntPtr.Zero);
                }
                catch { }
            }
            virt = Rectangle.Empty;
            foreach (var s in Screen.AllScreens)
            {
                MONITORINFOEX mi;
                string dev = (s.DeviceName ?? "").Split('\0')[0];
                if (real.TryGetValue(dev, out mi))
                    list.Add(new Mon
                    {
                        Bounds = Rectangle.FromLTRB(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom),
                        Work = Rectangle.FromLTRB(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom),
                        Primary = s.Primary
                    });
                else list.Add(new Mon { Bounds = s.Bounds, Work = s.WorkingArea, Primary = s.Primary });
            }
            // sanal ekran her monitörü içermeli (ekran olayları sırasında iki bilgi bir an tutarsız olabilir)
            foreach (var m in list) virt = virt.IsEmpty ? m.Bounds : Rectangle.Union(virt, m.Bounds);
            if (virt.IsEmpty) virt = SystemInformation.VirtualScreen;
            return list;
        }

        // monitör düzeninin imzası: yalnızca gerçekten değiştiğinde yeniden başlatmak için
        public static string LayoutSignature()
        {
            Rectangle virt;
            var sb = new System.Text.StringBuilder();
            foreach (var m in ReadMonitors(out virt)) sb.Append(m.Bounds.ToString()).Append(";");
            return sb.ToString();
        }

        [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref W32.RECT r, uint flags);
        delegate bool MonitorEnumProc(IntPtr mon, IntPtr dc, ref W32.RECT rc, IntPtr data);
        [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc cb, IntPtr data);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct MONITORINFOEX
        {
            public int cbSize; public W32.RECT rcMonitor, rcWork; public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFOEX mi);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out W32.RECT r);
        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr mon, int type, out uint x, out uint y);

        // günlük için: her monitörün yeri, ölçeği ve çalışma alanı
        static string Describe(List<Mon> mons)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var m in mons)
            {
                int scale = 0;
                try
                {
                    var r = new W32.RECT { Left = m.Bounds.Left, Top = m.Bounds.Top, Right = m.Bounds.Right, Bottom = m.Bounds.Bottom };
                    uint dx, dy;
                    if (GetDpiForMonitor(MonitorFromRect(ref r, 2), 0, out dx, out dy) == 0) scale = (int)Math.Round(dx * 100.0 / 96);
                }
                catch { }
                sb.AppendFormat("[{0},{1} {2}x{3}{4}{5}] ", m.Bounds.Left, m.Bounds.Top, m.Bounds.Width, m.Bounds.Height, scale > 0 ? " %" + scale : "", m.Primary ? " primary" : "");
            }
            return sb.ToString().Trim();
        }

        [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
        [DllImport("gdi32.dll")] static extern int CombineRgn(IntPtr dst, IntPtr a, IntPtr b, int mode);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);

        // Bir monitörü tam kaplayan OpenGL penceresini ekran kartı sürücüsü "tam ekran uygulama" sayıp kareyi masaüstü
        // birleştiricisini atlayarak doğrudan ekrana basabiliyor: "Masaüstünü göster" denince (masaüstü öne gelince) yalnızca
        // duvar kağıdı görünüyor, simgeler ve görev çubuğu kayboluyordu. Bu yüzden pencere hiçbir monitörü tam kaplamaz:
        // her monitörde 1 piksellik bir şerit pencerenin dışında bırakılır (görev çubuğunun altında; yoksa en alttaki satır).
        static void ExcludeStrips(IntPtr h, List<Mon> mons, Rectangle virt)
        {
            try
            {
                IntPtr rgn = CreateRectRgn(0, 0, virt.Width, virt.Height);
                foreach (var m in mons)
                {
                    int x = m.Bounds.Left - virt.Left, y = m.Bounds.Top - virt.Top, w = m.Bounds.Width, hh = m.Bounds.Height;
                    IntPtr cut = m.Work.Top > m.Bounds.Top ? CreateRectRgn(x, y, x + w, y + 1)                 // görev çubuğu üstte
                        : m.Work.Left > m.Bounds.Left ? CreateRectRgn(x, y, x + 1, y + hh)                      // solda
                        : m.Work.Right < m.Bounds.Right ? CreateRectRgn(x + w - 1, y, x + w, y + hh)            // sağda
                        : CreateRectRgn(x, y + hh - 1, x + w, y + hh);                                          // altta ya da gizli
                    CombineRgn(rgn, rgn, cut, 4 /*RGN_DIFF*/);
                    DeleteObject(cut);
                }
                SetWindowRgn(h, rgn, true);   // bölgenin sahipliği sisteme geçer
            }
            catch (Exception ex) { Store.Log("live: window region failed: " + ex.Message); }
        }

        List<Mon> startMons;
        Rectangle virtRect;
        W32.RECT createdRect;

        // UI iş parçacığından çağrılır.
        bool closed;   // çizim döngüsü bitti (sync kilidi altında): artık görsel kabul edilmez

        public void Start() { using (DpiScope.Enter()) StartCore(); }

        void StartCore()
        {
            if (running) return;
            lock (sync) closed = false;
            // monitörler ve sanal ekran bir kez, aynı anda okunur: pencere de çizim de bu tek görüntüye göre kurulur
            Rectangle virt;
            startMons = ReadMonitors(out virt);
            virtRect = virt;
            Layout = LayoutSignature();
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
                DpiScope.Enter();   // pencere gerçek pikselle kurulur; iş parçacığı boyunca geçerli
                try
                {
                    created = new DesktopWindow();
                    created.CreateHandle(cp);
                    ExcludeStrips(created.Handle, startMons, virt);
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

            W32.GetWindowRect(host.Handle, out createdRect);
            running = true;
            LastError = null;
            thread = new Thread(RenderLoop) { IsBackground = true, Name = "Atmos render" };
            thread.Start();
            W32.RECT client;
            GetClientRect(host.Handle, out client);
            Store.Log("live start: " + mode + " " + Describe(startMons) + " window " + createdRect.Left + "," + createdRect.Top + " " + (createdRect.Right - createdRect.Left) + "x" + (createdRect.Bottom - createdRect.Top)
                + " client " + client.Right + "x" + client.Bottom + " virt " + virt.Width + "x" + virt.Height + " forms " + SystemInformation.VirtualScreen.Width + "x" + SystemInformation.VirtualScreen.Height);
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
            // yumuşak kopya ve derinlik eteği burada, çağıranın iş parçacığında hazırlanır (çizim iş parçacığını durdurmaz)
            TexSource source;
            TestMark("prepare begin");
            try { source = GLView.Prepare(photo, depth, layer, bgDepth); }
            catch
            {
                photo.Dispose(); depth.Dispose();
                if (layer != null) layer.Dispose();
                if (bgDepth != null) bgDepth.Dispose();
                if (caption != null) caption.Dispose();
                throw;
            }
            TestMark("prepare end");
            lock (sync)
            {
                // çizim döngüsü bittiyse (hata, durdurma) kuyruğu alacak kimse yok: görsel hemen bırakılır
                if (closed)
                {
                    source.Dispose(); photo.Dispose(); depth.Dispose();
                    if (layer != null) layer.Dispose();
                    if (bgDepth != null) bgDepth.Dispose();
                    if (caption != null) caption.Dispose();
                    return;
                }
                for (int i = pending.Count - 1; i >= 0; i--)
                    if (pending[i].Monitor == monitor || monitor == -1)
                    {
                        DisposeP(pending[i]);
                        pending.RemoveAt(i);
                    }
                pending.Add(new Pending { Monitor = monitor, Photo = photo, Depth = depth, Layer = layer, BgDepth = bgDepth, Caption = caption, Strength = strength, Focus = focus, Provisional = provisional, Source = source });
            }
        }

        // yazının tasarlanacağı yükseklik: en yüksek monitör
        public static int CaptionRefHeight() { Rectangle v; int h = 0; foreach (var m in ReadMonitors(out v)) h = Math.Max(h, m.Bounds.Height); return Math.Max(480, h); }

        static void DisposeP(Pending p)
        {
            if (p.Source != null) { p.Source.Dispose(); p.Source = null; }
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
            public bool Primary;
            public float X, Y;
            public float DrawnX = 9, DrawnY = 9;   // son çizilen karedeki konum
            public bool WasCovered;
            public GLImage Cur, Prev;
            public double FadeStart = -10;
            public bool Covered;
            public bool Dirty = true;          // bu monitörün karesi yeniden hesaplanmalı
            public RenderTarget Target;        // son kare (önbellek)
            public int Frames;                 // kaç kez yeniden hesaplandı (test / tanılama)
        }

        // Çizim düzeyi: 1 yüksek, 0 dengeli, -1 düşük (karenin %75'i hesaplanıp büyütülür), -2 en düşük (%55).
        // Otomatik kipte ölçülen kare süresine göre iner/çıkar; süreç boyunca hatırlanır (yeniden bağlanınca baştan ölçülmez).
        static int autoLevel = 1;
        public static int AutoLevel { get { return autoLevel; } set { autoLevel = Math.Max(-2, Math.Min(1, value)); } }
        static float ScaleOf(int level) { return level == -1 ? 0.75f : level <= -2 ? 0.55f : 1f; }
        public volatile string Stats = "";     // test / tanılama

        // ---- örtülme: tüm üst düzey pencereler içinde monitörün çalışma alanını tamamen kaplayan var mı ----
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int idx);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
        static readonly HashSet<string> ShellClasses = new HashSet<string>
            { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "SHELLDLL_DefView", "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow" };

        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        static readonly uint selfPid = (uint)Process.GetCurrentProcess().Id;
        int lastCoverMask = -1;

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
            // günlüğe yalnızca hangi monitörün örtülü olduğu değişince yazılır (eskiden öndeki pencere her değiştiğinde
            // yazılıyordu: günlüğün beşte dördü bu satırlardı)
            int mask = 0;
            for (int i = 0; i < mons.Count && i < 30; i++) if (mons[i].Covered) mask |= 1 << i;
            if (mask != lastCoverMask)
            {
                lastCoverMask = mask;
                string s = who.ToString();
                Store.Log("covered by: " + (s == "" ? "(none)" : s));
            }
        }

        // ---- kare zamanlaması ----
        // Thread.Sleep'in adımı ~15,6 ms'dir: "1 ms uyu" 15 ms sürer, 60 kare hedefi 36'da kalırdı. Yüksek çözünürlüklü
        // bekleme zamanlayıcısı (Windows 10 1803+) sistemin genel zamanlayıcı adımına dokunmadan ~0,5 ms doğrulukla uyandırır.
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWaitableTimerEx(IntPtr attr, string name, uint flags, uint access);
        [DllImport("kernel32.dll")] static extern bool SetWaitableTimer(IntPtr h, ref long due, int period, IntPtr fn, IntPtr arg, bool resume);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);
        [DllImport("dwmapi.dll")] static extern int DwmGetCompositionTimingInfo(IntPtr hwnd, byte[] info);

        sealed class Pacer : IDisposable
        {
            IntPtr timer; bool period;
            public Pacer()
            {
                try { timer = CreateWaitableTimerEx(IntPtr.Zero, null, 0x2 /*HIGH_RESOLUTION*/, 0x1F0003); } catch { }
                // eski Windows: zamanlayıcı adımı 1 ms'ye indirilir (yalnızca çizim sürerken; bkz. Dispose)
                if (timer == IntPtr.Zero) try { period = timeBeginPeriod(1) == 0; } catch { }
            }
            public bool Precise { get { return timer != IntPtr.Zero; } }
            public void Wait(double ms)
            {
                if (ms <= 0) return;
                if (timer != IntPtr.Zero)
                {
                    long due = -(long)(ms * 10000);
                    if (due < 0 && SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)) { WaitForSingleObject(timer, (uint)ms + 100); return; }
                }
                Thread.Sleep(Math.Max(1, (int)ms));
            }
            public void Dispose()
            {
                if (timer != IntPtr.Zero) { CloseHandle(timer); timer = IntPtr.Zero; }
                if (period) { try { timeEndPeriod(1); } catch { } period = false; }
            }
        }

        // masaüstü birleştiricisinin (ana ekranın) gerçek yenileme hızı, Hz; bilinmiyorsa 0
        internal static double RefreshHz()
        {
            try
            {
                var b = new byte[292];   // DWM_TIMING_INFO (paketli); yalnızca baştaki rateRefresh okunur
                b[0] = 0x24; b[1] = 0x01;
                if (DwmGetCompositionTimingInfo(IntPtr.Zero, b) != 0) return 0;
                uint num = BitConverter.ToUInt32(b, 4), den = BitConverter.ToUInt32(b, 8);
                double hz = den > 0 ? (double)num / den : 0;
                return hz >= 20 && hz <= 600 ? hz : 0;
            }
            catch { return 0; }
        }

        // Hedef kare hızını ekranın yenileme hızının tam bölenine oturtur: 144 Hz ekranda 60 kare 2-2-3 yenilemelik düzensiz
        // adımlarla görünür, 72 kare (her 2 yenilemede bir) eşit adımlarla. 60 Hz ekranda sonuç yine 60'tır (59,94 ise 59,94).
        internal static double PaceFps(double target, double hz)
        {
            if (hz <= 0) return target;
            double k = Math.Max(1, Math.Round(hz / target));
            return hz / k;
        }
        internal static bool OnBattery()
        {
            try { return SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline; }
            catch { return false; }
        }

        // yalnızca testler: kare anları (ms), sahte fare, sahte yenileme hızı, yükleme dilimi (piksel)
        public static readonly List<double> TestFrameTimes = new List<double>();
        public static bool TestFakeCursor;
        public static double TestHz;
        public static int UploadChunk;
        Pacer pacer;

        // kare aralıklarının özeti (ilk yarım saniye atlanır: ilk görselin yüklenmesi)
        public static string TestReport()
        {
            var t = TestFrameTimes;
            if (t.Count < 45) return "intervals: too few frames (" + t.Count + ")";
            var d = new List<double>();
            for (int i = 1; i < t.Count; i++) if (t[i - 1] - t[0] >= 500) d.Add(t[i] - t[i - 1]);
            if (d.Count < 10) return "intervals: too few frames (" + t.Count + ")";
            d.Sort();
            double sum = 0; foreach (var x in d) sum += x;
            int late = 0; double med = d[d.Count / 2];
            foreach (var x in d) if (x > med * 1.5) late++;
            var sb = new System.Text.StringBuilder();
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                "intervals n={0} fps={1:0.0} p5={2:0.0} p50={3:0.0} p95={4:0.0} p99={5:0.0} max={6:0.0} ms, late(>1.5x median)={7}",
                d.Count, 1000 * d.Count / sum, d[(int)(0.05 * d.Count)], med, d[(int)(0.95 * d.Count)], d[(int)(0.99 * d.Count)], d[d.Count - 1], late);
            // en uzun üç aralık ve olay işaretleri (ilk kareden bu yana ms)
            var gaps = new List<KeyValuePair<double, double>>();
            for (int i = 1; i < t.Count; i++) if (t[i - 1] - t[0] >= 500) gaps.Add(new KeyValuePair<double, double>(t[i] - t[i - 1], t[i - 1] - t[0]));
            gaps.Sort((x, y) => y.Key.CompareTo(x.Key));
            sb.Append(" | longest:");
            for (int i = 0; i < 3 && i < gaps.Count; i++) sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, " {0:0.0} ms at {1:0}", gaps[i].Key, gaps[i].Value);
            lock (TestMarks) foreach (var m in TestMarks) sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, " | mark {0:0}: {1}", m.Key - t[0], m.Value);
            return sb.ToString();
        }
        static readonly List<KeyValuePair<double, string>> TestMarks = new List<KeyValuePair<double, string>>();
        static double TestNow() { return Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency; }
        public static void TestMark(string what) { if (TestScreens != null) lock (TestMarks) TestMarks.Add(new KeyValuePair<double, string>(TestNow(), what)); }

        void RenderLoop()
        {
            DpiScope.Enter();   // fare konumu ve pencere dikdörtgenleri monitörlerle aynı (gerçek piksel) ölçüde okunur
            GLView view = null;
            var mons = startMons;
            var virt = virtRect;
            var all = new HashSet<GLImage>();
            var uploads = new List<Pending>();     // dokulara yüklenmeyi bekleyen görseller (ilki yükleniyor olabilir)
            try
            {
                view = new GLView(host.Handle);
                // monitör başına önbellek: yalnızca değişen monitör yeniden hesaplanır (ekran kartı desteklemiyorsa doğrudan çizilir)
                bool cache = view.TargetsAvailable();
                Store.Log("live gl: " + view.Info() + (cache ? "" : " (direct drawing)"));

                var clock = Stopwatch.StartNew();
                double last = 0, lastDue = -1, lastCover = -1, lastPower = -1, lastLevelChange = 0, glFailSince = -1, fpsFrom = 0, lastDraw = -1, hz = 0;
                const double FadeSec = 1.2;
                var frame = new RenderFrame();
                int measured = 0; var samples = new double[3]; int frameNo = 0, fpsFrames = 0;
                bool onBattery = false, imagesChanged = false, swapLogged = false;
                var newParams = new List<KeyValuePair<int, float[]>>();
                FxSettings lastFx = null; bool lastShowDepth = false, lastInvert = false; int lastCap = -1, lastLevel = int.MinValue;
                bool wasPaused = false;
                pacer = new Pacer();
                if (!pacer.Precise) Store.Log("live: high-resolution timer unavailable (1 ms timer period used)");

                while (running)
                {
                    double now = clock.Elapsed.TotalSeconds;
                    // kuyruktakiler kilidin içinde yalnızca alınır; dokulara yükleme kilidin dışında yapılır,
                    // böylece arayüz iş parçacığı (SetParams / SetImage) beklemez
                    lock (sync)
                    {
                        foreach (var p in pending)
                        {
                            // aynı monitöre daha yeni bir görsel geldiyse henüz yüklenmeye başlanmamış eskisi atlanır
                            for (int i = uploads.Count - 1; i >= 0; i--)
                                if (uploads[i].Upload == null && (uploads[i].Monitor == p.Monitor || p.Monitor == -1)) { DisposeP(uploads[i]); uploads.RemoveAt(i); }
                            uploads.Add(p);
                        }
                        pending.Clear();
                        if (paramUpdates.Count > 0) { newParams.AddRange(paramUpdates); paramUpdates.Clear(); }
                    }
                    foreach (var kv in newParams)
                        for (int i = 0; i < mons.Count; i++)
                            if ((kv.Key == -1 || kv.Key == i) && mons[i].Cur != null)
                            { mons[i].Cur.Strength = kv.Value[0]; mons[i].Cur.Focus = kv.Value[1]; mons[i].Dirty = true; }
                    newParams.Clear();

                    float dt = (float)Math.Min(0.1, now - last);
                    last = now;
                    var fx = Fx;
                    if (!PauseOnFullscreen) foreach (var m in mons) m.Covered = false;
                    int coverMask = TestCoverMask;
                    if (coverMask != 0) for (int i = 0; i < mons.Count; i++) mons[i].Covered = (coverMask >> i & 1) != 0;
                    bool locked = SessionLocked;
                    // güç durumu ve ekranın yenileme hızı saniyede bir sorulur (her döngüde sormak boşuna sistem çağrısı)
                    if (now - lastPower > 1.0) { lastPower = now; onBattery = OnBattery(); hz = RefreshHz(); }
                    bool battery = PauseOnBattery && onBattery;
                    bool userPaused = DateTime.Now < PauseUntil;

                    // çizim düzeyi (bkz. ScaleOf) ve tüm monitörleri etkileyen değişiklikler
                    string qm = QualityMode;
                    int level = qm == "low" ? -1 : qm == "balanced" ? 0 : qm == "high" ? 1 : autoLevel;
                    Quality = level;
                    float scale = cache ? ScaleOf(level) : 1f;
                    int cap = CaptionPos; bool showDepth = ShowDepth, invert = Invert;
                    bool paused = battery || userPaused;
                    if (host.NeedsRedraw || !ReferenceEquals(fx, lastFx) || showDepth != lastShowDepth || invert != lastInvert || cap != lastCap || level != lastLevel || paused != wasPaused)
                    {
                        host.NeedsRedraw = false;
                        lastFx = fx; lastShowDepth = showDepth; lastInvert = invert; lastCap = cap; lastLevel = level; wasPaused = paused;
                        foreach (var m in mons) m.Dirty = true;
                    }

                    W32.POINT c;
                    W32.GetCursorPos(out c);
                    if (TestFakeCursor) { c.X = (int)(mons[0].Bounds.Left + mons[0].Bounds.Width * (0.5 + 0.45 * Math.Sin(now * 1.7))); c.Y = (int)(mons[0].Bounds.Top + mons[0].Bounds.Height * (0.5 + 0.4 * Math.Cos(now * 1.1))); }

                    bool anyVisible = false, moving = false, fading = false;
                    float a = 1f - (float)Math.Exp(-dt * 4.5);
                    bool followMouse = fx.Camera == 1 || fx.Camera == 3;
                    foreach (var m in mons)
                    {
                        bool hidden = m.Covered || locked;
                        // örtüsü kalkan monitör hemen güncel kareyi alsın
                        if (m.WasCovered && !hidden) m.Dirty = true;
                        m.WasCovered = hidden;
                        if (m.Prev != null)
                        {
                            // görünmeyen monitörde geçiş canlandırılmaz: tek karede yeni görsele geçilir
                            if (hidden) m.FadeStart = -10;
                            // geçiş sürerken ve bittikten sonraki ilk karede (eski görsel bırakılır) monitör yeniden çizilir
                            m.Dirty = true;
                            if (now - m.FadeStart < FadeSec) fading = true;
                        }
                        if (hidden) continue;
                        anyVisible = true;
                        if (paused || !followMouse) continue;
                        float tx = (c.X - (m.Bounds.Left + m.Bounds.Width / 2f)) / (m.Bounds.Width / 2f);
                        float ty = (c.Y - (m.Bounds.Top + m.Bounds.Height / 2f)) / (m.Bounds.Height / 2f);
                        tx = Math.Max(-1, Math.Min(1, tx));
                        ty = Math.Max(-1, Math.Min(1, ty));
                        if (invert) { tx = -tx; ty = -ty; }
                        m.X += (tx - m.X) * a; m.Y += (ty - m.Y) * a;
                        // Hedefe yaklaşma sürüyorsa akıcı (60) kare. Yeniden çizim kararı son çizilen kareye göre verilir: eskiden
                        // iki döngü arasındaki farka bakılıyordu; kareden hemen sonra dönen döngüde fark ~0 çıkıp "fare durdu"
                        // sanılıyor, döngü boşta uykusuna geçip kare atlıyordu.
                        if (Math.Abs(tx - m.X) > 0.006f || Math.Abs(ty - m.Y) > 0.006f) moving = true;
                        if (Math.Abs(m.X - m.DrawnX) > 0.0004f || Math.Abs(m.Y - m.DrawnY) > 0.0004f) m.Dirty = true;
                    }

                    PauseReason = !anyVisible ? "full" : battery ? "battery" : userPaused ? "user" : null;
                    bool animate = fx.Animated && anyVisible && !paused;
                    // kendiliğinden hareket (Ken Burns, süzülme) yalnızca görünen monitörlerde sürer
                    if (animate) foreach (var m in mons) if (!m.Covered && !locked) m.Dirty = true;
                    bool dirty = false;
                    foreach (var m in mons) if (m.Dirty) dirty = true;
                    // zayıf ekran kartı en düşük düzeyde bile yetişemiyorsa 60 kare zorlanmaz
                    bool slow = level <= -2 && AvgFrameMs > 13;
                    int fps = FpsCap > 0 ? FpsCap : (moving || fading) && !slow ? 60 : 30;
                    double minInterval = 1.0 / Math.Max(10, PaceFps(fps, TestScreens != null && TestHz > 0 ? TestHz : hz));
                    // Kareler mutlak bir takvime göre çizilir (son karenin planlanan anı + aralık): uyanma gecikmeleri birikmez.
                    double due = lastDue + minInterval;
                    bool drew = false;

                    if (dirty && now >= due - 0.0005)
                    {
                        // geride kalındıysa (boşta bekleme, yükleme, duraklama) takvim şimdiden başlar
                        lastDue = now - due > minInterval ? now : due;
                        drew = true;
                        bool measure = (++frameNo % 10) == 0;
                        var t0 = clock.Elapsed.TotalMilliseconds;
                        bool glOk = view.MakeCurrent();
                        frame.Fx = fx;
                        frame.Time = now;
                        frame.ShowDepth = showDepth;
                        frame.Quality = level >= 1 ? 1 : 0;
                        frame.CapPos = cap;
                        long drawnPx = 0, visiblePx = 0;
                        if (!cache) view.Clear(virt.Width, virt.Height);
                        foreach (var m in mons)
                        {
                            long px = (long)m.Bounds.Width * m.Bounds.Height;
                            if (!m.Covered) visiblePx += px;
                            if (cache && !m.Dirty && m.Target != null) continue;
                            int vx = m.Bounds.Left - virt.Left, vy = virt.Bottom - m.Bounds.Bottom, vw = m.Bounds.Width, vh = m.Bounds.Height;
                            float s = 1f;
                            if (cache)
                            {
                                int tw = Math.Max(1, (int)Math.Round(vw * scale)), th = Math.Max(1, (int)Math.Round(vh * scale));
                                if (m.Target == null || m.Target.W != tw || m.Target.H != th) { view.DeleteTarget(m.Target); m.Target = view.CreateTarget(tw, th); }
                                view.BeginTarget(m.Target);
                                vx = 0; vy = 0; vw = tw; vh = th; s = scale;
                            }
                            frame.MX = m.X; frame.MY = m.Y;
                            frame.CapInsetTop = (m.Work.Top - m.Bounds.Top) * s;
                            frame.CapInsetBottom = (m.Bounds.Bottom - m.Work.Bottom) * s;
                            double fade = (now - m.FadeStart) / FadeSec;
                            bool mf = m.Prev != null && fade < 1.0;
                            if (mf)
                            {
                                frame.Alpha = 1f;
                                view.Draw(m.Prev, vx, vy, vw, vh, frame);
                            }
                            frame.Alpha = mf ? (float)(0.5 - 0.5 * Math.Cos(Math.PI * fade)) : 1f;
                            view.Draw(m.Cur, vx, vy, vw, vh, frame);
                            if (!mf && m.Prev != null) { m.Prev = null; imagesChanged = true; }
                            m.Dirty = false; m.Frames++;
                            m.DrawnX = m.X; m.DrawnY = m.Y;
                            if (!m.Covered) drawnPx += px;
                        }
                        if (cache)
                        {
                            view.EndTarget();
                            view.Clear(virt.Width, virt.Height);
                            foreach (var m in mons)
                                if (m.Target != null) view.Blit(m.Target, m.Bounds.Left - virt.Left, virt.Bottom - m.Bounds.Bottom, m.Bounds.Width, m.Bounds.Height);
                        }
                        if (measure && drawnPx > 0)
                        {
                            // kare süresi ölçümü (dikey eşitleme beklemesi hariç), görünen tüm monitörler çizilseydi alacağı süreye çevrilir;
                            // zayıf ekran kartında düzey iner (önce örnek sayısı, sonra hesaplanan çözünürlük)
                            GL.glFinish();
                            samples[measured++] = (clock.Elapsed.TotalMilliseconds - t0) * visiblePx / drawnPx;
                            if (measured >= 3)
                            {
                                // ortanca: tek seferlik takılma (ör. yeni görselin dokusu ilk kez kullanılırken) düzeyi düşürmesin
                                Array.Sort(samples);
                                AvgFrameMs = (float)samples[1];
                                if (QualityMode == "auto")
                                {
                                    if (AvgFrameMs > 13 && autoLevel > (cache ? -2 : 0))
                                    {
                                        autoLevel--; lastLevelChange = now;
                                        Store.Log("render level -> " + autoLevel + " (" + AvgFrameMs.ToString("0.0") + " ms)");
                                    }
                                    else if (autoLevel < 1 && now - lastLevelChange > 20 && AvgFrameMs < (autoLevel == 0 ? 4 : 5))
                                    {
                                        autoLevel++; lastLevelChange = now;
                                        Store.Log("render level -> " + autoLevel + " (" + AvgFrameMs.ToString("0.0") + " ms)");
                                    }
                                }
                                measured = 0;
                            }
                        }
                        // SwapBuffers'ın sonucu yalnızca günlüğe yazılır: katmanlı masaüstü penceresinde zararsız bir FALSE,
                        // canlı duvar kağıdını boş yere yeniden kurdurmasın. Bağlam kaybını MakeCurrent ve FatalError yakalar.
                        if (!view.Swap() && !swapLogged) { swapLogged = true; Store.Log("live: SwapBuffers failed (logged once)"); }
                        if (TestScreens != null) TestFrameTimes.Add(TestNow());
                        if (now - lastDraw > 0.25) { fpsFrames = 0; fpsFrom = now; } else fpsFrames++;
                        lastDraw = now;
                        if (now - fpsFrom >= 1.0) { Fps = (float)(fpsFrames / (now - fpsFrom)); fpsFrames = 0; fpsFrom = now; }
                        if ((frameNo & 15) == 0 || TestScreens != null)
                        {
                            var sb = new System.Text.StringBuilder("frames=" + frameNo + " level=" + level + " ms=" + AvgFrameMs.ToString("0.0") + " cache=" + cache);
                            for (int i = 0; i < mons.Count; i++) sb.Append(" mon" + i + "=" + mons[i].Frames);
                            Stats = sb.ToString();
                        }

                        // artık hiçbir monitörde görünmeyen dokuları bırak (yalnızca yeni görsel geldiğinde ya da geçiş bittiğinde)
                        if (imagesChanged)
                        {
                            imagesChanged = false;
                            var used = new HashSet<GLImage>();
                            foreach (var m in mons) { if (m.Cur != null) used.Add(m.Cur); if (m.Prev != null) used.Add(m.Prev); }
                            all.RemoveWhere(img => { if (used.Contains(img)) return false; view.DeleteImage(img); return true; });
                        }

                        // Bağlam düştüyse (sürücü sıfırlandı, ekran kartı belleği tükendi) çizim sessizce boşa gider ve görüntü
                        // donuk kalır: döngü hata ile biter, uygulama canlı duvar kağıdını yeniden kurar.
                        if ((frameNo & 63) == 0) { string fatal = view.FatalError(); if (fatal != null) throw new Exception(fatal); }
                        if (glOk) glFailSince = -1;
                        else if (glFailSince < 0) glFailSince = now;
                        else if (now - glFailSince > 30) throw new Exception("OpenGL drawing fails (context or window lost)");
                    }

                    // ---- kare aralığında yapılan işler (sıradaki kareyi geciktirmezler) ----
                    // Yeni görsel dokulara dilim dilim yüklenir: hareket sürerken kare başına bir dilim (~2 MP, birkaç ms),
                    // kimse bakmıyorken ya da hiçbir şey kıpırdamıyorken arka arkaya.
                    bool uploading = uploads.Count > 0;
                    if (uploading)
                    {
                        var p = uploads[0];
                        bool done = false;
                        try
                        {
                            if (p.Upload == null) { p.Upload = view.BeginImage(p.Source); TestMark("upload begin"); }
                            done = view.StepImage(p.Upload, UploadChunk > 0 ? UploadChunk : 2000000);
                            if (done)
                            {
                                var img = p.Upload.Image;
                                img.Strength = p.Strength; img.Focus = p.Focus; img.Provisional = p.Provisional;
                                view.SetCaption(img, p.Caption, CaptionRefHeight());
                                all.Add(img);
                                // geçiş, yükleme bittikten sonra başlar (eskiden yüklemeden önceki an alınıyor, geçişin başı atlanıyordu)
                                double t = clock.Elapsed.TotalSeconds;
                                for (int i = 0; i < mons.Count; i++)
                                {
                                    // görsel tek bir monitör için gelse de henüz görseli olmayan monitör siyah kalmaz, aynı görseli alır
                                    if (p.Monitor != -1 && p.Monitor != i && (mons[i].Cur != null || p.Monitor >= mons.Count)) continue;
                                    mons[i].Prev = mons[i].Cur;
                                    mons[i].Cur = img;
                                    mons[i].FadeStart = t;
                                    mons[i].Dirty = true;
                                }
                                imagesChanged = true;
                            }
                        }
                        catch { view.AbortImage(p.Upload); uploads.RemoveAt(0); DisposeP(p); throw; }
                        if (done) { TestMark("upload end"); uploads.RemoveAt(0); DisposeP(p); TestMark("disposed"); }
                    }

                    // örtülme denetimi (pencere listesi taraması, ~1 ms) da kareden sonra yapılır
                    if (PauseOnFullscreen && now - lastCover > 0.5)
                    {
                        lastCover = now;
                        UpdateCovered(mons, host.Handle);
                    }

                    // ---- bekleme ----
                    double after = clock.Elapsed.TotalSeconds;
                    if (uploading && !drew && !dirty) { }                       // yalnızca yükleme var: beklemeden sürdür
                    else if (PauseReason != null && !dirty) Thread.Sleep(uploads.Count > 0 ? 1 : 120);   // duraklatılmışken seyrek uyan
                    else if (dirty || drew) pacer.Wait(Math.Min(50, (lastDue + minInterval - after) * 1000));   // sıradaki kare anına kadar
                    else pacer.Wait(1000.0 / 30);                                // boşta: fare 30 Hz yoklanır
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
                if (pacer != null) { pacer.Dispose(); pacer = null; }
                // Yarım kalan yükleme ve kuyrukta bekleyen görseller, döngü hata ile bitse de bırakılır (eskiden yalnızca olağan
                // çıkışta bırakılıyor, her hatalı denemede ~100 MB sonlandırıcıya kalıyordu).
                lock (sync) { closed = true; uploads.AddRange(pending); pending.Clear(); }
                foreach (var p in uploads) { try { if (view != null && p.Upload != null) view.AbortImage(p.Upload); } catch { } DisposeP(p); }
                uploads.Clear();
                if (view != null)
                {
                    try { foreach (var m in mons) view.DeleteTarget(m.Target); foreach (var img in all) view.DeleteImage(img); } catch { }
                    view.Dispose();
                }
            }
        }
    }
}
