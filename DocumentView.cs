using System.Net;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace GeoMarket;

// Read-only Markdown subset for tagged repository documents. No WebView or active HTML.
internal sealed class DocumentView : StackPanel
{
    private readonly List<(string Title, Control Heading)> _chapters = [];
    public IReadOnlyList<(string Title, Control Heading)> Chapters => _chapters;

    private readonly Uri _blob;
    private readonly Uri _raw;
    private readonly Func<Uri,string,Control> _image;
    private readonly Action<Uri> _link;

    private static readonly IBrush Ink = Brush.Parse("#343434");
    private static readonly IBrush Muted = Brush.Parse("#606B76");
    private static readonly IBrush Blue = Brush.Parse("#005A9E");
    private static readonly IBrush Rule = Brush.Parse("#E5E5E5");
    private static readonly IBrush CodeBackground = Brush.Parse("#F6F8FB");
    private static readonly FontFamily Mono = new("Consolas, Microsoft YaHei UI");

    private static readonly Regex Heading = Pattern(@"^(#{1,6})\s+(.+)");
    private static readonly Regex Bullet = Pattern(@"^([-*+]|\d{1,9}[.)])\s+(.+)");
    private static readonly Regex TableRule = Pattern(@"^\|?\s*:?-+:?\s*(\|\s*:?-+:?\s*)+\|?$");
    private static readonly Regex Link = Pattern(@"\[([^\]\r\n]+)\]\(([^)\r\n]+)\)");
    private static readonly Regex Pictures = Pattern("""!\[(?<alt>[^\]]*)\]\((?<src>[^)]+)\)|<img\s+[^>]*>""", true);
    private static readonly Regex HtmlImageAttributes = Pattern("""\s(src|alt)\s*=\s*["']([^"']*)["']""", true);
    private static readonly Regex Inlines = Pattern(
        """\x60([^\x60]+)\x60|\*\*([^*]+)\*\*|\*([^*]+)\*|\[([^\]]+)\]\(([^)]+)\)|<br\s*/?>|</?[A-Za-z][^<>]*>""");
    private static Regex Pattern(string value,bool ignoreCase=false) =>
        new(value, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant |
                   (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None));

    public DocumentView(string markdown, Listing item, Func<Uri,string,Control> image, Action<Uri> link, bool overview=true)
    {
        _image=image;
        _link=link;
        _blob=new Uri($"{item.Repository}/blob/v{item.Version}/");
        var repository=new Uri(item.Repository);
        _raw=repository.Host=="gitee.com"
            ? new Uri($"{item.Repository}/raw/v{item.Version}/")
            : new Uri($"https://raw.githubusercontent.com{repository.AbsolutePath}/v{item.Version}/");
        Parse(markdown.Replace("\r","").Replace("\u00B7","  ").Split('\n'),item,overview);
    }

    private static string Plain(string text) =>
        WebUtility.HtmlDecode(Link.Replace(text,"$1").Replace("**","").Replace("\u0060","").Replace("\u00B7"," ").Trim());

    private void Block(Control control, int before=9)
    {
        if (Children.Count!=0) control.Margin=new Thickness(0,before,0,0);
        Children.Add(control);
    }

    private void Parse(string[] lines,Listing item,bool overview)
    {
        var intro=overview;
        var list=false;
        var summary=Plain(item.Description);
        for (int i=0;i<lines.Length;i++)
        {
            var source=lines[i];
            var line=source.Trim();
            if(line.Length==0) continue;
            if(line.StartsWith("\u0060\u0060\u0060") || line.StartsWith("~~~"))
            {
                var first=++i;
                while(i<lines.Length && !lines[i].TrimStart().StartsWith(line[..3],StringComparison.Ordinal)) i++;
                var code = new SelectableTextBlock { Text=string.Join('\n',lines[first..i]), FontFamily=Mono, FontSize=12,
                    LineHeight=20, TextWrapping=TextWrapping.Wrap, Foreground=Ink };
                Block(new Border { Child=code, Background=CodeBackground, BorderBrush=Rule, BorderThickness=new Thickness(1),
                    CornerRadius=new CornerRadius(5), Padding=new Thickness(15,12) });
                list=false;
                continue;
            }
            if(Heading.Match(line) is {Success:true} heading)
            {
                var level=heading.Groups[1].Length;
                if(intro && level==1) continue;
                intro=list=false;
                var title=Plain(heading.Groups[2].Value);
                var caption=new SelectableTextBlock { Text=title,FontWeight=FontWeight.SemiBold,FontSize=level<=2?15:14,
                    LineHeight=24,TextWrapping=TextWrapping.Wrap,Foreground=Brush.Parse("#202020") };
                Block(caption,18);
                _chapters.Add((title,caption));
                continue;
            }
            if(line is "---" or "***" or "___")
            {
                if(Children.Count!=0) Block(new Border { Background=Rule,Height=1 },15);
                list=false;
                continue;
            }
            if(intro && !line.Contains("![") && Link.Replace(line,"").Trim(' ','|','\t').Length==0) continue;
            if(intro && summary.Length!=0 && Plain(line)==summary)
            {
                intro=false;
                continue;
            }
            if(i+1<lines.Length && line.Contains('|') && TableRule.IsMatch(lines[i+1].Trim()))
            {
                Block(Table(lines,ref i));
                list=false;
                continue;
            }
            if(Bullet.Match(line) is {Success:true} bullet)
            {
                var marker=bullet.Groups[1].Value;
                var prefix=new TextBlock { Text=marker.Length==1?"•":marker, Foreground=Muted, FontSize=13,
                    LineHeight=23, TextAlignment=TextAlignment.Right, VerticalAlignment=VerticalAlignment.Top,
                    MinWidth=14, Margin=new Thickness(Math.Min(48,(source.Length-source.TrimStart().Length)*7),0,7,0) };
                var text=Text(bullet.Groups[2].Value);
                Grid.SetColumn(text,1);
                Block(new Grid { ColumnDefinitions=new("Auto,*"), Children={prefix,text} },list?2:7);
                list=true;
                continue;
            }
            list=false;
            if(line.StartsWith('>'))
            {
                Block(new Border { Child=Text(line.TrimStart('>',' ')), BorderBrush=Brush.Parse("#BFD6F3"),
                    BorderThickness=new Thickness(3,0,0,0),Padding=new Thickness(14,0,0,0) });
                continue;
            }
            if(Pictures.IsMatch(line)) PictureLine(line);
            else Block(Text(line));
        }
    }

    private Uri? Resolve(string value,bool picture)
    {
        var path=WebUtility.HtmlDecode(value.Trim().Split(" \"",2)[0].Trim('<','>'));
        if(path.Length==0 || path.StartsWith("//") || path.Contains('\\') ||
           !Uri.TryCreate(picture?_raw:_blob,path,out var uri) ||
           uri.Scheme!=Uri.UriSchemeHttps || uri.UserInfo.Length!=0 || !uri.IsDefaultPort) return null;
        if(!picture) return uri;
        if(!Uri.IsWellFormedUriString(path,UriKind.Absolute) && !_raw.IsBaseOf(uri)) return null;
        if(uri.Host=="github.com" && uri.AbsolutePath.Contains("/blob/"))
            uri=new Uri("https://raw.githubusercontent.com"+uri.AbsolutePath.Replace("/blob/","/"));
        return uri.Host is "raw.githubusercontent.com" or "user-images.githubusercontent.com" or "private-user-images.githubusercontent.com" ||
               uri.Host=="gitee.com" && _raw.IsBaseOf(uri) ||
               uri.Host=="github.com" && uri.AbsolutePath.StartsWith("/user-attachments/",StringComparison.Ordinal) ? uri : null;
    }

    private void PictureLine(string line)
    {
        var figures=new List<Control>();
        // README badges and screenshots often wrap an image in a second link.
        line=Regex.Replace(line,@"\[(\!\[[^\]]*\]\([^)]+\))\]\([^)]+\)","$1",RegexOptions.NonBacktracking);
        foreach(Match match in Pictures.Matches(line))
        {
            var src=match.Groups["src"].Value;
            var alt=match.Groups["alt"].Value;
            if(match.Value.StartsWith('<'))
                foreach(Match attribute in HtmlImageAttributes.Matches(match.Value))
                {
                    if(attribute.Groups[1].Value.Equals("src",StringComparison.OrdinalIgnoreCase)) src=attribute.Groups[2].Value;
                    else alt=attribute.Groups[2].Value;
                }
            if(Resolve(src,true) is { } uri)
            {
                var figure=_image(uri,alt);
                figure.VerticalAlignment=VerticalAlignment.Top;
                figures.Add(figure);
            }
            else if(alt.Length!=0) figures.Add(Text(alt));
        }
        for(int i=0;i<figures.Count;i+=2)
            Block(i+1==figures.Count ? figures[i] : new PicturePair(figures[i],figures[i+1]));
        var rest=Pictures.Replace(line,"").Trim();
        if(rest.Length!=0 && !rest.StartsWith('<')) Block(Text(rest));
    }

    // Match the README gallery: keep natural image widths, rather than centering
    // a narrow, downscaled toolbar screenshot in an otherwise empty half-row.
    private sealed class PicturePair : StackPanel
    {
        public PicturePair(Control left, Control right)
        {
            Orientation=Orientation.Horizontal;
            Spacing=16;
            Children.Add(left);
            Children.Add(right);
            foreach(var child in Children)
            {
                child.MaxHeight=880;
                child.HorizontalAlignment=HorizontalAlignment.Left;
            }
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            foreach(var child in Children)
                child.MaxWidth=Math.Max(1,(availableSize.Width-Spacing)/2);
            return base.MeasureOverride(availableSize);
        }
    }

    private SelectableTextBlock Text(string line,bool cell=false)
    {
        var block=new SelectableTextBlock { FontSize=cell?12:13, LineHeight=cell?20:23,
            Foreground=Ink, TextWrapping=TextWrapping.Wrap };
        var runs=block.Inlines!;
        var start=0;
        foreach(Match match in Inlines.Matches(line))
        {
            if(start<match.Index) runs.Add(new Run(WebUtility.HtmlDecode(line[start..match.Index])));
            var groups=match.Groups;
            if(groups[1].Success)
                runs.Add(new Run(groups[1].Value) { FontFamily=Mono, FontSize=12, Background=CodeBackground });
            else if(groups[2].Success)
                runs.Add(new Run(Plain(groups[2].Value)) { FontWeight=FontWeight.SemiBold });
            else if(groups[3].Success)
                runs.Add(new Run(Plain(groups[3].Value)) { FontStyle=FontStyle.Italic });
            else if(groups[4].Success)
            {
                var label=Plain(groups[4].Value);
                if(Resolve(groups[5].Value,false) is { } uri)
                {
                    var target=new Button {Content=label,FontSize=13,Foreground=Blue,Background=Brushes.Transparent,
                        BorderThickness=new Thickness(0),Padding=default, MinHeight=0,MinWidth=0,Height=19,
                        MaxWidth=240, Cursor=new Cursor(StandardCursorType.Hand) };
                    ToolTip.SetTip(target,uri.AbsoluteUri);
                    target.Click+=(_,_)=>_link(uri);
                    runs.Add(target);
                }
                else runs.Add(new Run(label));
            }
            else if(match.Value.StartsWith("<br",StringComparison.Ordinal)) runs.Add(new LineBreak());
            start=match.Index+match.Length;
        }
        if(start<line.Length) runs.Add(new Run(WebUtility.HtmlDecode(line[start..])));
        return block;
    }

    // A horizontal scroll viewer normally offers its content infinite width.
    // Preserve star sizing and wrap cells first, scrolling only in narrow panes.
    private sealed class TableViewport(Grid grid) : ScrollViewer
    {
        protected override Size MeasureOverride(Size availableSize)
        {
            if (double.IsFinite(availableSize.Width))
                grid.Width=Math.Max(grid.MinWidth,availableSize.Width);
            return base.MeasureOverride(availableSize);
        }
    }

    private Control Table(string[] lines,ref int index)
    {
        static string[] Cells(string line) => line.Trim().Trim('|').Replace("\\|","\u0001").Split('|');
        var first=index;
        var header=Cells(lines[first]);
        index++;
        while(index+1<lines.Length && lines[index+1].Contains('|') && !lines[index+1].TrimStart().StartsWith('#'))
            index++;
        // A tiny source full of pipes and short rows can expand into millions of controls.
        if ((long)header.Length*(index-first)>2048)
            return new SelectableTextBlock { Text=string.Join('\n',lines[first..(index+1)]),FontFamily=Mono,
                FontSize=12,LineHeight=20,Foreground=Ink,TextWrapping=TextWrapping.Wrap };
        var grid=new Grid { MinWidth=header.Length*100+24 };
        for(int c=0;c<header.Length;c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(c==0?1.15:c==header.Length-1?1.6:1,GridUnitType.Star),
                MinWidth=c==0?124:100 });
        void AddRow(string[] cells)
        {
            var row=grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
            for(int c=0;c<header.Length;c++)
            {
                var text=Text(c<cells.Length?cells[c].Replace('\u0001','|').Trim():"",true);
                if(row==0) text.FontWeight=FontWeight.SemiBold;
                var box=new Border { Child=text,Padding=new Thickness(10,8),BorderBrush=Rule,BorderThickness=new Thickness(0,0,0,1),
                    Background=row==0?Brush.Parse("#FAFAFA"):Brushes.Transparent };
                Grid.SetRow(box,row);
                Grid.SetColumn(box,c);
                grid.Children.Add(box);
            }
        }
        AddRow(header);
        for(int i=first+2;i<=index;i++) AddRow(Cells(lines[i]));
        return new TableViewport(grid) { Content=grid, HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility=ScrollBarVisibility.Disabled };
    }
}
