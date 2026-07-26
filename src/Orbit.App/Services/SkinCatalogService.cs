using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace Orbit.App.Services;

public sealed record SkinCatalogEntry(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("image")] string? Image);

/// <summary>
/// The full CS2 skin catalog (2000+ names + icon URLs) used for blacklist autocomplete,
/// sourced from the open-source ByMykel/CSGO-API dataset. Downloaded once and cached at
/// %LOCALAPPDATA%\Orbit\skin-catalog.json for 7 days; a stale cache is still used when the
/// download fails. Names are in the exact "Weapon | Pattern" format the scan engine's
/// blacklist matches against. Purely a UI nicety: when unavailable, the catalog is simply
/// empty and free-text entry keeps working.
/// </summary>
public sealed class SkinCatalogService(ILogger<SkinCatalogService> logger)
{
    private const string CatalogUrl = "https://raw.githubusercontent.com/ByMykel/CSGO-API/main/public/api/en/skins.json";
    private static readonly TimeSpan CacheTtl = TimeSpan.FromDays(7);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    private IReadOnlyList<(SkinCatalogEntry Entry, string Normalized)> _entries = [];
    private Task? _loadTask;

    /// <summary>Kicks off the catalog load once; safe to call repeatedly.</summary>
    public void EnsureLoading() => _loadTask ??= LoadAsync();

    /// <summary>
    /// True once the catalog actually holds entries. Callers that VALIDATE a name against the
    /// catalog must check this first: offline (or before the load finishes) the catalog is empty, and
    /// rejecting every name in that state would make the feature unusable rather than merely
    /// unassisted.
    /// </summary>
    public bool IsLoaded => _entries.Count > 0;

    /// <summary>
    /// Exact (case-insensitive) lookup, so a caller can confirm a typed/selected name is a real
    /// catalog skin and recover its icon. Returns null when the name isn't a catalog entry.
    /// </summary>
    public SkinCatalogEntry? Find(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var trimmed = name.Trim();
        foreach (var (entry, _) in _entries)
        {
            if (string.Equals(entry.Name, trimmed, StringComparison.OrdinalIgnoreCase)) return entry;
        }
        return null;
    }

    /// <summary>
    /// Space/dash-insensitive substring search ("hyperbeast" finds "AWP | Hyper Beast").
    /// Earlier matches rank first, shorter names break ties.
    /// </summary>
    public IReadOnlyList<SkinCatalogEntry> Search(string query, int max = 8)
    {
        var normalizedQuery = Normalize(query);
        if (normalizedQuery.Length < 2 || _entries.Count == 0) return [];

        return _entries
            .Select(x => (x.Entry, Index: x.Normalized.IndexOf(normalizedQuery, StringComparison.Ordinal)))
            .Where(x => x.Index >= 0)
            .OrderBy(x => x.Index)
            .ThenBy(x => x.Entry.Name.Length)
            .Take(max)
            .Select(x => x.Entry)
            .ToList();
    }

    private static string Normalize(string value) =>
        string.Concat(value.Where(c => c != ' ' && c != '-')).ToLowerInvariant();

    private async Task LoadAsync()
    {
        var cachePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Orbit", "skin-catalog.json");

        try
        {
            string? json = null;
            var cacheIsFresh = File.Exists(cachePath) &&
                               DateTime.UtcNow - File.GetLastWriteTimeUtc(cachePath) < CacheTtl;
            if (cacheIsFresh)
            {
                json = await File.ReadAllTextAsync(cachePath);
            }
            else
            {
                try
                {
                    json = await Http.GetStringAsync(CatalogUrl);
                    Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
                    await File.WriteAllTextAsync(cachePath, json);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
                {
                    // Offline or the source is down — a stale cache beats no catalog at all.
                    if (File.Exists(cachePath)) json = await File.ReadAllTextAsync(cachePath);
                    else throw;
                }
            }

            var parsed = JsonSerializer.Deserialize<List<SkinCatalogEntry>>(json!) ?? [];
            _entries = parsed
                .Where(e => !string.IsNullOrWhiteSpace(e.Name))
                .Select(e => (e, Normalize(e.Name)))
                .ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException
            or JsonException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Skin catalog unavailable — blacklist autocomplete disabled");
        }
    }
}
