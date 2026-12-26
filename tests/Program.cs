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
Check(Allowed(release.Replace("github.com","gitee.com"),"https://gitee.com.cn/file"));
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
    if(uri.AbsolutePath.EndsWith("/releases"))
    {
        object Tag(string version,bool draft=false,bool prerelease=false)=>new
        {
            tag_name="v"+version,draft,prerelease,published_at="2026-12-02T17:20:34Z",body="Notes for "+version,
            assets=new[]{new{name="Network.gpplugin",size=32768,digest="sha256:"+n.Sha256,browser_download_url=current.Download}}
        };
        return fake.Text(JsonSerializer.Serialize(new[]{Tag("2.10"),Tag("2.0"),Tag("4.1",true),Tag("4.2",false,true)}));
    }
    if(uri.Host=="api.github.com")return fake.Text("{\"stargazers_count\":12}");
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
Check(!details.Cached && details.Compatible && details.Runtime==".NET + Worker"&&details.MinApiVersion=="1.2");
Check(details.Stars==12 && details.Readme.StartsWith("# 2.0") && details.Changelog.Contains("New"));
Check(details.Releases.Length==2 && details.Published?.Year==2026 && details.Size==32768);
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
var throttled = new GitHubHandler();
int apiCalls=0;
throttled.Respond=uri=>{
    if(uri.Host!="api.github.com")return throttled.Text("# Available");
    Interlocked.Increment(ref apiCalls);
    var response=new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden);
    response.Headers.Add("X-RateLimit-Remaining","0");
    response.Headers.Add("X-RateLimit-Reset",(DateTimeOffset.UtcNow.ToUnixTimeSeconds()+120).ToString());
    return response;
};
using var limitedClient=new HttpClient(throttled);
var limited=new Catalog(remote,source,"5.1.0","1.2"){Transport=limitedClient};
await limited.DetailsAsync(selected,default,true);
var firstCalls=apiCalls;
var retried=await limited.DetailsAsync(selected,default,true);
Check(limited.ApiLimited&&firstCalls>0&&apiCalls==firstCalls);
Check(retried.Stars==12&&retried.Readme=="# Available"&&retried.Releases.Length>0);
if(args.Contains("--live"))
{
    var online = new Catalog(Path.Combine(root,"public"), Path.Combine(root,"none"), "5.1.0","1.2");
    var results = await online.RefreshAsync(default);
    Check(results.Count(x=>x.Official)>=3);
    foreach(var row in results)
    {
        var live=await online.DetailsAsync(row,default);
        Console.WriteLine($"{row.Id} {row.Version} API {live.MinApiVersion} stars={live.Stars} releases={live.Releases.Length} {live.Published:yyyy-MM-dd} cached={live.Cached} readme={live.Readme.Length}");
        Check(live.Compatible && !live.Cached && live.Readme.Length>0 && live.Releases.Any(v=>v.Version==row.Version));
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

sealed class ProgressLog : IProgress<double>
{
    public List<double> Values {get;} = [];
    public void Report(double value)=>Values.Add(value);
}
sealed class GitHubHandler : HttpMessageHandler
{
    public int Count;
    public Func<Uri,HttpResponseMessage> Respond = _=>throw new NotImplementedException();
    public HttpResponseMessage Text(string text)=>new(){ Content=new StringContent(text) };
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        Interlocked.Increment(ref Count);
        return Task.FromResult(Respond(request.RequestUri!));
    }
}
sealed class TestDirectory : IDisposable
{
    public string Root { get; }=Directory.CreateTempSubdirectory("catalog-").FullName;
    public void Dispose()=>Directory.Delete(Root,true);
}
