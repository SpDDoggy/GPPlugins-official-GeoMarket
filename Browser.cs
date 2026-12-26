using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using GeoPreviewer.PluginContracts;

namespace GeoMarket;

internal sealed partial class MarketWindow
{
    sealed record Extension(string Id, Listing? Item, InstalledExtension? Local, string Name, string Author)
    {
        public bool BuiltIn=>Id=="geo.market";
        public string? Current
        {
            get
            {
                if(!BuiltIn)return Local?.Version;
                var self=typeof(Market).Assembly.GetName().Version!;
                return Version.TryParse(Local?.Version,out var version)&&version>self ? Local.Version : self.ToString(3);
            }
        }
        public bool Update=>Item!=null && Current!=null && Catalog.Newer(Item,Current);
        public bool CanAcquire=>Item!=null && (Current==null || Update);
        public string Symbol=>Id switch
        {
            "geo.spatial"=>"Spatial","geo.network"=>"Network","geo.market"=>"GridViewSmall",
            "geogo.geopick"=>"ImageCrosshair","remote.imagery.preview"=>"Globe",_=>"MapLayers"
        };
    }

    readonly List<Extension> entries=[];
    readonly HashSet<int> expanded=[0,1,2];
    readonly List<(Button Row,string Id)> visible=[];
    int filter,sort;
    Button filterButton=null!,sortButton=null!,starButton=null!,clearButton=null!;
    string InstalledText=>T("已安装","Installed","Installées","Установлено");
    string FavoriteText=>T("我的收藏","Favorites","Favoris","Избранное");
    string UpdateText=>T("可更新","Updates","Mises à jour","Обновления");
    string InstallFileText=>T("本地安装","Install file","Installer un fichier","Из файла");
    string[] Groups=>[T("官方扩展","Official","Officielles","Официальные"),T("社区扩展","Community","Communauté","Сообщество"),
        T("本地扩展","Local","Locales","Локальные"),InstalledText,UpdateText,FavoriteText];

    Control BuildBrowser()
    {
        var toolbar=new Grid {ColumnDefinitions=new("Auto,*,Auto"),Margin=new Thickness(10,0),Height=49};
        toolbar.Children.Add(ActionButton(InstallFileText,()=>Manage("install"),"Add",flat:true,id:"LocalInstall"));
        var refresh=ActionButton(T("刷新目录","Refresh","Actualiser","Обновить"),Refresh,"Refresh",flat:true,id:"RefreshCatalog");
        starButton=Command(T("仅显示收藏","Favorites only","Favoris seuls","Только избранное"),()=>{filter=filter==6?0:6;RenderTree();},"FavoriteStar");
        var buttons=Row(refresh,starButton,Command(T("设置","Settings","Paramètres","Настройки"),ShowSettings,"Settings",id:"StoreSettings"));
        buttons.Spacing=2;toolbar.Children.Add(At(buttons,2));
        search.PlaceholderText=T("搜索扩展","Search extensions","Rechercher","Поиск");
        AutomationProperties.SetAutomationId(search,"MarketSearch");
        clearButton=Command(T("清空搜索","Clear","Effacer","Очистить"),()=>{search.Clear();search.Focus();},"ChromeClose");
        clearButton.HorizontalAlignment=HorizontalAlignment.Right;clearButton.Width=26;
        clearButton.MinHeight=0;clearButton.Height=25;clearButton.Margin=new Thickness(0,0,2,0);
        clearButton.Content=MarketIcons.Get("ChromeClose",11);
        var input=new Grid {Children={search,clearButton}};
        filterButton=Command(T("筛选","Filter","Filtrer","Фильтр"),()=>Pick(false),"Equalizer",false);
        sortButton=Command(T("排序","Sort","Trier","Сортировка"),()=>Pick(true),"Sort",false);
        foreach(var b in new[]{filterButton,sortButton}){b.Height=30;b.Margin=new Thickness(6,0,0,0);}
        var tools=new Grid {ColumnDefinitions=new("*,Auto,Auto"),Margin=new Thickness(11,9),Children={input,At(filterButton,1),At(sortButton,2)}};
        var list=new ScrollViewer { Content=tree,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };
        var lower=new ScrollViewer {Content=shortcuts,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        tree.Margin=new Thickness(9,9,3,6);shortcuts.Margin=new Thickness(10,7,4,9);
        var layout=new Grid { RowDefinitions=new("Auto,Auto,*,Auto") };
        layout.Children.Add(Under(toolbar));layout.Children.Add(At(Under(tools),0,1));
        layout.Children.Add(At(list,0,2));
        layout.Children.Add(At(new Border {Child=lower,BorderBrush=Line,BorderThickness=new Thickness(0,1,0,0)},0,3));
        layout.SizeChanged+=(_,e)=>lower.MaxHeight=Math.Max(120,e.NewSize.Height*.48);
        search.TextChanged+=(_,_)=>{if(!string.IsNullOrEmpty(search.Text))expanded.UnionWith([0,1,2]);RenderTree();};
        search.KeyDown+=(_,e)=>{if(e.Key==Key.Enter && visible.Count>0){Select(visible[0].Id);e.Handled=true;}};
        return layout;
    }
    void Pick(bool order)
    {
        var options=order?new[]{T("默认顺序","Default","Par défaut","По умолчанию"),T("名称","Name","Nom","Название"),
            T("版本从高到低","Version","Version","Версия"),T("可更新优先","Updates first","Mises à jour en tête","Сначала обновления")}:
            [T("全部扩展","All extensions","Tout","Все"),..Groups];
        var menu=new MenuFlyout();
        for(int i=0;i<options.Length;i++)
        {
            int n=i;
            var item=new MenuItem { Header=options[i],Icon=n==(order?sort:filter)?MarketIcons.Get("CheckMark",13):null };
            item.Click+=(_,_)=>{if(order)sort=n;else{filter=n;expanded.UnionWith([0,1,2]);}RenderTree();};
            menu.Items.Add(item);
        }
        menu.ShowAt(order?sortButton:filterButton);
    }
    void Reconcile(string? prefer=null,bool reload=false)
    {
        var local=host.Installed().ToDictionary(x=>x.Id);
        entries.Clear();
        foreach(var item in items)
        {
            var author=item.Official?"春花的旺财":string.IsNullOrWhiteSpace(item.Author)
                ?new Uri(item.Repository).Segments[1].TrimEnd('/'):item.Author;
            local.Remove(item.Id,out var installed);
            entries.Add(new(item.Id,item,installed,Clean(item.Name),Clean(author)));
        }
        foreach(var x in local.Values)
            entries.Add(new(x.Id,null,x,Clean(x.Name),Clean(x.Author)));
        if(!entries.Any(e=>e.BuiltIn))
            entries.Add(new("geo.market",null,null,T("扩展超市","Extension store","Boutique d’extensions","Магазин расширений"),"春花的旺财"));
        var id=new[]{prefer,selected,"geo.spatial"}.FirstOrDefault(s=>entries.Any(e=>e.Id==s))??entries[0].Id;
        RenderTree();Select(id,reload,resetTab:id!=selected);
    }
    bool InGroup(Extension e,int i)=>i switch
    {
        0=>e.Item?.Official==true||e.BuiltIn,1=>e.Item?.Official==false,
        2=>e.Item==null&&!e.BuiltIn,3=>e.Current!=null,4=>e.Update,5=>favorites.Contains(e.Id),_=>true
    };
    void RenderTree()
    {
        if(closed)return;
        var query=search.Text?.Trim()??"";
        clearButton.IsVisible=query.Length>0;
        starButton.Content=MarketIcons.Get(filter==6?"FavoriteStarFill":"FavoriteStar");
        var sel=Brush("SelectionBrush","#E8F0FE");
        starButton.Background=filter==6?sel:Brushes.Transparent;
        filterButton.Background=filter==0?White:sel;sortButton.Background=sort==0?White:sel;
        tree.Children.Clear();shortcuts.Children.Clear();visible.Clear();
        var names=Groups;
        var matches=entries.Where(e=>$"{e.Id} {e.Name} {e.Author} {e.Item?.Description} {e.Item?.Category} {string.Join(' ',e.Item?.Tags??[])}"
            .Contains(query,StringComparison.OrdinalIgnoreCase));
        matches=sort switch
        {
            1=>matches.OrderBy(e=>e.Name),
            2=>matches.OrderByDescending(e=>Version.TryParse(e.Item?.Version??e.Current,out var v)?v:null),
            3=>matches.OrderByDescending(e=>e.Update),
            _=>matches.OrderBy(e=>e.Id switch{"geo.spatial"=>0,"geo.network"=>1,"geo.market"=>2,_=>3})
        };
        var all=matches.ToArray();
        var shown=all.Where(e=>InGroup(e,filter-1)).ToArray();
        for(int i=0;i<6;i++)
        {
            int index=i;
            bool bottom=i>=3,open=expanded.Contains(i);
            var group=(bottom?all:shown).Where(e=>InGroup(e,index)).ToArray();
            if(!bottom&&group.Length==0)continue;
            var box=bottom?shortcuts:tree;
            var head=Command(names[i],()=>{
                if(!expanded.Remove(index)){
                    if(bottom)expanded.RemoveWhere(x=>x>=3);
                    expanded.Add(index);
                }
                RenderTree();
            },id:"Group"+i);
            var triangle=MarketIcons.Get("CaretSolidRight",10);
            if(open)triangle.RenderTransform=new RotateTransform(90);
            var title=Row(triangle);
            if(bottom)title.Children.Add(MarketIcons.Get(i==3?"Stack":i==4?"History":"FavoriteStar",14));
            title.Children.Add(Label(names[i],13,!bottom||open));title.Spacing=7;
            var number=Single(group.Length.ToString(),12);number.Foreground=Subtle;
            head.Content=new Grid {ColumnDefinitions=new("*,Auto"),Children={title,At(number,1)}};
            head.HorizontalAlignment=HorizontalAlignment.Stretch;head.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            head.Height=34;head.Padding=new Thickness(5,0,9,0);
            if(bottom&&open){head.Background=sel;head.CornerRadius=new CornerRadius(16);head.BorderBrush=Brush("SelectionBorderBrush","#7BAAF7");}
            box.Children.Add(head);
            if(!open)continue;
            if(group.Length==0)box.Children.Add(Empty(i==4?T("暂无可用更新","No updates available","Aucune mise à jour","Нет обновлений"):
                T("暂无扩展","No extensions","Aucune extension","Нет расширений")));
            foreach(var entry in group)box.Children.Add(EntryButton(entry,bottom));
        }
        if(shown.Length==0)
        {
            tree.Children.Add(Empty(T("没有匹配的扩展","No results","Aucun résultat","Ничего не найдено")));
            tree.Children.Add(Command(T("清除筛选","Clear filters","Tout effacer","Сбросить"),()=>{filter=0;search.Clear();RenderTree();}));
        }
        stats.Text=InstalledText+"  "+entries.Count(e=>e.Current!=null);
        status.Text=T($"共 {shown.Length} 个扩展",$"{shown.Length} extensions",$"{shown.Length} extensions",$"Расширений: {shown.Length}");
        Highlight();
    }
    static TextBlock Empty(string text)
    {
        var label=Label(text,12);label.Foreground=Subtle;label.Margin=new Thickness(9,14);
        label.HorizontalAlignment=HorizontalAlignment.Center;return label;
    }
    Button EntryButton(Extension e,bool bottom)
    {
        var b=Command(e.Name,()=>Select(e.Id),id:(bottom?"Shortcut.":"Extension.")+e.Id);
        b.HorizontalAlignment=HorizontalAlignment.Stretch;b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        b.Height=34;b.Padding=new Thickness(25,0,10,0);
        b.Margin=new Thickness(0,1);
        var icon=MarketIcons.Get(e.Symbol,15);
        var title=Single(e.Name,bottom?12:13);
        var entry=new Grid {ColumnDefinitions=new("24,*,Auto"),Children={icon,At(title,1)}};
        icon.HorizontalAlignment=HorizontalAlignment.Left;
        string? state=null;
        if(e.Update)
        {
            state=UpdateText+"  v"+e.Item!.Version;
            entry.Children.Add(At(new Border {Width=7,Height=7,Margin=new Thickness(4,0),CornerRadius=new CornerRadius(4),Background=Accent},2));
        }
        else if(e.BuiltIn||e.Local is {Enabled:false})
        {
            state=e.BuiltIn?BuiltInText:DisabledText;
            var label=Single(state,11);label.Foreground=Subtle;entry.Children.Add(At(label,2));
        }
        else if(e.Local is {Enabled:true})
        {
            state=EnabledText;var check=MarketIcons.Get("CheckMark",14);check.Fill=Accent;entry.Children.Add(At(check,2));
        }
        ToolTip.SetTip(b,state==null?e.Name:e.Name+"   "+state);
        b.Content=entry;
        b.DoubleTapped+=async (_,a)=>{
            a.Handled=true;
            if(e.CanAcquire)await Run(()=>Acquire(e.Item!,false));
            else Select(e.Id);
        };
        b.ContextRequested+=(_,a)=>{a.Handled=true;Context(e).ShowAt(b);};
        b.KeyDown+=(_,a)=>{
            if(a.Key is not (Key.Up or Key.Down))return;
            var i=visible.FindIndex(r=>r.Row==b);
            var target=visible[Math.Clamp(i+(a.Key==Key.Up?-1:1),0,visible.Count-1)];
            Select(target.Id);target.Row.Focus();target.Row.BringIntoView();a.Handled=true;
        };
        visible.Add((b,e.Id));
        return b;
    }
    void Highlight()
    {
        foreach(var (b,id) in visible)
        {
            bool active=selected==id;
            b.Background=active?Brush("SelectionBrush","#E8F0FE"):Brushes.Transparent;
            b.Foreground=active?Brush("AccentTextBrush","#005A9E"):Ink("#303030");
            var grid=(Grid)b.Content!;
            ((TextBlock)grid.Children[1]).FontWeight=active?FontWeight.SemiBold:FontWeight.Normal;
            ((Avalonia.Controls.Shapes.Path)grid.Children[0]).Fill=active?Accent:Ink("#516279");
        }
    }
}
