using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace Wallpaper3D
{
    static class W32
    {
        public const int WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_CLIPSIBLINGS = 0x04000000, WS_CLIPCHILDREN = 0x02000000;
        public const int WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80, WS_EX_TRANSPARENT = 0x20;
        public const uint SWP_NOMOVE = 0x2, SWP_NOSIZE = 0x1, SWP_NOACTIVATE = 0x10;

        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct PIXELFORMATDESCRIPTOR
        {
            public ushort nSize, nVersion; public uint dwFlags; public byte iPixelType, cColorBits, cRedBits, cRedShift,
                cGreenBits, cGreenShift, cBlueBits, cBlueShift, cAlphaBits, cAlphaShift, cAccumBits, cAccumRedBits,
                cAccumGreenBits, cAccumBlueBits, cAccumAlphaBits, cDepthBits, cStencilBits, cAuxBuffers, iLayerType, bReserved;
            public uint dwLayerMask, dwVisibleMask, dwDamageMask;
        }

        public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] public static extern int MapWindowPoints(IntPtr from, IntPtr to, ref POINT pt, int n);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr SetProcessDpiAwarenessContext(IntPtr ctx);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string s);

        [DllImport("gdi32.dll")] public static extern int ChoosePixelFormat(IntPtr hdc, ref PIXELFORMATDESCRIPTOR pfd);
        [DllImport("gdi32.dll")] public static extern bool SetPixelFormat(IntPtr hdc, int fmt, ref PIXELFORMATDESCRIPTOR pfd);
        [DllImport("gdi32.dll")] public static extern bool SwapBuffers(IntPtr hdc);

        public static string ClassOf(IntPtr h)
        {
            var sb = new StringBuilder(128);
            GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }
    }

    static class GL
    {
        const string L = "opengl32.dll";
        public const uint TEXTURE_2D = 0x0DE1, RGBA = 0x1908, BGRA = 0x80E1, UNSIGNED_BYTE = 0x1401,
            TEXTURE_MIN_FILTER = 0x2801, TEXTURE_MAG_FILTER = 0x2800, LINEAR = 0x2601, LINEAR_MIPMAP_LINEAR = 0x2703,
            TEXTURE_WRAP_S = 0x2802, TEXTURE_WRAP_T = 0x2803, CLAMP_TO_EDGE = 0x812F, GENERATE_MIPMAP = 0x8191,
            COLOR_BUFFER_BIT = 0x4000, QUADS = 0x0007, BLEND = 0x0BE2, SRC_ALPHA = 0x0302, ONE_MINUS_SRC_ALPHA = 0x0303,
            TEXTURE0 = 0x84C0, FRAGMENT_SHADER = 0x8B30, VERTEX_SHADER = 0x8B31, COMPILE_STATUS = 0x8B81, LINK_STATUS = 0x8B82,
            UNPACK_ALIGNMENT = 0x0CF5, SCISSOR_TEST = 0x0C11;

        [DllImport(L)] public static extern IntPtr wglCreateContext(IntPtr hdc);
        [DllImport(L)] public static extern bool wglMakeCurrent(IntPtr hdc, IntPtr ctx);
        [DllImport(L)] public static extern IntPtr wglGetCurrentContext();
        [DllImport(L)] public static extern IntPtr wglGetCurrentDC();
        [DllImport(L)] public static extern bool wglDeleteContext(IntPtr ctx);
        [DllImport(L, CharSet = CharSet.Ansi)] public static extern IntPtr wglGetProcAddress(string name);
        [DllImport(L)] public static extern void glViewport(int x, int y, int w, int h);
        [DllImport(L)] public static extern void glScissor(int x, int y, int w, int h);
        [DllImport(L)] public static extern void glClearColor(float r, float g, float b, float a);
        [DllImport(L)] public static extern void glClear(uint mask);
        [DllImport(L)] public static extern void glGenTextures(int n, uint[] tex);
        [DllImport(L)] public static extern void glDeleteTextures(int n, uint[] tex);
        [DllImport(L)] public static extern void glBindTexture(uint target, uint tex);
        [DllImport(L)] public static extern void glTexImage2D(uint target, int level, int internalFmt, int w, int h, int border, uint fmt, uint type, IntPtr data);
        [DllImport(L)] public static extern void glTexSubImage2D(uint target, int level, int x, int y, int w, int h, uint fmt, uint type, IntPtr data);
        [DllImport(L)] public static extern uint glGetError();
        [DllImport(L)] public static extern void glTexParameteri(uint target, uint pname, int v);
        [DllImport(L)] public static extern void glPixelStorei(uint pname, int v);
        [DllImport(L)] public static extern void glBegin(uint mode);
        [DllImport(L)] public static extern void glEnd();
        [DllImport(L)] public static extern void glVertex2f(float x, float y);
        [DllImport(L)] public static extern void glTexCoord2f(float s, float t);
        [DllImport(L)] public static extern void glEnable(uint cap);
        [DllImport(L)] public static extern void glDisable(uint cap);
        [DllImport(L)] public static extern void glBlendFunc(uint s, uint d);
        [DllImport(L)] public static extern void glFinish();
        [DllImport(L)] public static extern IntPtr glGetString(uint name);
        [DllImport(L)] public static extern void glReadPixels(int x, int y, int w, int h, uint fmt, uint type, IntPtr data);
    }

    // Bir fotoğraf + derinlik haritası (+ yumuşatılmış kopya) (GPU dokuları)
    class GLImage
    {
        public SceneProfile Scene;
        public uint Photo, Depth, Soft, Bg;
        public bool Layered;               // ön plan ayrıldı + arka plan dolduruldu
        public bool Provisional;           // katmanlar henüz hazır değil: kenar izi görünmesin diye hareket kısılır
        public uint Caption;               // masaüstü yazısı dokusu (0: yok)
        public int CapW, CapH, CapRefH;
        public int Width, Height;
        public float Strength, Focus;   // 0..1
    }

    // Görüntü ayarları (değişmez kopya olarak iş parçacıkları arasında paylaşılır).
    // 3.2: hava durumu, ışık, renk havası ve film efektleri sadelik için kaldırıldı.
    class FxSettings
    {
        public bool Adaptive;
        public bool Perspective;
        public int Atmosphere;
        public bool Daylight;
        public int Camera = 1;           // 0 kapalı, 1 fare, 2 süzülme, 3 fare + süzülme
        public int KenBurns;             // 0 kapalı, 1 yavaş, 2 belgesel, 3 canlı
        public int Dof;                  // 0 kapalı, 1 tilt-shift, 2 sinematik, 3 rüya
        public float DofAmount = 0.5f;

        [System.Web.Script.Serialization.ScriptIgnore]
        public bool Parallax { get { return Camera != 0; } }

        // sürekli kare gerektiren (animasyonlu) ayar var mı?
        [System.Web.Script.Serialization.ScriptIgnore]
        public bool Animated { get { return KenBurns > 0 || Camera >= 2 || Atmosphere > 0; } }

        public FxSettings Clone() { return (FxSettings)MemberwiseClone(); }
    }

    // Tek karede çizim parametreleri
    class RenderFrame
    {
        public float OffsetX, OffsetY;
        public float MX, MY;             // yumuşatılmış paralaks konumu -1..1
        public float Alpha = 1f;
        public bool ShowDepth, Plain;    // Plain: efektsiz karşılaştırma
        public double Time;              // saniye
        public int Quality = 1;          // 0 düşük (zayıf ekran kartı), 1 yüksek
        public FxSettings Fx = new FxSettings();
        public int CapPos;               // masaüstü yazısı: 0 kapalı, 1 sol üst, 2 sağ üst, 3 sol alt, 4 sağ alt
        public float CapInsetTop, CapInsetBottom;   // görev çubuğu payı (piksel)
    }

    // Ekran dışı çizim hedefi (FBO + doku). Canlı duvar kağıdında her monitörün son karesi burada tutulur:
    // değişmeyen ya da örtülü monitör yeniden hesaplanmaz, yalnızca bu doku pencereye kopyalanır.
    class RenderTarget { public uint Fbo, Tex; public int W, H; }

    // Bir görselin dokulara yüklenmeye hazır hâli (bkz. GLView.Prepare). Photo ve Layer çağırana aittir; Soft ve Depth buraya.
    class TexSource : IDisposable
    {
        public SceneProfile Scene;
        public Bitmap Photo, Layer, Soft, Depth;
        public void Dispose()
        {
            if (Soft != null) { Soft.Dispose(); Soft = null; }
            if (Depth != null) { Depth.Dispose(); Depth = null; }
        }
    }

    // Süren bir doku yüklemesi (bkz. GLView.BeginImage / StepImage)
    class ImageUpload
    {
        internal Bitmap[] Maps; internal bool[] Mip; internal uint[] Tex;
        internal int Index, Row;
        internal Bitmap Locked; internal BitmapData Data;
        public GLImage Image;
    }

    // OpenGL ile derinlik-paralaksı çizen sınıf. Oluşturulduğu iş parçacığında kullanılmalıdır.
    class GLView : IDisposable
    {
        delegate uint CreateShaderD(uint type);
        delegate void ShaderSourceD(uint s, int count, string[] src, int[] len);
        delegate void UIntD(uint s);
        delegate void GetIvD(uint s, uint pname, out int v);
        delegate void GetLogD(uint s, int max, out int len, StringBuilder log);
        delegate uint CreateProgramD();
        delegate void AttachD(uint p, uint s);
        delegate int GetUniformD(uint p, string name);
        delegate void Uniform1iD(int loc, int v);
        delegate void Uniform1fD(int loc, float v);
        delegate void Uniform2fD(int loc, float a, float b);
        delegate void Uniform3fD(int loc, float a, float b, float c);
        delegate void Uniform4fD(int loc, float a, float b, float c, float d);
        delegate int SwapIntervalD(int i);
        delegate void GenD(int n, uint[] ids);
        delegate void BindD(uint target, uint id);
        delegate void FbTexD(uint target, uint attach, uint textarget, uint tex, int level);
        delegate uint StatusD(uint target);

        UIntD glUseProgram, glActiveTexture;
        Uniform1iD glUniform1i;
        Uniform1fD glUniform1f;
        Uniform2fD glUniform2f;
        Uniform3fD glUniform3f;
        Uniform4fD glUniform4f;
        GetUniformD getU;
        GenD genFb, delFb;
        UIntD genMip;          // glGenerateMipmap (yoksa null: eski GENERATE_MIPMAP yolu)
        BindD bindFb;
        FbTexD fbTex;
        StatusD fbStatus;

        readonly IntPtr hwnd;
        IntPtr hdc, ctx;
        uint prog, blitProg;
        uint fbo, fboTex;
        int fboW, fboH;
        readonly System.Collections.Generic.Dictionary<string, int> loc = new System.Collections.Generic.Dictionary<string, int>();   // uniform konumları

        const string VS = @"
uniform float flipY;
varying vec2 v;
void main() { v = gl_MultiTexCoord0.xy; gl_Position = vec4(gl_Vertex.x, gl_Vertex.y * flipY, 0.0, 1.0); }";

        const string FS = @"
uniform sampler2D tex;
uniform sampler2D soft;
uniform sampler2D dep;      // katmanlı: r ön plan derinliği, g arka plan derinliği, b doldurulan bölge
                            // tek katman: r derinlik, g etekli derinlik, b-a eteğin dışa bakan yönü
uniform sampler2D bgt;      // rgb: doldurulmuş arka plan, a: ön plan maskesi
uniform float layered;
uniform vec2 off;
uniform vec2 offn;          // off yönü (doku pikseli ölçüsünde, birim uzunlukta)
uniform vec2 scl;
uniform vec2 ctr;
uniform float focus;
uniform float alpha;
uniform float mode;
uniform vec2 texSize;
uniform float parallax;
uniform float perspectiveAmount;
uniform vec4 climate; // mode, seconds, aspect, twilight
uniform float quality;
uniform vec3 dof;           // x: tür, y: miktar, z: tilt-shift merkezi
uniform sampler2D cap;      // masaüstü yazısı (eser adı + sahibi)
uniform vec4 capR;          // ekrandaki yeri: x0, y0, x1, y1 (0..1, üst sol orijin)
uniform float capOn;
varying vec2 v;

// Paralaks, komşu iki pikselin doku koordinatını nesne kenarında onlarca piksel ayırır; ekran kartı o piksellerde
// küçültülmüş (bulanık) dokuyu seçer ve kenar boyunca ince, bulanık renkli bir çizgi çıkar. Bu yüzden doku ayrıntı düzeyi,
// kaydırılmamış (kesintisiz) koordinatın türevinden verilir. Uzantı yoksa (çok eski kart) eski örnekleme kullanılır.
#ifdef GRAD
vec2 gdx, gdy;
#define TEX(s, uv) texture2DGradARB(s, uv, gdx, gdy)
#define TEXB(s, uv, b) texture2DGradARB(s, uv, gdx * exp2(b), gdy * exp2(b))
#else
#define TEX(s, uv) texture2D(s, uv)
#define TEXB(s, uv, b) texture2D(s, uv, b)
#endif

// Catmull-Rom (bikübik) örnekleme
vec3 sharpSample(sampler2D tex, vec2 uv) {
    vec2 sp = uv * texSize;
    vec2 t1 = floor(sp - 0.5) + 0.5;
    vec2 f = sp - t1;
    vec2 w0 = f * (-0.5 + f * (1.0 - 0.5 * f));
    vec2 w1 = 1.0 + f * f * (-2.5 + 1.5 * f);
    vec2 w2 = f * (0.5 + f * (2.0 - 1.5 * f));
    vec2 w3 = f * f * (-0.5 + 0.5 * f);
    vec2 w12 = w1 + w2;
    vec2 p0 = (t1 - 1.0) / texSize;
    vec2 p3 = (t1 + 2.0) / texSize;
    vec2 p12 = (t1 + w2 / w12) / texSize;
    vec3 r = TEX(tex, vec2(p0.x, p0.y)).rgb * w0.x * w0.y
           + TEX(tex, vec2(p12.x, p0.y)).rgb * w12.x * w0.y
           + TEX(tex, vec2(p3.x, p0.y)).rgb * w3.x * w0.y
           + TEX(tex, vec2(p0.x, p12.y)).rgb * w0.x * w12.y
           + TEX(tex, vec2(p12.x, p12.y)).rgb * w12.x * w12.y
           + TEX(tex, vec2(p3.x, p12.y)).rgb * w3.x * w12.y
           + TEX(tex, vec2(p0.x, p3.y)).rgb * w0.x * w3.y
           + TEX(tex, vec2(p12.x, p3.y)).rgb * w12.x * w3.y
           + TEX(tex, vec2(p3.x, p3.y)).rgb * w3.x * w3.y;
    return clamp(r, 0.0, 1.0);
}

// ch 1: arka plan derinliği (katmanlı). ch 0: tek katmanın derinliği; arkası açılan kenarda (eteğin yönü kayma yönüne
// bakıyorsa) etekli derinlik kullanılır, örten kenarda keskin derinlik.
float depthAt(vec2 q, float ch) {
    vec4 dd = texture2D(dep, q);
    if (ch > 0.5) return dd.g;
    if (layered > 0.5) return dd.r;
    return dd.r + (dd.g - dd.r) * smoothstep(-0.15, 0.5, dot(dd.ba * 2.0 - 1.0, offn));
}

// paralaks oklüzyon: ışını yakından uzağa ilerletip yüzeye ilk çarptığı katmanı bulur
vec2 pom(vec2 base, float ch) {
    if (parallax < 0.5) return base;
    int N = quality > 0.5 ? 32 : 16;
    float stepL = 1.0 / float(N);
    float layer = 1.0;
    vec2 q = base + off * (layer - focus);
    float d = depthAt(q, ch);
    float prevLayer = layer; float prevD = d; vec2 prevQ = q;
    for (int i = 0; i < 32; i++) {
        if (i >= N || d >= layer) break;
        prevLayer = layer; prevD = d; prevQ = q;
        layer -= stepL;
        q = base + off * (layer - focus);
        d = depthAt(q, ch);
    }
    float a = d - layer;
    float b = prevD - prevLayer;
    float t = (a - b) != 0.0 ? clamp(a / (a - b), 0.0, 1.0) : 0.0;
    return mix(q, prevQ, t);
}

// Arka yüzey (dep.g): uzaktan yakına ilk kesişim. Yakından taranırsa ışın, nesnenin iç tarafındaki basamağa takılır
// ve kenarda tarak gibi çizgiler oluşur.
vec2 bgHit(vec2 base) {
    if (parallax < 0.5) return base;
    float n = quality > 0.5 ? 20.0 : 14.0;
    float lo = 0.0, hi = 1.0;
    for (int i = 0; i <= 20; i++) {
        float d = float(i) / n;
        if (d > 1.0) break;
        if (texture2D(dep, base + off * (d - focus)).g <= d) { hi = d; lo = max(0.0, d - 1.0 / n); break; }
    }
    for (int i = 0; i < 4; i++) {
        float mid = 0.5 * (lo + hi);
        if (texture2D(dep, base + off * (mid - focus)).g <= mid) hi = mid; else lo = mid;
    }
    return base + off * (hi - focus);
}

// Ön yüzey (dep.r): yakından uzağa ilk kesişim. Kesişim yalnızca derinlik iki örnek arasında sıçramıyorsa sayılır;
// sıçrama, basamağın yan duvarıdır ve atlanır (yoksa kenardaki doku duvar boyunca sündürülürdü). xy: konum, z: bulundu.
vec3 fgHit(vec2 base) {
    if (parallax < 0.5) return vec3(base, 1.0);
    // Ön yüzey derinliği (dep.r) maskenin dışına yumuşakça yayılmıştır, basamak içermez: yakından uzağa ilk kesişim
    // aranır ve iki örnek arasında doğrusal ara değerle yeri bulunur. Sonuç komşu pikseller arasında süreklidir.
    float n = quality > 0.5 ? 32.0 : 22.0;
    float d = 1.0, pd = 1.0;
    float v = texture2D(dep, base + off * (d - focus)).r, pvv = v;
    for (int i = 0; i < 32; i++) {
        if (v >= d || d <= 0.0) break;
        pd = d; pvv = v;
        d = max(0.0, d - 1.0 / n);
        v = texture2D(dep, base + off * (d - focus)).r;
    }
    float a = v - d, b = pvv - pd;
    float t = (a - b) != 0.0 ? clamp(a / (a - b), 0.0, 1.0) : 0.0;
    float hit = mix(d, pd, t);
    return vec3(base + off * (hit - focus), 1.0);
}

// alan derinliği (useBg: arka plan katmanı, bulanıklık doldurulmuş arka plandan alınır)
vec3 shade(vec3 c, vec2 p, float sd, vec2 suv, float useBg) {
    if (dof.x > 0.5) {
        float coc;
        if (dof.x < 1.5) coc = smoothstep(0.06, 0.38, abs(suv.y - dof.z));
        else if (dof.x < 2.5) coc = smoothstep(0.04, 0.42, abs(sd - focus));
        else coc = 0.35 + 0.65 * smoothstep(0.05, 0.5, abs(sd - focus));
        float b = coc * dof.y;
        vec3 s1, s2, s3;
        if (useBg > 0.5) { s1 = TEXB(bgt, p, 2.2).rgb; s2 = TEXB(bgt, p, 3.8).rgb; s3 = TEXB(bgt, p, 4.8).rgb; }
        else { s1 = TEX(soft, p).rgb; s2 = TEXB(soft, p, 1.6).rgb; s3 = TEXB(soft, p, 2.5).rgb; }
        vec3 blurred = mix(s1, s2, clamp(b * 1.6 - 0.6, 0.0, 1.0));
        c = mix(c, blurred, clamp(b * 1.7, 0.0, 1.0));
        if (dof.x > 2.5) c += s3 * 0.18 * dof.y;
    }
    return c;
}

float hashCell(vec2 p) {
    vec3 h = fract(vec3(p.xyx) * vec3(.1031,.1030,.0973));
    h += dot(h,h.yzx+33.33);
    return fract((h.x+h.y)*h.z);
}
float precipitation(vec2 uv, float t, float scale, float snow) {
    vec2 p = uv * scale;
    p.x -= p.y * mix(-0.18,0.08,snow);
    p.y -= t * mix(19.0,1.12,snow);
    vec2 id = floor(p);
    float seed = hashCell(id);
    vec2 q = fract(p)-vec2(0.23+seed*0.54,0.5);
    q.x += snow*0.16*sin(t*1.1+seed*53.0);
    q.y *= mix(.08,1.0,snow);
    float r = mix(.015,.045,snow) * (.6+.4*seed);
    return (1.0-smoothstep(.12*r,r,length(q))) * smoothstep(.52,.95,seed);
}
void main() {
    vec2 suv = vec2(v.x, 1.0 - v.y);
    vec2 ray = suv - 0.5;
    // Gentle off-axis perspective. Only contract the image plane so corners remain covered.
    if (perspectiveAmount > 0.5 && mode > -0.5) ray /= 1.0 + max(0.0, length(off)*0.72 + dot(ray,off));
    vec2 base = ray * scl + 0.5 + ctr;
    float t = climate.y;
    if (climate.x == 4.0) {
        float a = (1.0-smoothstep(.65,.95,texture2D(dep,base).r))*smoothstep(0.55,0.85,suv.y) * (1.0-smoothstep(0.94,1.0,suv.y));
        base.y += scl.y*a*0.0013*(sin(165.0*suv.y+7.0*suv.x+t*1.9)+0.48*sin(305.0*suv.y-11.0*suv.x-t*2.4));
    }
#ifdef GRAD
    gdx = dFdx(base); gdy = dFdy(base);
#endif
    if (mode > 0.5) { gl_FragColor = vec4(vec3(texture2D(dep, pom(base, 0.0)).r), alpha); return; }
    if (mode < -0.5) { gl_FragColor = vec4(sharpSample(tex, base), alpha); return; }   // karşılaştırma: efektsiz

    vec3 c; float sd; vec2 pb;
    if (layered > 0.5) {
        // arka yüzey: ön nesneler çıkarılıp arkası doldurulmuş görüntü
        pb = bgHit(base);
        // Doldurulmuş arka plan düşük çözünürlüklüdür: yalnızca gerçekten doldurulan şeritte (dep.b) kullanılır,
        // geri kalan her yerde tam çözünürlüklü fotoğraf (dışarıdaki her piksel zaten fotoğrafın aynısıdır).
        vec4 dpb = texture2D(dep, pb);
        float fillW = dpb.b;
        vec3 bgc = fillW > 0.001 ? mix(sharpSample(tex, pb), TEX(bgt, pb).rgb, fillW) : sharpSample(tex, pb);
        c = shade(bgc, pb, dpb.g, suv, 1.0);
        // ön yüzey: kendi derinliğiyle tek parça kayan katman
        vec3 fh = fgHit(base);
        vec2 pf = fh.xy;
        float fa = TEX(bgt, pf).a * fh.z;
        if (fa > 0.001) {
            vec3 cf = shade(sharpSample(tex, pf), pf, texture2D(dep, pf).r, suv, 0.0);
            c = mix(c, cf, fa);
        }
        float travel = length((pf-pb)*texSize);
        if (travel < 1.5 && dof.x < .5)
            c = mix(sharpSample(tex,pb),c,smoothstep(0.0,1.5,travel));
    } else {
        pb = pom(base, 0.0);
        c = shade(sharpSample(tex, pb), pb, texture2D(dep, pb).r, suv, 0.0);
    }
    if (climate.x > 0.5 && climate.x < 2.5) {
        vec2 uv = suv * vec2(climate.z,1.0);
        float snow = step(1.5,climate.x);
        float s = precipitation(uv,t,24.0,snow)*0.52;
        if (quality > .5) s += precipitation(uv,t*.71+8.2,41.0,snow)*.32;
        c = mix(c, vec3(.88,.94,1.0),s);
    }
    if (climate.x == 3.0 || climate.x == 5.0) {
        float z = texture2D(dep,pb).r;
        vec2 p = vec2(suv.x*climate.z-t*.015,suv.y);
        float haze = .46+.22*sin(p.x*5.0+p.y*7.0)+.16*sin(p.y*17.0+sin(p.x*9.0)+t*.09)+.12*sin(p.x*14.0-p.y*23.0);
        float amount = climate.x == 3.0 ? .08+.30*haze : .42*smoothstep(.33,.85,haze)*(1.0-smoothstep(.12,.53,p.y));
        c = mix(c,vec3(.84,.88,.92),amount*(1.0-smoothstep(.08,.84,z)));
    }
    c *= mix(vec3(1.0),vec3(.68,.74,.86),climate.w);
    if (capOn > 0.5 && suv.x >= capR.x && suv.x <= capR.z && suv.y >= capR.y && suv.y <= capR.w) {
        // r: yazı kapsaması, g: yazı parlaklığı, b: vurgu çizgisi, a: cam plaka
        vec4 m = texture2D(cap, (suv - capR.xy) / (capR.zw - capR.xy));
        if (m.a > 0.0) {
            // buzlu cam: arkadaki görüntünün çok yumuşak kopyası, parlaklığına göre koyulaştırılır
            // (koyu görselde neredeyse görünmez, açık görselde yazının okunacağı kadar koyu)
            vec3 fr = TEXB(soft, pb, 3.0).rgb;
            float L = dot(fr, vec3(0.299, 0.587, 0.114));
            float k = clamp(0.20 + 0.85 * (L - 0.20), 0.16, 0.74);
            vec3 glass = mix(mix(fr, vec3(L), 0.15), vec3(0.02, 0.02, 0.025), k);
            c = mix(c, glass, m.a);
            c += vec3(m.a * (1.0 - m.a) * 0.35);            // kenarda ince parıltı
            c = mix(c, vec3(1.0, 0.47, 0.30), m.b * m.a);   // vurgu çizgisi
            c = mix(c, vec3(m.g), m.r);                     // yazı
        }
    }
    gl_FragColor = vec4(clamp(c, 0.0, 1.0), alpha);
}";

        public GLView(IntPtr hwnd)
        {
            this.hwnd = hwnd;
            hdc = W32.GetDC(hwnd);
            var pfd = new W32.PIXELFORMATDESCRIPTOR();
            pfd.nSize = (ushort)Marshal.SizeOf(typeof(W32.PIXELFORMATDESCRIPTOR));
            pfd.nVersion = 1;
            pfd.dwFlags = 0x4 | 0x20 | 0x1; // DRAW_TO_WINDOW | SUPPORT_OPENGL | DOUBLEBUFFER
            pfd.cColorBits = 32;
            pfd.cAlphaBits = 8;
            int fmt = W32.ChoosePixelFormat(hdc, ref pfd);
            if (fmt == 0 || !W32.SetPixelFormat(hdc, fmt, ref pfd)) throw new Exception("pixel format");
            ctx = GL.wglCreateContext(hdc);
            if (ctx == IntPtr.Zero) throw new Exception("OpenGL context");
            MakeCurrent();

            glUseProgram = Fn<UIntD>("glUseProgram");
            glActiveTexture = Fn<UIntD>("glActiveTexture");
            glUniform1i = Fn<Uniform1iD>("glUniform1i");
            glUniform1f = Fn<Uniform1fD>("glUniform1f");
            glUniform2f = Fn<Uniform2fD>("glUniform2f");
            glUniform3f = Fn<Uniform3fD>("glUniform3f");
            glUniform4f = Fn<Uniform4fD>("glUniform4f");
            try { Fn<SwapIntervalD>("wglSwapIntervalEXT")(1); } catch { }
            genMip = TryFn<UIntD>("glGenerateMipmap");

            try { prog = BuildProgram(true); }
            catch (Exception ex) { Store.Log("shader: gradient sampling unavailable (" + ex.Message.Trim() + ")"); prog = BuildProgram(false); }
            glUseProgram(prog);
            getU = Fn<GetUniformD>("glGetUniformLocation");
            glUniform1i(U("tex"), 0);
            glUniform1i(U("dep"), 1);
            glUniform1i(U("soft"), 2);
            glUniform1i(U("bgt"), 3);
            glUniform1i(U("cap"), 5);
            glUniform1f(U("flipY"), 1f);
            GL.glBlendFunc(GL.SRC_ALPHA, GL.ONE_MINUS_SRC_ALPHA);
        }

        int U(string name)
        {
            int l;
            if (!loc.TryGetValue(name, out l)) { l = getU(prog, name); loc[name] = l; }
            return l;
        }

        T Fn<T>(string name) where T : class
        {
            var r = TryFn<T>(name);
            if (r == null) throw new Exception("OpenGL 2.0: " + name);
            return r;
        }

        T TryFn<T>(string name) where T : class
        {
            IntPtr p = GL.wglGetProcAddress(name);
            if (p == IntPtr.Zero || p == new IntPtr(1) || p == new IntPtr(2) || p == new IntPtr(3) || p == new IntPtr(-1)) return null;
            return (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
        }

        uint BuildProgram(bool grad)
        {
            return BuildProgram(VS, (grad ? "#extension GL_ARB_shader_texture_lod : require\n#define GRAD\n" : "") + FS);
        }

        uint BuildProgram(string vs, string fs)
        {
            var createShader = Fn<CreateShaderD>("glCreateShader");
            var shaderSource = Fn<ShaderSourceD>("glShaderSource");
            var compile = Fn<UIntD>("glCompileShader");
            var getShaderiv = Fn<GetIvD>("glGetShaderiv");
            var getShaderLog = Fn<GetLogD>("glGetShaderInfoLog");
            var createProgram = Fn<CreateProgramD>("glCreateProgram");
            var attach = Fn<AttachD>("glAttachShader");
            var link = Fn<UIntD>("glLinkProgram");
            var getProgramiv = Fn<GetIvD>("glGetProgramiv");
            var getProgramLog = Fn<GetLogD>("glGetProgramInfoLog");

            uint p = createProgram();
            foreach (var pair in new[] { new object[] { GL.VERTEX_SHADER, vs }, new object[] { GL.FRAGMENT_SHADER, fs } })
            {
                uint s = createShader((uint)pair[0]);
                shaderSource(s, 1, new[] { (string)pair[1] }, null);
                compile(s);
                int ok; getShaderiv(s, GL.COMPILE_STATUS, out ok);
                if (ok == 0)
                {
                    var sb = new StringBuilder(8192); int len;
                    getShaderLog(s, sb.Capacity, out len, sb);
                    throw new Exception("Shader: " + sb);
                }
                attach(p, s);
            }
            link(p);
            int linked; getProgramiv(p, GL.LINK_STATUS, out linked);
            if (linked == 0)
            {
                var sb = new StringBuilder(8192); int len;
                getProgramLog(p, sb.Capacity, out len, sb);
                throw new Exception("Shader link: " + sb);
            }
            return p;
        }

        // Bağlam bu iş parçacığında zaten geçerliyse wglMakeCurrent çağrılmaz: çağrı GDI kilidini bekler ve başka bir iş
        // parçacığı o sırada fotoğraf çözüyorsa (GDI+) 100 ms'den uzun takılabilir (ölçüm: görsel değişirken 121 ms).
        public bool MakeCurrent()
        {
            if (GL.wglGetCurrentContext() == ctx && GL.wglGetCurrentDC() == hdc) return true;
            return GL.wglMakeCurrent(hdc, ctx);
        }

        // Sürücü belleği tükendi ya da bağlam düştü mü (sürücü sıfırlanması, ekran kartı değişimi)? Öyleyse hata metni döner;
        // çağıran bağlamı yeniden kurar. Başka hata kodları (zararsız) yok sayılır.
        public string FatalError()
        {
            for (int i = 0; i < 8; i++)
            {
                uint e = GL.glGetError();
                if (e == 0) return null;
                if (e == 0x0505) return "OpenGL out of memory";
                if (e == 0x0507) return "OpenGL context lost";
            }
            return null;
        }

        uint NewTexture(bool mip)
        {
            var t = new uint[1];
            GL.glGenTextures(1, t);
            GL.glBindTexture(GL.TEXTURE_2D, t[0]);
            GL.glTexParameteri(GL.TEXTURE_2D, GL.TEXTURE_MIN_FILTER, (int)(mip ? GL.LINEAR_MIPMAP_LINEAR : GL.LINEAR));
            GL.glTexParameteri(GL.TEXTURE_2D, GL.TEXTURE_MAG_FILTER, (int)GL.LINEAR);
            GL.glTexParameteri(GL.TEXTURE_2D, GL.TEXTURE_WRAP_S, (int)GL.CLAMP_TO_EDGE);
            GL.glTexParameteri(GL.TEXTURE_2D, GL.TEXTURE_WRAP_T, (int)GL.CLAMP_TO_EDGE);
            // küçültülmüş kopyalar (mipmap): glGenerateMipmap ekran kartında üretir. Eski GENERATE_MIPMAP yolunda sürücü
            // bunu işlemcide yapıyor (ölçüm: 2208x1472 fotoğrafta 90 ms yerine 21 ms)
            if (mip && genMip == null) GL.glTexParameteri(GL.TEXTURE_2D, GL.GENERATE_MIPMAP, 1);
            GL.glPixelStorei(GL.UNPACK_ALIGNMENT, 4);
            return t[0];
        }

        uint Upload(Bitmap b, bool mip)
        {
            uint t = NewTexture(mip);
            var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try { GL.glTexImage2D(GL.TEXTURE_2D, 0, (int)GL.RGBA, b.Width, b.Height, 0, GL.BGRA, GL.UNSIGNED_BYTE, d.Scan0); }
            finally { b.UnlockBits(d); }
            if (mip && genMip != null) genMip(GL.TEXTURE_2D);
            return t;
        }

        // Yumuşak kopya: 1/10'a küçültüp 1/4'e büyütmek geniş, pürüzsüz bir Gauss bulanıklığı verir
        static Bitmap MakeSoft(Bitmap photo)
        {
            int w4 = Math.Max(8, photo.Width / 4), h4 = Math.Max(8, photo.Height / 4);
            int w10 = Math.Max(4, photo.Width / 12), h10 = Math.Max(4, photo.Height / 12);
            using (var small = new Bitmap(w10, h10, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(small))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                    g.DrawImage(photo, new Rectangle(0, 0, w10, h10));
                }
                var soft = new Bitmap(w4, h4, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(soft))
                using (var ia = new ImageAttributes())
                {
                    ia.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                    g.DrawImage(small, new Rectangle(0, 0, w4, h4), 0, 0, w10, h10, GraphicsUnit.Pixel, ia);
                }
                return soft;
            }
        }

        // Yüklemeden önceki işlemci işi (yumuşak kopya, derinlik eteği): GL çağrısı içermez, herhangi bir iş parçacığında
        // çalışır. Canlı duvar kağıdı bunu görseli yükleyen iş parçacığında yapar; çizim iş parçacığı yalnızca dokuları yükler.
        // layer: RGB doldurulmuş arka plan + A ön plan maskesi; bgDepth: arka plan derinliği (ikisi de isteğe bağlı)
        public static TexSource Prepare(Bitmap photo, Bitmap depth, Bitmap layer = null, Bitmap bgDepth = null)
        {
            var src = new TexSource { Photo = photo, Layer = layer };
            try
            {
                src.Soft = MakeSoft(photo);
                src.Depth = MergeDepth(depth, layer != null ? bgDepth : null, out src.Scene);
                if (src.Layer != null && bgDepth == null)
                {
                    src.Layer.Dispose();
                    src.Layer = null;
                }
            }
            catch { src.Dispose(); throw; }
            return src;
        }

        public GLImage CreateImage(Bitmap photo, Bitmap depth, bool mip, Bitmap layer = null, Bitmap bgDepth = null)
        {
            using (var src = Prepare(photo, depth, layer, bgDepth))
            {
                var up = BeginImage(src);
                while (!StepImage(up, int.MaxValue)) { }
                return up.Image;
            }
        }

        // Parça parça yükleme: büyük fotoğrafın tek seferde yüklenmesi çizimi onlarca-yüzlerce ms durdurur (4K'da 0,5 sn).
        // Canlı duvar kağıdı her karenin ardından bir dilim yükler; eski görsel bu sırada akıcı kalır.
        public ImageUpload BeginImage(TexSource src)
        {
            bool layered = src.Layer != null;
            return new ImageUpload
            {
                Maps = layered ? new[] { src.Soft, src.Depth, src.Photo, src.Layer } : new[] { src.Soft, src.Depth, src.Photo },
                Mip = new[] { true, false, true, true },
                Tex = new uint[4],
                Image = new GLImage { Scene = src.Scene, Width = src.Photo.Width, Height = src.Photo.Height, Layered = layered }
            };
        }

        // En çok maxPixels piksel yükler; görselin tamamı yüklendiyse true döner (Image kullanıma hazırdır).
        public bool StepImage(ImageUpload u, int maxPixels)
        {
            MakeCurrent();
            long budget = maxPixels;
            while (u.Index < u.Maps.Length)
            {
                var b = u.Maps[u.Index];
                bool mip = u.Mip[u.Index];
                int w = b.Width, h = b.Height;
                if (u.Locked == null)
                {
                    u.Tex[u.Index] = NewTexture(mip);
                    u.Data = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    u.Locked = b; u.Row = 0;
                    // eski mipmap yolu her dilimde bütün düzeyleri yeniden üretirdi: orada doku tek seferde yüklenir
                    if (mip && genMip == null) { GL.glTexImage2D(GL.TEXTURE_2D, 0, (int)GL.RGBA, w, h, 0, GL.BGRA, GL.UNSIGNED_BYTE, u.Data.Scan0); u.Row = h; budget -= (long)w * h; }
                    else GL.glTexImage2D(GL.TEXTURE_2D, 0, (int)GL.RGBA, w, h, 0, GL.BGRA, GL.UNSIGNED_BYTE, IntPtr.Zero);
                }
                else GL.glBindTexture(GL.TEXTURE_2D, u.Tex[u.Index]);
                if (u.Row < h)
                {
                    int rows = (int)Math.Min(h - u.Row, Math.Max(16, budget / w));
                    GL.glPixelStorei(GL.UNPACK_ALIGNMENT, 4);
                    GL.glTexSubImage2D(GL.TEXTURE_2D, 0, 0, u.Row, w, rows, GL.BGRA, GL.UNSIGNED_BYTE, new IntPtr(u.Data.Scan0.ToInt64() + (long)u.Row * u.Data.Stride));
                    u.Row += rows; budget -= (long)w * rows;
                }
                if (u.Row >= h)
                {
                    b.UnlockBits(u.Data); u.Locked = null; u.Data = null;
                    if (mip && genMip != null) genMip(GL.TEXTURE_2D);
                    u.Index++;
                }
                if (budget <= 0 && u.Index < u.Maps.Length) return false;
            }
            var img = u.Image;
            if (img.Photo == 0)
            {
                img.Soft = u.Tex[0]; img.Depth = u.Tex[1]; img.Photo = u.Tex[2];
                img.Bg = img.Layered ? u.Tex[3] : img.Photo;
            }
            return true;
        }

        // yarım kalan yüklemeyi bırak (dokular silinir, kilit açılır)
        public void AbortImage(ImageUpload u)
        {
            if (u == null) return;
            try { if (u.Locked != null) { u.Locked.UnlockBits(u.Data); u.Locked = null; } } catch { }
            if (u.Image != null && u.Image.Photo != 0) return;   // tamamlandı: dokular artık görsele ait
            MakeCurrent();
            foreach (var t in u.Tex) if (t != 0) GL.glDeleteTextures(1, new[] { t });
            u.Tex = new uint[4];
        }

        // Katmanlı: R ön plan derinliği, G arka plan derinliği, B doldurulan bölge. Tek katman: bkz. Skirt.
        static Bitmap MergeDepth(Bitmap depth, Bitmap bgDepth, out SceneProfile scene)
        {
            int w = depth.Width, h = depth.Height;
            var o = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var src = new int[w * h];
            var d = depth.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(d.Scan0, src, 0, src.Length); depth.UnlockBits(d);
            scene = new SceneProfile(src, w, h);
            int[] bg = null;
            if (bgDepth != null)
            {
                using (var r = bgDepth.Width == w && bgDepth.Height == h ? (Bitmap)bgDepth.Clone() : new Bitmap(bgDepth, w, h))
                {
                    bg = new int[w * h];
                    var bd = r.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    Marshal.Copy(bd.Scan0, bg, 0, bg.Length); r.UnlockBits(bd);
                }
            }
            var px = bg == null ? Skirt(src, w, h, scene.FineDetail) : new int[w * h];
            if (bg != null)
                for (int i = 0; i < px.Length; i++)
                {
                    // R: ön plan katmanının (kenardan dışarı uzatılmış) derinliği, G: arka plan derinliği, B: doldurulan bölge
                    int r0 = bg[i] & 255, g0 = (bg[i] >> 16) & 255, b0 = (bg[i] >> 8) & 255;
                    px[i] = unchecked((int)0xFF000000) | (r0 << 16) | (g0 << 8) | b0;
                }
            var od = o.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(px, 0, od.Scan0, px.Length); o.UnlockBits(od);
            return o;
        }

        // Tek katmanlı paralaksta derinliğin keskin bir basamağı (yakın sütun | uzak gökyüzü) görüntüyü o çizgide yırtar:
        // açılan aralığa kenardaki bir iki piksel sündürülür (çizgi çizgi leke), derinlik kenarı fotoğraftaki kenara tam
        // oturmadığı için de nesnenin kenarı tırtıklanır. Bu yüzden yakın nesne derinlik haritasında dışarı doğru büyütülür:
        //   R (çekirdek): DepthDilate kadar düz genişletilmiş derinlik; nesne, çevresindeki ince şeritle tek parça kayar.
        //   G (etek): çekirdekten DepthRamp genişliğinde yumuşak bir eğimle arka plana iner. Yalnızca arkası açılan kenarda
        //     kullanılır: aralık geniş bir şeride yayılır, leke yerine hafif bir esneme olur. Nesnenin arka planı örttüğü
        //     kenarda çekirdek kullanılır (etek orada arka planı gereksiz yere sıkıştırırdı).
        //   B, A: eteğin dışa bakan yönü (x, y; 0,5 = yok). Gölgelendirici hangi kenarın açıldığını bununla anlar.
        // Oranlar derinlik haritasının genişliğine göredir (1280 px'te 6 px + 30 px).
        public static float DepthDilate = 0.005f, DepthRamp = 0.024f;

        static int[] Skirt(int[] argb, int w, int h, bool fineDetail)
        {
            var d = new byte[w * h];
            for (int i = 0; i < d.Length; i++) d[i] = (byte)((argb[i] >> 16) & 255);
            // Thin, intersecting contours tear when displaced as independent cutouts.
            if (fineDetail) {
                int radius = Math.Max(1, Math.Min(w,h)/50);
                d = BoxBlur(BoxBlur(d,w,h,radius),w,h,radius);
            }
            int r1 = (int)Math.Round(w * DepthDilate), r2 = (int)Math.Round(w * DepthRamp / 2);
            if (fineDetail) r1 = r2 = 0;
            var core = r1 > 0 ? MaxFilter(d, w, h, r1) : d;
            var px = new int[w * h];
            if (r2 < 1)
            {
                for (int i = 0; i < px.Length; i++) px[i] = unchecked((int)0x80000000) | (core[i] << 16) | (core[i] << 8) | 128;
                return px;
            }
            // r2 daha genişletilip r2 yarıçapla ortalanınca: çekirdeğin kenarında tam yükseklik, 2·r2 ötede arka plan
            var ramp = BoxBlur(MaxFilter(core, w, h, r2), w, h, r2);
            int s = Math.Max(1, r2 / 3);
            for (int y = 0; y < h; y++)
            {
                int ya = Math.Max(0, y - s) * w, yb = Math.Min(h - 1, y + s) * w;
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x, c = core[i], g = Math.Max(c, ramp[i]), nx = 128, ny = 128;
                    if (g > c)
                    {
                        // eğimin indiği yön = nesneden dışarı
                        float gx = ramp[y * w + Math.Max(0, x - s)] - ramp[y * w + Math.Min(w - 1, x + s)], gy = ramp[ya + x] - ramp[yb + x];
                        float len = (float)Math.Sqrt(gx * gx + gy * gy);
                        if (len > 0.5f) { nx = 128 + (int)Math.Round(127 * gx / len); ny = 128 + (int)Math.Round(127 * gy / len); }
                    }
                    px[i] = (ny << 24) | (c << 16) | (g << 8) | nx;
                }
            }
            return px;
        }

        // ayrılabilir en büyük değer süzgeci (yarıçap r, kare pencere); van Herk: yarıçaptan bağımsız, piksel başına ~3 karşılaştırma
        static byte[] MaxFilter(byte[] s, int w, int h, int r)
        {
            var t = new byte[s.Length]; var o = new byte[s.Length];
            int n = Math.Max(w, h) + 2 * r;
            var a = new byte[n]; var g = new byte[n]; var b = new byte[n];
            for (int y = 0; y < h; y++) MaxLine(s, t, y * w, 1, w, r, a, g, b);
            for (int x = 0; x < w; x++) MaxLine(t, o, x, w, h, r, a, g, b);
            return o;
        }

        // tek satır/sütun: a = iki yandan r sıfırla doldurulmuş kopya, g/b = blok içi soldan ve sağdan en büyükler
        static void MaxLine(byte[] src, byte[] dst, int start, int step, int len, int r, byte[] a, byte[] g, byte[] b)
        {
            int k = 2 * r + 1, n = len + 2 * r;
            Array.Clear(a, 0, n);
            for (int i = 0; i < len; i++) a[r + i] = src[start + i * step];
            for (int i = 0; i < n; i++) g[i] = i % k == 0 ? a[i] : Math.Max(g[i - 1], a[i]);
            for (int i = n - 1; i >= 0; i--) b[i] = i == n - 1 || i % k == k - 1 ? a[i] : Math.Max(b[i + 1], a[i]);
            for (int i = 0; i < len; i++) dst[start + i * step] = Math.Max(b[i], g[i + 2 * r]);
        }

        // ayrılabilir kutu ortalaması (kenarda pencere görüntüye kırpılır)
        static byte[] BoxBlur(byte[] s, int w, int h, int r)
        {
            var t = new byte[s.Length]; var o = new byte[s.Length];
            for (int y = 0; y < h; y++) BlurLine(s, t, y * w, 1, w, r);
            for (int x = 0; x < w; x++) BlurLine(t, o, x, w, h, r);
            return o;
        }

        static void BlurLine(byte[] src, byte[] dst, int start, int step, int len, int r)
        {
            int sum = 0, cnt = 0;
            for (int i = 0; i < Math.Min(len, r); i++) { sum += src[start + i * step]; cnt++; }
            for (int i = 0; i < len; i++)
            {
                if (i + r < len) { sum += src[start + (i + r) * step]; cnt++; }
                if (i - r - 1 >= 0) { sum -= src[start + (i - r - 1) * step]; cnt--; }
                dst[start + i * step] = (byte)((sum + cnt / 2) / cnt);
            }
        }

        public void DeleteImage(GLImage img)
        {
            if (img == null) return;
            MakeCurrent();
            GL.glDeleteTextures(3, new[] { img.Photo, img.Depth, img.Soft });
            if (img.Layered && img.Bg != 0) GL.glDeleteTextures(1, new[] { img.Bg });
            if (img.Caption != 0) GL.glDeleteTextures(1, new[] { img.Caption });
        }

        // masaüstü yazısını görsele bağla (null: kaldır). refH: yazının çizildiği ekran yüksekliği
        public void SetCaption(GLImage img, Bitmap cap, int refH)
        {
            if (img == null) return;
            MakeCurrent();
            if (img.Caption != 0) { GL.glDeleteTextures(1, new[] { img.Caption }); img.Caption = 0; }
            if (cap == null) return;
            img.Caption = Upload(cap, false);
            img.CapW = cap.Width; img.CapH = cap.Height; img.CapRefH = Math.Max(1, refH);
        }

        public void Clear(int w, int h)
        {
            GL.glDisable(GL.SCISSOR_TEST);
            GL.glViewport(0, 0, w, h);
            GL.glClearColor(0, 0, 0, 1);
            GL.glClear(GL.COLOR_BUFFER_BIT);
        }

        const uint FB = 0x8D40, COLOR0 = 0x8CE0;
        bool fboLoaded;

        bool LoadFbo()
        {
            if (!fboLoaded)
            {
                fboLoaded = true;
                genFb = TryFn<GenD>("glGenFramebuffers") ?? TryFn<GenD>("glGenFramebuffersEXT");
                delFb = TryFn<GenD>("glDeleteFramebuffers") ?? TryFn<GenD>("glDeleteFramebuffersEXT");
                bindFb = TryFn<BindD>("glBindFramebuffer") ?? TryFn<BindD>("glBindFramebufferEXT");
                fbTex = TryFn<FbTexD>("glFramebufferTexture2D") ?? TryFn<FbTexD>("glFramebufferTexture2DEXT");
                fbStatus = TryFn<StatusD>("glCheckFramebufferStatus") ?? TryFn<StatusD>("glCheckFramebufferStatusEXT");
            }
            return genFb != null && delFb != null && bindFb != null && fbTex != null;
        }

        // ekran kartı ve sürücü (günlük için)
        public string Info()
        {
            try { return Marshal.PtrToStringAnsi(GL.glGetString(0x1F01)) + " | " + Marshal.PtrToStringAnsi(GL.glGetString(0x1F02)); }
            catch { return "?"; }
        }

        // ---- çizim hedefleri (canlı duvar kağıdı): monitör başına önbellek ----
        const string BlitVS = @"
varying vec2 v;
void main() { v = gl_MultiTexCoord0.xy; gl_Position = vec4(gl_Vertex.xy, 0.0, 1.0); }";
        const string BlitFS = @"
uniform sampler2D tex;
varying vec2 v;
void main() { gl_FragColor = vec4(texture2D(tex, v).rgb, 1.0); }";

        // false: ekran kartı çizim hedefini desteklemiyor (çağıran doğrudan pencereye çizer)
        public bool TargetsAvailable()
        {
            try
            {
                MakeCurrent();
                if (!LoadFbo()) return false;
                if (blitProg == 0)
                {
                    blitProg = BuildProgram(BlitVS, BlitFS);
                    glUseProgram(blitProg);
                    glUniform1i(getU(blitProg, "tex"), 0);
                    glUseProgram(prog);
                    DeleteTarget(CreateTarget(64, 64));   // sürücü gerçekten dokuya çizebiliyor mu
                }
                return true;
            }
            catch (Exception ex) { Store.Log("gl: no render targets (" + ex.Message.Trim() + ")"); return false; }
        }

        public RenderTarget CreateTarget(int w, int h)
        {
            var t = new RenderTarget { W = Math.Max(1, w), H = Math.Max(1, h) };
            var ids = new uint[1];
            GL.glGenTextures(1, ids); t.Tex = ids[0];
            glActiveTexture(GL.TEXTURE0);
            GL.glBindTexture(GL.TEXTURE_2D, t.Tex);
            GL.glTexParameteri(GL.TEXTURE_2D, GL.TEXTURE_MIN_FILTER, (int)GL.LINEAR);
            GL.glTexParameteri(GL.TEXTURE_2D, GL.TEXTURE_MAG_FILTER, (int)GL.LINEAR);
            GL.glTexParameteri(GL.TEXTURE_2D, GL.TEXTURE_WRAP_S, (int)GL.CLAMP_TO_EDGE);
            GL.glTexParameteri(GL.TEXTURE_2D, GL.TEXTURE_WRAP_T, (int)GL.CLAMP_TO_EDGE);
            GL.glTexImage2D(GL.TEXTURE_2D, 0, (int)GL.RGBA, t.W, t.H, 0, GL.BGRA, GL.UNSIGNED_BYTE, IntPtr.Zero);
            genFb(1, ids); t.Fbo = ids[0];
            bindFb(FB, t.Fbo);
            fbTex(FB, COLOR0, GL.TEXTURE_2D, t.Tex, 0);
            bool ok = fbStatus == null || fbStatus(FB) == 0x8CD5;
            bindFb(FB, 0);
            if (!ok) { DeleteTarget(t); throw new Exception("framebuffer incomplete"); }
            return t;
        }

        public void DeleteTarget(RenderTarget t)
        {
            if (t == null) return;
            if (t.Fbo != 0) delFb(1, new[] { t.Fbo });
            if (t.Tex != 0) GL.glDeleteTextures(1, new[] { t.Tex });
            t.Fbo = 0; t.Tex = 0;
        }

        // bundan sonraki Draw çağrıları hedefe gider (görünüm alanı: 0, 0, t.W, t.H)
        public void BeginTarget(RenderTarget t) { bindFb(FB, t.Fbo); Clear(t.W, t.H); }
        public void EndTarget() { bindFb(FB, 0); }

        // hedefteki kareyi pencerenin verilen bölgesine kopyalar (ölçek farkı varsa yumuşatarak büyütür)
        public void Blit(RenderTarget t, int vx, int vy, int vw, int vh)
        {
            GL.glViewport(vx, vy, vw, vh);
            glUseProgram(blitProg);
            glActiveTexture(GL.TEXTURE0); GL.glBindTexture(GL.TEXTURE_2D, t.Tex);
            GL.glDisable(GL.BLEND);
            GL.glBegin(GL.QUADS);
            GL.glTexCoord2f(0, 0); GL.glVertex2f(-1, -1);
            GL.glTexCoord2f(1, 0); GL.glVertex2f(1, -1);
            GL.glTexCoord2f(1, 1); GL.glVertex2f(1, 1);
            GL.glTexCoord2f(0, 1); GL.glVertex2f(-1, 1);
            GL.glEnd();
            glUseProgram(prog);
        }

        // ---- ekran dışı çizim (önizleme): FBO + geri okuma ----
        public bool BeginOffscreen(int w, int h)
        {
            MakeCurrent();
            if (!LoadFbo()) throw new Exception("framebuffer object");
            if (fbo == 0 || w != fboW || h != fboH)
            {
                if (fbo != 0) { delFb(1, new[] { fbo }); GL.glDeleteTextures(1, new[] { fboTex }); }
                var ids = new uint[1];
                genFb(1, ids); fbo = ids[0];
                var t = new uint[1];
                GL.glGenTextures(1, t); fboTex = t[0];
                GL.glBindTexture(GL.TEXTURE_2D, fboTex);
                GL.glTexParameteri(GL.TEXTURE_2D, GL.TEXTURE_MIN_FILTER, (int)GL.LINEAR);
                GL.glTexParameteri(GL.TEXTURE_2D, GL.TEXTURE_MAG_FILTER, (int)GL.LINEAR);
                GL.glTexImage2D(GL.TEXTURE_2D, 0, (int)GL.RGBA, w, h, 0, GL.BGRA, GL.UNSIGNED_BYTE, IntPtr.Zero);
                bindFb(FB, fbo);
                fbTex(FB, COLOR0, GL.TEXTURE_2D, fboTex, 0);
                if (fbStatus != null && fbStatus(FB) != 0x8CD5) throw new Exception("framebuffer incomplete");
                fboW = w; fboH = h;
            }
            bindFb(FB, fbo);
            glUseProgram(prog);
            glUniform1f(U("flipY"), -1f);   // okunan görüntü yukarıdan aşağı olsun
            Clear(w, h);
            return true;
        }

        public void EndOffscreen(IntPtr dest, int stride)
        {
            GL.glPixelStorei(0x0D05, 4); // PACK_ALIGNMENT
            GL.glReadPixels(0, 0, fboW, fboH, GL.BGRA, GL.UNSIGNED_BYTE, dest);
            bindFb(FB, 0);
            glUniform1f(U("flipY"), 1f);
        }

        // Paralaks + Ken Burns için görünen bölge hesabı
        public static void Layout(GLImage img, int vw, int vh, RenderFrame f, out float sclX, out float sclY, out float ctrX, out float ctrY, out float k)
        {
            float imgA = (float)img.Width / img.Height, scrA = (float)vw / vh;
            float sx = 1, sy = 1;
            if (imgA > scrA) sx = scrA / imgA; else sy = imgA / scrA;
            k = f.Fx.Parallax && !f.Plain ? Depth.LayerTravel * Math.Max(0f, Math.Min(1f, img.Strength)) : 0f;
            if (f.Fx.Adaptive && img.Scene != null) k *= img.Scene.Strength / 74f;
            else if (img.Scene != null && img.Scene.FineDetail) k *= .42f;
            if (img.Provisional) k *= 0.35f;
            float m = k * Math.Max(img.Focus, 1 - img.Focus);
            // Pixel travel is equal along both axes. Include combined mouse + drift peaks.
            float extent = Math.Max(f.Fx.Camera == 3 ? 1.12f : 1f, scrA);
            float z = k > 0 ? 1f / (1f + 2.04f * m * extent) : 1f;
            sclX = sx * z; sclY = sy * z;
            ctrX = 0; ctrY = 0;
            if (f.Fx.KenBurns > 0 && !f.Plain)
            {
                double t = f.Time;
                double speed = f.Fx.KenBurns == 1 ? 0.6 : f.Fx.KenBurns == 2 ? 1.0 : 1.8;
                float zoom = f.Fx.KenBurns == 3 ? 0.12f : 0.08f;
                float kb = 1f + zoom * (float)(0.5 - 0.5 * Math.Cos(t * speed * 2 * Math.PI / 48.0));
                float nx = sclX / kb, ny = sclY / kb;
                ctrX = (float)Math.Sin(t * speed * 2 * Math.PI / 70.0) * (sclX - nx) * 0.5f * 0.9f;
                ctrY = (float)Math.Cos(t * speed * 2 * Math.PI / 90.0) * (sclY - ny) * 0.5f * 0.9f;
                sclX = nx; sclY = ny;
            }
        }

        // vx,vy: görünüm alanı (sol-alt köşe orijinli).
        public void Draw(GLImage img, int vx, int vy, int vw, int vh, RenderFrame f)
        {
            if (img == null || vw <= 0 || vh <= 0) return;
            GL.glViewport(vx, vy, vw, vh);
            glUseProgram(prog);
            glActiveTexture(GL.TEXTURE0 + 3); GL.glBindTexture(GL.TEXTURE_2D, img.Bg);
            glActiveTexture(GL.TEXTURE0 + 2); GL.glBindTexture(GL.TEXTURE_2D, img.Soft);
            glActiveTexture(GL.TEXTURE0 + 1); GL.glBindTexture(GL.TEXTURE_2D, img.Depth);
            glActiveTexture(GL.TEXTURE0); GL.glBindTexture(GL.TEXTURE_2D, img.Photo);

            var fx = f.Fx;
            float sclX, sclY, ctrX, ctrY, k;
            Layout(img, vw, vh, f, out sclX, out sclY, out ctrX, out ctrY, out k);
            float scrA = (float)vw / vh;
            float mx = f.MX, my = f.MY;
            if (fx.Camera >= 2)
            {
                // süzülme: fare olmadan da yavaş, rastgele hissettiren hareket
                float dx = (float)(Math.Sin(f.Time * 0.21) * 0.6 + Math.Sin(f.Time * 0.13 + 1.7) * 0.3);
                float dy = (float)(Math.Sin(f.Time * 0.17 + 0.5) * 0.35);
                if (fx.Camera == 2) { mx = dx; my = dy; } else { mx = mx * 0.8f + dx * 0.35f; my = my * 0.8f + dy * 0.35f; }
            }
            glUniform2f(U("scl"), sclX, sclY);
            glUniform2f(U("ctr"), ctrX, ctrY);
            float ox = k * mx * sclX, oy = k * my * sclY * scrA;
            f.OffsetX = ox; f.OffsetY = oy;
            glUniform2f(U("off"), ox, oy);
            double ol = Math.Sqrt((double)ox * img.Width * ox * img.Width + (double)oy * img.Height * oy * img.Height);
            glUniform2f(U("offn"), ol > 1e-6 ? (float)(ox * img.Width / ol) : 0f, ol > 1e-6 ? (float)(oy * img.Height / ol) : 0f);
            float dusk = fx.Daylight ? (float)Math.Max(0, Math.Min(1, 0.5 + Math.Cos(DateTime.Now.TimeOfDay.TotalHours * Math.PI / 12))) : 0;
            glUniform1f(U("perspectiveAmount"), fx.Perspective ? 1f : 0f);
            glUniform4f(U("climate"), f.Plain || f.ShowDepth ? 0f : fx.Atmosphere, (float)(f.Time % 86400), scrA, dusk);
            glUniform1f(U("focus"), img.Focus);
            glUniform1f(U("alpha"), f.Alpha);
            glUniform1f(U("mode"), f.Plain ? -1f : f.ShowDepth ? 1f : 0f);
            glUniform2f(U("texSize"), img.Width, img.Height);
            glUniform1f(U("parallax"), k > 0 ? 1f : 0f);
            glUniform1f(U("quality"), f.Quality);
            glUniform3f(U("dof"), fx.Dof, fx.DofAmount, 0.62f);
            glUniform1f(U("layered"), img.Layered && k > 0 ? 1f : 0f);

            // masaüstü yazısı: ekran yüksekliğine göre ölçeklenir, köşeden %3 pay + görev çubuğu payı
            bool capOn = img.Caption != 0 && f.CapPos > 0 && !f.Plain && !f.ShowDepth;
            glUniform1f(U("capOn"), capOn ? 1f : 0f);
            if (capOn)
            {
                glActiveTexture(GL.TEXTURE0 + 5); GL.glBindTexture(GL.TEXTURE_2D, img.Caption);
                glActiveTexture(GL.TEXTURE0);
                float s = (float)vh / img.CapRefH;
                float cw = img.CapW * s / vw, ch = img.CapH * s / vh;
                float m = 0.028f * vh, cmx = m / vw, cmy = m / vh;
                float x0 = f.CapPos == 2 || f.CapPos == 4 ? 1f - cmx - cw : cmx;
                float y0 = f.CapPos <= 2 ? cmy + f.CapInsetTop / vh : 1f - cmy - ch - f.CapInsetBottom / vh;
                glUniform4f(U("capR"), x0, y0, x0 + cw, y0 + ch);
            }

            if (f.Alpha < 1f) GL.glEnable(GL.BLEND); else GL.glDisable(GL.BLEND);
            GL.glBegin(GL.QUADS);
            GL.glTexCoord2f(0, 0); GL.glVertex2f(-1, -1);
            GL.glTexCoord2f(1, 0); GL.glVertex2f(1, -1);
            GL.glTexCoord2f(1, 1); GL.glVertex2f(1, 1);
            GL.glTexCoord2f(0, 1); GL.glVertex2f(-1, 1);
            GL.glEnd();
        }

        public bool Swap() { return W32.SwapBuffers(hdc); }

        public void Dispose()
        {
            if (ctx != IntPtr.Zero)
            {
                try
                {
                    MakeCurrent();
                    if (fbo != 0 && delFb != null) { delFb(1, new[] { fbo }); GL.glDeleteTextures(1, new[] { fboTex }); }
                }
                catch { }
                GL.wglMakeCurrent(IntPtr.Zero, IntPtr.Zero);
                GL.wglDeleteContext(ctx);
                ctx = IntPtr.Zero;
            }
            if (hdc != IntPtr.Zero) { W32.ReleaseDC(hwnd, hdc); hdc = IntPtr.Zero; }
        }
    }
}
