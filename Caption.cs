using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Wallpaper3D
{
    // Masaüstü yazısı: müze etiketi düzeninde eser adı (italik serif), sahibi/tarihi ve küçük harf aralıklı lisans satırı,
    // arkasında yuvarlak köşeli "buzlu cam" plaka. Doku renk değil, maske taşır; renklendirmeyi çizici yapar:
    //   R = yazı kapsaması, G = yazı parlaklığı (başlık / alt satır / lisans), B = vurgu çizgisi, A = cam plaka.
    // Çizici plakanın arkasındaki görüntüyü bulanıklaştırıp parlaklığına göre koyulaştırır; böylece yazı her görselde okunur,
    // koyu görsellerde plaka neredeyse görünmez.
    static class CaptionArt
    {
        // refHeight: yazının tasarlandığı ekran yüksekliği (piksel); size 0..2
        public static Bitmap Render(string title, string credit, string meta, int refHeight, int size, bool alignRight)
        {
            title = Trim(title, 90); credit = Trim(credit, 120); meta = Trim(meta, 60);
            if (string.IsNullOrEmpty(title) && string.IsNullOrEmpty(credit)) return null;
            float scale = refHeight / 1080f * (size == 0 ? 0.82f : size == 2 ? 1.3f : 1f);
            int maxW = (int)(refHeight * 0.56f);
            if (!string.IsNullOrEmpty(meta)) meta = Track(meta.ToUpperInvariant());   // Türkçe Windows'ta "i" -> "İ" olmasın (RIJKSMUSEUM, "RİJKSMUSEUM" değil)

            using (var tf = MakeFont(new[] { "Sitka Display", "Sitka Heading", "Georgia", "Cambria" }, 23f * scale, FontStyle.Italic))
            using (var cf = MakeFont(new[] { "Segoe UI Variable Text", "Segoe UI" }, 13.5f * scale, FontStyle.Regular))
            using (var mf = MakeFont(new[] { "Segoe UI Variable Text Semibold", "Segoe UI Semibold", "Segoe UI" }, 10.5f * scale, FontStyle.Regular))
            using (var probe = new Bitmap(1, 1))
            using (var pg = Graphics.FromImage(probe))
            using (var fmt = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            {
                fmt.Alignment = alignRight ? StringAlignment.Far : StringAlignment.Near;
                SizeF ts = Measure(pg, title, tf, maxW, fmt), cs = Measure(pg, credit, cf, maxW, fmt), ms = Measure(pg, meta, mf, maxW, fmt);

                float padX = 18 * scale, padY = 14 * scale;
                float gapTitle = 7 * scale, ruleH = Math.Max(1.5f, 2f * scale), ruleW = 22 * scale, gapRule = 7 * scale, gapMeta = 5 * scale;
                float contentW = Math.Min(maxW, Math.Max(ts.Width, Math.Max(cs.Width, ms.Width)));
                float y = padY;
                RectangleF rT = RectangleF.Empty, rRule = RectangleF.Empty, rC = RectangleF.Empty, rM = RectangleF.Empty;
                int w = (int)Math.Ceiling(contentW + padX * 2);
                if (!ts.IsEmpty) { rT = new RectangleF(padX, y, contentW, ts.Height + 2); y += ts.Height + gapTitle; }
                // vurgu çizgisi: başlık ile alt satırlar arasında, hizaya göre solda ya da sağda
                if (!ts.IsEmpty && (!cs.IsEmpty || !ms.IsEmpty))
                {
                    rRule = new RectangleF(alignRight ? w - padX - ruleW : padX, y, ruleW, ruleH);
                    y += ruleH + gapRule;
                }
                if (!cs.IsEmpty) { rC = new RectangleF(padX, y, contentW, cs.Height + 2); y += cs.Height + gapMeta; }
                if (!ms.IsEmpty) { rM = new RectangleF(padX, y, contentW, ms.Height + 2); y += ms.Height; }
                else if (!cs.IsEmpty) y -= gapMeta;
                int h = (int)Math.Ceiling(y + padY);
                if (w < 8 || h < 8) return null;

                // her öğe ayrı maskeye çizilir: kapsaması (alfa) ve parlaklığı kanallara yazılır
                var cov = new float[w * h]; var bright = new float[w * h];
                Stamp(title, tf, rT, fmt, w, h, 1.0f, cov, bright);
                Stamp(credit, cf, rC, fmt, w, h, 0.86f, cov, bright);
                Stamp(meta, mf, rM, fmt, w, h, 0.62f, cov, bright);

                float radius = 12 * scale;
                var px = new int[w * h];
                for (int yy = 0; yy < h; yy++)
                    for (int xx = 0; xx < w; xx++)
                    {
                        int i = yy * w + xx;
                        // yuvarlak köşeli plaka (1 piksellik yumuşak kenar)
                        float qx = Math.Max(Math.Abs(xx + 0.5f - w / 2f) - (w / 2f - radius - 0.5f), 0);
                        float qy = Math.Max(Math.Abs(yy + 0.5f - h / 2f) - (h / 2f - radius - 0.5f), 0);
                        float sd = (float)Math.Sqrt(qx * qx + qy * qy) - radius;
                        float plate = Math.Max(0, Math.Min(1, 0.5f - sd));
                        float rule = rRule.IsEmpty ? 0 : Cover(xx, yy, rRule);
                        int r = (int)(cov[i] * 255 + 0.5f), g = (int)(bright[i] * 255 + 0.5f), b = (int)(rule * 255 + 0.5f), a = (int)(plate * 255 + 0.5f);
                        px[i] = (a << 24) | (r << 16) | (g << 8) | b;
                    }
                var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                var d = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                Marshal.Copy(px, 0, d.Scan0, px.Length);
                bmp.UnlockBits(d);
                return bmp;
            }
        }

        static SizeF Measure(Graphics g, string s, Font f, int maxW, StringFormat fmt)
        {
            return string.IsNullOrEmpty(s) ? SizeF.Empty : g.MeasureString(s, f, maxW, fmt);
        }

        // metni beyaz olarak ayrı bir tuvale çizer; alfa = kapsama
        static void Stamp(string s, Font f, RectangleF r, StringFormat fmt, int w, int h, float level, float[] cov, float[] bright)
        {
            if (string.IsNullOrEmpty(s) || r.IsEmpty) return;
            using (var b = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(b))
                {
                    g.TextRenderingHint = TextRenderingHint.AntiAlias;      // ızgaraya oturtma harf aralıklarını bozuyor
                    g.DrawString(s, f, Brushes.White, r, fmt);
                }
                var d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                var px = new int[w * h];
                Marshal.Copy(d.Scan0, px, 0, px.Length);
                b.UnlockBits(d);
                for (int i = 0; i < px.Length; i++)
                {
                    float a = ((px[i] >> 24) & 255) / 255f;
                    if (a <= 0) continue;
                    if (a > cov[i]) { cov[i] = a; bright[i] = level; }
                }
            }
        }

        // dikdörtgenin pikseli ne kadar kapladığı (kenarlarda yumuşak)
        static float Cover(int x, int y, RectangleF r)
        {
            float ox = Math.Max(0, Math.Min(x + 1, r.Right) - Math.Max(x, r.Left));
            float oy = Math.Max(0, Math.Min(y + 1, r.Bottom) - Math.Max(y, r.Top));
            return Math.Min(1, ox * oy);
        }

        // büyük harf satırına harf aralığı (ince boşluk)
        static string Track(string s)
        {
            var sb = new System.Text.StringBuilder(s.Length * 2);
            for (int i = 0; i < s.Length; i++) { sb.Append(s[i]); if (i < s.Length - 1 && s[i] != ' ' && s[i + 1] != ' ') sb.Append(' '); }
            return sb.ToString();
        }

        static string Trim(string s, int n) { if (string.IsNullOrEmpty(s)) return s; s = s.Trim(); return s.Length > n ? s.Substring(0, n - 1) + "…" : s; }

        static Font MakeFont(string[] families, float px, FontStyle style)
        {
            foreach (var f in families)
            {
                try
                {
                    using (var ff = new FontFamily(f))
                    {
                        var st = ff.IsStyleAvailable(style) ? style : FontStyle.Regular;
                        return new Font(ff, px, st, GraphicsUnit.Pixel);
                    }
                }
                catch { }
            }
            return new Font(FontFamily.GenericSansSerif, px, style, GraphicsUnit.Pixel);
        }
    }
}
