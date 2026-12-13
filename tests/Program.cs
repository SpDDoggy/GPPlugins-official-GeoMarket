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
var root = Path.Combine(Path.GetTempPath(), "catalog-" + Guid.NewGuid().ToString("N"));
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
    var p = await catalog.DownloadAsync(item,default);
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
Console.WriteLine($"PASS {count} checks; offline packages {items[0].Version}, {items[1].Version}");
