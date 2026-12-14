using System.Diagnostics;
using Avalonia.Styling;
using System.Security.Cryptography;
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
    readonly Catalog catalog;
    readonly CancellationTokenSource lifetime = new();
    readonly TextBlock section = Label("",19,true);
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
        catalog = new Catalog(host.StateDirectory, host.OfflineDirectory, host.HostVersion);
        favoritesFile = Path.Combine(host.StateDirectory, "favorites.json");
        try
        {
            if (File.Exists(favoritesFile)) favorites.UnionWith(JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(favoritesFile)) ?? []);
            items = catalog.Load();
        }
        catch (Exception e) { status.Text = e.Message; }
        Height = 740;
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
            if (await host.ManageAsync(this, "install")) { selected = 3; Render(); }
        });
        var title = new Grid { ColumnDefinitions = new("*,Auto"), Margin = new Thickness(23,15) };
        search.Width=264; search.Height=32;
        search.CornerRadius=new CornerRadius(7);
        search.Padding=new Thickness(12,7);
        title.Children.Add(Row(host.Icon("GridViewSmall",22), Label(Title,20,true)));
        title.Children.Add(At(Row(search,refresh,install),1));
        shell.Children.Add(new Border { Child=title, Background=Brush("SurfaceBrush","#FFFFFF"),
            BorderThickness=new Thickness(0,0,0,1),BorderBrush=Ink("#298090A7") });
        var body = new Grid { ColumnDefinitions = new("166,*") };
        sidebar.Margin = new Thickness(12,20,12,12);
        body.Children.Add(new Border { Child=new ScrollViewer { Content=sidebar }, Background=Brush("SurfaceBrush","#FFFFFF"),
            BorderBrush=Ink("#268090A7"), BorderThickness=new Thickness(0,0,1,0) });
        list.Margin = new Thickness(0,0,12,6);
        var workspace=new Grid { RowDefinitions=new("Auto,*"),Margin=new Thickness(22,19,10,0) };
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
        footer.Children.Add(status);
        footer.Children.Add(At(ActionButton(T("关闭","Close","Fermer","Закрыть"), () => { Close(); return Task.CompletedTask; }),1));
        shell.Children.Add(At(new Border { Child=footer, Background=Brush("SurfaceBrush","#FFFFFF"),
            BorderBrush=Ink("#268090A7"),BorderThickness=new Thickness(0,1,0,0) },0,2));
        shell.Background=Ink("#F4F7FB");
        footer.Margin=new Thickness(22,9);
        status.Foreground=Ink("#556780");
        status.FontSize=12;
        Content = shell;
        Closed += (_,_) => lifetime.Cancel();
        Render();
    }

    static string Author(Listing item) => item.Official ? "春花的旺财" :
        !string.IsNullOrWhiteSpace(item.Author) ? item.Author : new Uri(item.Repository).Segments[1].TrimEnd('/');

    void Render()
    {
        var installed = host.Installed().ToDictionary(p => p.Id);
        var names = new[] { T("发现","Discover","Découvrir","Обзор"), T("官方","Official","Officiel","Официальные"),
            T("社区","Community","Communauté","Сообщество"), T("已安装","Installed","Installées","Установлено"),
            T("可更新","Updates","Mises à jour","Обновления"), T("我的收藏","Favorites","Favoris","Избранное") };
        section.Text=selected==0?T("发现扩展","Discover extensions","Découvrir les extensions","Обзор расширений"):names[selected];
        sidebar.Children.Clear();
        string[] glyphs=["GridViewSmall","Tag","GroupObject","Stack","History","FavoriteStar"];
        for (var i=0; i<names.Length; i++)
        {
            var page=i;
            var button = ActionButton(names[i], () => { selected=page; Render(); return Task.CompletedTask; });
            button.Content=Row(host.Icon(glyphs[page],15), Label(names[i],13,selected==page));
            button.Padding=new Thickness(13,9);
            button.Background=Ink("#E6F0FF");
            button.BorderBrush=Brushes.Transparent;
            button.Foreground=Ink(selected==page?"#105CB9":"#40536D");
            if(selected!=page) { button.Background=Brushes.Transparent; button.BorderBrush=Brushes.Transparent; }
            button.HorizontalAlignment=HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment=HorizontalAlignment.Left;
            if (page == 3) sidebar.Children.Add(new Border {Height=1,Background=Ink("#258090A7"),Margin=new Thickness(10,10)});
            sidebar.Children.Add(button);
        }
        list.Children.Clear();
        scroll.Offset = default;
        var ids = items.Select(p=>p.Id).Concat(installed.Keys).Distinct().ToList();
        var listings = items.ToDictionary(p=>p.Id);
        var query = search.Text?.Trim() ?? "";
        var visible=0;
        foreach (var id in ids)
        {
            var item = listings.GetValueOrDefault(id);
            var local = installed.GetValueOrDefault(id);
            var newer = item != null && local != null && Version.TryParse(local.Version,out var current) && Version.Parse(item.Version)>current;
            if (!(selected switch { 1 => item?.Official == true, 2 => item?.Official == false, 3 => local!=null,
                4 => newer && catalog.Compatible(item!), 5 => favorites.Contains(id), _ => item!=null })) continue;
            if (!documents.TryGetValue(id,out var doc) && item!=null)
                documents[id]=doc=Readme.Parse(item);
            var name = doc?.Title ?? local!.Name;
            var author=item!=null ? Author(item) : local?.GetType().GetProperty("Author")?.GetValue(local) as string;
            if (!$"{name} {author} {id} {item?.Category} {doc?.Summary} {string.Join(' ',item?.Tags ?? [])}".Contains(query,StringComparison.OrdinalIgnoreCase)) continue;
            var card = new StackPanel { Spacing=14,Margin=new Thickness(19,18,19,16) };
            var heading = new Grid { ColumnDefinitions = new("*,Auto") };
            var title=new StackPanel { Spacing=5 };
            var display=Label(name,18,true);
            display.MaxLines=1;
            display.TextTrimming=TextTrimming.CharacterEllipsis;
            display.Foreground=Ink("#182F50");
            title.Children.Add(display);
            var meta = Label((item?.Official==true ? names[1]+"   ·   ":"") + (string.IsNullOrWhiteSpace(author)?"":author+"   ·   ") + "v" + (item?.Version??local!.Version),13);
            meta.Foreground=Ink("#5D718C");
            title.Children.Add(meta);
            heading.Children.Add(title);
            var fav = favorites.Contains(id);
            heading.Children.Add(At(ActionButton(fav?T("取消收藏","Remove favorite","Retirer","Убрать"):names[5],() =>
            {
                Directory.CreateDirectory(host.StateDirectory);
                var next = new HashSet<string>(favorites);
                if (!next.Add(id)) next.Remove(id);
                File.WriteAllBytes(favoritesFile+".tmp", JsonSerializer.SerializeToUtf8Bytes(next));
                File.Move(favoritesFile+".tmp", favoritesFile,true);
                favorites.Clear(); favorites.UnionWith(next); Render(); return Task.CompletedTask;
            },false,fav?"FavoriteStarFill":"FavoriteStar"),1));
            card.Children.Add(heading);
            if (item!=null && selected!=3 && selected!=4)
            {
                var desc = Label(doc!.Summary,14);
                desc.LineHeight=23; desc.MaxLines=4; desc.TextTrimming=TextTrimming.CharacterEllipsis;
                desc.Foreground=Ink("#516581");
                card.Children.Add(desc);
            }
            var actions = new WrapPanel();
            void Add(Button b)
            {
                b.Margin=new Thickness(0,2,6,2);
                b.FontSize=12;
                if (b.Foreground!=Brushes.White)
                {
                    b.Background=Brushes.Transparent;
                    b.BorderBrush=Brushes.Transparent;
                    b.Foreground=Ink("#245B94");
                }
                actions.Children.Add(b);
            }
            if (item!=null)
            {
                if (local==null || newer)
                {
                    var compatible=catalog.Compatible(item);
                    var get=ActionButton(!compatible ? T("不兼容","Incompatible","Incompatible","Несовместимо") :
                        newer?T("更新","Update","Mettre à jour","Обновить"):T("安装","Install","Installer","Установить"),
                        async () => {
                            var path=await Acquire(item);
                            if (await host.InstallAsync(this,path,id,item.Version,item.Sha256)) { selected=3; Render(); }
                        },true);
                    get.MinWidth=82;
                    get.IsEnabled=compatible;
                    Add(get);
                }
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
                Add(ActionButton(T("详情","Details","Détails","Подробнее"), () => Details(item)));
            }
            if (local!=null)
            {
                card.Children.Add(Label(names[3]+"   v"+local.Version+"   ·   "+(local.Enabled?T("已启用","Enabled","Activé","Включено"):T("已停用","Disabled","Désactivé","Отключено")),12));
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
            card.Children.Add(actions);
            list.Children.Add(Frame(card,default));
            visible++;
        }
        count.Text=visible.ToString();
        if (list.Children.Count==0) list.Children.Add(Label(T("暂无扩展","No extensions","Aucune extension","Нет расширений")));
    }

    async Task<string> Acquire(Listing item)
    {
        try { return await catalog.DownloadAsync(item,lifetime.Token); }
        catch (FileNotFoundException) when (!item.Download.Contains('/'))
        {
            var path=(await StorageProvider.OpenFilePickerAsync(new(){ Title=item.Download,AllowMultiple=false,
                FileTypeFilter=[new("GeoPreviewer"){Patterns=["*.gpplugin"]}]})).FirstOrDefault()?.TryGetLocalPath();
            if (path==null) throw new OperationCanceledException();
            using var stream=File.OpenRead(path);
            if (!Convert.ToHexString(await SHA256.HashDataAsync(stream,lifetime.Token)).Equals(item.Sha256,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("SHA-256");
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
