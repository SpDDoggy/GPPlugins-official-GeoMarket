using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace GeoMarket;

internal sealed partial class MarketWindow
{
    bool showIncompatible;

    static string PublishedDate(DateTimeOffset? date) =>
        date?.UtcDateTime.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture) ?? "—";

    static TextBlock Small(string text)
    {
        var label=Label(text,12);
        label.Foreground=Subtle;
        return label;
    }

    bool Eligible(Listing row,Listing current) =>
        catalog.Compatible(row) && (row.Version!=current.Version || details?.Compatible!=false);

    void Versions(StackPanel body,Extension e,Listing item)
    {
        body.Spacing=0;
        var toggle=new CheckBox
        {
            Content=T("显示不兼容版本","Show incompatible versions","Afficher les versions incompatibles","Показать несовместимые версии"),
            IsChecked=showIncompatible,FontSize=12,VerticalAlignment=VerticalAlignment.Center
        };
        AutomationProperties.SetAutomationId(toggle,"ShowIncompatible");
        toggle.IsCheckedChanged+=(_,_)=>{showIncompatible=toggle.IsChecked==true;RenderBody(e,true);};
        body.Children.Add(new Grid {ColumnDefinitions=new("*,Auto"),Margin=new Thickness(0,0,0,10),
            Children={Label(T("历史版本","Versions","Versions","Версии"),15,true),At(toggle,1)}});

        Border Record(params Control[] cells)
        {
            var row=new Grid {ColumnDefinitions=new("1.05*,1.18*,1.75*,0.88*,1.15*,1.1*"),MinHeight=39};
            for(int i=0;i<cells.Length;i++)
            {
                var cell=cells[i];
                cell.Margin=new Thickness(5,4);
                cell.VerticalAlignment=VerticalAlignment.Center;
                if(cell is Button button)
                {
                    button.Padding=default;button.MinWidth=0;button.FontSize=12;
                    button.HorizontalAlignment=HorizontalAlignment.Left;
                }
                row.Children.Add(At(cell,i));
            }
            return Under(row);
        }
        var header=Record(Small(T("版本","Version","Version","Версия")),Small(T("发布日期","Date","Date","Дата")),
            Small(T("适用 GP 版本","GP versions","Versions GP","Версии GP")),
            Small(T("最低 API","Min API","API min.","Мин. API")),Small(T("状态","Status","État","Статус")),
            Small(T("操作","Action","Action","Действие")));
        header.Background=Brush("SurfaceSubtleBrush","#FAFAFA");
        body.Children.Add(header);

        var versions=catalog.Versions(item.Id);
        var releases=details?.Releases??[];
        foreach(var v in versions)
        {
            var compatible=Eligible(v,item);
            if(!compatible&&!showIncompatible)continue;
            var published=releases.FirstOrDefault(x=>x.Version==v.Version)?.Published;
            bool same=e.Current!=null && Catalog.AtLeast(v,e.Current) && !Catalog.Newer(v,e.Current);
            bool older=e.Current!=null && !Catalog.AtLeast(v,e.Current);
            var state=!compatible ? Incompatible : same ? e.BuiltIn?BuiltInText:InstalledText :
                v.Version==item.Version ? T("最新兼容版","Latest","Dernière","Последняя") : "—";
            Control action=Small("—");
            // Unrecognized local versions and the built-in market must never be silently downgraded.
            if(compatible && !same && (!older || !e.BuiltIn && Version.TryParse(e.Current,out _)))
            {
                var text=e.Current==null?InstallText:older?T("回退","Roll back","Rétablir","Откат"):UpdateLabel;
                action=ActionButton(text,()=>Acquire(v,false,older),flat:true,id:"VersionAction."+v.Version);
                action.IsEnabled=transferId==null;
            }
            var range=$"{v.MinVersion} ≤ GP < {v.MaxVersionExclusive}";
            var api=v.Version==item.Version?details?.MinApiVersion??v.MinApiVersion:v.MinApiVersion;
            body.Children.Add(Record(Link("v"+v.Version,$"{v.Repository}/releases/tag/v{v.Version}"),
                Small(PublishedDate(published)),Label(range,12),Label(api,12),Label(state,12),action));
        }

        // Public releases absent from the registry are links, never installation candidates.
        var registered=versions.Select(v=>v.Version).ToHashSet(StringComparer.Ordinal);
        var more=releases.Where(r=>!registered.Contains(r.Version)).ToArray();
        if(more.Length==0)return;
        var title=Label(T("GitHub 其他发布","Other GitHub releases","Autres versions GitHub","Другие релизы GitHub"),15,true);
        title.Margin=new Thickness(0,20,0,8);body.Children.Add(title);
        foreach(var release in more)
        {
            var link=Link("v"+release.Version,$"{item.Repository}/releases/tag/v{release.Version}");
            body.Children.Add(Under(new Grid {ColumnDefinitions=new("Auto,*,Auto"),ColumnSpacing=12,MinHeight=39,
                Children={link,At(Small(PublishedDate(release.Published)),1),
                    At(Small(T("未收录","Not listed","Hors catalogue","Вне каталога")),2)}}));
        }
    }

    void Changelog(StackPanel body,Listing item)
    {
        if(details==null)
        {
            body.Children.Add(Empty(loading?LoadingText:T("暂无更新记录","No release notes","Aucune note de version","Нет записей")));
            return;
        }
        var sections=Regex.Split(Regex.Replace(details.Changelog.Replace("\r",""),@"\A# [^\n]*\n",""),
            @"^##[ \t]+v?(\d+(?:\.\d+){1,3})\b[^\n]*\n",RegexOptions.Multiline|RegexOptions.NonBacktracking);
        var notes=new Dictionary<string,string>();
        for(int i=1;i+1<sections.Length;i+=2)notes[sections[i]]=sections[i+1].Trim();
        var versions=catalog.Versions(item.Id);
        foreach(var version in versions)
        {
            if(!Eligible(version,item)){notes.Remove(version.Version);continue;}
            var release=details.Releases.FirstOrDefault(x=>x.Version==version.Version);
            notes.Remove(version.Version,out var entry);
            var content=Regex.Replace(release?.Body??"",@"\AGeoPreviewer 5[^\r\n]*\r?\n\s*","").Trim();
            if(!string.IsNullOrWhiteSpace(entry)&&entry.StartsWith(content,StringComparison.Ordinal))content=entry;
            if(content.Length==0 && release==null)continue;
            var title=Row(Label("v"+version.Version,15,true),Small(PublishedDate(release?.Published)));
            var block=new StackPanel {Spacing=8,Margin=new Thickness(0,0,0,17)};
            var bar=new Grid {ColumnDefinitions=new("*,Auto"),Children={title}};
            if(release!=null)bar.Children.Add(At(Link("GitHub Release",$"{item.Repository}/releases/tag/v{version.Version}",true),1));
            block.Children.Add(bar);
            if(content.Length>0)block.Children.Add(new DocumentView(content,version,Image,Follow,false));
            var rule=Under(block);rule.Margin=new Thickness(0,0,0,16);body.Children.Add(rule);
        }
        if(!string.IsNullOrWhiteSpace(details.Changelog))
        {
            body.Children.Add(Link("CHANGELOG.md",$"{item.Repository}/blob/v{item.Version}/CHANGELOG.md",true));
            // Unpublished sections in CHANGELOG are text-only history, not installable versions.
            var previous=string.Join("\n\n",notes.Where(p=>Version.TryParse(p.Key,out var v)&&v<Version.Parse(item.Version))
                .Select(p=>$"## v{p.Key}\n\n{p.Value}").Prepend(sections[0].Trim()).Where(s=>s.Length>0));
            if(previous.Length>0)body.Children.Add(new DocumentView(previous,item,Image,Follow,false));
        }
        if(body.Children.Count==0)body.Children.Add(Empty(T("暂无更新记录","No release notes","Aucune note de version","Нет записей")));
    }

    string PermissionName(string key)=>key switch
    {
        "managed.run"=>T("运行托管程序集","Run managed assemblies","Exécuter des modules .NET","Запуск модулей .NET"),
        "worker.run"=>T("运行独立计算进程","Run worker processes","Exécuter des processus","Запуск процессов"),
        "script.run"=>T("运行脚本","Run scripts","Exécuter des scripts","Запуск скриптов"),
        "mcp.tools"=>T("向 MCP 提供工具","Expose MCP tools","Fournir des outils MCP","Инструменты MCP"),
        "layers.read"=>T("读取图层","Read layers","Lire les couches","Чтение слоёв"),
        "selection.read"=>T("读取选中要素","Read selected features","Lire la sélection","Чтение выделения"),
        "toolbox.results"=>T("将计算结果添加到地图","Add results to the map","Ajouter les résultats à la carte","Результаты на карте"),
        "map.draw"=>T("在地图上绘制","Draw on map","Dessiner sur la carte","Рисование на карте"),
        "map.tool"=>T("使用地图交互工具","Use map tools","Utiliser les outils de carte","Инструменты карты"),
        "viewport.get"=>T("读取当前视图","Read viewport","Lire la vue","Чтение вида"),
        "layer.schema"=>T("读取字段结构","Read schema","Lire les champs","Структура полей"),
        "table.query"=>T("查询属性表","Query attributes","Interroger la table","Запрос атрибутов"),
        "geometry.source"=>T("读取几何数据","Read geometry","Lire les géométries","Чтение геометрии"),
        "geometry.transformBatch"=>T("批量转换几何","Transform geometries","Transformer les géométries","Преобразование геометрии"),
        "basemap.list"=>T("查看底图列表","List basemaps","Lister les fonds de carte","Список подложек"),
        "basemap.set"=>T("切换底图","Set basemap","Changer de fond de carte","Смена подложки"),
        "map.customBasemap"=>T("使用自定义底图","Custom basemap","Fond de carte personnalisé","Своя подложка"),
        _=>key
    };

    void Permissions(StackPanel body,Extension e,Listing item)
    {
        body.Children.Add(Label(T("运行环境","Runtime","Environnement","Среда выполнения"),15,true));
        body.Children.Add(Field(T("插件 ID","Extension ID","ID de l’extension","ID расширения"),e.Id));
        body.Children.Add(Field(T("最低 API","Minimum API","API minimale","Минимальный API"),details?.MinApiVersion??item.MinApiVersion));
        body.Children.Add(Field(T("运行方式","Runtime","Exécution","Исполнение"),details?.Runtime??"—"));
        body.Children.Add(Field(T("适用 GP 版本","GP versions","Versions GP","Версии GP"),$"{item.MinVersion} ≤ GP < {item.MaxVersionExclusive}"));
        body.Children.Add(Field(T("安装包大小","Package size","Taille du paquet","Размер пакета"),
            details?.Size is long bytes ? bytes<1048576 ? $"{bytes/1024d:0.##} KiB" : $"{bytes/1048576d:0.##} MiB" : "—"));
        if(details?.Requires is {Length:>0} required)
            body.Children.Add(Field(T("必需能力","Required features","Fonctions requises","Требования"),string.Join(", ",required)));
        var heading=Label(T("声明权限","Permissions","Autorisations","Разрешения"),15,true);
        body.Children.Add(new Border{BorderBrush=Line,BorderThickness=new Thickness(0,1,0,0),Padding=new Thickness(0,16,0,6),
            Margin=new Thickness(0,14,0,0),Child=heading});
        if(details?.Permissions is not {Length:>0} permissions)
        {
            body.Children.Add(Small(loading?LoadingText:"—"));
            return;
        }
        var list=new StackPanel();
        body.Children.Add(list);
        foreach(var key in permissions)
        {
            var caption=PermissionName(key);
            var check=MarketIcons.Get("CheckMark",13);check.Fill=Accent;
            var row=new Grid{ColumnDefinitions=new("22,*,Auto"),MinHeight=35,Children={check,At(Label(caption),1)}};
            check.HorizontalAlignment=HorizontalAlignment.Left;
            if(caption!=key)row.Children.Add(At(Small(key),2));
            list.Children.Add(row);
        }
    }
}
