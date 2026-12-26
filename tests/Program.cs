using GeoMarket;
using System.Security.Cryptography;
using System.Text.Json;
using System.IO.Compression;
using System.Text;
int count = 0;
void Check(bool ok)
{
    if(!ok) throw new Exception("Failed check " + count);
    count++;
}
async Task Throws<T>(Func<Task> task) where T : Exception
{
    try {await task();}
    catch(T) {count++;return;}
    throw new Exception("Missing " + typeof(T).Name + " #" + count);
}
using var workspace = new TestDirectory();
var root = workspace.Root;
var state = Directory.CreateDirectory(Path.Combine(root,"state")).FullName;
var source = Directory.CreateDirectory(Path.Combine(root,"source")).FullName;
var catalog = new Catalog(state, source, "5.0.0");
var items = catalog.Load();
Check(items.Count == 2);
var n = items[0];
var parsed = Readme.Parse(n with { Name="fallback", Description="fallback",
    Readme="# GeoPreviewer Demo v1.0.1\n[Docs](docs/)\n\n**A short summary**\n## Example\n```sh\n# command\n```" });
Check(parsed.Title=="Demo" && parsed.Summary=="A short summary");
Check(parsed.Chapters.Single().Lines.Contains("# command"));
Check(Readme.Parse(n with { Readme="" }).Title==n.Name);
Check(items.All(i=>Readme.Parse(i).Summary==i.Description));
Check(catalog.Compatible(n));
Check(new Catalog(state, source,"5.0").Compatible(n));
Check(!new Catalog(state, source,"4.9.9").Compatible(n));
Check(!new Catalog(state, source,"6.0").Compatible(n));
Check(!new Catalog(state, source,"dev").Compatible(n));
string Text(params Listing[] list) => JsonSerializer.Serialize(new { schemaVersion = 1, plugins=list },JsonSerializerOptions.Web);
var cache = Path.Combine(state,"catalog.json");
File.WriteAllText(cache, Text(n with { Name = "cache" }));
Check(catalog.Load().Single().Name=="cache");
var path = Path.Combine(source,"index.json");
File.WriteAllText(path, Text(n with { Name = "offline" }));
Check(catalog.Load().Single().Name=="offline");
File.WriteAllText(path, Text(n, n));
Check(catalog.Load().Single().Name=="cache");
File.WriteAllText(cache, "{");
Check(catalog.Load().Count == 2);
await Throws<FileNotFoundException>(()=>catalog.DownloadAsync(n,default));
foreach(var invalid in new []{
    n with { Download="../bad.gpplugin" },
    n with { Download="NUL.gpplugin" },
    n with { Download=n.Repository + "/releases/download/v1.0.1/%2e%2e%2ft.gpplugin" },
    n with { Download=n.Repository + "/releases/download/v1.0.1/../t.gpplugin" },
    n with { Download=n.Repository + "/releases/download/v1.0.2/t.gpplugin" },
    n with { Download="https://example.test/test.gpplugin" },
    n with { Download=items[1].Repository + "/releases/download/v1.0.1/t.gpplugin" },
    n with { Repository="https://github.com/Fake/GPPlugins-official-NetworkAnalysis" },
    n with { Repository="https://github.com/SpDDoggy@evil.test/GPPlugins-official-NetworkAnalysis" },
    n with { Repository="https://github.com/SpDDoggy/GPPlugins-Abc" },
    n with { Sha256="bad" },
    n with { MaxVersionExclusive="4.0.0" }
}) await Throws<InvalidDataException>(()=>catalog.DownloadAsync(invalid,default));
await Throws<OperationCanceledException>(()=>catalog.DownloadAsync(n,new CancellationToken(true)));
await Throws<OperationCanceledException>(()=>catalog.RefreshAsync(new CancellationToken(true)));
File.WriteAllText(Path.Combine(state,"catalog-source.txt"), "untrusted");
await Throws<InvalidDataException>(()=>catalog.RefreshAsync(default));
Check(File.ReadAllText(cache)=="{");
File.Copy(Path.Combine(args[0],n.Download),Path.Combine(source,n.Download));
File.Copy(Path.Combine(args[0],items[1].Download),Path.Combine(source,items[1].Download));
foreach (var item in items)
{
    var progress = new ProgressLog();
    var p = await catalog.DownloadAsync(item,default,progress);
    Check(progress.Values.Count>1 && progress.Values.Last()==1 && progress.Values.SequenceEqual(progress.Values.Order()));
    Check(File.Exists(p));
    Check((await catalog.DownloadAsync(item with { Download=item.Repository+"/releases/download/v"+item.Version+"/"+item.Download },default))==p);
    Check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))).Equals(item.Sha256,StringComparison.OrdinalIgnoreCase));
    File.WriteAllText(p,"broken");
    var repaired = await catalog.DownloadAsync(item,default);
    Check(new FileInfo(repaired).Length>6);
}
await Throws<InvalidDataException>(()=>catalog.DownloadAsync(n with {Id="geo.fake"},default));
await Throws<InvalidDataException>(()=>catalog.DownloadAsync(n with {Version="2.0.0"},default));
await Throws<InvalidDataException>(()=>catalog.DownloadAsync(n with {Sha256=new string('a',64)},default));
Check(!Directory.EnumerateFiles(state,"*.tmp",SearchOption.AllDirectories).Any());
var method = typeof(Catalog).GetMethod("AllowedRedirect",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!;
bool Allowed(string source,string target) => (bool)method.Invoke(null,[new Uri(source),new Uri(target)])!;
var release = n.Repository + "/releases/download/v1.0.1/" + n.Download;
Check(Allowed(release,"https://release-assets.githubusercontent.com/file"));
const string ge="https://gitee.com/springdoogy/";
const string registryPath="GeoPreviewer-PluginRegistry/raw/main/catalog/index.json";
var rawMirror="https://raw.giteeusercontent.com/springdoogy/"+registryPath;
Check(Allowed(ge+registryPath,rawMirror));
Check(!Allowed(ge+registryPath,rawMirror+"x"));
Check(!Allowed(ge+registryPath,rawMirror.Replace(".com/",".com.evil.test/")));
var attachment=ge+"GPPlugins-official-GeoMarket/attach_files/4380213/download/GeoMarket-1.2.1.gpplugin";
var cdn="https://foruda.gitee.com/attach_file/1798310020327793379/geomarket-1.2.1.gpplugin";
Check(Allowed(ge+"GPPlugins-official-GeoMarket/releases/download/v1.2.1/GeoMarket-1.2.1.gpplugin",attachment));
Check(Allowed(attachment,cdn));
Check(!Allowed(attachment,cdn+"x"));
Check(!Allowed(attachment,cdn.Replace("foruda.","other.")));
Check(!Allowed(ge+registryPath,cdn));
var cnHandler=new GitHubHandler();
using var cnHttp=new HttpClient(cnHandler);
var china=new Catalog(Path.Combine(root,"china"),Path.Combine(root,"empty"),"5.0.3"){Transport=cnHttp,Source="gitee"};
foreach(var official in items){
    var name=official.Download;
    var original=Path.Combine(args[0],name);
    long size=new FileInfo(original).Length;
    var assetUrl=official.Repository+"/releases/download/v"+official.Version+"/"+name;
    var mirrorUrl=ge+"GeoPreviewer-PluginRegistry/releases/download/"+official.Id+"-v"+official.Version+"/"+name;
    int calls=0;
    cnHandler.Respond=uri=>{
        const int limit=64*1024*1024;
        string expected=mirrorUrl+(size>limit?".part"+calls.ToString("D3"):"");
        if(uri.AbsoluteUri!=expected)throw new Exception("Unexpected source "+uri);
        using var input=File.OpenRead(original);
        input.Position=(long)calls++*limit;
        byte[] chunk=new byte[Math.Min(size-input.Position,limit)];
        input.ReadExactly(chunk);
        return new HttpResponseMessage{Content=new ByteArrayContent(chunk)};
    };
    var full=await china.DownloadAsync(official with {Download=assetUrl,PackageBytes=size},default);
    Check(new FileInfo(full).Length==size&&calls==(size>67108864?2:1));
}
var backup=new Catalog(Path.Combine(root,"fallback"),Path.Combine(root,"empty"),"5.1.0"){Transport=cnHttp,Source="gitee"};
cnHandler.Respond=uri=>uri.Host=="gitee.com"?new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)
    :uri.AbsoluteUri==release?new HttpResponseMessage{Content=new StreamContent(File.OpenRead(Path.Combine(args[0],n.Download)))}:throw new Exception("wrong fallback");
Check(File.Exists(await backup.DownloadAsync(n with {Download=release},default)));
if(args.Contains("--gitee")){
    foreach(var h in new[]{"5.0.3","5.1.0"}){
        using var domestic=new HttpClient(new GiteeOnly()){Timeout=TimeSpan.FromMinutes(15)};
        var test=new Catalog(Path.Combine(root,"cn"+h),Path.Combine(root,"empty"),h,h=="5.0.3"?"1.1":"1.2"){Source="gitee",Transport=domestic};
        var results=await test.RefreshAsync(default);
        var m=results.Single(x=>x.Id=="geo.market");
        var info=await test.DetailsAsync(m,default);
        Check(info.Readme.Length>0&&info.Published!=null&&info.Compatible);
        var pkg=await test.DownloadAsync(m,default);
        Console.WriteLine($"Gitee {h} {results.Count} entries, GeoMarket {m.Version} {new FileInfo(pkg).Length} bytes");
        if(args.Contains("--all-mirrors"))
            foreach(var app in results.Where(x=>x.Official&&x.Id!="geo.market")){
                var pathOnDisk=await test.DownloadAsync(app,default);
                Check(new FileInfo(pathOnDisk).Length==app.PackageBytes);
                Console.WriteLine($"Gitee {h} {app.Id} {app.Version} verified {app.Sha256}");
            }
    }
}
Check(!Allowed(release,"http://release-assets.githubusercontent.com/file"));
Check(!Allowed(release,"https://release-assets.githubusercontent.com.bad.test/file"));
Check(!Allowed(release,"https://release-assets.githubusercontent.com:1234/file"));
Check(!Allowed(release,"https://evil@release-assets.githubusercontent.com/file"));
Check(!Allowed("https://gitee.com/example/raw/main/index.json","https://gitee.com.cn/file"));
var stable = new Catalog(state, source, "5.0.3", "1.1");
var preview = new Catalog(state, source, "5.1.0", "1.2");
var old = n with {Version="1.9",MaxVersionExclusive="5.1"};
var patch = old with {Version="1.10.0", MinVersion="5.0.3"};
var next = n with {Version="2.0.0", MinVersion="5.1",MinApiVersion="1.2"};
var future = next with {Version="3.0", MinVersion="5.2"};
var mislabeled = next with {Version="4.0", MinVersion="5.0",MinApiVersion="1.3"};
void Snapshot(params Listing[] history) => File.WriteAllText(path, JsonSerializer.Serialize(
    new {schemaVersion=1,plugins=new[]{patch},releases=history},JsonSerializerOptions.Web));
Snapshot(future,patch,mislabeled,next,old);
Check(stable.Load().Single().Version==patch.Version);
Check(preview.Load().Single().Version==next.Version);
Check(!Catalog.Newer(patch,"1.10"));
Check(!Catalog.Newer(patch,"2.0"));
Check(Catalog.Newer(patch,"1.9.9"));
Check(!stable.Compatible(next with {MinVersion="5.0"}));
Check(!stable.Compatible(next with {MinApiVersion="1.1"}));
Check(!new Catalog(state,source,"5.1.0","1.1").Compatible(next));
await Throws<InvalidDataException>(()=>stable.DownloadAsync(next,default));
await Throws<InvalidDataException>(()=>preview.DownloadAsync(patch,default));
File.Copy(path,cache,true);
Snapshot(next);
Check(stable.Load().Count==0); // no stale cache fallback on an empty compatible set
Snapshot();
Check(preview.Load().Count==0);
Snapshot(old, old with {Version="1.9.0"});
Check(preview.Load().Single().Version==next.Version); // malformed index falls back to valid cache
Snapshot(items[1] with {Id=n.Id});
Check(preview.Load().Single().Version==next.Version);
File.WriteAllText(path,Text(next));
Check(stable.Load().Count==0 && preview.Load().Single().Version==next.Version);
File.Delete(path);
Check(stable.Load().Single().Version==patch.Version && preview.Load().Single().Version==next.Version);

async Task<Listing> Fixture(string minimum, string[] requires)
{
    var file=Path.Combine(source,"hybrid.gpplugin");
    using (var output=File.Create(file))
    using (var zip=new ZipArchive(output,ZipArchiveMode.Create))
    using (var manifest=zip.CreateEntry("plugin.json").Open())
        JsonSerializer.Serialize(manifest, new {id=n.Id,version=n.Version,apiVersion="1",minApiVersion=minimum,requires});
    var sha=Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(file)));
    return n with {Download="hybrid.gpplugin",Sha256=sha};
}
var invalidApi=await Fixture("1.2", ["worker.panel"]);
await Throws<InvalidDataException>(()=>stable.DownloadAsync(invalidApi,default));
var hiddenPanel=await Fixture("1.0", ["worker.panel"]);
await Throws<InvalidDataException>(()=>stable.DownloadAsync(hiddenPanel,default));
var unknown=await Fixture("1.1", ["unknown.capability"]);
await Throws<InvalidDataException>(()=>preview.DownloadAsync(unknown,default));

var remote = Path.Combine(root,"remote");
Listing Tagged(string number,string min,string max,string api) => n with
{
    Version=number, MinVersion=min, MaxVersionExclusive=max, MinApiVersion=api,
    Download=n.Repository+"/releases/download/v"+number+"/Network.gpplugin"
};
var previous = Tagged("1.10","5.0.3","5.1","1.0");
var current = Tagged("2.0","5.1","6.0","1.2");
var rejected = Tagged("3.0","5.0","6.0","1.0");
var remoteIndex = JsonSerializer.Serialize(new {schemaVersion=1,plugins=new[]{previous},
    releases=new[]{rejected,current,previous}},JsonSerializerOptions.Web);
const string raw="https://raw.githubusercontent.com/SpDDoggy/GPPlugins-official-NetworkAnalysis/v";
var fake = new GitHubHandler();
fake.Respond = uri =>
{
    if (uri.AbsolutePath.EndsWith("/catalog/index.json")) return fake.Text(remoteIndex);
    if (uri.AbsolutePath.EndsWith("plugin.json"))
    {
        var version=uri.Segments[^2].Trim('/')[1..];
        return fake.Text(JsonSerializer.Serialize(new {
            id=n.Id,version, apiVersion="1",minApiVersion=version=="2.0"?"1.2":"1.0",
            permissions=new[]{"managed.run","worker.run"},managed="Extension.dll",
            requires=version=="3.0"?new[]{"future.feature"}:version=="2.0"?new[]{"worker.panel"}:Array.Empty<string>(),
            worker=version=="2.0"?new{protocol="frame/1"}:null
        }));
    }
    if(uri.AbsoluteUri==raw+"2.0/README.md")return fake.Text("# 2.0\n\n![Demo](docs/real.gif)");
    if(uri.AbsoluteUri==raw+"2.0/CHANGELOG.md")return fake.Text("# Notes\n\n## 2.0\nNew");
    if(uri.AbsoluteUri==raw+"2.0/docs/real.gif")return fake.Text("GIF89a");
    return fake.Text("bad content");
};
using var client=new HttpClient(fake);
var modern=new Catalog(remote,source,"5.1.0","1.2"){Transport=client};
var legacy=new Catalog(remote,source,"5.0.3","1.1"){Transport=client};
modern.Source="GitHub";
Check(legacy.Source=="github");
Check((await modern.RefreshAsync(default)).Single().Version=="2.0");
Check(modern.Versions(n.Id).Select(v=>v.Version).SequenceEqual(["3.0","2.0","1.10"]));
Check(modern.Versions("other").Count==0 && !modern.Compatible(modern.Versions(n.Id)[0]));
Check(!modern.HasOfflineIndex && legacy.Load().Single().Version=="1.10");
var savedIndex=JsonDocument.Parse(File.ReadAllText(Path.Combine(remote,"catalog.json")));
Check(savedIndex.RootElement.GetProperty("plugins").EnumerateArray().Single().GetProperty("version").GetString()=="1.10");
var selected=modern.Load().Single();
var details=await modern.DetailsAsync(selected,default);
Check(details.Compatible && details.Runtime==".NET + Worker"&&details.MinApiVersion=="1.2");
Check(details.Stars==null && details.Readme==selected.Readme && details.Changelog.Contains("New"));
Check(details.Releases.Length==0 && details.Published==null && details.Size==null);
Check(details.Permissions.Contains("worker.run") && details.Requires.Contains("worker.panel"));
var before=fake.Count;
Check((await modern.DetailsAsync(selected,default)).Cached && fake.Count==before);
var media=new Uri(raw+"2.0/docs/real.gif");
var shots=await Task.WhenAll(Enumerable.Range(0,5).Select(i=>modern.MediaAsync(media,default)));
Check(fake.Count==before+1 && shots.All(x=>x.SequenceEqual("GIF89a"u8.ToArray())));
await Throws<IOException>(()=>modern.MediaAsync(new Uri(raw+"2.0/docs/bad.png"),default));
foreach(var link in new[]{"file:///C:/windows/hosts","https://raw.githubusercontent.com.evil.org/file.png",
    "https://github.com/owner/repo/web.png","https://user@raw.githubusercontent.com/file","http://raw.githubusercontent.com/file"})
    await Throws<InvalidDataException>(()=>modern.MediaAsync(new Uri(link),default));
await Throws<OperationCanceledException>(()=>modern.MediaAsync(media,new CancellationToken(true)));
fake.Respond=_=>throw new HttpRequestException();
var fallback=await modern.DetailsAsync(selected,default,true);
Check(fallback.Cached && fallback.Readme==details.Readme && fallback.Stars==details.Stars);
await Throws<HttpRequestException>(()=>modern.RefreshAsync(default));
Check(modern.Load().Single().Version=="2.0");
before=fake.Count;
modern.OfflineOnly=true;
Check((await modern.MediaAsync(media,default)).Length==6 && fake.Count==before);
File.WriteAllText(path,Text(n));
Check(legacy.Load().Single().Version==n.Version && legacy.HasOfflineIndex);
var offlineDetails=await legacy.DetailsAsync(n,default);
Check(offlineDetails.Cached && offlineDetails.Readme==n.Readme && fake.Count==before);
// A normal refresh, a forced refresh and switching host versions should only
// fetch the index and previously unseen immutable shards.
var document = JsonSerializer.SerializeToUtf8Bytes(new {id=n.Id,version="2.0",repository=n.Repository,sha256=n.Sha256,
    readme="# 2.0\n\n![Map](docs/real.gif)",changelog="# Notes\n\n## 2.0\nNew",body="Published notes"});
var key=Convert.ToHexString(SHA256.HashData(document)).ToLowerInvariant();
var approved=current with { DetailSha256=key, PackageBytes=32768, Runtime=".NET + Worker",
    MinApiVersion="1.2",Requires=["worker.panel"],Permissions=["managed.run","worker.run"],
    Published=DateTimeOffset.Parse("2026-12-02T17:20:34Z"),Readme="" };
var pinnedOld=previous with {DetailSha256=new string('e',64),Requires=[],Permissions=[],Runtime="JSON",PackageBytes=500};
var manifest=JsonSerializer.Serialize(new {schemaVersion=1,plugins=new[]{pinnedOld},releases=new[]{approved,pinnedOld},
    repositories=new Dictionary<string,object>{{n.Id,new {repository=n.Repository,stars=12,
    other=new[]{new{version="2.10",published="2026-12-03T17:20:34Z"}}}}}},JsonSerializerOptions.Web);
var mirror=new GitHubHandler();
using var staticClient=new HttpClient(mirror);
var shared=Path.Combine(root,"mirror");
var store=new Catalog(shared,Path.Combine(root,"missing"),"5.1","1.2"){Transport=staticClient};
mirror.Respond=uri=>{
    if(uri.AbsolutePath.EndsWith("/catalog/index.json"))return mirror.Text(manifest);
    if(uri.AbsolutePath.EndsWith("/catalog/details/"+key+".json"))return new HttpResponseMessage{Content=new ByteArrayContent(document)};
    throw new Exception("Unexpected network request: "+uri);
};
var newest=(await store.RefreshAsync(default)).Single();
Check(mirror.Count==1&&newest.Version=="2.0");
var fetched=await store.DetailsAsync(newest,default);
Check(fetched.Compatible&&!fetched.Cached&&fetched.Stars==12&&fetched.Releases.Length==2);
Check(fetched.Readme.StartsWith("# 2.0")&&fetched.Changelog.EndsWith("New")&&fetched.Size==32768);
Check(fetched.Releases.Single(r=>r.Version=="2.0").Body=="Published notes");
Check(fetched.Permissions.Contains("worker.run")&&fetched.Runtime==".NET + Worker");
Check((await store.DetailsAsync(newest,default,true)).Cached && mirror.Count==2);
var repeated=(await store.RefreshAsync(default)).Single();
Check((await store.DetailsAsync(repeated,default)).Stars==12&&mirror.Count==3);
Check(new Catalog(shared,source+"2","5.0.3").Load().Single().Version=="1.10");
Check(!store.Compatible(approved with {Requires=["unknown.rule"]}));
Check(new Catalog(shared,source+"2","5.0.3").Load().Single().Readme==previous.Readme);
await Throws<OperationCanceledException>(()=>store.DetailsAsync(approved,new CancellationToken(true)));
var badClient=new GitHubHandler {Respond=_=>new HttpResponseMessage{Content=new ByteArrayContent("wrong"u8.ToArray())}};
using var badHttp=new HttpClient(badClient);
var corrupt=new Catalog(shared+"-bad",source,"5.1","1.2"){Transport=badHttp};
var invalidDoc=await corrupt.DetailsAsync(approved,default);
Check(invalidDoc.Readme==approved.Description && invalidDoc.Changelog=="");
Check(!Directory.EnumerateFiles(shared+"-bad","*",SearchOption.AllDirectories).Any());
Check(fake.ApiCalls==0&&mirror.ApiCalls==0&&badClient.ApiCalls==0);
if(Array.IndexOf(args,"--snapshot") is int at && at>=0)
{
    var folder=args[at+1];
    foreach(var host in new[]{"5.0.3","5.1.0"})
    {
        var simulation=new GitHubHandler();
        using var transport=new HttpClient(simulation);
        simulation.Respond=uri=>{
            var leaf=uri.AbsolutePath.Split("/catalog/").Last();
            if(!leaf.EndsWith(".json")||leaf.Contains(".."))throw new Exception("Not a static request");
            Console.WriteLine($"{host} GET {uri}");
            return new HttpResponseMessage{Content=new ByteArrayContent(File.ReadAllBytes(Path.Combine(folder,leaf)))};
        };
        var app=new Catalog(Path.Combine(root,"simulate-"+host),source+"2",host,host=="5.0.3"?"1.1":"1.2"){Transport=transport};
        var rows=await app.RefreshAsync(default);
        Check(rows.Count>0);
        foreach(var row in rows)
        {
            var meta=await app.DetailsAsync(row,default);
            Check(meta.Compatible && meta.Readme.Length>0 && meta.Size>0 && meta.Permissions.Length>0);
            Console.WriteLine($"{row.Id} v{row.Version} stars={meta.Stars} date={meta.Published:yyyy-MM-dd} README={meta.Readme.Length} permissions={meta.Permissions.Length}");
        }
        await app.RefreshAsync(default);
        Check(simulation.ApiCalls==0&&simulation.Count==rows.Count+2);
        Console.WriteLine($"{host} snapshot {rows.Count} entries, REST requests: {simulation.ApiCalls}");
    }
}

if(args.Contains("--live"))
{
    var online = new Catalog(Path.Combine(root,"public"), Path.Combine(root,"none"), "5.1.0","1.2");
    var results = await online.RefreshAsync(default);
    Check(results.Count(x=>x.Official)>=3);
    foreach(var row in results)
    {
        var live=await online.DetailsAsync(row,default);
        Console.WriteLine($"{row.Id} {row.Version} API {live.MinApiVersion} stars={live.Stars} releases={live.Releases.Length} {live.Published:yyyy-MM-dd} cached={live.Cached} readme={live.Readme.Length}");
        Check(live.Compatible && live.Readme.Length>0);
        if(row.Id=="geo.spatial")
        {
            var image=await online.MediaAsync(new Uri("https://raw.githubusercontent.com/SpDDoggy/GPPlugins-official-SpatialAnalysis/v"+row.Version+"/docs/toolbox-star.png"),default);
            var gif=await online.MediaAsync(new Uri("https://raw.githubusercontent.com/SpDDoggy/GeoPreviewer/main/assets/readme/zh-CN-map.gif"),default);
            Check(image[0]==0x89 && gif[0]=='G');
            Console.WriteLine($"PNG {image.Length} bytes, GIF {gif.Length} bytes");
        }
    }
}
Console.WriteLine($"PASS {count} checks; offline packages {items[0].Version}, {items[1].Version}");

sealed class GiteeOnly : DelegatingHandler
{
    public GiteeOnly():base(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){}
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        var uri=request.RequestUri!;
        if(uri.Host is not ("gitee.com" or "raw.giteeusercontent.com" or "foruda.gitee.com"))
            throw new InvalidOperationException("Unexpected fallback: "+uri.Host);
        Console.WriteLine(uri.Host+uri.AbsolutePath);
        return base.SendAsync(request,token);
    }
}
sealed class ProgressLog : IProgress<double>
{
    public List<double> Values {get;} = [];
    public void Report(double value)=>Values.Add(value);
}
sealed class GitHubHandler : HttpMessageHandler
{
    public int Count,ApiCalls;
    public Func<Uri,HttpResponseMessage> Respond = _=>throw new NotImplementedException();
    public HttpResponseMessage Text(string text)=>new(){ Content=new StringContent(text) };
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        Interlocked.Increment(ref Count);
        if(request.RequestUri!.Host=="api.github.com"){Interlocked.Increment(ref ApiCalls);throw new Exception("REST request");}
        return Task.FromResult(Respond(request.RequestUri!));
    }
}
sealed class TestDirectory : IDisposable
{
    public string Root { get; }=Directory.CreateTempSubdirectory("catalog-").FullName;
    public void Dispose()=>Directory.Delete(Root,true);
}
