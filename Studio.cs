using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Wallpaper3D
{
    // A small CPU copy for focus picking. Never read pixels back from the GPU.
    sealed class SceneProfile
    {
        const int N = 128;
        readonly byte[] map = new byte[N * N];
        public readonly int Focus, Strength;
        public readonly bool FineDetail;
        public SceneProfile(int[] pixels, int w, int h)
        {
            int[] hist = new int[256];
            int edges = 0;
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    int i = y * N + x;
                    int p = ((2*y+1)*h/(2*N))*w + (2*x+1)*w/(2*N);
                    byte z = map[i] = (byte)(pixels[p] >> 16);
                    hist[z]++;
                    if (x > 0 && Math.Abs(z-map[i-1]) > 30) edges++;
                    if (y > 0 && Math.Abs(z-map[i-N]) > 30) edges++;
                }
            FineDetail = edges > 1600;
            int lo = Percentile(hist, 5), hi = Percentile(hist, 95);
            // Busy edges stretch easily. Keep flat images still.
            Strength = hi-lo < 12 ? 0 : Math.Max(18, Math.Min(74, 78 - edges/20 - (hi-lo)/12));
            var center = new int[256];
            for (int y = 48; y < 80; y++)
                for (int x = 48; x < 80; x++) center[map[y*N+x]]++;
            Focus = (int)Math.Round(Percentile(center, 50)*100.0/255);
        }
        static int Percentile(int[] hist, int pc)
        {
            int need = (hist.Sum()*pc+99)/100;
            for (int i=0; i<hist.Length; i++) if ((need -= hist[i]) <= 0) return i;
            return 255;
        }
        public float Sample(float x, float y)
        {
            return map[Math.Max(0, Math.Min(N-1,(int)(y*N)))*N + Math.Max(0,Math.Min(N-1,(int)(x*N)))]/255f;
        }
    }

    partial class AtmosApp
    {
        RenderFrame lastFrame;
        FxSettings audition;
        void PreviewOption(string group, int value)
        {
            var fx = cfg.Fx.Clone();
            switch (group) {
                case "WeatherModes": fx.Atmosphere = value; break;
                case "CameraModes": fx.Camera = value; break;
                case "KenBurnsModes": fx.KenBurns = value; break;
                case "DofModes": fx.Dof = value; break;
                default: return;
            }
            audition = fx;
            pvDirty = true;
        }
        void EndAudition()
        {
            if (audition == null) return;
            audition = null;
            pvDirty = true;
        }
        static FxSettings Preset(int i)
        {
            return new FxSettings {
                Camera = new[]{1,3,3,2,0}[i],
                KenBurns = new[]{0,1,0,1,0}[i],
                Dof = new[]{0,2,0,3,0}[i],
                DofAmount = i==3 ? .64f : .4f,
                Adaptive = i==0 || i==1,
                Perspective = i==2
            };
        }
        void WireStudioTools()
        {
            Switch("LayerToggle", cfg.LayerMode && Depth.InpaintAvailable, enabled => {
                cfg.LayerMode = enabled;
                if (enabled) {
                    EnsureLayers(Selected, true);
                    foreach (var i in items.Where(i => cfg.Current.Contains(i.Path))) EnsureLayers(i, true);
                }
                RefreshCaptions();
            });
            F<CheckBox>("LayerToggle").IsEnabled = Depth.InpaintAvailable;
            Switch("Adaptive", cfg.Fx.Adaptive, v => { cfg.Fx.Adaptive = v; PushFx(); });
            Switch("Daylight", cfg.Fx.Daylight, v => { cfg.Fx.Daylight = v; PushFx(); });
            F<Button>("SceneAuto").Click += (s,e) => AutoScene();
            F<Border>("PreviewFrame").MouseLeftButtonDown += (s,e) => {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0) return;
                var frame = F<Image>("PreviewImage");
                var pt = e.GetPosition(frame);
                PickFocus((float)(pt.X/frame.ActualWidth), (float)(pt.Y/frame.ActualHeight));
                e.Handled = true;
            };
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            timer.Tick += (s,e) => { if (cfg.Fx.Daylight) { pvDirty = true; if (live != null) live.Redraw(); } };
            win.Closed += (s,e) => timer.Stop();
            timer.Start();
        }
        void UpdateSceneInfo()
        {
            if (pvImg == null || pvImg.Scene == null) return;
            F<Button>("SceneAuto").IsEnabled = true;
            F<TextBlock>("SceneInfo").Text = (pvImg.Layered ? "LaMa  ·  " : "") +
                Loc.T("depth") + " " + pvImg.Scene.Strength + "   ·   " + Loc.T("focus") + " " + pvImg.Scene.Focus;
        }
        void AutoScene()
        {
            if (Selected == null || pvPath != Selected.Path || pvImg == null) return;
            loading = true;
            try {
                F<Slider>("SldFocus").Value = pvImg.Scene.Focus;
                F<Slider>("SldStrength").Value = pvImg.Scene.Strength;
            } finally { loading = false; }
            OnParamsChanged();
        }
        void PickFocus(float x, float y)
        {
            if (Selected == null || pvPath != Selected.Path || pvImg == null || lastFrame == null || wb == null) return;
            float sx,sy,cx,cy,k;
            GLView.Layout(pvImg,wb.PixelWidth,wb.PixelHeight,lastFrame,out sx,out sy,out cx,out cy,out k);
            float u = (x-.5f)*sx+.5f+cx, v = (y-.5f)*sy+.5f+cy;
            // Intersect the visible depth surface from the near side.
            for (int i=32; i>=0; i--) {
                float d = i/32f;
                float z = pvImg.Scene.Sample(u+lastFrame.OffsetX*(d-pvImg.Focus), v+lastFrame.OffsetY*(d-pvImg.Focus));
                if (z >= d) { F<Slider>("SldFocus").Value = Math.Round(100*z); break; }
            }
        }
        void BuildStudioTools()
        {
            BuildVisualFilter();
            UpdateSceneInfo();
            F<CheckBox>("Daylight").IsChecked = cfg.Fx.Daylight;
            F<CheckBox>("Adaptive").IsChecked = cfg.Fx.Adaptive;
            Segments("WeatherModes", new[] { Loc.T("cam.0"),Loc.T("wx.rain"),Loc.T("wx.snow"),Loc.T("wx.fog"),Loc.T("wx.water"),Loc.T("wx.cloud") },
                new object[]{0,1,2,3,4,5}, cfg.Fx.Atmosphere, v => {cfg.Fx.Atmosphere=(int)v; PushFx();});
            var host = F<Panel>("PresetRow");
            EndAudition();
            host.Children.Clear();
            string[] labels = {"preset.natural","dof.2","preset.deep","dof.3","cam.0"};
            for(int i=0;i<labels.Length;i++) {
                int index=i;
                var b = new Button {Style=(Style)win.FindResource("Btn"), Content=Loc.T(labels[i]), Padding=new Thickness(7,6,7,6),Margin=new Thickness(0,0,5,5)};
                b.MouseEnter += (s,e) => { audition=Preset(index); pvDirty=true; };
                b.MouseLeave += (s,e) => EndAudition();
                b.Click += (s,e) => SetPreset(index);
                host.Children.Add(b);
            }
        }
        string studioTest = "";
        public void StudioTest()
        {
            var probe = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            probe.Tick += (s,e) => {
                if (pvImg==null || lastFrame==null || Selected==null || items.Any(it=>it.Tags==null)) return;
                probe.Stop();
                studioTest = " tools=failed";
                int weather = cfg.Fx.Atmosphere;
                PreviewOption("WeatherModes", 2);
                if (audition.Atmosphere != 2 || cfg.Fx.Atmosphere != weather) return;
                EndAudition();
                if (audition != null) return;
                AutoScene();
                if(Selected.Strength!=pvImg.Scene.Strength || Selected.Focus!=pvImg.Scene.Focus) return;
                PickFocus(.5f,.1f);
                int top = Selected.Focus;
                PickFocus(.5f,.9f);
                if (Selected.Focus - top < 45) return;
                SetPreset(2);
                if(!cfg.Fx.Perspective || cfg.Fx.Camera!=3) return;
                SetPreset(4);
                if(cfg.Fx.Animated || cfg.Fx.Parallax || cfg.Fx.Perspective) return;
                SetPreset(1);
                if(cfg.Fx.Dof!=2 || cfg.Fx.KenBurns!=1 || !items.All(it=>it.Tags.Matches(1))) return;
                var tags = items.First().Tags;
                int mask = ToggleFilter(ToggleFilter(0,1),3);
                if (tags.MatchesAll(mask) || !tags.MatchesAll(ToggleFilter(mask,3))) return;
                if (ToggleFilter(mask,2) != ((1<<2)|(1<<3)) || ToggleFilter(mask,0)!=0) return;
                studioTest = " tools=ok";
            };
            probe.Start();
        }

        void SetPreset(int i)
        {
            var fx = cfg.Fx;
            var next = Preset(i);
            foreach(var field in typeof(FxSettings).GetFields()) field.SetValue(fx,field.GetValue(next));
            loading = true;
            F<Slider>("SldDof").Value = fx.DofAmount;
            BuildDynamic();
            PushFx();
        }
    }
}
