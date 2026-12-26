using System.Diagnostics;
using Avalonia.Styling;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using GeoPreviewer.PluginContracts;

namespace GeoMarket;

public sealed class Market : IGeoPlugin, IExtensionMarket
{
    public void Activate(IPluginContext context) { }
    public void Dispose() { }
    public Task ShowAsync(Window owner, IMarketHost host) => Fit(new MarketWindow(host),owner).ShowDialog(owner);

    internal static Window Fit(Window window, Window owner)
    {
        if(owner.Screens.ScreenFromWindow(owner) is { } screen)
        {
            window.Width=Math.Min(window.Width,screen.WorkingArea.Width/screen.Scaling-40);
            window.Height=Math.Min(window.Height,screen.WorkingArea.Height/screen.Scaling-70);
        }
        return window;
    }
}

internal sealed partial class MarketWindow : Window
{
    readonly IMarketHost host;
    readonly string hostApi;
    readonly Catalog catalog;
    readonly CancellationTokenSource lifetime = new();
    readonly TextBlock section = Label("",18,true);
    readonly TextBlock count = Label("",13);
    readonly Waterfall list = new();
    readonly Dictionary<string, Readme> documents = new();
    readonly StackPanel sidebar = new() { Spacing = 6 };
    readonly TextBox search = new() { Width = 240 };
    readonly TextBlock status = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    readonly ScrollViewer scroll = new();
    readonly Grid shell = new() { RowDefinitions = new("Auto,*,Auto") };
    readonly HashSet<string> favorites = new(StringComparer.Ordinal);
    readonly string favoritesFile;
    IReadOnlyList<Listing> items = [];
    int selected;
    bool busy;
    string T(string zh, string en, string fr, string ru) => host.Language switch { "en" => en, "fr" => fr, "ru" => ru, _ => zh };
    static Control At(Control c, int column, int row = 0)
    {
        Grid.SetColumn(c, column); Grid.SetRow(c, row); return c;
    }
    static TextBlock Label(string value, double size = 13, bool bold = false) => new()
    {
        Text = value, FontSize = size, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
        VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap
    };
    static StackPanel Row(params Control[] parts)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        foreach (var part in parts) row.Children.Add(part);
        return row;
    }
    static SolidColorBrush Ink(string hex) => new(Color.Parse(hex));
    static IBrush Brush(string key, string fallback) =>
        Application.Current?.TryGetResource(key, null, out var value) == true && value is IBrush brush
            ? brush : new SolidColorBrush(Color.Parse(fallback));

    static Border Frame(Control child, Thickness padding) => new()
    {
        Child = child, Padding = padding, Background=Brush("SurfaceBrush","#FFFFFF"), CornerRadius = new CornerRadius(11),
        BorderBrush = new SolidColorBrush(Color.Parse("#308797A9")), BorderThickness = new Thickness(1)
    };
    Button ActionButton(string text, Func<Task> action, bool primary = false, string? icon = null)
    {
        var b = new Button
        {
            Content = icon == null ? text : host.Icon(icon, 17),
            Padding = new Thickness(11, 7), CornerRadius = new CornerRadius(6), MinHeight = 32,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(b, text);
        if (icon != null)
        {
            ToolTip.SetTip(b, text);
            b.Background=Brushes.Transparent;
            b.BorderBrush=Brushes.Transparent;
        }
        if (primary) { b.Background = new SolidColorBrush(Color.Parse("#116EC9")); b.Foreground = Brushes.White; }
        b.Click += async (_, _) =>
        {
            if (busy) return;
            busy = true;
            shell.IsEnabled = false;
            status.Text = text + "…";
            try { await action(); if (status.Text == text + "…") status.Text = ""; }
            catch (OperationCanceledException) { status.Text = ""; }
            catch (Exception e) { status.Text = e.GetBaseException().Message; }
            finally { busy = false; shell.IsEnabled = true; }
        };
        return b;
    }
    public MarketWindow(IMarketHost host)
    {
        this.host = host;
        Title = T("扩展超市","Extension store","Boutique d’extensions","Магазин расширений");
        AutomationProperties.SetAutomationId(this, "GeoMarketDialog");
        Width = 1120; MinWidth = 790; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        // Several pre-1.2 development builds also reported 5.1.0.
        hostApi = typeof(IPluginContext).Assembly.GetType("GeoPreviewer.PluginContracts.IPluginProcessHost") != null
            && Version.TryParse(host.HostVersion, out var version) && version >= new Version(5,1) ? "1.2" : "1.1";
        catalog = new Catalog(host.StateDirectory, host.OfflineDirectory, host.HostVersion, hostApi);
        favoritesFile = Path.Combine(host.StateDirectory, "favorites.json");
        try
        {
            if (File.Exists(favoritesFile)) favorites.UnionWith(JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(favoritesFile)) ?? []);
            items = catalog.Load();
        }
        catch (Exception e) { status.Text = e.Message; }
        Height = 616;
        search.PlaceholderText = T("搜索扩展","Search extensions","Rechercher","Поиск");
        search.TextChanged += (_, _) => Render();
        var refresh = ActionButton(T("刷新","Refresh","Actualiser","Обновить"), async () =>
        {
            items = await catalog.RefreshAsync(lifetime.Token);
            documents.Clear();
            Render();
        });
        var install = ActionButton(T("本地安装","Install file","Installer un fichier","Из файла"), async () =>
        {
            if (await host.ManageAsync(this, "install")) { selected = 3; search.Text=""; Render(); }
        });
        var title = new Grid { ColumnDefinitions = new("Auto,*,Auto"), Margin = new Thickness(22,15) };
        search.Width=double.NaN; search.Height=34;
        search.Padding=new Thickness(34,7,10,6);
        search.Background=Ink("#F5F8FC"); search.CornerRadius=new CornerRadius(7);
        search.BorderBrush=Ink("#DDE5EF");
        var field=new Grid {MaxWidth=368,Margin=new Thickness(28,0,20,0)};
        var lens=host.Icon("Search",15);
        lens.Margin=new Thickness(12,0,0,0);
        lens.HorizontalAlignment=HorizontalAlignment.Left;
        lens.VerticalAlignment=VerticalAlignment.Center;
        lens.IsHitTestVisible=false;
        field.Children.Add(search); field.Children.Add(lens);
        var brand=Label(Title,19,true); brand.Foreground=Ink("#172F4D");
        title.Children.Add(Row(host.Icon("GridViewSmall",21), brand));
        title.Children.Add(At(field,1));
        title.Children.Add(At(Row(refresh,install),2));
        shell.Children.Add(new Border { Child=title, Background=Brush("SurfaceBrush","#FFFFFF"),
            BorderThickness=new Thickness(0,0,0,1),BorderBrush=Ink("#298090A7") });
        var body = new Grid { ColumnDefinitions = new("178,*") };
        sidebar.Margin = new Thickness(12,18,12,12);
        body.Children.Add(new Border { Child=new ScrollViewer { Content=sidebar }, Background=Brush("SurfaceBrush","#FFFFFF"),
            BorderBrush=Ink("#268090A7"), BorderThickness=new Thickness(0,0,1,0) });
        list.Margin = new Thickness(0,0,12,6);
        var workspace=new Grid { RowDefinitions=new("Auto,*"),Margin=new Thickness(22,19,10,0) };
        section.Foreground=Ink("#182F50");
        var header=Row(section,new Border { Background=Ink("#E4EBF6"), CornerRadius=new CornerRadius(10),
            Padding=new Thickness(8,2),VerticalAlignment=VerticalAlignment.Center,Child=count });
        header.Margin=new Thickness(0,0,0,16);
        count.Foreground=Ink("#72849B");
        workspace.Children.Add(header);
        scroll.Content = list;
        workspace.Children.Add(At(scroll,0,1));
        body.Children.Add(At(workspace,1));
        shell.Children.Add(At(body,0,1));
        var footer = new Grid { ColumnDefinitions = new("*,Auto"), Margin = new Thickness(22,10) };
        ToolTip.SetTip(status, status.Text);
        status.PropertyChanged += (_,e) => { if (e.Property == TextBlock.TextProperty) ToolTip.SetTip(status,status.Text); };
        var versionLabel=Label($"GeoPreviewer {host.HostVersion}     ·     API {hostApi}",12);
        versionLabel.Foreground=Ink("#516581");
        var info=new Grid {ColumnDefinitions=new("Auto,*")};
        status.Margin=new Thickness(18,0,0,0);
        info.Children.Add(versionLabel);
        info.Children.Add(At(status,1));
        footer.Children.Add(info);
        footer.Children.Add(At(ActionButton(T("关闭","Close","Fermer","Закрыть"), () => { Close(); return Task.CompletedTask; }),1));
        shell.Children.Add(At(new Border { Child=footer, Background=Brush("SurfaceBrush","#FFFFFF"),
            BorderBrush=Ink("#268090A7"),BorderThickness=new Thickness(0,1,0,0) },0,2));
        shell.Background=Ink("#F6F8FC");
        footer.Margin=new Thickness(22,9);
        status.Foreground=Ink("#556780");
        status.FontSize=12;
        Content = shell;
        Closed += (_,_) => lifetime.Cancel();
        Render();
    }

    static string Author(Listing item) => item.Official ? "春花的旺财" :
        !string.IsNullOrWhiteSpace(item.Author) ? item.Author : new Uri(item.Repository).Segments[1].TrimEnd('/');

    static string? RunningVersion(string id, InstalledExtension? local)
    {
        if (id != "geo.market") return local?.Version;
        var active = typeof(Market).Assembly.GetName().Version!;
        return Version.TryParse(local?.Version,out var installed) && installed > active
            ? local.Version : active.ToString(3);
    }

    static bool UpdateAvailable(Listing item, InstalledExtension? local) =>
        RunningVersion(item.Id,local) is string version && Catalog.Newer(item,version);

    void Render()
    {
        var installed = host.Installed().ToDictionary(p => p.Id);
        var updates = items.Count(item => UpdateAvailable(item,installed.GetValueOrDefault(item.Id)));
        var names = new[] { T("发现","Discover","Découvrir","Обзор"), T("官方","Official","Officiel","Официальные"),
            T("社区","Community","Communauté","Сообщество"), T("已安装","Installed","Installées","Установлено"),
            T("可更新","Updates","Mises à jour","Обновления"), T("我的收藏","Favorites","Favoris","Избранное") };
        section.Text=selected==0?T("发现扩展","Discover extensions","Découvrir les extensions","Обзор расширений"):names[selected];
        sidebar.Children.Clear();
        string[] glyphs=["CompassNW","Tag","GroupObject","Stack","History","FavoriteStar"];
        for (var i=0; i<names.Length; i++)
        {
            var page=i;
            var button = ActionButton(names[i], () => { selected=page; Render(); return Task.CompletedTask; });
            var content=new Grid {ColumnDefinitions=new("*,Auto")};
            content.Children.Add(Row(host.Icon(glyphs[page],16), Label(names[i],13,selected==page)));
            var total=page switch {3=>installed.Count,4=>updates,5=>favorites.Count,_=>0};
            if(total>0)
            {
                var badge=Label(total.ToString(),12,true);
                badge.Foreground=page==4?Brushes.White:Ink("#63748C");
                content.Children.Add(At(new Border {Child=badge,CornerRadius=new CornerRadius(8),
                    Background=page==4?Ink("#176BD0"):Brushes.Transparent,Padding=new Thickness(6,1)},1));
            }
            button.Content=content;
            button.Padding=new Thickness(12,9);
            button.Background=selected==page?Ink("#E6F0FF"):Brushes.Transparent;
            button.BorderBrush=Brushes.Transparent;
            button.Foreground=Ink(selected==page?"#105CB9":"#40536D");
            button.HorizontalAlignment=HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            if (page == 3) sidebar.Children.Add(new Border {Height=1,Background=Ink("#258090A7"),Margin=new Thickness(10,10)});
            sidebar.Children.Add(button);
        }
        list.Children.Clear();
        list.SingleColumn=selected is 3 or 4;
        scroll.Offset = default;
        var listings = items.ToDictionary(p=>p.Id);
        var query = search.Text?.Trim() ?? "";
        foreach (var id in listings.Keys.Concat(installed.Keys).Distinct())
        {
            var item = listings.GetValueOrDefault(id);
            var local = installed.GetValueOrDefault(id);
            var newer = item != null && UpdateAvailable(item,local);
            if (!(selected switch { 1 => item?.Official == true, 2 => item?.Official == false, 3 => local!=null,
                4 => newer, 5 => favorites.Contains(id), _ => item!=null })) continue;
            if (!documents.TryGetValue(id,out var doc) && item!=null)
                documents[id]=doc=Readme.Parse(item);
            var name = doc?.Title ?? local!.Name;
            var author=item!=null ? Author(item) : local?.GetType().GetProperty("Author")?.GetValue(local) as string;
            if (!$"{name} {author} {id} {item?.Category} {doc?.Summary} {string.Join(' ',item?.Tags ?? [])}".Contains(query,StringComparison.OrdinalIgnoreCase)) continue;
            list.Children.Add(Card(id,name,author,item,doc,local,newer,names));
        }
        count.Text=list.Children.Count.ToString();
        if (list.Children.Count==0)
        {
            var empty=Label(query!="" ? T("没有匹配的扩展","No results","Aucun résultat","Ничего не найдено")
                : selected==4 ? T("暂无可用更新","No updates available","Aucune mise à jour","Нет обновлений")
                : T("暂无扩展","No extensions","Aucune extension","Нет расширений"),14);
            empty.Foreground=Ink("#60748C");
            empty.HorizontalAlignment=HorizontalAlignment.Center;
            empty.VerticalAlignment=VerticalAlignment.Center;
            scroll.Content=empty;
        }
        else scroll.Content=list;
    }

    Control Card(string id,string name,string? author,Listing? item,Readme? doc,InstalledExtension? local,bool newer,string[] names)
    {
        var card = new StackPanel { Spacing=15,Margin=new Thickness(18,18,18,16) };
        var heading = new Grid { ColumnDefinitions = list.SingleColumn ? new("Auto,4*,5*,Auto") : new("Auto,*,Auto") };
        var (glyph,fill,accent)=id switch
        {
            "geo.network" => ("Relationship","#E7F1FF","#2164BA"),
            "geo.spatial" => ("MapLayers","#E0F6F1","#127E70"),
            "geo.market" => ("GridViewSmall","#F0ECFF","#7152B4"),
            "geogo.geopick" => ("ImageCrosshair","#FFF0DD","#AA5700"),
            _ => ("Shapes","#E9F1FB","#416B9E")
        };
        var symbol=host.Icon(glyph,23);
        if(symbol is Avalonia.Controls.Shapes.Path shape) shape.Fill=Ink(accent);
        heading.Children.Add(new Border {Child=symbol,Background=Ink(fill),CornerRadius=new CornerRadius(10),
            Width=44,Height=44,VerticalAlignment=VerticalAlignment.Center});
        var title=new StackPanel { Spacing=4,Margin=new Thickness(12,0,2,0) };
        var display=Label(name,17,true);
        display.MaxLines=1;
        display.TextTrimming=TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(display,name);
        display.Foreground=Ink("#182F50");
        title.Children.Add(display);
        var source=item==null?T("本地","Local","Local","Локально"):item.Official?names[1]:names[2];
        var meta = Label(string.IsNullOrWhiteSpace(author)?source:source+"   ·   "+author,12);
        meta.MaxLines=1; meta.TextTrimming=TextTrimming.CharacterEllipsis;
        meta.Foreground=Ink("#536981");
        title.Children.Add(meta);
        heading.Children.Add(At(title,1));
        var fav = favorites.Contains(id);
        var star=ActionButton(fav?T("取消收藏","Remove favorite","Retirer","Убрать"):names[5],() =>
        {
            Directory.CreateDirectory(host.StateDirectory);
            var next = new HashSet<string>(favorites);
            if (!next.Add(id)) next.Remove(id);
            File.WriteAllBytes(favoritesFile+".tmp", JsonSerializer.SerializeToUtf8Bytes(next));
            File.Move(favoritesFile+".tmp", favoritesFile,true);
            favorites.Clear(); favorites.UnionWith(next); Render(); return Task.CompletedTask;
        },false,fav?"FavoriteStarFill":"FavoriteStar");
        star.Padding=new Thickness(6);
        heading.Children.Add(At(star,list.SingleColumn?3:2));
        card.Children.Add(heading);
        if (item!=null && !list.SingleColumn)
        {
            var desc = Label(doc!.Summary,14);
            desc.LineHeight=22; desc.MinHeight=44; desc.MaxLines=3; desc.TextTrimming=TextTrimming.CharacterEllipsis;
            desc.Foreground=Ink("#40536D");
            card.Children.Add(desc);
            var tags=new WrapPanel();
            foreach(var tag in item.Tags.Where(t=>t!=name && t.Length<=12).Distinct().Take(3))
            {
                var tagLabel=Label(tag,12);tagLabel.Foreground=Ink("#526984");
                tags.Children.Add(new Border {Child=tagLabel,Padding=new Thickness(8,3),Margin=new Thickness(0,0,6,3),
                    CornerRadius=new CornerRadius(5),Background=Ink("#F0F4F9")});
            }
            if(tags.Children.Count>0) card.Children.Add(tags);
        }
        var current=RunningVersion(id,local);
        var state = local==null ? current==null ? "" : T("内置","Built in","Intégré","Встроено")
            : local.Enabled ? T("已启用","Enabled","Activé","Включено") : T("已停用","Disabled","Désactivé","Отключено");
        var version = newer ? $"v{current}  →  v{item!.Version}" : "v"+(current??item!.Version);
        var info=Label(version+(state==""?"":"    ·    "+state),12,newer);
        info.Foreground=Ink(newer?"#105CB9":local?.Enabled==true?"#137465":"#536981");
        var actions = new WrapPanel();
        void Add(Button button,bool primary=false)
        {
            button.Margin=new Thickness(0,2,5,2);
            button.FontSize=13;
            button.Padding=new Thickness(primary?16:8,6);
            if (!primary)
            {
                button.Background=Brushes.Transparent;
                button.BorderBrush=Brushes.Transparent;
                button.Foreground=Ink("#245B94");
            }
            actions.Children.Add(button);
        }
        if (item!=null)
        {
            if (current==null || newer)
                Add(ActionButton(newer?T("更新","Update","Mettre à jour","Обновить"):T("安装","Install","Installer","Установить"),
                    async () => {
                        var path=await Acquire(item);
                        if (await host.InstallAsync(this,path,id,item.Version,item.Sha256)) { selected=3; Render(); }
                    },true),true);
            Add(ActionButton(T("详情","Details","Détails","Подробнее"), () => Details(item)));
            if (current==null || Catalog.AtLeast(item,current))
                Add(ActionButton(T("下载","Download","Télécharger","Скачать"), async () =>
                {
                    var path=await Acquire(item);
                    var target=(await StorageProvider.SaveFilePickerAsync(new(){SuggestedFileName=Path.GetFileName(path),DefaultExtension="gpplugin"}))?.TryGetLocalPath();
                    if (target==null || Path.GetFullPath(target)==Path.GetFullPath(path)) return;
                    using var input=File.OpenRead(path);
                    await using var output=File.Create(target);
                    await input.CopyToAsync(output,lifetime.Token);
                    status.Text=target;
                }));
        }
        if (local!=null && selected==3)
        {
            void Manage(string text,string verb) => Add(ActionButton(text,async () =>
            {
                if (await host.ManageAsync(this,verb,id))
                {
                    Render();
                    if (local.Approved && verb is "enable" or "disable")
                        status.Text=T("待保存","Pending save","À enregistrer","Не сохранено");
                }
            }));
            if (local.Enabled) Manage(T("停用","Disable","Désactiver","Отключить"),"disable");
            else Manage(T("启用","Enable","Activer","Включить"),"enable");
            Manage(T("本地更新","Update file","Fichier local","Из файла"),"update");
            Manage(T("卸载","Uninstall","Désinstaller","Удалить"),"uninstall");
        }
        if (local!=null && selected!=3)
            Add(ActionButton(T("管理","Manage","Gérer","Управление"),() => { selected=3; search.Text=id; Render(); return Task.CompletedTask; }));
        if (list.SingleColumn)
        {
            title.Children.Add(info);
            actions.HorizontalAlignment=HorizontalAlignment.Right;
            actions.VerticalAlignment=VerticalAlignment.Center;
            heading.Children.Add(At(actions,2));
            return Frame(card,default);
        }
        card.Children.Add(new Border {Height=1,Background=Ink("#E8EDF4")});
        var bottom=new DockPanel {LastChildFill=true};
        if(!newer && local==null)
        {
            DockPanel.SetDock(info,Dock.Right);
            bottom.Children.Add(info);
        }
        else
        {
            DockPanel.SetDock(info,Dock.Top);
            info.Margin=new Thickness(0,0,0,8);
            bottom.Children.Add(info);
        }
        bottom.Children.Add(actions);
        card.Children.Add(bottom);
        return Frame(card,default);
    }

    async Task<string> Acquire(Listing item)
    {
        try { return await catalog.DownloadAsync(item,lifetime.Token); }
        catch (FileNotFoundException) when (!item.Download.Contains('/'))
        {
            var path=(await StorageProvider.OpenFilePickerAsync(new(){ Title=item.Download,AllowMultiple=false,
                FileTypeFilter=[new("GeoPreviewer"){Patterns=["*.gpplugin"]}]})).FirstOrDefault()?.TryGetLocalPath();
            if (path==null) throw new OperationCanceledException();
            if (!await catalog.VerifyAsync(path,item,lifetime.Token))
                throw new InvalidDataException("扩展包校验失败");
            return path;
        }
    }

    async Task Details(Listing item)
    {
        var doc=documents[item.Id];
        var dialog = new Window { Title=T("扩展详情","Extension details","Détails de l’extension","Об расширении"),
            Width=1060, Height=doc.Chapters.Count>0?730:420, MinWidth=680, MinHeight=380,
            WindowStartupLocation=WindowStartupLocation.CenterOwner };
        var result=Label("",12);
        var link = new Button { Content=T("项目仓库","Repository","Dépôt","Репозиторий") };
        void OpenRepo()
        {
            try { Process.Start(new ProcessStartInfo(item.Repository){UseShellExecute=true}); }
            catch(Exception e) { result.Text=e.Message; }
        }
        link.Click += (_,_) => OpenRepo();
        var bar=Row(link);
        var uri=new Uri(item.Repository);
        if (uri.Host=="github.com")
        {
            var gh=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"GitHub CLI","gh.exe");
            var star = new Button { Content=File.Exists(gh)?"GitHub Star":"GitHub Star ↗" };
            star.Click += async (_,_) =>
            {
                if (!File.Exists(gh)) { OpenRepo(); return; }
                star.IsEnabled=false;
                try
                {
                    var confirm=new Window { Title="GitHub Star",Width=470,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner };
                    var ok=new Button {Content="Star"};
                    ok.Click+=(_,_)=>confirm.Close(true);
                    confirm.Content=new StackPanel { Spacing=16,Margin=new Thickness(22), Children={ Label(uri.AbsolutePath,15,true),ok } };
                    if(!await confirm.ShowDialog<bool>(dialog)) return;
                    var info=new ProcessStartInfo(gh){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
                        ArgumentList={"api","--hostname","github.com","--method","PUT","/user/starred"+uri.AbsolutePath}};
                    info.Environment.Remove("GH_TOKEN"); info.Environment.Remove("GITHUB_TOKEN");
                    info.Environment["GH_PROMPT_DISABLED"]="1";
                    using var proc=Process.Start(info)!;
                    var stdout=proc.StandardOutput.ReadToEndAsync();
                    var stderr=proc.StandardError.ReadToEndAsync();
                    await proc.WaitForExitAsync(lifetime.Token);
                    await Task.WhenAll(stdout,stderr);
                    if(proc.ExitCode==0) result.Text="Starred · "+item.Name;
                    else OpenRepo();
                }
                catch(Exception e) { result.Text=e.Message; }
                finally { star.IsEnabled=true; }
            };
            bar.Children.Add(star);
        }
        bar.Children.Add(result);
        dialog.Content=Document(item,doc,bar);
        await Market.Fit(dialog,this).ShowDialog(this);
    }
}
