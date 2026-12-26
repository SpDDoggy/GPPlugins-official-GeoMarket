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
    string MinApiVersion = "1.0");

internal sealed class Catalog(string state, string offline, string hostVersion, string hostApi = "1.1")
{
    private sealed record Index(int SchemaVersion, Listing[] Plugins, Listing[]? Releases = null);
    private const int IndexLimit = 16 * 1024 * 1024;
    private const int PackageLimit = 1024 * 1024 * 1024;
    private const string GitHub = "https://raw.githubusercontent.com/SpDDoggy/GeoPreviewer-PluginRegistry/main/catalog/index.json";
    private const string Gitee = "https://gitee.com/springdoogy/GeoPreviewer-PluginRegistry/raw/main/catalog/index.json";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { AllowDuplicateProperties = false };
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    private string Cache => Path.Combine(state, "catalog.json");

    private static bool AllowedRedirect(Uri source, Uri target)
    {
        if (!target.IsAbsoluteUri || target.Scheme != Uri.UriSchemeHttps || !target.IsDefaultPort ||
            target.UserInfo.Length != 0 || !source.AbsolutePath.Contains("/releases/download/", StringComparison.Ordinal))
            return false;
        return source.Host switch
        {
            "github.com" => target.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com",
            "gitee.com" => target.Host is "gitee.com" or "gitee.com.cn",
            _ => false
        };
    }

    public IReadOnlyList<Listing> Load()
    {
        foreach (var path in new[] { Path.Combine(offline, "index.json"), Cache })
        {
            if (!File.Exists(path)) continue;
            try
            {
                using var input = File.OpenRead(path);
                return Parse(input);
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                // A partial copy or corrupt cache must not prevent offline startup.
            }
        }
        using var bundled = typeof(Catalog).Assembly.GetManifestResourceStream("GeoMarket.index.json")
            ?? throw new InvalidDataException("缺少内置扩展目录");
        return Parse(bundled);
    }

    private Listing[] Parse(Stream input)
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
        var selected = new Dictionary<string, Listing>(StringComparer.Ordinal);
        var versions = new HashSet<(string, Version)>();
        var repositories = index.Plugins.ToDictionary(p => p.Id, p => p.Repository);
        foreach (var item in index.Releases ?? index.Plugins)
        {
            Validate(item);
            if (!versions.Add((item.Id, Normalize(Version.Parse(item.Version)))) ||
                repositories.TryGetValue(item.Id, out var repo) && item.Repository != repo)
                throw new InvalidDataException("扩展版本重复或来源不一致");
            repositories[item.Id] = item.Repository;
            if (Compatible(item) && (!selected.TryGetValue(item.Id, out var prior) || Newer(item, prior.Version)))
                selected[item.Id] = item;
        }
        return selected.Values.ToArray();
    }

    private static void Validate(Listing item)
    {
        if (item is null || item.Id is not { Length: <= 80 } ||
            !Regex.IsMatch(item.Id, @"\A[a-z][a-z0-9_-]*(?:\.[a-z0-9_-]+)*\z") ||
            string.IsNullOrWhiteSpace(item.Name) || string.IsNullOrWhiteSpace(item.Category) ||
            item.Description is null || item.Readme is null || item.Tags is null || Array.Exists(item.Tags, t => t is null) ||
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
        required.Major == api.Major && required <= api &&
        Version.TryParse(item.MinVersion, out var min) &&
        Version.TryParse(item.MaxVersionExclusive, out var max) &&
        Normalize(min) <= Normalize(host) && Normalize(host) < Normalize(max);

    public async Task<IReadOnlyList<Listing>> RefreshAsync(CancellationToken token)
    {
        var config = Path.Combine(state, "catalog-source.txt");
        var source = File.Exists(config) ? (await File.ReadAllTextAsync(config, token).ConfigureAwait(false)).Trim() : "github";
        var uri = source.ToLowerInvariant() switch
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
            Listing[] entries;
            using (var input = File.OpenRead(temp)) entries = Parse(input);
            timeout.Token.ThrowIfCancellationRequested();
            File.Move(temp, Cache, true);
            return entries;
        }
        finally { File.Delete(temp); }
    }

    public async Task<string> DownloadAsync(Listing item, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Validate(item);
        if (!Compatible(item)) throw new InvalidDataException("扩展版本与当前宿主不兼容");
        var file = Path.GetFileName(item.Download);
        var directory = Path.Combine(state, "packages", item.Sha256.ToUpperInvariant());
        var result = Path.Combine(directory, file);
        if (File.Exists(result) && await VerifyAsync(result, item, token).ConfigureAwait(false)) return result;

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
                await CopyAsync(input, temp, PackageLimit, token).ConfigureAwait(false);
            }
            else
            {
                if (file == item.Download) throw new FileNotFoundException("未找到离线扩展包", local);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromMinutes(15));
                await FetchAsync(item.Download, temp, PackageLimit, timeout.Token).ConfigureAwait(false);
            }
            if (!await VerifyAsync(temp, item, token).ConfigureAwait(false))
                throw new InvalidDataException("扩展包校验失败");
            token.ThrowIfCancellationRequested();
            File.Move(temp, result, true);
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
        var panel = root.TryGetProperty("requires", out var required) && required.ValueKind == JsonValueKind.Array &&
            required.EnumerateArray().Any(cap => cap.GetString() == "worker.panel");
        var protocol = root.TryGetProperty("worker",out var worker) && worker.ValueKind == JsonValueKind.Object &&
            worker.TryGetProperty("protocol",out _);
        if (panel != protocol || panel && minimum != "1.2") return false;
        return root.TryGetProperty("id", out var id) && id.GetString() == item.Id &&
               root.TryGetProperty("version", out var version) && version.GetString() == item.Version;
    }

    private static async Task FetchAsync(string url, string path, int limit, CancellationToken token)
    {
        var uri = new Uri(url);
        for (int hop = 0; hop <= 4; hop++)
        {
            using var reply = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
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
            await CopyAsync(input, path, limit, token).ConfigureAwait(false);
            return;
        }
        throw new InvalidDataException("扩展包重定向过多");
    }

    private static async Task CopyAsync(Stream input, string path, int limit, CancellationToken token)
    {
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        byte[] buffer = new byte[81920];
        while (true)
        {
            var count = await input.ReadAsync(buffer, token).ConfigureAwait(false);
            if (count == 0) break;
            if (output.Position + count > limit) throw new InvalidDataException("文件过大");
            await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
        }
    }
}
