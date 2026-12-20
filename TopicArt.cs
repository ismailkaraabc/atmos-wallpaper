using System;
using System.Windows;
using System.Windows.Media;

namespace Wallpaper3D
{
    // Local, deterministic artwork for topics without a downloaded cover.
    static class TopicArt
    {
        public static ImageSource Create(string key,string group,Brush sky)
        {
            int seed=0;
            foreach (char c in key) seed=unchecked(seed*31+c);
            var rng=new Random(seed);
            bool wide=group=="featured";
            int w=wide ? 840 : 320;
            var drawing=new DrawingGroup();
            drawing.ClipGeometry=new RectangleGeometry(new Rect(0,0,w,180));
            using (var dc=drawing.Open())
            {
                var sun = new SolidColorBrush(Color.FromRgb(255,213,154));
                var shade = new SolidColorBrush(Color.FromArgb(103,10,23,39));
                var light = new SolidColorBrush(Color.FromArgb(96,255,236,202));
                if(wide) sky = new LinearGradientBrush(Color.FromRgb(49,85,125), Color.FromRgb(245,156,117),90);
                dc.DrawRectangle(sky,null,new Rect(0,0,w,180));
                int x0=wide ? 566 : rng.Next(70,250), y0=wide ? 78 : rng.Next(38,83);
                int r=wide ? 38 : rng.Next(16,44);
                dc.DrawEllipse(sun,null,new Point(x0,y0),r,r);
                if(group=="space" || wide)
                    for(int j=0;j<85;j++) dc.DrawEllipse(light,null,new Point(rng.Next(w),rng.Next(100)),.85,.85);
                if(group=="art" || group=="animals") {
                    for (int j=0;j<10;j++) {
                        int x=rng.Next(w),y=rng.Next(180);
                        dc.DrawEllipse(j%2==0?light:shade,null,new Point(x,y),rng.Next(9,38),rng.Next(10,52));
                    }
                }
                for(int level=0;level<3;level++)
                {
                    var geo=new StreamGeometry();
                    using(var g=geo.Open()) {
                        g.BeginFigure(new Point(0,180),true,true);
                        for(int x=0;x<w;x+=rng.Next(22,57)) {
                            int y=80+level*30+rng.Next(-32,23);
                            if(wide) y+= (int)(30*Math.Cos((x-550)*.012));
                            if(group=="architecture" || group=="transport") {
                                g.LineTo(new Point(x,y),true,false);
                                g.LineTo(new Point(x+22,y),true,false);
                                g.LineTo(new Point(x+22,152),true,false);
                            } else g.LineTo(new Point(x,y),true,false);
                        }
                        g.LineTo(new Point(w,95+level*24),true,false);
                        g.LineTo(new Point(w,180),true,false);
                    }
                    dc.DrawGeometry(shade,null,geo);
                }
            }
            drawing.Freeze();
            var img=new DrawingImage(drawing);
            img.Freeze();
            return img;
        }
    }
}
