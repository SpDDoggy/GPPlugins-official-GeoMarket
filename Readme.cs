using System.Text.RegularExpressions;

namespace GeoMarket;

internal sealed record Chapter(string Title, List<string> Lines);
internal sealed record Readme(string Title,string Summary,List<Chapter> Chapters)
{
    static readonly Regex Links = new(@"!?\[([^\]]*)\]\([^)]+\)",RegexOptions.NonBacktracking);
    internal static string Plain(string line) => Links.Replace(line,"$1").Replace("**","").Replace("\u0060","").Trim();

    internal static Readme Parse(Listing item)
    {
        var chapters=new List<Chapter>();
        string? title=null, summary=null, fence=null;
        Chapter? current=null;
        foreach(var raw in item.Readme.Replace("\r","").Split('\n'))
        {
            var line=raw.Trim();
            if (fence!=null)
            {
                current!.Lines.Add(raw);
                if(line.StartsWith(fence,StringComparison.Ordinal)) fence=null;
                continue;
            }
            if (line.StartsWith("# ") && title==null)
            {
                title=Plain(line[2..]);
                if(title.StartsWith("GeoPreviewer ",StringComparison.OrdinalIgnoreCase)) title=title[12..].Trim();
                foreach(var suffix in new[]{" v"+item.Version," "+item.Version})
                    if(title.EndsWith(suffix,StringComparison.Ordinal)) title=title[..^suffix.Length].Trim();
                continue;
            }
            if(line.StartsWith("## ") || line.StartsWith("# "))
            {
                current=new(Plain(line.TrimStart('#')),[]);
                chapters.Add(current);
                continue;
            }
            if(line.Length==0 || line.StartsWith("![") || line.StartsWith('<') || line=="---") continue;
            if(line.StartsWith('[') && Links.Replace(line,"").Trim(' ','·','|','•').Length==0) continue;
            if(line.StartsWith("\u0060\u0060\u0060") || line.StartsWith("~~~")) fence=line[..3];
            if(current==null && summary==null && fence==null && !line.StartsWith('|'))
            {
                summary=Plain(line);
                continue;
            }
            if(current==null) { current=new(item.Name,[]); chapters.Add(current); }
            current.Lines.Add(raw);
        }
        chapters.RemoveAll(x=>x.Lines.Count==0);
        return new(string.IsNullOrWhiteSpace(title)?item.Name:title,
            string.IsNullOrWhiteSpace(summary)?Plain(item.Description):summary,chapters);
    }
}
