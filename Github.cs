using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GeoMarket;

internal sealed record RepoRelease(string Version, DateTimeOffset Published, string Body);
internal sealed record RepoDetails(string Readme, string Changelog, int? Stars, DateTimeOffset? Published,
    long? Size, string Runtime, string MinApiVersion, string[] Permissions, string[] Requires,
    RepoRelease[] Releases, bool Cached, bool Compatible);

internal sealed partial class Catalog
{
    private static readonly JsonSerializerOptions CacheJson = new(Json)
    {
        Encoder = JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All),
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    // Snapshot of the API 1.1 capability IDs from GeoPreviewer 5.0.3 --plugin capabilities.
    // API 1.2 adds only worker.panel. Optional capabilities never block a release.
    private static readonly HashSet<string> Capabilities = new("""
        command.basemap.get command.basemap.list command.basemap.set command.data.convert command.data.edit
        command.data.quality command.events.read command.export.kml command.geometry.intersects command.geometry.measure
        command.geometry.query command.geometry.source command.geometry.transform command.geometry.transformBatch command.label.manage
        command.layer.manage command.layer.opacity command.layer.schema command.layer.styleAnalyze command.layer.styleApply
        command.layer.stylePatch command.layer.stylePreview command.layer.styleRead command.layer.styleRestore command.layer.styleSchema
        command.layer.symbology command.layer.visibility command.layout.create command.layout.inspect command.layout.open
        command.layout.save command.map.basemap command.map.cartography command.map.crs command.map.interaction
        command.map.pan command.map.scale command.map.zoom command.map.zoomSelection command.plugin.manage
        command.raster.calculate command.raster.statistics command.selection.set command.selection.sql command.table.analyze
        command.table.open command.table.query command.table.summary command.viewport.get command.viewport.set
        command.viewport.zoom command.workspace.manage control.button control.chart control.checkbox
        control.colorPicker control.colorRampPicker control.crsPicker control.dataGrid control.dateTimePicker
        control.dialog control.editableGrid control.fieldPicker control.filePicker control.folderPicker
        control.group control.label control.layerPicker control.mapOverlay control.multiSelect
        control.number control.progress control.select control.slider control.sqlEditor
        control.symbolPicker control.tabs control.text control.treeView control.value
        controls.fallback data.consume data.functions data.intercept data.provide
        data.write events.publish events.subscribe map.animate map.canvas
        map.customBasemap map.draw map.labels map.pick map.renderer
        map.temporary map.tool marketplace.dialog mcp.tools panel.icons
        panel.presentation provider.document provider.document.frames provider.document.wmts runtime.background
        runtime.logging runtime.metrics runtime.schedule services.call services.provide
        shared.read shared.write toolbox.extensions toolbox.help toolbox.optional-layers
        toolbox.v1 ui.bottomPanel ui.contextMenu ui.drop ui.settings
        ui.shortcut ui.statusBar ui.toolbar ui.window worker.python
        worker.v1
        """.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

    private static bool Supports(string[]? required, Version api) =>
        required == null || required.All(name => name == "worker.panel"
            ? api >= new Version(1,2) : Capabilities.Contains(name));

    private sealed record Manifest(string Id, string Version, string ApiVersion, string? MinApiVersion,
        string[]? Permissions, string[]? Requires, string? Managed, string? Script, JsonElement Worker)
    {
        public string Minimum => MinApiVersion ?? "1.0";
        public string Runtime => Managed != null ? Worker.ValueKind == JsonValueKind.Object ? ".NET + Worker" : ".NET" :
            Script != null || Permissions?.Contains("script.run")==true ? "Python Worker" :
            Worker.ValueKind == JsonValueKind.Object ? "Worker" : "JSON";
        public bool Matches(Listing item)
        {
            bool panel = Requires?.Contains("worker.panel")==true;
            bool protocol = Worker.ValueKind == JsonValueKind.Object && Worker.TryGetProperty("protocol",out _);
            return Id == item.Id && Version == item.Version && ApiVersion == "1" &&
                Minimum is "1.0" or "1.1" or "1.2" && System.Version.Parse(Minimum) >= System.Version.Parse(item.MinApiVersion) &&
                Requires is not { Length: > 256 } && Requires?.Any(string.IsNullOrWhiteSpace)!=true &&
                Permissions is not { Length: > 256 } && Permissions?.Any(string.IsNullOrWhiteSpace)!=true &&
                protocol == panel && (!panel || Minimum == "1.2");
        }
    }

    private sealed record Repo([property:JsonPropertyName("stargazers_count")] int? Stars);
    private sealed record Asset(string Name, long Size, string? Digest, [property:JsonPropertyName("browser_download_url")] string Url);
    private sealed record Release([property:JsonPropertyName("tag_name")] string Tag,
        [property:JsonPropertyName("published_at")] DateTimeOffset? Published, string? Body,
        bool Draft, bool Prerelease, Asset[]? Assets);

    private static string Raw(Listing item) => item.Repository.StartsWith("https://github.com/",StringComparison.Ordinal)
        ? "https://raw.githubusercontent.com/"+item.Repository["https://github.com/".Length..]+"/v"+item.Version+"/"
        : item.Repository+"/raw/v"+item.Version+"/";

    // The registry pins the download, digest and host range. Tag metadata may
    // narrow eligibility but cannot introduce another downloadable release.
    private async Task<Index> CheckManifestsAsync(Index index,CancellationToken token)
    {
        var source = index.Releases ?? index.Plugins;
        var projected = new Listing?[source.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0,source.Length),
            new ParallelOptions { MaxDegreeOfParallelism = 5, CancellationToken = token }, async (i, ct) =>
        {
            var item = source[i];
            if (!item.Download.Contains('/') || !item.Repository.StartsWith("https://github.com/",StringComparison.Ordinal))
            {
                projected[i] = item;
                return;
            }
            var data = await ManifestAsync(item,false,ct).ConfigureAwait(false);
            if (data.Value is { } m && m.Matches(item))
                projected[i] = item with { MinApiVersion=m.Minimum, Requires=m.Requires??item.Requires };
        }).ConfigureAwait(false);
        var rows = projected.OfType<Listing>().ToArray();
        if (rows.Length == 0 && source.Length > 0) throw new InvalidDataException("无法核对扩展清单");
        // Cache is shared with GeoMarket 1.0.1. Its plugins array must contain
        // only safe 5.0.3 releases, even after a 5.1 refresh.
        var v503 = new Version(5,0,3,0);
        var legacy = rows.Where(r => Normalize(Version.Parse(r.MinVersion))<=v503 &&
            Normalize(Version.Parse(r.MaxVersionExclusive))>v503 && Version.Parse(r.MinApiVersion)<=new Version(1,1)
            && Supports(r.Requires,new Version(1,1))).GroupBy(p=>p.Id)
            .Select(g=>g.MaxBy(x=>Normalize(Version.Parse(x.Version)))!).ToArray();
        return new Index(1,legacy,rows);
    }

    private Task<Result<Manifest>> ManifestAsync(Listing item,bool cacheOnly,CancellationToken token) =>
        ReadAsync(Raw(item)+"plugin.json",1024*1024,Decode<Manifest>,cacheOnly,false,token,item.Sha256);

    public async Task<RepoDetails> DetailsAsync(Listing item, CancellationToken token, bool refresh=false)
    {
        token.ThrowIfCancellationRequested();
        Validate(item);
        var cacheOnly = OfflineOnly || HasOfflineIndex;
        var raw = Raw(item);
        var manifest = ManifestAsync(item,cacheOnly,token);
        var readme = ReadAsync(raw+"README.md",524288,Text,cacheOnly,refresh,token);
        var changelog = ReadAsync(raw+"CHANGELOG.md",524288,Text,cacheOnly,refresh,token);
        var github = item.Repository.StartsWith("https://github.com/",StringComparison.Ordinal);
        var api = "https://api.github.com/repos/"+new Uri(item.Repository).AbsolutePath.TrimStart('/');
        var info = github ? ReadAsync(api,1048576,Decode<Repo>,cacheOnly,refresh,token)
            : Task.FromResult(new Result<Repo>(null,true));
        var releases = github ? ReadAsync(api+"/releases?per_page=100",4194304,Decode<Release[]>,cacheOnly,refresh,token)
            : Task.FromResult(new Result<Release[]>(null,true));
        await Task.WhenAll(manifest,readme,changelog,info,releases).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var m=manifest.Result.Value;
        var stable=(releases.Result.Value??[]).Where(r=>r is { Draft:false,Prerelease:false,Published:not null,Tag:not null }
            && r.Tag.StartsWith('v') && Version.TryParse(r.Tag[1..],out _)).ToArray();
        var current=stable.FirstOrDefault(r=>r.Tag=="v"+item.Version);
        var file=Path.GetFileName(item.Download);
        var asset=current?.Assets?.FirstOrDefault(a=>a!=null && a.Name==file &&
            a.Url==item.Repository+"/releases/download/v"+item.Version+"/"+file);
        var compatible=Compatible(item) && (m==null || m.Matches(item) &&
            Compatible(item with {MinApiVersion=m.Minimum,Requires=m.Requires??item.Requires})) &&
            (asset?.Digest==null || asset.Digest.Equals("sha256:"+item.Sha256,StringComparison.OrdinalIgnoreCase));
        return new RepoDetails(readme.Result.Value ?? item.Readme,changelog.Result.Value??"",info.Result.Value?.Stars,
            current?.Published,asset?.Size,m?.Runtime??"—",m?.Minimum??item.MinApiVersion,m?.Permissions??[],
            m?.Requires??item.Requires??[],stable.OrderByDescending(x=>x.Published)
                .Select(x=>new RepoRelease(x.Tag[1..],x.Published!.Value,x.Body??"")).ToArray(),
            readme.Result.Cached || manifest.Result.Cached && info.Result.Cached && releases.Result.Cached,compatible);
    }

    private static string Text(byte[] data) => new UTF8Encoding(false,true).GetString(data).TrimStart('\uFEFF').Trim();
    private static T Decode<T>(byte[] data) where T:class =>
        JsonSerializer.Deserialize<T>(Text(data),Json) ?? throw new JsonException();

    public async Task<byte[]> MediaAsync(Uri uri, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!uri.IsAbsoluteUri || uri.Scheme!=Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length!=0 ||
            !(uri.Host is "raw.githubusercontent.com" or "user-images.githubusercontent.com" or
              "private-user-images.githubusercontent.com" || uri.Host=="github.com" &&
              uri.AbsolutePath.StartsWith("/user-attachments/assets/",StringComparison.Ordinal) ||
              uri.Host=="gitee.com" && System.Text.RegularExpressions.Regex.IsMatch(uri.AbsolutePath,
              @"\A/[A-Za-z0-9_-]+/GPPlugins-[A-Za-z0-9._-]+/raw/v[0-9.]+/")))
            throw new InvalidDataException("图片来源无效");
        var bytes=await ReadAsync(uri.AbsoluteUri,16*1024*1024,Image,OfflineOnly||HasOfflineIndex,false,token)
            .ConfigureAwait(false);
        return bytes.Value ?? throw new IOException("图片不可用");
    }

    private static byte[] Image(byte[] data)
    {
        ReadOnlySpan<byte> bytes=data;
        if (bytes.StartsWith("GIF89a"u8) || bytes.StartsWith("GIF87a"u8) ||
            bytes.Length>=8 && bytes[0]==0x89 && bytes[1..].StartsWith("PNG\r\n\x1a\n"u8) ||
            bytes.Length>=3 && bytes[0]==0xff && bytes[1]==0xd8 && bytes[2]==0xff) return data;
        throw new InvalidDataException("图片格式无效");
    }

    private readonly ConcurrentDictionary<string,SemaphoreSlim> locks = new();
    private long apiResume;
    internal bool ApiLimited => DateTimeOffset.UtcNow.ToUnixTimeSeconds()<Interlocked.Read(ref apiResume);
    private readonly ConcurrentDictionary<string,DateTime> retryAfter = new();
    private sealed record Result<T>(T? Value,bool Cached) where T:class;

    private static bool Unavailable(Exception e) => e is IOException or InvalidDataException or JsonException
        or HttpRequestException or UnauthorizedAccessException or OperationCanceledException or DecoderFallbackException;

    // Store validated raw responses instead of decoded images. One in-flight
    // transfer per URL; stale bytes remain available on timeout or rate limiting.
    private async Task<Result<T>> ReadAsync<T>(string url,int max,Func<byte[],T> decode,bool cacheOnly,
        bool refresh,CancellationToken token,string pin="") where T:class
    {
        var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url+"|"+pin)));
        var path=Path.Combine(state,"repository",key);
        var gate=locks.GetOrAdd(key,_=>new SemaphoreSlim(1,1));
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var now=DateTime.UtcNow;
            T? prior=null;
            var cache=new FileInfo(path);
            if(cache.Exists && cache.Length<=max)
            {
                try { prior=decode(await File.ReadAllBytesAsync(path,token).ConfigureAwait(false)); }
                catch(Exception e) when(Unavailable(e)) { token.ThrowIfCancellationRequested(); }
            }
            var isApi=url.StartsWith("https://api.github.com/",StringComparison.Ordinal);
            if(isApi && ApiLimited)return new(prior,true);
            var ttl=isApi ? TimeSpan.FromMinutes(15) :
                TimeSpan.FromHours(12);
            if(cacheOnly || !refresh && (prior!=null && now-cache.LastWriteTimeUtc<ttl ||
                retryAfter.TryGetValue(key,out var until) && now<until))return new(prior,true);
            var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                Directory.CreateDirectory(cache.DirectoryName!);
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                await FetchAsync(url,temp,max,timeout.Token).ConfigureAwait(false);
                var fresh=decode(await File.ReadAllBytesAsync(temp,token).ConfigureAwait(false));
                token.ThrowIfCancellationRequested();
                File.Move(temp,path,true);
                retryAfter.TryRemove(key,out _);
                return new(fresh,false);
            }
            catch(Exception e) when(Unavailable(e))
            {
                token.ThrowIfCancellationRequested();
                retryAfter[key]=DateTime.UtcNow.AddMinutes(2);
                return new(prior,true);
            }
            finally { File.Delete(temp); }
        }
        finally { gate.Release(); }
    }
}
