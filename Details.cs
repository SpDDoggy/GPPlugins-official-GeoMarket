using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace GeoMarket;

internal sealed partial class MarketWindow
{
    readonly List<MediaView> images=[];
    readonly Dictionary<string,RepoDetails> documents=new();
    Extension? Current=>entries.Find(e=>e.Id==selected);
    string BuiltInText=>T("内置","Built in","Intégré","Встроено");
    string DisabledText=>T("已停用","Disabled","Désactivé","Отключено");
    string EnabledText=>T("已启用","Enabled","Activé","Включено");
    string InstallText=>T("安装","Install","Installer","Установить");
    string UpdateLabel=>T("更新","Update","Mettre à jour","Обновить");
    string EnableText=>T("启用","Enable","Activer","Включить");
    string DisableText=>T("停用","Disable","Désactiver","Отключить");
    string Incompatible=>T("不兼容","Incompatible","Incompatible","Несовместимо");
    string LoadingText=>T("读取中…","Loading…","Chargement…","Загрузка…");
    string[] TabNames=>[T("概览","Overview","Aperçu","Обзор"),T("更新日志","Changelog","Nouveautés","Изменения"),
        T("历史版本","Versions","Versions","Версии"),T("权限","Permissions","Autorisations","Разрешения")];
    ProgressBar? progressBar;
    bool loading;
    void StopSelection()
    {
        selection?.Cancel();selection?.Dispose();selection=null;
        loading=false;
    }
    void ReleaseMedia()
    {
        foreach(var image in images)image.Dispose();
        images.Clear();
    }
    void Select(string id,bool reload=false,bool resetTab=true)
    {
        var entry=entries.Find(e=>e.Id==id);
        if(entry==null)return;
        StopSelection();
        if(resetTab){tab=0;showIncompatible=false;}
        selected=id;
        Highlight();
        var item=entry.Item;
        details=item==null?null:documents.GetValueOrDefault(item.Sha256);
        loading=item!=null&&(details==null||reload);
        RenderDetail();
        if(loading&&item!=null)
        {
            selection=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            _=FetchDetail(item,selection.Token,reload);
        }
    }
    async Task FetchDetail(Listing item,CancellationToken token,bool refresh)
    {
        try
        {
            var data=await Task.Run(()=>catalog.DetailsAsync(item,token,refresh),token);
            if(token.IsCancellationRequested||closed)return;
            documents[item.Sha256]=details=data;
            loading=false;
            RenderDetail(true);
        }
        catch(Exception ex)
        {
            if(token.IsCancellationRequested||closed)return;
            loading=false;UpdateSource();status.Text=Clean(ex.GetBaseException().Message);
        }
    }
    static void Open(Uri uri)
    {
        if(!uri.IsAbsoluteUri||uri.Scheme!="https"||!uri.IsDefaultPort||uri.UserInfo.Length>0)
            throw new InvalidDataException("HTTPS URL required");
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true});
    }
    Button Link(string title,string url,bool arrow=false)
    {
        var b=Command(title,()=>Open(new Uri(url)));
        b.FontSize=12;
        if(arrow)b.Content=Row(Label(title,12),MarketIcons.Get("OpenInNewWindow",12));
        return b;
    }
    void UpdateSource()
    {
        var text=refreshing?T("同步中","Syncing","Synchronisation","Синхронизация"):
            catalog.OfflineOnly||catalog.HasOfflineIndex?T("离线","Offline","Hors ligne","Автономно"):
            loading?LoadingText:catalog.ApiLimited?T("API 限流","API limited","API limitée","Лимит API"):
            details?.Cached==true||refreshFailed?T("缓存","Cached","Cache","Кэш"):
            details!=null?T("已同步","Synced","Synchronisé","Синхронизировано"):T("本地","Local","Local","Локально");
        sync.Content=sourceName+"   "+text;
        sync.Foreground=details?.Cached==false&&!catalog.ApiLimited&&!refreshFailed&&!refreshing&&!loading?Brush("SuccessBrush","#107C10"):Subtle;
    }
    void RenderDetail(bool preserve=false)
    {
        var e=Current;
        if(e==null||closed)return;
        RenderHeader(e);RenderBody(e,preserve);UpdateSource();
    }
    void RenderHeader(Extension e)
    {
        heading.Children.Clear();
        var toolbar=new Grid {ColumnDefinitions=new("Auto,*,Auto"),Height=49,Margin=new Thickness(21,0,16,0)};
        var icon=MarketIcons.Get(e.Symbol,19);icon.Margin=new Thickness(0,0,10,0);
        var title=Single(e.Name,17,true);ToolTip.SetTip(title,e.Name);
        toolbar.Children.Add(icon);toolbar.Children.Add(At(title,1));
        var favorite=favorites.Contains(e.Id);
        var actions=Row(Command(FavoriteAction(e),()=>ToggleFavorite(e),favorite?"FavoriteStarFill":"FavoriteStar",id:"Favorite"));
        var menu=Command(T("更多操作","More","Plus","Ещё"),()=>{},"More",id:"More");
        menu.Flyout=Context(e);
        actions.Children.Add(menu);actions.Spacing=4;
        progressBar=null;
        if(transferId==e.Id)
        {
            progressBar=new ProgressBar {Width=86,Height=5,Maximum=1,Value=progressValue,VerticalAlignment=VerticalAlignment.Center};
            actions.Children.Add(progressBar);
            actions.Children.Add(Command(CancelText,()=>transfer?.Cancel(),id:"CancelDownload"));
        }
        else
        {
            var primary=ActionButton(MainAction(e),()=>Primary(e),primary:e.CanAcquire||e.Local is {Enabled:false}&&!e.BuiltIn,id:"PrimaryAction");
            primary.IsEnabled=e.CanAcquire?transfer==null&&details?.Compatible!=false:!e.BuiltIn&&e.Local!=null;
            primary.Margin=new Thickness(7,0,0,0);
            actions.Children.Add(primary);
        }
        toolbar.Children.Add(At(actions,2));heading.Children.Add(Under(toolbar));
        var meta=new WrapPanel {Margin=new Thickness(23,8,10,0)};
        void Meta(string text,double size=12)
        {
            if(string.IsNullOrWhiteSpace(text))return;
            var label=Single(text,size);label.Foreground=Ink("#515A66");label.MaxWidth=200;
            label.Margin=new Thickness(0,0,16,0);label.Height=29;meta.Children.Add(label);
        }
        Meta(e.Author,13);
        var version=e.Update?$"v{e.Current}  →  v{e.Item!.Version}":"v"+(e.Current??e.Item?.Version);
        var current=Single(version,12);current.Foreground=Ink("#525F70");current.Height=29;
        current.Margin=new Thickness(0,0,15,0);AutomationProperties.SetAutomationId(current,"VersionLabel");
        meta.Children.Add(current);
        if(e.Item is {} item)
        {
            var github=item.Repository.StartsWith("https://github.com/",StringComparison.Ordinal);
            if(details?.Published is {} date)Meta(date.UtcDateTime.ToString("yyyy-MM-dd"));
            var links=Row(Link(github?T("GitHub 仓库","GitHub","GitHub","GitHub"):"Gitee",item.Repository,true));
            if(github)
            {
                var star=ActionButton("GitHub Star",()=>Star(item),flat:true,id:"GitHubStar");
                star.Content=Row(MarketIcons.Get("FavoriteStar",12),Label(("Star "+details?.Stars).Trim(),12));
                links.Children.Add(star);
            }
            links.Children.Add(Link(T("问题反馈","Issues","Problèmes","Проблемы"),item.Repository+"/issues"));
            links.HorizontalAlignment=HorizontalAlignment.Right;
            var group=new Grid {ColumnDefinitions=new("*,Auto"),Margin=new Thickness(0,0,15,0)};
            group.Children.Add(meta);group.Children.Add(At(links,1));
            heading.Children.Add(group);
            var summary=Label(Clean(Readme.Plain(item.Description)));
            summary.LineHeight=22;summary.TextTrimming=TextTrimming.CharacterEllipsis;
            summary.MaxLines=3;summary.Margin=new Thickness(23,1,21,0);ToolTip.SetTip(summary,summary.Text);
            heading.Children.Add(summary);
        }
        else heading.Children.Add(meta);
        tabs.Children.Clear();
        var names=TabNames;
        for(int i=0;i<names.Length;i++)
        {
            var idx=i;
            var button=Command(names[i],()=>{tab=idx;RenderDetail();},id:"Tab"+i);
            button.Height=36;button.Padding=new Thickness(1,0);
            button.Foreground=tab==i?Accent:Ink("#414141");button.FontWeight=tab==i?FontWeight.SemiBold:FontWeight.Normal;
            button.CornerRadius=default;button.BorderThickness=new Thickness(0,0,0,2);
            if(tab==i)button.BorderBrush=Accent;
            tabs.Children.Add(button);
        }
    }

    Control Image(Uri uri,string alt)
    {
        var image=new MediaView(uri,Clean(alt),catalog.MediaAsync,this);
        images.Add(image);return image;
    }
    void Follow(Uri uri)=>_=Run(()=>{Open(uri);return Task.CompletedTask;});
    void RenderBody(Extension e,bool preserve=false)
    {
        var offset=preserve?reader.Offset:default;
        ReleaseMedia();
        var body=new StackPanel {Spacing=13,Margin=new Thickness(23,15,15,22)};
        reader.Content=body;reader.Offset=offset;
        if(e.Item is not {} item)
        {
            body.Children.Add(Label(TabNames[tab],15,true));
            body.Children.Add(Field(T("插件 ID","ID","ID","ID"),e.Id));
            body.Children.Add(Field(T("版本","Version","Version","Версия"),e.Current??"—"));
            body.Children.Add(Field(T("状态","Status","État","Статус"),e.BuiltIn?BuiltInText:e.Local?.Enabled==true?EnabledText:DisabledText));
            return;
        }
        switch(tab)
        {
            case 0:
                var view=new DocumentView(details?.Readme??item.Readme,item,Image,Follow);
                var bar=new Grid {ColumnDefinitions=new("Auto,*,Auto")};
                var docLabel=e.Current!=null && !e.Update && e.Current!=item.Version?"README.md  v"+item.Version:"README.md";
                var home=Link(docLabel,item.Repository+"/blob/v"+item.Version+"/README.md",true);
                home.Foreground=Ink("#526478");home.Padding=default;
                bar.Children.Add(home);
                var tools=Row();
                if(e.Id is "geo.spatial" or "geo.network")
                {
                    var example=ActionButton(T("交互示例","Example","Exemple","Пример"),()=>MapExample.Show(this,e.Id=="geo.network",host.Language),flat:true,id:"MapExample");
                    example.Content=Row(MarketIcons.Get("MapLayers",14),Label((string)example.Content!,12));
                    tools.Children.Add(example);
                }
                var demo=ActionButton(T("GP 实机演示","GP demos","Démo GP","Демо GP"),Demo,id:"Demos");
                demo.FontSize=12;tools.Children.Add(demo);
                var directory=Command(T("章节目录","Contents","Sommaire","Разделы"),()=>{},"BulletedList",id:"DocumentDirectory");
                directory.IsEnabled=view.Chapters.Count!=0;
                directory.Click+=(_,_)=>{
                    var menu=new MenuFlyout();
                    foreach(var chapter in view.Chapters)
                    {
                        var target=chapter.Heading;
                        var b=new MenuItem {Header=Single(chapter.Title,13)};
                        b.Click+=(_,_)=>{
                            var point=target.TranslatePoint(default,reader);
                            if(point.HasValue)reader.Offset=new Vector(0,Math.Max(0,reader.Offset.Y+point.Value.Y-12));
                        };
                        menu.Items.Add(b);
                    }
                    menu.ShowAt(directory);
                };
                tools.Children.Add(directory);
                bar.Children.Add(At(tools,2));
                body.Children.Add(bar);body.Children.Add(view);
                break;
            case 1: Changelog(body,item);break;
            case 2: Versions(body,e,item);break;
            case 3: Permissions(body,e,item);break;
        }
    }
    static Control Field(string name,string value)
    {
        var label=Label(name);label.Foreground=Subtle;
        return new Grid {ColumnDefinitions=new("155,*"),Children={label,At(Label(Clean(value)),1)}};
    }
}
