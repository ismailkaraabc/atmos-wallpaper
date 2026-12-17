using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace Wallpaper3D
{
    // Çevrimiçi kaynaktan gelen bir görsel adayı
    class RemoteImage
    {
        public string Source, Id, Url, Title, Credit, License, LicenseUrl, PageUrl;
        public int Width, Height;                       // biliniyorsa (indirmeden önce eleme için)
        public List<string> Fallbacks = new List<string>();  // Url çok büyük/yoksa sırayla denenecek adresler
        public string ThumbUrl;                          // küçük önizleme adresi (yalnızca önizleme indirilirken)
    }

    // Sunucu "yavaşla" dedi (HTTP 429): kullanıcıya hata gösterilmez, daha sonra yeniden denenir
    class RateLimitedException : Exception
    {
        public readonly int RetryAfterSec;
        public RateLimitedException(int sec) : base("rate limited") { RetryAfterSec = Math.Max(30, Math.Min(3600, sec)); }
    }

    // Sunucu hata kodu döndürdü (4xx / 5xx)
    class HttpStatusException : Exception
    {
        public readonly int Code;
        public HttpStatusException(int code) : base("HTTP " + code) { Code = code; }
    }

    // Bir KONU (ör. Kuşlar, Köprüler, Manzara tabloları). Her konu ticari kullanıma uygun lisanslı içerik sunar:
    // kamu malı (CC0/PD) ya da atıfla serbest (CC BY / CC BY-SA). Atıf Atmos'ta gösterilir.
    abstract class Source
    {
        public readonly string Key;
        public readonly string Group;          // nature, animals, architecture, space, transport, art, featured
        public string Sub { get; private set; } // alt grup (ağacın orta katı; null: doğrudan grubun altında)
        protected Source(string key, string group) { Key = key; Group = group; }

        // katalogda alt grubu belirtmek için: new CommonsTopic(...).In("water")
        public Source In(string sub) { Sub = Group + "." + sub; return this; }

        public string Name { get { return Loc.T("topic." + Key); } }
        public string GroupName { get { return Loc.T("group." + Group); } }
        public string SubName { get { return Sub == null ? null : Loc.T("sub." + Sub); } }

        // bir grubun alt grupları (katalogdaki sırayla; alt grubu olmayan konular null altında)
        public static List<string> SubsOf(string group) { return All.Where(s => s.Group == group).Select(s => s.Sub).Distinct().ToList(); }
        public abstract string Provider { get; }          // içeriğin geldiği kurum (çevrilmez)
        public abstract string LicenseText { get; }
        public virtual bool NeedsCredit { get { return true; } }
        public abstract List<RemoteImage> List(Net net, int want, Size need);

        // İndirmeden hemen önce: görselin kendi sayfasından ad/atıf okunabilir; false dönerse görsel atlanır
        public virtual bool Complete(Net net, RemoteImage im) { return true; }

        // bölüm sırası (Keşfet ve Otomatik aynı düzeni kullanır); "featured" tek konuluk olduğu için çipi yoktur, en üstte durur
        public static readonly string[] Groups = { "featured", "nature", "animals", "architecture", "space", "transport", "art" };
        public static IEnumerable<string> ChipGroups { get { return Groups.Where(g => g != "featured"); } }

        // ---- konu kataloğu: grup → alt grup → konu ----
        // Commons kategorileri: "Featured pictures" (topluluk jürisinin seçkisi) + "Quality images" (kalite onaylı, çok daha
        // büyük havuz). Sayılar: deepcat + 1920 px üstü arama sonucu, 2026-10 ölçümü. Kalite havuzu seçkiden daha seyrek seçilir.
        public static readonly Source[] All =
        {
            // Öne çıkan
            new PotdTopic("wikimedia"),
            // Doğa › Kara
            new CommonsTopic("landscapes", "nature", "Featured pictures of landscapes:3776", "Quality images of landscapes:10865").In("land"),
            new CommonsTopic("mountains", "nature", "Featured pictures of mountains:570", "Quality images of mountains:2944").In("land"),
            new CommonsTopic("caves", "nature", "Featured pictures of caves:16", "Quality images of caves:128", "Quality images of canyons:316").In("land"),
            new CommonsTopic("countryside", "nature", "Featured pictures of agriculture:129", "Featured pictures of parks:51", "Featured pictures of gardens:18", "Quality images of agriculture:4107", "Quality images of gardens:4254").In("land"),
            // Doğa › Su
            new CommonsTopic("coasts", "nature", "Featured pictures of coasts:121", "Featured pictures of islands:1462", "Quality images of coasts:1917", "Quality images of beaches:1275").In("water"),
            new CommonsTopic("lakes", "nature", "Featured pictures of lakes:159", "Featured pictures of watercourses:62", "Quality images of lakes:3365", "Quality images of rivers:4638").In("water"),
            new CommonsTopic("waterfalls", "nature", "Featured pictures of waterfalls:69", "Quality images of waterfalls:634").In("water"),
            new CommonsTopic("reflections", "nature", "Featured pictures of reflections:109", "Quality images of reflections:2164").In("water"),
            // Doğa › Bitkiler
            new CommonsTopic("forests", "nature", "Featured pictures of forests:64", "Featured pictures of trees:241", "Quality images of forests:775", "Quality images of trees:6764").In("plants"),
            new CommonsTopic("flowers", "nature", "Featured pictures of flowers:346", "Quality images of flowers:7367").In("plants"),
            new CommonsTopic("fungi", "nature", "Featured pictures of fungi:89", "Quality images of fungi:1472").In("plants"),
            // Doğa › Gökyüzü ve mevsimler
            new CommonsTopic("clouds", "nature", "Featured pictures of clouds:183", "Featured pictures of sunsets:124", "Quality images of clouds:991", "Quality images of sunsets:1071").In("sky"),
            new CommonsTopic("winter", "nature", "Featured pictures of snow:40", "Featured pictures of ice:24", "Quality images of snow:1685", "Quality images of glaciers:77").In("sky"),
            // Hayvanlar › Memeliler
            new CommonsTopic("mammals", "animals", "Featured pictures of mammals:771", "Quality images of mammals:12680").In("mammals"),
            new CommonsTopic("bigcats", "animals", "Featured pictures of Felidae:94", "Quality images of Felidae:866").In("mammals"),
            new CommonsTopic("horses", "animals", "Featured pictures of horses:60", "Quality images of horses:945").In("mammals"),
            new CommonsTopic("deer", "animals", "Featured pictures of Artiodactyla:227", "Quality images of Artiodactyla:1870").In("mammals"),
            new CommonsTopic("primates", "animals", "Featured pictures of Primates:96", "Quality images of Primates:7946").In("mammals"),
            new CommonsTopic("pets", "animals", "Featured pictures of dogs:16", "Featured pictures of cats:15", "Quality images of dogs:177", "Quality images of cats:287").In("mammals"),
            // Hayvanlar › Kuşlar ve böcekler
            new CommonsTopic("birds", "animals", "Featured pictures of birds:1715", "Quality images of birds:12467").In("wings"),
            new CommonsTopic("butterflies", "animals", "Featured pictures of Lepidoptera:556", "Quality images of Lepidoptera:6006").In("wings"),
            new CommonsTopic("insects", "animals", "Quality images of insects:9108").In("wings"),
            // Hayvanlar › Su ve sürüngenler
            new CommonsTopic("underwater", "animals", "Featured pictures of fish:266", "Featured pictures of Cnidaria:12", "Quality images of fish:1771").In("water"),
            new CommonsTopic("reptiles", "animals", "Featured pictures of reptiles:233", "Quality images of reptiles:10512").In("water"),
            new CommonsTopic("amphibians", "animals", "Featured pictures of amphibians:78", "Quality images of amphibians:394").In("water"),
            // Mimari › Şehir
            new CommonsTopic("cityscapes", "architecture", "Featured pictures of cityscapes:598", "Quality images of cityscapes:885").In("city"),
            new CommonsTopic("skylines", "architecture", "Featured pictures of skylines:85").In("city"),
            new CommonsTopic("bridges", "architecture", "Featured pictures of bridges:310", "Quality images of bridges:4069").In("city"),
            new CommonsTopic("monuments", "architecture", "Featured pictures of monuments and memorials:105", "Quality images of monuments and memorials:14225").In("city"),
            // Mimari › Tarihî yapılar
            new CommonsTopic("castles", "architecture", "Featured pictures of castles:259", "Featured pictures of fortresses:57", "Quality images of castles:4256", "Quality images of fortresses:904").In("historic"),
            new CommonsTopic("palaces", "architecture", "Featured pictures of palaces:95", "Quality images of palaces:2344").In("historic"),
            new CommonsTopic("lighthouses", "architecture", "Featured pictures of lighthouses:82", "Quality images of lighthouses:776").In("historic"),
            new CommonsTopic("windmills", "architecture", "Featured pictures of windmills:15", "Quality images of windmills:317").In("historic"),
            new CommonsTopic("interiors", "architecture", "Featured pictures of building interiors:938", "Quality images of building interiors:5934").In("historic"),
            // Mimari › İbadet yerleri
            new CommonsTopic("churches", "architecture", "Featured pictures of churches:1513", "Quality images of churches:27573").In("sacred"),
            new CommonsTopic("mosques", "architecture", "Featured pictures of mosques:99", "Quality images of mosques:1025").In("sacred"),
            new CommonsTopic("temples", "architecture", "Featured pictures of Buddhism:105", "Featured pictures of Hinduism:78").In("sacred"),
            // Gece ve uzay › Gece gökyüzü
            new CommonsTopic("night", "space", "Featured night photography:417", "Quality night photography:300").In("night"),
            new CommonsTopic("sky", "space", "Featured pictures of astronomy:517", "Quality images of astronomy:295").In("night"),
            new CommonsTopic("aurora", "space", "Featured pictures of aurora:14", "Quality images of aurora:14").In("night"),
            // Gece ve uzay › Uzay
            new CommonsTopic("galaxies", "space", "Featured pictures of galaxies:52").In("deep"),
            new CommonsTopic("earth", "space", "Featured pictures taken from satellites:28").In("deep"),
            new ObservatoryTopic("hubble", "ESA/Hubble", "https://esahubble.org/images/potw/", 30, "https://cdn.esahubble.org/archives/images/", "ESA/Hubble & NASA").In("deep"),
            new ObservatoryTopic("webb", "ESA/Webb", "https://esawebb.org/images/potm/", 4, "https://cdn.esawebb.org/archives/images/", "ESA/Webb, NASA & CSA").In("deep"),
            // Ulaşım
            new CommonsTopic("trains", "transport", "Featured pictures of rail transport:303", "Quality images of rail vehicles:4910"),
            new CommonsTopic("stations", "transport", "Featured pictures of railway stations:90", "Quality images of railway stations:4102"),
            new CommonsTopic("aviation", "transport", "Featured pictures of aviation:199", "Quality images of aviation:2535"),
            new CommonsTopic("ships", "transport", "Featured pictures of water transport:295", "Quality images of watercraft:6081"),
            new CommonsTopic("roads", "transport", "Featured pictures of roads:238"),
            // Sanat › Doğa resimleri (müzelerin kamu malı koleksiyonları)
            new MuseumTopic("art_landscape", new[] { "landscape", "mountains", "river" }, new[] { "landscape", "valley", "river" }, new[] { "landskab", "skov", "bjerg" }).In("nature"),
            new MuseumTopic("art_sea", new[] { "seascape", "harbor" }, null, new[] { "hav", "kyst", "havn" }).In("nature"),
            new MuseumTopic("art_winter", new[] { "winter", "snow" }, new[] { "winter", "snow" }, new[] { "vinter", "sne" }).In("nature"),
            new MuseumTopic("art_flowers", new[] { "flowers" }, new[] { "flowers" }, new[] { "blomster" }).In("nature"),
            // Sanat › Akımlar ve türler
            new MuseumTopic("art_impression", new[] { "impressionism", "monet", "pissarro", "sisley" }, new[] { "impressionism", "monet" }, null).In("styles"),
            new MuseumTopic("art_stilllife", new[] { "still life" }, new[] { "still life" }, new[] { "opstilling" }).In("styles"),
            new MuseumTopic("art_city", new[] { "city", "street" }, new[] { "view of", "city" }, new[] { "udsigt", "gade" }).In("styles"),
            new MuseumTopic("art_animals", new[] { "horse", "animal" }, new[] { "horse", "animal" }, new[] { "hest", "dyr" }).In("styles")
        };

        // Önceki sürümlerin kaynak anahtarları. Yenileri karşılığı olan konuya taşınır; kaldırılanlar (lisans/kalite)
        // yalnızca ad olarak tutulur, indirilmiş dosyalar kitaplıkta kalır.
        public static readonly Dictionary<string, string> Renamed = new Dictionary<string, string>
        {
            { "wmnature", "landscapes" }, { "wmsky", "sky" }, { "met", "art_landscape" }, { "aic", "art_landscape" },
            { "cma", "art_landscape" }, { "smk", "art_landscape" }
        };
        static readonly Dictionary<string, string[]> Legacy = new Dictionary<string, string[]>
        {
            { "bing", new[] { "Bing", "nature" } }, { "spotlight", new[] { "Windows Spotlight", "nature" } },
            { "apod", new[] { "NASA APOD", "space" } }, { "nasa", new[] { "NASA", "space" } },
            { "picsum", new[] { "Unsplash · Picsum", "nature" } }, { "wallhaven", new[] { "Wallhaven", "nature" } },
            { "eso", new[] { "ESO", "space" } }
        };

        static readonly Dictionary<string, Source> byKey = All.ToDictionary(s => s.Key);

        public static Source Find(string key)
        {
            Source s;
            return key != null && byKey.TryGetValue(key, out s) ? s : null;
        }

        public static string DisplayName(string key)
        {
            var s = Find(key);
            if (s != null) return s.Name;
            string[] l;
            return key != null && Legacy.TryGetValue(key, out l) ? l[0] : key;
        }

        public static string GroupOf(string key)
        {
            var s = Find(key);
            if (s != null) return s.Group;
            string[] l;
            return key != null && Legacy.TryGetValue(key, out l) ? l[1] : "";
        }

        protected static readonly Random Rnd = new Random();

        protected static T Pick<T>(IList<T> list) { lock (Rnd) return list[Rnd.Next(list.Count)]; }
        protected static int R(int max) { lock (Rnd) return Rnd.Next(Math.Max(1, max)); }

        // indirmeden önce: yatay değilse ya da ekrana göre çok küçükse ele
        protected static bool Fits(int w, int h) { return w <= 0 || h <= 0 || (w >= h * 1.2 && w <= h * 2.6 && w >= 1600); }

        // istenen genişliği ekrana göre seç (IIIF gibi ölçeklenebilir sunucular için; bant genişliği tasarrufu)
        protected static int WantWidth(Size need) { return Math.Max(1920, Math.Min(3840, need.Width)); }
    }

    // Eski sürümlerde döngü "kuruma göre" de seçilebiliyordu ("p:met" gibi anahtarlar). Artık her şey konulardan seçilir;
    // bu tablo yalnızca ayar geçişinde eski kurum seçimlerini o kurumun konularına açmak için durur.
    static class Provider
    {
        // kurum -> beslediği konular (bilinmeyen kurum ya da eski "legacy" seçimi: boş, seçim düşer)
        public static string[] TopicsOf(string provider)
        {
            switch (provider)
            {
                case "commons": return Source.All.Where(s => s is CommonsTopic || s is PotdTopic).Select(s => s.Key).ToArray();
                case "hubble": case "webb": return new[] { provider };
                // "met": The Met kaldırıldı (arama servisi kapandı); o seçim müze konularının tümüne açılır
                case "met": case "aic": case "cma": case "smk": return Source.All.OfType<MuseumTopic>().Where(t => provider == "met" || t.Has(provider)).Select(t => t.Key).ToArray();
                default: return new string[0];
            }
        }
    }

    // HTTP + JSON yardımcıları. Güvenlik: yalnızca HTTPS, yalnızca güvenilir sunucular (yönlendirmeler dahil), boyut sınırı,
    // görsellerde içerik türü ve dosya imzası denetimi.
    class Net
    {
        // Wikimedia kullanım kuralı: tanıtıcı bir ad + iletişim bilgisi (uygulamanın deposu)
        public const string Contact = "https://github.com/ismailkaraabc/atmos-wallpaper";
        public const string UserAgent = "AtmosWallpaper/1.0 (Windows desktop wallpaper app; " + Contact + ")";
        public const long MaxBytes = 60L * 1024 * 1024;

        // tam alan adları (ve alt alan adları); başka hiçbir sunucuya bağlanılmaz
        static readonly string[] Trusted =
        {
            "wikimedia.org",
            "esahubble.org", "esawebb.org",
            "artic.edu", "clevelandart.org", "smk.dk",
            "raw.githubusercontent.com"                             // yalnızca sürüm denetimi (version.json)
        };

        // yalnızca ilgili sunucuya giden ek başlıklar (yönlendirmede başka sunucuya taşınmaz)
        static readonly Dictionary<string, string[]> HostHeaders = new Dictionary<string, string[]>
        {
            { "artic.edu", new[] { "AIC-User-Agent", "AtmosWallpaper (desktop app)" } }
        };

        static Net()
        {
            // TLS 1.2 / 1.3 (eski .NET varsayılanları HTTPS sitelerinde başarısız olur)
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)(3072 | 12288); }
            catch { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; }
        }

        static bool HostMatches(string host, string domain) { return host == domain || host.EndsWith("." + domain); }

        public static bool IsTrusted(Uri u)
        {
            if (u == null || u.Scheme != Uri.UriSchemeHttps) return false;
            string h = u.Host.ToLowerInvariant();
            foreach (var t in Trusted) if (HostMatches(h, t)) return true;
            return false;
        }

        // http bağlantılarını https'e yükseltir; güvenilmeyen adresleri reddeder
        public static Uri Safe(string url)
        {
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u)) throw new Exception("invalid url");
            if (u.Scheme == Uri.UriSchemeHttp) u = new UriBuilder(u) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri;
            if (!IsTrusted(u)) throw new Exception("untrusted host: " + u.Host);
            return u;
        }

        // allow verilirse güvenilir sunucu listesi yerine o kural uygulanır (yönlendirmeler dahil, yalnızca HTTPS)
        static Uri Checked(string url, Func<Uri, bool> allow)
        {
            if (allow == null) return Safe(url);
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u) || u.Scheme != Uri.UriSchemeHttps || !allow(u)) throw new Exception("untrusted url");
            return u;
        }

        // Güncelleme paketi: yalnızca bu deponun GitHub sürüm dosyaları; yönlendirme yalnızca GitHub'ın dosya sunucularına gidebilir
        public byte[] GetRelease(string url, long max)
        {
            return Fetch(url, max, false, u =>
            {
                string h = u.Host.ToLowerInvariant();
                return (h == "github.com" && u.AbsolutePath.StartsWith(Updater.RepoPath + "/releases/download/", StringComparison.Ordinal))
                    || HostMatches(h, "githubusercontent.com");
            });
        }

        byte[] Fetch(string url, long max, bool image, Func<Uri, bool> allow = null)
        {
            Uri u = Checked(url, allow);
            for (int hop = 0; hop < 6; hop++)
            {
                var req = (HttpWebRequest)WebRequest.Create(u);
                req.UserAgent = UserAgent;
                req.AllowAutoRedirect = false;          // her yönlendirme ayrı denetlenir
                req.Timeout = 30000; req.ReadWriteTimeout = 30000;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                string host = u.Host.ToLowerInvariant();
                foreach (var kv in HostHeaders) if (HostMatches(host, kv.Key)) req.Headers[kv.Value[0]] = kv.Value[1];
                HttpWebResponse resp;
                try { resp = (HttpWebResponse)req.GetResponse(); }
                catch (WebException wex) { resp = wex.Response as HttpWebResponse; if (resp == null) throw; }
                using (resp)
                {
                    int code = (int)resp.StatusCode;
                    if (code >= 300 && code < 400)
                    {
                        string loc = resp.Headers[HttpResponseHeader.Location];
                        if (string.IsNullOrEmpty(loc)) throw new Exception("redirect without location");
                        u = Checked(new Uri(u, loc).ToString(), allow);
                        continue;
                    }
                    if (code == 429)
                    {
                        int sec; int.TryParse(resp.Headers["Retry-After"], out sec);
                        throw new RateLimitedException(sec > 0 ? sec : 120);
                    }
                    if (code >= 400) throw new HttpStatusException(code);
                    if (resp.ContentLength > max) throw new Exception("file too large");
                    // görsel beklenirken HTML hata sayfası vb. gelirse hiç indirme
                    if (image && !string.IsNullOrEmpty(resp.ContentType) && !resp.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                        throw new Exception("not an image (" + resp.ContentType + ")");
                    using (var s = resp.GetResponseStream())
                    using (var ms = new MemoryStream())
                    {
                        var buf = new byte[81920]; int n;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0)
                        {
                            ms.Write(buf, 0, n);
                            if (ms.Length > max) throw new Exception("file too large");
                        }
                        var data = ms.ToArray();
                        if (image && !LooksLikeImage(data)) throw new Exception("unknown image format");
                        return data;
                    }
                }
            }
            throw new Exception("too many redirects");
        }

        // dosya imzası: JPEG, PNG, TIFF dışındaki her şey reddedilir
        public static bool LooksLikeImage(byte[] d)
        {
            if (d == null || d.Length < 12) return false;
            if (d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF) return true;
            if (d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47) return true;
            if ((d[0] == 0x49 && d[1] == 0x49 && d[2] == 0x2A) || (d[0] == 0x4D && d[1] == 0x4D && d[3] == 0x2A)) return true;
            return false;
        }

        public string Get(string url) { return Encoding.UTF8.GetString(Fetch(url, 8L * 1024 * 1024, false)); }

        public byte[] GetImage(string url) { return Fetch(url, MaxBytes, true); }

        public object Json(string url)
        {
            var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            return js.DeserializeObject(Get(url));
        }

        // Json yolu: J(o, "a", 0, "b")
        public static object J(object o, params object[] path)
        {
            foreach (var p in path)
            {
                if (o == null) return null;
                if (p is string)
                {
                    var d = o as IDictionary<string, object>;
                    object v;
                    if (d == null || !d.TryGetValue((string)p, out v)) return null;
                    o = v;
                }
                else
                {
                    var a = o as IList;
                    int i = (int)p;
                    if (a == null || i < 0 || i >= a.Count) return null;
                    o = a[i];
                }
            }
            return o;
        }

        public static string S(object o, params object[] path)
        {
            var v = J(o, path);
            return v == null ? null : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
        }

        public static int I(object o, params object[] path)
        {
            int n; int.TryParse(S(o, path), out n); return n;
        }

        public static IList L(object o, params object[] path) { return J(o, path) as IList ?? new object[0]; }

        public static string StripHtml(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return WebUtility.HtmlDecode(Regex.Replace(s, "<[^>]+>", "")).Trim();
        }
    }

    // ================= Wikimedia Commons =================

    // Commons: yalnızca kamu malı ve atıfla serbest lisanslar (GFDL-tek, NC, bilinmeyen lisanslar atlanır).
    // Anonim arama API'si hız sınırlıdır: uygulama genelinde istekler sıraya dizilir ve aralıklandırılır.
    static class Commons
    {
        public static bool Allowed(string lic)
        {
            if (string.IsNullOrEmpty(lic)) return false;
            string l = lic.ToLowerInvariant();
            if (l.Contains("nc") && l.Contains("cc")) return false;
            return l.StartsWith("cc0") || l.StartsWith("public domain") || l == "pd" || l.StartsWith("pd-") ||
                   l.StartsWith("cc by ") || l.StartsWith("cc by-sa ") || l == "cc by" || l == "cc by-sa" || l.StartsWith("cc-by");
        }

        const string Props = "&prop=imageinfo&iiprop=url|size|extmetadata&iiurlwidth=";

        // harita, şema, gravür, afiş, felaket gibi duvar kağıdına uymayan dosyalar
        static readonly Regex NotScenery = new Regex(@"\b(map|chart|diagram|atlas|poster|plate|illustration|drawing|engraving|cosmograph\w*|harmonia|infographic|scheme|logo|disaster|collapse|wreck|accident|damage|fire|flood|corpse|carcass)\b", RegexOptions.IgnoreCase);
        static readonly Regex NotSceneryCat = new Regex(@"(maps|diagrams|charts|manuscripts|atlases|cosmograph|illustrations|drawings|engravings|books|disasters|accidents|wildfires|dead animals|carcasses)\b", RegexOptions.IgnoreCase);

        static readonly object gate = new object();
        static DateTime nextCall = DateTime.MinValue, blockedUntil = DateTime.MinValue;

        public static object Api(Net net, string query)
        {
            lock (gate)
            {
                if (DateTime.Now < blockedUntil) throw new RateLimitedException((int)(blockedUntil - DateTime.Now).TotalSeconds);
                var wait = nextCall - DateTime.Now;
                if (wait > TimeSpan.Zero) Thread.Sleep(wait);
                nextCall = DateTime.Now.AddSeconds(2.5);
                try { return net.Json("https://commons.wikimedia.org/w/api.php?action=query&format=json&maxlag=5" + query); }
                catch (RateLimitedException ex) { blockedUntil = DateTime.Now.AddSeconds(ex.RetryAfterSec); throw; }
            }
        }

        // Wikimedia küçük resim adresindeki genişliği standart 500 px ile değiştir (…/3840px-Ad.jpg -> …/500px-Ad.jpg)
        static string SmallThumb(string thumb, int tw)
        {
            if (string.IsNullOrEmpty(thumb)) return null;
            string key = "/" + tw + "px-";
            int p = thumb.LastIndexOf(key, StringComparison.Ordinal);
            return p < 0 ? null : thumb.Substring(0, p) + "/500px-" + thumb.Substring(p + key.Length);
        }

        public static List<RemoteImage> FromQuery(Net net, string key, string generatorQuery, Size need)
        {
            var res = new List<RemoteImage>();
            // Wikimedia yalnızca standart küçük resim genişliklerini üretir (diğerleri 429 döner)
            int tw = need.Width > 1920 ? 3840 : 1920;
            var o = Api(net, generatorQuery + Props + tw);
            var pages = Net.J(o, "query", "pages") as IDictionary<string, object>;
            if (pages == null) return res;
            foreach (var pg in pages.Values)
            {
                var info = Net.J(pg, "imageinfo", 0);
                if (info == null) continue;
                int w = Net.I(info, "width"), h = Net.I(info, "height");
                if (w < 1920 || w < h * 1.25 || w > h * 2.6) continue;      // yatay, büyük, aşırı panorama değil
                string lic = Net.S(info, "extmetadata", "LicenseShortName", "value");
                if (!Allowed(lic)) continue;
                string name = Net.S(pg, "title") ?? "";
                string title = Net.StripHtml(Net.S(info, "extmetadata", "ObjectName", "value"));
                string cats = Net.S(info, "extmetadata", "Categories", "value") ?? "";
                if (NotScenery.IsMatch(name) || (title != null && NotScenery.IsMatch(title)) || NotSceneryCat.IsMatch(cats)) continue;
                res.Add(new RemoteImage
                {
                    Source = key, Id = name.Replace("File:", ""),
                    Url = Net.S(info, "thumburl") ?? Net.S(info, "url"), ThumbUrl = SmallThumb(Net.S(info, "thumburl"), tw),
                    Title = string.IsNullOrEmpty(title) ? Path.GetFileNameWithoutExtension(name.Replace("File:", "")) : title,
                    Credit = Net.StripHtml(Net.S(info, "extmetadata", "Artist", "value")),
                    License = lic, LicenseUrl = Net.S(info, "extmetadata", "LicenseUrl", "value"),
                    PageUrl = Net.S(info, "descriptionurl"), Width = w, Height = h
                });
            }
            return res;
        }
    }

    // Commons'ta topluluk jürisinden geçmiş "seçkin" fotoğraflardan bir konu. Getirme başına TEK istek:
    // kategori ağacında (deepcat) rastgele bir sayfadan 30 aday + boyut/lisans bilgisi.
    class CommonsTopic : Source
    {
        readonly string[] cats; readonly int[] totals;

        public CommonsTopic(string key, string group, params string[] catsWithTotals) : base(key, group)
        {
            cats = catsWithTotals.Select(c => c.Substring(0, c.LastIndexOf(':'))).ToArray();
            totals = catsWithTotals.Select(c => int.Parse(c.Substring(c.LastIndexOf(':') + 1))).ToArray();
        }

        public override string Provider { get { return cats.Any(IsQuality) ? "Wikimedia Commons · Featured pictures + Quality images" : "Wikimedia Commons · Featured pictures"; } }
        public override string LicenseText { get { return "CC0 / CC BY / CC BY-SA"; } }

        static bool IsQuality(string cat) { return cat.StartsWith("Quality "); }

        public override List<RemoteImage> List(Net net, int want, Size need)
        {
            // büyük kategori daha sık seçilir. Kalite havuzu çok büyük ama seçkiden daha sıradan: dörtte bir ağırlık ve
            // konuda seçki de varsa toplamda seçkinin en çok 1,5 katı (seçki aşağı yukarı yarı yarıya kalır)
            int fp = cats.Select((c, k) => IsQuality(c) ? 0 : totals[k]).Sum();
            int qi = cats.Select((c, k) => IsQuality(c) ? totals[k] : 0).Sum();
            double qScale = fp > 0 && qi > 0 ? Math.Min(0.25, fp * 1.5 / qi) : 0.25;
            var weights = cats.Select((c, k) => Math.Max(1, IsQuality(c) ? (int)(totals[k] * qScale) : totals[k])).ToArray();
            int sum = weights.Sum(), r = R(sum), i = 0;
            while (i < cats.Length - 1 && r >= weights[i]) { r -= weights[i]; i++; }
            // alt kategori ağacı başka konuları da içerebilir (ör. su -> balıklar, manzara -> portre): insanları ve
            // (hayvan konuları dışında) hayvanları dışarıda bırak
            string pre = IsQuality(cats[i]) ? "Quality images of " : "Featured pictures of ";
            string q = "deepcat:\"" + cats[i] + "\" -deepcat:\"" + pre + "people\"" +
                       (Group == "animals" ? "" : " -deepcat:\"" + pre + "animals\"") + " filew:>1919";
            int offset = R(Math.Max(1, Math.Min(9900, totals[i] - 30)));
            var res = Commons.FromQuery(net, Key, Query(q, offset), need);
            if (res.Count == 0 && offset > 0) res = Commons.FromQuery(net, Key, Query(q, R(offset / 3 + 1)), need);   // tahmini sayı fazla geldiyse
            return res.OrderBy(x => R(1 << 30)).ToList();
        }

        static string Query(string q, int offset)
        {
            return "&generator=search&gsrnamespace=6&gsrlimit=30&gsroffset=" + offset + "&gsrsearch=" + Uri.EscapeDataString(q);
        }
    }

    // Wikimedia Commons günün fotoğrafı
    class PotdTopic : Source
    {
        public PotdTopic(string key) : base(key, "featured") { }
        public override string Provider { get { return "Wikimedia Commons · Picture of the day"; } }
        public override string LicenseText { get { return "CC0 / CC BY / CC BY-SA"; } }

        public override List<RemoteImage> List(Net net, int want, Size need)
        {
            // son 20 gün yerine rastgele bir 20 günlük dönem: arşiv yıllarca geriye gider
            int back = R(900);
            var titles = Enumerable.Range(0, 20).Select(d => "Template:Potd/" + DateTime.UtcNow.AddDays(-back - d).ToString("yyyy-MM-dd"));
            return Commons.FromQuery(net, Key, "&generator=images&gimlimit=50&titles=" + Uri.EscapeDataString(string.Join("|", titles)), need)
                .OrderBy(x => R(1 << 30)).ToList();
        }
    }

    // ================= Gözlemevleri (CC BY 4.0) =================

    // Arşiv sayfalarından (rastgele sayfa) görsel kimlikleri; ad ve atıf görselin kendi sayfasından okunur.
    class ObservatoryTopic : Source
    {
        readonly string provider, listing, cdn, defaultCredit; readonly int pages;

        public ObservatoryTopic(string key, string provider, string listing, int pages, string cdn, string defaultCredit) : base(key, "space")
        {
            this.provider = provider; this.listing = listing; this.pages = pages; this.cdn = cdn; this.defaultCredit = defaultCredit;
        }

        public override string Provider { get { return provider; } }
        public override string LicenseText { get { return "CC BY 4.0"; } }

        // şema, pusula, grafik, karşılaştırma gibi duvar kağıdına uymayan görseller
        static readonly Regex Skip = new Regex(@"\b(annotated|compass|chart|diagram|graph|spectrum|infographic|finder|comparison|timeline|logo|poster|artist.s impression|illustration|pair of|side by side|alignment|evaluation|engineering|test image|mirror segment|instrument|mosaic of)\b", RegexOptions.IgnoreCase);

        public override List<RemoteImage> List(Net net, int want, Size need)
        {
            string html;
            int page = 1 + R(pages);
            try { html = net.Get(page == 1 ? listing : listing + "page/" + page + "/"); }
            catch { html = net.Get(listing); }
            var ids = Regex.Matches(html, "/images/([a-z]{3,5}[0-9]{3,6}[a-z])/").Cast<Match>().Select(m => m.Groups[1].Value).Distinct().ToList();
            var home = new Uri(listing).GetLeftPart(UriPartial.Authority);
            return ids.OrderBy(x => R(1 << 30)).Select(id =>
            {
                var im = new RemoteImage
                {
                    Source = Key, Id = id, Url = cdn + "large/" + id + ".jpg", ThumbUrl = cdn + "thumb300y/" + id + ".jpg", Title = id, Credit = defaultCredit,
                    License = "CC BY 4.0", LicenseUrl = "https://creativecommons.org/licenses/by/4.0/", PageUrl = home + "/images/" + id + "/"
                };
                im.Fallbacks.Add(cdn + "publicationjpg/" + id + ".jpg");
                im.Fallbacks.Add(cdn + "wallpaper5/" + id + ".jpg");
                return im;
            }).ToList();
        }

        public override bool Complete(Net net, RemoteImage im)
        {
            try
            {
                string page = net.Get(im.PageUrl);
                var t = Regex.Match(page, "<h1[^>]*>(.*?)</h1>", RegexOptions.Singleline);
                if (t.Success) { string title = Net.StripHtml(t.Groups[1].Value); if (title.Length > 1 && title.Length < 200) im.Title = title; }
                if (Skip.IsMatch(im.Title)) return false;
                var m = Regex.Match(page, "class=\"credit\"[^>]*>\\s*(?:<p>)?(.*?)</(?:p|div)>", RegexOptions.Singleline);
                if (m.Success)
                {
                    string c = Net.StripHtml(m.Groups[1].Value);
                    if (c.Length > 2 && c.Length < 300) im.Credit = c;
                }
            }
            catch { }
            return true;
        }
    }

    // ================= Müzeler (kamu malı, CC0) =================

    // Konuya göre üç müzeden biri rastgele seçilir; sonuç vermezse sıradaki denenir.
    class MuseumTopic : Source
    {
        readonly string[] aic, cma, smk;

        public MuseumTopic(string key, string[] aic, string[] cma, string[] smk) : base(key, "art")
        {
            this.aic = aic; this.cma = cma; this.smk = smk;
        }

        public override string Provider { get { return "Art Institute of Chicago · Cleveland Museum of Art · SMK"; } }
        public override string LicenseText { get { return "CC0 / Public domain"; } }
        public override bool NeedsCredit { get { return false; } }

        public bool Has(string museum) { return (museum == "aic" ? aic : museum == "cma" ? cma : museum == "smk" ? smk : null) != null; }

        // Sunucusu hata döndüren müze (ör. kaldırılmış bir API: HTTP 410) bir süre denenmez: her indirmede boşuna istek
        // gönderilmesin. Bağlantı hataları (çevrimdışı) sayılmaz; internet gelince hemen yeniden denenir.
        static readonly Dictionary<string, DateTime> resting = new Dictionary<string, DateTime>();

        static bool Resting(string museum)
        {
            DateTime until;
            lock (resting) return resting.TryGetValue(museum, out until) && DateTime.Now < until;
        }

        // müze kayıtlarında tablo olmayan nesneler (kapak, el yazması sayfası, eskiz...)
        static readonly Regex NotPainting = new Regex(@"\b(cover|manuscript|folio|page|book|binding|leaf|fragment|study for|sketch|panel from|box|chest|tile|textile|fan|screen|screens|scroll|album|handscroll)\b", RegexOptions.IgnoreCase);
        static bool ArtOk(string title) { return string.IsNullOrEmpty(title) || !NotPainting.IsMatch(title); }

        public override List<RemoteImage> List(Net net, int want, Size need)
        {
            var tries = new Dictionary<string, Func<List<RemoteImage>>>();
            if (aic != null) tries["aic"] = () => Aic(net, Pick(aic), need);
            if (cma != null) tries["cma"] = () => Cma(net, Pick(cma));
            if (smk != null) tries["smk"] = () => Smk(net, Pick(smk), need);
            foreach (var museum in tries.Keys.Where(m => !Resting(m)).OrderBy(x => R(1 << 30)).ToList())
            {
                try { var r = tries[museum](); if (r.Count > 0) return r.OrderBy(x => R(1 << 30)).ToList(); }
                catch (RateLimitedException) { throw; }
                catch (HttpStatusException ex)
                {
                    // kalıcı görünen hatalar (4xx) yarım gün, sunucu arızaları (5xx) bir saat dinlendirilir
                    int hours = ex.Code < 500 ? 12 : 1;
                    lock (resting) resting[museum] = DateTime.Now.AddHours(hours);
                    Store.Log(Key + ": " + museum + " failed: " + ex.Message + " (skipped for " + hours + " h)");
                }
                catch (Exception ex) { Store.Log(Key + ": " + museum + " failed: " + ex.Message); }
            }
            return new List<RemoteImage>();
        }

        static string Who(string artist, string date) { return (string.IsNullOrEmpty(artist) ? "Unknown artist" : artist) + (string.IsNullOrEmpty(date) ? "" : ", " + date); }

        List<RemoteImage> Aic(Net net, string q, Size need)
        {
            var res = new List<RemoteImage>();
            var o = net.Json("https://api.artic.edu/api/v1/artworks/search?q=" + Uri.EscapeDataString(q) +
                "&query%5Bbool%5D%5Bmust%5D%5B%5D%5Bterm%5D%5Bis_public_domain%5D=true&query%5Bbool%5D%5Bmust%5D%5B%5D%5Bterm%5D%5Bartwork_type_title.keyword%5D=Painting" +
                "&fields=id,title,artist_title,date_display,image_id,thumbnail&limit=50&page=" + (1 + R(3)));
            int w = WantWidth(need);
            foreach (var it in Net.L(o, "data"))
            {
                string img = Net.S(it, "image_id");
                if (string.IsNullOrEmpty(img) || !Regex.IsMatch(img, "^[0-9a-f-]+$")) continue;
                int tw = Net.I(it, "thumbnail", "width"), th = Net.I(it, "thumbnail", "height");
                if (!Fits(tw, th) || tw < 2000 || !ArtOk(Net.S(it, "title"))) continue;
                res.Add(new RemoteImage
                {
                    Source = Key, Id = "aic" + Net.S(it, "id"), Url = "https://www.artic.edu/iiif/2/" + img + "/full/" + Math.Min(w, tw) + ",/0/default.jpg", ThumbUrl = "https://www.artic.edu/iiif/2/" + img + "/full/480,/0/default.jpg",
                    Title = Net.S(it, "title"), Credit = Who(Net.S(it, "artist_title"), Net.S(it, "date_display")) + " · Art Institute of Chicago",
                    License = "CC0", LicenseUrl = "https://creativecommons.org/publicdomain/zero/1.0/",
                    PageUrl = "https://www.artic.edu/artworks/" + Net.S(it, "id"), Width = tw, Height = th
                });
            }
            return res;
        }

        List<RemoteImage> Cma(Net net, string q)
        {
            var res = new List<RemoteImage>();
            var o = net.Json("https://openaccess-api.clevelandart.org/api/artworks/?cc0=1&has_image=1&type=Painting&limit=80&skip=" + R(30) + "&q=" + Uri.EscapeDataString(q));
            foreach (var it in Net.L(o, "data"))
            {
                if (Net.S(it, "share_license_status") != "CC0") continue;
                string url = Net.S(it, "images", "print", "url");
                int w = Net.I(it, "images", "print", "width"), h = Net.I(it, "images", "print", "height");
                if (url == null || !Fits(w, h) || !ArtOk(Net.S(it, "title"))) continue;
                var creators = Net.L(it, "creators");
                string artist = creators.Count > 0 ? Net.S(creators[0], "description") : null;
                if (artist != null) { int p = artist.IndexOf(" ("); if (p > 0) artist = artist.Substring(0, p); }
                res.Add(new RemoteImage
                {
                    Source = Key, Id = "cma" + Net.S(it, "id"), Url = url, ThumbUrl = Net.S(it, "images", "web", "url"), Title = Net.S(it, "title"), Credit = Who(artist, Net.S(it, "creation_date")) + " · Cleveland Museum of Art",
                    License = "CC0", LicenseUrl = "https://creativecommons.org/publicdomain/zero/1.0/", PageUrl = Net.S(it, "url"), Width = w, Height = h
                });
            }
            return res;
        }

        List<RemoteImage> Smk(Net net, string q, Size need)
        {
            var res = new List<RemoteImage>();
            var o = net.Json("https://api.smk.dk/api/v1/art/search/?keys=" + Uri.EscapeDataString(q) +
                "&filters=%5Bhas_image:true%5D,%5Bpublic_domain:true%5D&offset=" + R(60) + "&rows=40&lang=en");
            int ww = WantWidth(need);
            foreach (var it in Net.L(o, "items"))
            {
                if (Net.S(it, "public_domain") != "True") continue;
                if (!Net.L(it, "object_names").Cast<object>().Any(n => Net.S(n, "name") == "Painting")) continue;
                string iiif = Net.S(it, "image_iiif_id");
                int w = Net.I(it, "image_width"), h = Net.I(it, "image_height");
                string title = Net.S(it, "titles", 0, "title");
                if (string.IsNullOrEmpty(iiif) || !Fits(w, h) || !ArtOk(title)) continue;
                res.Add(new RemoteImage
                {
                    Source = Key, Id = "smk" + Net.S(it, "object_number"), Url = iiif + "/full/" + Math.Min(ww, w) + ",/0/default.jpg", ThumbUrl = iiif + "/full/480,/0/default.jpg", Title = title,
                    Credit = Who(Net.S(it, "production", 0, "creator"), Net.S(it, "production_date", 0, "period")) + " · SMK",
                    License = "Public domain", LicenseUrl = "https://creativecommons.org/publicdomain/zero/1.0/",
                    PageUrl = "https://open.smk.dk/artwork/image/" + Net.S(it, "object_number"), Width = w, Height = h
                });
            }
            return res;
        }
    }

    // İndirir, doğrular (yatay, yeterli boyut) ve ekrana göre optimize eder.
    static class Fetcher
    {
        public static string SafeName(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s ?? "") sb.Append(char.IsLetterOrDigit(c) && c < 128 || c == '-' || c == '_' ? c : '_');
            string r = sb.ToString();
            return r.Length > 60 ? r.Substring(0, 60) : r;
        }

        // Latin dışı adlar aynı güvenli ada dönüşebilir: kimliğin kısa özetini ekle ki dosyalar çakışmasın
        public static string FileFor(string dir, RemoteImage im)
        {
            string safe = SafeName(im.Id);
            if (safe != im.Id)
                using (var md5 = System.Security.Cryptography.MD5.Create())
                    safe = safe.Substring(0, Math.Min(40, safe.Length)) + "_" + BitConverter.ToString(md5.ComputeHash(Encoding.UTF8.GetBytes(im.Id))).Replace("-", "").Substring(0, 8).ToLowerInvariant();
            return Path.Combine(dir, im.Source + "_" + safe + ".jpg");
        }

        // want adet yeni görsel indirir; indirilen dosya yollarını döner. banned: kullanıcının "bunu gösterme" dediği dosya adları.
        // previewDir verilirse yalnızca küçük önizleme indirilir (az veri); tam boyut sonra FetchFull ile gelir.
        public static List<string> Fetch(Source src, Net net, int want, string dir, Size need, Action<string> log, Func<string, bool> banned = null, string previewDir = null)
        {
            Directory.CreateDirectory(previewDir ?? dir);
            var got = new List<string>();
            var list = src.List(net, want, need);       // RateLimitedException yukarı iletilir
            // Aynı hata art arda üç kez gelirse (ör. sunucu bütün indirmelere HTTP 403 veriyor) listenin kalanı denenmez:
            // eskiden 40 görselin hepsi tek tek deneniyor, hepsi aynı hatayla atlanıyordu.
            string lastErr = null; int sameErr = 0;
            foreach (var im in list)
            {
                if (got.Count >= want) break;
                if (sameErr >= 3) { if (log != null) log("stopped: the same error three times in a row (" + lastErr + ")"); break; }
                if (string.IsNullOrEmpty(im.Url) || string.IsNullOrEmpty(im.Id)) continue;
                string file = FileFor(dir, im);
                string target = previewDir == null ? file : Path.Combine(previewDir, Path.GetFileName(file));
                if (File.Exists(file) || File.Exists(target) || (banned != null && banned(Path.GetFileName(file)))) continue;
                if (previewDir != null && string.IsNullOrEmpty(im.ThumbUrl)) continue;
                try
                {
                    if (!src.Complete(net, im)) { if (log != null) log("skipped (not a wallpaper): " + im.Title); continue; }
                    if (previewDir != null)
                    {
                        var thumb = net.GetImage(im.ThumbUrl);
                        sameErr = 0;
                        if (!SaveThumb(thumb, target, log)) continue;
                        WriteMeta(target, im, true);
                        got.Add(target);
                        if (log != null) log("preview: " + (im.Title ?? im.Id));
                        continue;
                    }
                    byte[] data = null;
                    Exception last = null;
                    foreach (var url in new[] { im.Url }.Concat(im.Fallbacks))
                    {
                        try { data = net.GetImage(url); break; }
                        catch (RateLimitedException) { throw; }
                        catch (Exception ex) { last = ex; }
                    }
                    if (data == null) throw last ?? new Exception("no data");
                    sameErr = 0;
                    if (!SaveOptimized(data, file, need, log)) continue;
                    WriteMeta(file, im);
                    got.Add(file);
                    if (log != null) log("downloaded: " + (im.Title ?? im.Id));
                }
                catch (RateLimitedException) { if (got.Count > 0) break; throw; }
                catch (Exception ex)
                {
                    string host = "";
                    try { host = " [" + new Uri(previewDir != null ? im.ThumbUrl : im.Url).Host + "]"; } catch { }
                    // 404 / 410 tek tek görsellere özgüdür (silinmiş dosya), sunucunun hepsini reddettiğini göstermez: sayılmaz
                    var hs = ex as HttpStatusException;
                    if (hs != null && (hs.Code == 404 || hs.Code == 410)) { }
                    else if (ex.Message == lastErr) sameErr++; else { lastErr = ex.Message; sameErr = 1; }
                    if (log != null) log("skipped (" + (im.Title ?? im.Id) + ")" + host + ": " + ex.Message);
                }
            }
            return got;
        }

        // Yatay değilse ya da çok küçükse false. Ekrandan büyükse ekranın ihtiyacına küçültür (disk tasarrufu).
        static bool SaveOptimized(byte[] data, string file, Size need, Action<string> log)
        {
            using (var ms = new MemoryStream(data))
            using (var img = Image.FromStream(ms, false, false))   // başlığı oku, henüz tüm görüntüyü açma
            {
                int w = img.Width, h = img.Height;
                if ((long)w * h > 120L * 1000 * 1000) { if (log != null) log("too many pixels"); return false; }  // sıkıştırma bombasına karşı
                if (w < h * 1.2) { if (log != null) log("portrait/square skipped"); return false; }
                if (w > h * 2.6) { if (log != null) log("panorama skipped"); return false; }   // ekranı doldurmak için aşırı kırpılırdı
                if (w < 1600) { if (log != null) log("too small (" + w + "x" + h + ")"); return false; }
                double sc = Math.Min(1.0, Math.Max((double)need.Width / w, (double)need.Height / h));
                int nw = (int)Math.Ceiling(w * sc), nh = (int)Math.Ceiling(h * sc);
                using (var b = new Bitmap(nw, nh, PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(b))
                    using (var ia = new ImageAttributes())
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        ia.SetWrapMode(WrapMode.TileFlipXY);
                        g.DrawImage(img, new Rectangle(0, 0, nw, nh), 0, 0, w, h, GraphicsUnit.Pixel, ia);
                    }
                    var enc = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
                    var ps = new EncoderParameters(1);
                    ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 95L);
                    string tmp = file + ".tmp";
                    b.Save(tmp, enc, ps);
                    File.Move(tmp, file);
                }
            }
            return true;
        }

        // Önizleme: yatay olduğunu doğrula, en çok 640 px genişlikte yeniden kodla (gizli bilgiler silinir)
        static bool SaveThumb(byte[] data, string file, Action<string> log)
        {
            using (var ms = new MemoryStream(data))
            using (var img = Image.FromStream(ms, false, false))
            {
                int w = img.Width, h = img.Height;
                if (w < h * 1.2 || w > h * 2.6) { if (log != null) log("preview skipped (not landscape)"); return false; }
                int nw = Math.Min(640, w), nh = Math.Max(1, (int)Math.Round(h * (double)nw / w));
                using (var b = new Bitmap(nw, nh, PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(b))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(img, new Rectangle(0, 0, nw, nh));
                    }
                    var enc = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
                    var ps = new EncoderParameters(1);
                    ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 88L);
                    string tmp = file + ".tmp";
                    b.Save(tmp, enc, ps);
                    File.Move(tmp, file);
                }
            }
            return true;
        }

        // Önizlemesi olan görselin tam boyutunu indir (önizlemenin .meta dosyasındaki adreslerden). Başarıda tam dosyanın yolunu döner.
        public static string FetchFull(string previewFile, string fullFile, Net net, Size need, Action<string> log)
        {
            var meta = ReadMeta(previewFile);
            string url; meta.TryGetValue("tam", out url);
            if (string.IsNullOrEmpty(url)) throw new Exception("no full url");
            string fb; meta.TryGetValue("yedek", out fb);
            var urls = new[] { url }.Concat((fb ?? "").Split(new[] { " | " }, StringSplitOptions.RemoveEmptyEntries)).ToList();
            byte[] data = null; Exception last = null;
            foreach (var u in urls)
            {
                try { data = net.GetImage(u); break; }
                catch (RateLimitedException) { throw; }
                catch (Exception ex) { last = ex; }
            }
            if (data == null) throw last ?? new Exception("no data");
            Directory.CreateDirectory(Path.GetDirectoryName(fullFile));
            if (!SaveOptimized(data, fullFile, need, log)) throw new Exception("image rejected");
            // atıf bilgileri tam dosyaya taşınır; indirme adresleri artık gerekmez
            File.WriteAllLines(fullFile + ".meta", File.ReadAllLines(previewFile + ".meta", Encoding.UTF8).Where(l => !l.StartsWith("tam=") && !l.StartsWith("yedek=")), Encoding.UTF8);
            return fullFile;
        }

        static void WriteMeta(string file, RemoteImage im, bool preview = false)
        {
            var lines = new List<string>
            {
                "kaynak=" + im.Source, "baslik=" + Clean(im.Title), "emek=" + Clean(im.Credit),
                "lisans=" + Clean(im.License), "lisansurl=" + SafeUrl(im.LicenseUrl), "sayfa=" + SafeUrl(im.PageUrl)
            };
            if (preview)
            {
                lines.Add("tam=" + SafeUrl(im.Url));
                lines.Add("yedek=" + string.Join(" | ", im.Fallbacks.Select(SafeUrl).Where(u => u != "")));
            }
            File.WriteAllLines(file + ".meta", lines, Encoding.UTF8);
        }

        // Dışarıdan gelen metin: denetim ve yön değiştirme karakterleri silinir, uzunluk sınırlanır (arayüz ve masaüstü yazısı için)
        public static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (char c in s) sb.Append(char.IsControl(c) || (c >= '‪' && c <= '‮') || (c >= '⁦' && c <= '⁩') ? ' ' : c);
            string r = Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
            return r.Length > 200 ? r.Substring(0, 199) + "…" : r;
        }

        // yalnızca https/http web bağlantıları saklanır
        public static string SafeUrl(string s)
        {
            Uri u;
            if (string.IsNullOrEmpty(s) || !Uri.TryCreate(s.Trim(), UriKind.Absolute, out u)) return "";
            if (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp) return "";
            return u.AbsoluteUri.Length > 500 ? "" : u.AbsoluteUri;
        }

        public static Dictionary<string, string> ReadMeta(string file)
        {
            var d = new Dictionary<string, string>();
            string m = file + ".meta";
            if (!File.Exists(m)) return d;
            foreach (var line in File.ReadAllLines(m, Encoding.UTF8))
            {
                int eq = line.IndexOf('=');
                if (eq > 0) d[line.Substring(0, eq)] = line.Substring(eq + 1);
            }
            return d;
        }
    }
}
