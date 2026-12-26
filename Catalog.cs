using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace GeoMarket;

internal sealed record Listing(string Id, string Name, string Version, string Description, string Category,
    string Repository, bool Official, string Download, string Sha256, string MinVersion,
    string MaxVersionExclusive, string Readme, string[] Tags, string? Author = null,
    string MinApiVersion = "1.0", string[]? Requires = null, string? DetailSha256 = null,
    long? PackageBytes = null, string? Runtime = null, string[]? Permissions = null, DateTimeOffset? Published = null);

internal sealed partial class Catalog(string state, string offline, string hostVersion, string hostApi = "1.1")
{
    private sealed record RepoMeta(string Repository, int? Stars, RepoRelease[]? Other);
    private sealed record Index(int SchemaVersion, Listing[] Plugins, Listing[]? Releases = null,
        Dictionary<string,RepoMeta>? Repositories=null, DateTimeOffset? GeneratedAt=null);
    private sealed record Snapshot(bool Offline, Dictionary<string, Listing[]> Versions,
        Dictionary<string,RepoMeta> Metadata, DateTimeOffset? Generated);
    private volatile Snapshot snapshot = new(false,new(),new(),null);
    public DateTimeOffset? GeneratedAt=>snapshot.Generated;
    public DateTimeOffset? UpdatedAt {get;private set;}
    public bool HasOfflineIndex => snapshot.Offline;
    public bool OfflineOnly { get; set; }
    internal HttpClient Transport { get; init; } = Client;
    public IReadOnlyList<Listing> Versions(string id) => snapshot.Versions.GetValueOrDefault(id) ?? [];
    private string SourceFile => Path.Combine(state, "catalog-source.txt");
    public string Source
    {
        get => File.Exists(SourceFile) ? File.ReadAllText(SourceFile).Trim().ToLowerInvariant() : "github";
        set
        {
            var name = value.ToLowerInvariant();
            if (name is not ("github" or "gitee")) throw new InvalidDataException("扩展目录源无效");
            Directory.CreateDirectory(state);
            File.WriteAllText(SourceFile, name);
        }
    }
    private const int IndexLimit = 16 * 1024 * 1024;
    private const int PackageLimit = 1024 * 1024 * 1024;
    private const string GitHub = "https://raw.githubusercontent.com/SpDDoggy/GeoPreviewer-PluginRegistry/main/catalog/index.json";
    private const string Gitee = "https://gitee.com/springdoogy/GeoPreviewer-PluginRegistry/raw/main/catalog/index.json";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { AllowDuplicateProperties = false };
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = Timeout.InfiniteTimeSpan, DefaultRequestHeaders = { UserAgent = { new("GeoPreviewer-GeoMarket","1") } } };
    private string Cache => Path.Combine(state, "catalog.json");

    private static bool AllowedRedirect(Uri source, Uri target)
    {
        if (!target.IsAbsoluteUri || target.Scheme != Uri.UriSchemeHttps || !target.IsDefaultPort ||
            target.UserInfo.Length != 0 || target.Fragment.Length!=0 || source.Scheme!="https" ||
            !source.IsDefaultPort || source.UserInfo.Length!=0)
            return false;
        if (source.Host=="github.com")
            return source.AbsolutePath.Contains("/releases/download/",StringComparison.Ordinal) &&
                target.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com";
        if(source.Host!="gitee.com")return false;
        if(target.Host=="raw.giteeusercontent.com")
            return target.AbsolutePath==source.AbsolutePath &&
                (source.AbsolutePath.StartsWith("/springdoogy/GeoPreviewer-PluginRegistry/raw/main/catalog/",StringComparison.Ordinal) ||
                 Regex.IsMatch(source.AbsolutePath,@"\A/[\w-]+/GPPlugins-[\w.-]+/raw/v[0-9.]+/"));
        var release=Regex.Match(source.AbsolutePath,@"\A(/[\w-]+/[\w.-]+)/releases/download/[^/]+/([^/]+)\z");
        if(release.Success && target.Host=="gitee.com")
            return Regex.IsMatch(target.AbsolutePath,@"\A"+Regex.Escape(release.Groups[1].Value)+
                @"/attach_files/[0-9]+/download/"+Regex.Escape(release.Groups[2].Value)+@"\z");
        return target.Host=="foruda.gitee.com" &&
            (release.Success||Regex.IsMatch(source.AbsolutePath,@"\A/[\w-]+/[\w.-]+/attach_files/[0-9]+/download/[^/]+\z")) &&
            Regex.IsMatch(target.AbsolutePath,@"\A/attach_file/[0-9]+/[^/]+\z") &&
            target.Segments[^1].Equals(source.Segments[^1],StringComparison.OrdinalIgnoreCase);
    }

    public IReadOnlyList<Listing> Load()
    {
        foreach (var path in new[] { Path.Combine(offline, "index.json"), Cache })
        {
            if (!File.Exists(path)) continue;
            try
            {
                using var input = File.OpenRead(path);
                var index=Parse(input);
                UpdatedAt=File.GetLastWriteTimeUtc(path);
                return Publish(index, path != Cache);
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                // A partial copy or corrupt cache must not prevent offline startup.
            }
        }
        using var bundled = typeof(Catalog).Assembly.GetManifestResourceStream("GeoMarket.index.json")
            ?? throw new InvalidDataException("缺少内置扩展目录");
        UpdatedAt=null;
        return Publish(Parse(bundled),false);
    }

    private static Index Parse(Stream input)
    {
        if (input.Length > IndexLimit) throw new InvalidDataException("扩展目录过大");
        var index = JsonSerializer.Deserialize<Index>(input, Json);
        if (index is not { SchemaVersion: 1, Plugins: not null })
            throw new InvalidDataException("扩展目录格式无效");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in index.Plugins)
        {
            Validate(item);
            if (!ids.Add(item.Id)) throw new InvalidDataException("扩展目录 ID 重复");
        }
        // Old clients see one ID in plugins. New clients select from the complete
        // release set, including when the same cache is shared across installations.
        var versions = new HashSet<(string, Version)>();
        var repositories = index.Plugins.ToDictionary(p => p.Id, p => p.Repository);
        foreach (var item in index.Releases ?? index.Plugins)
        {
            Validate(item);
            if (!versions.Add((item.Id, Normalize(Version.Parse(item.Version)))) ||
                repositories.TryGetValue(item.Id, out var repo) && item.Repository != repo)
                throw new InvalidDataException("扩展版本重复或来源不一致");
            repositories[item.Id] = item.Repository;
        }
        foreach(var (id,meta) in index.Repositories??[])
            if (meta==null || !repositories.TryGetValue(id,out var repo) || meta.Repository!=repo ||
                meta.Stars<0 || meta.Other is {Length:>100} ||
                meta.Other?.Any(r=>r==null||!Version.TryParse(r.Version,out _))==true)
                throw new InvalidDataException("扩展仓库元数据无效");
        return index;
    }

    private Listing[] Publish(Index index,bool local)
    {
        var inline=index.Plugins.ToDictionary(p=>p.Id);
        var byId = (index.Releases ?? index.Plugins).Select(p=>
            p.Readme.Length==0 && inline.TryGetValue(p.Id,out var original) && original.Version==p.Version &&
            original.Sha256==p.Sha256 && original.Repository==p.Repository ? p with {Readme=original.Readme} : p)
            .GroupBy(p => p.Id)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(p => Normalize(Version.Parse(p.Version))).ToArray());
        var selected = byId.Values.Select(group => group.FirstOrDefault(Compatible)).OfType<Listing>().ToArray();
        snapshot = new(local, byId,index.Repositories??new(),index.GeneratedAt);
        return selected;
    }

    private static void Validate(Listing item)
    {
        if (item is null || item.Id is not { Length: <= 80 } ||
            !Regex.IsMatch(item.Id, @"\A[a-z][a-z0-9_-]*(?:\.[a-z0-9_-]+)*\z") ||
            string.IsNullOrWhiteSpace(item.Name) || string.IsNullOrWhiteSpace(item.Category) ||
            item.Description is null || item.Readme is null || item.Tags is null || Array.Exists(item.Tags, t => t is null) ||
            item.Requires is { Length: > 256 } || item.Requires?.Any(s => string.IsNullOrWhiteSpace(s) || s.Length>96)==true ||
            item.Permissions is {Length:>256} || item.Permissions?.Any(p=>string.IsNullOrWhiteSpace(p)||p.Length>96)==true ||
            item.PackageBytes is <1 or >PackageLimit ||
            item.DetailSha256!=null && (!Regex.IsMatch(item.DetailSha256,@"\A[0-9a-f]{64}\z") ||
                item.PackageBytes==null || item.Permissions==null || item.Requires==null ||
                item.Runtime is not (".NET" or ".NET + Worker" or "Worker" or "Python Worker" or "JSON")) ||
            !Regex.IsMatch(item.MinApiVersion ?? "", @"\A1\.(0|[1-9][0-9]{0,8})\z") ||
            !Version.TryParse(item.Version, out _) || !Version.TryParse(item.MinVersion, out var min) ||
            !Version.TryParse(item.MaxVersionExclusive, out var max) || Normalize(min) >= Normalize(max) ||
            !Regex.IsMatch(item.Sha256 ?? "", @"\A[0-9a-fA-F]{64}\z"))
            throw new InvalidDataException("扩展信息无效");

        var repo = Regex.Match(item.Repository ?? "",
            @"\Ahttps://(github\.com|gitee\.com)/([A-Za-z0-9_-]+)/(GPPlugins-[A-Za-z0-9._-]+)\z");
        if (!repo.Success) throw new InvalidDataException("扩展仓库地址无效");
        var owner = repo.Groups[1].Value == "github.com" ? "SpDDoggy" : "springdoogy";
        var name = repo.Groups[3].Value;
        if (item.Official != name.StartsWith("GPPlugins-official-", StringComparison.OrdinalIgnoreCase) ||
            item.Official && !owner.Equals(repo.Groups[2].Value, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("无法核验官方仓库");

        // Only a single offline filename or this repository's versioned release asset is allowed.
        var download = item.Download ?? "";
        var prefix = item.Repository + "/releases/download/v" + item.Version + "/";
        var file = download.StartsWith(prefix, StringComparison.Ordinal) ? download[prefix.Length..] : download;
        if (!Regex.IsMatch(file, @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,159}\.gpplugin\z") ||
            Regex.IsMatch(file, @"\A(?:CON|NUL|AUX|PRN|COM[1-9]|LPT[1-9])\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new InvalidDataException("扩展包下载地址无效");
    }

    private static Version Normalize(Version v) =>
        new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    public static bool Newer(Listing item, string installed) =>
        Version.TryParse(installed, out var current) &&
        Normalize(Version.Parse(item.Version)) > Normalize(current);

    public static bool AtLeast(Listing item, string installed) =>
        Version.TryParse(installed, out var current) &&
        Normalize(Version.Parse(item.Version)) >= Normalize(current);

    public bool Compatible(Listing item) =>
        Version.TryParse(hostVersion, out var host) &&
        Version.TryParse(hostApi, out var api) && Version.TryParse(item.MinApiVersion, out var required) &&
        required.Major == api.Major && required <= api && Supports(item.Requires, api) &&
        Version.TryParse(item.MinVersion, out var min) &&
        Version.TryParse(item.MaxVersionExclusive, out var max) &&
        Normalize(min) <= Normalize(host) && Normalize(host) < Normalize(max);

    public async Task<IReadOnlyList<Listing>> RefreshAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (OfflineOnly) return Load();
        var uri = Source switch
        {
            "github" => GitHub,
            "gitee" => Gitee,
            _ => throw new InvalidDataException("扩展目录源无效")
        };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        Directory.CreateDirectory(state);
        var temp = Cache + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await FetchAsync(uri, temp, IndexLimit, timeout.Token).ConfigureAwait(false);
            Index index;
            using (var input = File.OpenRead(temp)) index = Parse(input);
            index = await CheckManifestsAsync(index, timeout.Token).ConfigureAwait(false);
            var encoded = JsonSerializer.SerializeToUtf8Bytes(index, CacheJson);
            if (encoded.Length > IndexLimit) throw new InvalidDataException("扩展目录过大");
            await File.WriteAllBytesAsync(temp,encoded,timeout.Token).ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
            File.Move(temp, Cache, true);
            UpdatedAt=DateTimeOffset.UtcNow;
            return Publish(index,false);
        }
        finally { File.Delete(temp); }
    }

    public async Task<string> DownloadAsync(Listing item, CancellationToken token, IProgress<double>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        Validate(item);
        if (!Compatible(item)) throw new InvalidDataException("扩展版本与当前宿主不兼容");
        var file = Path.GetFileName(item.Download);
        var directory = Path.Combine(state, "packages", item.Sha256.ToUpperInvariant());
        var result = Path.Combine(directory, file);
        if (File.Exists(result) && await VerifyAsync(result, item, token).ConfigureAwait(false))
        {
            progress?.Report(1);
            return result;
        }

        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var local = Path.Combine(offline, file);
            if (File.Exists(local))
            {
                if ((File.GetAttributes(local) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("离线包不能是链接");
                await using var input = File.OpenRead(local);
                await CopyAsync(input, temp, PackageLimit, token, input.Length, progress).ConfigureAwait(false);
            }
            else
            {
                if (OfflineOnly || file == item.Download) throw new FileNotFoundException("未找到离线扩展包", local);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromMinutes(15));
                await FetchPackageAsync(item,temp,timeout.Token,progress).ConfigureAwait(false);
            }
            if (!await VerifyAsync(temp, item, token).ConfigureAwait(false))
                throw new InvalidDataException("扩展包校验失败");
            token.ThrowIfCancellationRequested();
            File.Move(temp, result, true);
            progress?.Report(1);
            return result;
        }
        finally { File.Delete(temp); }
    }

    internal async Task<bool> VerifyAsync(string path, Listing item, CancellationToken token)
    {
        if (!Compatible(item)) return false;
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
        await using var file = File.OpenRead(path);
        if (file.Length > PackageLimit) return false;
        var digest = await SHA256.HashDataAsync(file, token).ConfigureAwait(false);
        if (!Convert.ToHexString(digest).Equals(item.Sha256, StringComparison.OrdinalIgnoreCase)) return false;
        file.Position = 0;
        using var archive = new ZipArchive(file);
        var manifest = archive.GetEntry("plugin.json");
        if (archive.Entries.Count(entry => entry.FullName == "plugin.json") != 1) return false;
        if (manifest is null || manifest.Length > 1024 * 1024) return false;
        using var input = manifest.Open();
        using var json = await JsonDocument.ParseAsync(input, new JsonDocumentOptions { AllowDuplicateProperties = false }, token).ConfigureAwait(false);
        var root = json.RootElement;
        if (!root.TryGetProperty("apiVersion", out var api) || api.GetString() != "1") return false;
        var minimum = root.TryGetProperty("minApiVersion", out var value) ? value.GetString() : "1.0";
        if (minimum == null || !Regex.IsMatch(minimum, @"\A1\.(0|[1-9][0-9]{0,8})\z") ||
            Version.Parse(minimum) > Version.Parse(hostApi)) return false;
        var requires = root.TryGetProperty("requires", out var required)
            ? required.Deserialize<string[]>(Json) ?? [] : [];
        if (!Supports(requires, Version.Parse(hostApi))) return false;
        var panel = requires.Contains("worker.panel");
        var protocol = root.TryGetProperty("worker",out var worker) && worker.ValueKind == JsonValueKind.Object &&
            worker.TryGetProperty("protocol",out _);
        if (panel != protocol || panel && minimum != "1.2") return false;
        return root.TryGetProperty("id", out var id) && id.GetString() == item.Id &&
               root.TryGetProperty("version", out var version) && version.GetString() == item.Version;
    }

    private const int PartSize=64*1024*1024;
    private async Task FetchPackageAsync(Listing item,string temp,CancellationToken token,IProgress<double>? progress)
    {
        var mirror=Source=="gitee" && item.Official &&
            item.Repository.StartsWith("https://github.com/SpDDoggy/GPPlugins-official-",StringComparison.Ordinal);
        if(mirror)
        {
            var name=Path.GetFileName(item.Download);
            var url="https://gitee.com/springdoogy/"+(item.Id=="geo.market"
                ? "GPPlugins-official-GeoMarket/releases/download/v"
                : "GeoPreviewer-PluginRegistry/releases/download/"+item.Id+"-v")+item.Version+"/"+name;
            try
            {
                if(item.Id!="geo.market" && item.PackageBytes is long size && size>PartSize)
                {
                    await using var assembled=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,true);
                    for(int i=0;assembled.Length<size;i++)
                    {
                        var part=temp+".part";
                        int length=(int)Math.Min(PartSize,size-assembled.Length);
                        try
                        {
                            await FetchAsync(url+".part"+i.ToString("D3",System.Globalization.CultureInfo.InvariantCulture),
                                part,length,token).ConfigureAwait(false);
                            await using var input=File.OpenRead(part);
                            if(input.Length!=length)throw new InvalidDataException("镜像分卷长度不匹配");
                            await input.CopyToAsync(assembled,token).ConfigureAwait(false);
                            progress?.Report((double)assembled.Length/size);
                        }
                        finally{File.Delete(part);}
                    }
                }
                else await FetchAsync(url,temp,PackageLimit,token,progress).ConfigureAwait(false);
                return;
            }
            catch(HttpRequestException) when(!token.IsCancellationRequested)
            {
                File.Delete(temp);
            }
        }
        await FetchAsync(item.Download,temp,PackageLimit,token,progress).ConfigureAwait(false);
    }

    private async Task FetchAsync(string url, string path, int limit, CancellationToken token, IProgress<double>? progress = null)
    {
        var uri = new Uri(url);
        for (int hop = 0; hop <= 4; hop++)
        {
            using var reply = await Transport.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (reply.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or
                HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                var next = reply.Headers.Location;
                if (next is null || !AllowedRedirect(uri, next))
                    throw new InvalidDataException("扩展包重定向无效");
                uri = next;
                continue;
            }
            reply.EnsureSuccessStatusCode();
            if (reply.Content.Headers.ContentLength > limit) throw new InvalidDataException("文件过大");
            await using var input = await reply.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await CopyAsync(input, path, limit, token, reply.Content.Headers.ContentLength, progress).ConfigureAwait(false);
            return;
        }
        throw new InvalidDataException("扩展包重定向过多");
    }

    private static async Task CopyAsync(Stream input, string path, int limit, CancellationToken token,
        long? size, IProgress<double>? progress)
    {
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        byte[] buffer = new byte[81920];
        int last = 0;
        while (true)
        {
            var count = await input.ReadAsync(buffer, token).ConfigureAwait(false);
            if (count == 0) break;
            if (output.Position + count > limit) throw new InvalidDataException("文件过大");
            await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            if (progress != null && size > 0)
            {
                int percent = (int)Math.Min(99,100L*output.Position/size.Value);
                if (percent > last) progress.Report((last=percent)/100d);
            }
        }
    }
}
