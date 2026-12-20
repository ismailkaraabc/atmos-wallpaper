using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly: System.Reflection.AssemblyTitle("Atmos Wallpaper")]
[assembly: System.Reflection.AssemblyProduct("Atmos Wallpaper")]
[assembly: System.Reflection.AssemblyVersion("1.3.2.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.3.2.0")]

namespace Wallpaper3D
{
    static class Program
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);

        [STAThread]
        static int Main(string[] args)
        {
            // monitör başına DPI farkındalığı (v2); yoksa sistem DPI farkındalığı
            bool dpiSet = false;
            try { dpiSet = W32.SetProcessDpiAwarenessContext(new IntPtr(-4)) != IntPtr.Zero; } catch { }
            if (!dpiSet) try { Native.SetProcessDPIAware(); } catch { }

            // ---- geliştirme / test modları ----
            // --monitors <çıktı.txt>: canlı çizimin gördüğü monitör düzenini yazar
            if (args.Length >= 2 && args[0] == "--monitors") { File.WriteAllText(args[1], LiveWallpaper.LayoutSignature() + " | forms " + System.Windows.Forms.SystemInformation.VirtualScreen); return 0; }
            // yapay zekâ alt süreci: Atmos.exe --ort <depth|inpaint|upscale> <giris.bin> <cikis.bin>
            if (args.Length >= 4 && args[0] == "--ort")
                return Ort.RunJob(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "depth"), args[1], args[2], args[3]);
            if (args.Length >= 1 && args[0] == "--ort-check") { Console.WriteLine(Ort.Version(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "depth"))); return 0; }
            if (args.Length >= 3 && args[0] == "--depth")
            {
                using (var d = Depth.Estimate(args[1], Path.GetTempPath())) d.Save(args[2], System.Drawing.Imaging.ImageFormat.Png);
                return 0;
            }
            // --layers <foto> <derinlik.png> <katman.png> <arkaderinlik.png>
            if (args.Length >= 5 && args[0] == "--layers")
            {
                bool ok = Depth.BuildLayers(args[1], args[2], args[3], args[4], Path.GetTempPath());
                File.WriteAllText(args[3] + ".txt", ok ? "layered" : "single");
                return 0;
            }
            // --update-test <çıktı.txt> <kullanılan sürüm> [version.json paket.zip]
            // Güncellemeyi bu exe'nin kendi klasöründe sınar. Dosyalar verilirse ağ kullanılmaz (yerel version.json + paket),
            // verilmezse gerçek version.json okunur ve paket GitHub'dan indirilir.
            if (args.Length >= 3 && args[0] == "--update-test")
            {
                var sb = new System.Text.StringBuilder();
                try
                {
                    var js = new System.Web.Script.Serialization.JavaScriptSerializer();
                    var net = new Net();
                    object j = args.Length >= 5 ? js.DeserializeObject(File.ReadAllText(args[3])) : net.Json(AtmosApp.VersionUrl);
                    var info = Updater.Parse(j, args[2]);
                    sb.AppendLine("version=" + info.Version + " newer=" + info.Newer + " package=" + info.HasPackage + " page=" + info.PageUrl);
                    sb.AppendLine("canInstall=" + Updater.CanInstall(Updater.AppDir));
                    if (info.Newer && info.HasPackage)
                    {
                        if (args.Length >= 5) Updater.Apply(File.ReadAllBytes(args[4]), info.PkgSha, info.Version, Updater.AppDir);
                        else Updater.Install(net, info, Updater.AppDir);
                        sb.AppendLine("installed");
                    }
                }
                catch (Exception ex) { sb.AppendLine("error: " + ex.Message); }
                File.WriteAllText(args[1], sb.ToString());
                return 0;
            }
            // --fragments <çıktı.txt> <katman.png>...   her katman için: maskede kopuk parça var mı
            if (args.Length >= 3 && args[0] == "--fragments")
            {
                var sb = new System.Text.StringBuilder();
                for (int i = 2; i < args.Length; i++)
                {
                    string r; try { r = (Depth.FragmentShare(args[i]) * 100).ToString("0.000", CultureInfo.InvariantCulture) + (Depth.HasFragments(args[i]) ? " fragments" : " clean"); } catch (Exception ex) { r = "error " + ex.Message; }
                    sb.AppendLine(Path.GetFileName(args[i]) + " " + r);
                }
                File.WriteAllText(args[1], sb.ToString());
                return 0;
            }
            if (args.Length >= 3 && args[0] == "--upscale")
            {
                Depth.Upscale(args[1], args[2], Path.GetTempPath(), 2560, null);
                return 0;
            }
            // --fetch <kaynak|all> <klasör> <adet>
            if (args.Length >= 4 && args[0] == "--fetch")
            {
                Loc.Load();
                var net = new Net();
                var log = new List<string>();
                foreach (var src in Source.All)
                {
                    if (args[1] != "all" && args[1] != src.Key) continue;
                    try
                    {
                        var files = Fetcher.Fetch(src, net, int.Parse(args[3]), Path.Combine(args[2], src.Key), new Size(2208, 1380), m => log.Add("  " + m));
                        foreach (var f in files) { var sz = Images.GetSize(f); log.Add(string.Format("OK {0}: {1} {2}x{3}", src.Key, Path.GetFileName(f), sz.Width, sz.Height)); }
                        if (files.Count == 0) log.Add("EMPTY " + src.Key);
                    }
                    catch (Exception ex) { log.Add("ERROR " + src.Key + ": " + ex.Message); }
                }
                File.WriteAllLines(Path.Combine(args[2], "fetch.log"), log, Encoding.UTF8);
                return 0;
            }
            // --migrate-test <girdi.json> <çıktı.json>: ayar geçişini asıl ayarlara dokunmadan dener
            if (args.Length >= 3 && args[0] == "--migrate-test")
            {
                File.WriteAllText(args[2], Store.MigrateText(File.ReadAllText(args[1], Encoding.UTF8)), Encoding.UTF8);
                return 0;
            }
            // --net-test <çıktı>: güvenlik kurallarını dener (http, güvenilmeyen sunucu)
            if (args.Length >= 2 && args[0] == "--net-test")
            {
                var lines = new List<string>();
                var net = new Net();
                foreach (var u in new[] { "https://esahubble.org/images/potw/feed/", "http://esahubble.org/images/potw/feed/", "https://example.com/", "file:///C:/Windows/win.ini",
                                          "https://evil.esahubble.org.attacker.net/x", "https://www.bing.com/HPImageArchive.aspx?format=js&idx=0&n=1", "https://wallhaven.cc/api/v1/search", "https://picsum.photos/v2/list" })
                {
                    try { var s = net.Get(u); lines.Add("ALLOWED " + u + " (" + s.Length + " chars)"); }
                    catch (Exception ex) { lines.Add("BLOCKED " + u + " : " + ex.Message); }
                }
                File.WriteAllLines(args[1], lines, Encoding.UTF8);
                return 0;
            }
            // --i18n-check <çıktı>: dillerdeki eksik metinleri listeler
            // --logic-test <çıktı>   saf karar işlevlerinin sınaması; bir beklenti tutmazsa çıkış kodu 1
            if (args.Length >= 2 && args[0] == "--logic-test")
            {
                var res = new List<string>(); int bad = 0;
                Action<string, bool> ok = (name, cond) => { if (!cond) bad++; res.Add((cond ? "ok   " : "FAIL ") + name); };
                var t0 = new DateTime(2026, 12, 17, 9, 0, 0);
                bool moved;
                DateTime due = AtmosApp.RotationDue(0, false, t0, 180, out moved);
                ok("rotation: no stored time -> one interval from now", moved && due == t0.AddMinutes(180));
                long stored = due.Ticks;
                due = AtmosApp.RotationDue(stored, false, t0.AddMinutes(60), 180, out moved);
                ok("rotation: unlock after 1 h keeps the deadline", !moved && due == t0.AddMinutes(180));
                due = AtmosApp.RotationDue(stored, false, t0.AddHours(20), 180, out moved);
                ok("rotation: overdue after a night off stays due", !moved && due < t0.AddHours(20));
                ok("rotation: overdue change waits 20 s", AtmosApp.RotationWait(due, t0.AddHours(20)) == TimeSpan.FromSeconds(20));
                ok("rotation: pending change waits the remainder", AtmosApp.RotationWait(t0.AddMinutes(180), t0.AddMinutes(60)) == TimeSpan.FromMinutes(120));
                due = AtmosApp.RotationDue(stored, true, t0.AddMinutes(60), 180, out moved);
                ok("rotation: a real change restarts the interval", moved && due == t0.AddMinutes(240));
                due = AtmosApp.RotationDue(stored, false, t0.AddMinutes(10), 30, out moved);
                ok("rotation: shorter interval pulls the deadline in", moved && due == t0.AddMinutes(40));
                due = AtmosApp.RotationDue(stored, false, t0.AddDays(-2), 180, out moved);
                ok("rotation: clock set back re-arms", moved && due == t0.AddDays(-2).AddMinutes(180));
                due = AtmosApp.RotationDue(long.MaxValue, false, t0, 0, out moved);
                ok("rotation: corrupt stored value and zero interval", moved && due == t0.AddMinutes(1));
                ok("pending: user request replaces automatic one", AtmosApp.Supersedes(-1, true, -1, false));
                ok("pending: automatic never replaces user request", !AtmosApp.Supersedes(-1, false, 0, true));
                ok("pending: other monitor is left alone", !AtmosApp.Supersedes(1, true, 0, true));
                ok("pending: same monitor is replaced", AtmosApp.Supersedes(0, false, 0, false));
                ok("pending: all-monitors request replaces one monitor", AtmosApp.Supersedes(-1, true, 1, true));
                var also = AtmosApp.AlsoMonitors(1, 0, null);
                ok("pending: same image queued for a second monitor keeps the first", also != null && also.Count == 1 && also[0] == 0);
                ok("pending: all-monitors request needs no extra monitors", AtmosApp.AlsoMonitors(-1, 0, null) == null && AtmosApp.AlsoMonitors(1, -1, null) == null);
                also = AtmosApp.AlsoMonitors(0, 2, new List<int> { 0, 1 });
                ok("pending: third monitor request keeps the other two once", also != null && also.Count == 2 && also.Contains(1) && also.Contains(2));
                ok("pending: same monitor again adds nothing", AtmosApp.AlsoMonitors(0, 0, null) == null);
                // katmanlı paralaks kapalıyken model dosyası yerinde dursa bile iş açılmaz, katman önbelleği de korunmaz
                ok("layers on by default", new AppSettings().LayerMode);
                var testImg = new GLImage {Width=1920,Height=1080,Focus=.5f};
                var testFrame = new RenderFrame { Fx = new FxSettings { Camera=3 } };
                float sx,sy,cx,cy,k;
                GLView.Layout(testImg,1920,1080,testFrame,out sx,out sy,out cx,out cy,out k);
                ok("zero strength", k==0 && sx==1 && sy==1);
                bool safe = true;
                testImg.Strength = 1;
                foreach (int w in new [] {720,1920,3440,5120})
                    foreach (float focus in new[]{0f,.5f,1f}) {
                        testImg.Focus=focus;
                        GLView.Layout(testImg,w,1080,testFrame,out sx,out sy,out cx,out cy,out k);
                        float extent = k*Math.Max(focus,1-focus);
                        safe &= sx*(.5f+1.116f*extent)<=.5f && sy*(.5f+w/1080f*extent)<=.5f;
                    }
                ok("portrait and ultrawide coverage",safe);
                var flat = new SceneProfile(new[]{0x808080},1,1);
                ok("flat scene", flat.Strength==0 && flat.Focus==50 && flat.Sample(1,-1)>.49f);
                string self = System.Reflection.Assembly.GetExecutingAssembly().Location;
                ok("preserve optional layer cache", Array.IndexOf(Store.CacheFiles(self), Store.LayerFile(self)) >= 0);
                ok("layers: depth cache is still kept", Array.IndexOf(Store.CacheFiles(self), Store.DepthFile(self)) >= 0);
                res.Insert(0, "tests=" + res.Count + " failed=" + bad);
                File.WriteAllLines(args[1], res, Encoding.UTF8);
                return bad == 0 ? 0 : 1;
            }
            if (args.Length >= 2 && args[0] == "--i18n-check")
            {
                Loc.Load();
                var miss = Loc.Missing();
                miss.Insert(0, "keys=" + Loc.Count + " missing=" + miss.Count);
                File.WriteAllLines(args[1], miss, Encoding.UTF8);
                return miss.Count > 1 ? 1 : 0;
            }
            // --frame <foto> <derinlik> <çıktı> <efektler> [zaman] [katman arkaDerinlik]   efektler: kb=,dof=,cam=,mx=,my= (fare konumu -1..1),s= (derinlik gücü 0..1),dil=,ramp= (GLView.DepthDilate/DepthRamp),depth=1 (derinliği göster)
            if (args.Length >= 5 && args[0] == "--frame")
            {
                var f = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, Size = new Size(16, 16) };
                var h = f.Handle;
                var view = new GLView(h);
                var fx = new FxSettings { Camera = 0 };
                float fmx = 0, fmy = 0, strength = 0.5f; bool showDepth = false, rawDepth = false; int seq = 0;
                foreach (var part in args[4].Split(','))
                {
                    var kv = part.Split('=');
                    float v = kv.Length > 1 ? float.Parse(kv[1], CultureInfo.InvariantCulture) : 1f;
                    switch (kv[0])
                    {
                        case "kb": fx.KenBurns = (int)v; break;
                        case "dof": fx.Dof = (int)v; break;
                        case "perspective": fx.Perspective = v>0; break;
                        case "weather": fx.Atmosphere = (int)v; break;
                        case "cam": fx.Camera = (int)v; break;
                        case "mx": fmx = v; break;
                        case "my": fmy = v; break;
                        case "s": strength = v; break;
                        case "dil": GLView.DepthDilate = v; break;
                        case "ramp": GLView.DepthRamp = v; break;
                        case "depth": showDepth = v > 0; break;
                        case "raw": rawDepth = v > 0; break;   // ham derinlik (hareket haritası olmadan; karşılaştırma için)
                        case "seq": seq = (int)v; break;   // seq=N: fare bir elips çizerken N kare (çıktı adına _000… eklenir); mx/my elipsin yarıçapıdır
                    }
                }
                Bitmap frameDepth; using (var rd = new Bitmap(args[2])) frameDepth = rawDepth ? new Bitmap(rd) : Depth.MotionBitmap(rd);
                var img = view.CreateImage(Images.LoadCover(args[1], 2208, 1380), frameDepth, true, args.Length >= 8 ? new Bitmap(args[6]) : null, args.Length >= 8 ? new Bitmap(args[7]) : null);
                img.Strength = strength; img.Focus = 0.5f;
                var fr = new RenderFrame { Fx = fx, MX = fmx, MY = fmy, Quality = 1, ShowDepth = showDepth, Time = args.Length >= 6 ? double.Parse(args[5], CultureInfo.InvariantCulture) : 10 };
                for (int n = 0; n < Math.Max(1, seq); n++)
                {
                    if (seq > 0)
                    {
                        double ang = 2 * Math.PI * n / seq;
                        fr.MX = fmx * (float)Math.Sin(ang); fr.MY = fmy * (float)Math.Sin(2 * ang) * 0.5f + fmy * 0.25f * (float)Math.Cos(ang);
                        fr.Time = 10 + n / 30.0;
                    }
                    view.BeginOffscreen(1920, 1080);
                    view.Draw(img, 0, 0, 1920, 1080, fr);
                    using (var bmp = new Bitmap(1920, 1080, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                    {
                        var d = bmp.LockBits(new Rectangle(0, 0, 1920, 1080), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        view.EndOffscreen(d.Scan0, d.Stride);
                        bmp.UnlockBits(d);
                        string outp = seq > 0 ? System.IO.Path.Combine(System.IO.Path.GetDirectoryName(args[3]), System.IO.Path.GetFileNameWithoutExtension(args[3]) + "_" + n.ToString("000") + ".png") : args[3];
                        bmp.Save(outp, System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
                return 0;
            }
            // --live-test <foto> <derinlik> <çıktı.png> <seçenekler>: canlı duvar kağıdı çizimini masaüstü yerine kenarlıksız bir
            // pencerede, sahte monitörlerle sınar (tek ekranda çok monitör). Seçenekler: screens=x:y:w:h;x:y:w:h  sec=  kb=  cam=
            // cover= (örtülü monitör biti)  q= (auto, high, balanced, low)  level= (otomatik düzeyin başlangıcı)  mon= (görsel yalnızca bu monitöre)
            if (args.Length >= 5 && args[0] == "--live-test")
            {
                var rects = new List<Rectangle> { new Rectangle(100, 100, 960, 540) };
                var fx = new FxSettings { Camera = 2 };
                double sec = 3, change = -1, every = 0; int cover = 0, mon = -1, fpsCap = 0; string q = "auto"; bool desktop = false;
                foreach (var part in args[4].Split(','))
                {
                    var kv = part.Split('=');
                    string v = kv.Length > 1 ? kv[1] : "";
                    switch (kv[0])
                    {
                        case "screens":
                            rects.Clear();
                            foreach (var r in v.Split(';')) { var n = Array.ConvertAll(r.Split(':'), int.Parse); rects.Add(new Rectangle(n[0], n[1], n[2], n[3])); }
                            break;
                        case "sec": sec = double.Parse(v, CultureInfo.InvariantCulture); break;
                        case "kb": fx.KenBurns = int.Parse(v); break;
                        case "weather": fx.Atmosphere = int.Parse(v); break;
                        case "cam": fx.Camera = int.Parse(v); break;
                        case "cover": cover = int.Parse(v); break;
                        case "mon": mon = int.Parse(v); break;
                        case "q": q = v; break;
                        case "level": LiveWallpaper.AutoLevel = int.Parse(v); break;
                        case "desktop": desktop = v != "0"; break;   // gerçek masaüstüne, gerçek monitörlerle bağlan (birkaç saniyeliğine)
                        case "fake": LiveWallpaper.TestFakeCursor = v != "0"; break;   // fareyi oynatmadan fare hareketi (kare zamanlaması ölçümü)
                        case "hz": LiveWallpaper.TestHz = double.Parse(v, CultureInfo.InvariantCulture); break;   // ekran yenileme hızı varsayımı
                        case "chunk": LiveWallpaper.UploadChunk = int.Parse(v); break;   // yükleme dilimi (piksel)
                        case "fps": fpsCap = int.Parse(v); break;
                        case "every": every = double.Parse(v, CultureInfo.InvariantCulture); break;     // bu aralıkla sürekli yeniden uygula (bellek sızıntısı sınaması)
                        case "change": change = double.Parse(v, CultureInfo.InvariantCulture); break;   // bu saniyede görseli yeniden uygula (değişim sırasındaki takılma)
                    }
                }
                if (desktop)
                {
                    var dl = new LiveWallpaper { PauseOnBattery = false, PauseOnFullscreen = false, Fx = fx, QualityMode = q };
                    dl.Start();
                    var vs = SystemInformation.VirtualScreen;
                    dl.SetImage(mon, Images.LoadCover(args[1], vs.Width, vs.Height), new Bitmap(args[2]), 0.6f, 0.5f);
                    var dsw = System.Diagnostics.Stopwatch.StartNew();
                    while (dsw.Elapsed.TotalSeconds < sec && dl.IsRunning) System.Threading.Thread.Sleep(15);
                    using (var bmp = new Bitmap(vs.Width, vs.Height))
                    {
                        using (var g = Graphics.FromImage(bmp)) { var hdc = g.GetHdc(); PrintWindow(dl.HostHandle, hdc, 2); g.ReleaseHdc(hdc); }
                        bmp.Save(args[3], System.Drawing.Imaging.ImageFormat.Png);
                    }
                    File.WriteAllText(args[3] + ".txt", dl.Stats + " mode=" + dl.AttachMode + " quality=" + dl.Quality + " error=" + (dl.LastError ?? "-") + " placement=" + (dl.CheckPlacement() ?? "ok"));
                    dl.Stop();
                    return 0;
                }
                LiveWallpaper.TestScreens = rects.ToArray();
                var union = rects[0];
                foreach (var r in rects) union = Rectangle.Union(union, r);
                var f = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Bounds = union, TopMost = true, BackColor = Color.Magenta };
                f.Show();
                Application.DoEvents();
                var lw = new LiveWallpaper { TestParent = f.Handle, PauseOnBattery = false, PauseOnFullscreen = false, Fx = fx, QualityMode = q, TestCoverMask = cover, CaptionPos = 0, FpsCap = fpsCap };
                lw.Start();
                int applied = 0;
                Action apply = () =>
                {
                    // sürekli yeniden uygulamada boyut ve katman değişir (her yükleme aynı dokuları yeniden kullanmasın)
                    int n = applied++; bool small = every > 0 && n % 3 == 1, layered = args.Length >= 7 && (every <= 0 || n % 2 == 0);
                    lw.SetImage(mon, Images.LoadCover(args[1], small ? union.Width / 2 : union.Width, small ? union.Height / 2 : union.Height), new Bitmap(args[2]), 0.6f, 0.5f,
                        layered ? new Bitmap(args[5]) : null, layered ? new Bitmap(args[6]) : null);
                };
                apply();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                // uygulamadaki gibi: çözme ve hazırlık önceden açılmış ayrı bir iş parçacığında (ekran kartı sürücüsü, bağlam
                // kurulduktan sonra açılan ilk iş parçacığında bir kereliğine ~70 ms takılıyor; ölçümü bozmasın)
                var go = new System.Threading.AutoResetEvent(false);
                string applyError = null;
                new System.Threading.Thread(() => { while (true) { go.WaitOne(); try { LiveWallpaper.TestMark("load begin"); apply(); } catch (Exception ex) { applyError = ex.Message; } } }) { IsBackground = true }.Start();
                var mem = new List<string>();
                double nextApply = every, nextMem = 0;
                while (sw.Elapsed.TotalSeconds < sec && lw.IsRunning)
                {
                    Application.DoEvents(); System.Threading.Thread.Sleep(15);
                    double el = sw.Elapsed.TotalSeconds;
                    if (change > 0 && el >= change) { change = -1; go.Set(); }
                    if (every > 0 && el >= nextApply) { nextApply += every; go.Set(); }
                    if (every > 0 && el >= nextMem)
                    {
                        nextMem += sec / 8;
                        using (var pr = System.Diagnostics.Process.GetCurrentProcess()) mem.Add((pr.PrivateMemorySize64 / 1048576) + "/" + pr.HandleCount + "/" + pr.Threads.Count);
                    }
                }
                using (var bmp = new Bitmap(union.Width, union.Height))
                {
                    using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(union.Location, Point.Empty, union.Size);
                    bmp.Save(args[3], System.Drawing.Imaging.ImageFormat.Png);
                }
                File.WriteAllText(args[3] + ".txt", lw.Stats + " quality=" + lw.Quality + " error=" + (lw.LastError ?? "-") + " placement=" + (lw.CheckPlacement() ?? "ok")
                    + "\r\n" + LiveWallpaper.TestReport()
                    + (every > 0 ? "\r\napplied=" + applied + " error=" + (applyError ?? "-") + " private MB/handles/threads: " + string.Join(" ", mem) : ""));
                lw.Stop();
                f.Close();
                return 0;
            }
            // --bench <foto> <derinlik> <çıktı>: 1920x1080 ekran dışı çizimde mod başına ortalama kare süresi (glFinish ile)
            if (args.Length >= 4 && args[0] == "--bench")
            {
                var f = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, Size = new Size(16, 16) };
                var view = new GLView(f.Handle);
                var img = view.CreateImage(Images.LoadCover(args[1], 2208, 1380), new Bitmap(args[2]), true);
                img.Strength = 0.5f; img.Focus = 0.5f;
                var outp = new List<string>();
                var modes = new[] { 0, 1, 2, 3 };   // alan derinliği türü
                var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(1920 * 1080 * 4);
                foreach (var q in new[] { 1, 0 })
                    foreach (var md in modes)
                    {
                        var fx = new FxSettings { Camera = 1, Dof = md, KenBurns = 2 };
                        view.BeginOffscreen(1920, 1080);
                        var sw = Stopwatch.StartNew();
                        for (int i = 0; i < 60; i++)
                        {
                            view.Draw(img, 0, 0, 1920, 1080, new RenderFrame { Fx = fx, Time = i / 60.0, MX = 0.4f, MY = -0.2f, Quality = q });
                            GL.glFinish();
                        }
                        outp.Add(string.Format("q{0} dof {1}: {2:0.0} ms/frame", q, md, sw.Elapsed.TotalMilliseconds / 60));
                        view.EndOffscreen(buf, 1920 * 4);
                    }
                File.WriteAllLines(args[3], outp);
                return 0;
            }
            // --ui-test <sayfa> <saniye> [dil=xx] [tema=light|dark] [fx=...] [fetch:kaynak] [watch:klasör] [onboarding] [toast]
            // Ayar yazmaz, canlı duvar kağıdına dokunmaz (ATMOS_DATA ile ayrı veri klasörü kullanılabilir).
            if (args.Length >= 3 && args[0] == "--ui-test")
            {
                var tapp = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose };
                AtmosApp.TestOffscreen = Array.IndexOf(args, "offscreen") >= 0;
                AtmosApp.TestAsyncPreview = Array.IndexOf(args, "asyncpv") >= 0;
                if (Array.IndexOf(args, "swrender") >= 0) System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;   // deney: WPF yazılımla çizsin
                var t = new AtmosApp(tapp, false, true);
                t.ShowPage(args[1]);
                for (int i = 3; i < args.Length; i++)
                {
                    var a = args[i];
                    if (a.StartsWith("lang=")) t.TestLanguage(a.Substring(5));
                    else if (a.StartsWith("theme=")) t.TestTheme(a.Substring(6));
                    else if (a.StartsWith("fx=")) t.TestFx(a.Substring(3));
                    else if (a.StartsWith("fetch:")) t.TestFetch(a.Substring(6));
                    else if (a.StartsWith("watch:")) t.TestWatch(a.Substring(6));
                    else if (a == "onboarding") t.TestOnboarding();
                    else if (a == "fit") t.TestFit();
                    else if (a.StartsWith("select:")) t.TestSelect(a.Substring(7));
                    else if (a.StartsWith("mouse=")) { var p = a.Substring(6).Split(','); t.TestMouse(float.Parse(p[0], CultureInfo.InvariantCulture), float.Parse(p[1], CultureInfo.InvariantCulture)); }
                    else if (a.StartsWith("caption=")) t.TestCaption(int.Parse(a.Substring(8)));
                    else if (a.StartsWith("size=")) { var p = a.Substring(5).Split('x'); t.TestSize(int.Parse(p[0]), int.Parse(p[1])); }
                    else if (a.StartsWith("topic:")) t.TestTopic(a.Substring(6));
                    else if (a.StartsWith("obstart:")) t.TestObStart(a.Substring(8));
                    else if (a.StartsWith("tsearch:")) t.TestSearchTopics(a.Substring(8));
                    else if (a == "prefetch" && Environment.GetEnvironmentVariable("ATMOS_DATA") != null) t.TestPrefetch();
                    else if (a == "persist" && Environment.GetEnvironmentVariable("ATMOS_DATA") != null) t.testPersist = true;   // yalnızca ayrı test klasörüne yazar
                    else if (a.StartsWith("group=")) t.TestGroup(a.Substring(6));
                    else if (a.StartsWith("scrollend:")) { var sv = t.Window.FindName(a.Substring(10)) as System.Windows.Controls.ScrollViewer; if (sv != null) { int sn = 0; var st = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; st.Tick += (s2, e2) => { sv.UpdateLayout(); sv.ScrollToEnd(); if (++sn >= 4) st.Stop(); }; st.Start(); } }
                    else if (a.StartsWith("autopick:")) t.TestAutoPick(a.Substring(9));
                    else if (a.StartsWith("pfetch:")) t.TestPreviewFetch(a.Substring(7));
                    else if (a.StartsWith("papply:")) { var pp = a.Substring(7).Split('@'); int n = int.Parse(pp[0]); var pt = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(int.Parse(pp[1])) }; pt.Tick += (s, e) => { pt.Stop(); t.TestApplyPick(n); }; pt.Start(); }
                    else if (a.StartsWith("pick:")) { var pp = a.Substring(5).Split('@'); int n = int.Parse(pp[0]); var pt = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(pp.Length > 1 ? int.Parse(pp[1]) : 2) }; pt.Tick += (s, e) => { pt.Stop(); t.TestPick(n); }; pt.Start(); }
                    else if (a == "toast") t.TestToast("Toast test");
                    else if (a == "asyncpv") { }   // kurulmadan önce okunur (aşağıda)
                    else if (a == "studiotest") t.StudioTest();
                    else if (a == "synctest") t.testSync = true;
                    else if (a.StartsWith("search:")) t.TestSearch(a.Substring(7));
                    else if (a.StartsWith("hide@")) t.TestHideShow(int.Parse(a.Substring(5)));   // n. saniyede pencereyi gizle, 3 sn sonra yeniden göster
                }
                string shot = null;
                foreach (var a in args) if (a.StartsWith("shot=")) shot = a.Substring(5);
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(int.Parse(args[2])) };
                timer.Tick += (s, e) =>
                {
                    if (shot != null)
                    {
                        // pencereyi ekrandan değil, içeriden görüntüle (başka pencereler karışmaz)
                        var root = (System.Windows.FrameworkElement)t.Window.Content;
                        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                        // zemin + pencere içeriği birebir (VisualBrush taşan öğeleri sığdırmak için ölçeklerdi)
                        var dv = new System.Windows.Media.DrawingVisual();
                        using (var dc = dv.RenderOpen())
                            dc.DrawRectangle(t.Window.Background, null, new System.Windows.Rect(0, 0, root.ActualWidth, root.ActualHeight));
                        bmp.Render(dv);
                        bmp.Render(root);
                        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                        using (var fs = File.Create(shot)) enc.Save(fs);
                        var w = t.Window;
                        File.WriteAllText(shot + ".txt", string.Format("studio={0} discover={1} settings={2} navDiscover={3}",
                            ((System.Windows.UIElement)w.FindName("PageStudio")).Visibility, ((System.Windows.UIElement)w.FindName("PageDiscover")).Visibility,
                            ((System.Windows.UIElement)w.FindName("PageSettings")).Visibility, ((System.Windows.Controls.RadioButton)w.FindName("NavDiscover")).IsChecked) + t.TestState());
                    }
                    tapp.Shutdown();
                };
                timer.Start();
                tapp.Run(t.Window);
                return 0;
            }

            // zip'in içinden çift tıklanınca Windows exe'yi geçici klasörde tek başına açar: yapay zekâ klasörü yanında olmaz,
            // otomatik başlatma da sonradan silinecek bir yolu gösterirdi. Önce klasörün çıkarılmasını iste.
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                bool inTemp = baseDir.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase)
                           || baseDir.IndexOf(@"\AppData\Local\Temp\", StringComparison.OrdinalIgnoreCase) >= 0;
                if (inTemp || !Directory.Exists(Path.Combine(baseDir, "depth")))
                {
                    Store.Log("start refused: " + (inTemp ? "running from a temporary folder" : "depth folder missing") + " (" + baseDir + ")");
                    Loc.Load();   // metinler yüklenmeden ileti kutusunda anahtarın kendisi ("err.extract") görünüyordu
                    Loc.Set(null);
                    System.Windows.Forms.MessageBox.Show(Loc.T("err.extract"), "Atmos", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Information);
                    return 1;
                }
            }

            // yeniden başlatma (güncelleme): önceki süreç kapanana kadar bekle, yoksa "zaten açık" sayılıp çıkılırdı
            int wi = Array.IndexOf(args, "--wait");
            if (wi >= 0 && wi + 1 < args.Length)
            {
                int pid;
                if (int.TryParse(args[wi + 1], out pid)) try { Process.GetProcessById(pid).WaitForExit(20000); } catch { }
            }
            AtmosApp.JustUpdated = Array.IndexOf(args, "--updated") >= 0;
            bool created;
            using (var m = new Mutex(true, "Atmos_SingleInstance", out created))
            {
                bool tray = Array.IndexOf(args, "--tray") >= 0;
                if (!created)
                {
                    // zaten açık: çalışan örneğe pencereyi öne getirmesini söyle (otomatik başlatma ise sessizce çık)
                    if (!tray) try { EventWaitHandle.OpenExisting("Atmos_ShowWindow").Set(); } catch { }
                    return 0;
                }
                Store.Log(string.Format("start{0} (uptime {1:0} min, v{2})", tray ? " --tray" : "", (Environment.TickCount & int.MaxValue) / 60000.0,
                    System.Reflection.Assembly.GetExecutingAssembly().GetName().Version));
                var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
                app.DispatcherUnhandledException += (s, e) =>
                {
                    Store.Log("unhandled: " + e.Exception);
                    e.Handled = true;
                };
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Store.Log("fatal: " + e.ExceptionObject);
                // tepsi simgesi ve kısayol penceresi Windows Forms'tur: oradaki hata "Devam / Çık" kutusu açmasın, günlüğe yazılsın
                System.Windows.Forms.Application.ThreadException += (s, e) => Store.Log("unhandled (forms): " + e.Exception);
                new AtmosApp(app, tray, false);
                app.Run();
            }
            return 0;
        }
    }
}
