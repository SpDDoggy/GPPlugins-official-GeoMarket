using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace GeoMarket;

internal static class MapExample
{
    public static Task Show(Window owner,bool network,string language)
    {
        string T(string zh,string en,string fr,string ru)=>language switch{"en"=>en,"fr"=>fr,"ru"=>ru,_=>zh};
        var title=network?T("最短路径","Shortest path","Plus court chemin","Кратчайший путь")
                         :T("缓冲区分析","Buffer analysis","Zone tampon","Буферная зона");
        var window=Market.Fit(new Window { Title=title,Width=1020,Height=660,MinWidth=420,MinHeight=320 },owner);
        var surface=new MapSurface(network,T("拉孔达米讷","La Condamine","La Condamine","Ла-Кондамин"),
            T("赫尔克里港","Port Hercule","Port Hercule","Порт Эркюль"),T("蒙特卡洛","Monte Carlo","Monte Carlo","Монте-Карло"));
        var header=new Grid {ColumnDefinitions=new("*,Auto"),Margin=new Thickness(15,8)};
        header.Children.Add(new TextBlock {Text=T("摩纳哥","Monaco","Monaco","Монако"),
            FontSize=14,FontWeight=FontWeight.SemiBold,VerticalAlignment=VerticalAlignment.Center});
        var row=new StackPanel {Orientation=Orientation.Horizontal, Spacing=4};
        Grid.SetColumn(row,1);
        header.Children.Add(row);
        if(!network)
        {
            row.Children.Add(new TextBlock { Text=T("半径","Radius","Rayon","Радиус"),
                VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0) });
            foreach(var metres in new[]{100,150,250})
            {
                var option=new Button {Content=metres+" m",MinHeight=28,Padding=new Thickness(12,5),
                    HorizontalContentAlignment=HorizontalAlignment.Center};
                void Highlight()=>option.Background=surface.Radius==metres?Brush.Parse("#E8F0FE"):Brushes.White;
                option.Click+=(_,_)=>{
                    surface.Radius=metres;
                    foreach(var b in row.Children.OfType<Button>()) b.Background=Brushes.White;
                    Highlight();
                    surface.InvalidateVisual();
                };
                Highlight();
                row.Children.Add(option);
            }
        }
        var tools=new StackPanel {Spacing=2,VerticalAlignment=VerticalAlignment.Top,
            HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(12)};
        void Tool(string icon,string text,Action action)
        {
            var button=new Button {Content=MarketIcons.Get(icon,15),Width=32,Height=32,Padding=default,
                HorizontalContentAlignment=HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center,
                Background=Brushes.White,BorderBrush=Brush.Parse("#E5E5E5")};
            AutomationProperties.SetName(button,text);
            ToolTip.SetTip(button,text);
            button.Click+=(_,_)=>action();
            tools.Children.Add(button);
        }
        Tool("ZoomIn",T("放大","Zoom in","Zoom avant","Увеличить"),()=>surface.Zoom(1.25));
        Tool("ZoomOut",T("缩小","Zoom out","Zoom arrière","Уменьшить"),()=>surface.Zoom(0.8));
        Tool("Refresh",T("还原地图","Reset map","Réinitialiser","Сброс"),surface.Reset);
        var credit=new TextBlock {Text="© OpenStreetMap contributors",FontSize=11,Padding=new Thickness(6,2),
            Background=Brush.Parse("#EDFFFFFF"),Foreground=Brush.Parse("#37505B"),
            VerticalAlignment=VerticalAlignment.Bottom,HorizontalAlignment=HorizontalAlignment.Right};
        ToolTip.SetTip(credit,"https://www.openstreetmap.org/copyright");
        var map=new Grid { Margin=new Thickness(10,0,10,10),Children={surface,tools,credit} };
        Grid.SetRow(map,1);
        window.Content=new Grid {RowDefinitions=new("Auto,*"), Background=Brushes.White, Children={header,map}};
        window.KeyDown+=(_,e)=>{if(e.Key==Key.Escape)window.Close();};
        return window.ShowDialog(owner);
    }

    // Monaco.gdb, projected into UTM 32N and translated to local metres.
    // The fixed route follows the undirected street graph in the HTML example.
    sealed class MapSurface : Control
    {
        readonly bool network;
        readonly Geometry sea,gardens,streets,roads,buildings,route;
        readonly Point origin,destination;
        readonly string district,harbour,centre;
        static readonly Point[] Samples=[new(584,1232),new(854,1148),new(1083,1026),new(1392,981)];
        readonly Point initial;
        Point focus;
        Point[] points=Samples;
        double zoom=1;
        public int Radius=150;
        public MapSurface(bool network,string district,string harbour,string centre)
        {
            this.network=network;
            this.district=district; this.harbour=harbour; this.centre=centre;
            ClipToBounds=true;
            if(!network)Cursor=new Cursor(StandardCursorType.Cross);
            using var file=typeof(MapExample).Assembly.GetManifestResourceStream("GeoMarket.Monaco.json.gz")
                ??throw new FileNotFoundException("Monaco.json.gz");
            using var unpack=new GZipStream(file,CompressionMode.Decompress);
            using var document=JsonDocument.Parse(unpack);
            var root=document.RootElement;
            Geometry Layer(string name)=>Geometry.Parse(root.GetProperty(name).GetString()!);
            sea=Layer("Sea"); gardens=Layer("Gardens"); streets=Layer("Streets");
            roads=Layer("MainRoads"); buildings=Layer("Buildings");
            var line=root.GetProperty("route").EnumerateArray().Select(a=>new Point(a[0].GetInt32(),a[1].GetInt32())).ToArray();
            route=new PolylineGeometry(line,false);
            origin=line[0]; destination=line[^1];
            initial=focus=network?route.Bounds.Center:new Point(1080,1110);
        }
        double Scale=>zoom*(network
            ? Math.Min(Bounds.Width/(route.Bounds.Width+170),Bounds.Height/(route.Bounds.Height+125))
            : Math.Min(Math.Max(Bounds.Width/1810,Bounds.Height/1010),Math.Min(Bounds.Width/1150,Bounds.Height/590)));
        Point ToWorld(Point pixel)=>focus+(pixel-new Point(Bounds.Width/2,Bounds.Height/2))/Scale;
        public void Reset(){focus=initial;zoom=1;points=Samples;InvalidateVisual();}
        public void Zoom(double factor,Point? anchor=null)
        {
            var target=anchor.HasValue?ToWorld(anchor.Value):focus;
            zoom=Math.Clamp(zoom*factor,0.9,2.5);
            if(anchor.HasValue)focus+=target-ToWorld(anchor.Value);
            if(zoom<=1)focus=initial;
            InvalidateVisual();
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            Zoom(e.Delta.Y>0?1.25:0.8,e.GetPosition(this));
            e.Handled=true;
        }
        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            if(network||!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)return;
            points=[ToWorld(e.GetPosition(this))];
            InvalidateVisual();
            e.Handled=true;
        }

        public override void Render(DrawingContext c)
        {
            double s=Scale;
            if(s<=0)return;
            double ox=Bounds.Width/2-focus.X*s,oy=Bounds.Height/2-focus.Y*s;
            c.FillRectangle(Brush.Parse("#F2EFE7"),new Rect(Bounds.Size));
            using(c.PushTransform(new Matrix(s,0,0,s,ox,oy)))
            {
                void Line(Geometry layer,string hex,double width)=>c.DrawGeometry(null,
                    new Pen(Brush.Parse(hex),width,lineCap:PenLineCap.Round,lineJoin:PenLineJoin.Round),layer);
                void Dot(Point pt,string color)=>c.DrawEllipse(Brush.Parse(color),new Pen(Brushes.White,2/s),pt,4.7/s,4.7/s);
                c.DrawGeometry(Brush.Parse("#A9D9F1"),null,sea);
                c.DrawGeometry(Brush.Parse("#B5DFBB"),null,gardens);
                Line(streets,"#E0DED4",11); Line(streets,"#FFFFFF",8);
                Line(roads,"#FFFFFF",16); Line(roads,"#F5C884",9);
                c.DrawGeometry(Brush.Parse("#D7D2C8"),new Pen(Brush.Parse("#C1BDAE"),0.85),buildings);
                if(network)
                {
                    Line(route,"#FFFFFF",6/s);
                    Line(route,"#0063D1",3.8/s);
                    Dot(origin,"#0B9060"); Dot(destination,"#CF4D33");
                }
                else
                {
                    var fill=Brush.Parse("#3B227DDF");
                    var pen=new Pen(Brush.Parse("#2679CB"),1.6/s);
                    foreach(var pt in points)c.DrawEllipse(fill,pen,pt,Radius,Radius);
                    foreach(var pt in points)Dot(pt,"#075DB8");
                }
            }

            FormattedText Caption(string value,string color)=>new(value,CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,Typeface.Default,12,Brush.Parse(color));
            void Mark(double x,double y,string name,string color)
            {
                x=x*s+ox; y=y*s+oy;
                var text=Caption(name,color);
                if(x<text.Width/2+8 || x>Bounds.Width-text.Width/2-8 || y<22 || y>Bounds.Height-30)return;
                var pos=new Point(x-text.Width/2,y-text.Height/2);
                var halo=Caption(name,"#DBFFFFFF");
                c.DrawText(halo,pos+new Vector(-1,0)); c.DrawText(halo,pos+new Vector(1,0));
                c.DrawText(halo,pos+new Vector(0,-1)); c.DrawText(halo,pos+new Vector(0,1));
                c.DrawText(text,pos);
            }
            Mark(505,1200,district,"#57635F");Mark(1155,1355,harbour,"#326F93");Mark(1350,720,centre,"#54615F");
            int distance=s<.33?200:s>1.1?50:100;
            var scale=Caption(distance+" m","#223746");
            var bar=new Rect(12,Bounds.Height-29,s*distance,18);
            c.FillRectangle(Brush.Parse("#DEFFFFFF"),bar);
            c.DrawText(scale,new Point(bar.Center.X-scale.Width/2,bar.Center.Y-scale.Height/2));
            var border=new Pen(Brush.Parse("#223746"),1);
            c.DrawLine(border,bar.BottomLeft,bar.BottomRight);
            c.DrawLine(border,bar.TopLeft,bar.BottomLeft);
            c.DrawLine(border,bar.TopRight,bar.BottomRight);
        }
    }
}
