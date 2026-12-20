using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using WF = System.Windows.Forms;

namespace Wallpaper3D
{
    // Keşfet sayfasındaki konu kutucuğu
    class TopicVM : INotifyPropertyChanged
    {
        public Source Src;
        public ImageSource cover;
        public int count;
        public bool inAuto, busy;

        public event PropertyChangedEventHandler PropertyChanged;
        public void N(params string[] names) { var h = PropertyChanged; if (h != null) foreach (var n in names) h(this, new PropertyChangedEventArgs(n)); }

        public string Key { get { return Src.Key; } }
        public string Name { get { return Src.Name; } }
        public string GroupName { get { return Src.GroupName; } }
        ImageSource illustration;
        public ImageSource Cover { get { return cover ?? (illustration ?? (illustration = TopicArt.Create(Key,Src.Group,Swatch))); } }
        public Visibility CoverVisibility { get { return Visibility.Visible; } }
        public string CountText { get { return busy ? Loc.T("src.st.busy") : count == 0 ? Loc.T("disc.none") : Loc.T("disc.count", count); } }
        public Visibility AutoVisibility { get { return inAuto ? Visibility.Visible : Visibility.Collapsed; } }
        public Brush Swatch
        {
            get
            {
                string c;
                switch (Src.Group)
                {
                    case "nature": c = "#3D5E3A"; break;
                    case "animals": c = "#6B5431"; break;
                    case "architecture": c = "#5B5550"; break;
                    case "space": c = "#27305A"; break;
                    case "transport": c = "#2F5763"; break;
                    case "art": c = "#7A4B2A"; break;
                    default: c = "#5A4A6B"; break;
                }
                // henüz görseli olmayan konu: grup renginde çapraz geçiş (düz renk yerine derinlik)
                var col = (Color)ColorConverter.ConvertFromString(c);
                var light = Color.FromRgb((byte)Math.Min(255, col.R * 1.45 + 18), (byte)Math.Min(255, col.G * 1.45 + 18), (byte)Math.Min(255, col.B * 1.45 + 18));
                var dark = Color.FromRgb((byte)(col.R * 0.55), (byte)(col.G * 0.55), (byte)(col.B * 0.55));
                var b = new LinearGradientBrush(light, dark, new Point(0, 0), new Point(1, 1)); b.Freeze(); return b;
            }
        }
        // Otomatik sekmesindeki seçim (döngüde mi)
        public static Func<string, bool> IsPicked;
        public static Action<string, bool> SetPicked;
        public bool Picked { get { return IsPicked != null && IsPicked(Key); } set { if (SetPicked != null) SetPicked(Key, value); } }
        public void Refresh() { N("Name", "GroupName", "Cover", "CoverVisibility", "CountText", "AutoVisibility", "Picked"); }
    }

    partial class AtmosApp
    {
        readonly ObservableCollection<TopicVM> topics = new ObservableCollection<TopicVM>();
        readonly ObservableCollection<Item> topicGallery = new ObservableCollection<Item>();
        string topicGroup = "all";
        TopicVM curTopic;

        // ================= Keşfet =================

        void WireDiscover()
        {
            foreach (var src in Source.All) topics.Add(new TopicVM { Src = src });
            F<StackPanel>("TopicSections").AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((s, e) =>
            {
                var b = e.OriginalSource as FrameworkElement;
                var vm = b == null ? null : b.DataContext as TopicVM;
                if (vm != null) OpenTopic(vm);
            }));
            var search = F<TextBox>("TopicSearch");
            search.TextChanged += (s, e) =>
            {
                F<TextBlock>("TopicSearchHint").Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                Debounce("topic search", 180, BuildTopicSections);
            };
            F<Button>("BtnTopicBack").Click += (s, e) => CloseTopic();
            F<Button>("BtnTopicFetch").Click += (s, e) => { if (curTopic != null) EnqueueFetch(curTopic.Key, 6, true, false, false, true); };
            // konu sayfasından doğrudan otomatik değişime ekle / çıkar (ayrı sekmeye gitmeden)
            F<Button>("BtnTopicAuto").Click += (s, e) => { if (curTopic != null) SetAutoTopics(new[] { curTopic.Key }, !(cfg.AutoSource == "topics" && cfg.AutoTopics.Contains(curTopic.Key))); };
            var gal = F<ListBox>("TopicGallery");
            gal.ItemsSource = topicGallery;
            gal.MouseDoubleClick += (s, e) => { var it = gal.SelectedItem as Item; if (it != null) ApplyItem(it, it.Monitor, true); };
            gal.SelectionChanged += (s, e) => { var it = gal.SelectedItem as Item; if (it != null) SelectEverywhere(it); else UpdateTopicActions(); };
            F<Button>("BtnTopicApply").Click += (s, e) => { var it = gal.SelectedItem as Item; if (it != null) ApplyItem(it, it.Monitor, true); };
            F<Button>("BtnTopicStudio").Click += (s, e) => ShowInStudio(gal.SelectedItem as Item, null);
            F<MenuItem>("TopMenuApply").Click += (s, e) => { var it = gal.SelectedItem as Item; if (it != null) ApplyItem(it, it.Monitor, true); };
            F<MenuItem>("TopMenuStudio").Click += (s, e) => ShowInStudio(gal.SelectedItem as Item, null);
            F<MenuItem>("TopMenuFav").Click += (s, e) => ToggleFavorite(gal.SelectedItem as Item);
            F<MenuItem>("TopMenuSave").Click += (s, e) => SaveCopy(gal.SelectedItem as Item);
            F<MenuItem>("TopMenuOpen").Click += (s, e) => OpenSourcePage(gal.SelectedItem as Item);
            F<MenuItem>("TopMenuBan").Click += (s, e) => Ban(gal.SelectedItem as Item);
            WireAutoPicker();
            BuildTopicUi();
        }

        // dile bağlı konu arayüzü (grup çipleri, bölüm başlıkları, konu seçicileri)
        void BuildTopicUi()
        {
            bool was = loading; loading = true;
            var labels = new[] { Loc.T("group.all") }.Concat(Source.ChipGroups.Select(g => Loc.T("group." + g))).ToArray();
            var values = new object[] { "all" }.Concat(Source.ChipGroups.Cast<object>()).ToArray();
            Chips("TopicGroups", labels, values, topicGroup, v => { topicGroup = (string)v; BuildTopicSections(); });
            loading = was;
            foreach (var t in topics) t.Refresh();
            BuildTopicSections();
            BuildAutoPicker();
            if (F<Border>("Onboarding").Visibility == Visibility.Visible) BuildTopicPicker(F<StackPanel>("ObTopics"), obTopics, UpdateObStart);
            if (curTopic != null) OpenTopic(curTopic);
        }

        bool TopicVisible(TopicVM vm)
        {
            if (topicGroup != "all" && vm.Src.Group != topicGroup) return false;
            string q = F<TextBox>("TopicSearch").Text.Trim();
            return q.Length == 0 || vm.Name.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0 || vm.GroupName.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        // bölüm başlığı: grup adı + sayı (countText), sağda isteğe bağlı bağlantı; chevron verilirse başlık açılıp kapanır
        DockPanel SectionHeader(string group, string countText, FrameworkElement right, bool first, TextBlock chevron = null)
        {
            var dp = new DockPanel { Margin = new Thickness(0, first ? 0 : 14, 12, 10), Background = Brushes.Transparent };
            if (right != null) { DockPanel.SetDock(right, Dock.Right); right.VerticalAlignment = VerticalAlignment.Center; dp.Children.Add(right); }
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            if (chevron != null) { dp.Cursor = System.Windows.Input.Cursors.Hand; sp.Children.Add(chevron); }
            sp.Children.Add(new TextBlock { Text = Loc.T("group." + group), Style = (Style)win.FindResource("Section"), VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = countText, Style = (Style)win.FindResource("Overline"), Margin = new Thickness(8, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center, Tag = "count" });
            dp.Children.Add(sp);
            return dp;
        }

        // alt grup başlığı (ağacın orta katı): küçük, soluk
        DockPanel SubHeader(string sub, FrameworkElement right)
        {
            var dp = new DockPanel { Margin = new Thickness(0, 4, 12, 6) };
            if (right != null) { DockPanel.SetDock(right, Dock.Right); right.VerticalAlignment = VerticalAlignment.Center; dp.Children.Add(right); }
            var tb = new TextBlock { Text = Loc.T("sub." + sub), Style = (Style)win.FindResource("Label"), VerticalAlignment = VerticalAlignment.Center };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "SubInk");
            dp.Children.Add(tb);
            return dp;
        }

        // Keşfet: grup → alt grup → konu (çip ve arama süzer). Kapaklar değişince yeniden kurulmaz; bağlamalar günceller.
        void BuildTopicSections()
        {
            var host = F<StackPanel>("TopicSections");
            host.Children.Clear();
            var tileStyle = (Style)win.FindResource("TopicTileBtn");
            int shown = 0;
            foreach (var g in Source.Groups)
            {
                var list = topics.Where(t => t.Src.Group == g && TopicVisible(t)).ToList();
                if (list.Count == 0) continue;
                host.Children.Add(SectionHeader(g, list.Count.ToString(), null, shown == 0));
                foreach (var sub in Source.SubsOf(g))
                {
                    var part = list.Where(t => t.Src.Sub == sub).ToList();
                    if (part.Count == 0) continue;
                    if (sub != null) host.Children.Add(SubHeader(sub, null));
                    var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, sub != null ? 4 : 0) };
                    foreach (var t in part) {
                        var card = new Button {Style = tileStyle, DataContext = t, ToolTip=t.Name};
                        wrap.Children.Add(card);
                    }
                    bool hero = g == "featured";
                    wrap.SizeChanged += (sender, args) => {
                        double room = wrap.ActualWidth;
                        if (room < 1) return;
                        int count = Math.Min(part.Count, Math.Max(1, (int)(room/226)));
                        double width = Math.Floor(room/count)-12;
                        foreach (Button card in wrap.Children) {
                            card.Width = Math.Max(1,width);
                            card.Height = hero ? Math.Min(232,Math.Max(148,room*.173)) : Math.Min(198,Math.Max(124,width*.56));
                        }
                    };
                    host.Children.Add(wrap);
                }
                shown += list.Count;
            }
            F<FrameworkElement>("TopicNoMatch").Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // küçük resimler arka planda yüklenir: gelen her küçük resimden sonra kapaklar toplu (en çok 2 kez/sn) güncellenir
        System.Windows.Threading.DispatcherTimer coverTimer;
        void CoversSoon()
        {
            if (F<FrameworkElement>("PageDiscover").Visibility != Visibility.Visible && F<FrameworkElement>("PageAuto").Visibility != Visibility.Visible) return;
            if (coverTimer == null) { coverTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) }; coverTimer.Tick += (s, e) => { coverTimer.Stop(); RefreshTopicTiles(); }; }
            if (!coverTimer.IsEnabled) coverTimer.Start();
        }

        // kutucuk kapağı: o konudan indirilen en yeni görselin küçük resmi (yoksa grup rengi)
        void RefreshTopicTiles()
        {
            var bySource = items.Where(i => i.Source != null).GroupBy(i => i.Source).ToDictionary(g => g.Key, g => g.OrderByDescending(i => i.AddedTicks).ToList());
            foreach (var t in topics)
            {
                List<Item> list;
                bySource.TryGetValue(t.Key, out list);
                t.count = list == null ? 0 : list.Count;
                t.cover = list == null ? null : list.Select(i => i.Thumb).FirstOrDefault(x => x != null);
                t.inAuto = cfg.AutoSource == "topics" && cfg.AutoTopics.Contains(t.Key);
                t.Refresh();
            }
        }

        void OpenTopic(TopicVM vm)
        {
            curTopic = vm;
            F<FrameworkElement>("TopicBrowse").Visibility = Visibility.Collapsed;
            F<FrameworkElement>("TopicDetail").Visibility = Visibility.Visible;
            F<TextBlock>("TopicName").Text = vm.Name;
            F<TextBlock>("TopicGroup").Text = vm.GroupName;
            // görsellerin geldiği kurum ve lisansı burada yazar (ayrı bir "kaynaklar" ekranı yok)
            F<TextBlock>("TopicMeta").Text = vm.Src.Provider + "  ·  " + Loc.T("lic", vm.Src.LicenseText) + " · " + Loc.T(vm.Src.NeedsCredit ? "lic.credit" : "lic.free");
            UpdateTopicStatus();
            RefreshTopicGallery();
            // konu açılınca galeri boş kalmasın: birkaç küçük önizleme (yalnızca bu konu, yalnızca eksikse)
            int have = items.Count(i => i.Source == vm.Key);
            if (have < 4 && vm.Key != fetchingKey && !fetchQueue.Any(q => q.Key == vm.Key) && CanRetry(vm.Key)) EnqueueFetch(vm.Key, 4 - have, false, false, true, true);
        }

        void UpdateTopicStatus()
        {
            if (curTopic == null) return;
            bool inAuto = cfg.AutoSource == "topics" && cfg.AutoTopics.Contains(curTopic.Key);
            F<TextBlock>("TopicStatus").Text = curTopic.busy ? Loc.T("src.st.busy") : inAuto ? Loc.T("disc.inauto") : Loc.T("disc.notauto");
            F<Button>("BtnTopicFetch").IsEnabled = !curTopic.busy;
            F<Button>("BtnTopicAuto").Content = Loc.T(inAuto ? "disc.autoremove" : "disc.autoadd");
        }

        void CloseTopic()
        {
            curTopic = null;
            F<FrameworkElement>("TopicDetail").Visibility = Visibility.Collapsed;
            F<FrameworkElement>("TopicBrowse").Visibility = Visibility.Visible;
            RefreshTopicTiles();
        }

        void RefreshTopicGallery()
        {
            if (curTopic == null) return;
            var sel = F<ListBox>("TopicGallery").SelectedItem as Item;
            topicGallery.Clear();
            foreach (var it in items.Where(i => i.Source == curTopic.Key).OrderByDescending(i => i.AddedTicks)) topicGallery.Add(it);
            if (sel != null && topicGallery.Contains(sel)) F<ListBox>("TopicGallery").SelectedItem = sel;
            F<TextBlock>("TopicEmpty").Visibility = topicGallery.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateTopicActions();
        }

        // ================= İndirme kuyruğu (tek seferde bir istek; Commons hız sınırına saygı) =================

        // Fresh: otomatik değişimin "sıradaki yeni görsel" indirmesi
        class FetchReq { public string Key; public int Count; public bool User, Apply, Quiet, Preview, Fresh; }
        FetchReq fetchingReq;            // şu an süren istek
        // arka plan denemelerinin zamanı: görsel gelmeyen konu (çevrimdışı, sunucu yoğun) her dakika yeniden istenmesin
        readonly Dictionary<string, DateTime> lastTry = new Dictionary<string, DateTime>();
        bool testFetch;
        bool CanRetry(string key) { DateTime t; return !lastTry.TryGetValue(key, out t) || DateTime.Now - t > TimeSpan.FromMinutes(30); }
        readonly List<FetchReq> fetchQueue = new List<FetchReq>();   // kullanıcının istekleri öne alınır
        bool fetching;
        string fetchingKey;              // şu an indirilen konu (aynı konu ikinci kez kuyruğa girmesin)

        // preview: yalnızca küçük önizleme (az veri)
        void EnqueueFetch(string key, int count, bool user, bool apply, bool quiet = false, bool preview = false, bool fresh = false)
        {
            var src = Source.Find(key);
            if (src == null || demo && !user && !testFetch) return;
            var queued = fetchQueue.FirstOrDefault(r => r.Key == key);
            if (queued != null)
            {
                queued.Fresh |= fresh;
                if (fresh) queued.Preview = false;   // otomatik değişim tam boy ister
                // kuyruktaki sessiz istek, kullanıcının ya da "ilk görseli uygula" isteğine yükseltilip öne alınır
                if ((user && !queued.User) || (apply && !queued.Apply))
                {
                    fetchQueue.Remove(queued);
                    queued.User |= user; queued.Apply |= apply; queued.Quiet &= quiet; queued.Preview &= preview && !apply; queued.Count = Math.Max(queued.Count, count);
                    fetchQueue.Insert(0, queued);
                }
                else if (user) Toast(Loc.T("t.queuedfetch", src.Name));
                return;
            }
            var req = new FetchReq { Key = key, Count = count, User = user, Apply = apply, Quiet = quiet, Preview = preview && !apply && !fresh, Fresh = fresh };
            if (user || apply) fetchQueue.Insert(fetchQueue.TakeWhile(q => q.User || q.Apply).Count(), req); else fetchQueue.Add(req);
            var vm = topics.FirstOrDefault(t => t.Key == key);
            if (vm != null) { vm.busy = true; vm.Refresh(); }
            UpdateTopicStatus();
            PumpFetch();
        }

        void PumpFetch()
        {
            if (fetching || fetchQueue.Count == 0) return;
            fetching = true;
            var r = fetchQueue[0]; fetchQueue.RemoveAt(0); fetchingKey = r.Key; fetchingReq = r;
            var src = Source.Find(r.Key);
            var need = NeededSize();
            string dir = Path.Combine(Store.DownloadDir, r.Key);
            var banned = new HashSet<string>(cfg.Banned, StringComparer.OrdinalIgnoreCase);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<string> files = null; string error = null; bool limited = false;
                try { files = Fetcher.Fetch(src, net, r.Count, dir, need, m => Store.Log(r.Key + ": " + m), banned.Contains, r.Preview ? Path.Combine(Store.PreviewDir, r.Key) : null); }
                catch (RateLimitedException ex) { limited = true; Store.Log(r.Key + ": rate limited, retry in " + ex.RetryAfterSec + " s"); }
                catch (Exception ex) { error = ex.Message; Store.Log("fetch " + r.Key + " failed: " + ex.Message); }
                win.Dispatcher.BeginInvoke(new Action(() => OnFetched(r, src, files, error, limited)));
            });
        }

        void OnFetched(FetchReq r, Source src, List<string> files, string error, bool limited)
        {
            fetching = false; fetchingKey = null; fetchingReq = null;
            var vm = topics.FirstOrDefault(t => t.Key == r.Key);
            if (vm != null && !fetchQueue.Any(q => q.Key == r.Key)) vm.busy = false;
            int got = 0;
            try
            {
            if (limited) { if (r.User) Toast(Loc.T("t.serverbusy", src.Name)); }
            else if (error != null) { if (r.User) Warn(Loc.T("t.fetchfail", src.Name)); }
            else
            {
                var added = AddFiles(files, f =>
                {
                    var meta = Fetcher.ReadMeta(f);
                    Func<string, string> M = k => { string v; return meta.TryGetValue(k, out v) && v != "" ? v : null; };
                    return new Item { Path = f, Source = r.Key, Title = M("baslik"), Credit = M("emek"), License = M("lisans"), PageUrl = M("sayfa"), New = !r.Quiet, Preview = r.Preview };
                }, false, !r.Preview && (!r.Quiet || (cfg.AutoSource == "topics" && cfg.AutoTopics.Contains(r.Key))));
                if (!r.Preview) foreach (var full in added) DropPreviewOf(full);
                got = added.Count;
                if (added.Count > 0)
                {
                    var first = added[0];
                    // arka plandaki otomatik indirmeler Windows bildirimi çıkarmaz; pencere açıksa yalnızca uygulama içinde görünür
                    if (!r.Quiet && (r.User || win.IsVisible)) Notify(NFetch, Loc.T("t.fetched", src.Name, added.Count), Loc.T("t.show"), () => ShowInStudio(first, "downloads"));
                    if (r.Apply) ApplyItem(first, -1, false);
                    EnforceDiskLimit();
                }
                else if (r.User) Toast(Loc.T("t.nofetch", src.Name));
            }
            // sonuç vermeyen konu (çevrimdışı, sunucu yoğun, uygun görsel yok) arka planda 30 dk yeniden istenmez
            if (!r.User) { if (got == 0) lastTry[r.Key] = DateTime.Now; else lastTry.Remove(r.Key); }
            if (r.Fresh)
            {
                // yeni görsel uygulanacaktı ama gelmedi: eskilerden biriyle değiştir (internet yokken de duvar kağıdı değişsin)
                if (r.Apply && got == 0 && live != null && live.IsRunning) { Store.Log("auto: no new image (" + (limited ? "rate limited" : error ?? "nothing suitable") + ") -> library"); NextFromPool(); }
                Prefetch();
            }
            RefreshTopicTiles();
            RefreshTopicGallery();
            UpdateTopicStatus();
            UpdateAutoUi();
            SaveSoon();
            }
            catch (Exception ex) { Store.Log("fetch done " + r.Key + ": " + ex); }
            // sonuç işlenirken hata olsa da sıradaki indirme başlar (yoksa kuyruk kilitlenir, konular "meşgul" kalırdı)
            finally { PumpFetch(); }
        }

        // ================= Önizleme -> tam boyut =================

        readonly Dictionary<string, List<Action<Item>>> fullBusy = new Dictionary<string, List<Action<Item>>>(StringComparer.OrdinalIgnoreCase);

        // Önizlemesi olan görselin tam boyutunu indir; bitince then(item) çağrılır (ör. uygula, kaydet).
        void MakeFull(Item it, Action<Item> then)
        {
            if (it == null) return;
            if (!it.Preview) { if (then != null) then(it); return; }
            List<Action<Item>> waiters;
            if (fullBusy.TryGetValue(it.Path, out waiters)) { if (then != null) waiters.Add(then); return; }
            fullBusy[it.Path] = waiters = new List<Action<Item>>();
            if (then != null) waiters.Add(then);
            it.Status = Loc.T("src.st.busy");
            string preview = it.Path, full = Path.Combine(Store.DownloadDir, it.Source ?? "misc", Path.GetFileName(preview));
            var need = NeededSize();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string error = null;
                try { if (!File.Exists(full)) Fetcher.FetchFull(preview, full, net, need, m => Store.Log("full: " + m)); }
                catch (Exception ex) { error = ex is RateLimitedException ? "rate limited" : ex.Message; Store.Log("full " + preview + ": " + error); }
                win.Dispatcher.BeginInvoke(new Action(() =>
                {
                    fullBusy.Remove(preview);
                    it.Status = null;
                    if (error != null) { Warn(Loc.T("t.fetchfail", it.DisplayTitle)); return; }
                    // tam boyu kitaplıkta zaten varsa (ör. otomatik indirmeyle gelmiş) önizleme kartı ona devredilir; aynı görsel iki kart olmaz
                    var owner = items.FirstOrDefault(i => i != it && !i.Preview && string.Equals(i.Path, full, StringComparison.OrdinalIgnoreCase));
                    if (owner != null)
                    {
                        DropPreviewOf(owner);
                        foreach (var w in waiters) w(owner);
                        return;
                    }
                    it.Path = full; it.Preview = false;
                    try { File.Delete(preview); File.Delete(preview + ".meta"); } catch { }
                    it.Changed("Badge", "BadgeVisibility", "Info");
                    QueueThumb(it);
                    EnsureDepth(it, true);
                    if (Selected == it) { pvPath = null; SetPreviewImage(it); UpdateDetails(); }
                    SaveSoon();
                    foreach (var w in waiters) w(it);
                }));
            });
            if (Selected == it) SetPreviewImage(it);
        }

        // yalnızca seçim: listede ok tuşlarıyla gezerken her önizlemenin tam boyu inmesin; seçim yarım saniye durursa indirilir
        System.Windows.Threading.DispatcherTimer fullTimer;
        Item fullPending;
        void FullSoon(Item it)
        {
            fullPending = it;
            if (fullTimer == null) { fullTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) }; fullTimer.Tick += (s, e) => { fullTimer.Stop(); var p = fullPending; fullPending = null; if (p != null && p == Selected && p.Preview) MakeFull(p, null); }; }
            fullTimer.Stop(); fullTimer.Start();
        }

        // Aynı görselin önizleme kartını kaldır (tam boyu artık kitaplıkta); seçiliyse seçim tam boya geçer
        void DropPreviewOf(Item full)
        {
            string name = Path.GetFileName(full.Path);
            var dups = items.Where(i => i.Preview && i.Source == full.Source && string.Equals(Path.GetFileName(i.Path), name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (dups.Count == 0) return;
            bool wasSelected = dups.Contains(Selected) || dups.Contains(F<ListBox>("TopicGallery").SelectedItem as Item);
            foreach (var d in dups)
            {
                items.Remove(d);
                try { File.Delete(d.Path); File.Delete(d.Path + ".meta"); } catch { }
            }
            ApplyFilter();
            RefreshTopicGallery();
            if (wasSelected) SelectEverywhere(full);
            SaveSoon();
        }

        // Keşfet'te seçilen görsel Stüdyo'da da seçili olur (ortak seçim)
        bool syncingSelection;
        bool OnScreen(Item it) { return it != null && cfg.Current.Any(p => string.Equals(p, it.Path, StringComparison.OrdinalIgnoreCase)); }

        // Stüdyo ve Kitaplık seçimini ekrandaki duvar kağıdına getirir (çok ekranda ilk ekrandaki görsel)
        void FollowCurrent()
        {
            if (live == null || !live.IsRunning || OnScreen(Selected)) return;
            string p = cfg.Current.FirstOrDefault(c => c != null);
            var it = p == null ? null : items.FirstOrDefault(i => string.Equals(i.Path, p, StringComparison.OrdinalIgnoreCase));
            if (it != null) SelectEverywhere(it);
        }

        void SelectEverywhere(Item it)
        {
            if (it == null || syncingSelection) return;
            syncingSelection = true;
            try
            {
                if (!view.Contains(it)) { ResetVisualFilter(); SetFilter("all"); }
                var list = F<ListBox>("LibList");
                list.SelectedItem = it;
                list.ScrollIntoView(it);
                var gal = F<ListBox>("TopicGallery");
                if (topicGallery.Contains(it) && gal.SelectedItem != it) gal.SelectedItem = it;
            }
            finally { syncingSelection = false; }
            UpdateTopicActions();
        }

        void UpdateTopicActions()
        {
            var it = F<ListBox>("TopicGallery").SelectedItem as Item;
            F<Button>("BtnTopicApply").IsEnabled = it != null;
            F<Button>("BtnTopicStudio").IsEnabled = it != null;
        }

        // ================= Otomatik değişim (tek yer) =================

        void WireAuto()
        {
            Switch("AutoOn", cfg.AutoRotate, v => { cfg.AutoRotate = v; RestartRotation(); UpdateAutoUi(); SaveSoon(); if (v) SeedTopics(false); });
            F<Button>("BtnAutoNext").Click += (s, e) => { if (live == null || !live.IsRunning) ResumeLive(); Next(); UpdateAutoUi(); };
            F<RadioButton>("AutoModeTopics").Checked += (s, e) => { if (loading) return; cfg.AutoSource = "topics"; UpdateAutoUi(); SaveSoon(); SeedTopics(false); PreparePool(); };
            F<RadioButton>("AutoModeLibrary").Checked += (s, e) => { if (loading) return; cfg.AutoSource = "library"; UpdateAutoUi(); SaveSoon(); PreparePool(); };
            Switch("AutoShuffle", cfg.Shuffle, v => { cfg.Shuffle = v; SaveSoon(); });
            Switch("AutoPerMonitor", cfg.PerMonitor, v => { cfg.PerMonitor = v; SaveSoon(); if (live != null && live.IsRunning) Next(); });
            F<CheckBox>("AutoPerMonitor").IsEnabled = WF.Screen.AllScreens.Length > 1;
            Switch("AutoNight", cfg.NightOn, v => { cfg.NightOn = v; F<FrameworkElement>("AutoNightOptions").IsEnabled = v; SaveSoon(); });
            F<FrameworkElement>("AutoNightOptions").IsEnabled = cfg.NightOn;
            F<Button>("NightStartDown").Click += (s, e) => { cfg.NightStart = cfg.NightStart <= 17 ? 24 : cfg.NightStart - 1; UpdateNightLabel(); SaveSoon(); };
            F<Button>("NightStartUp").Click += (s, e) => { cfg.NightStart = cfg.NightStart >= 24 ? 17 : cfg.NightStart + 1; UpdateNightLabel(); SaveSoon(); };
            F<Button>("NightEndDown").Click += (s, e) => { cfg.NightEnd = cfg.NightEnd <= 3 ? 11 : cfg.NightEnd - 1; UpdateNightLabel(); SaveSoon(); };
            F<Button>("NightEndUp").Click += (s, e) => { cfg.NightEnd = cfg.NightEnd >= 11 ? 3 : cfg.NightEnd + 1; UpdateNightLabel(); SaveSoon(); };
            UpdateNightLabel();
        }

        // dile bağlı segmentler (BuildDynamic içinden)
        void BuildAutoDynamic()
        {
            Segments("AutoInterval", new[] { 5, 15, 30, 60, 180, 1440 }.Select(i => Loc.T("int." + i)).ToArray(), new object[] { 5, 15, 30, 60, 180, 1440 }, cfg.IntervalMin,
                v => { cfg.IntervalMin = (int)v; RestartRotation(); UpdateAutoUi(); SaveSoon(); });
            Segments("AutoScope", new[] { Loc.T("f.all"), Loc.T("f.fav"), Loc.T("f.mine"), Loc.T("f.downloads") }, new object[] { "all", "fav", "mine", "downloads" }, cfg.LibraryScope,
                v => { cfg.LibraryScope = (string)v; UpdateAutoUi(); SaveSoon(); PreparePool(); });
            Segments("AutoNightScope", new[] { Loc.T("group.space"), Loc.T("f.fav"), Loc.T("f.all"), Loc.T("f.mine") }, new object[] { "space", "fav", "all", "mine" }, cfg.NightScope,
                v => { cfg.NightScope = (string)v; SaveSoon(); });
        }

        void UpdateAutoUi()
        {
            bool was = loading; loading = true;
            bool topicsMode = cfg.AutoSource == "topics";
            F<RadioButton>("AutoModeTopics").IsChecked = topicsMode;
            F<RadioButton>("AutoModeLibrary").IsChecked = !topicsMode;
            F<FrameworkElement>("AutoTopicsPanel").Visibility = topicsMode ? Visibility.Visible : Visibility.Collapsed;
            F<FrameworkElement>("AutoLibraryPanel").Visibility = topicsMode ? Visibility.Collapsed : Visibility.Visible;
            F<FrameworkElement>("AutoOptions").IsEnabled = cfg.AutoRotate;
            loading = was;
            var pool = PoolOf(items.Where(i => File.Exists(i.Path)).ToList(), false);
            string info;
            if (topicsMode && cfg.AutoTopics.Count == 0) info = Loc.T("auto.pick");
            else if (topicsMode) info = Unseen().Any(HasDepth) ? Loc.T("auto.nextready") : Loc.T("auto.nextprep");   // sıradaki yeni görselin durumu
            else if (pool.Count == 0) info = Loc.T("auto.empty");
            else info = Loc.T("auto.pool", pool.Count);
            F<TextBlock>("AutoPoolInfo").Text = info;
            F<TextBlock>("AutoSummary").Text = !cfg.AutoRotate ? Loc.T("auto.offsum")
                : rotateTimer != null && rotateTimer.IsEnabled ? Loc.T("auto.next", nextRotate.ToString("t", System.Globalization.CultureInfo.CurrentUICulture)) : Loc.T("auto.onsum");
            foreach (var t in topics) { bool ia = topicsMode && cfg.AutoTopics.Contains(t.Key); if (t.inAuto != ia) { t.inAuto = ia; t.Refresh(); } }
            foreach (var t in topics) t.N("Picked");
            F<TextBlock>("AutoPickCount").Text = cfg.AutoTopics.Count == 0 ? "" : Loc.T("auto.pickcount", cfg.AutoTopics.Count);
            F<FrameworkElement>("AutoClearAll").Visibility = cfg.AutoTopics.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateAutoGroupLinks();
            UpdateTopicStatus();
        }

        // ================= Otomatik: konu kutucukları (Keşfet'le aynı bölümler) =================

        // "tümünü seç" bağlantıları: anahtar "g:nature" (grup) ya da "s:nature.water" (alt grup)
        readonly Dictionary<string, Button> autoGroupLinks = new Dictionary<string, Button>();
        readonly Dictionary<string, TextBlock> autoGroupCounts = new Dictionary<string, TextBlock>();
        HashSet<string> autoExpanded;    // Otomatik sekmesinde açık gruplar

        static IEnumerable<Source> NodeTopics(string node)
        {
            return node.StartsWith("g:") ? Source.All.Where(x => x.Group == node.Substring(2)) : Source.All.Where(x => x.Sub == node.Substring(2));
        }

        void WireAutoPicker()
        {
            TopicVM.IsPicked = key => cfg.AutoTopics.Contains(key);
            TopicVM.SetPicked = (key, on) => { if (!loading) SetAutoTopics(new[] { key }, on); };
            // tüm gruplardaki seçimi kaldır (geri alınabilir)
            F<Button>("AutoClearAll").Click += (s, e) =>
            {
                var before = cfg.AutoTopics.ToList();
                if (before.Count == 0) return;
                SetAutoTopics(before, false);
                Toast(Loc.T("t.cleared", before.Count), Loc.T("t.undo"), () => SetAutoTopics(before, true));
            };
            // grup / alt grup başlığındaki "tümünü seç / seçimi kaldır" bağlantısı
            F<StackPanel>("AutoPickSections").AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((s, e) =>
            {
                var b = e.OriginalSource as Button;
                var node = b == null ? null : b.Tag as string;
                if (node == null) return;
                var keys = NodeTopics(node).Select(x => x.Key).ToList();
                SetAutoTopics(keys, !keys.All(k => cfg.AutoTopics.Contains(k)));
            }));
        }

        // Döngüye konu ekler/çıkarır. Grup seçiminde tek seferde (her konu için ayrı kaydetme/hazırlama yapılmaz).
        // Konu eklemek, döngüyü "seçtiğim konular" kipine alır.
        void SetAutoTopics(IEnumerable<string> keys, bool on)
        {
            bool changed = false;
            foreach (var k in keys)
            {
                if (on == cfg.AutoTopics.Contains(k)) continue;
                if (on) cfg.AutoTopics.Add(k); else cfg.AutoTopics.Remove(k);
                changed = true;
            }
            if (on && cfg.AutoSource != "topics") { cfg.AutoSource = "topics"; changed = true; }
            if (!changed) return;
            SaveSoon();
            UpdateAutoUi();
            RefreshTopicTiles();
            SeedTopics(false);
            PreparePool();
        }

        // Otomatik sekmesi: açılıp kapanan ağaç (grup → alt grup → konu). Seçim içeren gruplar açık başlar.
        // Dil değişince yeniden kurulur; seçim durumu bağlamayla güncellenir.
        void BuildAutoPicker()
        {
            var host = F<StackPanel>("AutoPickSections");
            host.Children.Clear();
            autoGroupLinks.Clear(); autoGroupCounts.Clear();
            if (autoExpanded == null)
            {
                autoExpanded = new HashSet<string>(Source.All.Where(x => cfg.AutoTopics.Contains(x.Key)).Select(x => x.Group));
                if (autoExpanded.Count == 0) autoExpanded.Add("nature");
            }
            var tileStyle = (Style)win.FindResource("AutoTile");
            var linkStyle = (Style)win.FindResource("Link");
            foreach (var g in Source.Groups)
            {
                var list = topics.Where(t => t.Src.Group == g).ToList();
                if (list.Count == 0) continue;
                string group = g;
                // tek konuluk grupta "tümünü seç" anlamsız
                Button link = list.Count > 1 ? new Button { Style = linkStyle, Tag = "g:" + g } : null;
                if (link != null) autoGroupLinks["g:" + g] = link;
                var chevron = new TextBlock { FontFamily = (FontFamily)win.FindResource("Icons"), FontSize = 10, Width = 18, VerticalAlignment = VerticalAlignment.Center };
                chevron.SetResourceReference(TextBlock.ForegroundProperty, "SubInk");
                var header = SectionHeader(g, "", link, false, chevron);
                autoGroupCounts[g] = header.Children.OfType<StackPanel>().Last().Children.OfType<TextBlock>().First(x => (x.Tag as string) == "count");
                var body = new StackPanel { Margin = new Thickness(18, 0, 0, 0) };
                Action sync = () =>
                {
                    bool open = autoExpanded.Contains(group);
                    body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                    chevron.Text = open ? "" : "";
                };
                header.MouseLeftButtonUp += (s, e) => { if (!autoExpanded.Remove(group)) autoExpanded.Add(group); sync(); };
                foreach (var sub in Source.SubsOf(g))
                {
                    var part = list.Where(t => t.Src.Sub == sub).ToList();
                    if (sub != null)
                    {
                        Button slink = part.Count > 1 ? new Button { Style = linkStyle, Tag = "s:" + sub } : null;
                        if (slink != null) autoGroupLinks["s:" + sub] = slink;
                        body.Children.Add(SubHeader(sub, slink));
                    }
                    var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
                    foreach (var t in part)
                    {
                        var tb = new ToggleButton { Style = tileStyle, DataContext = t, ToolTip = t.Name };
                        tb.SetBinding(ToggleButton.IsCheckedProperty, new Binding("Picked") { Mode = BindingMode.TwoWay });
                        wrap.Children.Add(tb);
                    }
                    body.Children.Add(wrap);
                }
                sync();
                host.Children.Add(header);
                host.Children.Add(body);
            }
            UpdateAutoGroupLinks();
        }

        // bağlantı metinleri ve grup başlıklarındaki "seçili / toplam" sayıları
        void UpdateAutoGroupLinks()
        {
            foreach (var kv in autoGroupLinks)
            {
                bool all = NodeTopics(kv.Key).All(x => cfg.AutoTopics.Contains(x.Key));
                kv.Value.Content = Loc.T(all ? "auto.groupnone" : "auto.groupall");
            }
            foreach (var kv in autoGroupCounts)
            {
                var keys = Source.All.Where(x => x.Group == kv.Key).ToList();
                int n = keys.Count(x => cfg.AutoTopics.Contains(x.Key));
                kv.Value.Text = n > 0 ? n + " / " + keys.Count : keys.Count.ToString();
                kv.Value.SetResourceReference(TextBlock.ForegroundProperty, n > 0 ? "Accent" : "Faint");   // temayla birlikte değişsin
            }
        }

        // döngü seçimi yalnızca konulardan oluşur (eski "kaynak" seçimleri ayar geçişinde konulara çevrildi)
        bool InAutoSelection(Item i) { return i.Source != null && cfg.AutoTopics.Contains(i.Source); }

        // gruplara ayrılmış, çoklu seçilebilen konu çipleri (ilk açılış)
        void BuildTopicPicker(StackPanel host, List<string> selected, Action changed)
        {
            host.Children.Clear();
            var chip = (Style)win.FindResource("ChipToggle");
            foreach (var g in Source.Groups)
            {
                host.Children.Add(new TextBlock { Text = Loc.T("group." + g), Style = (Style)win.FindResource("Overline"), Margin = new Thickness(0, host.Children.Count == 0 ? 0 : 12, 0, 6) });
                var wrap = new WrapPanel();
                foreach (var src in Source.All.Where(s => s.Group == g))
                {
                    string key = src.Key;
                    var tb = new ToggleButton { Content = src.Name, Style = chip, IsChecked = selected.Contains(key) };
                    tb.Checked += (s, e) => { if (!selected.Contains(key)) selected.Add(key); changed(); };
                    tb.Unchecked += (s, e) => { selected.Remove(key); changed(); };
                    wrap.Children.Add(tb);
                }
                host.Children.Add(wrap);
            }
        }

        // Keşfet ilk açıldığında her konudan 1 küçük önizleme (kapak): hangi konunun neye benzediği görünsün. Uygulama
        // açılışında indirilmez (ilk açılışta onlarca indirme başlatıyordu). Sessiz ve düşük öncelikli (kullanıcının
        // istekleri öne geçer); Commons istekleri zaten aralıklandırıldığı için hız sınırına takılmaz.
        // Yapay zekâ hazırlığı yapılmaz: görsel seçilince ya da uygulanınca yapılır.
        void SeedPreviews()
        {
            if (demo && !testFetch) return;
            if (cfg.PreviewsSeeded) return;
            int queued = 0;
            foreach (var src in Source.All)
            {
                int have = items.Count(i => i.Source == src.Key);
                if (have >= 1 || src.Key == fetchingKey || fetchQueue.Any(q => q.Key == src.Key)) continue;
                EnqueueFetch(src.Key, 1, false, false, true, true);
                queued++;
            }
            Store.Log("previews: queued " + queued + " topics");
            cfg.PreviewsSeeded = true;      // eksik kalanlar Keşfet'te konu açılınca ya da "Daha fazla getir" ile tamamlanır
            SaveSoon();
        }

        // kitaplık kipinde döngü havuzunu arka planda hazırla (derinlik + katman), değişim anında beklemeden katmanlı gelsin.
        // Konu kipinde gerek yok: her değişim yeni indirilen görseldir ve o, indirilirken hazırlanır.
        void PreparePool()
        {
            if (FreshMode()) return;
            foreach (var it in PoolOf(items.Where(i => File.Exists(i.Path)).ToList(), false)) { EnsureDepth(it, false); EnsureLayers(it, false); }
        }

        // ================= Konu kipi: her değişimde yeni bir görsel =================
        // Değişim anında, arka planda önceden indirilip hazırlanmış (derinlik + katman) ve hiç gösterilmemiş görsel uygulanır,
        // ardından sıradaki indirilir. Hazırda yoksa hemen bir tane indirilir ve gelince uygulanır. Gösterilenler Kitaplık'ta kalır.

        bool FreshMode() { return cfg.AutoSource == "topics" && cfg.AutoTopics.Count > 0 && !IsNight(); }

        // seçili konulardan inmiş, henüz hiç duvar kağıdı olmamış görseller (eskiden yeniye)
        List<Item> Unseen()
        {
            return items.Where(i => !i.Shown && !i.Preview && InAutoSelection(i) && File.Exists(i.Path) && !depthFailed.Contains(i.Path)).OrderBy(i => i.AddedTicks).ToList();
        }

        int FreshNeed() { int n = WF.Screen.AllScreens.Length; return cfg.PerMonitor && n > 1 ? n : 1; }

        // sıradaki konu: karışık sırada rastgele, değilse seçim sırasıyla; son 30 dk'da sonuç vermeyenler atlanır
        bool EnqueueFreshFetch(bool apply)
        {
            if (DepthBroken()) return false;   // inen görsel hazırlanamıyor: boşuna indirme
            var keys = cfg.AutoTopics.Where(k => Source.Find(k) != null && CanRetry(k)).ToList();
            if (keys.Count == 0) return false;
            string key = cfg.Shuffle ? keys[rnd.Next(keys.Count)] : keys[Math.Abs(cfg.AutoFetchIndex++) % keys.Count];
            EnqueueFetch(key, 1, false, apply, true, false, true);
            return true;
        }

        // "sıradaki yeni görsel" indirmesi sırada ya da sürüyor (yoksa null)
        FetchReq PendingFresh() { return fetchQueue.FirstOrDefault(q => q.Fresh) ?? (fetchingReq != null && fetchingReq.Fresh ? fetchingReq : null); }
        bool FreshFetchPending() { return PendingFresh() != null; }

        // false: yeni görsel bulunamadı ve indirilemiyor (çağıran eski havuzdan seçer)
        bool NextFresh()
        {
            var unseen = Unseen();
            var ready = unseen.Where(HasDepth).ToList();
            int need = FreshNeed();
            if (ready.Count == 0)
            {
                // inmiş ama derinliği henüz hazır değilse onu uygula (derinlik bitince gelir); hiç yoksa şimdi indir
                if (unseen.Count > 0) { ApplyItem(unseen[0], -1, false); Store.Log("auto: new image (depth pending)"); }
                else if (FreshFetchPending()) { PendingFresh().Apply = true; Store.Log("auto: waiting for the download in progress"); }
                else if (EnqueueFreshFetch(true)) Store.Log("auto: downloading a new image to apply");
                else return false;
                Prefetch();
                return true;
            }
            if (need == 1) ApplyItem(ready[0], -1, false);
            else
            {
                // her ekrana ayrı yeni görsel; yetmezse kalan ekranlara eski havuzdan
                var avoid = new HashSet<string>(ready.Select(i => i.Path), StringComparer.OrdinalIgnoreCase);
                var pool = Pool();
                for (int m = 0; m < need; m++)
                {
                    var it = m < ready.Count ? ready[m] : PickNext(pool, avoid);
                    if (it == null) break;
                    avoid.Add(it.Path);
                    ApplyItem(it, m, false);
                }
            }
            Store.Log("auto: new image applied, " + (unseen.Count - Math.Min(need, ready.Count)) + " more ready");
            // Sıradaki görselin indirilmesi hemen değil, yarım dakika sonra başlar: değişim anında (yükleme, geçiş, bu görselin
            // katman işi) üstüne bir de indirme + derinlik + katman binmesin. Sıradaki değişime zaten saatler var.
            PrefetchSoon();
            return true;
        }

        // sıradaki değişim için yeterince yeni görsel yoksa bir tane indir (her seferinde tek istek; Commons hız sınırına saygı)
        void Prefetch()
        {
            if (!FreshMode() || !cfg.AutoRotate || (demo && !testFetch)) return;
            if (DateTime.Now < prefetchAfter) return;   // değişimden hemen sonra: bkz. PrefetchSoon
            if (Unseen().Count >= FreshNeed() || FreshFetchPending()) return;
            EnqueueFreshFetch(false);
        }

        System.Windows.Threading.DispatcherTimer prefetchTimer;
        void PrefetchSoon()
        {
            if (prefetchTimer == null)
            {
                prefetchTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
                prefetchTimer.Tick += Guard("prefetch", () => { prefetchTimer.Stop(); prefetchAfter = DateTime.MinValue; Prefetch(); });
            }
            prefetchAfter = DateTime.Now.AddSeconds(25);
            prefetchTimer.Stop();
            prefetchTimer.Start();
        }
        DateTime prefetchAfter;

        // konu seçimi / kip değişince: masaüstünde konulardan bir görsel yoksa hemen bir tane getir, sonrakini hazırla
        void SeedTopics(bool applyFirst)
        {
            if (!cfg.AutoRotate || !FreshMode()) return;
            bool showing = live != null && live.IsRunning && cfg.Current.Any(p => { var c = items.FirstOrDefault(i => string.Equals(i.Path, p, StringComparison.OrdinalIgnoreCase)); return c != null && InAutoSelection(c); });
            if (applyFirst || !showing) NextFresh();
            else Prefetch();
        }

        // dakikada bir: sıradaki yeni görsel hazır mı (değilse indir)
        void CheckSchedules()
        {
            if (!demo) Prefetch();
            UpdateAutoUi();
            // otomatik çizim düzeyi bir sonraki açılışta baştan ölçülmesin
            if (cfg.AutoLevel != LiveWallpaper.AutoLevel) { cfg.AutoLevel = LiveWallpaper.AutoLevel; SaveSoon(); }
        }

        // ================= İlk açılış: ilgi alanlarını seç =================

        readonly List<string> obTopics = new List<string>();

        void WireOnboarding()
        {
            F<Button>("ObStart").Click += (s, e) => StartWithTopics();
            F<Button>("ObAdd").Click += (s, e) => { CloseOnboarding(); AddDialog(); };
            F<Button>("ObClose").Click += (s, e) => CloseOnboarding();
        }

        void ShowOnboarding()
        {
            F<Border>("Onboarding").Visibility = Visibility.Visible;
            BuildTopicPicker(F<StackPanel>("ObTopics"), obTopics, UpdateObStart);
            UpdateObStart();
        }

        void UpdateObStart()
        {
            F<Button>("ObStart").IsEnabled = obTopics.Count > 0;
            F<TextBlock>("ObCount").Text = obTopics.Count == 0 ? Loc.T("ob.pickhint") : Loc.T("ob.picked", obTopics.Count);
        }

        public void TestAutoPick(string key) { cfg.AutoSource = "topics"; TopicVM.SetPicked(key, true); UpdateAutoUi(); }
        public void TestGroup(string g) { topicGroup = g; BuildTopicUi(); }
        public void TestSearchTopics(string q) { F<TextBox>("TopicSearch").Text = q; }
        // otomatik değişimin "sıradaki yeni görsel" indirmesini testte çalıştır (yalnızca ATMOS_DATA ile ayrı klasörde anlamlı)
        public void TestPrefetch() { testFetch = true; Prefetch(); }
        public string TestFreshState() { return " fresh=" + FreshMode() + " unseen=" + Unseen().Count + " ready=" + Unseen().Count(HasDepth) + " pending=" + FreshFetchPending(); }
        // Keşfet galerisindeki n. görseli kullanıcı gibi seç (önizleme -> tam boy, Stüdyo eşlemesi)
        public void TestPreviewFetch(string key) { testFetch = true; CloseOnboarding(); EnqueueFetch(key, 2, true, false, false, true); }
        public void TestApplyPick(int n) { var gal = F<ListBox>("TopicGallery"); var it = n < 0 ? gal.Items.Cast<Item>().FirstOrDefault(x => x.Preview) : n < gal.Items.Count ? (Item)gal.Items[n] : null; if (it != null) { Store.Log("test: apply " + it.Path + " preview=" + it.Preview); ApplyItem(it, it.Monitor, true); } }
        public void TestPick(int n) { var gal = F<ListBox>("TopicGallery"); if (n < gal.Items.Count) gal.SelectedIndex = n; }
        public void TestObStart(string keys) { testFetch = true; obTopics.Clear(); obTopics.AddRange(keys.Split(',').Where(k => Source.Find(k) != null)); ShowOnboarding(); StartWithTopics(); SeedPreviews(); }

        void StartWithTopics()
        {
            if (obTopics.Count == 0) return;
            cfg.AutoSource = "topics";
            cfg.AutoTopics = obTopics.Distinct().ToList();
            cfg.AutoRotate = true;
            cfg.LiveOn = true;
            CloseOnboarding();
            BuildTopicUi();
            UpdateAutoUi();
            SeedTopics(true);
            RestartRotation();
            Toast(Loc.T("ob.started"));
            SaveSoon();
        }

        // ================= Bunu gösterme / kaydet =================

        // İndirilen görsel bir daha indirilmez; masaüstündeyse hemen sıradakine geçilir. Geri alınabilir.
        void Ban(Item it)
        {
            if (it == null) return;
            string name = it.Source != null ? Path.GetFileName(it.Path) : null;
            bool wasCurrent = cfg.Current.Any(p => string.Equals(p, it.Path, StringComparison.OrdinalIgnoreCase));
            if (name != null && !cfg.Banned.Contains(name)) cfg.Banned.Add(name);
            Remove(it, Loc.T("t.banned"), () => { if (name != null) cfg.Banned.Remove(name); });
            if (wasCurrent && live != null && live.IsRunning) Next();
        }

        // görselin tam çözünürlüklü kopyasını Resimler\Atmos klasörüne kaydet
        void SaveCopy(Item it)
        {
            if (it == null || !File.Exists(it.Path)) return;
            if (it.Preview) { MakeFull(it, SaveCopy); return; }
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Atmos");
                Directory.CreateDirectory(dir);
                string baseName = Fetcher.SafeName(Fetcher.Clean(it.DisplayTitle));
                if (string.IsNullOrEmpty(baseName.Trim('_'))) baseName = "Atmos";
                string src = SourceOf(it), ext = Path.GetExtension(src);
                string dest = Path.Combine(dir, baseName + ext);
                for (int n = 2; File.Exists(dest); n++) dest = Path.Combine(dir, baseName + " (" + n + ")" + ext);
                File.Copy(src, dest);
                if (!string.IsNullOrEmpty(it.Credit) || !string.IsNullOrEmpty(it.License))
                    File.WriteAllText(dest + ".txt", string.Join(Environment.NewLine, new[] { it.DisplayTitle, it.Credit, it.License, it.PageUrl }.Where(x => !string.IsNullOrEmpty(x))));
                string shown = dest;
                Toast(Loc.T("t.saved", Path.GetFileName(dest)), Loc.T("t.openfolder"), () => Process.Start("explorer.exe", "/select,\"" + shown + "\""));
            }
            catch (Exception ex) { Warn(Loc.T("t.error", ex.Message)); }
        }

        // ================= Dar pencere düzeni =================

        void ApplyResponsive()
        {
            double w = win.ActualWidth;
            if (w <= 0) return;
            bool narrow = w < 1100;
            var studio = F<Grid>("PageStudio");
            var panel = F<Border>("StudioPanel");
            if (narrow)
            {
                studio.ColumnDefinitions[1].Width = new GridLength(0);
                studio.ColumnDefinitions[2].Width = new GridLength(0);
                studio.Margin = new Thickness(16, 16, 16, 0);
                Grid.SetColumn(panel, 0); Grid.SetColumnSpan(panel, 3);
                panel.HorizontalAlignment = HorizontalAlignment.Right;
                panel.Width = Math.Min(380, w - 48);
                panel.Margin = new Thickness(0, 0, 0, 16);
                panel.Background = (Brush)win.FindResource("Surface");
                panel.BorderThickness = new Thickness(1);
                panel.CornerRadius = new CornerRadius(12);
                panel.Visibility = panelOpen ? Visibility.Visible : Visibility.Collapsed;
            }
            else
            {
                studio.ColumnDefinitions[1].Width = new GridLength(28);
                studio.ColumnDefinitions[2].Width = new GridLength(352);
                studio.Margin = new Thickness(28, 22, 0, 0);
                Grid.SetColumn(panel, 2); Grid.SetColumnSpan(panel, 1);
                panel.HorizontalAlignment = HorizontalAlignment.Stretch;
                panel.Width = double.NaN;
                panel.Margin = new Thickness(0);
                panel.Background = Brushes.Transparent;
                panel.BorderThickness = new Thickness(1, 0, 0, 0);
                panel.CornerRadius = new CornerRadius(0);
                panel.Visibility = Visibility.Visible;
            }
            F<FrameworkElement>("BtnPanel").Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
            F<FrameworkElement>("BtnPanelClose").Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
            F<FrameworkElement>("LiveStatus").Visibility = w < 920 ? Visibility.Collapsed : Visibility.Visible;
            F<FrameworkElement>("BrandText").Visibility = w < 820 ? Visibility.Collapsed : Visibility.Visible;
            F<FrameworkElement>("SearchGrid").Width = w < 900 ? 150 : 220;
            // üst sekmeler: dar pencerede sıkılaşır, çok darda küçülür (uzun dillerde taşmasın)
            foreach (var n in new[] { "NavStudio", "NavLibrary", "NavDiscover", "NavAuto", "NavSettings" })
            {
                var rb = F<RadioButton>(n);
                rb.Margin = new Thickness(w < 760 ? 6 : w < 1000 ? 10 : 14, 0, w < 760 ? 6 : w < 1000 ? 10 : 14, 0);
                rb.FontSize = w < 680 ? 13 : 15;
            }
            F<FrameworkElement>("PageDiscover").Margin = narrow ? new Thickness(16, 16, 16, 0) : new Thickness(28, 22, 28, 0);
            F<FrameworkElement>("PageLibrary").Margin = narrow ? new Thickness(16, 16, 16, 0) : new Thickness(28, 22, 28, 0);
        }
    }
}
