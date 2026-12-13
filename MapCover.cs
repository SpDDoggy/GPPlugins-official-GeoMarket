using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace GeoMarket;

// Two schematic map previews. All controls use the host MDL2 catalog.
internal sealed class MapCover(string id) : Control
{
    static SolidColorBrush Ink(string color) => new(Color.Parse(color));
    protected override Size MeasureOverride(Size availableSize) =>
        new(0, Math.Min(144, availableSize.Width * 142 / 360));

    public override void Render(DrawingContext c)
    {
        var network = id == "geo.network";
        var spatial = id == "geo.spatial";
        using var clip = c.PushClip(new RoundedRect(new Rect(Bounds.Size), 10,10,0,0));
        c.DrawRectangle(Ink(spatial?"#DDF3ED":"#E0EDFF"),null,new Rect(Bounds.Size));
        var zoom = Bounds.Width/360;
        using var scale = c.PushTransform(Matrix.CreateScale(zoom,zoom) *
            Matrix.CreateTranslation(0,(Bounds.Height-142*zoom)/2));
        if (spatial)
        {
            // Hypsometric tints and contours from an analytic elevation field.
            var colors = new[]{"#D2EDE9","#B7E5D9","#91D7C6","#66C5B3","#3FB3A4","#269D93","#18847D","#116E70"};
            for (int i=0;i<31;i++)
            {
                double H(double x) => 190 - 6.4*i - 21*Math.Sin(x/47+i*.16) - 19*Math.Cos(x/69-i*.11) - x*.19 - 7*Math.Cos(x/22);
                var g=new StreamGeometry();
                using(var p=g.Open())
                {
                    p.BeginFigure(new(-4,-130),true);
                    for(int x=-4;x<=364;x+=2) p.LineTo(new(x,H(x)));
                    p.LineTo(new(364,-130));p.EndFigure(true);
                }
                c.DrawGeometry(i%4==0?Ink(colors[i/4]):null,new Pen(Ink("#AAFFFFFF"),.9),g);
            }
            foreach(var point in new[]{new Point(133,83),new Point(202,58),new Point(244,94)})
            {
                foreach(var r in new[]{39,25,12}) c.DrawEllipse(Ink("#22377FD1"),new Pen(Ink("#FAFFFFFF"),1.35),point,r,r);
                c.DrawEllipse(Ink("#114F70"),new Pen(Brushes.White,2.3),point,5,5);
            }
            return;
        }
        using var angle=c.PushTransform(Matrix.CreateRotation(-.27,new Point(180,71)));
        for(int x=-60;x<=420;x+=18)
            c.DrawLine(new Pen(Ink("#FFFFFF"),x%54==0?3:1.4),new(x,-80),new(x,230));
        for(int y=-80;y<=230;y+=16)
            c.DrawLine(new Pen(Ink("#FFFFFF"),y%48==0?3:1.4),new(-60,y),new(420,y));
        c.DrawGeometry(null,new Pen(Ink("#A9D4FA"),16),Geometry.Parse("M 268 -90 C 330 50 121 30 196 245"));
        c.DrawGeometry(null,new Pen(Ink("#FFFFFFFF"),4),Geometry.Parse("M -30 -50 L 390 175 M 10 130 L 410 10"));
        if (!network) return;
        Point[] stops=[new(72,80),new(126,80),new(126,48),new(180,48),new(216,80),new(270,80),new(270,48),new(288,48)];
        foreach(var pen in new[]{new Pen(Brushes.White,9),new Pen(Ink("#2463DA"),5)})
            for(int i=1;i<stops.Length;i++) c.DrawLine(pen,stops[i-1],stops[i]);
        for(int i=0;i<stops.Length;i++)
        {
            var end=i==0||i==stops.Length-1;
            c.DrawEllipse(end?Ink(i==0?"#1A50B8":"#F38737"):Brushes.White,
                new Pen(end?Brushes.White:Ink("#2257C5"),end?3:2),stops[i],end?7:3.6,end?7:3.6);
        }
    }
}
