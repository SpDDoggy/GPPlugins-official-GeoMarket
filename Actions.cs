using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Platform.Storage;

namespace GeoMarket;

internal sealed partial class MarketWindow
{
    string CancelText=>T("取消","Cancel","Annuler","Отмена");
    string DownloadText=>T("下载","Download","Télécharger","Скачать");
    double progressValue;
    bool refreshFailed;
    string sourceName="GitHub";
    string FavoriteAction(Extension e)=>favorites.Contains(e.Id)?
        T("取消收藏","Remove favorite","Retirer des favoris","Убрать из избранного"):
        T("添加到收藏","Add favorite","Ajouter aux favoris","В избранное");
    string MainAction(Extension e)=>e.CanAcquire?
        (selected==e.Id&&details?.Compatible==false?Incompatible:e.Update?UpdateLabel:InstallText):
        e.BuiltIn?BuiltInText:e.Local?.Enabled==true?DisableText:EnableText;

    Task Refresh()=>RefreshCatalog(true);
    async Task RefreshCatalog(bool explicitRefresh)
    {
        if(refreshing||closed)return;
        refreshing=true;refreshFailed=false;UpdateSource();
        try
        {
            var token=lifetime.Token;
            var next=await Task.Run(()=>catalog.RefreshAsync(token),token);
            if(closed)return;
            items=next;
            documents.Clear();
            Reconcile(reload:explicitRefresh);
        }
        catch(OperationCanceledException) when(!closed){refreshFailed=true;status.Text=T("刷新超时","Refresh timed out","Délai dépassé","Время ожидания истекло");}
        catch(Exception e){refreshFailed=true;if(!closed)status.Text=Clean(e.GetBaseException().Message);}
        finally{refreshing=false;if(!closed)UpdateSource();}
    }
    void ToggleFavorite(Extension e)
    {
        var next=new HashSet<string>(favorites);
        if(!next.Add(e.Id))next.Remove(e.Id);
        SaveJson(favoritesFile,next);
        favorites.Clear();favorites.UnionWith(next);
        RenderTree();
        if(Current is {} c)RenderHeader(c);
    }
    async Task Manage(string verb,Extension? e=null)
    {
        if(transfer!=null)return;
        if(!await host.ManageAsync(this,verb,e?.Id)||closed)return;
        if(verb=="install"){filter=0;search.Clear();expanded.Add(3);expanded.Add(2);}
        Reconcile();
        if(e?.Local?.Approved==true&&verb is "enable" or "disable")
            status.Text=T("待保存","Pending save","À enregistrer","Не сохранено");
    }
    Task Primary(Extension e)=>e.CanAcquire?Acquire(e.Item!,false):
        e.BuiltIn?Task.CompletedTask:Manage(e.Local?.Enabled==true?"disable":"enable",e);
    MenuFlyout Context(Extension e)
    {
        var menu=new MenuFlyout();
        void Add(string text,string? symbol,Func<Task> action,bool enabled=true)
        {
            var item=new MenuItem {Header=text,Icon=symbol==null?null:MarketIcons.Get(symbol,14),IsEnabled=enabled};
            item.Click+=async (_,_)=>await Run(action);
            menu.Items.Add(item);
        }
        if(e.CanAcquire)Add(MainAction(e),"Add",()=>Primary(e),transfer==null);
        if(e.Item is {} item)
        {
            if(e.Current==null||Catalog.AtLeast(item,e.Current))
                Add(DownloadText,"Download",()=>Acquire(item,true),transfer==null);
            Add(TabNames[2],"History",()=>{Select(e.Id);tab=2;RenderDetail();return Task.CompletedTask;});
        }
        Add(FavoriteAction(e),"FavoriteStar",()=>{ToggleFavorite(e);return Task.CompletedTask;});
        Add(T("复制插件 ID","Copy ID","Copier l’ID","Копировать ID"),"Copy",async ()=>{
            if(Clipboard!=null)await Clipboard.SetTextAsync(e.Id);
        });
        if(e.Item!=null)Add(T("项目仓库","Repository","Dépôt","Репозиторий"),"OpenInNewWindow",()=>{
            Open(new Uri(e.Item.Repository));return Task.CompletedTask;
        });
        if(e.Local!=null)
        {
            menu.Items.Add(new Separator());
            Add(e.Local.Enabled?DisableText:EnableText,null,()=>Manage(e.Local.Enabled?"disable":"enable",e),transfer==null);
            Add(T("本地更新","Update file","Fichier local","Из файла"),"Folder",()=>Manage("update",e),transfer==null);
            Add(T("卸载","Uninstall","Désinstaller","Удалить"),"Delete",()=>Manage("uninstall",e),transfer==null);
        }
        return menu;
    }

    async Task Acquire(Listing item,bool downloadOnly,bool rollback=false)
    {
        if(transfer!=null||closed)return;
        if(!catalog.Compatible(item)||documents.GetValueOrDefault(item.DetailSha256??item.Sha256)?.Compatible==false)
            throw new InvalidDataException(Incompatible);
        if(rollback&&!await Confirm(T("回退","Roll back","Rétablir","Откатить"),item.Name+"  v"+item.Version))return;
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var token=cancel.Token;
        transfer=cancel;transferId=item.Id;progressValue=0;
        var progress=new Progress<double>(value=>{
            if(transfer!=cancel||closed)return;
            progressValue=Math.Clamp(value,0,1);
            if(progressBar!=null)progressBar.Value=progressValue;
            status.Text=$"{item.Name}    {DownloadText}  {progressValue:P0}";
        });
        if(Current is {} before)RenderHeader(before);
        status.Text=item.Name+"   "+DownloadText+"…";
        try
        {
            string path;
            try {path=await catalog.DownloadAsync(item,token,progress);}
            catch(FileNotFoundException) when(!item.Download.Contains('/'))
            {
                token.ThrowIfCancellationRequested();
                path=(await StorageProvider.OpenFilePickerAsync(new(){Title=item.Download,AllowMultiple=false,
                    FileTypeFilter=[new("GeoPreviewer"){Patterns=["*.gpplugin"]}]})).FirstOrDefault()?.TryGetLocalPath()
                    ?? throw new OperationCanceledException();
                if(!await catalog.VerifyAsync(path,item,token))throw new InvalidDataException("Package mismatch");
            }
            token.ThrowIfCancellationRequested();
            if(!catalog.Versions(item.Id).Any(v=>v.Sha256==item.Sha256&&v.Version==item.Version&&catalog.Compatible(v))
                ||documents.GetValueOrDefault(item.DetailSha256??item.Sha256)?.Compatible==false)throw new InvalidDataException(Incompatible);
            if(downloadOnly)
            {
                var dest=(await StorageProvider.SaveFilePickerAsync(new(){SuggestedFileName=Path.GetFileName(path),
                    DefaultExtension="gpplugin"}))?.TryGetLocalPath();
                if(dest==null)return;
                if(!string.Equals(Path.GetFullPath(dest),Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase))
                {
                    var tmp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
                    try
                    {
                        using var input=File.OpenRead(path);
                        await using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,true))
                            await input.CopyToAsync(output,token);
                        File.Move(tmp,dest,true);
                    }
                    finally{File.Delete(tmp);}
                }
                status.Text=dest;
            }
            else
            {
                status.Text="";
                if(await host.InstallAsync(this,path,item.Id,item.Version,item.Sha256)&&!closed)Reconcile(item.Id);
            }
        }
        finally
        {
            transfer=null;transferId=null;
            if(!closed&&Current is {} after)RenderHeader(after);
        }
    }
    async Task<bool> Confirm(string text,string body)
    {
        var modal=new Window {Title=text,Width=405,SizeToContent=SizeToContent.Height,CanResize=false};
        var ok=Command(text,()=>modal.Close(true),flat:false);ok.Classes.Add("primary");
        var row=Row(Command(CancelText,()=>modal.Close(false),flat:false),ok);row.HorizontalAlignment=HorizontalAlignment.Right;
        modal.Content=new StackPanel {Margin=new Thickness(22),Spacing=18,Children={Label(body,14,true),row}};
        return await Market.Fit(modal,this).ShowDialog<bool>(this);
    }
    async Task Star(Listing item)
    {
        var repo=new Uri(item.Repository);
        var gh=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"GitHub CLI","gh.exe");
        if(!File.Exists(gh)){Open(repo);return;}
        if(!await Confirm("GitHub Star",repo.AbsolutePath))return;
        var info=new ProcessStartInfo(gh){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
            ArgumentList={"api","--hostname","github.com","--method","PUT","/user/starred"+repo.AbsolutePath}};
        info.Environment.Remove("GH_TOKEN");info.Environment.Remove("GITHUB_TOKEN");info.Environment["GH_PROMPT_DISABLED"]="1";
        using var proc=Process.Start(info)!;
        var stdout=proc.StandardOutput.ReadToEndAsync();
        var stderr=proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync(lifetime.Token);await Task.WhenAll(stdout,stderr);
        if(proc.ExitCode==0)status.Text="GitHub Star   "+item.Name;
        else Open(repo);
    }
    void ShowSettings()=>_=Run(async ()=>{
        var title=T("扩展超市设置","Store settings","Paramètres","Настройки");
        var dialog=new Window {Title=title,Width=420,SizeToContent=SizeToContent.Height,CanResize=false};
        var source=new ComboBox {ItemsSource=new[]{"GitHub","Gitee"},SelectedIndex=catalog.Source=="gitee"?1:0,Width=155};
        var offline=new CheckBox {Content=T("仅使用离线缓存","Offline only","Hors ligne","Только офлайн"),IsChecked=catalog.OfflineOnly};
        var save=Command(T("保存","Save","Enregistrer","Сохранить"),()=>dialog.Close(true),flat:false);
        save.Classes.Add("primary");
        var buttons=Row(Command(CancelText,()=>dialog.Close(false),flat:false),save);buttons.HorizontalAlignment=HorizontalAlignment.Right;
        dialog.Content=new StackPanel {Margin=new Thickness(20),Spacing=14,Children={
            Field("GeoPreviewer",host.HostVersion+"     API "+hostApi),
            new Grid {ColumnDefinitions=new("*,Auto"),Children={Label(T("目录源","Catalog","Source","Каталог")),At(source,1)}},offline,buttons}};
        if(!await Market.Fit(dialog,this).ShowDialog<bool>(this))return;
        catalog.Source=source.SelectedIndex==1?"gitee":"github";sourceName=source.SelectedIndex==1?"Gitee":"GitHub";
        catalog.OfflineOnly=offline.IsChecked==true;
        SaveJson(Path.Combine(host.StateDirectory,"offline.json"),catalog.OfflineOnly);
        await Refresh();
    });
    void ShowSource()
    {
        var dialog=new Window {Title=T("数据来源","Sources","Sources","Источники"),Width=498,SizeToContent=SizeToContent.Height};
        var area=new StackPanel {Margin=new Thickness(22),Spacing=14};
        area.Children.Add(Field("GeoPreviewer",host.HostVersion+"     API "+hostApi));
        area.Children.Add(Field(T("目录","Catalog","Catalogue","Каталог"),sourceName+"    "+sync.Content));
        if(catalog.GeneratedAt is {} generated)
            area.Children.Add(Field(T("目录生成","Generated","Généré","Создано"),generated.ToLocalTime().ToString("yyyy-MM-dd HH:mm")));
        if(Current?.Item is {} item)
        {
            area.Children.Add(Field(T("仓库","Repository","Dépôt","Репозиторий"),new Uri(item.Repository).AbsolutePath));
            area.Children.Add(Field(T("版本","Version","Version","Версия"),"v"+item.Version));
            area.Children.Add(Field("GP",item.MinVersion+" ≤ GP < "+item.MaxVersionExclusive));
            area.Children.Add(Field("SHA-256",item.Sha256));
        }
        var close=Command(T("关闭","Close","Fermer","Закрыть"),dialog.Close,flat:false);
        close.HorizontalAlignment=HorizontalAlignment.Right;area.Children.Add(close);
        dialog.Content=area;
        _=Market.Fit(dialog,this).ShowDialog(this);
    }
    async Task Demo()
    {
        var demo=new Window {Title=T("GeoPreviewer 实机演示","GeoPreviewer demos","Démonstration GeoPreviewer","Демо GeoPreviewer"),
            Width=1020,Height=690,MinWidth=580,MinHeight=390};
        var box=new Border {Background=White};
        var buttons=Row();var sources=new Grid {ColumnDefinitions=new("*,Auto"),Margin=new Thickness(12,8)};
        sources.Children.Add(buttons);
        var links=new[]{"map","table","catalog"};
        var names=new[]{T("地图浏览","Map","Carte","Карта"),T("属性表","Attributes","Attributs","Атрибуты"),
            T("地理数据库","Geodatabase","Géodatabase","База геоданных")};
        MediaView? media=null;
        void Play(int i)
        {
            media?.Dispose();
            var url="https://raw.githubusercontent.com/SpDDoggy/GeoPreviewer/main/assets/readme/"+(host.Language=="en"?"en":"zh-CN")+"-"+links[i]+".gif";
            box.Child=media=new MediaView(new Uri(url),names[i],catalog.MediaAsync,demo,true);
            foreach(var b in buttons.Children.OfType<Button>())b.Classes.Set("primary",b==buttons.Children[i]);
            if(sources.Children.Count==2)sources.Children.RemoveAt(1);
            sources.Children.Add(At(Link(T("GitHub 原图","GitHub image","Image GitHub","GitHub"),url,true),1));
        }
        for(int i=0;i<3;i++){var n=i;buttons.Children.Add(Command(names[i],()=>Play(n),flat:false,id:"Demo"+i));}
        demo.Content=new Grid {RowDefinitions=new("*,Auto"),Children={box,At(sources,0,1)}};
        demo.KeyDown+=(_,e)=>{if(e.Key==Key.Escape)demo.Close();};
        Play(0);
        try{await Market.Fit(demo,this).ShowDialog(this);}
        finally{media?.Dispose();}
    }
}
