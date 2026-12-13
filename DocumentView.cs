using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using System.Text.RegularExpressions;

namespace GeoMarket;

internal sealed partial class MarketWindow
{
    static Control ChapterContent(Chapter chapter)
    {
        var body=new StackPanel { Spacing=13, Margin=new Thickness(26,21,24,24) };
        var caption=Label(chapter.Title,17,true);
        caption.Foreground=Ink("#173355");
        body.Children.Add(caption);
        List<string>? code=null;
        void FinishCode()
        {
            if (code==null) return;
            var text=new SelectableTextBlock
            {
                Text=string.Join(Environment.NewLine,code),FontFamily=new FontFamily("Consolas"),
                FontSize=13,LineHeight=21,TextWrapping=TextWrapping.Wrap,Foreground=Ink("#DDEBFF")
            };
            body.Children.Add(new Border { Background=Ink("#1B314D"), CornerRadius=new CornerRadius(7), Padding=new Thickness(15,12),Child=text });
            code=null;
        }
        foreach(var raw in chapter.Lines)
        {
            var line=raw.Trim();
            if(line.StartsWith("\u0060\u0060\u0060")||line.StartsWith("~~~"))
            {
                if(code==null) code=[]; else FinishCode();
                continue;
            }
            if(code!=null) { code.Add(raw); continue; }
            if(line.StartsWith('|') && line.Trim('|','-',':',' ').Length==0) continue;
            var heading=line.StartsWith("###");
            var bullet=Regex.Match(line,@"^([-*+]|\d+\.|\d+\))\s+");
            string value=Readme.Plain(line[bullet.Length..].TrimStart('#','>'));
            if (value.StartsWith('|')) value=value.Trim('|').Replace("|","   ·   ");
            var para=new SelectableTextBlock { Text=value, TextWrapping=TextWrapping.Wrap,
                FontSize=heading?15:14, LineHeight=23, Foreground=Ink("#344D69"),
                FontWeight=heading?FontWeight.SemiBold:FontWeight.Normal };
            if(!bullet.Success) { body.Children.Add(para); continue; }
            var row=new Grid {ColumnDefinitions=new("Auto,*")};
            var prefix=Label(bullet.Groups[1].Length==1?"•":bullet.Groups[1].Value,14,true);
            prefix.LineHeight=23; prefix.Margin=new Thickness(0,0,10,0);
            prefix.VerticalAlignment=VerticalAlignment.Top; prefix.Foreground=Ink("#226ECB");
            row.Children.Add(prefix); row.Children.Add(At(para,1));
            body.Children.Add(row);
        }
        FinishCode();
        return body;
    }

    Control Document(Listing item,Readme doc,Control links)
    {
        var layout=new Grid { RowDefinitions=new("Auto,*"), Background=Brushes.White };
        var intro=new StackPanel { Spacing=9,Margin=new Thickness(24,20,24,17) };
        var header=new Grid {ColumnDefinitions=new("*,Auto")};
        var name=Label(doc.Title,22,true);
        name.Foreground=Ink("#142F53");
        header.Children.Add(name);
        header.Children.Add(At(links,1));
        intro.Children.Add(header);
        var desc=Label(doc.Summary,14);
        desc.Foreground=Ink("#3B5575"); desc.LineHeight=22; desc.MaxLines=3; desc.TextTrimming=TextTrimming.CharacterEllipsis;
        intro.Children.Add(desc);
        var meta=Label("v"+item.Version+"    ·    "+item.Id,12);
        meta.Foreground=Ink("#647A94");
        intro.Children.Add(meta);
        layout.Children.Add(intro);
        var split=new Grid {ColumnDefinitions=new("180,*")};
        var nav=new StackPanel {Margin=new Thickness(12,16),Spacing=4};
        var reader=new ScrollViewer();
        var buttons=new List<Button>();
        void Select(int index)
        {
            for(int i=0;i<buttons.Count;i++)
            {
                buttons[i].Background=i==index?Ink("#E2EEFF"):Brushes.Transparent;
                buttons[i].Foreground=Ink(i==index?"#135FBA":"#415A76");
                buttons[i].FontWeight=i==index?FontWeight.SemiBold:FontWeight.Normal;
            }
            reader.Content=ChapterContent(doc.Chapters[index]);
            reader.Offset=default;
        }
        for(int i=0;i<doc.Chapters.Count;i++)
        {
            var index=i;
            var b=new Button { Content=Label(doc.Chapters[i].Title,13),HorizontalAlignment=HorizontalAlignment.Stretch,
                HorizontalContentAlignment=HorizontalAlignment.Left,Padding=new Thickness(12,9),
                CornerRadius=new CornerRadius(6),BorderThickness=new Thickness(0) };
            b.Click+=(_,_)=>Select(index);
            buttons.Add(b);nav.Children.Add(b);
        }
        if(buttons.Count>0)
        {
            Select(0);
            split.Children.Add(new Border {Background=Ink("#F5F8FC"),Child=new ScrollViewer{Content=nav}});
            split.Children.Add(At(reader,1));
            layout.Children.Add(At(new Border {BorderThickness=new Thickness(0,1,0,0),BorderBrush=Ink("#E1E9F2"),Child=split},0,1));
        }
        return layout;
    }
}
