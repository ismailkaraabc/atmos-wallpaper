using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using WF = System.Windows.Forms;
using SD = System.Drawing;

namespace Wallpaper3D
{
    // Genel kısayollar ve Explorer yeniden başlama bildirimi için gizli pencere
    class HotkeyWindow : WF.NativeWindow
    {
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
        public Action<int> OnHotkey;
        public Action OnTaskbarCreated;
        readonly uint taskbarMsg = W32.RegisterWindowMessage("TaskbarCreated");
        readonly List<int> ids = new List<int>();

        public HotkeyWindow() { CreateHandle(new WF.CreateParams { Caption = "Atmos hotkeys" }); }

        public bool Register(int id, uint vk)
        {
            const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_NOREPEAT = 0x4000;
            bool ok = RegisterHotKey(Handle, id, MOD_CONTROL | MOD_ALT | MOD_SHIFT | MOD_NOREPEAT, vk);
            if (ok) ids.Add(id);
            return ok;
        }

        public void Release() { foreach (var id in ids) UnregisterHotKey(Handle, id); ids.Clear(); DestroyHandle(); }

        protected override void WndProc(ref WF.Message m)
        {
            if (m.Msg == 0x0312 && OnHotkey != null) OnHotkey(m.WParam.ToInt32());
            else if (taskbarMsg != 0 && m.Msg == (int)taskbarMsg && OnTaskbarCreated != null) OnTaskbarCreated();
            base.WndProc(ref m);
        }
    }

    class Job
    {
        public bool Upscale, User, Layers;
        public Item Item;
    }

    // Öncelikli iş kuyruğu: kullanıcının istediği işler öne alınır
    class JobQueue
    {
        readonly LinkedList<Job> list = new LinkedList<Job>();
        readonly SemaphoreSlim sem = new SemaphoreSlim(0);
        volatile bool done;
        public void Add(Job j) { lock (list) { if (j.User) list.AddFirst(j); else list.AddLast(j); } sem.Release(); }
        public Job Take(Func<Job, bool> canRunNow)
        {
            while (!done)
            {
                sem.Wait(2000);
                lock (list)
                {
                    for (var n = list.First; n != null; n = n.Next)
                        if (canRunNow(n.Value)) { list.Remove(n); return n.Value; }
                }
            }
            return null;
        }
        public void Complete() { done = true; sem.Release(); }
        public int Count { get { lock (list) return list.Count; } }
        // bekleyen bir işi kullanıcı işi yapıp sıranın başına al
        public void Promote(Func<Job, bool> match)
        {
            lock (list)
                for (var n = list.First; n != null; n = n.Next)
                    if (match(n.Value)) { list.Remove(n); n.Value.User = true; list.AddFirst(n); return; }
        }
    }

    partial class AtmosApp
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static readonly string[] ImageExt = { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff" };
        public static readonly string Version = "1.1.1";
        public const string RepoUrl = "https://github.com/ismailkaraabc/atmos-wallpaper";
        // sürüm denetimi: depodaki version.json (yalnızca sürüm numarası okunur)
        public const string VersionUrl = "https://raw.githubusercontent.com/ismailkaraabc/atmos-wallpaper/main/version.json";
        public const string XUrl = "https://x.com/yavruetre_tr";

        readonly Application app;
        readonly Window win;
        readonly bool demo;
        readonly AppSettings cfg;
        readonly List<Item> items;
        readonly ObservableCollection<Item> view = new ObservableCollection<Item>();
        readonly ObservableCollection<string> folders = new ObservableCollection<string>();
        readonly JobQueue jobs = new JobQueue();
        readonly System.Collections.Concurrent.BlockingCollection<Item> thumbJobs = new System.Collections.Concurrent.BlockingCollection<Item>();
        readonly HashSet<string> depthBusy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Item> pendingApply = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, SD.Size> sizes = new Dictionary<string, SD.Size>(StringComparer.OrdinalIgnoreCase);
        readonly List<FileSystemWatcher> watchers = new List<FileSystemWatcher>();
        readonly Net net = new Net();
        readonly Random rnd = new Random();

        LiveWallpaper live;
        WF.NotifyIcon tray;
        HotkeyWindow hotkeys;
        DispatcherTimer rotateTimer, minuteTimer, statusTimer, saveTimer, displayTimer, applyFlash, toastTimer;
        DateTime nextRotate, lastSave = DateTime.Now;
        bool exiting, loading, compare, showDepth;
        string filter = "mine";
        int historyPos = -1;
        bool panelOpen;                 // dar pencerede Stüdyo denetim paneli açık mı

        // ekran dışı önizleme (OpenGL bağlamı yalnızca pencere açıkken ve Stüdyo'da gerekince kurulur)
        WF.Form glHost;
        GLView pv;
        GLImage pvImg;
        string pvPath;
        bool pvFailed, pvDirtyFlag = true, pvRendering;
        EventHandler pvRender;
        // önizleme yeniden çizilmeli: kare döngüsünü (CompositionTarget.Rendering) gerekirse yeniden bağlar
        bool pvDirty { get { return pvDirtyFlag; } set { pvDirtyFlag = value; if (value) ArmPreview(); } }
        WriteableBitmap wb;
        float pvX, pvY;
        readonly Stopwatch clock = Stopwatch.StartNew();
        double pvLast, pvLastFrame;

        T F<T>(string name) where T : class { return win.FindName(name) as T; }

        public AtmosApp(Application app, bool startHidden, bool demo)
        {
            this.app = app;
            this.demo = demo;
            Loc.Load();
            cfg = Store.Load();
            LiveWallpaper.AutoLevel = cfg.AutoLevel;
            Loc.Set(cfg.Language);
            items = cfg.Items;
            foreach (var it in items) if (it.AddedTicks == 0) it.AddedTicks = DateTime.Now.Ticks;

            using (var s = typeof(AtmosApp).Assembly.GetManifestResourceStream("Atmos.Ui.xaml"))
                win = (Window)XamlReader.Load(s);
            Theme.Apply(win.Resources, cfg.Theme);
            Loc.Apply(win.Resources);
            var logo = LoadIcon(64);
            win.Icon = logo;
            F<Image>("LogoImage").Source = logo;
            F<Image>("OnboardLogo").Source = logo;

            WireUi();
            BuildDynamic();
            SetupPreview();
            SetupTray();

            // masaüstündekiler önce: eski katman önbelleğinin bir kerelik yeniden değerlendirmesi onlardan başlar
            var layerCheck = items.OrderBy(i => cfg.Current.Contains(i.Path, StringComparer.OrdinalIgnoreCase) ? 0 : 1).ToList();
            new Thread(() => { RecheckLayerCache(layerCheck); DropFragmentedLayers(layerCheck); JobWorker(); }) { IsBackground = true, Name = "Atmos AI" }.Start();
            new Thread(ThumbWorker) { IsBackground = true, Name = "Atmos thumbs" }.Start();

            // önce masaüstündekiler (derinlik + katman), sonra kütüphanenin geri kalanı
            var onDesk = items.Where(i => cfg.Current.Contains(i.Path, StringComparer.OrdinalIgnoreCase)).ToList();
            foreach (var it in onDesk) { EnsureDepth(it, true); EnsureLayers(it, true); }
            // arka planda yalnızca gerçekten gösterilecekler hazırlanır: kendi fotoğrafların, favoriler ve döngü havuzu.
            // Diğerleri (ör. Keşfet önizlemeleri) seçilince ya da uygulanınca hazırlanır.
            var ready = new HashSet<Item>(PoolOf(items.Where(i => File.Exists(i.Path)).ToList(), false));
            foreach (var it in items)
                if (it.Source == null || it.Favorite || ready.Contains(it)) { EnsureDepth(it, false); EnsureLayers(it, false); }
            RefreshCurrentFlags();
            SetFilter(cfg.LibFilter);
            var list = F<ListBox>("LibList");
            var cur = CurrentItem(0);
            if (view.Count == 0 && cur != null) SetFilter("all");
            if (view.Count > 0) list.SelectedItem = (cur != null && view.Contains(cur)) ? cur : view[0];
            UpdateDetails();
            ScheduleHousekeeping();

            if (!demo)
            {
                hotkeys = new HotkeyWindow();
                var failed = new List<string>();
                if (!hotkeys.Register(1, 0x27)) failed.Add("→");
                if (!hotkeys.Register(2, 0x25)) failed.Add("←");
                if (!hotkeys.Register(3, 0x50)) failed.Add("P");
                if (!hotkeys.Register(4, 0x46)) failed.Add("F");
                if (!hotkeys.Register(5, 0x49)) failed.Add("I");
                hotkeys.OnHotkey = id => win.Dispatcher.BeginInvoke(new Action(() => OnHotkey(id)));
                hotkeys.OnTaskbarCreated = () => win.Dispatcher.BeginInvoke(new Action(ScheduleLiveCheck));
                if (failed.Count > 0) { Store.Log("hotkeys unavailable: " + string.Join(",", failed)); DelayToast(Loc.T("t.hotkeyfail", "Ctrl+Alt+Shift+" + string.Join(", ", failed))); }
                SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
                SystemEvents.UserPreferenceChanged += OnUserPreference;
                SystemEvents.PowerModeChanged += OnPowerMode;
                SystemEvents.SessionSwitch += OnSessionSwitch;
                MigrateRunKey();
                RepairStartup();
                foreach (var f in cfg.Folders) Watch(f, true);
                // ikinci kez açılınca var olan pencereyi göster
                var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Atmos_ShowWindow");
                new Thread(() => { while (showEvent.WaitOne()) win.Dispatcher.BeginInvoke(new Action(ShowWindow)); }) { IsBackground = true }.Start();
            }

            rotateTimer = new DispatcherTimer();
            rotateTimer.Tick += (s, e) => { if (live != null && live.IsRunning) Next(); };
            minuteTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            minuteTimer.Tick += (s, e) => { CheckSchedules(); CheckForUpdate(false); };
            statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            statusTimer.Tick += (s, e) => { UpdateLiveStatus(); if (++statusTicks % 5 == 0) CheckLivePlacement(); };
            statusTimer.Start();

            win.Closing += OnClosing;
            win.SourceInitialized += (s, e) => { ApplyChrome(); FitToScreen(); };
            win.PreviewKeyDown += OnKeyDown;
            win.PreviewKeyUp += OnKeyUp;

            if (!demo)
            {
                ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(3000); Updater.Cleanup(Updater.AppDir); });
                if (JustUpdated)
                {
                    var note = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                    note.Tick += (s, e) =>
                    {
                        note.Stop();
                        string msg = Loc.T("upd.done", Version);
                        if (win.IsVisible) Toast(msg);
                        else if (tray != null && cfg.NotifyTray && cfg.NotifyLevel != "off") tray.ShowBalloonTip(3000, "Atmos", msg, WF.ToolTipIcon.Info);
                    };
                    note.Start();
                }
                minuteTimer.Start();
                // Oturum yeni açıldıysa Explorer masaüstünü birkaç saniye içinde kurar: erken bağlanırsak arkada kalırız.
                // Hızlı Başlangıç açıkken Windows'un çalışma süresi sıfırlanmaz; bu yüzden otomatik başlatmada (--tray)
                // masaüstü hazır olana kadar (en çok 90 sn) beklenir, hazır olduktan sonra da birkaç saniye daha.
                bool justBooted = startHidden || (Environment.TickCount & int.MaxValue) < 180000;
                var boot = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(justBooted ? 1000 : 500) };
                var bootWatch = System.Diagnostics.Stopwatch.StartNew();
                int readyTicks = 0;
                if (justBooted) Store.Log("autostart: waiting for the desktop");
                boot.Tick += (s, e) =>
                {
                    if (justBooted)
                    {
                        if (LiveWallpaper.DesktopReady()) readyTicks++; else readyTicks = 0;
                        if (readyTicks < 6 && bootWatch.Elapsed.TotalSeconds < 90) return;
                        Store.Log(string.Format("autostart: desktop {0} after {1:0} s", readyTicks >= 6 ? "ready" : "NOT ready", bootWatch.Elapsed.TotalSeconds));
                    }
                    boot.Stop();
                    if (cfg.LiveOn) ResumeLive();
                    RestartRotation();
                    CheckSchedules();
                };
                boot.Start();
            }
            if (!cfg.OnboardingDone && items.Count == 0) ShowOnboarding();
            UpdateLiveStatus();
            if (TestOffscreen)
            {
                // test: pencere ekran dışında ve odak almadan açılır (kullanıcı bilgisayarı kullanırken görüntü alınabilsin)
                win.ShowActivated = false; win.ShowInTaskbar = false;
                win.WindowStartupLocation = WindowStartupLocation.Manual; win.Left = -30000; win.Top = -30000;
            }
            if (!startHidden) win.Show();
            SaveSoon();
        }

        public Window Window { get { return win; } }

        // ================= Arayüz =================

        static readonly string[] PageNames = { "PageStudio", "PageLibrary", "PageDiscover", "PageAuto", "PageSettings" };

        void ShowPageOf(string page)
        {
            foreach (var p in PageNames) F<FrameworkElement>(p).Visibility = p == page ? Visibility.Visible : Visibility.Collapsed;
            if (page == "PageSettings") UpdateSettingsInfo();
            if (page == "PageDiscover" || page == "PageAuto") RefreshTopicTiles();
            if (page == "PageDiscover") SeedPreviews();   // konu kapakları: açılışta değil, Keşfet ilk açıldığında
            if (page == "PageAuto") UpdateAutoUi();
            pvDirty = true;
        }

        void WireUi()
        {
            var nav = new Dictionary<string, string> { { "NavStudio", "PageStudio" }, { "NavLibrary", "PageLibrary" }, { "NavDiscover", "PageDiscover" }, { "NavAuto", "PageAuto" }, { "NavSettings", "PageSettings" } };
            foreach (var kv in nav)
            {
                string page = kv.Value;
                F<RadioButton>(kv.Key).Checked += (s, e) => ShowPageOf(page);
            }

            F<Button>("BtnToggleLive").Click += (s, e) => { if (live != null && live.IsRunning) StopLive(true); else ResumeLive(); };
            F<Button>("BtnNext").Click += (s, e) => Next();
            F<Button>("BtnPrev").Click += (s, e) => Previous();

            // kitaplık
            var list = F<ListBox>("LibList");
            list.ItemsSource = view;
            list.SelectionChanged += (s, e) => OnSelectionChanged();
            list.MouseDoubleClick += (s, e) => { var it = Selected; if (it != null) ApplyItem(it, it.Monitor, true); };
            // Stüdyo şeridi: aynı liste, seçim ortak (IsSynchronizedWithCurrentItem); fare tekerleği yatay kaydırır
            var strip = F<ListBox>("StudioStrip");
            strip.ItemsSource = view;
            strip.MouseDoubleClick += (s, e) => { var it = Selected; if (it != null) ApplyItem(it, it.Monitor, true); };
            strip.PreviewMouseWheel += (s, e) =>
            {
                var sv = FindChild<ScrollViewer>(strip);
                if (sv == null) return;
                sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta);
                e.Handled = true;
            };
            F<Button>("BtnStripAll").Click += (s, e) => F<RadioButton>("NavLibrary").IsChecked = true;
            F<Button>("BtnLibStudio").Click += (s, e) => F<RadioButton>("NavStudio").IsChecked = true;
            F<Button>("BtnLibApply").Click += (s, e) => { var it = Selected; if (it != null) ApplyItem(it, it.Monitor, true); };
            F<MenuItem>("MenuStudio").Click += (s, e) => F<RadioButton>("NavStudio").IsChecked = true;
            list.Drop += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) AddFiles((string[])e.Data.GetData(DataFormats.FileDrop), null, true); };
            win.AllowDrop = true;
            win.Drop += (s, e) => { if (!e.Handled && e.Data.GetDataPresent(DataFormats.FileDrop)) AddFiles((string[])e.Data.GetData(DataFormats.FileDrop), null, true); };
            foreach (var kv in Filters)
            {
                string f = kv.Value;
                F<RadioButton>(kv.Key).Checked += (s, e) => { if (loading) return; filter = f; cfg.LibFilter = f; ApplyFilter(); SaveSoon(); };
            }
            var search = F<TextBox>("SearchBox");
            search.TextChanged += (s, e) => { F<TextBlock>("SearchHint").Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; ApplyFilter(); };
            F<Button>("BtnAddPhoto").Click += (s, e) => AddDialog();
            F<Button>("BtnEmptyAdd").Click += (s, e) => AddDialog();
            F<Button>("BtnEmptySources").Click += (s, e) => F<RadioButton>("NavDiscover").IsChecked = true;
            F<Button>("BtnAddFolder").Click += (s, e) => AddFolderDialog();
            F<Button>("BtnAddFolder2").Click += (s, e) => AddFolderDialog();
            F<MenuItem>("MenuApply").Click += (s, e) => { var it = Selected; if (it != null) ApplyItem(it, it.Monitor, true); };
            F<MenuItem>("MenuFav").Click += (s, e) => ToggleFavorite(Selected);
            F<MenuItem>("MenuEnhance").Click += (s, e) => Enhance(Selected);
            F<MenuItem>("MenuSave").Click += (s, e) => SaveCopy(Selected);
            F<MenuItem>("MenuOpenSource").Click += (s, e) => OpenSourcePage(Selected);
            F<MenuItem>("MenuShowFile").Click += (s, e) => { var it = Selected; if (it != null && File.Exists(it.Path)) Process.Start("explorer.exe", "/select,\"" + it.Path + "\""); };
            F<MenuItem>("MenuBan").Click += (s, e) => Ban(Selected);
            F<MenuItem>("MenuRemove").Click += (s, e) => Remove(Selected);

            // önizleme üstü
            F<Button>("BtnApply").Click += (s, e) => { var it = Selected; if (it != null) ApplyItem(it, it.Monitor, true); };
            F<Button>("BtnFav").Click += (s, e) => ToggleFavorite(Selected);
            F<Button>("BtnSave").Click += (s, e) => SaveCopy(Selected);
            F<Button>("BtnSourcePage").Click += (s, e) => OpenSourcePage(Selected);
            F<Button>("BtnDepth").Click += (s, e) => { showDepth = !showDepth; if (live != null) { live.ShowDepth = showDepth; live.Redraw(); } pvDirty = true; };
            var cmp = F<Button>("BtnCompare");
            cmp.PreviewMouseLeftButtonDown += (s, e) => { compare = true; pvDirty = true; UpdateHint(); };
            cmp.PreviewMouseLeftButtonUp += (s, e) => { compare = false; pvDirty = true; UpdateHint(); };
            cmp.MouseLeave += (s, e) => { if (compare) { compare = false; pvDirty = true; UpdateHint(); } };
            F<Button>("BtnPanel").Click += (s, e) => { panelOpen = !panelOpen; ApplyResponsive(); };
            F<Button>("BtnPanelClose").Click += (s, e) => { panelOpen = false; ApplyResponsive(); };

            // denetim paneli: görsel + hareket + alan derinliği
            F<Button>("BtnEnhance").Click += (s, e) => Enhance(Selected);
            F<Button>("BtnMonitor").Click += (s, e) => CycleMonitor(Selected);
            F<Slider>("SldStrength").ValueChanged += (s, e) => OnParamsChanged();
            F<Slider>("SldFocus").ValueChanged += (s, e) => OnParamsChanged();
            var fx = cfg.Fx;
            SliderBind("SldDof", fx.DofAmount, null, v => { fx.DofAmount = (float)v; PushFx(); });
            Switch("ChkInvert", cfg.Invert, v => { cfg.Invert = v; if (live != null) live.Invert = v; SaveSoon(); });
            F<Button>("BtnResetFx").Click += (s, e) =>
            {
                var d = new FxSettings();
                foreach (var f in typeof(FxSettings).GetFields()) f.SetValue(cfg.Fx, f.GetValue(d));
                loading = true; F<Slider>("SldDof").Value = cfg.Fx.DofAmount; loading = false;
                BuildDynamic();
                PushFx();
            };

            WireDiscover();
            WireAuto();

            // ayarlar
            Switch("SetStartup", IsStartupEnabled(), v => SetStartup(v));
            Switch("SetPauseBattery", cfg.PauseBattery, v => { cfg.PauseBattery = v; if (live != null) live.PauseOnBattery = v; SaveSoon(); });
            Switch("SetPauseFull", cfg.PauseFull, v => { cfg.PauseFull = v; if (live != null) live.PauseOnFullscreen = v; SaveSoon(); });
            Switch("SetStaticSync", cfg.StaticSync, v => { cfg.StaticSync = v; SaveSoon(); });
            Switch("SetAutoEnhance", cfg.AutoEnhance, v => { cfg.AutoEnhance = v; SaveSoon(); });
            // bildirimler
            Switch("SetNotifyTray", cfg.NotifyTray, v => { cfg.NotifyTray = v; SaveSoon(); });
            Switch("SetNotifyFetch", cfg.NotifyFetch, v => { cfg.NotifyFetch = v; SaveSoon(); });
            // masaüstü yazısı: açık/kapalı + köşe seçici (küçük monitör çizimi)
            Switch("SetCapOn", cfg.CaptionOn, v => { cfg.CaptionOn = v; UpdateCaptionControls(); RefreshCaptions(); });
            Switch("SetCapMine", cfg.CaptionMine, v => { cfg.CaptionMine = v; RefreshCaptions(); });
            var corners = new[] { "CapTL", "CapTR", "CapBL", "CapBR" };
            for (int i = 0; i < corners.Length; i++)
            {
                int pos = i + 1;
                var rb = F<RadioButton>(corners[i]);
                rb.IsChecked = cfg.CaptionPos == pos;
                rb.Checked += (s, e) => { if (loading) return; cfg.CaptionPos = pos; if (!cfg.CaptionOn) { cfg.CaptionOn = true; loading = true; F<CheckBox>("SetCapOn").IsChecked = true; loading = false; } UpdateCaptionControls(); RefreshCaptions(); };
            }
            UpdateCaptionControls();
            SliderBind("SetDisk", cfg.DiskGb, "LblDisk", v => { cfg.DiskGb = v; SaveSoon(); });
            F<Button>("BtnOpenData").Click += (s, e) => Process.Start("explorer.exe", Store.DataDir);
            F<Button>("BtnLicenses").Click += (s, e) =>
            {
                string f = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "THIRD-PARTY-NOTICES.txt");
                if (File.Exists(f)) Process.Start("notepad.exe", "\"" + f + "\"");
            };
            F<Button>("BtnX").Click += (s, e) => OpenUrl(XUrl);
            F<Button>("BtnUpdate").Click += (s, e) => OnUpdateButton();
            F<CheckBox>("SetAutoUpdate").IsEnabled = cfg.CheckUpdates;
            Switch("SetUpdates", cfg.CheckUpdates, v => { cfg.CheckUpdates = v; F<CheckBox>("SetAutoUpdate").IsEnabled = v; SaveSoon(); });
            Switch("SetAutoUpdate", cfg.AutoUpdate, v => { cfg.AutoUpdate = v; SaveSoon(); });
            F<Button>("BtnCleanNow").Click += (s, e) =>
            {
                // klasör taraması ve silme arka planda (binlerce dosyada arayüz donmasın); kitaplık listesi arayüz iş parçacığında değişir
                var btn = (Button)s;
                btn.IsEnabled = false;
                Func<long> total = () => Store.DirSize(Store.DownloadDir) + Store.DirSize(Store.DepthDir) + Store.DirSize(Store.HdDir) + Store.DirSize(Store.ThumbDir) + Store.DirSize(Store.TmpDir);
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    long before = total(), after = before;
                    try
                    {
                        HashSet<string> keep = null;
                        win.Dispatcher.Invoke(new Action(() => { EnforceDiskLimit(); keep = CacheKeepSet(); }));
                        CleanCaches(keep);
                        after = total();
                    }
                    catch (Exception ex) { Store.Log("clean: " + ex.Message); }
                    win.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        btn.IsEnabled = true;
                        Toast(Loc.T("t.cleaned", Math.Max(0, (before - after) / 1048576)));
                        UpdateSettingsInfo();
                    }));
                });
            };
            foreach (var f in cfg.Folders) folders.Add(f);
            var fl = F<ItemsControl>("FolderList");
            fl.ItemsSource = folders;
            fl.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((s, e) =>
            {
                var b = e.OriginalSource as Button;
                var path = b == null ? null : b.Tag as string;
                if (path == null) return;
                cfg.Folders.Remove(path);
                folders.Remove(path);
                foreach (var w in watchers.Where(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase)).ToList()) { w.Dispose(); watchers.Remove(w); }
                SaveSoon();
            }));
            var lang = F<ComboBox>("SetLanguage");
            lang.SelectionChanged += (s, e) =>
            {
                if (loading || lang.SelectedIndex < 0) return;
                cfg.Language = lang.SelectedIndex == 0 ? "auto" : Loc.Codes[lang.SelectedIndex - 1];
                Loc.Set(cfg.Language);
                Relocalize();
                SaveSoon();
            };

            WireOnboarding();
            F<Button>("ToastAction").Click += (s, e) => { var a = toastAction; toastAction = null; HideToast(); if (a != null) a(); };
            win.SizeChanged += (s, e) => ApplyResponsive();
        }

        void CloseOnboarding()
        {
            F<Border>("Onboarding").Visibility = Visibility.Collapsed;
            cfg.OnboardingDone = true;
            SaveSoon();
        }

        // ---- dile bağlı, kodla kurulan denetimler ----
        void BuildDynamic()
        {
            loading = true;
            var fx = cfg.Fx;
            Segments("CameraModes", Enumerable.Range(0, 4).Select(i => Loc.T("cam." + i)).ToArray(), new object[] { 0, 1, 2, 3 }, fx.Camera, v => { fx.Camera = (int)v; PushFx(); });
            Segments("KenBurnsModes", Enumerable.Range(0, 4).Select(i => Loc.T("kb." + i)).ToArray(), new object[] { 0, 1, 2, 3 }, fx.KenBurns, v => { fx.KenBurns = (int)v; PushFx(); });
            Segments("DofModes", Enumerable.Range(0, 4).Select(i => Loc.T("dof." + i)).ToArray(), new object[] { 0, 1, 2, 3 }, fx.Dof, v => { fx.Dof = (int)v; F<Slider>("SldDof").IsEnabled = fx.Dof > 0; PushFx(); });
            F<Slider>("SldDof").IsEnabled = fx.Dof > 0;

            Segments("SetTheme", new[] { Loc.T("theme.system"), Loc.T("theme.light"), Loc.T("theme.dark") }, new object[] { "system", "light", "dark" }, cfg.Theme, v => { cfg.Theme = (string)v; ApplyTheme(); SaveSoon(); });
            Segments("SetFps", new[] { Loc.T("fps.0"), "30", "60" }, new object[] { 0, 30, 60 }, cfg.Fps, v => { cfg.Fps = (int)v; if (live != null) live.FpsCap = cfg.Fps; SaveSoon(); });
            Segments("SetQuality", new[] { Loc.T("q.auto"), Loc.T("q.high"), Loc.T("q.balanced"), Loc.T("q.low") }, new object[] { "auto", "high", "balanced", "low" }, cfg.Quality, v => { cfg.Quality = (string)v; if (live != null) live.QualityMode = cfg.Quality; SaveSoon(); });
            Segments("SetNotify", new[] { Loc.T("notify.all"), Loc.T("notify.important"), Loc.T("notify.off") }, new object[] { "all", "important", "off" }, cfg.NotifyLevel, v => { cfg.NotifyLevel = (string)v; SaveSoon(); });
            Segments("SetCapSize", new[] { Loc.T("size.s"), Loc.T("size.m"), Loc.T("size.l") }, new object[] { 0, 1, 2 }, cfg.CaptionSize, v => { cfg.CaptionSize = (int)v; RefreshCaptions(); });
            BuildAutoDynamic();

            var lang = F<ComboBox>("SetLanguage");
            lang.Items.Clear();
            lang.Items.Add(Loc.T("lang.auto", Loc.Native[Array.IndexOf(Loc.Codes, Loc.Detect())]));
            foreach (var n in Loc.Native) lang.Items.Add(n);
            lang.SelectedIndex = cfg.Language == "auto" ? 0 : Array.IndexOf(Loc.Codes, cfg.Language) + 1;

            F<TextBlock>("ShortcutText").Text = Loc.T("sc.text");
            loading = false;
        }

        void Segments(string panelName, string[] labels, object[] values, object current, Action<object> set) { Group(panelName, labels, values, current, set, "Seg"); }
        void Chips(string panelName, string[] labels, object[] values, object current, Action<object> set) { Group(panelName, labels, values, current, set, "Chip"); }

        void Group(string panelName, string[] labels, object[] values, object current, Action<object> set, string styleKey)
        {
            var panel = F<Panel>(panelName);
            panel.Children.Clear();
            var style = (Style)win.FindResource(styleKey);
            for (int i = 0; i < labels.Length; i++)
            {
                object v = values[i];
                var rb = new RadioButton { Content = labels[i], Style = style, GroupName = panelName, IsChecked = Equals(v, current) };
                rb.Checked += (s, e) => { if (!loading) set(v); };
                panel.Children.Add(rb);
            }
        }

        void Switch(string name, bool value, Action<bool> set)
        {
            var c = F<CheckBox>(name);
            c.IsChecked = value;
            c.Checked += (s, e) => { if (!loading) set(true); };
            c.Unchecked += (s, e) => { if (!loading) set(false); };
        }

        void SliderBind(string name, double value, string label, Action<double> set)
        {
            var sl = F<Slider>(name);
            sl.Value = value;
            var lbl = label == null ? null : F<TextBlock>(label);
            Action show = () =>
            {
                if (lbl == null) return;
                lbl.Text = name == "SetDisk" ? sl.Value.ToString("0.#") + " GB" : ((int)Math.Round(sl.Value * 100)) + "%";
            };
            show();
            sl.ValueChanged += (s, e) => { show(); if (!loading) set(sl.Value); };
        }

        // görsel ağacın tamamını yeniden ölçtür (dil değişince seçili sekme eski dildeki genişliğinde kalıp kırpılıyordu)
        static void InvalidateTree(DependencyObject d)
        {
            var u = d as UIElement;
            if (u != null) u.InvalidateMeasure();
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) InvalidateTree(VisualTreeHelper.GetChild(d, i));
        }

        void Relocalize()
        {
            Loc.Apply(win.Resources);
            foreach (var n in new[] { "NavStudio", "NavLibrary", "NavDiscover", "NavAuto", "NavSettings" }) InvalidateTree(F<RadioButton>(n));
            BuildDynamic();
            foreach (var it in items) it.Changed("Subtitle", "SourceName", "SourceShort", "Info", "Badge");
            BuildTopicUi();
            UpdateAutoUi();
            UpdateDetails();
            UpdateLiveStatus();
            UpdateSettingsInfo();
            UpdateHint();
            BuildTrayMenu();
            ApplyFilter();
        }

        void ApplyTheme()
        {
            Theme.Apply(win.Resources, cfg.Theme);
            ApplyChrome();
        }

        void OnUserPreference(object sender, UserPreferenceChangedEventArgs e)
        {
            if (cfg.Theme == "system") win.Dispatcher.BeginInvoke(new Action(ApplyTheme));
        }

        void PushFx()
        {
            if (live != null) { live.Fx = cfg.Fx.Clone(); live.Redraw(); }
            pvDirty = true;
            SaveSoon();
        }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

        // başlık çubuğunu temaya uydur (koyu mod + başlık rengi)
        void ApplyChrome()
        {
            try
            {
                var h = new WindowInteropHelper(win).Handle;
                if (h == IntPtr.Zero) return;
                int dark = Theme.IsDark ? 1 : 0;
                DwmSetWindowAttribute(h, 20, ref dark, 4);
                var c = Theme.Caption; int cap = c.R | (c.G << 8) | (c.B << 16);
                DwmSetWindowAttribute(h, 35, ref cap, 4);
                var t = Theme.CaptionText; int txt = t.R | (t.G << 8) | (t.B << 16);
                DwmSetWindowAttribute(h, 36, ref txt, 4);
            }
            catch { }
        }

        static BitmapSource LoadIcon(int size)
        {
            try
            {
                using (var s = typeof(AtmosApp).Assembly.GetManifestResourceStream("Atmos.atmos.ico"))
                {
                    var dec = new IconBitmapDecoder(s, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    var best = dec.Frames.OrderBy(f => Math.Abs(f.PixelWidth - size)).First();
                    best.Freeze();
                    return best;
                }
            }
            catch { return null; }
        }

        static SD.Icon TrayIcon()
        {
            try
            {
                using (var s = typeof(AtmosApp).Assembly.GetManifestResourceStream("Atmos.atmos.ico"))
                    return new SD.Icon(s, WF.SystemInformation.SmallIconSize);
            }
            catch { return SD.SystemIcons.Application; }
        }

        // ================= Bildirim (toast) =================

        Action toastAction;

        // bildirim türleri: ayarlardaki düzeye göre süzülür
        const int NInfo = 0, NImportant = 1, NFetch = 2;

        bool ShouldNotify(int kind, bool hasAction)
        {
            if (kind == NFetch) return cfg.NotifyFetch && cfg.NotifyLevel != "off";
            if (hasAction) return true;                 // "geri al" gibi karar isteyenler hep görünür
            if (cfg.NotifyLevel == "off") return false;
            if (cfg.NotifyLevel == "important") return kind != NInfo;
            return true;
        }

        void Toast(string text, string actionText = null, Action action = null) { Notify(NInfo, text, actionText, action); }
        void Warn(string text) { Notify(NImportant, text, null, null); }

        void Notify(int kind, string text, string actionText = null, Action action = null)
        {
            if (!ShouldNotify(kind, action != null)) return;
            var t = F<Border>("Toast");
            F<TextBlock>("ToastIcon").Text = kind == NImportant ? "" : kind == NFetch ? "" : "";
            F<TextBlock>("ToastText").Text = text;
            var btn = F<Button>("ToastAction");
            toastAction = action;
            btn.Content = actionText;
            btn.Visibility = action != null ? Visibility.Visible : Visibility.Collapsed;
            t.IsHitTestVisible = action != null;
            t.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
            if (toastTimer == null)
            {
                toastTimer = new DispatcherTimer();
                toastTimer.Tick += (s, e) => { toastTimer.Stop(); HideToast(); };
            }
            toastTimer.Stop();
            toastTimer.Interval = TimeSpan.FromSeconds(action != null ? 6 : 3.2);
            toastTimer.Start();
            // pencere gizliyken Windows bildirimi: yalnızca önemli olanlar ve yeni indirmeler, ayar açıksa
            if (!win.IsVisible && tray != null && !demo && cfg.NotifyTray && kind != NInfo)
                tray.ShowBalloonTip(2500, "Atmos", text, kind == NImportant ? WF.ToolTipIcon.Warning : WF.ToolTipIcon.None);
        }

        void HideToast()
        {
            var t = F<Border>("Toast");
            t.IsHitTestVisible = false;
            t.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(220)));
        }

        void DelayToast(string text)
        {
            var d = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            d.Tick += (s, e) => { d.Stop(); Warn(text); };
            d.Start();
        }

        // ================= Tepsi =================

        void SetupTray()
        {
            tray = new WF.NotifyIcon { Icon = TrayIcon(), Text = "Atmos", Visible = !demo };
            tray.DoubleClick += (s, e) => ShowWindow();
            BuildTrayMenu();
        }

        void BuildTrayMenu()
        {
            if (tray == null) return;
            var menu = new WF.ContextMenuStrip();
            // başlık satırı: masaüstündeki eserin adı (tıklanmaz)
            var head = new WF.ToolStripMenuItem("") { Enabled = false };
            var about = new WF.ToolStripMenuItem(Loc.T("tray.about"), null, (s, e) => OpenSourcePage(CurrentItem(0)));
            var capItem = new WF.ToolStripMenuItem(Loc.T("tray.caption"), null, (s, e) => ToggleCaption());
            menu.Opening += (s, e) =>
            {
                var cur = live != null && live.IsRunning ? CurrentItem(0) : null;
                string t = cur == null ? "Atmos" : cur.DisplayTitle;
                head.Text = t.Length > 48 ? t.Substring(0, 47) + "…" : t;
                about.Visible = cur != null && !string.IsNullOrEmpty(cur.PageUrl);
                capItem.Checked = cfg.CaptionOn;
            };
            menu.Items.Add(head);
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add(Loc.T("tray.open"), null, (s, e) => ShowWindow());
            menu.Items.Add(Loc.T("tray.next"), null, (s, e) => Next());
            menu.Items.Add(Loc.T("tray.pause1h"), null, (s, e) => PauseForHour());
            var liveItem = new WF.ToolStripMenuItem(Loc.T("tray.live"), null, (s, e) => { if (live != null && live.IsRunning) StopLive(true); else ResumeLive(); });
            liveItem.Checked = live != null && live.IsRunning;
            menu.Opening += (s, e) => liveItem.Checked = live != null && live.IsRunning;
            menu.Items.Add(liveItem);
            menu.Items.Add(capItem);
            menu.Items.Add(about);
            menu.Items.Add(Loc.T("tray.ban"), null, (s, e) => Ban(CurrentItem(0)));
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add(Loc.T("tray.exit"), null, (s, e) => Exit());
            var old = tray.ContextMenuStrip;
            tray.ContextMenuStrip = menu;
            if (old != null) old.Dispose();
        }

        void PauseForHour()
        {
            if (live == null || !live.IsRunning) return;
            live.PauseUntil = DateTime.Now.AddHours(1);
            Toast(Loc.T("t.paused1h"));
            UpdateLiveStatus();
        }

        void ShowWindow()
        {
            win.Show();
            if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
            FitToScreen();
            win.Activate();
            pvDirty = true;
        }

        // Pencere bulunduğu ekranın çalışma alanına sığsın ve ekran dışında kalmasın. Dizüstü ekranları %125-150 ölçekte
        // pencerenin varsayılan boyutundan küçüktür (başlık çubuğu ve alttaki düğmeler ekran dışında kalıyordu); harici
        // ekran çıkarılınca da pencere artık olmayan ekranda kalabilir. Ölçüler fiziksel pikseldir (monitör başına ölçekten bağımsız).
        public static bool TestOffscreen;   // --ui-test ... offscreen

        void FitToScreen()
        {
            if (TestOffscreen) return;
            try
            {
                var h = new WindowInteropHelper(win).Handle;
                if (h == IntPtr.Zero || win.WindowState != WindowState.Normal) return;
                W32.RECT r;
                if (!W32.GetWindowRect(h, out r)) return;
                var wa = WF.Screen.FromHandle(h).WorkingArea;
                // pencerenin görünmeyen boyutlandırma kenarlığı çalışma alanının birkaç piksel dışına taşabilir
                wa = new SD.Rectangle(wa.Left - 8, wa.Top, wa.Width + 16, wa.Height + 8);
                int w = r.Right - r.Left, hh = r.Bottom - r.Top;
                int nw = Math.Min(w, wa.Width), nh = Math.Min(hh, wa.Height);
                int nx = Math.Max(wa.Left, Math.Min(r.Left, wa.Right - nw)), ny = Math.Max(wa.Top, Math.Min(r.Top, wa.Bottom - nh));
                if (nw == w && nh == hh && nx == r.Left && ny == r.Top) return;
                W32.SetWindowPos(h, IntPtr.Zero, nx, ny, nw, nh, W32.SWP_NOACTIVATE | 0x4 /*NOZORDER*/);
                Store.Log("window fitted to screen: " + w + "x" + hh + " -> " + nw + "x" + nh + " at " + nx + "," + ny);
            }
            catch { }
        }

        void OnClosing(object sender, CancelEventArgs e)
        {
            if (!exiting && !demo)
            {
                e.Cancel = true;
                win.Hide();
                // yalnızca ilk kapatışta (kalıcı: sonraki açılışlarda da bir daha çıkmaz)
                if (!cfg.TrayHintShown)
                {
                    cfg.TrayHintShown = true;
                    SaveSoon();
                    tray.ShowBalloonTip(3000, "Atmos", Loc.T("tray.bg"), WF.ToolTipIcon.Info);
                }
            }
        }

        void Exit()
        {
            exiting = true;
            StopLive(false);
            if (hotkeys != null) hotkeys.Release();
            SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            SystemEvents.UserPreferenceChanged -= OnUserPreference;
            SystemEvents.PowerModeChanged -= OnPowerMode;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            tray.Visible = false;
            jobs.Complete();
            thumbJobs.CompleteAdding();
            Depth.Shutdown();           // süren yapay zekâ alt süreci arkada çalışmaya devam etmesin
            foreach (var f in removedFiles) DeleteDownloaded(f);
            SaveNow();
            app.Shutdown();
        }

        void OnHotkey(int id)
        {
            switch (id)
            {
                case 1: Next(); break;
                case 2: Previous(); break;
                case 3:
                    if (live != null && live.IsRunning && live.PauseUntil > DateTime.Now) { live.PauseUntil = DateTime.MinValue; UpdateLiveStatus(); }
                    else if (live != null && live.IsRunning) StopLive(true); else ResumeLive();
                    break;
                case 4:
                    var it = CurrentItem(0);
                    if (it != null) ToggleFavorite(it);
                    break;
                case 5: ToggleCaption(); break;
            }
        }

        // ---- klavye (uygulama içinde) ----
        void OnKeyDown(object sender, KeyEventArgs e)
        {
            bool typing = Keyboard.FocusedElement is TextBox || Keyboard.FocusedElement is PasswordBox;
            if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                F<RadioButton>("NavLibrary").IsChecked = true;
                F<TextBox>("SearchBox").Focus();
                e.Handled = true; return;
            }
            if (typing)
            {
                if (e.Key == Key.Escape) { F<TextBox>("SearchBox").Text = ""; F<ListBox>("LibList").Focus(); e.Handled = true; }
                return;
            }
            bool studio = F<FrameworkElement>("PageStudio").Visibility == Visibility.Visible;
            if (!studio && F<FrameworkElement>("PageLibrary").Visibility != Visibility.Visible) return;
            var list = F<ListBox>("LibList");
            var strip = F<ListBox>("StudioStrip");
            switch (e.Key)
            {
                case Key.Enter: { var it = Selected; if (it != null) ApplyItem(it, it.Monitor, true); e.Handled = true; break; }
                case Key.F: ToggleFavorite(Selected); e.Handled = true; break;
                case Key.Delete: Remove(Selected); e.Handled = true; break;
                case Key.Space: if (studio && !compare) { compare = true; pvDirty = true; UpdateHint(); e.Handled = true; } break;
                case Key.Left: case Key.Right:
                    // Stüdyo'da oklar şeritte gezdirir (kitaplıkta liste kendi ok tuşlarını kullanır)
                    if (studio && !strip.IsKeyboardFocusWithin && view.Count > 0)
                    {
                        int i = Math.Max(0, list.SelectedIndex) + (e.Key == Key.Right ? 1 : -1);
                        list.SelectedIndex = Math.Max(0, Math.Min(view.Count - 1, i));
                        strip.ScrollIntoView(list.SelectedItem);
                        e.Handled = true;
                    }
                    break;
            }
        }

        void OnKeyUp(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Space && compare) { compare = false; pvDirty = true; UpdateHint(); }
        }

        // ================= Önizleme (ekran dışı çizim) =================

        void SetupPreview()
        {
            var frame = F<Border>("PreviewFrame");
            frame.MouseMove += (s, e) => pvDirty = true;
            frame.MouseLeave += (s, e) => pvDirty = true;
            frame.SizeChanged += (s, e) => pvDirty = true;
            win.StateChanged += (s, e) => pvDirty = true;
            pvRender = (s, e) => PreviewFrame();
            ArmPreview();
            win.IsVisibleChanged += (s, e) =>
            {
                thumbsWanted = win.IsVisible;
                if (win.IsVisible)
                {
                    foreach (var it in items) if (it.Thumb == null) thumbJobs.Add(it);
                    pvDirty = true;     // önizleme bağlamı ilk karede yeniden kurulur
                }
                else { DisarmPreview(); ReleaseUiMemory(); }
            };
            UpdateHint();
        }

        // Rendering olayına bağlı kalmak WPF'i ekran yenileme hızında sürekli çizdirir: yalnızca önizleme gerçekten
        // değişirken (fare, geçiş, animasyon) bağlı kalınır, boştayken ayrılır.
        void ArmPreview()
        {
            if (pvRendering || pvRender == null || !win.IsVisible) return;
            CompositionTarget.Rendering += pvRender;
            pvRendering = true;
        }

        void DisarmPreview()
        {
            if (!pvRendering) return;
            CompositionTarget.Rendering -= pvRender;
            pvRendering = false;
        }

        // Pencere kapatılıp tepsiye inince (uygulamanın olağan hâli) yalnızca arayüzün kullandığı bellek bırakılır:
        // önizlemenin OpenGL bağlamı + dokuları + görüntü arabelleği ve kitaplıktaki tüm küçük resimler.
        // Pencere yeniden açılınca hepsi kendiliğinden geri gelir (küçük resimler diskteki önbellekten).
        void ReleaseUiMemory()
        {
            if (pv != null) { pv.DeleteImage(pvImg); pv.Dispose(); pv = null; }
            if (glHost != null) { glHost.Dispose(); glHost = null; }
            pvImg = null; pvPath = null; wb = null;
            F<Image>("PreviewImage").Source = null;
            foreach (var it in items) { it.ThumbPath = null; it.Thumb = null; }
            foreach (var t in topics) if (t.cover != null) { t.cover = null; t.N("Cover", "CoverVisibility"); }
            win.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                if (win.IsVisible) return;
                TrimMemory();
                // küçük resimlerin yerel (WIC) belleği sonlandırıcılarla bırakılır
                GC.WaitForPendingFinalizers();
                GC.Collect();
                try { SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, (IntPtr)(-1), (IntPtr)(-1)); } catch { }
            }));
        }

        // büyük geçici diziler (fotoğraf/derinlik işleme) LOH'ta kalmasın: sıkıştırarak işletim sistemine geri ver
        static void TrimMemory()
        {
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect();
        }

        // Küçük resimler yalnızca pencere açıkken bellekte durur: tepside çalışırken yüzlerce görselin küçük resmi boşuna yer tutmasın.
        volatile bool thumbsWanted;
        void QueueThumb(Item it) { if (thumbsWanted) thumbJobs.Add(it); }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

        void UpdateHint()
        {
            F<TextBlock>("PreviewHintText").Text = compare ? Loc.T("hint.compare") : pvImg != null && pvImg.Provisional ? Loc.T("hint.layers") : Loc.T("hint.move");
            F<Border>("PreviewHint").Visibility = pvImg == null ? Visibility.Collapsed : Visibility.Visible;
        }

        void PreviewFrame()
        {
            // çizilecek bir şey yoksa kare döngüsünden ayrıl (pvDirty yeniden bağlar)
            if (!win.IsVisible || win.WindowState == WindowState.Minimized || pvFailed) { DisarmPreview(); return; }
            if (F<FrameworkElement>("PageStudio").Visibility != Visibility.Visible) { DisarmPreview(); return; }
            var frame = F<Border>("PreviewFrame");
            var src = PresentationSource.FromVisual(frame);
            if (src == null || frame.ActualWidth < 16) return;
            var m = src.CompositionTarget.TransformToDevice;
            int w = (int)Math.Round(frame.ActualWidth * m.M11), h = (int)Math.Round(frame.ActualHeight * m.M22);
            if (pv == null)
            {
                try
                {
                    // gizli pencere: yalnızca OpenGL bağlamı için
                    if (glHost == null) glHost = new WF.Form { ShowInTaskbar = false, FormBorderStyle = WF.FormBorderStyle.None, Size = new SD.Size(16, 16) };
                    pv = new GLView(glHost.Handle);
                }
                catch (Exception ex) { pvFailed = true; F<TextBlock>("PreviewMsg").Text = Loc.T("pv.glfail", ex.Message); Store.Log("preview GL: " + ex.Message); return; }
                SetPreviewImage(Selected);
            }
            if (pvImg == null) { DisarmPreview(); return; }

            double now = clock.Elapsed.TotalSeconds;
            float dt = (float)Math.Min(0.1, now - pvLast);
            pvLast = now;
            var mp = Mouse.GetPosition(frame);
            bool over = frame.IsMouseOver;
            float tx = over ? (float)Math.Max(-1, Math.Min(1, (mp.X - frame.ActualWidth / 2) / (frame.ActualWidth / 2))) : 0;
            float ty = over ? (float)Math.Max(-1, Math.Min(1, (mp.Y - frame.ActualHeight / 2) / (frame.ActualHeight / 2))) : 0;
            if (cfg.Invert) { tx = -tx; ty = -ty; }
            if (testMouse != null) { tx = testMouse[0]; ty = testMouse[1]; dt = 10; }
            float a = 1f - (float)Math.Exp(-dt * 4.5);
            float nx = pvX + (tx - pvX) * a, ny = pvY + (ty - pvY) * a;
            bool moving = Math.Abs(nx - pvX) > 0.0004f || Math.Abs(ny - pvY) > 0.0004f;
            pvX = nx; pvY = ny;
            bool animated = cfg.Fx.Animated && !compare;
            if (!moving && !pvDirty && !animated && !over) { DisarmPreview(); return; }
            if (!moving && !pvDirty && !animated) return;
            if (animated && !moving && !pvDirty && now - pvLastFrame < 1.0 / 30) return;
            pvLastFrame = now;
            pvDirty = false;

            var it = Selected;
            if (it != null) { pvImg.Strength = it.Strength / 100f; pvImg.Focus = it.Focus / 100f; }
            if (wb == null || wb.PixelWidth != w || wb.PixelHeight != h)
            {
                wb = new WriteableBitmap(w, h, 96 * m.M11, 96 * m.M22, PixelFormats.Bgra32, null);
                F<Image>("PreviewImage").Source = wb;
            }
            try
            {
                var rf = new RenderFrame
                {
                    MX = pvX, MY = pvY,
                    ShowDepth = showDepth, Plain = compare, Time = now, Fx = cfg.Fx,
                    Quality = live != null ? live.Quality : 1,
                    CapPos = cfg.CaptionOn ? cfg.CaptionPos : 0
                };
                pv.BeginOffscreen(w, h);
                pv.Draw(pvImg, 0, 0, w, h, rf);
                wb.Lock();
                pv.EndOffscreen(wb.BackBuffer, wb.BackBufferStride);
                wb.AddDirtyRect(new Int32Rect(0, 0, w, h));
                wb.Unlock();
            }
            catch (Exception ex) { pvFailed = true; F<TextBlock>("PreviewMsg").Text = Loc.T("pv.glfail", ex.Message); Store.Log("preview: " + ex); }
        }

        void SetPreviewImage(Item it)
        {
            var msg = F<TextBlock>("PreviewMsg");
            string path = it == null ? null : it.Path;
            bool ready = it != null && HasDepth(it);
            if (it == null) msg.Text = Loc.T("pv.empty");
            else if (!File.Exists(it.Path)) msg.Text = Loc.T("pv.missing");
            else if (it.Preview) msg.Text = Loc.T("pv.fetching");

            if (ready && pv != null && pvPath != path)
            {
                try
                {
                    using (var photo = Images.Load(SourceOf(it), 2400))
                    using (var depth = new SD.Bitmap(Store.DepthFile(it.Path)))
                    using (var layer = LoadIf(Store.LayerFile(it.Path)))
                    using (var bgDepth = LoadIf(Store.BgDepthFile(it.Path)))
                    {
                        var img = pv.CreateImage(photo, depth, true, layer, bgDepth);
                        img.Provisional = LayersPending(it);
                        using (var cap = MakeCaption(it)) pv.SetCaption(img, cap, LiveWallpaper.CaptionRefHeight());
                        pv.DeleteImage(pvImg);
                        pvImg = img;
                        pvPath = path;
                    }
                }
                catch (Exception ex) { ready = false; msg.Text = Loc.T("t.error", ex.Message); }
            }
            if (!ready && pvImg != null && pv != null) { pv.DeleteImage(pvImg); pvImg = null; pvPath = null; }
            bool show = ready && (pv != null || pvFailed == false);
            F<Image>("PreviewImage").Visibility = show && pvImg != null ? Visibility.Visible : Visibility.Hidden;
            F<StackPanel>("PreviewEmpty").Visibility = show && (pvImg != null || pv == null) ? Visibility.Collapsed : Visibility.Visible;
            F<Border>("PreviewInfo").Visibility = it == null ? Visibility.Collapsed : Visibility.Visible;
            pvDirty = true;
            UpdateHint();
        }

        // ================= Kitaplık =================

        Item Selected { get { return F<ListBox>("LibList").SelectedItem as Item; } }

        void ApplyFilter()
        {
            var sel = Selected;
            IEnumerable<Item> src;
            switch (filter)
            {
                case "fav": src = items.Where(i => i.Favorite); break;
                case "history":
                    var map = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
                    foreach (var i in items) map[i.Path] = i;
                    src = Enumerable.Reverse(cfg.History).Where(p => p != null && map.ContainsKey(p)).Select(p => map[p]).Distinct();
                    break;
                case "downloads": src = items.Where(i => i.Source != null).OrderByDescending(i => i.AddedTicks); break;
                case "mine": src = items.Where(i => i.Source == null); break;
                default: src = items.OrderByDescending(i => i.AddedTicks); break;
            }
            UpdateFilterCounts();
            string q = F<TextBox>("SearchBox").Text.Trim();
            if (q.Length > 0)
                src = src.Where(i => (i.DisplayTitle ?? "").IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0
                                  || (i.Credit ?? "").IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0
                                  || i.SourceName.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0);
            // liste değişmediyse yeniden kurma (ApplyFilter birçok yerden çağrılır; her kurulum tüm kartları yeniden üretir)
            var next = src.ToList();
            if (!next.SequenceEqual(view))
            {
                view.Clear();
                foreach (var i in next) view.Add(i);
            }
            bool empty = view.Count == 0;
            F<StackPanel>("LibEmpty").Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            if (empty)
            {
                bool lib = items.Count == 0;
                F<TextBlock>("LibEmptyTitle").Text = q.Length > 0 ? "" : lib ? Loc.T("empty.title") : "";
                F<TextBlock>("LibEmptyText").Text = q.Length > 0 ? Loc.T("empty.search") : filter == "fav" ? Loc.T("empty.fav") : filter == "history" ? Loc.T("empty.history") : Loc.T("empty.text");
                if (q.Length == 0 && filter == "downloads") F<TextBlock>("LibEmptyText").Text = Loc.T("empty.downloads");
                F<Button>("BtnEmptyAdd").Visibility = filter == "mine" || filter == "all" ? Visibility.Visible : Visibility.Collapsed;
                F<Button>("BtnEmptySources").Visibility = filter == "mine" || filter == "all" || filter == "downloads" ? Visibility.Visible : Visibility.Collapsed;
            }
            if (sel != null && view.Contains(sel)) F<ListBox>("LibList").SelectedItem = sel;
            else if (view.Count > 0 && Selected == null) F<ListBox>("LibList").SelectedIndex = 0;
            // Stüdyo şeridinin başlığı: hangi listeden gezildiği
            F<TextBlock>("StripLabel").Text = Loc.T("f." + filter) + " · " + view.Count + (q.Length > 0 ? " · “" + q + "”" : "");
            F<FrameworkElement>("StripEmpty").Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        }

        static readonly KeyValuePair<string, string>[] Filters =
        {
            new KeyValuePair<string, string>("FilterAll", "all"), new KeyValuePair<string, string>("FilterMine", "mine"),
            new KeyValuePair<string, string>("FilterDownloads", "downloads"), new KeyValuePair<string, string>("FilterFav", "fav"),
            new KeyValuePair<string, string>("FilterHistory", "history")
        };

        void SetFilter(string f)
        {
            if (!Filters.Any(kv => kv.Value == f)) f = "all";
            filter = f; cfg.LibFilter = f;
            loading = true;
            foreach (var kv in Filters) F<RadioButton>(kv.Key).IsChecked = kv.Value == f;
            loading = false;
            ApplyFilter();
        }

        // süzgeç düğmelerinde adet: kitaplıkta ne olduğu bir bakışta görünsün
        void UpdateFilterCounts()
        {
            int all = items.Count, mine = items.Count(i => i.Source == null), fav = items.Count(i => i.Favorite);
            int fresh = items.Count(i => i.New);
            F<RadioButton>("FilterAll").Content = Loc.T("f.all") + "  " + all;
            F<RadioButton>("FilterMine").Content = Loc.T("f.mine") + "  " + mine;
            F<RadioButton>("FilterDownloads").Content = Loc.T("f.downloads") + "  " + (all - mine) + (fresh > 0 ? " · +" + fresh : "");
            F<RadioButton>("FilterFav").Content = Loc.T("f.fav") + (fav > 0 ? "  " + fav : "");
            F<RadioButton>("FilterHistory").Content = Loc.T("f.history");
        }

        // bir görseli Stüdyo'da göster (kaynak galerisinden, bildirimden)
        void ShowInStudio(Item it, string withFilter)
        {
            if (it == null) return;
            ShowWindow();
            F<RadioButton>("NavStudio").IsChecked = true;
            F<TextBox>("SearchBox").Text = "";
            if (withFilter != null) SetFilter(withFilter);
            if (!view.Contains(it)) SetFilter("all");
            var list = F<ListBox>("LibList");
            list.SelectedItem = it;
            list.ScrollIntoView(it);
        }

        void OnSelectionChanged()
        {
            var it = Selected;
            loading = true;
            if (it != null)
            {
                F<Slider>("SldStrength").Value = it.Strength;
                F<Slider>("SldFocus").Value = it.Focus;
            }
            loading = false;
            if (it != null)
            {
                // önizlemeyse tam boyutu indir; değilse derinlik/katman işi sıranın başına geçer
                if (it.Preview) FullSoon(it);
                EnsureDepth(it, true);
                EnsureLayers(it, true);
                if (it.New) { it.New = false; it.Changed("Badge", "BadgeVisibility"); UpdateFilterCounts(); SaveSoon(); }
            }
            UpdateDetails();
            SetPreviewImage(it);
            if (it != null) F<ListBox>("StudioStrip").ScrollIntoView(it);
            SelectEverywhere(it);   // Keşfet'te aynı konu açıksa orada da seçili olsun
        }

        void UpdateDetails()
        {
            var it = Selected;
            F<TextBlock>("LblStrength").Text = it == null ? "" : it.Strength.ToString();
            F<TextBlock>("LblFocus").Text = it == null ? "" : it.Focus.ToString();
            F<TextBlock>("CurTitle").Text = it == null ? "" : it.DisplayTitle;
            F<TextBlock>("CurCredit").Text = it == null ? "" : string.Join(" · ", new[] { it.Source != null ? it.Credit : null, it.SourceName, it.License }.Where(x => !string.IsNullOrEmpty(x)).Distinct());
            F<Button>("BtnSourcePage").Visibility = it != null && !string.IsNullOrEmpty(it.PageUrl) ? Visibility.Visible : Visibility.Collapsed;
            F<Button>("BtnFav").Content = it != null && it.Favorite ? "" : "";
            F<TextBlock>("MonitorText").Text = it == null || it.Monitor < 0 ? Loc.T("mon.all") : Loc.T("mon.n", it.Monitor + 1);
            F<Button>("BtnMonitor").Visibility = WF.Screen.AllScreens.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
            string info = "";
            if (it != null && File.Exists(it.Path))
            {
                var sz = PhotoSize(SourceOf(it));
                if (!sz.IsEmpty) info = sz.Width + "×" + sz.Height;
                if (it.Hd && HasHd(it)) info += " · " + Loc.T("info.hd");
                else if (IsLowRes(it)) info += " · " + Loc.T("info.low");
            }
            F<TextBlock>("ImageInfo").Text = info;
            var enh = F<Button>("BtnEnhance");
            var et = F<TextBlock>("EnhanceText");
            if (it == null) { enh.IsEnabled = false; et.Text = Loc.T("enhance"); }
            else if (it.Status != null && it.Status.StartsWith("HD ")) { enh.IsEnabled = false; et.Text = Loc.T("enh.busy", it.Status.Substring(3).TrimEnd('%')); }
            else if (it.Hd && HasHd(it)) { enh.IsEnabled = true; et.Text = Loc.T("enh.back"); }
            else if (HasHd(it)) { enh.IsEnabled = true; et.Text = Loc.T("enh.use"); }
            else { enh.IsEnabled = true; et.Text = Loc.T("enhance"); }
            foreach (var n in new[] { "BtnApply", "SldStrength", "SldFocus", "BtnMonitor", "BtnLibApply", "BtnLibStudio" }) ((UIElement)win.FindName(n)).IsEnabled = it != null;
            if (applyFlash == null || !applyFlash.IsEnabled) ResetApplyButton(it);
        }

        void ResetApplyButton(Item it)
        {
            bool waiting = it != null && pendingApply.ContainsKey(it.Path);
            F<TextBlock>("ApplyText").Text = waiting ? Loc.T("apply.wait") : Loc.T("apply");
            F<TextBlock>("ApplyGlyph").Text = waiting ? "" : "";
        }

        void FlashApplied()
        {
            F<TextBlock>("ApplyText").Text = Loc.T("apply.done");
            F<TextBlock>("ApplyGlyph").Text = "";
            if (applyFlash == null)
            {
                applyFlash = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.2) };
                applyFlash.Tick += (s, e) => { applyFlash.Stop(); ResetApplyButton(Selected); };
            }
            applyFlash.Stop(); applyFlash.Start();
        }

        void OnParamsChanged()
        {
            if (loading) return;
            var it = Selected;
            if (it == null) return;
            it.Strength = (int)F<Slider>("SldStrength").Value;
            it.Focus = (int)F<Slider>("SldFocus").Value;
            F<TextBlock>("LblStrength").Text = it.Strength.ToString();
            F<TextBlock>("LblFocus").Text = it.Focus.ToString();
            pvDirty = true;
            if (live != null && live.IsRunning)
                for (int m = 0; m < cfg.Current.Count; m++)
                    if (string.Equals(cfg.Current[m], it.Path, StringComparison.OrdinalIgnoreCase))
                        live.SetParams(cfg.Current.Count == 1 ? -1 : m, it.Strength / 100f, it.Focus / 100f);
            SaveSoon();
        }

        void AddDialog()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Filter = "Images|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff|*.*|*.*" };
            if (dlg.ShowDialog(win) == true) AddFiles(dlg.FileNames, null, true);
        }

        void AddFolderDialog()
        {
            using (var dlg = new WF.FolderBrowserDialog())
            {
                if (dlg.ShowDialog() != WF.DialogResult.OK) return;
                string p = dlg.SelectedPath;
                if (cfg.Folders.Any(f => string.Equals(f, p, StringComparison.OrdinalIgnoreCase))) return;
                cfg.Folders.Add(p);
                folders.Add(p);
                Watch(p, true);
                SaveSoon();
            }
        }

        // prepare=false: derinlik/katman işi hemen başlamaz (önizleme amaçlı indirmeler); seçilince ya da uygulanınca yapılır
        List<Item> AddFiles(IEnumerable<string> files, Func<string, Item> meta, bool user, bool prepare = true)
        {
            var added = new List<Item>();
            // kitaplıktakiler tek seferde kümeye alınır (izlenen klasörde binlerce dosya varken her biri için tüm liste taranmasın)
            var known = new HashSet<string>(items.Select(i => i.Path).Where(p => p != null), StringComparer.OrdinalIgnoreCase);
            foreach (var f in files)
            {
                if (!File.Exists(f) || Array.IndexOf(ImageExt, Path.GetExtension(f).ToLowerInvariant()) < 0) continue;
                if (!known.Add(f) || !SafeLocalImage(f)) continue;
                var it = meta != null ? meta(f) : new Item { Path = f };
                it.AddedTicks = DateTime.Now.Ticks;
                items.Add(it);
                added.Add(it);
                if (prepare || user) EnsureDepth(it, user);
                QueueThumb(it);
            }
            if (added.Count == 0) return added;
            if (F<Border>("Onboarding").Visibility == Visibility.Visible) CloseOnboarding();
            ApplyFilter();
            if (user)
            {
                if (filter != "mine" && filter != "all") F<RadioButton>("FilterMine").IsChecked = true;
                F<ListBox>("LibList").SelectedItem = added[added.Count - 1];
                if (added.Count > 1) Toast(Loc.T("t.added", added.Count));
            }
            RestartRotation();
            SaveSoon();
            return added;
        }

        // yerel dosyalar da denetlenir: dev ya da bozuk (sıkıştırma bombası) görseller kitaplığa alınmaz
        bool SafeLocalImage(string f)
        {
            try
            {
                if (new FileInfo(f).Length > 400L * 1024 * 1024) { Store.Log("skip (file too large): " + f); return false; }
                var s = Images.GetSize(f);
                if (s.IsEmpty || (long)s.Width * s.Height > 250L * 1000 * 1000) { Store.Log("skip (bad or huge image " + s.Width + "x" + s.Height + "): " + f); return false; }
                return true;
            }
            catch (Exception ex) { Store.Log("skip (unreadable): " + f + " " + ex.Message); return false; }
        }

        void Remove(Item it, string message = null, Action onUndo = null)
        {
            if (it == null) return;
            int index = items.IndexOf(it);
            items.Remove(it);
            var hist = cfg.History.ToList();
            cfg.History.RemoveAll(p => string.Equals(p, it.Path, StringComparison.OrdinalIgnoreCase));
            ApplyFilter();
            RefreshTopicGallery();
            if (view.Count == 0) SetPreviewImage(null);
            SaveSoon();
            // geri alınabilir: indirilen dosya ancak bildirim kapanınca silinir (o arada uygulama kapanırsa çıkışta)
            bool undone = false;
            if (it.Source != null) removedFiles.Add(it.Path);
            Toast(message ?? Loc.T("t.removed"), Loc.T("t.undo"), () =>
            {
                undone = true;
                removedFiles.Remove(it.Path);
                if (onUndo != null) onUndo();
                items.Insert(Math.Min(index, items.Count), it);
                cfg.History = hist;
                ApplyFilter();
                RefreshTopicGallery();
                F<ListBox>("LibList").SelectedItem = it;
                SaveSoon();
            });
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            t.Tick += (s, e) => { t.Stop(); if (!undone && removedFiles.Remove(it.Path)) DeleteDownloaded(it.Path); };
            t.Start();
        }

        // kitaplıktan çıkarılmış, dosyası henüz silinmemiş indirmeler (geri alma süresi dolunca ya da çıkışta silinir)
        readonly HashSet<string> removedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void ToggleFavorite(Item it)
        {
            if (it == null) return;
            it.Favorite = !it.Favorite;
            it.Changed("FavVisibility");
            UpdateDetails();
            if (filter == "fav") ApplyFilter();
            Toast(Loc.T(it.Favorite ? "t.fav.on" : "t.fav.off"));
            SaveSoon();
        }

        static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }

        // ================= Güncelleme =================
        // Günde en çok bir kez depodaki version.json okunur; kişisel veri gönderilmez. Yeni sürüm varsa haber verilir.
        // Sürümün küçük güncelleme paketi varsa ve "kendiliğinden kur" açıksa paket indirilip kurulur (bkz. Updater):
        // pencere kapalıyken (tepside) Atmos hemen yeni sürümle yeniden başlar, açıkken "Yeniden başlat" önerilir.
        // Paket yoksa ya da kurulamıyorsa indirme sayfası (yalnızca GitHub deposu) önerilir.
        string updateUrl = Updater.DefaultPage;
        bool updateBusy;
        Updater.Info pendingUpdate;      // kullanıcının onayını bekleyen paket ("Güncelle")
        string updateReady;              // kuruldu, yeniden başlatmayı bekleyen sürüm
        public static bool JustUpdated;  // bu açılış bir güncellemenin ardından (--updated)

        void OnUpdateButton()
        {
            if (updateReady != null) Restart();
            else if (pendingUpdate != null) InstallUpdate(pendingUpdate);
            else CheckForUpdate(true);
        }

        void CheckForUpdate(bool user)
        {
            if (demo || updateBusy || updateReady != null) return;
            // saat geri alınmışsa ya da kayıt bozuksa (gelecekteki/geçersiz zaman) denetim sonsuza dek atlanmasın
            long since = DateTime.Now.Ticks - cfg.LastUpdateCheckTicks;
            if (!user && (!cfg.CheckUpdates || (since >= 0 && since < TimeSpan.FromHours(20).Ticks))) return;
            cfg.LastUpdateCheckTicks = DateTime.Now.Ticks;
            SaveSoon();
            updateBusy = true;
            if (user) F<Button>("BtnUpdate").IsEnabled = false;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Updater.Info info = null; bool failed = false;
                try { info = Updater.Parse(net.Json(VersionUrl), Version); }
                catch (Exception ex) { failed = true; Store.Log("update check: " + ex.Message); }
                bool can = info != null && info.Newer && info.HasPackage && Updater.CanInstall(Updater.AppDir);
                win.Dispatcher.BeginInvoke(new Action(() =>
                {
                    updateBusy = false;
                    var btn = F<Button>("BtnUpdate");
                    btn.IsEnabled = true;
                    if (info == null || !info.Newer)
                    {
                        if (user) Toast(failed ? Loc.T("upd.fail") : Loc.T("upd.latest"));
                        return;
                    }
                    updateUrl = info.PageUrl;
                    Store.Log("update available: " + info.Version + (can ? " (package)" : " (download page)"));
                    if (can && cfg.AutoUpdate) { InstallUpdate(info); return; }
                    var label = F<TextBlock>("UpdateInfo");
                    label.Text = Loc.T("upd.available", info.Version);
                    label.Visibility = Visibility.Visible;
                    if (can)
                    {
                        pendingUpdate = info;
                        btn.SetResourceReference(ContentControl.ContentProperty, "s.upd.install");
                        Notify(NImportant, Loc.T("upd.available", info.Version), Loc.T("upd.install"), () => InstallUpdate(info));
                    }
                    else Notify(NImportant, Loc.T("upd.available", info.Version), Loc.T("upd.get"), () => OpenUrl(updateUrl));
                }));
            });
        }

        void InstallUpdate(Updater.Info info)
        {
            if (demo || updateBusy || updateReady != null || info == null) return;
            updateBusy = true;
            var btn = F<Button>("BtnUpdate");
            var label = F<TextBlock>("UpdateInfo");
            btn.IsEnabled = false;
            label.Text = Loc.T("upd.installing", info.Version);
            label.Visibility = Visibility.Visible;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string err = null;
                try { Updater.Install(net, info, Updater.AppDir); }
                catch (Exception ex) { err = ex.Message; }
                Store.Log(err == null ? "update installed: " + info.Version : "update install failed: " + err);
                win.Dispatcher.BeginInvoke(new Action(() =>
                {
                    updateBusy = false;
                    btn.IsEnabled = true;
                    pendingUpdate = null;
                    if (err != null)
                    {
                        // paket kurulamadı: indirme sayfası önerilir (otomatik denetim ertesi gün yeniden dener)
                        label.Text = Loc.T("upd.available", info.Version);
                        btn.SetResourceReference(ContentControl.ContentProperty, "s.upd.check");
                        Notify(NImportant, Loc.T("upd.installfail"), Loc.T("upd.get"), () => OpenUrl(updateUrl));
                        return;
                    }
                    updateReady = info.Version;
                    label.Text = Loc.T("upd.ready", info.Version);
                    btn.SetResourceReference(ContentControl.ContentProperty, "s.upd.restart");
                    if (!win.IsVisible) Restart();   // tepside çalışıyorsa hemen yeni sürüme geç
                    else Notify(NImportant, Loc.T("upd.ready", info.Version), Loc.T("upd.restart"), Restart);
                }));
            });
        }

        // Atmos'u yeniden başlatır (güncellemeden sonra yeni sürüm açılır). Yeni süreç bu süreç kapanana kadar bekler.
        void Restart()
        {
            try
            {
                string exe = Path.Combine(Updater.AppDir, "Atmos.exe");
                string a = "--wait " + Process.GetCurrentProcess().Id + (updateReady != null ? " --updated" : "") + (win.IsVisible ? "" : " --tray");
                Process.Start(new ProcessStartInfo(exe, a) { WorkingDirectory = Updater.AppDir, UseShellExecute = false });
            }
            catch (Exception ex) { Store.Log("restart: " + ex.Message); return; }
            Exit();
        }

        void OpenSourcePage(Item it)
        {
            if (it == null || string.IsNullOrEmpty(it.PageUrl)) return;
            Uri u;
            // yalnızca web bağlantıları açılır (dosya/komut şemaları reddedilir); http, https'e yükseltilir
            if (!Uri.TryCreate(it.PageUrl, UriKind.Absolute, out u) || (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp)) return;
            if (u.Scheme == Uri.UriSchemeHttp) u = new UriBuilder(u) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri;
            try { Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); } catch { }
        }

        void CycleMonitor(Item it)
        {
            if (it == null) return;
            int n = WF.Screen.AllScreens.Length;
            it.Monitor = it.Monitor + 1 >= n ? -1 : it.Monitor + 1;
            UpdateDetails();
            SaveSoon();
        }

        void ThumbWorker()
        {
            foreach (var it in thumbJobs.GetConsumingEnumerable())
            {
                try
                {
                    string path = it.Path;
                    if (!thumbsWanted || (it.Thumb != null && it.ThumbPath == path)) continue;   // pencere kapandı ya da zaten yüklü
                    if (!File.Exists(path)) continue;
                    string cache = Store.ThumbFile(path);
                    if (!File.Exists(cache))
                    {
                        // önce geçici dosyaya: yarıda kalan yazım bozuk bir önbellek bırakmasın
                        string tmp = cache + ".tmp";
                        using (var b = Images.Thumbnail(path, 320)) b.Save(tmp, System.Drawing.Imaging.ImageFormat.Jpeg);
                        if (File.Exists(cache)) File.Delete(cache);
                        File.Move(tmp, cache);
                    }
                    var bi = new BitmapImage();
                    try
                    {
                        using (var fs = new FileStream(cache, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        {
                            bi.BeginInit();
                            bi.CacheOption = BitmapCacheOption.OnLoad;
                            bi.StreamSource = fs;
                            bi.EndInit();
                        }
                    }
                    catch
                    {
                        // okunamayan (bozuk) küçük resim: sil, bir dahaki sefere yeniden üretilsin
                        try { File.Delete(cache); } catch { }
                        throw;
                    }
                    bi.Freeze();
                    win.Dispatcher.BeginInvoke(new Action(() => { if (!win.IsVisible) return; it.ThumbPath = path; it.Thumb = bi; CoversSoon(); }));
                }
                catch (Exception ex) { Store.Log("thumb " + it.Path + ": " + ex.Message); }
            }
        }

        // ================= Klasör izleme =================

        void Watch(string folder, bool scan)
        {
            if (!Directory.Exists(folder)) return;
            if (scan) AddFiles(Directory.EnumerateFiles(folder).Where(f => Array.IndexOf(ImageExt, Path.GetExtension(f).ToLowerInvariant()) >= 0).ToList(), null, false);
            var w = new FileSystemWatcher(folder) { IncludeSubdirectories = false, EnableRaisingEvents = true };
            FileSystemEventHandler h = (s, e) =>
            {
                string p = e.FullPath;
                win.Dispatcher.BeginInvoke(new Action(() =>
                {
                    var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                    int tries = 0;
                    t.Tick += (s2, e2) =>
                    {
                        // büyük dosya hâlâ kopyalanıyorsa (açılamıyor) biraz daha bekle; yoksa bozuk sayılıp hiç eklenmezdi
                        if (++tries < 15 && File.Exists(p) && IsLocked(p)) { t.Interval = TimeSpan.FromSeconds(Math.Min(10, 2 * tries)); return; }
                        t.Stop();
                        var added = AddFiles(new[] { p }, null, false);
                        if (added.Count > 0) Notify(NFetch, Loc.T("t.watchadded", Path.GetFileName(p)));
                    };
                    t.Start();
                }));
            };
            w.Created += h;
            w.Renamed += (s, e) => h(s, e);
            watchers.Add(w);
        }

        static T FindChild<T>(DependencyObject d) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                var r = c as T ?? FindChild<T>(c);
                if (r != null) return r;
            }
            return null;
        }

        static bool IsLocked(string file)
        {
            try { using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)) return false; }
            catch (IOException) { return true; }
            catch { return false; }
        }

        // ================= Derinlik ve kalite artırma =================

        string SourceOf(Item it) { return it.Hd && HasHd(it) ? Store.HdFile(it.Path) : it.Path; }
        bool HasDepth(Item it) { return File.Exists(it.Path) && File.Exists(Store.DepthFile(it.Path)); }
        bool HasHd(Item it) { return File.Exists(it.Path) && File.Exists(Store.HdFile(it.Path)); }

        static SD.Size NeededSize()
        {
            int w = 0, h = 0;
            foreach (var s in WF.Screen.AllScreens) { w = Math.Max(w, s.Bounds.Width); h = Math.Max(h, s.Bounds.Height); }
            return new SD.Size((int)Math.Ceiling(w * 1.15), (int)Math.Ceiling(h * 1.15));
        }

        SD.Size PhotoSize(string photo)
        {
            SD.Size s;
            if (!sizes.TryGetValue(photo, out s))
            {
                try { s = Images.GetSize(photo); } catch { s = SD.Size.Empty; }
                sizes[photo] = s;
            }
            return s;
        }

        bool IsLowRes(Item it)
        {
            var s = PhotoSize(it.Path);
            if (s.IsEmpty) return false;
            var need = NeededSize();
            return Math.Max((double)need.Width / s.Width, (double)need.Height / s.Height) > 1.02;
        }

        void EnsureDepth(Item it, bool user)
        {
            if (!File.Exists(it.Path) || HasDepth(it) || it.Preview) return;
            if (depthBusy.Contains(it.Path)) { if (user) jobs.Promote(j => j.Item == it && !j.Upscale && !j.Layers); return; }
            depthBusy.Add(it.Path);
            it.Status = Loc.T("b.depth");
            jobs.Add(new Job { Item = it, User = user });
        }

        // Ön plan / arka plan ayrımı + yapay zekâyla boşluk doldurma (parallax'ta kenar izi kalmasın)
        readonly HashSet<string> layerBusy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void EnsureLayers(Item it, bool user)
        {
            if (!Depth.InpaintAvailable || !HasDepth(it) || it.Preview) return;
            if (layerBusy.Contains(it.Path)) { if (user) jobs.Promote(j => j.Item == it && j.Layers); return; }
            if (File.Exists(Store.LayerFile(it.Path)) || File.Exists(Store.NoLayerFile(it.Path))) return;
            layerBusy.Add(it.Path);
            jobs.Add(new Job { Item = it, User = user, Layers = true });
        }

        static SD.Bitmap LoadIf(string file) { return File.Exists(file) ? new SD.Bitmap(file) : null; }

        void Enhance(Item it)
        {
            if (it == null) return;
            if (it.Status != null && it.Status.StartsWith("HD ")) return;
            if (it.Preview) { MakeFull(it, Enhance); return; }
            if (HasHd(it)) { it.Hd = !it.Hd; it.Changed("Badge", "BadgeVisibility"); AfterSourceChanged(it); return; }
            if (!Depth.UpscaleAvailable) { Warn(Loc.T("ai.missing", "upscale_x2.onnx")); return; }
            if (!IsLowRes(it))
            {
                var s = PhotoSize(it.Path);
                Toast(Loc.T("t.notneeded", s.Width, s.Height));
                return;
            }
            it.Status = "HD 0%";
            jobs.Add(new Job { Item = it, Upscale = true, User = true });
            UpdateDetails();
        }


        // 1.1: katmana ayırma ölçütü sıkılaştı (gerçek derinlik sıçraması olmayan "zemin şeridi" ayrımları bulanık dolgu
        // gösteriyordu). Eski önbellek LaMa yeniden çalıştırılmadan, kayıtlı maske + derinlikle bir kez yeniden değerlendirilir.
        void RecheckLayerCache(List<Item> list)
        {
            if (demo) return;
            string mark = Path.Combine(Store.DataDir, "layers-v2");   // depth\ değil: oradaki tanınmayan dosyaları temizlik siler
            if (File.Exists(mark)) return;
            var changed = new List<Item>();
            int kept = 0, dropped = 0, failed = 0;
            foreach (var it in list)
            {
                try
                {
                    string lf = Store.LayerFile(it.Path), bf = Store.BgDepthFile(it.Path), df = Store.DepthFile(it.Path);
                    if (!File.Exists(lf) || !File.Exists(bf) || !File.Exists(df)) continue;
                    if (Depth.RecheckLayers(lf, df, bf)) kept++;
                    else
                    {
                        File.Delete(lf); File.Delete(bf);
                        File.WriteAllText(Store.NoLayerFile(it.Path), "single (1.1)");
                        dropped++;
                    }
                    changed.Add(it);
                }
                catch (Exception ex)
                {
                    Store.Log("layers recheck " + it.Path + ": " + ex.Message);
                    // okunamayan (bozuk) önbellek: katmansız kullan. Bu da olmazsa (dosya kilitli) sonraki açılışta yeniden denenir.
                    try
                    {
                        File.Delete(Store.LayerFile(it.Path)); File.Delete(Store.BgDepthFile(it.Path));
                        File.WriteAllText(Store.NoLayerFile(it.Path), "single (1.1)");
                        dropped++; changed.Add(it);
                    }
                    catch { failed++; }
                }
            }
            Store.Log(string.Format("layers recheck: kept {0}, single {1}, failed {2}", kept, dropped, failed));
            if (failed == 0) try { File.WriteAllText(mark, ""); } catch { }   // hata olduysa bir sonraki açılışta yeniden denenir
            TrimMemory();
            if (changed.Count > 0) win.Dispatcher.BeginInvoke(new Action(() => { foreach (var it in changed) AfterSourceChanged(it); }));
        }

        // 1.1.1: ön plan maskesinde kopuk küçük parçalar olan katmanlar (ince nesneler kamera hareketinde eriyordu) bir kez
        // ayıklanır; silinen katman, görsel bir sonraki kullanılışında yeni ölçütle yeniden kurulur.
        void DropFragmentedLayers(List<Item> list)
        {
            if (demo) return;
            string mark = Path.Combine(Store.DataDir, "layers-v3");
            if (File.Exists(mark)) return;
            var changed = new List<Item>();
            int kept = 0, failed = 0;
            foreach (var it in list)
            {
                try
                {
                    string lf = Store.LayerFile(it.Path), bf = Store.BgDepthFile(it.Path);
                    if (!File.Exists(lf)) continue;
                    if (!Depth.HasFragments(lf)) { kept++; continue; }
                    File.Delete(lf); File.Delete(bf);
                    changed.Add(it);
                }
                catch (Exception ex) { failed++; Store.Log("layers fragments " + it.Path + ": " + ex.Message); }
            }
            Store.Log(string.Format("layers fragments: kept {0}, rebuild {1}, failed {2}", kept, changed.Count, failed));
            if (failed == 0) try { File.WriteAllText(mark, ""); } catch { }
            TrimMemory();
            if (changed.Count > 0) win.Dispatcher.BeginInvoke(new Action(() => { foreach (var it in changed) AfterSourceChanged(it); }));
        }

        int jobsSinceTrim;

        void JobWorker()
        {
            while (true)
            {
                // pildeyken arka plan işleri (indirilenler) prize takılana kadar bekler; kullanıcının istedikleri hemen çalışır
                var job = jobs.Take(j => j.User || !LiveWallpaper.OnBattery());
                if (job == null) return;
                var it = job.Item;
                string error = null;
                try
                {
                    if (job.Layers)
                    {
                        if (!Depth.BuildLayers(it.Path, Store.DepthFile(it.Path), Store.LayerFile(it.Path), Store.BgDepthFile(it.Path), Store.TmpDir))
                            File.WriteAllText(Store.NoLayerFile(it.Path), "");
                    }
                    else if (job.Upscale)
                        Depth.Upscale(it.Path, Store.HdFile(it.Path), Store.TmpDir, 2560, pct =>
                            win.Dispatcher.BeginInvoke(new Action(() => { it.Status = "HD " + pct + "%"; if (Selected == it) UpdateDetails(); })));
                    else
                    {
                        string target = Store.DepthFile(it.Path);
                        if (!File.Exists(target))
                            using (var bmp = Depth.Estimate(it.Path, Store.TmpDir)) bmp.Save(target, System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
                catch (Exception ex)
                {
                    error = ex.Message; Store.Log((job.Layers ? "layers " : job.Upscale ? "upscale " : "depth ") + it.Path + ": " + ex.Message);
                    if (job.Layers) try { File.WriteAllText(Store.NoLayerFile(it.Path), ex.Message); } catch { }
                }
                // sıkıştırmalı tam GC her işten sonra değil, kuyruk boşalınca (yüzlerce iş art arda gelince arayüz takılmasın)
                if (jobs.Count == 0 || ++jobsSinceTrim >= 8) { jobsSinceTrim = 0; TrimMemory(); }
                win.Dispatcher.BeginInvoke(new Action(() => OnJobDone(job, error)));
            }
        }

        void OnJobDone(Job job, string error)
        {
            var it = job.Item;
            if (job.Layers)
            {
                layerBusy.Remove(it.Path);
                if (it.Status == Loc.T("b.depth")) it.Status = null;
                // katmanlı ya da "katmansız" kararı verildi: geçici (kısık hareketli) görüntüyü son hâliyle değiştir
                AfterSourceChanged(it);
                return;
            }
            if (!job.Upscale) depthBusy.Remove(it.Path);
            it.Status = null;
            if (error != null) Warn(Loc.T(job.Upscale ? "t.enhancefail" : "t.depthfail", error));
            // derinlik çıkarılamadıysa bekleyen "uygula" isteği de düşer (yoksa düğme sonsuza dek "bekleniyor" kalırdı)
            if (!job.Upscale && error != null && pendingApply.Remove(it.Path)) ResetApplyButton(Selected);
            if (job.Upscale && error == null)
            {
                it.Hd = true;
                it.Changed("Badge", "BadgeVisibility");
                if (job.User) Toast(Loc.T("t.enhanced", it.DisplayTitle));
                AfterSourceChanged(it);
            }
            if (!job.Upscale && error == null)
            {
                if (it.Source != null && cfg.AutoEnhance && !HasHd(it) && IsLowRes(it) && Depth.UpscaleAvailable)
                {
                    it.Status = "HD 0%";
                    jobs.Add(new Job { Item = it, Upscale = true });
                }
                EnsureLayers(it, job.User);
                if (Selected == it) { pvPath = null; SetPreviewImage(it); }
                Item wanting;
                if (pendingApply.TryGetValue(it.Path, out wanting))
                {
                    pendingApply.Remove(it.Path);
                    ApplyItem(it, it.Monitor, true);
                }
            }
            if (Selected == it) UpdateDetails();
            if (F<FrameworkElement>("PageAuto").Visibility == Visibility.Visible) UpdateAutoUi();   // "sıradaki yeni görsel hazır"
            SaveSoon();
        }

        void AfterSourceChanged(Item it)
        {
            SaveSoon();
            if (Selected == it) { pvPath = null; SetPreviewImage(it); UpdateDetails(); }
            ReapplyIfCurrent(it);
        }

        // masaüstünde gösteriliyorsa yeniden yükle; tüm monitörlerde aynıysa tek sefer (görsel iki kez yüklenmesin)
        void ReapplyIfCurrent(Item it)
        {
            if (live == null || !live.IsRunning || it == null) return;
            var on = Enumerable.Range(0, cfg.Current.Count).Where(m => string.Equals(cfg.Current[m], it.Path, StringComparison.OrdinalIgnoreCase)).ToList();
            if (on.Count == 0) return;
            if (on.Count == cfg.Current.Count) ApplyItem(it, -1, false);
            else foreach (var m in on) ApplyItem(it, m, false);
        }

        bool LayersPending(Item it)
        {
            return it != null && Depth.InpaintAvailable && !File.Exists(Store.LayerFile(it.Path)) && !File.Exists(Store.NoLayerFile(it.Path));
        }

        // ================= Masaüstü yazısı =================

        // eser adı + sahibi; kendi fotoğraflarında yalnızca istenirse (dosya adı)
        SD.Bitmap MakeCaption(Item it)
        {
            if (it == null || !cfg.CaptionOn) return null;
            if (it.Source == null && !cfg.CaptionMine) return null;
            try { return CaptionArt.Render(Fetcher.Clean(it.DisplayTitle), Fetcher.Clean(it.Credit), Fetcher.Clean(it.CaptionMeta), LiveWallpaper.CaptionRefHeight(), cfg.CaptionSize, cfg.CaptionPos == 2 || cfg.CaptionPos == 4); }
            catch (Exception ex) { Store.Log("caption: " + ex.Message); return null; }
        }

        DispatcherTimer captionTimer;

        // yazı ayarı değişti: önizleme ve masaüstü yeniden çizilir (art arda tıklamalar birleştirilir)
        void RefreshCaptions()
        {
            SaveSoon();
            if (live != null) live.CaptionPos = cfg.CaptionOn ? cfg.CaptionPos : 0;
            if (captionTimer == null)
            {
                captionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
                captionTimer.Tick += (s, e) =>
                {
                    captionTimer.Stop();
                    pvPath = null; SetPreviewImage(Selected);
                    foreach (var p in cfg.Current.Where(x => x != null).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
                        ReapplyIfCurrent(items.FirstOrDefault(i => string.Equals(i.Path, p, StringComparison.OrdinalIgnoreCase)));
                };
            }
            captionTimer.Stop(); captionTimer.Start();
        }

        void ToggleCaption()
        {
            cfg.CaptionOn = !cfg.CaptionOn;
            loading = true; F<CheckBox>("SetCapOn").IsChecked = cfg.CaptionOn; loading = false;
            UpdateCaptionControls();
            RefreshCaptions();
        }

        void UpdateCaptionControls()
        {
            foreach (var n in new[] { "CapTL", "CapTR", "CapBL", "CapBR" }) F<RadioButton>(n).Opacity = cfg.CaptionOn ? 1 : 0.45;
            F<FrameworkElement>("CapOptions").IsEnabled = cfg.CaptionOn;
        }

        // ================= Canlı duvar kağıdı =================

        Item CurrentItem(int monitor)
        {
            if (monitor >= cfg.Current.Count) return null;
            string p = cfg.Current[monitor];
            return items.FirstOrDefault(i => string.Equals(i.Path, p, StringComparison.OrdinalIgnoreCase));
        }

        void RefreshCurrentFlags()
        {
            bool on = live != null && live.IsRunning;
            foreach (var i in items) i.IsCurrent = on && cfg.Current.Any(p => string.Equals(p, i.Path, StringComparison.OrdinalIgnoreCase));
        }

        bool EnsureLive()
        {
            if (demo) return false;
            // sağlık denetimi: pencere masaüstünden koptuysa ya da monitör düzeni değiştiyse yeniden bağlan
            if (live != null && live.IsRunning)
            {
                string why = live.Layout != LiveWallpaper.LayoutSignature() ? "display layout changed" : live.CheckPlacement();
                if (why == "reordered") Store.Log("live: z-order restored");
                else if (why != null)
                {
                    Store.Log("live host unhealthy (" + why + ") -> restart");
                    live.Stop(); live = null;
                }
            }
            if (live != null && live.IsRunning) return true;
            try
            {
                if (live != null) live.Stop();
                live = new LiveWallpaper
                {
                    Invert = cfg.Invert, ShowDepth = showDepth, Fx = cfg.Fx.Clone(), FpsCap = cfg.Fps, QualityMode = cfg.Quality,
                    PauseOnBattery = cfg.PauseBattery, PauseOnFullscreen = cfg.PauseFull
                };
                live.Start();
                return true;
            }
            catch (Exception ex) { Warn(Loc.T("t.error", ex.Message)); Store.Log("live start failed: " + ex); return false; }
        }

        // monitor: -1 tüm monitörler
        bool ApplyItem(Item it, int monitor, bool user)
        {
            if (it == null) return false;
            if (!File.Exists(it.Path)) { if (user) Warn(Loc.T("pv.missing")); Store.Log("apply: missing " + it.Path); return false; }
            // önizleme: önce tam boyutu indir, sonra uygula
            if (it.Preview) { if (user) Toast(Loc.T("t.fetchingfull")); MakeFull(it, x => ApplyItem(x, monitor, user)); return true; }
            if (!HasDepth(it))
            {
                EnsureDepth(it, true);
                pendingApply[it.Path] = it;
                if (user) { Toast(Loc.T("t.queued")); ResetApplyButton(Selected); }
                Store.Log("apply: queued for depth " + it.Path);
                return true;
            }
            EnsureLayers(it, true);
            int monCount = WF.Screen.AllScreens.Length;
            if (monitor >= monCount) monitor = -1;
            if (!EnsureLive()) return false;
            live.CaptionPos = cfg.CaptionOn ? cfg.CaptionPos : 0;
            LoadToLive(live, monitor, it);

            while (cfg.Current.Count < monCount) cfg.Current.Add(null);
            if (cfg.Current.Count > monCount) cfg.Current.RemoveRange(monCount, cfg.Current.Count - monCount);
            for (int m = 0; m < monCount; m++) if (monitor == -1 || monitor == m) cfg.Current[m] = it.Path;

            if (user || historyPos < 0)
            {
                cfg.History.RemoveAll(p => string.Equals(p, it.Path, StringComparison.OrdinalIgnoreCase));
                cfg.History.Add(it.Path);
                if (cfg.History.Count > 80) cfg.History.RemoveAt(0);
                historyPos = -1;
            }
            cfg.LiveOn = true;
            it.Shown = true;
            if (live.PauseUntil > DateTime.Now && user) live.PauseUntil = DateTime.MinValue;
            RefreshCurrentFlags();
            UpdateLiveStatus();
            if (filter == "history") ApplyFilter();
            Store.Log("apply ok: " + it.Path + " monitor=" + monitor + (user ? " (user)" : ""));
            if (user)
            {
                FlashApplied();
                Toast(Loc.T("t.applied", it.DisplayTitle));
                RestartRotation();
            }
            SaveSoon();
            return true;
        }

        // Görseli diskten çözüp canlı duvar kağıdına verir. Büyük fotoğraf + derinlik + katmanları çözmek yüzlerce ms sürebilir:
        // bu iş tek bir yükleyici iş parçacığında, sırayla yapılır (art arda "sonraki" basılınca da sıra korunur), arayüz takılmaz.
        System.Collections.Concurrent.BlockingCollection<Action> liveLoads;

        void LoadToLive(LiveWallpaper target, int monitor, Item it)
        {
            if (liveLoads == null)
            {
                liveLoads = new System.Collections.Concurrent.BlockingCollection<Action>();
                new Thread(() => { foreach (var a in liveLoads.GetConsumingEnumerable()) a(); }) { IsBackground = true, Name = "Atmos loader" }.Start();
            }
            var need = NeededSize();
            string photo = SourceOf(it), depth = Store.DepthFile(it.Path), layer = Store.LayerFile(it.Path), bgDepth = Store.BgDepthFile(it.Path), path = it.Path;
            float strength = it.Strength / 100f, focus = it.Focus / 100f;
            bool provisional = LayersPending(it);
            var cap = MakeCaption(it);
            liveLoads.Add(() =>
            {
                SD.Bitmap p = null, d = null, l = null, b = null;
                try
                {
                    if (!target.IsRunning) { if (cap != null) cap.Dispose(); return; }   // bu arada durduruldu/yeniden başlatıldı
                    p = Images.LoadCover(photo, need.Width, need.Height);
                    d = new SD.Bitmap(depth);
                    l = LoadIf(layer); b = LoadIf(bgDepth);
                    target.SetImage(monitor, p, d, strength, focus, l, b, cap, provisional);   // sahiplik canlı duvar kağıdına geçti
                }
                catch (Exception ex)
                {
                    foreach (var x in new[] { p, d, l, b, cap }) if (x != null) x.Dispose();
                    Store.Log("apply failed: " + path + " " + ex);
                    win.Dispatcher.BeginInvoke(new Action(() => Warn(Loc.T("t.error", ex.Message))));
                }
            });
        }

        void ResumeLive()
        {
            var list = new List<Item>();
            for (int m = 0; m < cfg.Current.Count; m++) list.Add(CurrentItem(m));
            if (list.Count == 0 || list.All(x => x == null))
            {
                var first = Selected ?? items.FirstOrDefault();
                if (first == null) return;
                ApplyItem(first, -1, false);
                return;
            }
            // ekran sayısı arttıysa ya da bir ekranın görseli artık yoksa (silinmiş dosya) o ekran boş kalmasın
            int monCount = WF.Screen.AllScreens.Length;
            while (list.Count < monCount) list.Add(null);
            if (list.Count > monCount) list.RemoveRange(monCount, list.Count - monCount);
            var fallback = list.First(x => x != null);
            for (int m = 0; m < list.Count; m++) if (list[m] == null) list[m] = fallback;
            bool same = list.All(x => x == list[0]);
            if (same) ApplyItem(list[0], -1, false);
            else for (int m = 0; m < list.Count; m++) if (list[m] != null) ApplyItem(list[m], m, false);
            RestartRotation();
        }

        void StopLive(bool user)
        {
            pendingApply.Clear();
            if (live != null) { live.Stop(); live = null; }
            if (user) cfg.LiveOn = false;
            var cur = CurrentItem(0);
            if (!demo && cfg.StaticSync && cur != null && File.Exists(cur.Path)) LiveWallpaper.SetStaticWallpaper(SourceOf(cur));
            else if (!demo) LiveWallpaper.SetStaticWallpaper(null);
            RefreshCurrentFlags();
            UpdateLiveStatus();
            SaveSoon();
        }

        void RestartLive()
        {
            if (live == null || !live.IsRunning) return;
            live.Stop();
            live = null;
            ResumeLive();
        }

        void OnDisplayChanged(object sender, EventArgs e) { win.Dispatcher.BeginInvoke(new Action(ScheduleLiveCheck)); }

        int statusTicks;

        // 5 sn'de bir: canlı pencere masaüstünde hâlâ doğru yerde mi? (arkada kaldıysa sırayı düzelt, koptuysa yeniden bağlan)
        void CheckLivePlacement()
        {
            if (live == null || !live.IsRunning || demo) return;
            string why = live.CheckPlacement();
            if (why == null) return;
            if (why == "reordered") { Store.Log("live: z-order restored"); return; }
            Store.Log("live placement lost (" + why + ") -> reattach");
            RestartLive();
        }

        // uykudan/hazırda beklemeden dönüş ve oturum kilidinin açılması: Explorer masaüstünü yeniden kurar, biz de yeniden bağlanırız
        void OnPowerMode(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume) win.Dispatcher.BeginInvoke(new Action(() => ForceReattachSoon("resume")));
        }

        void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionUnlock || e.Reason == SessionSwitchReason.ConsoleConnect || e.Reason == SessionSwitchReason.SessionLogon)
                win.Dispatcher.BeginInvoke(new Action(() => ForceReattachSoon("session " + e.Reason)));
        }

        // uyanma + kilit açma gibi olaylar art arda gelir: sonuncusundan 4 sn sonra tek bir yeniden bağlanma
        DispatcherTimer reattachTimer;
        void ForceReattachSoon(string why)
        {
            Store.Log("live: " + why + " -> reattach in 4 s");
            if (reattachTimer == null)
            {
                reattachTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
                reattachTimer.Tick += (s, e) => { reattachTimer.Stop(); if (live != null && live.IsRunning) RestartLive(); else if (cfg.LiveOn) ResumeLive(); };
            }
            reattachTimer.Stop();
            reattachTimer.Start();
        }

        // monitör olayları art arda gelir: son olaydan 2 sn sonra gerekiyorsa yeniden bağlan
        void ScheduleLiveCheck()
        {
            if (displayTimer == null)
            {
                displayTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(2) };
                displayTimer.Tick += (s, e) =>
                {
                    displayTimer.Stop();
                    if (win.IsVisible) FitToScreen();
                    // ekran takılıp çıkarılınca çok ekrana özgü denetimler de güncellensin
                    F<CheckBox>("AutoPerMonitor").IsEnabled = WF.Screen.AllScreens.Length > 1;
                    UpdateDetails();
                    if (live == null || !live.IsRunning) return;
                    if (live.Layout != LiveWallpaper.LayoutSignature() || !live.HostAlive) { Store.Log("display change -> restart"); RestartLive(); }
                    else live.Redraw();
                };
            }
            displayTimer.Stop();
            displayTimer.Start();
        }

        int liveFails;
        DateTime liveFailAt;

        void UpdateLiveStatus()
        {
            if (live != null && !live.IsRunning && live.LastError != null)
            {
                string err = live.LastError;
                live.Stop();
                live = null;
                // çizim döngüsü hata verdi (ör. ekran kartı sürücüsü sıfırlandı): 10 dk içinde en çok 3 kez kendiliğinden
                // yeniden bağlan; yine olmuyorsa kullanıcıya haber ver
                if (DateTime.Now - liveFailAt > TimeSpan.FromMinutes(10)) liveFails = 0;
                liveFailAt = DateTime.Now;
                if (cfg.LiveOn && ++liveFails <= 3) ForceReattachSoon("render error, retry " + liveFails);
                else Warn(Loc.T("t.error", err));
                RefreshCurrentFlags();
            }
            bool on = live != null && live.IsRunning;
            string reason = on ? live.PauseReason : null;
            string txt;
            if (!on) txt = Loc.T("live.off");
            else if (reason == "full") txt = Loc.T("live.paused", Loc.T("pause.full"));
            else if (reason == "battery") txt = Loc.T("live.paused", Loc.T("pause.battery"));
            else if (reason == "user") txt = Loc.T("live.paused", Loc.T("pause.user", live.PauseUntil.ToString("HH:mm")));
            else txt = IsNight() ? Loc.T("live.night") : Loc.T("live.on");
            F<TextBlock>("LiveText").Text = txt;
            F<System.Windows.Shapes.Ellipse>("LiveDot").Fill = !on ? (Brush)win.FindResource("Faint") : reason != null ? new SolidColorBrush(Color.FromRgb(0xE0, 0x9B, 0x3D)) : (Brush)win.FindResource("Live");
            var btn = F<Button>("BtnToggleLive");
            btn.Content = on ? "" : "";
            btn.ToolTip = Loc.T(on ? "tip.pause" : "tip.play");
            if (tray != null) { string t = "Atmos · " + txt; tray.Text = t.Length > 63 ? t.Substring(0, 63) : t; }
            if (live != null && on && F<FrameworkElement>("PageSettings").Visibility == Visibility.Visible) UpdatePerfInfo();
        }

        // ================= Döndürme, gece, geçmiş =================

        bool IsNight()
        {
            if (!cfg.NightOn) return false;
            int h = DateTime.Now.Hour, s = cfg.NightStart % 24, e = cfg.NightEnd;
            return s > e ? (h >= s || h < e) : (h >= s && h < e);
        }

        List<Item> Pool()
        {
            var all = items.Where(i => File.Exists(i.Path) && !i.Preview).ToList();
            var list = PoolOf(all, IsNight());
            if (list.Count == 0 && IsNight()) list = PoolOf(all, false);   // gece havuzu boşsa gündüz havuzu
            return list.Count > 0 ? list : all;
        }

        // Otomatik sekmesindeki seçime göre havuz
        List<Item> PoolOf(List<Item> all, bool night)
        {
            all = all.Where(i => !i.Preview).ToList();      // yalnızca önizlemesi olanlar döngüye girmez
            IEnumerable<Item> p;
            if (night)
                p = cfg.NightScope == "fav" ? all.Where(i => i.Favorite) : cfg.NightScope == "mine" ? all.Where(i => i.Source == null)
                  : cfg.NightScope == "space" ? all.Where(i => i.Group == "space") : all;
            else if (cfg.AutoSource == "topics")
                p = all.Where(InAutoSelection);
            else switch (cfg.LibraryScope)
            {
                case "fav": p = all.Where(i => i.Favorite); break;
                case "mine": p = all.Where(i => i.Source == null); break;
                case "downloads": p = all.Where(i => i.Source != null); break;
                default: p = all; break;
            }
            return p.ToList();
        }

        Item PickNext(List<Item> pool, HashSet<string> avoid)
        {
            if (pool.Count == 0) return null;
            var candidates = pool.Where(i => !avoid.Contains(i.Path)).ToList();
            if (candidates.Count == 0) candidates = pool;
            if (cfg.Shuffle) return candidates[rnd.Next(candidates.Count)];
            string cur = cfg.Current.Count > 0 ? cfg.Current[0] : null;
            int idx = pool.FindIndex(i => string.Equals(i.Path, cur, StringComparison.OrdinalIgnoreCase));
            for (int k = 1; k <= pool.Count; k++)
            {
                var c = pool[(idx + k + pool.Count) % pool.Count];
                if (!avoid.Contains(c.Path)) return c;
            }
            return pool[(idx + 1 + pool.Count) % pool.Count];
        }

        void Next()
        {
            // konu kipinde (gece havuzu dışında) her değişim yeni bir görseldir; olmazsa (çevrimdışı) eskilerden seçilir
            if (FreshMode() && NextFresh()) { historyPos = -1; RestartRotation(); return; }
            NextFromPool();
        }

        void NextFromPool()
        {
            var pool = Pool();
            if (pool.Count == 0) return;
            int monCount = WF.Screen.AllScreens.Length;
            var avoid = new HashSet<string>(cfg.Current.Where(x => x != null), StringComparer.OrdinalIgnoreCase);
            if (cfg.PerMonitor && monCount > 1)
                for (int m = 0; m < monCount; m++)
                {
                    var it = PickNext(pool, avoid);
                    if (it == null) break;
                    avoid.Add(it.Path);
                    ApplyItem(it, m, false);
                }
            else
            {
                var it = PickNext(pool, avoid);
                if (it != null) ApplyItem(it, -1, false);
            }
            historyPos = -1;
            RestartRotation();
        }

        void Previous()
        {
            if (cfg.History.Count < 2) return;
            if (historyPos < 0) historyPos = cfg.History.Count - 1;
            historyPos = Math.Max(0, historyPos - 1);
            var p = cfg.History[historyPos];
            var it = items.FirstOrDefault(i => string.Equals(i.Path, p, StringComparison.OrdinalIgnoreCase));
            if (it != null) ApplyItem(it, -1, false);
            RestartRotation();
        }

        void RestartRotation()
        {
            rotateTimer.Stop();
            if (cfg.AutoRotate && items.Count > 1 && !demo)
            {
                rotateTimer.Interval = TimeSpan.FromMinutes(Math.Max(1, cfg.IntervalMin));
                rotateTimer.Start();
                nextRotate = DateTime.Now.AddMinutes(cfg.IntervalMin);
            }
        }

        void DeleteDownloaded(string path)
        {
            try
            {
                // önbellek adları dosyanın tarihine bağlı: önce önbellekleri, sonra dosyanın kendisini sil
                foreach (var f in Store.CacheFiles(path).Concat(new[] { path, path + ".meta" }))
                    if (File.Exists(f)) File.Delete(f);
            }
            catch { }
        }

        void EnforceDiskLimit()
        {
            long limit = (long)(cfg.DiskGb * 1024 * 1024 * 1024);
            long size = Store.DirSize(Store.DownloadDir);
            if (size <= limit) return;
            var current = new HashSet<string>(cfg.Current.Where(x => x != null), StringComparer.OrdinalIgnoreCase);
            var victims = items.Where(i => i.Source != null && !i.Favorite && !current.Contains(i.Path)).OrderBy(i => i.AddedTicks).ToList();
            int removed = 0;
            foreach (var v in victims)
            {
                if (size <= limit) break;
                long len = File.Exists(v.Path) ? new FileInfo(v.Path).Length : 0;
                DeleteDownloaded(v.Path);
                items.Remove(v);
                size -= len;
                removed++;
            }
            if (removed > 0) { ApplyFilter(); Store.Log("disk limit: removed " + removed); }
        }

        // Kitaplıkta olmayan fotoğrafların ve eski biçimlerin önbelleklerini sil.
        // Tutulacaklar: derinlik (_g), katman (_L, _B, katmansız işareti _N), HD ve küçük resim. Eski "{anahtar}.png" derinlikler gider.
        HashSet<string> CacheKeepSet()
        {
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in items)
                if (File.Exists(it.Path))
                    foreach (var f in Store.CacheFiles(it.Path).Skip(1)) keep.Add(f);
            return keep;
        }

        static void CleanCaches(HashSet<string> keep)
        {
            // son dakikalarda yazılanlara dokunulmaz: o an çalışan bir işin (.tmp) ya da listeye yeni eklenen bir görselin dosyası olabilir
            var fresh = DateTime.Now - TimeSpan.FromMinutes(15);
            foreach (var dir in new[] { Store.DepthDir, Store.HdDir, Store.ThumbDir })
                foreach (var f in Directory.GetFiles(dir))
                    try { if (!keep.Contains(f) && File.GetLastWriteTime(f) < fresh) File.Delete(f); } catch { }
            // yalnızca bir saatten eski geçici dosyalar: çalışan bir yapay zekâ işinin dosyası silinmesin
            foreach (var f in Directory.GetFiles(Store.TmpDir))
                try { if (DateTime.Now - File.GetLastWriteTime(f) > TimeSpan.FromHours(1)) File.Delete(f); } catch { }
        }

        // açılıştan bir süre sonra, arka planda: yarım kalmış geçici dosyalar ve sahipsiz önbellekler
        void ScheduleHousekeeping()
        {
            if (demo) return;
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(90) };
            t.Tick += (s, e) =>
            {
                t.Stop();
                if (layerBusy.Count > 0 || depthBusy.Count > 0) { t.Interval = TimeSpan.FromMinutes(5); t.Start(); return; }
                HashSet<string> keep;
                try { keep = CacheKeepSet(); } catch { return; }
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    long before = Store.DirSize(Store.DepthDir) + Store.DirSize(Store.TmpDir);
                    try { CleanCaches(keep); } catch { }
                    long freed = before - Store.DirSize(Store.DepthDir) - Store.DirSize(Store.TmpDir);
                    if (freed > 0) Store.Log("housekeeping: freed " + (freed / 1048576) + " MB");
                });
            };
            t.Start();
        }

        void UpdateSettingsInfo()
        {
            // klasör boyutları arka planda hesaplanır (binlerce dosyada arayüz takılmasın)
            ThreadPool.QueueUserWorkItem(_ =>
            {
                double dl = Store.DirSize(Store.DownloadDir) / 1048576.0;
                double cache = (Store.DirSize(Store.DepthDir) + Store.DirSize(Store.HdDir) + Store.DirSize(Store.ThumbDir)) / 1048576.0;
                win.Dispatcher.BeginInvoke(new Action(() => F<TextBlock>("DiskInfo").Text = Loc.T("disk.info", dl.ToString("0"), cache.ToString("0"))));
            });
            F<TextBlock>("SecurityInfo").Text = Loc.T("sec.info");
            string setup = Depth.CheckSetup();
            F<TextBlock>("AiInfo").Text = setup == null ? Loc.T("ai.info") : Loc.T("ai.missing", setup);
            F<TextBlock>("AboutText").Text = Loc.T("about", Version);
            UpdatePerfInfo();
        }

        void UpdatePerfInfo()
        {
            if (live == null || !live.IsRunning || live.AvgFrameMs <= 0) { F<TextBlock>("PerfInfo").Text = ""; return; }
            F<TextBlock>("PerfInfo").Text = Loc.T("perf.info", live.AvgFrameMs.ToString("0.0"), Loc.T(live.Quality >= 1 ? "q.high" : live.Quality == 0 ? "q.balanced" : "q.low"));
        }

        void UpdateNightLabel()
        {
            F<TextBlock>("LblNight").Text = string.Format("{0:00}:00 – {1:00}:00", cfg.NightStart % 24, cfg.NightEnd);
        }

        // ================= Başlangıç kaydı =================

        const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

        bool IsStartupEnabled()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                if (k == null || k.GetValue("Atmos") == null) return false;
            return !DisabledInTaskManager();
        }

        // Görev Yöneticisi > Başlangıç uygulamaları'nda kapatıldıysa (ilk bayt tek sayı) kullanıcının kararına uyulur
        static bool DisabledInTaskManager()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(ApprovedKey))
                {
                    var v = k == null ? null : k.GetValue("Atmos") as byte[];
                    return v != null && v.Length > 0 && (v[0] & 1) == 1;
                }
            }
            catch { return false; }
        }

        // Yalnızca kayıt defteri "Run" girdisi (Windows'un standart yolu; Görev Yöneticisi > Başlangıç'ta görünür ve kapatılabilir).
        // Not: 1.0 öncesi denemelerde eklenen zamanlanmış görev gereksizdi (Run'ı engelleyen şey test ortamının sanallaştırmasıydı)
        // ve iki ayrı kalıcılık yolu antivirüslerin şüphelendiği bir desen; açılışta bir kez silinir.
        void SetStartup(bool on)
        {
            if (demo) return;
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue("Atmos", "\"" + WF.Application.ExecutablePath + "\" --tray");
                else if (k.GetValue("Atmos") != null) k.DeleteValue("Atmos");
            }
            // uygulamadan açılınca Görev Yöneticisi'ndeki eski "devre dışı" işareti de kalkar
            if (on) try { using (var k = Registry.CurrentUser.OpenSubKey(ApprovedKey, true)) if (k != null && k.GetValue("Atmos") != null) k.DeleteValue("Atmos"); } catch { }
        }

        // açılışta: başlangıç açıksa Run girdisi güncel exe yolunu göstersin
        void RepairStartup()
        {
            if (demo) return;
            if (!cfg.LegacyTaskRemoved)
            {
                cfg.LegacyTaskRemoved = true;
                SaveSoon();
                ThreadPool.QueueUserWorkItem(_ => StartupTask.Delete());
            }
            // canlı duvar kağıdı uygulaması: ilk açılışta Windows ile başlatma bir kez açılır (Ayarlar'dan ya da Görev Yöneticisi'nden kapatılabilir)
            if (!cfg.StartupDefaulted)
            {
                cfg.StartupDefaulted = true;
                SaveSoon();
                if (!DisabledInTaskManager())
                {
                    SetStartup(true);
                    loading = true; try { F<CheckBox>("SetStartup").IsChecked = true; } catch { } loading = false;
                    Store.Log("startup: enabled by default");
                    return;
                }
            }
            if (!IsStartupEnabled()) return;
            string exe = WF.Application.ExecutablePath;
            try { using (var k = Registry.CurrentUser.CreateSubKey(RunKey)) k.SetValue("Atmos", "\"" + exe + "\" --tray"); } catch { }
        }

        // önceki adlarla (Wallpaper3D, Ufuk) başlangıç kaydı varsa Atmos'a taşı
        void MigrateRunKey()
        {
            try
            {
                bool had = false;
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k == null) return;
                    foreach (var old in new[] { "Wallpaper3D", "Ufuk" })
                        if (k.GetValue(old) != null) { k.DeleteValue(old); had = true; }
                    if (had) k.SetValue("Atmos", "\"" + WF.Application.ExecutablePath + "\" --tray");
                }
                if (had) { loading = true; F<CheckBox>("SetStartup").IsChecked = true; loading = false; }
            }
            catch { }
        }

        // ================= Kaydetme =================

        public bool testPersist;
        void SaveSoon()
        {
            if (demo && !testPersist) return;     // testte yalnızca ayrı veri klasörüne (ATMOS_DATA) yazılabilir
            if (saveTimer == null)
            {
                saveTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
                saveTimer.Tick += (s, e) => { saveTimer.Stop(); SaveNow(); };
            }
            if ((DateTime.Now - lastSave).TotalSeconds > 5) { SaveNow(); return; }
            saveTimer.Stop();
            saveTimer.Start();
        }

        void SaveNow() { if (!demo || testPersist) { Store.Save(cfg); lastSave = DateTime.Now; } }

        // ================= Test kancaları =================

        public void ShowPage(string nav) { var rb = F<RadioButton>(nav); if (rb != null) rb.IsChecked = true; }
        public void TestFetch(string key) { if (Source.Find(key) != null) EnqueueFetch(key, 2, true, false); }
        public void TestWatch(string dir) { Watch(dir, true); }
        public void TestLanguage(string code) { Loc.Set(code); Relocalize(); }
        public void TestTheme(string mode) { cfg.Theme = mode; ApplyTheme(); }
        public void TestFx(string spec)
        {
            foreach (var part in spec.Split(','))
            {
                var kv = part.Split('=');
                if (kv.Length < 2) continue;
                float v = float.Parse(kv[1], System.Globalization.CultureInfo.InvariantCulture);
                switch (kv[0])
                {
                    case "kb": cfg.Fx.KenBurns = (int)v; break;
                    case "cam": cfg.Fx.Camera = (int)v; break;
                    case "dof": cfg.Fx.Dof = (int)v; break;
                }
            }
            BuildDynamic();
            pvDirty = true;
        }
        public void TestOnboarding() { ShowOnboarding(); }
        // sec. saniyede pencereyi gizler (tepsiye inmiş gibi), 3 sn sonra yeniden gösterir; bellek kullanımını günlüğe yazar
        public void TestHideShow(int sec)
        {
            Func<string> mem = () => { using (var p = Process.GetCurrentProcess()) return (p.PrivateMemorySize64 >> 20) + " MB private, " + (p.WorkingSet64 >> 20) + " MB ws, " + (GC.GetTotalMemory(false) >> 20) + " MB managed, thumbs " + items.Count(i => i.Thumb != null); };
            int step = 0;
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(sec) };
            t.Tick += (s, e) =>
            {
                if (step == 0) { Store.Log("test: before hide: " + mem()); win.Hide(); t.Interval = TimeSpan.FromSeconds(3); }
                else if (step == 1) { Store.Log("test: hidden: " + mem()); win.Show(); }
                else { t.Stop(); Store.Log("test: shown again: " + mem()); }
                step++;
            };
            t.Start();
        }
        public void TestSize(int w, int h) { win.Width = w; win.Height = h; }
        public void TestFit() { win.UpdateLayout(); FitToScreen(); var h = new WindowInteropHelper(win).Handle; W32.RECT r; W32.GetWindowRect(h, out r); Store.Log("test: window " + r.Left + "," + r.Top + " " + (r.Right - r.Left) + "x" + (r.Bottom - r.Top) + " work " + WF.Screen.FromHandle(h).WorkingArea); }
        public void TestTopic(string key) { var vm = topics.FirstOrDefault(t => t.Key == key); if (vm != null) { F<RadioButton>("NavDiscover").IsChecked = true; OpenTopic(vm); } }
        // önizlemeyi belirli bir görsel ve sabit fare konumuyla çizdirmek için
        public void TestSelect(string part)
        {
            var it = items.FirstOrDefault(i => i.Path.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0);
            if (it != null) ShowInStudio(it, "all");
        }
        float[] testMouse;
        public void TestMouse(float x, float y) { testMouse = new[] { x, y }; pvDirty = true; }
        public void TestCaption(int pos) { cfg.CaptionOn = pos > 0; if (pos > 0) cfg.CaptionPos = pos; pvPath = null; SetPreviewImage(Selected); }
        public void TestToast(string t) { Toast(t, Loc.T("t.undo"), () => { }); }
        public string TestState() { var s = Selected; var g = F<ListBox>("TopicGallery").SelectedItem as Item; return string.Format(" studioSel={0} studioPreview={1} galSel={2} libSel={3} status={4}", s == null ? "-" : Path.GetFileName(s.Path), s != null && s.Preview, g == null ? "-" : Path.GetFileName(g.Path), F<ListBox>("LibList").SelectedItem == s && s != null, s == null ? "" : s.Status) + TestFreshState(); }
    }
}
