using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Wallpaper3D
{
    // Index at thumbnail load time. No disk IO in the UI filter predicate.
    sealed class VisualTags
    {
        readonly int width, height, warmth, light;
        public VisualTags(BitmapSource image, System.Drawing.Size size)
        {
            width=size.Width; height=size.Height;
            var rgb=new FormatConvertedBitmap(image,PixelFormats.Bgr32,null,0);
            int w=rgb.PixelWidth,h=rgb.PixelHeight;
            var pixels=new byte[w*h*4];
            rgb.CopyPixels(pixels,w*4,0);
            int count=0,total=0,balance=0;
            for(int y=0;y<h;y+=Math.Max(1,h/24))
                for(int x=0;x<w;x+=Math.Max(1,w/32))
                {
                    int p=(y*w+x)*4;
                    int r=pixels[p+2],g=pixels[p+1],b=pixels[p];
                    total+=(54*r+183*g+19*b)/256;
                    balance+=r-b;
                    count++;
                }
            light=total/Math.Max(1,count);
            warmth=balance/Math.Max(1,count);
        }
        public bool Matches(int code)
        {
            switch(code) {
                case 1: return width>height;
                case 2: return height>width;
                case 3: return Math.Max(width,height)>=3840 && Math.Min(width,height)>=2160;
                case 4: return warmth>15;
                case 5: return warmth< -15;
                case 6: return light<95;
                case 7: return light>155;
                case 8: return width>=height*2;
                default: return true;
            }
        }
        public bool MatchesAll(int mask)
        {
            for (int i=1; i<=8; i++)
                if ((mask & (1<<i)) != 0 && !Matches(i)) return false;
            return true;
        }
    }

    partial class AtmosApp
    {
        int visualFilter;
        static int ToggleFilter(int current, int code)
        {
            if (code == 0) return 0;
            int bit = 1 << code;
            if ((current & bit) != 0) return current & ~bit;
            // Portrait conflicts with both landscape and panorama.
            int[] conflicts = {0,4,258,0,32,16,128,64,4};
            return (current & ~conflicts[code]) | bit;
        }
        void ResetVisualFilter() { visualFilter=0; BuildVisualFilter(); }
        void BuildVisualFilter()
        {
            var labels = new[]{Loc.T("f.all"),Loc.T("vf.wide"),Loc.T("vf.tall"),"4K+",Loc.T("vf.warm"),
                Loc.T("vf.cool"),Loc.T("theme.dark"),Loc.T("theme.light"),"2:1+"};
            var panel = F<System.Windows.Controls.Panel>("VisualFilters");
            panel.Children.Clear();
            for (int i=0; i<labels.Length; i++) {
                int code=i;
                var chip = new System.Windows.Controls.Primitives.ToggleButton {
                    Style=(Style)win.FindResource("Chip"), Content=labels[i],
                    IsChecked=i==0 ? visualFilter==0 : (visualFilter & (1<<i))!=0
                };
                chip.Click += (s,e) => {
                    visualFilter=ToggleFilter(visualFilter,code);
                    for(int j=0;j<panel.Children.Count;j++)
                        ((System.Windows.Controls.Primitives.ToggleButton)panel.Children[j]).IsChecked =
                            j==0 ? visualFilter==0 : (visualFilter & (1<<j))!=0;
                    ApplyFilter();
                };
                panel.Children.Add(chip);
            }
        }
    }
}
