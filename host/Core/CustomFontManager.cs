using System;
using System.Collections.Generic;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using AwaDesk.Windowing;

namespace AwaDesk.Core;

public sealed record ImportedFontEntry(
    string Id,
    string Family,
    string FileName,
    string Format,
    long SizeBytes,
    long ImportedAtUnixMs);

public sealed record ImportedFontDto(
    string Id,
    string Family,
    string FileName,
    string Url,
    string Format,
    long SizeBytes,
    long ImportedAtUnixMs);

public sealed record FontImportResult(
    IReadOnlyList<ImportedFontEntry> Imported,
    IReadOnlyList<ImportedFontEntry> Duplicates,
    IReadOnlyList<string> Errors);

public sealed record FontDeleteResult(
    bool Deleted,
    ImportedFontEntry? RemovedEntry,
    string? Error);

/// <summary>
/// Manages user-imported local font files stored under %LocalAppData%\AwaDesk\cache\fonts\
/// (exposed to all WebView2 windows via https://awadesk-cache.local/fonts/{fileName}).
/// Extracts TrueType/OpenType family names purely in memory so disk files are never locked.
/// </summary>
public sealed class CustomFontManager
{
    public const long MaxFontFileSizeBytes = 35L * 1024 * 1024; // 35 MB

    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private static readonly Dictionary<string, string> ExtensionToFormat = new(StringComparer.OrdinalIgnoreCase)
    {
        [".ttf"] = "truetype",
        [".otf"] = "opentype",
        [".woff2"] = "woff2",
        [".woff"] = "woff"
    };

    private static readonly Regex MultiWhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    private readonly object _sync = new();
    private readonly string _fontsDir;
    private readonly string _manifestPath;
    private List<ImportedFontEntry> _entries = new();

    public string FontsDirectory => _fontsDir;

    public CustomFontManager(ConfigStore configStore)
    {
        _fontsDir = Path.Combine(configStore.DataDirectory, "cache", "fonts");
        _manifestPath = Path.Combine(_fontsDir, "manifest.json");
        Directory.CreateDirectory(_fontsDir);
        LoadAndValidateManifest();
    }

    public IReadOnlyList<ImportedFontDto> GetAllDtos()
    {
        lock (_sync)
        {
            return _entries.Select(ToDto).ToList();
        }
    }

    public object BuildIpcPayload()
    {
        return new { fonts = GetAllDtos() };
    }

    public FontImportResult ImportFiles(IEnumerable<string> sourcePaths)
    {
        var imported = new List<ImportedFontEntry>();
        var duplicates = new List<ImportedFontEntry>();
        var errors = new List<string>();

        if (sourcePaths is null)
        {
            return new FontImportResult(imported, duplicates, errors);
        }

        lock (_sync)
        {
            Directory.CreateDirectory(_fontsDir);
            bool manifestDirty = false;

            foreach (string rawPath in sourcePaths)
            {
                if (string.IsNullOrWhiteSpace(rawPath)) continue;

                string displayFileName = Path.GetFileName(rawPath);
                try
                {
                    if (!File.Exists(rawPath))
                    {
                        errors.Add($"找不到文件：{displayFileName}");
                        continue;
                    }

                    string ext = Path.GetExtension(rawPath).ToLowerInvariant();
                    if (!ExtensionToFormat.TryGetValue(ext, out string? cssFormat))
                    {
                        errors.Add($"不支持的字体格式：{displayFileName}");
                        continue;
                    }

                    var fi = new FileInfo(rawPath);
                    if (fi.Length <= 0)
                    {
                        errors.Add($"字体文件为空：{displayFileName}");
                        continue;
                    }
                    if (fi.Length > MaxFontFileSizeBytes)
                    {
                        double mb = fi.Length / (1024.0 * 1024.0);
                        errors.Add($"「{displayFileName}」({mb:0.1} MB) 超过 35 MB 大小限制");
                        continue;
                    }

                    byte[] fontBytes = File.ReadAllBytes(rawPath);
                    string hash12 = ComputeSha256Prefix12(fontBytes);
                    string safeFileName = hash12 + ext;
                    string destPath = Path.Combine(_fontsDir, safeFileName);

                    var existing = _entries.FirstOrDefault(e =>
                        string.Equals(e.Id, hash12, StringComparison.OrdinalIgnoreCase));

                    if (existing is not null && File.Exists(Path.Combine(_fontsDir, existing.FileName)))
                    {
                        duplicates.Add(existing);
                        continue;
                    }

                    string? extractedFamily = null;
                    if (ext is ".ttf" or ".otf")
                    {
                        extractedFamily = TryExtractFamilyNameFromMemory(fontBytes);
                    }

                    string cleanStem = SanitizeFallbackFamilyName(Path.GetFileNameWithoutExtension(rawPath));
                    string baseFamily = !string.IsNullOrWhiteSpace(extractedFamily)
                        ? extractedFamily
                        : (!string.IsNullOrWhiteSpace(cleanStem) ? cleanStem : $"Custom Font {hash12[..6]}");

                    // Ensure unique Family name across distinct imported files
                    string finalFamily = ResolveUniqueFamilyName(baseFamily, cleanStem, hash12);

                    File.WriteAllBytes(destPath, fontBytes);

                    var entry = new ImportedFontEntry(
                        Id: hash12,
                        Family: finalFamily,
                        FileName: safeFileName,
                        Format: cssFormat,
                        SizeBytes: fontBytes.LongLength,
                        ImportedAtUnixMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

                    // Replace stale entry if id existed but file was missing on disk
                    _entries.RemoveAll(e => string.Equals(e.Id, hash12, StringComparison.OrdinalIgnoreCase));
                    _entries.Insert(0, entry);
                    imported.Add(entry);
                    manifestDirty = true;
                }
                catch (Exception ex)
                {
                    errors.Add($"导入「{displayFileName}」失败：{ex.Message}");
                }
            }

            if (manifestDirty)
            {
                SaveManifestUnsafe();
            }
        }

        return new FontImportResult(imported, duplicates, errors);
    }

    public FontDeleteResult DeleteFont(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return new FontDeleteResult(false, null, "无效的字体 ID");
        }

        string trimmedId = id.Trim();
        ImportedFontEntry? removed;
        string? fileToDelete = null;

        lock (_sync)
        {
            int idx = _entries.FindIndex(e =>
                string.Equals(e.Id, trimmedId, StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
            {
                return new FontDeleteResult(false, null, "未找到对应的已导入字体");
            }

            removed = _entries[idx];
            _entries.RemoveAt(idx);
            SaveManifestUnsafe();

            if (IsSafeFileName(removed.FileName))
            {
                fileToDelete = Path.Combine(_fontsDir, removed.FileName);
            }
        }

        if (!string.IsNullOrWhiteSpace(fileToDelete) && File.Exists(fileToDelete))
        {
            try
            {
                File.Delete(fileToDelete);
            }
            catch
            {
                // WebView2 may briefly hold a read handle right after rendering; retry asynchronously.
                string capturedPath = fileToDelete;
                _ = Task.Run(async () =>
                {
                    for (int attempt = 0; attempt < 5; attempt++)
                    {
                        await Task.Delay(500).ConfigureAwait(false);
                        try
                        {
                            if (File.Exists(capturedPath))
                                File.Delete(capturedPath);
                            return;
                        }
                        catch { }
                    }
                });
            }
        }

        return new FontDeleteResult(true, removed, null);
    }

    private void LoadAndValidateManifest()
    {
        lock (_sync)
        {
            if (!File.Exists(_manifestPath))
            {
                _entries = new List<ImportedFontEntry>();
                return;
            }

            try
            {
                string json = File.ReadAllText(_manifestPath, Encoding.UTF8);
                var loaded = JsonSerializer.Deserialize<List<ImportedFontEntry>>(json, JsonOptions);
                if (loaded is null)
                {
                    _entries = new List<ImportedFontEntry>();
                    return;
                }

                var valid = new List<ImportedFontEntry>();
                var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool pruned = false;

                foreach (var entry in loaded)
                {
                    if (entry is null ||
                        string.IsNullOrWhiteSpace(entry.Id) ||
                        string.IsNullOrWhiteSpace(entry.Family) ||
                        !IsSafeFileName(entry.FileName))
                    {
                        pruned = true;
                        continue;
                    }

                    string fullPath = Path.Combine(_fontsDir, entry.FileName);
                    if (!File.Exists(fullPath))
                    {
                        pruned = true;
                        continue;
                    }

                    if (!seenIds.Add(entry.Id))
                    {
                        pruned = true;
                        continue;
                    }

                    valid.Add(entry);
                }

                _entries = valid;
                if (pruned)
                {
                    SaveManifestUnsafe();
                }
            }
            catch
            {
                _entries = new List<ImportedFontEntry>();
            }
        }
    }

    private void SaveManifestUnsafe()
    {
        try
        {
            Directory.CreateDirectory(_fontsDir);
            string json = JsonSerializer.Serialize(_entries, JsonOptions);
            string tempPath = _manifestPath + ".tmp";
            File.WriteAllText(tempPath, json, Utf8NoBom);
            File.Move(tempPath, _manifestPath, overwrite: true);
        }
        catch
        {
            // Keep running even if disk write transiently fails
        }
    }

    private string ResolveUniqueFamilyName(string baseFamily, string cleanStem, string currentId)
    {
        bool IsTaken(string candidate) => _entries.Any(e =>
            !string.Equals(e.Id, currentId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(e.Family, candidate, StringComparison.OrdinalIgnoreCase));

        if (!IsTaken(baseFamily))
        {
            return baseFamily;
        }

        if (!string.IsNullOrWhiteSpace(cleanStem) &&
            !string.Equals(cleanStem, baseFamily, StringComparison.OrdinalIgnoreCase) &&
            !IsTaken(cleanStem))
        {
            return cleanStem;
        }

        int suffix = 2;
        while (IsTaken($"{baseFamily} ({suffix})"))
        {
            suffix++;
        }
        return $"{baseFamily} ({suffix})";
    }

    /// <summary>
    /// Reads TrueType/OpenType family name strictly from an unmanaged memory copy so
    /// no disk file handle is ever locked by GDI+.
    /// </summary>
    private static string? TryExtractFamilyNameFromMemory(byte[] fontBytes)
    {
        if (fontBytes.Length == 0) return null;

        IntPtr buffer = IntPtr.Zero;
        try
        {
            buffer = Marshal.AllocCoTaskMem(fontBytes.Length);
            Marshal.Copy(fontBytes, 0, buffer, fontBytes.Length);

            using var pfc = new PrivateFontCollection();
            pfc.AddMemoryFont(buffer, fontBytes.Length);
            if (pfc.Families.Length > 0)
            {
                string name = pfc.Families[0].Name?.Trim() ?? "";
                if (!string.IsNullOrWhiteSpace(name))
                {
                    return name;
                }
            }
        }
        catch
        {
            // Fall back to sanitized file name
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(buffer);
            }
        }

        return null;
    }

    private static string ComputeSha256Prefix12(byte[] data)
    {
        byte[] hash = SHA256.HashData(data);
        return Convert.ToHexString(hash).ToLowerInvariant()[..12];
    }

    private static string SanitizeFallbackFamilyName(string rawStem)
    {
        if (string.IsNullOrWhiteSpace(rawStem)) return "";
        string cleaned = rawStem.Replace('_', ' ').Trim();
        cleaned = MultiWhitespaceRegex.Replace(cleaned, " ");
        return cleaned;
    }

    private static bool IsSafeFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        if (fileName.Contains("..", StringComparison.Ordinal)) return false;
        return string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal);
    }

    private static ImportedFontDto ToDto(ImportedFontEntry entry)
    {
        return new ImportedFontDto(
            Id: entry.Id,
            Family: entry.Family,
            FileName: entry.FileName,
            Url: $"https://{WidgetWindow.CacheVirtualHostName}/fonts/{entry.FileName}",
            Format: entry.Format,
            SizeBytes: entry.SizeBytes,
            ImportedAtUnixMs: entry.ImportedAtUnixMs);
    }
}
