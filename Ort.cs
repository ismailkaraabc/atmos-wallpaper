using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Wallpaper3D
{
    // ONNX Runtime'ı doğrudan C API ile çağırır (ek çalışma zamanı gerekmez).
    // Atmos.exe bunu kendi alt sürecinde çalıştırır: "Atmos.exe --ort <depth|inpaint|upscale> <giris.bin> <cikis.bin>".
    // Böylece yapay zekâda bir sorun olsa da canlı duvar kağıdı süreci etkilenmez; işlem düşük öncelikte ve zaman aşımıyla çalışır.
    // Dosya biçimi: int32 genişlik, int32 yükseklik, ardından float32 düzlemler (ayrıntı için Job* yöntemleri).
    static class Ort
    {
        // onnxruntime.dll 1.30 (Windows x64, CPU). Değiştirilmiş bir DLL asla yüklenmez.
        public const string DllName = "onnxruntime.dll";
        public const string DllSha = "508c362f5673483dd3a086379c392795b2e42d10d5e6f3f90ebd7ac21c97af67";

        // OrtApi işlev tablosundaki sıra (onnxruntime_c_api.h; ilk 85 üye sürümler arasında değişmez)
        const int I_CreateStatus = 0, I_GetErrorCode = 1, I_GetErrorMessage = 2, I_CreateEnv = 3, I_CreateSession = 7, I_Run = 9,
                  I_CreateSessionOptions = 10, I_SetGraphOpt = 23, I_SetIntraOpThreads = 24, I_SessionGetInputCount = 30,
                  I_SessionGetOutputCount = 31, I_SessionGetInputName = 36, I_SessionGetOutputName = 37,
                  I_CreateTensorWithData = 49, I_GetTensorMutableData = 51, I_GetDimensionsCount = 61, I_GetDimensions = 62,
                  I_GetTensorTypeAndShape = 65, I_CreateCpuMemoryInfo = 69, I_GetAllocator = 78;

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr module, string name);
        const uint LOAD_WITH_ALTERED_SEARCH_PATH = 0x8;

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr GetApiBaseFn();
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr GetApiFn(uint version);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr GetVersionFn();
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr CreateStatusFn(int code, [MarshalAs(UnmanagedType.LPStr)] string msg);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetErrorCodeFn(IntPtr status);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr GetErrorMessageFn(IntPtr status);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr CreateEnvFn(int level, [MarshalAs(UnmanagedType.LPStr)] string id, out IntPtr env);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr CreateSessionFn(IntPtr env, [MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr opts, out IntPtr session);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr RunFn(IntPtr session, IntPtr runOpts, IntPtr[] inNames, IntPtr[] inputs, UIntPtr inCount, IntPtr[] outNames, UIntPtr outCount, IntPtr[] outputs);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr CreateSessionOptionsFn(out IntPtr opts);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr SetIntFn(IntPtr opts, int value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr GetCountFn(IntPtr session, out UIntPtr count);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr GetNameFn(IntPtr session, UIntPtr index, IntPtr allocator, out IntPtr name);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr CreateTensorFn(IntPtr memInfo, IntPtr data, UIntPtr bytes, long[] shape, UIntPtr shapeLen, int type, out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr GetDataFn(IntPtr value, out IntPtr data);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr GetTypeShapeFn(IntPtr value, out IntPtr info);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr GetDimCountFn(IntPtr info, out UIntPtr count);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr GetDimsFn(IntPtr info, [Out] long[] dims, UIntPtr count);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr CreateCpuMemFn(int allocType, int memType, out IntPtr info);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr GetAllocatorFn(out IntPtr allocator);

        static IntPtr api;
        static T Fn<T>(int index) where T : class
        {
            IntPtr p = Marshal.ReadIntPtr(api, index * IntPtr.Size);
            return Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
        }

        static void Check(IntPtr status)
        {
            if (status == IntPtr.Zero) return;
            string msg = Marshal.PtrToStringAnsi(Fn<GetErrorMessageFn>(I_GetErrorMessage)(status));
            throw new Exception("onnxruntime: " + msg);
        }

        public static string DllPath(string dir) { return Path.Combine(dir, DllName); }

        // DLL'i tam yoluyla yükler, parmak izini doğrular ve işlev tablosunun sırasını sınar.
        public static string Init(string dir)
        {
            if (api != IntPtr.Zero) return null;
            string dll = DllPath(dir);
            if (!File.Exists(dll)) return "depth\\onnxruntime.dll missing";
            if (DllSha.Length == 64)
            {
                string actual;
                using (var s = File.OpenRead(dll)) using (var sha = SHA256.Create()) actual = BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
                if (actual != DllSha) return "onnxruntime.dll fingerprint mismatch";
            }
            IntPtr mod = LoadLibraryEx(dll, IntPtr.Zero, LOAD_WITH_ALTERED_SEARCH_PATH);
            if (mod == IntPtr.Zero) return "onnxruntime.dll could not be loaded (" + Marshal.GetLastWin32Error() + ")";
            IntPtr gb = GetProcAddress(mod, "OrtGetApiBase");
            if (gb == IntPtr.Zero) return "OrtGetApiBase missing";
            IntPtr baseStruct = ((GetApiBaseFn)Marshal.GetDelegateForFunctionPointer(gb, typeof(GetApiBaseFn)))();
            var getApi = (GetApiFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(baseStruct, 0), typeof(GetApiFn));
            var getVer = (GetVersionFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(baseStruct, IntPtr.Size), typeof(GetVersionFn));
            api = getApi(11);
            if (api == IntPtr.Zero) return "onnxruntime API v11 not available (" + Marshal.PtrToStringAnsi(getVer()) + ")";
            // tablo sırası sınaması: CreateStatus -> GetErrorCode/GetErrorMessage aynı değerleri döndürmeli
            IntPtr st = Fn<CreateStatusFn>(I_CreateStatus)(7, "atmos-probe");
            if (Fn<GetErrorCodeFn>(I_GetErrorCode)(st) != 7 || Marshal.PtrToStringAnsi(Fn<GetErrorMessageFn>(I_GetErrorMessage)(st)) != "atmos-probe")
            { api = IntPtr.Zero; return "onnxruntime API table mismatch"; }
            return null;
        }

        public static string Version(string dir)
        {
            string e = Init(dir);
            return e ?? "ok";
        }

        // ---------------- oturum ----------------
        class Session
        {
            public IntPtr Handle;
            public string[] Inputs, Outputs;
        }

        static IntPtr env;
        static Session Open(string model)
        {
            if (env == IntPtr.Zero) Check(Fn<CreateEnvFn>(I_CreateEnv)(3 /* ERROR */, "atmos", out env));
            IntPtr opts;
            Check(Fn<CreateSessionOptionsFn>(I_CreateSessionOptions)(out opts));
            // çekirdeklerin en çok yarısı (en fazla 4): arka plan işi bilgisayarı kilitlemesin, fan bağırmasın
            Check(Fn<SetIntFn>(I_SetIntraOpThreads)(opts, Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2))));
            Check(Fn<SetIntFn>(I_SetGraphOpt)(opts, 99 /* ORT_ENABLE_ALL */));
            var s = new Session();
            Check(Fn<CreateSessionFn>(I_CreateSession)(env, model, opts, out s.Handle));
            IntPtr alloc;
            Check(Fn<GetAllocatorFn>(I_GetAllocator)(out alloc));
            UIntPtr n;
            Check(Fn<GetCountFn>(I_SessionGetInputCount)(s.Handle, out n));
            s.Inputs = new string[(int)n];
            for (int i = 0; i < s.Inputs.Length; i++) { IntPtr p; Check(Fn<GetNameFn>(I_SessionGetInputName)(s.Handle, (UIntPtr)i, alloc, out p)); s.Inputs[i] = Marshal.PtrToStringAnsi(p); }
            Check(Fn<GetCountFn>(I_SessionGetOutputCount)(s.Handle, out n));
            s.Outputs = new string[(int)n];
            for (int i = 0; i < s.Outputs.Length; i++) { IntPtr p; Check(Fn<GetNameFn>(I_SessionGetOutputName)(s.Handle, (UIntPtr)i, alloc, out p)); s.Outputs[i] = Marshal.PtrToStringAnsi(p); }
            return s;
        }

        // Tek çıktılı çalıştırma: girişler (ad, veri, boyutlar) → ilk çıktının verisi ve boyutları.
        // Kısa ömürlü alt süreçte çalıştığı için ORT nesneleri süreç bitince işletim sistemince serbest bırakılır.
        static float[] Run(Session s, string[] names, float[][] data, long[][] shapes, out long[] outDims)
        {
            IntPtr mem;
            Check(Fn<CreateCpuMemFn>(I_CreateCpuMemoryInfo)(1 /* OrtArenaAllocator */, 0 /* OrtMemTypeDefault */, out mem));
            var pins = new GCHandle[data.Length];
            var values = new IntPtr[data.Length];
            var inNames = new IntPtr[data.Length];
            var outNames = new[] { Marshal.StringToHGlobalAnsi(s.Outputs[0]) };
            try
            {
                for (int i = 0; i < data.Length; i++)
                {
                    pins[i] = GCHandle.Alloc(data[i], GCHandleType.Pinned);
                    Check(Fn<CreateTensorFn>(I_CreateTensorWithData)(mem, pins[i].AddrOfPinnedObject(), (UIntPtr)((long)data[i].Length * 4),
                        shapes[i], (UIntPtr)shapes[i].Length, 1 /* FLOAT */, out values[i]));
                    inNames[i] = Marshal.StringToHGlobalAnsi(names[i]);
                }
                var outputs = new IntPtr[1];
                Check(Fn<RunFn>(I_Run)(s.Handle, IntPtr.Zero, inNames, values, (UIntPtr)data.Length, outNames, (UIntPtr)1, outputs));
                IntPtr info; UIntPtr dc;
                Check(Fn<GetTypeShapeFn>(I_GetTensorTypeAndShape)(outputs[0], out info));
                Check(Fn<GetDimCountFn>(I_GetDimensionsCount)(info, out dc));
                outDims = new long[(int)dc];
                Check(Fn<GetDimsFn>(I_GetDimensions)(info, outDims, dc));
                long count = 1; foreach (var d in outDims) count *= d;
                IntPtr ptr;
                Check(Fn<GetDataFn>(I_GetTensorMutableData)(outputs[0], out ptr));
                var result = new float[count];
                Marshal.Copy(ptr, result, 0, (int)count);
                return result;
            }
            finally
            {
                foreach (var p in pins) if (p.IsAllocated) p.Free();
                foreach (var p in inNames) if (p != IntPtr.Zero) Marshal.FreeHGlobal(p);
                Marshal.FreeHGlobal(outNames[0]);
            }
        }

        // ---------------- işler ----------------

        static float[] ReadFloats(byte[] buf, int offset, int count)
        {
            var f = new float[count];
            Buffer.BlockCopy(buf, offset, f, 0, count * 4);
            return f;
        }

        static void WriteResult(string file, int w, int h, float[] data, int count)
        {
            var bytes = new byte[8 + count * 4];
            BitConverter.GetBytes(w).CopyTo(bytes, 0);
            BitConverter.GetBytes(h).CopyTo(bytes, 4);
            Buffer.BlockCopy(data, 0, bytes, 8, count * 4);
            File.WriteAllBytes(file, bytes);
        }

        public static int RunJob(string dir, string job, string inFile, string outFile)
        {
            try
            {
                string e = Init(dir);
                if (e != null) throw new Exception(e);
                var buf = File.ReadAllBytes(inFile);
                int w = BitConverter.ToInt32(buf, 0), h = BitConverter.ToInt32(buf, 4);
                if (job == "depth") JobDepth(dir, buf, w, h, outFile);
                else if (job == "inpaint") JobInpaint(dir, buf, w, h, outFile);
                else if (job == "upscale") JobUpscale(dir, buf, w, h, outFile);
                else throw new Exception("unknown job " + job);
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }

        // giriş: float32 [3][h][w] normalize RGB → çıkış: float32 [h][w] (büyük = yakın)
        static void JobDepth(string dir, byte[] buf, int w, int h, string outFile)
        {
            var s = Open(Path.Combine(dir, "model.onnx"));
            long[] dims;
            var outp = Run(s, new[] { s.Inputs[0] }, new[] { ReadFloats(buf, 8, w * h * 3) }, new[] { new long[] { 1, 3, h, w } }, out dims);
            int oh = (int)dims[dims.Length - 2], ow = (int)dims[dims.Length - 1];
            WriteResult(outFile, ow, oh, outp, ow * oh);
        }

        // giriş: RGB 0..1 [3][h][w] + maske [h][w] (1 = doldur) → çıkış: RGB 0..1 [3][h][w]
        static void JobInpaint(string dir, byte[] buf, int w, int h, string outFile)
        {
            var s = Open(Path.Combine(dir, "lama_fp32.onnx"));
            var img = ReadFloats(buf, 8, 3 * w * h);
            var mask = ReadFloats(buf, 8 + 3 * w * h * 4, w * h);
            long[] dims;
            var outp = Run(s, new[] { "image", "mask" }, new[] { img, mask }, new[] { new long[] { 1, 3, h, w }, new long[] { 1, 1, h, w } }, out dims);
            float mx = 0; for (int i = 0; i < outp.Length; i += 97) if (outp[i] > mx) mx = outp[i];
            float scale = mx > 2 ? 1f / 255f : 1f;      // model 0..255 ya da 0..1 döndürebilir
            for (int i = 0; i < outp.Length; i++) { float v = outp[i] * scale; outp[i] = v < 0 ? 0 : v > 1 ? 1 : v; }
            WriteResult(outFile, w, h, outp, outp.Length);
        }

        // giriş: RGB 0..1 [3][h][w] → çıkış: [3][2h][2w]; 384'lük karolar, 16 piksel kenar payı; ilerleme stdout'a
        static void JobUpscale(string dir, byte[] buf, int w, int h, string outFile)
        {
            const int TILE = 384, PAD = 16, SCALE = 2;
            var src = ReadFloats(buf, 8, w * h * 3);
            int W = w * SCALE, H = h * SCALE;
            // çıktı doğrudan 32 bit piksel olarak toplanır ve PNG yazılır (3 kanallı float dizisinin üçte biri bellek)
            var dst = new int[(long)W * H];
            var s = Open(Path.Combine(dir, "upscale_x2.onnx"));
            int total = ((w + TILE - 1) / TILE) * ((h + TILE - 1) / TILE), done = 0;
            for (int ty = 0; ty < h; ty += TILE)
                for (int tx = 0; tx < w; tx += TILE)
                {
                    int tw = Math.Min(TILE, w - tx), th = Math.Min(TILE, h - ty);
                    int x0 = Math.Max(0, tx - PAD), y0 = Math.Max(0, ty - PAD);
                    int x1 = Math.Min(w, tx + tw + PAD), y1 = Math.Min(h, ty + th + PAD);
                    int pw = x1 - x0, ph = y1 - y0;
                    // model (pixel-unshuffle) çift boyut ister: tek kalan kenar son satır/sütun tekrarlanarak doldurulur
                    int ew = pw + (pw & 1), eh = ph + (ph & 1);
                    var t = new float[3 * ew * eh];
                    for (int c = 0; c < 3; c++)
                        for (int yy = 0; yy < eh; yy++)
                        {
                            int sy = y0 + Math.Min(yy, ph - 1);
                            int to = c * ew * eh + yy * ew;
                            Array.Copy(src, c * w * h + sy * w + x0, t, to, pw);
                            if (ew > pw) t[to + pw] = t[to + pw - 1];
                        }
                    long[] dims;
                    var o = Run(s, new[] { s.Inputs[0] }, new[] { t }, new[] { new long[] { 1, 3, eh, ew } }, out dims);
                    int OW = ew * SCALE, OH = eh * SCALE, ox = (tx - x0) * SCALE, oy = (ty - y0) * SCALE, plane = OW * OH;
                    for (int yy = 0; yy < th * SCALE; yy++)
                    {
                        int so = (oy + yy) * OW + ox;
                        long doff = (long)(ty * SCALE + yy) * W + tx * SCALE;
                        for (int xx = 0; xx < tw * SCALE; xx++)
                            dst[doff + xx] = unchecked((int)0xFF000000) | (Byte(o[so + xx]) << 16) | (Byte(o[plane + so + xx]) << 8) | Byte(o[2 * plane + so + xx]);
                    }
                    done++;
                    Console.WriteLine("PROGRESS " + done + "/" + total);
                }
            src = null;
            using (var bmp = new System.Drawing.Bitmap(W, H, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                var d = bmp.LockBits(new System.Drawing.Rectangle(0, 0, W, H), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                Marshal.Copy(dst, 0, d.Scan0, dst.Length);
                bmp.UnlockBits(d);
                dst = null;
                bmp.Save(outFile, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        static int Byte(float v) { int b = (int)(v * 255f + 0.5f); return b < 0 ? 0 : b > 255 ? 255 : b; }
    }
}
