using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using GeoPreviewer.PluginContracts;

namespace GeoMarket;

public sealed class Market : IGeoPlugin, IExtensionMarket
{
    public void Activate(IPluginContext context) { }
    public void Dispose() { }
    public Task ShowAsync(Window owner, IMarketHost host) => Fit(new MarketWindow(host),owner).ShowDialog(owner);

    internal static Window Fit(Window window, Window owner)
    {
        window.Icon=owner.Icon;
        window.WindowStartupLocation=WindowStartupLocation.CenterOwner;
        if(owner.Screens.ScreenFromWindow(owner) is { } screen)
        {
            var w=screen.WorkingArea.Width/screen.Scaling-30;
            var h=screen.WorkingArea.Height/screen.Scaling-65;
            window.MinWidth=Math.Min(window.MinWidth,w);
            window.MinHeight=Math.Min(window.MinHeight,h);
            window.Width=Math.Min(window.Width,w);
            window.Height=Math.Min(window.Height,h);
        }
        return window;
    }
}

internal sealed partial class MarketWindow : Window
{
    readonly IMarketHost host;
    readonly Catalog catalog;
    readonly string hostApi;
    readonly CancellationTokenSource lifetime=new();
    readonly StackPanel tree=new(), shortcuts=new(), heading=new(), tabs=new() {Orientation=Orientation.Horizontal, Spacing=23};
    readonly TextBox search=new() {Height=30,MinHeight=30,FontSize=12,Padding=new Thickness(9,5,28,5)};
    readonly ScrollViewer reader=new() { Name="DocumentReader",HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
    readonly TextBlock status=Label("",11), stats=Label("",11);
    readonly Button sync;
    readonly Grid panels=new() {ColumnDefinitions=new("280,12,*"),Margin=new Thickness(12,6,12,0)};
    readonly HashSet<string> favorites=new(StringComparer.Ordinal);
    IReadOnlyList<Listing> items=[];
    bool refreshing, closed;
    int tab;
    string? selected;
    RepoDetails? details;
    CancellationTokenSource? selection, transfer;
    string? transferId;
    readonly string stateFile, favoritesFile;
    sealed record SavedWindow(double Width,double Height,double Left);

    string T(string zh, string en, string fr, string ru) => host.Language switch { "en"=>en,"fr"=>fr,"ru"=>ru,_=>zh };
    static TControl At<TControl>(TControl c,int col,int row=0) where TControl:Control
    {
        Grid.SetColumn(c,col);Grid.SetRow(c,row);return c;
    }
    static TextBlock Label(string text,double size=13,bool bold=false) => new()
    {
        Text=text,FontSize=size,FontWeight=bold?FontWeight.SemiBold:FontWeight.Normal,
        TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center
    };
    static TextBlock Single(string text,double size=13,bool bold=false)
    {
        var value=Label(text,size,bold);
        value.TextWrapping=TextWrapping.NoWrap;value.TextTrimming=TextTrimming.CharacterEllipsis;
        return value;
    }
    static StackPanel Row(params Control[] children)
    {
        var panel=new StackPanel {Orientation=Orientation.Horizontal,Spacing=8,VerticalAlignment=VerticalAlignment.Center};
        foreach(var c in children)panel.Children.Add(c);
        return panel;
    }
    static SolidColorBrush Ink(string hex)=>new(Color.Parse(hex));
    static IBrush Brush(string key,string fallback)=>
        Application.Current?.TryGetResource(key,null,out var value)==true && value is IBrush brush?brush:Ink(fallback);
    static IBrush Accent=>Brush("AccentBrush","#0063D1");
    static IBrush Subtle=>Brush("TextSecondaryBrush","#707070");
    static IBrush Line=>Brush("DividerBrush","#E5E5E5");
    static IBrush White=>Brush("SurfaceBrush","#FFFFFF");
    static Border Under(Control child)=>new(){Child=child,BorderBrush=Line,BorderThickness=new Thickness(0,0,0,1)};
    static Border Surface(Control child)=>new()
    {
        Child=new Border {Child=child,CornerRadius=new CornerRadius(10),ClipToBounds=true},
        Background=White,CornerRadius=new CornerRadius(10),
        BoxShadow=BoxShadows.Parse("0 2 8 0 #26000000")
    };
    static string Clean(string? s)=>(s??"").Replace("\u00b7","  ").Trim();
    static Button Named(Button b,string text,string? id=null)
    {
        AutomationProperties.SetName(b,text);
        if(id!=null)AutomationProperties.SetAutomationId(b,id);
        return b;
    }
    async Task Run(Func<Task> action)
    {
        if(closed)return;
        try{await action();}
        catch(OperationCanceledException){if(!closed)status.Text="";}
        catch(Exception ex){if(!closed)status.Text=Clean(ex.GetBaseException().Message);}
    }
    Button ActionButton(string text,Func<Task> action,string? icon=null,bool primary=false,bool flat=false,string? id=null)
    {
        var b=Named(new Button {Content=icon==null?text:MarketIcons.Get(icon),FontSize=13,
            HorizontalContentAlignment=HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center,
            Padding=new Thickness(12,4),Height=30,MinHeight=28},text,id);
        if(primary){b.Classes.Add("primary");b.MinWidth=78;}
        if(icon!=null)
        {
            b.Width=b.Height=32;b.Padding=default;ToolTip.SetTip(b,text);
        }
        if(flat)
        {
            b.BorderBrush=Brushes.Transparent;b.Background=Brushes.Transparent;
            if(icon==null){b.Foreground=Brush("AccentTextBrush","#005A9E");b.Padding=new Thickness(5,2);}
            b.PointerEntered+=(_,_)=>{if(b.Background==Brushes.Transparent)b.Background=Brush("SurfaceMutedBrush","#F5F5F5");};
            b.PointerExited+=(_,_)=>{if(b.Background==Brush("SurfaceMutedBrush","#F5F5F5"))b.Background=Brushes.Transparent;};
        }
        b.Click+=async (_,_)=>await Run(action);
        return b;
    }
    Button Command(string text,Action action,string? icon=null,bool flat=true,string? id=null)=>
        ActionButton(text,()=>{action();return Task.CompletedTask;},icon,flat:flat,id:id);
    static void SaveJson<TValue>(string file,TValue data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllBytes(tmp,JsonSerializer.SerializeToUtf8Bytes(data));File.Move(tmp,file,true);}
        finally{File.Delete(tmp);}
    }
    static TValue? LoadJson<TValue>(string path)
    {
        try{if(File.Exists(path)&&new FileInfo(path).Length<=1024*1024)return JsonSerializer.Deserialize<TValue>(File.ReadAllBytes(path));}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException){ }
        return default;
    }

    public MarketWindow(IMarketHost host)
    {
        this.host=host;
        hostApi=typeof(IPluginContext).Assembly.GetType("GeoPreviewer.PluginContracts.IPluginProcessHost")!=null &&
            Version.TryParse(host.HostVersion,out var hostNumber)&&hostNumber>=new Version(5,1)?"1.2":"1.1";
        catalog=new Catalog(host.StateDirectory,host.OfflineDirectory,host.HostVersion,hostApi);
        catalog.OfflineOnly=LoadJson<bool>(Path.Combine(host.StateDirectory,"offline.json"));
        sourceName=catalog.Source=="gitee"?"Gitee":"GitHub";
        stateFile=Path.Combine(host.StateDirectory,"window.json");
        favoritesFile=Path.Combine(host.StateDirectory,"favorites.json");
        favorites.UnionWith(LoadJson<string[]>(favoritesFile)??[]);
        var state=LoadJson<SavedWindow>(stateFile);
        Title=T("扩展超市","Extension store","Boutique d’extensions","Магазин расширений")+" - GeoPreviewer";
        AutomationProperties.SetAutomationId(this,"GeoMarketDialog");
        Width=Math.Clamp(state?.Width??1120,800,3840);
        Height=Math.Clamp(state?.Height??720,520,2160);
        MinWidth=800;MinHeight=520;
        Background=Brush("CanvasBrush","#F3F3F3");
        FontSize=13;
        var first=panels.ColumnDefinitions[0];
        first.MinWidth=224;first.MaxWidth=Math.Max(224,Width-510);
        first.Width=new GridLength(Math.Clamp(state?.Left??280,224,first.MaxWidth));
        SizeChanged+=(_,e)=>first.MaxWidth=Math.Max(224,e.NewSize.Width-510);
        panels.Children.Add(Surface(BuildBrowser()));
        var splitter=new GridSplitter {Width=12,Background=Brushes.Transparent,ResizeDirection=GridResizeDirection.Columns,
            ResizeBehavior=GridResizeBehavior.PreviousAndNext,HorizontalAlignment=HorizontalAlignment.Stretch};
        splitter.DoubleTapped+=(_,_)=>first.Width=new GridLength(280);
        panels.Children.Add(At(splitter,1));
        var right=new Grid {RowDefinitions=new("Auto,Auto,*")};
        right.Children.Add(heading);
        tabs.Margin=new Thickness(23,7,0,0);
        right.Children.Add(At(Under(tabs),0,1));
        right.Children.Add(At(reader,0,2));
        panels.Children.Add(At(Surface(right),2));
        sync=Command("GitHub",ShowSource,id:"CatalogStatus");sync.FontSize=11;sync.MinHeight=20;sync.Height=23;
        stats.Foreground=status.Foreground=Ink("#595959");
        status.TextTrimming=TextTrimming.CharacterEllipsis;status.TextWrapping=TextWrapping.NoWrap;
        status.PropertyChanged+=(_,e)=>{if(e.Property==TextBlock.TextProperty)ToolTip.SetTip(status,status.Text);};
        var foot=new Grid {ColumnDefinitions=new("*,Auto"),Margin=new Thickness(15,0),Height=25};
        foot.Children.Add(status);
        var version=Label("GeoPreviewer "+host.HostVersion,11);version.Foreground=stats.Foreground;
        var side=Row(sync,stats,version);side.Spacing=16;foot.Children.Add(At(side,1));
        Content=new Grid {RowDefinitions=new("*,Auto"),Children={panels,At(foot,0,1)}};
        KeyDown+=(_,e)=>{
            if(e.Key==Key.F&&e.KeyModifiers.HasFlag(KeyModifiers.Control)){search.Focus();search.SelectAll();e.Handled=true;}
            if(e.Key==Key.Escape&&search.IsFocused){search.Clear();e.Handled=true;}
        };
        Opened+=async (_,_)=>await Run(async ()=>{
            items=await Task.Run(catalog.Load);
            if(closed)return;
            Reconcile();
            if(!catalog.OfflineOnly&&!catalog.HasOfflineIndex)await RefreshCatalog(false);
        });
        Closed+=(_,_)=>{
            closed=true;
            lifetime.Cancel();StopSelection();ReleaseMedia();
            try{SaveJson(stateFile,new SavedWindow(WindowState==Avalonia.Controls.WindowState.Normal?Bounds.Width:Width,
                WindowState==Avalonia.Controls.WindowState.Normal?Bounds.Height:Height,first.ActualWidth));}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException){System.Diagnostics.Trace.TraceWarning(ex.Message);}
            lifetime.Dispose();
        };
    }
}
