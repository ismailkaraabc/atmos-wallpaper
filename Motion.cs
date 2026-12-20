using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace Wallpaper3D
{
    // Hareket haritası ve iki yüzeyli katman üretimi.
    // Derinlik doğrudan hareket olarak kullanılırsa nesnelerin içi esner (ev sağa sola yatar, ağaç şişer). Hareket haritası
    // her nesneyi sabit tutar (tek parça, dik kayar); eğim yalnızca tutarlı düzlemlerde (yer, yol, su, uzayan duvar) kalır.
    static partial class Depth
    {
        // En yüksek derinlik gücünde, derinlik farkı 1 için kayma / genişlik (GLView.Layout'taki katsayı ile aynı olmalı)
        public const float LayerTravel = 0.036f;

        static float Sm(float v, float a, float b) { return Math.Max(0, Math.Min(1, (v - a) / (b - a))); }

        // (2r+1) pencerede en büyük / en küçük (ayrılabilir)
        static byte[] MinMax(byte[] s, int w, int h, int r, bool max)
        {
            var t = new byte[w * h]; var o = new byte[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int x0 = Math.Max(0, x - r), x1 = Math.Min(w - 1, x + r); byte m = s[y * w + x0];
                    for (int k = x0 + 1; k <= x1; k++) { byte q = s[y * w + k]; if (max ? q > m : q < m) m = q; }
                    t[y * w + x] = m;
                }
            for (int y = 0; y < h; y++)
            {
                int y0 = Math.Max(0, y - r), y1 = Math.Min(h - 1, y + r);
                for (int x = 0; x < w; x++)
                {
                    byte m = t[y0 * w + x];
                    for (int k = y0 + 1; k <= y1; k++) { byte q = t[k * w + x]; if (max ? q > m : q < m) m = q; }
                    o[y * w + x] = m;
                }
            }
            return o;
        }

        static byte[] Median(byte[] s, int w, int h, int r)
        {
            var o = new byte[w * h]; var buf = new byte[(2 * r + 1) * (2 * r + 1)];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int c = 0;
                    for (int dy = -r; dy <= r; dy++)
                    {
                        int yy = Math.Max(0, Math.Min(h - 1, y + dy));
                        for (int dx = -r; dx <= r; dx++) buf[c++] = s[yy * w + Math.Max(0, Math.Min(w - 1, x + dx))];
                    }
                    Array.Sort(buf, 0, c);
                    o[y * w + x] = buf[c / 2];
                }
            return o;
        }

        static byte[] ToBytes(float[] v)
        {
            var o = new byte[v.Length];
            for (int i = 0; i < v.Length; i++) o[i] = (byte)(Math.Max(0, Math.Min(1, v[i])) * 255);
            return o;
        }

        // Tutarlı eğim: pencere içinde eğim yönü ve büyüklüğü aynı (düzlem). Yaprak yığını gibi inişli çıkışlı yerler tutarsızdır.
        static float[] RampMask(float[] d, int w, int h)
        {
            int n = w * h;
            var gx = new float[n]; var gy = new float[n]; var gm = new float[n];
            const float lim = 0.02f;   // kırılmalar eğim sayılmaz
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    if (x > 0 && x < w - 1) gx[i] = Math.Max(-lim, Math.Min(lim, (d[i + 1] - d[i - 1]) / 2));
                    if (y > 0 && y < h - 1) gy[i] = Math.Max(-lim, Math.Min(lim, (d[i + w] - d[i - w]) / 2));
                    gm[i] = (float)Math.Sqrt(gx[i] * gx[i] + gy[i] * gy[i]);
                }
            // 1) yer: aşağıya doğru yaklaşan tutarlı eğim, görüntünün alt kenarına bağlı
            var mx = BoxMean(gx, w, h, 7); var my = BoxMean(gy, w, h, 7); var tot = BoxMean(gm, w, h, 7);
            var g = new float[n]; var lab = new float[n]; var stack = new Stack<int>();
            for (int i = 0; i < n; i++)
            {
                float mag = (float)Math.Sqrt(mx[i] * mx[i] + my[i] * my[i]);
                g[i] = my[i] > Math.Abs(mx[i]) * 0.7f ? Sm(mag / (tot[i] + 1e-5f), 0.55f, 0.8f) * Sm(mag, 0.0012f, 0.0025f) : 0;
            }
            for (int x = 0; x < w; x++) { int i = (h - 1) * w + x; if (g[i] > 0.5f) { lab[i] = 1; stack.Push(i); } }
            while (stack.Count > 0)
            {
                int i = stack.Pop(), x = i % w, y = i / w;
                if (x > 0 && lab[i - 1] == 0 && g[i - 1] > 0.5f) { lab[i - 1] = 1; stack.Push(i - 1); }
                if (x < w - 1 && lab[i + 1] == 0 && g[i + 1] > 0.5f) { lab[i + 1] = 1; stack.Push(i + 1); }
                if (y > 0 && lab[i - w] == 0 && g[i - w] > 0.5f) { lab[i - w] = 1; stack.Push(i - w); }
                if (y < h - 1 && lab[i + w] == 0 && g[i + w] > 0.5f) { lab[i + w] = 1; stack.Push(i + w); }
            }
            var labS = BoxMean(lab, w, h, 2);
            // 2) uzayan düz yüzey (çit, duvar): geniş pencerede çok tutarlı ve belirgin eğim
            mx = BoxMean(gx, w, h, 14); my = BoxMean(gy, w, h, 14); tot = BoxMean(gm, w, h, 14);
            var ramp = new float[n];
            for (int i = 0; i < n; i++)
            {
                float mag = (float)Math.Sqrt(mx[i] * mx[i] + my[i] * my[i]);
                float wall = Sm(mag / (tot[i] + 1e-5f), 0.85f, 0.95f) * Sm(mag, 0.003f, 0.005f);
                ramp[i] = Math.Max(g[i] * labS[i], wall);
            }
            var rb = Median(ToBytes(ramp), w, h, 3);
            for (int i = 0; i < n; i++) ramp[i] = rb[i] / 255f;
            return ramp;
        }

        // min  sum wd (M-D)^2 + sum w_pq (M_p-M_q)^2   (eşlenik gradyan; wx: sağdaki, wy: alttaki komşuyla bağ)
        static void Solve(double[] D, double[] wd, double[] wx, double[] wy, double[] x, int w, int h, int iters)
        {
            int n = w * h;
            var diag = new double[n]; var r = new double[n]; var z = new double[n]; var p = new double[n]; var Ap = new double[n];
            for (int i = 0; i < n; i++) diag[i] = wd[i];
            for (int y = 0; y < h; y++)
                for (int xx = 0; xx < w; xx++)
                {
                    int i = y * w + xx;
                    if (xx < w - 1) { diag[i] += wx[i]; diag[i + 1] += wx[i]; }
                    if (y < h - 1) { diag[i] += wy[i]; diag[i + w] += wy[i]; }
                }
            Action<double[], double[]> A = (M, o) =>
            {
                for (int i = 0; i < n; i++) o[i] = wd[i] * M[i];
                for (int y = 0; y < h; y++)
                    for (int xx = 0; xx < w; xx++)
                    {
                        int i = y * w + xx;
                        if (xx < w - 1) { double dx = wx[i] * (M[i + 1] - M[i]); o[i + 1] += dx; o[i] -= dx; }
                        if (y < h - 1) { double dy = wy[i] * (M[i + w] - M[i]); o[i + w] += dy; o[i] -= dy; }
                    }
            };
            A(x, Ap);
            double rz = 0;
            for (int i = 0; i < n; i++) { r[i] = wd[i] * D[i] - Ap[i]; z[i] = r[i] / diag[i]; p[i] = z[i]; rz += r[i] * z[i]; }
            for (int it = 0; it < iters && rz > 1e-10; it++)
            {
                A(p, Ap);
                double pAp = 0; for (int i = 0; i < n; i++) pAp += p[i] * Ap[i];
                double a = rz / Math.Max(pAp, 1e-30), rz2 = 0;
                for (int i = 0; i < n; i++) { x[i] += a * p[i]; r[i] -= a * Ap[i]; z[i] = r[i] / diag[i]; rz2 += r[i] * z[i]; }
                double b = rz2 / rz; rz = rz2;
                for (int i = 0; i < n; i++) p[i] = z[i] + b * p[i];
            }
        }

        // d8: derinlik (0 uzak, 255 yakın). Dönen: aynı boyutta hareket haritası.
        public static byte[] MotionMap(byte[] d8, int W, int H)
        {
            int N = W * H;
            var hist = new int[256]; for (int i = 0; i < N; i++) hist[d8[i]]++;
            int lo = 0, hi = 255, cum = 0;
            for (int i = 0; i < 256; i++) { cum += hist[i]; if (cum >= N * 0.01) { lo = i; break; } }
            cum = 0; for (int i = 0; i < 256; i++) { cum += hist[i]; if (cum >= N * 0.99) { hi = i; break; } }
            float span = Math.Max(hi - lo, 1);
            var Dn = new float[N];
            for (int i = 0; i < N; i++) Dn[i] = Math.Max(0, Math.Min(1, (d8[i] - lo) / span));

            // yapı ölçeği: 320 piksel genişlik (yaprak arası delikler bölge sınırı sayılmaz)
            int w = Math.Min(320, W), h = Math.Max(1, w * H / W), n = w * h;
            var small = new float[n];
            for (int y = 0; y < h; y++)
            {
                int y0 = y * H / h, y1 = Math.Max(y0 + 1, (y + 1) * H / h);
                for (int x = 0; x < w; x++)
                {
                    int x0 = x * W / w, x1 = Math.Max(x0 + 1, (x + 1) * W / w); float s = 0;
                    for (int yy = y0; yy < y1; yy++) for (int xx = x0; xx < x1; xx++) s += Dn[yy * W + xx];
                    small[y * w + x] = s / ((x1 - x0) * (y1 - y0));
                }
            }
            var db = Median(ToBytes(small), w, h, 2);
            var d = new float[n]; for (int i = 0; i < n; i++) d[i] = db[i] / 255f;
            var ramp = RampMask(d, w, h);

            // gerçek kırılmada bağ kopar: kenar keskin, karşıtlık tam kalır
            var emax = MinMax(db, w, h, 1, true); var emin = MinMax(db, w, h, 1, false);
            var g = new double[n];
            for (int i = 0; i < n; i++) { double e = (emax[i] - emin[i]) / 255.0 / 0.05; g[i] = Math.Exp(-e * e); }
            var D = new double[n]; var m = new double[n]; var wd = new double[n];
            var fx = new double[n]; var fy = new double[n]; var wx = new double[n]; var wy = new double[n];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    D[i] = m[i] = d[i]; wd[i] = 1 + 30 * ramp[i];
                    if (x < w - 1) fx[i] = (1 - Math.Max(ramp[i], ramp[i + 1])) * Math.Min(g[i], g[i + 1]);
                    if (y < h - 1) fy[i] = (1 - Math.Max(ramp[i], ramp[i + w])) * Math.Min(g[i], g[i + w]);
                }
            // toplam değişim (parça parça sabit) çözümü: yinelemeli yeniden ağırlıklandırma
            const double lam = 0.6, eps = 0.002;
            for (int it = 0; it < 8; it++)
            {
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        if (x < w - 1) wx[i] = lam * fx[i] / (Math.Abs(m[i + 1] - m[i]) + eps) + 1e-4;
                        if (y < h - 1) wy[i] = lam * fy[i] / (Math.Abs(m[i + w] - m[i]) + eps) + 1e-4;
                    }
                Solve(D, wd, wx, wy, m, w, h, 300);
            }
            var ms = new float[n]; for (int i = 0; i < n; i++) ms[i] = (float)Math.Max(0, Math.Min(1, m[i]));
            var up = Upsample(ms, w, h, W, H);
            // kırılmalar ince derinlik haritasındaki kenara oturtulur. Kılavuz: yaprak arası delikleri kapatılmış derinlik
            // (delikler geri gelmesin; ince siluet sonra fotoğraftan alınır)
            int rc = Math.Max(2, W / 250);
            var gcb = MinMax(MinMax(ToBytes(Dn), W, H, rc, true), W, H, rc, false);
            var gc = new float[N]; for (int i = 0; i < N; i++) gc[i] = gcb[i] / 255f;
            var q = Guided(gc, up, W, H, Math.Max(4, W / 160), 1e-4f);
            return MinMax(MinMax(ToBytes(q), W, H, 3, true), W, H, 3, false);
        }

        static string MotionFile(string depthPng)
        {
            return depthPng.EndsWith("_g.png", StringComparison.OrdinalIgnoreCase) ? depthPng.Substring(0, depthPng.Length - 6) + "_m.png" : depthPng + ".m.png";
        }

        public static Bitmap MotionBitmap(Bitmap depth)
        {
            int W = depth.Width, H = depth.Height;
            var px = GetPixels(depth);
            var d8 = new byte[W * H];
            for (int i = 0; i < d8.Length; i++) d8[i] = (byte)((px[i] >> 16) & 255);
            var m = MotionMap(d8, W, H);
            for (int i = 0; i < px.Length; i++) px[i] = unchecked((int)0xFF000000) | (m[i] << 16) | (m[i] << 8) | m[i];
            return ToBitmap(px, W, H);
        }

        // Derinlik dosyasının hareket haritası. İlk istekte hesaplanır, derinliğin yanına (_m.png) kaydedilir.
        public static Bitmap LoadMotion(string depthPng)
        {
            string mf = MotionFile(depthPng);
            try
            {
                if (File.Exists(mf) && File.GetLastWriteTimeUtc(mf) >= File.GetLastWriteTimeUtc(depthPng))
                    using (var b = new Bitmap(mf)) return new Bitmap(b);
            }
            catch { }
            Bitmap res;
            using (var src = new Bitmap(depthPng)) res = MotionBitmap(src);
            try
            {
                string tmp = mf + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
                res.Save(tmp, ImageFormat.Png);
                try { if (File.Exists(mf)) File.Delete(mf); File.Move(tmp, mf); }
                finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
            }
            catch { }
            return res;
        }

        // ================= İki yüzeyli katmanlar =================
        // Şerit yalnızca gerçek derinlik kırılmasının yakın yanındadır; genişliği o kırılmanın açabileceği en büyük aralıktır.
        // layerPng: RGB = doldurulmuş arka plan (şerit dışında fotoğrafın aynısı), A = ön yüzey maskesi.
        // bgDepthPng: R = arka yüzey derinliği, G = dolgu ağırlığı, B = ön yüzey derinliği.
        // Belirgin bir kırılma yoksa false döner (tek yüzey yeterlidir).
        public static bool BuildLayers(string photoPath, string depthPng, string layerPng, string bgDepthPng, string tmpDir)
        {
            using (var guide = Images.Load(photoPath, 1280))
            using (var motion = LoadMotion(depthPng))
            {
                int W = guide.Width, H = guide.Height, n = W * H;
                var M8 = new byte[n];
                using (var mres = new Bitmap(motion, W, H))
                {
                    var mp = GetPixels(mres);
                    for (int i = 0; i < n; i++) M8[i] = (byte)((mp[i] >> 16) & 255);
                }
                var gp = GetPixels(guide);
                var I = Luma(gp);

                // yarı çözünürlükte: her piksele en yakın kırılmanın uzak (F) ve yakın (Nr) derinliği ile uzaklığı
                const int TAU = 20;
                int w2 = Math.Max(1, W / 2), h2 = Math.Max(1, H / 2), n2 = w2 * h2;
                var m2 = new byte[n2];
                for (int y = 0; y < h2; y++)
                    for (int x = 0; x < w2; x++)
                    {
                        int i = Math.Min(H - 2, y * 2) * W + Math.Min(W - 2, x * 2);
                        m2[y * w2 + x] = (byte)((M8[i] + M8[i + 1] + M8[i + W] + M8[i + W + 1] + 2) / 4);
                    }
                var mxh = MinMax(m2, w2, h2, 2, true); var mnh = MinMax(m2, w2, h2, 2, false);
                var Fh = new byte[n2]; var Nh = new byte[n2]; var dist = new int[n2]; var queue = new Queue<int>();
                for (int i = 0; i < n2; i++)
                {
                    if (mxh[i] - mnh[i] > TAU) { Fh[i] = mnh[i]; Nh[i] = mxh[i]; dist[i] = 0; queue.Enqueue(i); }
                    else dist[i] = -1;
                }
                int maxDist = (int)(LayerTravel * W * 2.8f / 2) + 12;
                while (queue.Count > 0)
                {
                    int i = queue.Dequeue(); if (dist[i] >= maxDist) continue;
                    int x = i % w2, y = i / w2;
                    for (int k = 0; k < 4; k++)
                    {
                        int xx = x + (k == 0 ? 1 : k == 1 ? -1 : 0), yy = y + (k == 2 ? 1 : k == 3 ? -1 : 0);
                        if (xx < 0 || yy < 0 || xx >= w2 || yy >= h2) continue;
                        int j = yy * w2 + xx; if (dist[j] >= 0) continue;
                        dist[j] = dist[i] + 1; Fh[j] = Fh[i]; Nh[j] = Nh[i]; queue.Enqueue(j);
                    }
                }
                var distF = new float[n2]; for (int i = 0; i < n2; i++) distF[i] = dist[i] < 0 ? 1e6f : dist[i] * 2f;
                var t = Upsample(distF, w2, h2, W, H);

                var M = new float[n]; var F = new float[n]; var ws = new float[n]; var a0 = new float[n]; var near = new bool[n];
                for (int y = 0; y < H; y++)
                    for (int x = 0; x < W; x++)
                    {
                        int i = y * W + x, j = Math.Min(h2 - 1, y / 2) * w2 + Math.Min(w2 - 1, x / 2);
                        M[i] = M8[i] / 255f; F[i] = Fh[j] / 255f;
                        if (dist[j] < 0) continue;
                        float Nr = Nh[j] / 255f;
                        float S = LayerTravel * W * Math.Max(Nr - F[i], 0);            // bu kırılmanın açabileceği en büyük aralık
                        if (!(M[i] > (F[i] + Nr) / 2 && t[i] <= 2.8f * S + 12)) continue;
                        near[i] = true;
                        ws[i] = Math.Max(0, Math.Min(1, (1.3f * S + 8 - t[i]) / (0.3f * S + 2)));     // arka yüzey: açılabilecek şeritte ayrı, sonra söner
                        a0[i] = Math.Max(0, Math.Min(1, (2.8f * S + 12 - t[i]) / (0.3f * S + 2)));    // ön maske: arka şeridin erişemeyeceği derinlikte söner
                    }
                // Maske dışarı doğru 4 piksel taşırılır, sonra fotoğrafın kenarına oturtulur. Hareket haritasının kenarı birkaç
                // piksel basamaklıdır; maske nesnenin içinde kalırsa basamaklar nesnede çentik olarak görünür. Dışarı taşan
                // ince pay ise nesneyle birlikte kayar ve göze batmaz.
                var a0d = MinMax(ToBytes(a0), W, H, 4, true);
                var a0f = new float[n]; for (int i = 0; i < n; i++) a0f[i] = a0d[i] / 255f;
                var alpha = Guided(I, a0f, W, H, Math.Max(5, W / 256), 1e-3f);
                for (int i = 0; i < n; i++) alpha[i] = Math.Max(0, Math.Min(1, (alpha[i] - 0.2f) / 0.6f));

                var bandB = new byte[n]; for (int i = 0; i < n; i++) bandB[i] = ws[i] > 0 ? (byte)255 : (byte)0;
                bandB = MinMax(bandB, W, H, 3, true);
                var hole = new float[n]; var fringe = new float[n]; int holes = 0;
                for (int i = 0; i < n; i++)
                {
                    if (alpha[i] > 0.004f && !near[i]) fringe[i] = 1;     // kenarın uzak yanındaki yaprak ucu payı
                    if (bandB[i] > 127 || fringe[i] > 0) { hole[i] = 1; holes++; }
                }
                if ((double)holes / n < 0.004) return false;   // belirgin kırılma yok

                var fill = BoxMean(hole, W, H, 2);
                for (int i = 0; i < n; i++) fill[i] = Math.Max(0, Math.Min(1, fill[i] * 2 - 0.5f)) * hole[i];
                var wsb = BoxMean(ws, W, H, 2);
                var Db = new float[n];
                for (int i = 0; i < n; i++) Db[i] = M[i] + (Math.Min(F[i], M[i]) - M[i]) * Math.Max(wsb[i], fringe[i]);
                var dbs = BoxMean(Db, W, H, 3);
                for (int i = 0; i < n; i++) if (hole[i] > 0) Db[i] = dbs[i];
                // ön yüzey derinliği: maskenin içinde hareket haritası, dışında kenardan dışarı uzatılmış
                // Dışarıda basamak kalmamalı: maskedeki derinlik bütün görüntüye yumuşakça yayılır. Böylece ön yüzey her yerde
                // süreklidir ve gölgelendirici onu piksel piksel karar vermeden (bulundu / bulunamadı) izleyebilir.
                var outside = new float[n];
                for (int i = 0; i < n; i++) outside[i] = a0[i] > 0 ? 0 : 1;
                // Maskenin içinde kenara doğru hareket haritası yumuşak bir geçişle uzak değere iner; ön yüzey o geçişi
                // izlerse kenar pikselleri daha az kayar ve kenar basamak basamak buruşur. Kenardaki değer içeriden alınır.
                var mNear = MinMax(M8, W, H, 4, true);
                var mIn = new float[n]; for (int i = 0; i < n; i++) mIn[i] = mNear[i] / 255f;
                var Df = PushPull(mIn, outside, W, H);
                for (int pass = 0; pass < 2; pass++)
                {
                    var sm = BoxMean(Df, W, H, 4);
                    for (int i = 0; i < n; i++) if (a0[i] <= 0) Df[i] = sm[i];
                }

                // dolgu rengi
                var rr = new float[n]; var gg = new float[n]; var bb = new float[n];
                for (int i = 0; i < n; i++) { rr[i] = ((gp[i] >> 16) & 255) / 255f; gg[i] = ((gp[i] >> 8) & 255) / 255f; bb[i] = (gp[i] & 255) / 255f; }
                if (InpaintAvailable)
                {
                    if (!Verify(Path.Combine(DepthDir, "lama_fp32.onnx"), InpaintModelSha)) throw new Exception("inpaint model fingerprint mismatch");
                    InpaintTiles(rr, gg, bb, (float[])hole.Clone(), W, H, tmpDir);
                }
                else
                {
                    // model yoksa: renkleri çevreden yumuşakça doldur (şerit dar olduğu için çoğu sahnede yeterli)
                    rr = PushPull(rr, hole, W, H); gg = PushPull(gg, hole, W, H); bb = PushPull(bb, hole, W, H);
                }

                var outPx = new int[n]; var dpx = new int[n];
                for (int i = 0; i < n; i++)
                {
                    int c = fill[i] > 0
                        ? (Math.Max(0, Math.Min(255, (int)(rr[i] * 255 + 0.5f))) << 16) | (Math.Max(0, Math.Min(255, (int)(gg[i] * 255 + 0.5f))) << 8) | Math.Max(0, Math.Min(255, (int)(bb[i] * 255 + 0.5f)))
                        : gp[i] & 0xFFFFFF;
                    outPx[i] = ((int)(alpha[i] * 255 + 0.5f) << 24) | c;
                    int r = Math.Max(0, Math.Min(255, (int)(Db[i] * 255 + 0.5f)));
                    int g = Math.Max(0, Math.Min(255, (int)(fill[i] * 255 + 0.5f)));
                    int b = Math.Max(0, Math.Min(255, (int)(Df[i] * 255 + 0.5f)));
                    dpx[i] = unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b;
                }
                SaveArgb(outPx, W, H, layerPng);
                SaveArgb(dpx, W, H, bgDepthPng);
                return true;
            }
        }

        // LaMa: yerel çözünürlükte, üst üste binen 512'lik karolarla doldurur (hole: 1 = doldurulacak; değiştirilir)
        static void InpaintTiles(float[] rr, float[] gg, float[] bb, float[] hole, int W, int H, string tmpDir)
        {
            const int S = 512, step = 384;
            var ys = new List<int>(); var xs = new List<int>();
            for (int y = 0; y < H; y += step) { int v = Math.Min(y, Math.Max(0, H - S)); if (!ys.Contains(v)) ys.Add(v); }
            for (int x = 0; x < W; x += step) { int v = Math.Min(x, Math.Max(0, W - S)); if (!xs.Contains(v)) xs.Add(v); }
            Directory.CreateDirectory(tmpDir);
            foreach (int y0 in ys)
                foreach (int x0 in xs)
                {
                    int tw = Math.Min(S, W - x0), th = Math.Min(S, H - y0); bool any = false;
                    for (int y = 0; y < th && !any; y++) for (int x = 0; x < tw; x++) if (hole[(y0 + y) * W + x0 + x] > 0) { any = true; break; }
                    if (!any) continue;
                    var f = new float[4 * S * S];
                    for (int y = 0; y < S; y++)
                        for (int x = 0; x < S; x++)
                        {
                            int si = (y0 + Math.Min(th - 1, y)) * W + x0 + Math.Min(tw - 1, x), i = y * S + x;
                            bool hl = y < th && x < tw && hole[si] > 0;
                            f[i] = hl ? 0 : rr[si]; f[S * S + i] = hl ? 0 : gg[si]; f[2 * S * S + i] = hl ? 0 : bb[si]; f[3 * S * S + i] = hl ? 1 : 0;
                        }
                    string id = Guid.NewGuid().ToString("N");
                    string inFile = Path.Combine(tmpDir, id + "_lama_in.bin"), outFile = Path.Combine(tmpDir, id + "_lama_out.bin");
                    try
                    {
                        WriteFloats(inFile, S, S, f);
                        RunJob("inpaint", inFile, outFile, null, 180000, "inpaint");
                        var bytes = File.ReadAllBytes(outFile);
                        var o = new float[3 * S * S];
                        Buffer.BlockCopy(bytes, 8, o, 0, o.Length * 4);
                        for (int y = 0; y < th; y++)
                            for (int x = 0; x < tw; x++)
                            {
                                int si = (y0 + y) * W + x0 + x, i = y * S + x;
                                if (hole[si] <= 0) continue;
                                rr[si] = Math.Max(0, Math.Min(1, o[i])); gg[si] = Math.Max(0, Math.Min(1, o[S * S + i])); bb[si] = Math.Max(0, Math.Min(1, o[2 * S * S + i]));
                            }
                    }
                    finally { try { File.Delete(inFile); } catch { } try { File.Delete(outFile); } catch { } }
                    // sonraki karolar bu bölgeyi yeniden doldurmasın
                    for (int y = 64; y < th - 64; y++) for (int x = 64; x < tw - 64; x++) hole[(y0 + y) * W + x0 + x] = 0;
                }
        }
    }
}
