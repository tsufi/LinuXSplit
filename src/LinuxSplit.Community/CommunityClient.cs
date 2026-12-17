using System.Text.Json;
using System.Text.Json.Nodes;

namespace LinuxSplit.Community;

/// <summary>Bytes received so far, and the expected total when known.</summary>
public readonly record struct TransferProgress(long Bytes, long? Total);

/// <summary>Fetches index, package and preview bytes with a hard size limit (replaceable in tests).</summary>
public interface ICommunityTransport
{
    Task<byte[]> FetchAsync(Uri uri, long maxBytes, IProgress<TransferProgress>? progress, CancellationToken cancel);
}

/// <summary>
/// Default transport: HTTPS (or loopback HTTP) without cookies or personal data, every redirect re-checked against the
/// policy; local files inside the index folder (no links). Sizes are enforced while reading, not trusted from headers.
/// </summary>
public sealed class DefaultCommunityTransport : ICommunityTransport
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(15) };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LinuXSplit-Community/1");
        return http;
    }

    public async Task<byte[]> FetchAsync(Uri uri, long maxBytes, IProgress<TransferProgress>? progress, CancellationToken cancel)
    {
        if (uri.IsFile)
        {
            var info = new FileInfo(uri.LocalPath);
            if (!info.Exists) throw new CommunityException($"File not found: {info.FullName}");
            if (info.LinkTarget is not null) throw new CommunityException("Links are not followed in local indexes.");
            if (info.Length > maxBytes) throw new CommunityException($"The file is larger than {Limit(maxBytes)}.");
            await using var file = info.OpenRead();
            return await Read(file, info.Length, maxBytes, progress, cancel);
        }
        for (int redirects = 0; ; redirects++)
        {
            if (!CommunitySource.IsAllowedRemote(uri)) throw new CommunityException($"Refusing {uri.Scheme}:// download (https only; http only on this computer).");
            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancel);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } next)
            {
                if (redirects >= 5) throw new CommunityException("Too many redirects.");
                uri = new Uri(uri, next);
                continue;
            }
            if (!response.IsSuccessStatusCode) throw new CommunityException($"The server answered {(int)response.StatusCode} {response.ReasonPhrase} for {uri}.");
            long? total = response.Content.Headers.ContentLength;
            if (total > maxBytes) throw new CommunityException($"The file is larger than {Limit(maxBytes)}.");
            await using var stream = await response.Content.ReadAsStreamAsync(cancel);
            return await Read(stream, total, maxBytes, progress, cancel);
        }
    }

    private static async Task<byte[]> Read(Stream stream, long? total, long maxBytes, IProgress<TransferProgress>? progress, CancellationToken cancel)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int n;
        while ((n = await stream.ReadAsync(chunk, cancel)) > 0)
        {
            buffer.Write(chunk, 0, n);
            if (buffer.Length > maxBytes) throw new CommunityException($"The file is larger than {Limit(maxBytes)}.");
            progress?.Report(new TransferProgress(buffer.Length, total));
        }
        return buffer.ToArray();
    }

    internal static string Limit(long bytes) => bytes >= 1 << 20 ? $"{bytes >> 20} MiB" : $"{bytes >> 10} KiB";
}

/// <summary>Result of loading an index: online, or from the offline cache (with the reason when a refresh failed).</summary>
public sealed record IndexResult(CommunitySource Source, CommunityIndex? Index, bool FromCache, DateTime? FetchedUtc, string? Error);

/// <summary>
/// Community index client: downloads indexes only when asked (<see cref="LoadAsync"/> with refresh), keeps the last
/// valid copy for offline browsing, and downloads packages and previews with exact size and SHA-256 verification.
/// Nothing is installed here (see <see cref="CommunityInstaller"/>). No account, no personal data, no telemetry.
/// </summary>
public sealed class CommunityClient(string cacheRoot, ICommunityTransport? transport = null)
{
    public const long MaxPreviewBytes = 2L << 20;
    public const int MaxPreviewSide = 4096;

    public string CacheRoot { get; } = Path.Combine(cacheRoot, "community");
    public ICommunityTransport Transport { get; } = transport ?? new DefaultCommunityTransport();

    private string SourceDir(CommunitySource s) => Path.Combine(CacheRoot, s.Key);
    private string DownloadsDir => Path.Combine(CacheRoot, "downloads");

    /// <summary>The index of a source: fetched when <paramref name="refresh"/> is set (only a valid index replaces the cache), else the cached copy.</summary>
    public async Task<IndexResult> LoadAsync(CommunitySource source, bool refresh, CancellationToken cancel = default)
    {
        string dir = SourceDir(source), indexFile = Path.Combine(dir, "index.json"), metaFile = Path.Combine(dir, "meta.json");
        string? error = null;
        if (refresh)
        {
            try
            {
                byte[] data = await Transport.FetchAsync(source.IndexUri, CommunityIndex.MaxBytes, null, cancel);
                var index = CommunityIndex.Parse(data, source);
                Directory.CreateDirectory(dir);
                var now = DateTime.UtcNow;
                AtomicWrite(indexFile, data);
                AtomicWrite(metaFile, JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["location"] = source.Location, ["fetchedUtc"] = now }));
                return new IndexResult(source, index, false, now, null);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is CommunityException or IOException or HttpRequestException or TaskCanceledException or UnauthorizedAccessException)
            {
                error = ex is CommunityException ? ex.Message : $"Could not load the index ({ex.Message}).";
            }
        }
        if (!File.Exists(indexFile))
            return new IndexResult(source, null, true, null, error ?? "Not downloaded yet. Select Refresh to download this index.");
        DateTime? fetched = null;
        try { fetched = (DateTime?)JsonNode.Parse(await File.ReadAllBytesAsync(metaFile, cancel))?["fetchedUtc"]; }
        catch (Exception ex) when (ex is IOException or JsonException or FormatException or InvalidOperationException) { }
        try { return new IndexResult(source, CommunityIndex.Parse(await File.ReadAllBytesAsync(indexFile, cancel), source), true, fetched, error); }
        catch (CommunityException ex) { return new IndexResult(source, null, true, fetched, "The cached index is unreadable: " + ex.Message); }
    }

    /// <summary>
    /// Downloads an entry's package to a temporary file (correct extension) after checking its compatibility and
    /// declared size; the file must have exactly the declared size and SHA-256, otherwise nothing is kept.
    /// The caller deletes the file (see <see cref="InstallPlan"/>).
    /// </summary>
    public async Task<string> DownloadAsync(CommunityEntry entry, IProgress<TransferProgress>? progress = null, CancellationToken cancel = default)
    {
        if (entry.IncompatibleReason is { } why) throw new CommunityException(why);
        byte[] data = await Transport.FetchAsync(entry.Download.Url, Math.Min(entry.Download.Size, CommunityCompatibility.MaxDownloadBytes(entry.Type)), progress, cancel);
        if (data.Length != entry.Download.Size)
            throw new CommunityException($"The download has {data.Length} bytes instead of the {entry.Download.Size} listed in the index. Nothing was installed.");
        if (CommunityIndex.Sha256Hex(data) != entry.Download.Sha256)
            throw new CommunityException("The download does not match the SHA-256 checksum in the index: it is damaged or was changed. Nothing was installed.");
        Directory.CreateDirectory(DownloadsDir);
        string path = Path.Combine(DownloadsDir, $"{entry.Id}-{Guid.NewGuid():N}{CommunityCompatibility.FileExtension(entry.Type)}");
        await File.WriteAllBytesAsync(path, data, cancel);
        return path;
    }

    /// <summary>
    /// A preview image (PNG only, verified size and SHA-256, at most 4096×4096, decoded by LinuXSplit's own PNG
    /// reader first). Cached by checksum; with <paramref name="allowNetwork"/> false only the cache is used.
    /// Returns null when unavailable.
    /// </summary>
    public async Task<byte[]?> PreviewAsync(CommunityFile file, bool allowNetwork, CancellationToken cancel = default)
    {
        string cached = Path.Combine(CacheRoot, "previews", file.Sha256 + ".png");
        if (File.Exists(cached))
        {
            byte[] c = await File.ReadAllBytesAsync(cached, cancel);
            if (CommunityIndex.Sha256Hex(c) == file.Sha256) return c;
        }
        if (!allowNetwork || file.Size > MaxPreviewBytes) return null;
        byte[] data = await Transport.FetchAsync(file.Url, file.Size, null, cancel);
        if (data.Length != file.Size || CommunityIndex.Sha256Hex(data) != file.Sha256) throw new CommunityException("The preview image does not match its checksum.");
        // Check the declared dimensions (IHDR, right after the signature) before decoding allocates anything.
        if (data.Length < 24 || System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16)) is 0 or > MaxPreviewSide ||
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20)) is 0 or > MaxPreviewSide)
            throw new CommunityException("The preview is not a PNG image of at most 4096×4096 pixels.");
        try
        {
            var img = LinuxSplit.Visual.RgbaImage.DecodePng(data);
            if (img.Width > MaxPreviewSide || img.Height > MaxPreviewSide) throw new CommunityException("The preview image is too large.");
        }
        catch (Exception ex) when (ex is not CommunityException and not OperationCanceledException) { throw new CommunityException("The preview is not a valid PNG image."); }
        Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
        AtomicWrite(cached, data);
        return data;
    }

    /// <summary>Removes leftover downloads (e.g. after a crash).</summary>
    public void CleanDownloads()
    {
        if (!Directory.Exists(DownloadsDir)) return;
        foreach (var f in Directory.EnumerateFiles(DownloadsDir))
            try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static void AtomicWrite(string path, byte[] data)
    {
        string temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(temp, data);
        File.Move(temp, path, overwrite: true);
    }
}
