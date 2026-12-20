using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;   // MD5 (önbellek anahtarı)
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Media;

namespace Wallpaper3D
{
    // Kitaplıktaki bir fotoğraf (kalıcı alanlar + arayüz için bildirimli özellikler)
    class Item : INotifyPropertyChanged
    {
        public string Path;
        public int Strength = 50;       // paralaks gücü 0..100
        public int Focus = 50;          // sabit kalan derinlik 0 (uzak) .. 100 (yakın)
        public bool Hd;                 // yapay zeka ile büyütülmüş sürümü kullan
        public bool Favorite;
        public int Monitor = -1;        // -1: tüm monitörler
        public string Source;           // null: kullanıcının kendi fotoğrafı
        public string Title, Credit, License, PageUrl;
        public long AddedTicks;
        public bool New;                // kaynaktan yeni geldi, henüz bakılmadı
        public bool Preview;            // yalnızca küçük önizleme indirildi; seçilince tam boyu indirilir
        public bool Shown;              // en az bir kez duvar kağıdı oldu (otomatik değişim yalnızca hiç gösterilmemiş indirmeleri sıradaki yapar)

        public event PropertyChangedEventHandler PropertyChanged;

        public void Changed(params string[] names)
        {
            var h = PropertyChanged;
            if (h == null) return;
            foreach (var n in names) h(this, new PropertyChangedEventArgs(n));
        }

        ImageSource thumb;
        string badge;
        bool isCurrent;
        internal VisualTags Tags;
        internal string ThumbPath;      // küçük resmin üretildiği dosya (önizleme tam boya dönünce yenilenir); kaydedilmez

        [ScriptIgnore] public ImageSource Thumb { get { return thumb; } set { if (thumb == value) return; thumb = value; Changed("Thumb"); } }
        // kısa durum rozeti ("Katmanlar…", "HD %40"); null ise HD rozeti gösterilir
        [ScriptIgnore] public string Status { get { return badge; } set { if (badge == value) return; badge = value; Changed("Status", "Badge", "BadgeVisibility"); } }
        [ScriptIgnore] public bool IsCurrent { get { return isCurrent; } set { if (isCurrent == value) return; isCurrent = value; Changed("IsCurrent", "CurrentVisibility"); } }
        [ScriptIgnore] public string DisplayTitle { get { return string.IsNullOrEmpty(Title) ? System.IO.Path.GetFileNameWithoutExtension(Path) : Title; } }
        [ScriptIgnore] public string SourceName { get { return Source == null ? Loc.T("sub.mine") : Wallpaper3D.Source.DisplayName(Source); } }
        [ScriptIgnore] public string Subtitle { get { return !string.IsNullOrEmpty(Credit) && Source != null ? Credit : SourceName; } }
        [ScriptIgnore] public string Badge { get { return !string.IsNullOrEmpty(badge) ? badge : Preview ? Loc.T("b.preview") : New ? Loc.T("b.new") : (Hd ? "HD" : ""); } }
        // küçük resimdeki kaynak etiketi (kendi fotoğraflarında yok)
        [ScriptIgnore] public string SourceShort { get { if (Source == null) return ""; string n = SourceName; int p = n.IndexOfAny(new[] { ' ', '·', '/' }); return p > 0 && p <= 10 ? n.Substring(0, p) : n.Length > 10 ? n.Substring(0, 10) : n; } }
        [ScriptIgnore] public Visibility SourceVisibility { get { return Source == null ? Visibility.Collapsed : Visibility.Visible; } }
        [ScriptIgnore] public string Info { get { return string.Join("\n", new[] { DisplayTitle, Credit, Source == null ? null : SourceName + (string.IsNullOrEmpty(License) ? "" : " · " + License) }.Where(x => !string.IsNullOrEmpty(x)).Distinct()); } }
        [ScriptIgnore] public Visibility BadgeVisibility { get { return string.IsNullOrEmpty(Badge) ? Visibility.Collapsed : Visibility.Visible; } }
        [ScriptIgnore] public Visibility CurrentVisibility { get { return isCurrent ? Visibility.Visible : Visibility.Collapsed; } }
        [ScriptIgnore] public Visibility FavVisibility { get { return Favorite ? Visibility.Visible : Visibility.Collapsed; } }
        [ScriptIgnore] public string Group { get { return Source == null ? "" : Wallpaper3D.Source.GroupOf(Source); } }
        // masaüstü yazısının küçük harfli üçüncü satırı: lisans (CC BY'de atfın parçası; CC0/kamu malında bilgi)
        [ScriptIgnore] public string CaptionMeta { get { return Source == null ? "" : (License ?? ""); } }
        // masaüstü yazısında gösterilecek ikinci satır: eser sahibi + (atıf gerekiyorsa) lisans
        [ScriptIgnore] public string CaptionLine
        {
            get
            {
                if (Source == null) return "";
                var s = Wallpaper3D.Source.Find(Source);
                string lic = s != null && s.NeedsCredit && !string.IsNullOrEmpty(License) ? License : null;
                return string.Join(" · ", new[] { Credit, lic }.Where(x => !string.IsNullOrEmpty(x)));
            }
        }
    }

    class AppSettings
    {
        public int Version = 6;
        public string Language = "auto";
        public string NotifyLevel = "all";       // all, important, off
        public bool NotifyTray = true, NotifyFetch = true;
        public bool CaptionOn = true;            // masaüstünde eser adı + sahibi
        public int CaptionPos = 2;               // 1 sol üst, 2 sağ üst, 3 sol alt, 4 sağ alt
        public int CaptionSize = 1;              // 0 küçük, 1 orta, 2 büyük
        public bool CaptionMine;                 // kendi fotoğraflarında da dosya adını yaz
        public string LibFilter = "all";         // all, mine, downloads, fav, history
        public string Theme = "system";         // system, light, dark
        public bool OnboardingDone;
        public bool TrayHintShown;               // "Atmos arka planda çalışıyor" bildirimi bir kez gösterildi
        public bool PreviewsSeeded;              // Keşfet ilk açıldığında her konudan 1 kapak önizlemesi bir kez indirildi
        public bool StartupDefaulted;            // "Windows ile başlat" ilk açılışta bir kez açıldı (sonra kullanıcının seçimi geçerli)
        public bool LegacyTaskRemoved;           // 1.0 öncesi denemelerden kalan "Atmos" zamanlanmış görevi silindi
        public bool CheckUpdates = true;         // günde bir kez sitedeki version.json okunur
        public bool AutoUpdate = true;           // yeni sürümün küçük güncelleme paketi kendiliğinden kurulur
        public long LastUpdateCheckTicks;

        // ---- otomatik değişim (tek yerden: "Otomatik" sekmesi) ----
        public bool AutoRotate = true, Shuffle = true, PerMonitor;
        public int IntervalMin = 30;
        public long NextChange;                  // sıradaki otomatik değişimin zamanı (DateTime.Ticks, yerel saat); 0: kurulmadı
        public string AutoSource = "library";   // topics: seçilen konulardan yeni görseller; library: kitaplıktan
        public string LibraryScope = "all";     // all, fav, mine, downloads
        public List<string> AutoTopics = new List<string>();
        public int AutoFetchIndex;              // konu kipinde sıradaki yeni görselin konusu (karışık sıra kapalıyken)
        public bool NightOn;                    // gece saatlerinde başka bir havuz
        public int NightStart = 22, NightEnd = 7;
        public string NightScope = "space";     // space (Gece ve uzay konuları), fav, all, mine
        public List<string> Banned = new List<string>();   // "bunu gösterme": bir daha indirilmeyecek dosya adları

        public bool LiveOn;
        public int Fps = 0;                     // 0 otomatik, 30, 60
        public string Quality = "auto";         // auto, high, balanced, low
        public bool LayerMode = true;          // katmanlı derinlik (LaMa modeli paketle gelir); kullanıcı Ayarlar'dan kapatabilir
        public int AutoLevel = 1;                // otomatik kipte en son ölçülen çizim düzeyi (bkz. LiveWallpaper.AutoLevel)
        public bool PauseBattery = true, PauseFull = true, StaticSync = true, AutoEnhance = true, Invert;
        public double DiskGb = 3;
        public List<string> Folders = new List<string>();
        public FxSettings Fx = new FxSettings();
        public List<string> History = new List<string>();
        public List<string> Current = new List<string>();   // monitör başına geçerli fotoğraf yolu
        public List<Item> Items = new List<Item>();
    }

    // Dosya yolları, kalıcılık, günlük ve eski sürümlerden taşıma
    static class Store
    {
        static readonly string AppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        // ATMOS_DATA ortam değişkeni: testler için ayrı veri klasörü
        public static readonly string DataDir = Environment.GetEnvironmentVariable("ATMOS_DATA") ?? System.IO.Path.Combine(AppData, "Atmos");
        public static readonly string DepthDir = System.IO.Path.Combine(DataDir, "depth");
        public static readonly string HdDir = System.IO.Path.Combine(DataDir, "hd");
        public static readonly string ThumbDir = System.IO.Path.Combine(DataDir, "thumbs");
        public static readonly string DownloadDir = System.IO.Path.Combine(DataDir, "downloads");
        public static readonly string PreviewDir = System.IO.Path.Combine(DownloadDir, "_previews");
        public static readonly string TmpDir = System.IO.Path.Combine(DataDir, "tmp");
        static readonly string SettingsFile = System.IO.Path.Combine(DataDir, "atmos.json");
        static readonly string LogFile = System.IO.Path.Combine(DataDir, "atmos.log");
        static bool Isolated { get { return Environment.GetEnvironmentVariable("ATMOS_DATA") != null; } }

        static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; }

        public static void EnsureDirs()
        {
            foreach (var d in new[] { DataDir, DepthDir, HdDir, ThumbDir, DownloadDir, TmpDir }) Directory.CreateDirectory(d);
        }

        static readonly object logLock = new object();

        // Kısa tanı günlüğü (1 MB'ı geçince yenisine başlar)
        static readonly string homeDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        public static void Log(string msg)
        {
            try
            {
                // gizlilik: yol içindeki kullanıcı profili klasörü (kullanıcı adı) günlüğe yazılmaz
                if (homeDir.Length > 3 && msg != null && msg.IndexOf(homeDir, StringComparison.OrdinalIgnoreCase) >= 0)
                    msg = System.Text.RegularExpressions.Regex.Replace(msg, System.Text.RegularExpressions.Regex.Escape(homeDir), "~",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                lock (logLock)
                {
                    Directory.CreateDirectory(DataDir);
                    var fi = new FileInfo(LogFile);
                    if (fi.Exists && fi.Length > 1024 * 1024) { File.Copy(LogFile, LogFile + ".old", true); File.Delete(LogFile); }
                    File.AppendAllText(LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + msg + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }

        public static AppSettings Load()
        {
            EnsureDirs();
            AppSettings s = null;
            Dictionary<string, object> raw = null;
            string bak = SettingsFile + ".bak", stamp = "." + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            bool hadFile = File.Exists(SettingsFile), hadBak = File.Exists(bak);
            if (hadFile)
            {
                // olağan dışı büyük ayar dosyası okunmaz (bozuk ya da kötü amaçlı); bozuk dosya gibi kenara alınır
                bool tooLarge = new FileInfo(SettingsFile).Length > 64L * 1024 * 1024;
                if (!tooLarge) s = TryRead(SettingsFile, out raw);
                if (s == null)
                {
                    try { if (tooLarge) File.Move(SettingsFile, SettingsFile + stamp + ".toolarge"); else File.Copy(SettingsFile, SettingsFile + stamp + ".bad", true); } catch { }
                    Log(tooLarge ? "atmos.json too large; falling back to the backup" : "atmos.json unreadable; falling back to the backup");
                }
            }
            // ana dosya okunamadıysa ya da kaydetme yarıda kaldıysa (ana dosya yok, yedek var): son sağlam kopya
            if (s == null && hadBak)
            {
                s = TryRead(bak, out raw);
                if (s != null && !hadFile) Log("atmos.json missing; restored from backup");
            }
            // hiç ayar yoksa: önceki adlarla (Ufuk, Wallpaper3D) kurulmuş sürümden taşı
            if (s == null && !Isolated && !hadFile && !hadBak) s = MigrateFromUfuk() ?? MigrateFromWallpaper3D();
            if (s == null) s = new AppSettings();
            Normalize(s, raw);
            return s;
        }

        // test için: bir ayar dosyasını okuyup geçişten geçirir (asıl ayarlara dokunmaz)
        public static string MigrateText(string json)
        {
            Dictionary<string, object> raw;
            var s = Parse(json, out raw);
            Normalize(s, raw);
            return Json().Serialize(s);
        }

        // raw: geçiş için ham sözlük (artık sınıfta olmayan eski alanlar oradan okunur). Yalnızca eski sürümün dosyasında
        // gerekir; güncel dosyada ikinci kez ayrıştırılmaz (büyük kitaplıkta açılış süresinin yarısıydı).
        static AppSettings Parse(string json, out Dictionary<string, object> raw)
        {
            var s = Json().Deserialize<AppSettings>(json);
            raw = s != null && s.Version < 5 ? Json().DeserializeObject(json) as Dictionary<string, object> : null;
            return s;
        }

        static void Normalize(AppSettings s, Dictionary<string, object> raw)
        {
            if (s.Fx == null) s.Fx = new FxSettings();
            if (s.Fx.Atmosphere < 0 || s.Fx.Atmosphere > 5) s.Fx.Atmosphere = 0;
            if (s.Items == null) s.Items = new List<Item>();
            if (s.Folders == null) s.Folders = new List<string>();
            if (s.History == null) s.History = new List<string>();
            if (s.Current == null) s.Current = new List<string>();
            if (s.AutoTopics == null) s.AutoTopics = new List<string>();
            if (s.Banned == null) s.Banned = new List<string>();
            // The Met kaynaklardan çıkarıldı: tam boyu artık indirilemeyecek önizlemeleri de kaldırılır (indirilmiş görseller kalır)
            s.Items.RemoveAll(i =>
            {
                if (!i.Preview || i.Path == null || !System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(i.Path), @"_met\d+\.")) return false;
                try { File.Delete(i.Path); File.Delete(i.Path + ".meta"); } catch { }
                return true;
            });
            Migrate(s, raw);
        }

        static string RawS(Dictionary<string, object> raw, string key)
        {
            object v; return raw != null && raw.TryGetValue(key, out v) && v != null ? Convert.ToString(v) : null;
        }

        static void Migrate(AppSettings s, Dictionary<string, object> raw)
        {
            int from = s.Version;
            if (from < 4)
            {
                s.LibFilter = "all";
                ScrubLog(LogFile); ScrubLog(LogFile + ".old");
            }
            if (from < 5)
            {
                // 4 -> 5: döngü tek yerde. Eski "havuz" + kaynak başına otomatik indirme -> konu listesi ya da kitaplık kapsamı
                Func<string, string> topic = k => { string n; return k != null && Wallpaper3D.Source.Renamed.TryGetValue(k, out n) ? n : k; };
                string pool = RawS(raw, "Pool") ?? "all";
                var enabled = new List<string>();
                object srcs;
                if (raw != null && raw.TryGetValue("Sources", out srcs) && srcs is System.Collections.IList)
                    foreach (var o in (System.Collections.IList)srcs)
                    {
                        var d = o as Dictionary<string, object>;
                        object en, key;
                        if (d != null && d.TryGetValue("Enabled", out en) && en is bool && (bool)en && d.TryGetValue("Key", out key))
                            enabled.Add(topic(Convert.ToString(key)));
                    }
                if (pool.StartsWith("source:")) { s.AutoSource = "topics"; enabled.Insert(0, topic(pool.Substring(7))); }
                else if (pool == "space") { s.AutoSource = "topics"; enabled.AddRange(new[] { "sky", "hubble", "webb" }); }
                else if (pool == "art") { s.AutoSource = "topics"; enabled.AddRange(new[] { "art_landscape", "art_sea" }); }
                else if (pool == "nature") { s.AutoSource = "topics"; enabled.AddRange(new[] { "landscapes", "mountains", "lakes" }); }
                else { s.AutoSource = "library"; s.LibraryScope = pool == "mine" || pool == "fav" || pool == "downloads" ? pool : "all"; }
                s.AutoTopics = enabled.Where(k => Wallpaper3D.Source.Find(k) != null).Distinct().ToList();
                string np = RawS(raw, "NightPool") ?? "space";
                s.NightScope = np == "fav" || np == "all" || np == "mine" ? np : "space";
                // indirilmiş görsellerin eski kaynak anahtarlarını yeni konulara taşı
                foreach (var it in s.Items) if (it.Source != null) it.Source = topic(it.Source);
                Log("settings migrated to v5: auto=" + s.AutoSource + " topics=" + string.Join(",", s.AutoTopics) + " scope=" + s.LibraryScope);
            }
            // 1.1: döngü seçimi yalnızca konulardan oluşur. Eski "kaynak" seçimleri ("p:met") o kurumun konularına açılır;
            // "önceki sürümden" seçimi düşer (o görseller kitaplıkta kalır).
            s.AutoTopics = s.AutoTopics.SelectMany(k => k != null && k.StartsWith("p:") ? Provider.TopicsOf(k.Substring(2)) : new[] { k })
                .Where(k => Wallpaper3D.Source.Find(k) != null).Distinct().ToList();
            if (s.AutoSource != "topics" && s.AutoSource != "library") s.AutoSource = "library";
            if (s.AutoSource == "topics" && s.AutoTopics.Count == 0) s.AutoSource = "library";
            if (s.NotifyLevel != "all" && s.NotifyLevel != "important" && s.NotifyLevel != "off") s.NotifyLevel = "all";
            s.CaptionPos = Math.Max(1, Math.Min(4, s.CaptionPos));
            s.CaptionSize = Math.Max(0, Math.Min(2, s.CaptionSize));
            if (s.Banned.Count > 5000) s.Banned.RemoveRange(0, s.Banned.Count - 5000);
            // 5 -> 6: otomatik değişim artık her seferinde yeni görsel indirir. Önceden indirilenler "gösterilmiş" sayılır;
            // yoksa yeni sistem ilk günlerde onları yeniymiş gibi sırayla gösterirdi.
            if (from < 6) foreach (var it in s.Items) if (it.Source != null) it.Shown = true;
            // 6: yeni konular eklendi; Keşfet'te kapakları boş kalmasın diye önizlemeler bir kez daha (yalnızca eksik konular için) indirilir
            if (from < 6) s.PreviewsSeeded = false;
            // eski sürümlerde "arka planda çalışıyor" bildirimi her açılışta bir kez çıkıyordu: mevcut kullanıcı onu zaten gördü
            if (from < 6 && (s.OnboardingDone || s.Items.Count > 0)) s.TrayHintShown = true;
            s.Version = 6;
        }

        // eski sürümler "örtülme" satırlarına pencere başlıklarını yazıyordu: gizlilik için başlıkları sil
        static void ScrubLog(string file)
        {
            try
            {
                if (!File.Exists(file)) return;
                lock (logLock)
                {
                    var lines = File.ReadAllLines(file, Encoding.UTF8)
                        .Select(l => l.Contains("covered by:") ? System.Text.RegularExpressions.Regex.Replace(l, " '[^']*'", "") : l).ToArray();
                    File.WriteAllLines(file, lines, Encoding.UTF8);
                }
            }
            catch { }
        }

        static AppSettings TryRead(string file, out Dictionary<string, object> raw)
        {
            raw = null;
            try { return File.Exists(file) ? Parse(File.ReadAllText(file, Encoding.UTF8), out raw) : null; }
            catch { return null; }
        }

        // Atomik yazma + son sağlam kopyanın yedeği
        public static void Save(AppSettings s)
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                string tmp = SettingsFile + ".tmp";
                File.WriteAllText(tmp, Json().Serialize(s), Encoding.UTF8);
                if (File.Exists(SettingsFile))
                {
                    // tek adımda değiştir (eski dosya .bak olur): arada ana dosyanın hiç olmadığı bir an kalmaz
                    try { File.Replace(tmp, SettingsFile, SettingsFile + ".bak", true); return; }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    File.Copy(SettingsFile, SettingsFile + ".bak", true);
                    File.Delete(SettingsFile);
                }
                File.Move(tmp, SettingsFile);
            }
            catch (Exception ex) { Log("ayarlar kaydedilemedi: " + ex.Message); }
        }

        // yol + değişiklik zamanı -> önbellek anahtarı (özet hesabı pahalı: sonuç akılda tutulur)
        static readonly Dictionary<string, KeyValuePair<long, string>> keyCache = new Dictionary<string, KeyValuePair<long, string>>(StringComparer.OrdinalIgnoreCase);

        public static string Key(string photo)
        {
            long ticks = File.GetLastWriteTimeUtc(photo).Ticks;
            lock (keyCache)
            {
                KeyValuePair<long, string> c;
                if (keyCache.TryGetValue(photo, out c) && c.Key == ticks) return c.Value;
            }
            string raw = photo.ToLowerInvariant() + "|" + ticks;
            string key;
            using (var md5 = MD5.Create())
                key = BitConverter.ToString(md5.ComputeHash(Encoding.UTF8.GetBytes(raw))).Replace("-", "").Substring(0, 20);
            lock (keyCache) keyCache[photo] = new KeyValuePair<long, string>(ticks, key);
            return key;
        }

        // bir fotoğrafa ait tüm önbellek dosyaları (temizlik ve silme için tek liste)
        public static string[] CacheFiles(string photo)
        {
            string k = Key(photo);
            // katmanlı paralaks kapalıyken katman dosyaları listede yoktur: temizlik onları sahipsiz sayıp siler
            if (!Depth.LayersOn)
                return new[] { System.IO.Path.Combine(DepthDir, k + ".png"), DepthFile(photo), MotionFile(photo), HdFile(photo), ThumbFile(photo) };
            return new[]
            {
                System.IO.Path.Combine(DepthDir, k + ".png"), DepthFile(photo), MotionFile(photo), LayerFile(photo), BgDepthFile(photo), NoLayerFile(photo),
                HdFile(photo), ThumbFile(photo)
            };
        }

        // _g: kılavuzlu filtreli (kenarı fotoğrafa oturan) derinlik; eski derinlikler yeniden üretilir
        public static string DepthFile(string photo) { return System.IO.Path.Combine(DepthDir, Key(photo) + "_g.png"); }
        // hareket haritası (Depth.LoadMotion derinliğin yanına yazar)
        public static string MotionFile(string photo) { return System.IO.Path.Combine(DepthDir, Key(photo) + "_m.png"); }
        // katman dosyaları: 2 = iki yüzeyli yöntem (eski _L/_B/_N dosyaları tanınmaz, temizlikte silinir)
        public static string LayerFile(string photo) { return System.IO.Path.Combine(DepthDir, Key(photo) + "_L2.png"); }
        public static string BgDepthFile(string photo) { return System.IO.Path.Combine(DepthDir, Key(photo) + "_B2.png"); }
        public static string NoLayerFile(string photo) { return System.IO.Path.Combine(DepthDir, Key(photo) + "_N2"); }
        public static string HdFile(string photo) { return System.IO.Path.Combine(HdDir, Key(photo) + ".png"); }
        public static string ThumbFile(string photo) { return System.IO.Path.Combine(ThumbDir, Key(photo) + ".jpg"); }

        public static long DirSize(string dir)
        {
            // arka plan iş parçacıklarından çağrılır: klasör o an silinirse/erişilemezse süreç düşmesin
            long n = 0;
            try
            {
                if (!Directory.Exists(dir)) return 0;
                foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                    try { n += new FileInfo(f).Length; } catch { }
            }
            catch { }
            return n;
        }

        // ================= Ufuk (önceki ad) -> Atmos =================
        static AppSettings MigrateFromUfuk()
        {
            string oldDir = System.IO.Path.Combine(AppData, "Ufuk");
            string oldFile = System.IO.Path.Combine(oldDir, "ufuk.json");
            if (!File.Exists(oldFile)) return null;
            try
            {
                var raw = Json().DeserializeObject(File.ReadAllText(oldFile, Encoding.UTF8)) as Dictionary<string, object>;
                if (raw == null) return null;
                object oldFx;
                raw.TryGetValue("Fx", out oldFx);
                raw.Remove("Fx");
                foreach (var k in new[] { "Pool", "NightPool", "Fps" }) raw.Remove(k);
                var s = Json().Deserialize<AppSettings>(Json().Serialize(raw)) ?? new AppSettings();
                s.Fx = MapLegacyFx(oldFx as Dictionary<string, object>);

                string oldDownloads = System.IO.Path.Combine(oldDir, "indirilen") + "\\";
                string oldDepth = System.IO.Path.Combine(oldDir, "derinlik"), oldHd = System.IO.Path.Combine(oldDir, "hd");
                var remap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var it in s.Items)
                {
                    if (!File.Exists(it.Path)) continue;
                    string oldKey = Key(it.Path);
                    string newPath = it.Path;
                    if (it.Path.StartsWith(oldDownloads, StringComparison.OrdinalIgnoreCase))
                    {
                        newPath = System.IO.Path.Combine(DownloadDir, it.Path.Substring(oldDownloads.Length));
                        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(newPath));
                        if (!File.Exists(newPath)) File.Copy(it.Path, newPath);
                        if (File.Exists(it.Path + ".meta") && !File.Exists(newPath + ".meta")) File.Copy(it.Path + ".meta", newPath + ".meta");
                        remap[it.Path] = newPath;
                    }
                    // önbellek dosyaları yeni yolun anahtarıyla kopyalanır (yol değişince anahtar da değişir)
                    string newKey = Key(newPath);
                    CopyIf(System.IO.Path.Combine(oldDepth, oldKey + ".png"), System.IO.Path.Combine(DepthDir, newKey + ".png"));
                    CopyIf(System.IO.Path.Combine(oldHd, oldKey + ".png"), System.IO.Path.Combine(HdDir, newKey + ".png"));
                    it.Path = newPath;
                }
                Func<string, string> R = p => p != null && remap.ContainsKey(p) ? remap[p] : p;
                s.History = s.History.Select(R).ToList();
                s.Current = s.Current.Select(R).ToList();
                s.AutoSource = "library"; s.LibraryScope = "mine";
                Log("Ufuk ayarları taşındı: " + s.Items.Count + " fotoğraf, " + remap.Count + " indirme");
                return s;
            }
            catch (Exception ex) { Log("Ufuk taşıma hatası: " + ex.Message); return null; }
        }

        static void CopyIf(string from, string to)
        {
            try { if (File.Exists(from) && !File.Exists(to)) File.Copy(from, to); } catch { }
        }

        // eski efekt ayarlarını yeni modele çevir (hava, ışık ve film efektleri artık yok)
        static FxSettings MapLegacyFx(Dictionary<string, object> o)
        {
            var fx = new FxSettings();
            if (o == null) return fx;
            Func<string, double> N = k => { object v; return o.TryGetValue(k, out v) && v != null ? Convert.ToDouble(v) : 0; };
            Func<string, bool> B = k => { object v; return o.TryGetValue(k, out v) && v is bool && (bool)v; };
            object par;
            if (o.TryGetValue("Parallax", out par) && par is bool && !(bool)par) fx.Camera = 0;
            if (N("DepthBlur") > 0.01) { fx.Dof = 2; fx.DofAmount = (float)N("DepthBlur"); }
            if (B("KenBurns")) fx.KenBurns = 2;
            return fx;
        }

        // ================= Wallpaper3D (ilk sürüm) -> Atmos =================
        static AppSettings MigrateFromWallpaper3D()
        {
            string oldDir = System.IO.Path.Combine(AppData, "Wallpaper3D");
            string oldSettings = System.IO.Path.Combine(oldDir, "ayarlar.txt");
            if (!File.Exists(oldSettings)) return null;
            var s = new AppSettings();
            int current = -1;
            try
            {
                foreach (var line in File.ReadAllLines(oldSettings, Encoding.UTF8))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq), val = line.Substring(eq + 1);
                    int n;
                    switch (key)
                    {
                        case "aralik": if (int.TryParse(val, out n)) s.IntervalMin = Math.Max(1, n); break;
                        case "karisik": s.Shuffle = val == "1"; break;
                        case "otomatik": s.AutoRotate = val == "1"; break;
                        case "canli": s.LiveOn = val == "1"; break;
                        case "ters": s.Invert = val == "1"; break;
                        case "gecerli": int.TryParse(val, out current); break;
                        case "foto2":
                            var p = val.Split(new[] { '|' }, 4);
                            int st, fo;
                            if (p.Length == 4 && int.TryParse(p[0], out st) && int.TryParse(p[1], out fo))
                                s.Items.Add(new Item { Strength = st, Focus = fo, Hd = p[2] == "1", Path = p[3], AddedTicks = DateTime.Now.Ticks });
                            break;
                    }
                }
                if (current >= 0 && current < s.Items.Count) s.Current.Add(s.Items[current].Path);
                foreach (var f in Directory.GetFiles(System.IO.Path.Combine(oldDir, "derinlik"))) CopyIf(f, System.IO.Path.Combine(DepthDir, System.IO.Path.GetFileName(f)));
            }
            catch { }
            return s;
        }
    }
}
