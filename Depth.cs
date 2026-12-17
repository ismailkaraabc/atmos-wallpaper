using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace Wallpaper3D
{
    // Depth Anything V2 (ONNX) ile fotoğrafın derinlik haritasını çıkarır. Modeller ONNX Runtime ile,
    // Atmos.exe'nin kendi alt sürecinde (--ort) çalışır; ek çalışma zamanı gerekmez.
    static class Depth
    {
        static string DepthDir { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "depth"); } }

        // Modellerin beklenen SHA-256 parmak izleri: değiştirilmiş/bozuk model asla çalıştırılmaz
        const string DepthModelSha = "afb6a5c28f3b6bf1618c6e43f02073ef9dfdc70e937502d51603e57b0a1df10c";
        const string UpscaleModelSha = "7115ba92e8a1bfa63d68558ef006ef3d91273a068d321b1439f8bb1c9179002c";
        const string InpaintModelSha = "1faef5301d78db7dda502fe59966957ec4b79dd64e16f03ed96913c7a4eb68d6";

        // 1.2: katmanlı paralaks (ön planı ayır, arkasını LaMa ile doldur) kapalı. Model 208 MB ile paketin
        // yarısından fazlasıydı, görsellerin ~%18'inde devreye giriyordu ve altı görsellik karşılaştırmada tek katmanlı
        // çizime açık bir üstünlüğü çıkmadı (kenarda kırpıntı ↔ arka planda esneme). İki sürümdeki katman hatalarının
        // (bulanık zemin şeridi, eriyen ince nesneler) kaynağı da buydu. Kod duruyor: karar geri alınırsa burası true
        // yapılır ve model yeniden pakete konur (tools\make-release.ps1).
        public static readonly bool LayersOn = false;
        public static bool InpaintAvailable { get { return LayersOn && File.Exists(Path.Combine(DepthDir, "lama_fp32.onnx")); } }
        static readonly Dictionary<string, string> verified = new Dictionary<string, string>();

        // Dosya parmak izini doğrular (dosya değişmedikçe sonuç önbellekte tutulur)
        static bool Verify(string file, string sha)
        {
            if (!File.Exists(file)) return false;
            var fi = new FileInfo(file);
            string stamp = fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
            lock (verified)
            {
                string ok;
                if (verified.TryGetValue(file, out ok) && ok == stamp) return true;
                using (var s = File.OpenRead(file))
                using (var h = System.Security.Cryptography.SHA256.Create())
                {
                    string got = BitConverter.ToString(h.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
                    if (got != sha) return false;
                }
                verified[file] = stamp;
                return true;
            }
        }

        // Kurulum eksikse kısa hata mesajı, her şey yerindeyse null döner.
        public static string CheckSetup()
        {
            string model = Path.Combine(DepthDir, "model.onnx");
            if (!File.Exists(model)) return "depth\\model.onnx missing";
            if (!File.Exists(Ort.DllPath(DepthDir))) return "depth\\onnxruntime.dll missing";
            if (!Verify(model, DepthModelSha)) return "depth model fingerprint mismatch";
            return null;
        }

        public static Bitmap Estimate(string photoPath, string tmpDir)
        {
            string err = CheckSetup();
            if (err != null) throw new Exception(err);
            Directory.CreateDirectory(tmpDir);
            string inFile = Path.Combine(tmpDir, Guid.NewGuid().ToString("N") + "_in.bin");
            string outFile = Path.Combine(tmpDir, Guid.NewGuid().ToString("N") + "_out.bin");
            try
            {
                using (var src = Images.Load(photoPath, 2048))
                {
                    // kısa kenar 518, uzun kenar en fazla 1036; iki kenar da 14'ün katı olmalı
                    double aspect = (double)src.Width / src.Height;
                    int w, h;
                    if (aspect >= 1) { h = 518; w = Math.Min(1036, (int)Math.Round(518 * aspect / 14) * 14); }
                    else { w = 518; h = Math.Min(1036, (int)Math.Round(518 / aspect / 14) * 14); }
                    WriteInput(src, w, h, inFile);
                }
                RunJob("depth", inFile, outFile, null, 180000, "depth model");
                // derinlik kenarlarını fotoğrafın gerçek kenarlarına oturtmak için kılavuz görüntü
                using (var guide = Images.Load(photoPath, 1280)) return ReadOutput(outFile, guide);
            }
            finally
            {
                try { File.Delete(inFile); } catch { }
                try { File.Delete(outFile); } catch { }
            }
        }

        static void WriteInput(Bitmap src, int w, int h, string file)
        {
            var mean = new[] { 0.485f, 0.456f, 0.406f };
            var std = new[] { 0.229f, 0.224f, 0.225f };
            using (var b = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(b))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(src, new Rectangle(0, 0, w, h));
                }
                var px = GetPixels(b);
                var f = new float[3 * w * h];
                int plane = w * h;
                for (int i = 0; i < plane; i++)
                {
                    int p = px[i];
                    f[i] = (((p >> 16) & 255) / 255f - mean[0]) / std[0];
                    f[plane + i] = (((p >> 8) & 255) / 255f - mean[1]) / std[1];
                    f[2 * plane + i] = ((p & 255) / 255f - mean[2]) / std[2];
                }
                WriteFloats(file, w, h, f);
            }
        }

        // ---- yapay zekâ alt süreci ----
        static readonly object childLock = new object();
        static Process child;              // o an çalışan iş (işler tek iş parçacığından sırayla gelir)
        static volatile bool shuttingDown;

        // Uygulama kapanırken: süren yapay zekâ işi de sonlandırılır (yoksa alt süreç dakikalarca boşuna çalışırdı)
        public static void Shutdown()
        {
            shuttingDown = true;
            lock (childLock)
                if (child != null) try { child.Kill(); } catch { }
        }

        // Yapay zekâ işini (depth, inpaint, upscale) ayrı bir süreçte çalıştırır: Atmos.exe --ort <iş> <giriş> <çıkış>.
        // Ayrı süreç: bir sorun canlı duvar kağıdını düşürmez, düşük öncelik ve zaman aşımı uygulanır.
        // stdout'taki "PROGRESS n/toplam" satırları ilerleme olarak bildirilir.
        static void RunJob(string job, string inFile, string outFile, Action<int> progress, int timeoutMs, string what)
        {
            if (shuttingDown) throw new Exception(what + " cancelled");
            var psi = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, string.Format("--ort {0} \"{1}\" \"{2}\"", job, inFile, outFile))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                WorkingDirectory = DepthDir
            };
            using (var p = new Process { StartInfo = psi })
            {
                // çıktılar eşzamansız okunur: eşzamanlı ReadLine alt süreç takılırsa sonsuza dek bekler ve zaman aşımı hiç işlemezdi
                var err = new System.Text.StringBuilder();
                p.OutputDataReceived += (s, e) =>
                {
                    string line = e.Data;
                    if (line == null || progress == null || !line.StartsWith("PROGRESS ")) return;
                    var parts = line.Substring(9).Split('/');
                    int a, b;
                    if (parts.Length == 2 && int.TryParse(parts[0], out a) && int.TryParse(parts[1], out b) && b > 0)
                        progress(a * 100 / b);
                };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (err) err.AppendLine(e.Data); };
                p.Start();
                lock (childLock) child = p;
                try
                {
                    try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }   // arayüz ve oyunlar önceliği korusun
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); p.WaitForExit(5000); } catch { } throw new Exception(what + " timed out"); }
                    p.WaitForExit();   // eşzamansız okuyucuların son satırları da işlemesi için
                }
                finally { lock (childLock) child = null; }
                if (shuttingDown) throw new Exception(what + " cancelled");
                string msg; lock (err) msg = err.ToString().Trim();
                if (p.ExitCode != 0 || !File.Exists(outFile)) throw new Exception(what + ": " + msg);
            }
        }

        public static bool UpscaleAvailable { get { return File.Exists(Path.Combine(DepthDir, "upscale_x2.onnx")); } }

        // Real-ESRGAN ile fotoğrafı 2 kat büyütür (en fazla maxInput kenarlık girişle) ve PNG olarak kaydeder.
        public static void Upscale(string photoPath, string outPng, string tmpDir, int maxInput, Action<int> progress)
        {
            string err = CheckSetup();
            if (err != null) throw new Exception(err);
            if (!UpscaleAvailable) throw new Exception("depth\\upscale_x2.onnx missing");
            if (!Verify(Path.Combine(DepthDir, "upscale_x2.onnx"), UpscaleModelSha)) throw new Exception("upscale model fingerprint mismatch");
            Directory.CreateDirectory(tmpDir);
            string inFile = Path.Combine(tmpDir, Guid.NewGuid().ToString("N") + "_up_in.bin");
            // alt süreç sonucu doğrudan PNG olarak yazar: büyük (ör. 5120x2880) çıktı ana süreçte hiç belleğe alınmaz
            string tmpPng = outPng + ".tmp";
            try
            {
                int w, h;
                using (var src = Images.Load(photoPath, maxInput))
                {
                    w = src.Width; h = src.Height;
                    var px = GetPixels(src);
                    var f = new float[3 * w * h];
                    int plane = w * h;
                    for (int i = 0; i < plane; i++)
                    {
                        int p = px[i];
                        f[i] = ((p >> 16) & 255) / 255f;
                        f[plane + i] = ((p >> 8) & 255) / 255f;
                        f[2 * plane + i] = (p & 255) / 255f;
                    }
                    WriteFloats(inFile, w, h, f);
                }
                RunJob("upscale", inFile, tmpPng, progress, 30 * 60000, "upscale");
                if (File.Exists(outPng)) File.Delete(outPng);
                File.Move(tmpPng, outPng);
            }
            finally
            {
                try { File.Delete(inFile); } catch { }
                try { File.Delete(tmpPng); } catch { }
            }
        }

        // ================= Katmanlı paralaks =================
        // Ön planı derinlikten ayırır, arkasını LaMa ile doldurur. Katmanlama anlamsızsa (belirgin ön plan yoksa) false döner.
        // layerPng: RGB = doldurulmuş arka plan, A = ön plan maskesi. bgDepthPng: ön plansız sürekli arka plan derinliği.
        public static bool BuildLayers(string photoPath, string depthPng, string layerPng, string bgDepthPng, string tmpDir)
        {
            using (var guide = Images.Load(photoPath, 1280))
            using (var depthBmp = new Bitmap(depthPng))
            {
                int W = guide.Width, H = guide.Height, n = W * H;
                float[] D;
                using (var dres = new Bitmap(depthBmp, W, H)) { var dp = GetPixels(dres); D = new float[n]; for (int i = 0; i < n; i++) D[i] = ((dp[i] >> 16) & 255) / 255f; }
                var gp = GetPixels(guide);
                var I = Luma(gp);

                // Otsu eşiği
                var hist = new double[256];
                for (int i = 0; i < n; i++) hist[Math.Min(255, (int)(D[i] * 255))]++;
                double total = n, sumAll = 0; for (int i = 0; i < 256; i++) sumAll += i * hist[i];
                double wB = 0, sumB = 0, best = -1; int th = 128;
                for (int i = 0; i < 256; i++)
                {
                    wB += hist[i]; if (wB == 0) continue;
                    double wF = total - wB; if (wF == 0) break;
                    sumB += i * hist[i];
                    double mB = sumB / wB, mF = (sumAll - sumB) / wF;
                    double between = wB * wF * (mB - mF) * (mB - mF);
                    if (between > best) { best = between; th = i; }
                }
                float t = th / 255f;
                var hard = new float[n]; int fgCount = 0; double fgSum = 0, bgSum = 0;
                for (int i = 0; i < n; i++) { if (D[i] > t) { hard[i] = 1; fgCount++; fgSum += D[i]; } else bgSum += D[i]; }
                double frac = (double)fgCount / n;
                double sep = fgCount > 0 && fgCount < n ? fgSum / fgCount - bgSum / (n - fgCount) : 0;
                if (frac < 0.015 || frac > 0.5 || sep < 0.22) return false;   // belirgin, ayrık bir ön plan yok

                // küçük kırıntıları temizle, maskeyi fotoğraf kenarına oturt (yumuşak alfa)
                hard = Threshold(BoxMean(hard, W, H, 2), 0.5f);
                // asıl ön plandan kopuk küçük parçaları maskeden çıkar (bkz. DropFragments); kalan ön plan yetersizse katmanlama yok
                if (DropFragments(hard, W, H) > 0)
                {
                    int left = 0; for (int i = 0; i < n; i++) if (hard[i] > 0) left++;
                    if ((double)left / n < 0.015) return false;
                }
                var alpha = Guided(I, hard, W, H, Math.Max(3, W / 320), 1e-3f);
                for (int i = 0; i < n; i++) alpha[i] = Math.Max(0, Math.Min(1, (alpha[i] - 0.22f) / 0.56f));
                // sınırda gerçek bir derinlik sıçraması yoksa (ör. uzaklaşan zemin) ayırma sahte bir kesik yaratır:
                // açılan şerit bulanık dolgu gösterir. Böyle görsellerde tek katmanlı paralaks daha temiz.
                if (!WorthLayering(D, alpha, W, H)) return false;
                // doldurulacak bölge: ön plan + kenar payı (ön planın göründüğü her piksel mutlaka doldurulur)
                var fill = Threshold(BoxMean(hard, W, H, Math.Max(5, W / 150)), 0.02f);
                for (int i = 0; i < n; i++) if (alpha[i] > 0.004f) fill[i] = 1;

                // ön plan derinliği: yalnızca ön planın çekirdeğinden, dışarı doğru uzatılmış;
                // kenarda derinlik düşmediği için katman tek parça kayar, kenarda çizgi/iz kalmaz
                var core = new float[n];
                for (int i = 0; i < n; i++) core[i] = alpha[i] > 0.97f ? 0 : 1;
                var Df = PushPull(D, core, W, H);
                var dfs = BoxMean(Df, W, H, 2);
                for (int i = 0; i < n; i++) if (core[i] > 0) Df[i] = dfs[i];

                // arka plan derinliği: doldurma bölgesini çevresindeki arka plan derinliğiyle tamamla
                var Db = PushPull(D, fill, W, H);
                // doldurulan bölgede basamaklanmayı gider: yalnızca o bölgeyi yumuşat
                var sm = Db;
                for (int k = 0; k < 3; k++) sm = BoxMean(sm, W, H, Math.Max(3, W / 90));
                for (int i = 0; i < n; i++) if (fill[i] > 0) Db[i] = sm[i];

                // LaMa ile arka planı doldur (maskenin çevresindeki kırpıntı 512x512'ye ölçeklenir)
                var bgPx = (int[])gp.Clone();
                if (InpaintAvailable)
                {
                    if (!Verify(Path.Combine(DepthDir, "lama_fp32.onnx"), InpaintModelSha)) throw new Exception("inpaint model fingerprint mismatch");
                    int x0 = W, y0 = H, x1 = 0, y1 = 0;
                    for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) if (fill[y * W + x] > 0) { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
                    int m = Math.Max(48, (int)(Math.Max(x1 - x0, y1 - y0) * 0.25));
                    x0 = Math.Max(0, x0 - m); y0 = Math.Max(0, y0 - m); x1 = Math.Min(W - 1, x1 + m); y1 = Math.Min(H - 1, y1 + m);
                    int cw = x1 - x0 + 1, ch = y1 - y0 + 1;
                    const int S = 512;
                    var f = new float[4 * S * S];
                    for (int y = 0; y < S; y++)
                        for (int x = 0; x < S; x++)
                        {
                            int sx = x0 + Math.Min(cw - 1, x * cw / S), sy = y0 + Math.Min(ch - 1, y * ch / S);
                            int q = gp[sy * W + sx];
                            bool hole = fill[sy * W + sx] > 0;
                            int i = y * S + x;
                            f[i] = hole ? 0 : ((q >> 16) & 255) / 255f; f[S * S + i] = hole ? 0 : ((q >> 8) & 255) / 255f; f[2 * S * S + i] = hole ? 0 : (q & 255) / 255f;
                            f[3 * S * S + i] = hole ? 1 : 0;
                        }
                    Directory.CreateDirectory(tmpDir);
                    string inFile = Path.Combine(tmpDir, Guid.NewGuid().ToString("N") + "_lama_in.bin"), outFile = Path.Combine(tmpDir, Guid.NewGuid().ToString("N") + "_lama_out.bin");
                    try
                    {
                        WriteFloats(inFile, S, S, f);
                        RunJob("inpaint", inFile, outFile, null, 180000, "inpaint");
                        var bytes = File.ReadAllBytes(outFile);
                        var o = new float[3 * S * S];
                        Buffer.BlockCopy(bytes, 8, o, 0, o.Length * 4);
                        // kırpıntıya çift doğrusal geri ölçekle, yalnızca doldurma bölgesine yapıştır
                        for (int y = y0; y <= y1; y++)
                            for (int x = x0; x <= x1; x++)
                            {
                                int idx = y * W + x;
                                if (fill[idx] <= 0) continue;
                                float fx = ((x - x0) + 0.5f) * S / cw - 0.5f, fy = ((y - y0) + 0.5f) * S / ch - 0.5f;
                                int ax = Math.Max(0, Math.Min(S - 1, (int)fx)), ay = Math.Max(0, Math.Min(S - 1, (int)fy));
                                int bx = Math.Min(S - 1, ax + 1), by = Math.Min(S - 1, ay + 1);
                                float tx = Math.Max(0, Math.Min(1, fx - ax)), ty = Math.Max(0, Math.Min(1, fy - ay));
                                int px = unchecked((int)0xFF000000);
                                for (int ch2 = 0; ch2 < 3; ch2++)
                                {
                                    int off = ch2 * S * S;
                                    float a = o[off + ay * S + ax] + (o[off + ay * S + bx] - o[off + ay * S + ax]) * tx;
                                    float b = o[off + by * S + ax] + (o[off + by * S + bx] - o[off + by * S + ax]) * tx;
                                    px |= Math.Max(0, Math.Min(255, (int)((a + (b - a) * ty) * 255 + 0.5f))) << (16 - 8 * ch2);
                                }
                                bgPx[idx] = px;
                            }
                    }
                    finally { try { File.Delete(inFile); } catch { } try { File.Delete(outFile); } catch { } }
                }
                else
                {
                    // model yoksa: renkleri de çevreden yumuşakça doldur
                    var rr = new float[n]; var gg = new float[n]; var bb = new float[n];
                    for (int i = 0; i < n; i++) { rr[i] = ((gp[i] >> 16) & 255) / 255f; gg[i] = ((gp[i] >> 8) & 255) / 255f; bb[i] = (gp[i] & 255) / 255f; }
                    rr = PushPull(rr, fill, W, H); gg = PushPull(gg, fill, W, H); bb = PushPull(bb, fill, W, H);
                    for (int i = 0; i < n; i++) if (fill[i] > 0) bgPx[i] = unchecked((int)0xFF000000) | ((int)(rr[i] * 255) << 16) | ((int)(gg[i] * 255) << 8) | (int)(bb[i] * 255);
                }

                // RGBA katman: RGB arka plan, A ön plan maskesi
                var outPx = new int[n];
                for (int i = 0; i < n; i++) outPx[i] = ((int)(alpha[i] * 255 + 0.5f) << 24) | (bgPx[i] & 0xFFFFFF);
                SaveArgb(outPx, W, H, layerPng);
                var dpx = new int[n];
                // R: arka plan derinliği, G: doldurulan bölge (yalnız orada doldurulmuş arka plan kullanılır), B: ön plan derinliği (uzatılmış)
                for (int i = 0; i < n; i++)
                {
                    int g = Math.Max(0, Math.Min(255, (int)(Db[i] * 255 + 0.5f)));
                    int f = Math.Max(0, Math.Min(255, (int)(Df[i] * 255 + 0.5f)));
                    dpx[i] = unchecked((int)0xFF000000) | (g << 16) | (fill[i] > 0 ? 255 << 8 : 0) | f;
                }
                SaveArgb(dpx, W, H, bgDepthPng);
                return true;
            }
        }

        // Ön plan sınırının ne kadarı gerçek bir derinlik sıçraması? Sınır şeridindeki her pikselde, yakın çevredeki
        // ön plan ve arka plan derinlik ortalamaları karşılaştırılır. Kayıtlı 100 görselde: uzaklaşan zemin/gökada
        // maskeleri ~0-0,4, gerçek nesneler (hayvan, yaprak, silüet) 0,65 üstü.
        static bool WorthLayering(float[] D, float[] alpha, int W, int H)
        {
            int n = W * H, r = Math.Max(4, W / 100);
            var hard = new float[n]; var inv = new float[n]; var dh = new float[n]; var db = new float[n];
            for (int i = 0; i < n; i++)
            {
                hard[i] = alpha[i] > 0.5f ? 1 : 0; inv[i] = 1 - hard[i];
                dh[i] = D[i] * hard[i]; db[i] = D[i] * inv[i];
            }
            var mh = BoxMean(hard, W, H, r); var minv = BoxMean(inv, W, H, r);
            var mdh = BoxMean(dh, W, H, r); var mdb = BoxMean(db, W, H, r);
            int edge = 0, strong = 0; double sum = 0;
            for (int i = 0; i < n; i++)
            {
                if (mh[i] < 0.2f || mh[i] > 0.8f) continue;   // yalnızca sınır şeridi
                float jump = mdh[i] / Math.Max(1e-4f, mh[i]) - mdb[i] / Math.Max(1e-4f, minv[i]);
                edge++; sum += jump; if (jump > 0.10f) strong++;
            }
            if (edge == 0) return false;
            double strongFrac = (double)strong / edge, meanJump = sum / edge;
            return strongFrac >= 0.65 && meanJump >= 0.15;
        }

        // Ön plan maskesinden, asıl ön plandan kopuk küçük parçaları siler; silinen piksel sayısını döndürür.
        // Neden: eşik, uzaktaki ince bir nesnenin (direk, haç, dal) yalnızca birkaç parçasını ön plana alabiliyor. Parçanın
        // çevresi doldurma bölgesine girer ve nesnenin ön plana alınmayan kısmı (direğin gövdesi) bulanık dolguyla değişir:
        // kamera hareketinde nesne erimiş görünür. Parça atılınca nesne bütün olarak arka planda, kendi derinliğiyle kalır.
        static int DropFragments(float[] hard, int W, int H)
        {
            int n = W * H;
            var label = new int[n]; var areas = new List<int> { 0 }; var stack = new int[n];
            for (int s = 0; s < n; s++)
            {
                if (hard[s] <= 0 || label[s] != 0) continue;
                int id = areas.Count, area = 0, sp = 0;
                stack[sp++] = s; label[s] = id;
                while (sp > 0)
                {
                    int p = stack[--sp]; area++;
                    int x = p % W;
                    if (x > 0 && hard[p - 1] > 0 && label[p - 1] == 0) { label[p - 1] = id; stack[sp++] = p - 1; }
                    if (x < W - 1 && hard[p + 1] > 0 && label[p + 1] == 0) { label[p + 1] = id; stack[sp++] = p + 1; }
                    if (p >= W && hard[p - W] > 0 && label[p - W] == 0) { label[p - W] = id; stack[sp++] = p - W; }
                    if (p < n - W && hard[p + W] > 0 && label[p + W] == 0) { label[p + W] = id; stack[sp++] = p + W; }
                }
                areas.Add(area);
            }
            int largest = 0; foreach (int a in areas) if (a > largest) largest = a;
            double min = Math.Max(n * 0.002, largest * 0.05);
            int removed = 0;
            for (int i = 0; i < n; i++) if (label[i] != 0 && areas[label[i]] < min) { hard[i] = 0; removed++; }
            return removed;
        }

        // Kayıtlı katmanın maskesinde böyle kopuk parça var mı? (eski önbellek: varsa katman yeniden kurulmalı)
        // Eşik ölçümle seçildi: bozuk görünen eski katmanlarda oran %0,02 ve üstü, yeni ölçütle kurulanlarda %0,008 ve altı.
        public static bool HasFragments(string layerPng) { return FragmentShare(layerPng) > 0.0001; }

        // maskedeki kopuk parçaların görsele oranı
        public static double FragmentShare(string layerPng)
        {
            using (var L = new Bitmap(layerPng))
            {
                int W = L.Width, H = L.Height;
                var lp = GetPixels(L);
                var hard = new float[W * H];
                for (int i = 0; i < lp.Length; i++) hard[i] = ((lp[i] >> 24) & 255) > 127 ? 1 : 0;
                return (double)DropFragments(hard, W, H) / (W * H);
            }
        }

        // 1.0'ın katman önbelleğini yeni ölçütle yeniden değerlendirir (LaMa yeniden çalışmaz).
        // Katman kalırsa _B'nin G kanalına doldurma bölgesi yazılır (eskiden G, R'nin kopyasıydı).
        // false: katman artık kullanılmamalı.
        public static bool RecheckLayers(string layerPng, string depthPng, string bgDepthPng)
        {
            int W, H; float[] alpha, D;
            using (var L = new Bitmap(layerPng))
            {
                W = L.Width; H = L.Height;
                var lp = GetPixels(L);
                alpha = new float[W * H];
                for (int i = 0; i < lp.Length; i++) alpha[i] = ((lp[i] >> 24) & 255) / 255f;
            }
            using (var d0 = new Bitmap(depthPng))
            using (var dres = new Bitmap(d0, W, H))
            {
                var dp = GetPixels(dres);
                D = new float[W * H];
                for (int i = 0; i < dp.Length; i++) D[i] = ((dp[i] >> 16) & 255) / 255f;
            }
            if (!WorthLayering(D, alpha, W, H)) return false;
            // doldurma bölgesi kaydedilmemişti: maskeden cömertçe yeniden kur (gerçek bölgeden küçük olmasın)
            int n = W * H;
            var hard = new float[n];
            for (int i = 0; i < n; i++) hard[i] = alpha[i] > 0.5f ? 1 : 0;
            var fill = Threshold(BoxMean(hard, W, H, Math.Max(5, W / 150) + 3), 0.02f);
            int[] bp;
            using (var B = new Bitmap(bgDepthPng))
            using (var bres = B.Width == W && B.Height == H ? (Bitmap)B.Clone() : new Bitmap(B, W, H))
                bp = GetPixels(bres);
            for (int i = 0; i < n; i++)
            {
                bool f = fill[i] > 0 || alpha[i] > 0.002f;
                bp[i] = (bp[i] & unchecked((int)0xFFFF00FF)) | (f ? 255 << 8 : 0);
            }
            SaveArgb(bp, W, H, bgDepthPng);
            return true;
        }

        static Bitmap ToBitmap(int[] px, int w, int h)
        {
            var b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(px, 0, d.Scan0, px.Length);
            b.UnlockBits(d);
            return b;
        }

        // parlaklık 0..1 (kılavuzlu filtrenin kılavuz görüntüsü)
        static float[] Luma(int[] px)
        {
            var I = new float[px.Length];
            for (int i = 0; i < I.Length; i++) { int q = px[i]; I[i] = (0.299f * ((q >> 16) & 255) + 0.587f * ((q >> 8) & 255) + 0.114f * (q & 255)) / 255f; }
            return I;
        }

        static void SaveArgb(int[] px, int w, int h, string file)
        {
            using (var b = ToBitmap(px, w, h))
            {
                string tmp = file + ".tmp";
                b.Save(tmp, ImageFormat.Png);
                if (File.Exists(file)) File.Delete(file);
                File.Move(tmp, file);
            }
        }

        static float[] Threshold(float[] s, float t)
        {
            var o = new float[s.Length];
            for (int i = 0; i < s.Length; i++) o[i] = s[i] > t ? 1 : 0;
            return o;
        }

        // Delik (hole=1) bölgelerini, çevredeki geçerli değerlerin çok ölçekli ortalamasıyla doldurur (push-pull).
        static float[] PushPull(float[] v, float[] hole, int w, int h)
        {
            var levels = new List<float[]>(); var weights = new List<float[]>(); var ws = new List<int>(); var hs = new List<int>();
            var cv = new float[w * h]; var cwt = new float[w * h];
            for (int i = 0; i < cv.Length; i++) { cwt[i] = hole[i] > 0 ? 0 : 1; cv[i] = v[i] * cwt[i]; }
            levels.Add(cv); weights.Add(cwt); ws.Add(w); hs.Add(h);
            while (ws[ws.Count - 1] > 2 && hs[hs.Count - 1] > 2)
            {
                int pw = ws[ws.Count - 1], ph = hs[hs.Count - 1], nw = (pw + 1) / 2, nh = (ph + 1) / 2;
                var pv = levels[levels.Count - 1]; var pwt = weights[weights.Count - 1];
                var nv = new float[nw * nh]; var nwt = new float[nw * nh];
                for (int y = 0; y < ph; y++) for (int x = 0; x < pw; x++) { int j = (y / 2) * nw + x / 2; nv[j] += pv[y * pw + x]; nwt[j] += pwt[y * pw + x]; }
                levels.Add(nv); weights.Add(nwt); ws.Add(nw); hs.Add(nh);
            }
            // en kaba seviyeden aşağı doğru: ağırlığı düşük pikselleri üst seviyenin normalize değeriyle tamamla
            for (int l = levels.Count - 1; l >= 0; l--)
            {
                int lw = ws[l], lh = hs[l];
                var lv = levels[l]; var lwt = weights[l];
                for (int i = 0; i < lv.Length; i++) if (lwt[i] > 0) lv[i] /= lwt[i];
                if (l == levels.Count - 1) continue;
                var up = levels[l + 1]; int uw = ws[l + 1];
                for (int y = 0; y < lh; y++)
                    for (int x = 0; x < lw; x++)
                    {
                        int i = y * lw + x;
                        float a = Math.Min(1, lwt[i]);
                        lv[i] = lv[i] * a + up[(y / 2) * uw + x / 2] * (1 - a);
                        lwt[i] = 1;
                    }
            }
            var res = new float[w * h];
            for (int i = 0; i < res.Length; i++) res[i] = hole[i] > 0 ? levels[0][i] : v[i];
            return res;
        }
        static int[] GetPixels(Bitmap b)
        {
            var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var px = new int[b.Width * b.Height];
            Marshal.Copy(d.Scan0, px, 0, px.Length);
            b.UnlockBits(d);
            return px;
        }

        static void WriteFloats(string file, int w, int h, float[] f)
        {
            using (var fs = new FileStream(file, FileMode.Create, FileAccess.Write))
            {
                fs.Write(BitConverter.GetBytes(w), 0, 4);
                fs.Write(BitConverter.GetBytes(h), 0, 4);
                var chunk = new byte[1 << 20];
                for (int i = 0; i < f.Length; i += chunk.Length / 4)
                {
                    int n = Math.Min(chunk.Length / 4, f.Length - i);
                    Buffer.BlockCopy(f, i * 4, chunk, 0, n * 4);
                    fs.Write(chunk, 0, n * 4);
                }
            }
        }

        static Bitmap ReadOutput(string file, Bitmap guide)
        {
            var bytes = File.ReadAllBytes(file);
            int w = BitConverter.ToInt32(bytes, 0), h = BitConverter.ToInt32(bytes, 4);
            var v = new float[w * h];
            Buffer.BlockCopy(bytes, 8, v, 0, v.Length * 4);

            // aykırı değerlere dayanıklı normalizasyon (%1 - %99)
            var sorted = (float[])v.Clone();
            Array.Sort(sorted);
            float lo = sorted[(int)(sorted.Length * 0.01)], hi = sorted[(int)(sorted.Length * 0.99)];
            if (hi - lo < 1e-6f) hi = lo + 1;
            for (int i = 0; i < v.Length; i++) v[i] = Math.Max(0, Math.Min(1, (v[i] - lo) / (hi - lo)));

            // Kılavuzlu filtre (He vd.): düşük çözünürlüklü derinliği fotoğrafın boyutuna büyütürken kenarlarını
            // fotoğraftaki gerçek kenarlara hizalar. Eski "genişlet + bulanıklaştır" adımı silüet çevresinde hale bırakıyordu.
            int W = guide.Width, H = guide.Height;
            var I = Luma(GetPixels(guide));
            v = Guided(I, Upsample(v, w, h, W, H), W, H, Math.Max(4, W / 160), 4e-4f);
            v = Guided(I, v, W, H, Math.Max(2, W / 400), 1e-4f);

            var px = new int[W * H];
            for (int i = 0; i < px.Length; i++)
            {
                int g = (int)(Math.Max(0, Math.Min(1, v[i])) * 255 + 0.5f);
                px[i] = unchecked((int)0xFF000000) | (g << 16) | (g << 8) | g;
            }
            return ToBitmap(px, W, H);
        }

        static float[] Upsample(float[] s, int w, int h, int W, int H)
        {
            var o = new float[W * H];
            for (int y = 0; y < H; y++)
            {
                float fy = Math.Max(0, (y + 0.5f) * h / H - 0.5f); int y0 = Math.Min(h - 1, (int)fy), y1 = Math.Min(h - 1, y0 + 1); float ty = fy - y0;
                for (int x = 0; x < W; x++)
                {
                    float fx = Math.Max(0, (x + 0.5f) * w / W - 0.5f); int x0 = Math.Min(w - 1, (int)fx), x1 = Math.Min(w - 1, x0 + 1); float tx = fx - x0;
                    float a = s[y0 * w + x0] + (s[y0 * w + x1] - s[y0 * w + x0]) * tx;
                    float b = s[y1 * w + x0] + (s[y1 * w + x1] - s[y1 * w + x0]) * tx;
                    o[y * W + x] = a + (b - a) * ty;
                }
            }
            return o;
        }

        // integral görüntü ile (2r+1)² kutu ortalaması
        static float[] BoxMean(float[] s, int w, int h, int r)
        {
            var S = new double[(w + 1) * (h + 1)];
            for (int y = 0; y < h; y++)
            {
                double row = 0;
                for (int x = 0; x < w; x++) { row += s[y * w + x]; S[(y + 1) * (w + 1) + x + 1] = S[y * (w + 1) + x + 1] + row; }
            }
            var o = new float[w * h];
            for (int y = 0; y < h; y++)
            {
                int y0 = Math.Max(0, y - r), y1 = Math.Min(h, y + r + 1);
                for (int x = 0; x < w; x++)
                {
                    int x0 = Math.Max(0, x - r), x1 = Math.Min(w, x + r + 1);
                    double sum = S[y1 * (w + 1) + x1] - S[y0 * (w + 1) + x1] - S[y1 * (w + 1) + x0] + S[y0 * (w + 1) + x0];
                    o[y * w + x] = (float)(sum / ((x1 - x0) * (y1 - y0)));
                }
            }
            return o;
        }

        static float[] Guided(float[] I, float[] p, int w, int h, int r, float eps)
        {
            int n = w * h;
            var Ip = new float[n]; var II = new float[n];
            for (int i = 0; i < n; i++) { Ip[i] = I[i] * p[i]; II[i] = I[i] * I[i]; }
            var mI = BoxMean(I, w, h, r); var mp = BoxMean(p, w, h, r); var mIp = BoxMean(Ip, w, h, r); var mII = BoxMean(II, w, h, r);
            var a = new float[n]; var b = new float[n];
            for (int i = 0; i < n; i++)
            {
                float cov = mIp[i] - mI[i] * mp[i], vr = mII[i] - mI[i] * mI[i];
                a[i] = cov / (vr + eps); b[i] = mp[i] - a[i] * mI[i];
            }
            var ma = BoxMean(a, w, h, r); var mb = BoxMean(b, w, h, r);
            var q = new float[n];
            for (int i = 0; i < n; i++) q[i] = ma[i] * I[i] + mb[i];
            return q;
        }
    }
}
