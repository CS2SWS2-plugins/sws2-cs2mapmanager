using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Sws2Cs2MapManager.Configuration;
using Sws2Cs2MapManager.Contracts;

namespace Sws2Cs2MapManager.Services;

internal sealed record WorkshopItem(ulong Id, string Title, ulong Owner, string? Preview, long Bytes,
    uint AppId, bool CommunityFile, bool Accessible, string Tags);

// All callbacks and lifetime changes are serialized on the game thread.
internal interface IWorkshopSource
{
    IDisposable Query(string text, ulong? id, Action<IReadOnlyList<WorkshopItem>?> complete);
}

internal sealed class WorkshopSearch(IWorkshopSource? source, ILogger logger)
{
    private sealed class Pending
    {
        public IDisposable? Handle;
        public readonly Dictionary<int, Action<MapSearchResult>> Listeners = [];
    }

    private readonly Dictionary<string, Pending> _queries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, long> _cooldown = [];
    private readonly Dictionary<string, (long Until, MapSearchResult Result)> _cache =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConditionalWeakTable<MapChoice, object> _verified = new();

    public bool IsCurrent(MapChoice choice) => _verified.TryGetValue(choice, out _);

    public void Reset()
    {
        var active = _queries.Values.ToArray();
        _queries.Clear();
        foreach (var request in active) request.Handle?.Dispose();
        _cooldown.Clear();
        _cache.Clear();
        _verified.Clear();
    }

    public void Start(string text, int player, MapCatalog catalog, Action<MapSearchResult> done)
    {
        var settings = catalog.Settings;
        text = text.Trim();
        if (text.StartsWith("workshop:", StringComparison.OrdinalIgnoreCase)) text = text[9..];
        ulong? id = null;
        if (text.Length is 0 or > 128 || ContainsControl(text))
        {
            done(new(SearchStatus.Invalid, []));
            return;
        }
        if (!text.AsSpan().ContainsAnyExceptInRange('0', '9'))
        {
            if (!ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number == 0)
            {
                done(new(SearchStatus.Invalid, []));
                return;
            }
            id = number;
            text = number.ToString(CultureInfo.InvariantCulture);
        }

        if (!settings.WorkshopSearchEnabled || source is null)
        {
            done(Merge(SearchStatus.LocalOnly, text, id, catalog));
            return;
        }

        // Repeating a pending search replaces this player's listener without sending another query.
        if (_queries.TryGetValue(text, out var existing) && existing.Listeners.ContainsKey(player))
        {
            existing.Listeners[player] = done;
            return;
        }
        var now = Environment.TickCount64;
        if (_cooldown.GetValueOrDefault(player) > now) { done(new(SearchStatus.Busy, [])); return; }
        _cooldown[player] = now + Math.Clamp(settings.WorkshopSearchCooldownSeconds, 0, 60) * 1000;
        if (_cache.TryGetValue(text, out var cached) && cached.Until > now)
        {
            done(cached.Result);
            return;
        }

        if (existing is not null) { existing.Listeners[player] = done; return; }
        if (_queries.Count >= 4)
        {
            done(Merge(SearchStatus.Unavailable, text, id, catalog));
            return;
        }
        BeginQuery(source, text, id, player, catalog, done);
    }

    private static bool ContainsControl(string text)
    {
        foreach (var character in text)
            if (char.IsControl(character)) return true;
        return false;
    }

    private void BeginQuery(IWorkshopSource workshop, string text, ulong? id, int player, MapCatalog catalog,
        Action<MapSearchResult> done)
    {
        var request = new Pending();
        request.Listeners[player] = done;
        _queries.Add(text, request);
        void Complete(IReadOnlyList<WorkshopItem>? items)
        {
            if (_queries.GetValueOrDefault(text) != request) return;
            _queries.Remove(text);
            // All listeners and cache hits share the same read-only choices until Reset.
            var result = Merge(items is null ? SearchStatus.Unavailable : SearchStatus.Success,
                text, id, catalog, items);
            if (items is not null)
            {
                if (_cache.Count >= 128) _cache.Remove(_cache.MinBy(e => e.Value.Until).Key);
                _cache[text] = (Environment.TickCount64 + (items.Count == 0 ? 60_000 : 600_000), result);
            }
            foreach (var listener in request.Listeners.Values)
            {
                try { listener(result); }
                catch (Exception ex) { logger.LogError(ex, "Could not deliver Workshop search"); }
            }
        }
        try { request.Handle = workshop.Query(text, id, Complete); }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not start Workshop search");
            Complete(null);
        }
    }

    private MapSearchResult Merge(SearchStatus status, string text, ulong? id, MapCatalog catalog,
        IReadOnlyList<WorkshopItem>? items = null)
    {
        var matches = new Dictionary<string, MapChoice>(StringComparer.OrdinalIgnoreCase);
        if (id.HasValue)
        {
            if (catalog.ById.TryGetValue("workshop:" + text, out var exact)) matches[exact.Id] = new(exact, true);
        }
        else
        {
            foreach (var map in MapSearch.NameMatches(catalog.Ordered, text)) matches[map.Id] = new(map, true);
        }

        var maxBytes = Math.Clamp(catalog.Settings.WorkshopMaxSizeMB, 1, 4096) * 1048576L;
        foreach (var item in items ?? [])
        {
            if (item.Id == 0 || (id.HasValue && item.Id != id)) continue;
            var value = item.Id.ToString(CultureInfo.InvariantCulture);
            var key = "workshop:" + value;
            if (catalog.ById.TryGetValue(key, out var configured))
            {
                matches[key] = new(configured, true, item.Owner, item.Preview);
                continue;
            }
            var tags = item.Tags.Split(',', StringSplitOptions.TrimEntries);
            if (!item.Accessible || !item.CommunityFile || item.AppId != 730 || item.Bytes <= 0 ||
                item.Bytes > maxBytes ||
                !tags.Contains("Map", StringComparer.OrdinalIgnoreCase) || !tags.Contains("Cs2", StringComparer.OrdinalIgnoreCase))
                continue;
            var name = new string(item.Title.Where(c => !char.IsControl(c) && c is not '<' and not '>').Take(96).ToArray()).Trim();
            if (name.Length == 0) continue;
            var choice = new MapChoice(new(key, name, MapKind.Workshop, value), false, item.Owner, item.Preview);
            _verified.Add(choice, new object());
            matches[key] = choice;
        }
        var ordered = matches.Values.OrderByDescending(c => c.Map.Name.Equals(text, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(c => c.Configured)
            .ThenByDescending(c => c.Map.Name.StartsWith(text, StringComparison.OrdinalIgnoreCase)).ToArray();
        return new(status, Array.AsReadOnly(ordered));
    }
}
