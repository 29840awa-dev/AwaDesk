using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDesk.Core;

namespace AwaDesk.Music;

/// <summary>
/// Downloads and caches album artwork to %LocalAppData%\AwaDesk\cache\covers\ and exposes
/// local virtual-host URLs (https://awadesk-cache.local/covers/{hash}.{ext}) so frontend
/// Canvas color extraction runs with zero CORS errors.
/// </summary>
public sealed class CoverCacheService : IDisposable
{
    public const string CacheVirtualHostName = "awadesk-cache.local";
    private const int MaxCachedCovers = 300;
    private static readonly string[] SupportedExts = { ".jpg", ".png", ".webp" };

    private readonly string _cacheRootDir;
    private readonly string _coversDir;
    private readonly HttpClient _http;
    private bool _disposed;

    public string CacheRootDirectory => _cacheRootDir;
    public string CoversDirectory => _coversDir;

    public CoverCacheService(ConfigStore configStore)
    {
        _cacheRootDir = Path.Combine(configStore.DataDirectory, "cache");
        _coversDir = Path.Combine(_cacheRootDir, "covers");
        Directory.CreateDirectory(_coversDir);

        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(6)
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
    }

    public string? TryGetCachedUrl(string? remoteUrl)
    {
        if (string.IsNullOrWhiteSpace(remoteUrl)) return null;
        string trimmed = remoteUrl.Trim();
        if (trimmed.StartsWith($"https://{CacheVirtualHostName}/", StringComparison.OrdinalIgnoreCase))
            return trimmed;

        string hash = HashUrl(trimmed);
        foreach (string ext in SupportedExts)
        {
            string path = Path.Combine(_coversDir, hash + ext);
            try
            {
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > 256)
                {
                    return BuildLocalUrl(hash + ext);
                }
            }
            catch { }
        }
        return null;
    }

    public async Task<string> EnsureCachedAsync(string? remoteUrl, CancellationToken ct = default)
    {
        if (_disposed || string.IsNullOrWhiteSpace(remoteUrl)) return "";

        string trimmed = remoteUrl.Trim();
        if (trimmed.StartsWith($"https://{CacheVirtualHostName}/", StringComparison.OrdinalIgnoreCase))
            return trimmed;

        string? existing = TryGetCachedUrl(trimmed);
        if (!string.IsNullOrEmpty(existing))
            return existing;

        string normalizedUrl = trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            ? "https://" + trimmed["http://".Length..]
            : trimmed;

        byte[]? bytes = await TryDownloadBytesAsync(normalizedUrl, ct);
        if (bytes is null && !string.Equals(normalizedUrl, trimmed, StringComparison.Ordinal))
        {
            bytes = await TryDownloadBytesAsync(trimmed, ct);
        }

        if (bytes is null || bytes.Length <= 256)
            return "";

        string? ext = DetectImageExtension(bytes);
        if (ext is null)
            return "";

        string hash = HashUrl(trimmed);
        string fileName = hash + ext;
        string targetPath = Path.Combine(_coversDir, fileName);

        try
        {
            Directory.CreateDirectory(_coversDir);
            string tmpPath = targetPath + "." + Guid.NewGuid().ToString("N")[..6] + ".tmp";
            await File.WriteAllBytesAsync(tmpPath, bytes, ct);
            File.Move(tmpPath, targetPath, overwrite: true);
            PruneIfNeeded();
            return BuildLocalUrl(fileName);
        }
        catch
        {
            return "";
        }
    }

    private async Task<byte[]?> TryDownloadBytesAsync(string url, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (url.Contains("qq.com", StringComparison.OrdinalIgnoreCase))
                req.Headers.Referrer = new Uri("https://y.qq.com/");
            else if (url.Contains("126.net", StringComparison.OrdinalIgnoreCase) || url.Contains("163.com", StringComparison.OrdinalIgnoreCase))
                req.Headers.Referrer = new Uri("https://music.163.com/");
            else if (url.Contains("kuwo.cn", StringComparison.OrdinalIgnoreCase))
                req.Headers.Referrer = new Uri("https://www.kuwo.cn/");

            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct);
            if (!resp.IsSuccessStatusCode) return null;

            byte[] data = await resp.Content.ReadAsByteArrayAsync(ct);
            if (data.Length > 10 * 1024 * 1024) return null; // Sanity cap: 10 MB
            return data;
        }
        catch
        {
            return null;
        }
    }

    private static string? DetectImageExtension(byte[] data)
    {
        if (data.Length < 12) return null;
        // JPEG: FF D8 FF
        if (data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
            return ".jpg";
        // PNG: 89 50 4E 47
        if (data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
            return ".png";
        // WEBP: RIFF....WEBP
        if (data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F' &&
            data[8] == 'W' && data[9] == 'E' && data[10] == 'B' && data[11] == 'P')
            return ".webp";
        return null;
    }

    private void PruneIfNeeded()
    {
        try
        {
            var files = new DirectoryInfo(_coversDir)
                .EnumerateFiles()
                .Where(f => SupportedExts.Contains(f.Extension, StringComparer.OrdinalIgnoreCase))
                .ToList();

            if (files.Count <= MaxCachedCovers) return;

            foreach (var old in files.OrderBy(f => f.LastWriteTimeUtc).Take(files.Count - MaxCachedCovers))
            {
                try { old.Delete(); } catch { }
            }
        }
        catch { }
    }

    private static string HashUrl(string url)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(url));
        return Convert.ToHexString(hash)[..24].ToLowerInvariant();
    }

    private static string BuildLocalUrl(string fileName)
    {
        return $"https://{CacheVirtualHostName}/covers/{fileName}";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _http.Dispose(); } catch { }
    }
}
