using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace Wallpaper3D
{
    static class Images
    {
        // Dosyayı kilitlemeden yükler, EXIF yönünü düzeltir, uzun kenarı maxDim'i aşıyorsa küçültür (maxDim <= 0: özgün boyut).
        public static Bitmap Load(string path, int maxDim)
        {
            return LoadScaled(path, (w, h) => maxDim > 0 ? Math.Min(1.0, (double)maxDim / Math.Max(w, h)) : 1.0, false, 1 / 1.5);
        }

        // Fotoğrafı, minW x minH kutusunu tam dolduracak boyuta tek adımda yüksek kaliteyle ölçekler
        // (ekrana birebir piksel eşleşmesi için; ekran kartında ikinci bir ölçekleme bulanıklığı olmaz).
        public static Bitmap LoadCover(string path, int minW, int minH)
        {
            return LoadScaled(path, (w, h) => Math.Max((double)minW / w, (double)minH / h), true, 0.6);
        }

        // scale: (genişlik, yükseklik) -> ölçek. Ölçek wicBelow'un altındaysa dosya WIC ile hedefe yakın boyutta çözülür:
        // müze/gözlemevi özgün dosyaları 50-100 MP olabilir, tamamını çözmek yüzlerce MB demek (JPEG'de DCT ölçekleme hızlı ve az bellek).
        static Bitmap LoadScaled(string path, Func<int, int, double> scale, bool ceil, double wicBelow)
        {
            try
            {
                int rw, rh, orient;
                ReadHeader(path, out rw, out rh, out orient);
                bool rot = Rotated(orient);
                double sc = scale(rot ? rh : rw, rot ? rw : rh);
                if (sc < wicBelow)
                    using (var pre = DecodeScaled(path, (int)Math.Ceiling(rw * sc * 1.25)))
                    {
                        if (orient > 1) pre.RotateFlip(OrientationFlip(orient));
                        return Resize(pre, scale(pre.Width, pre.Height), ceil);
                    }
            }
            catch { }
            using (var ms = new MemoryStream(File.ReadAllBytes(path)))
            using (var img = Image.FromStream(ms, true, true))
            {
                int orient = Orientation(img);
                if (orient > 1) img.RotateFlip(OrientationFlip(orient));
                return Resize(img, scale(img.Width, img.Height), ceil);
            }
        }

        // yüksek kaliteli ölçekleme; kenarlar yansıtılır (kenarda koyu saçak olmaz), saydam bölgeler siyah olur
        static Bitmap Resize(Image src, double sc, bool ceil)
        {
            int nw = Math.Max(1, (int)(ceil ? Math.Ceiling(src.Width * sc) : Math.Round(src.Width * sc)));
            int nh = Math.Max(1, (int)(ceil ? Math.Ceiling(src.Height * sc) : Math.Round(src.Height * sc)));
            var b = new Bitmap(nw, nh, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(b))
            using (var ia = new ImageAttributes())
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Black);
                ia.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(src, new Rectangle(0, 0, nw, nh), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, ia);
            }
            return b;
        }

        // ---- EXIF yönü ----
        const int OrientationTag = 0x0112;

        static int Orientation(Image img)
        {
            return Array.IndexOf(img.PropertyIdList, OrientationTag) >= 0 ? img.GetPropertyItem(OrientationTag).Value[0] : 1;
        }

        static bool Rotated(int orient) { return orient >= 5 && orient <= 8; }   // 90° dönük: genişlik ile yükseklik yer değiştirir

        static RotateFlipType OrientationFlip(int o)
        {
            switch (o)
            {
                case 2: return RotateFlipType.RotateNoneFlipX;
                case 3: return RotateFlipType.Rotate180FlipNone;
                case 4: return RotateFlipType.Rotate180FlipX;
                case 5: return RotateFlipType.Rotate90FlipX;
                case 6: return RotateFlipType.Rotate90FlipNone;
                case 7: return RotateFlipType.Rotate270FlipX;
                case 8: return RotateFlipType.Rotate270FlipNone;
                default: return RotateFlipType.RotateNoneFlipNone;
            }
        }

        // yalnızca başlık okunur (piksel verisi çözülmez): dosyadaki boyut ve EXIF yönü
        static void ReadHeader(string path, out int w, out int h, out int orient)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var img = Image.FromStream(fs, false, false))
            {
                w = img.Width; h = img.Height; orient = Orientation(img);
            }
        }

        // görüntünün (EXIF yönü uygulanmış) boyutu
        public static Size GetSize(string path)
        {
            int w, h, orient;
            ReadHeader(path, out w, out h, out orient);
            return Rotated(orient) ? new Size(h, w) : new Size(w, h);
        }

        // WIC ile küçültülerek çözme (EXIF yönü uygulanmaz; çağıran uygular)
        static Bitmap DecodeScaled(string path, int decodeWidth)
        {
            var bi = new System.Windows.Media.Imaging.BitmapImage();
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                bi.BeginInit();
                bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bi.CreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile;
                bi.DecodePixelWidth = decodeWidth;
                bi.StreamSource = fs;
                bi.EndInit();
            }
            var conv = new System.Windows.Media.Imaging.FormatConvertedBitmap(bi, System.Windows.Media.PixelFormats.Bgra32, null, 0);
            var b = new Bitmap(conv.PixelWidth, conv.PixelHeight, PixelFormat.Format32bppArgb);
            var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            conv.CopyPixels(System.Windows.Int32Rect.Empty, d.Scan0, d.Stride * d.Height, d.Stride);
            b.UnlockBits(d);
            return b;
        }

        // Küçük resim: WIC ile doğrudan küçük boyutta çöz, EXIF yönünü uygula
        public static Bitmap Thumbnail(string path, int width)
        {
            int rw, rh, orient;
            ReadHeader(path, out rw, out rh, out orient);
            var b = DecodeScaled(path, Rotated(orient) ? (int)((double)width * rw / rh) : width);
            if (orient > 1) b.RotateFlip(OrientationFlip(orient));
            return b;
        }
    }
}
