using System.Globalization;
using Sws2Cs2MapManager.Contracts;

namespace Sws2Cs2MapManager.Shared;

internal static class MapCommandSearch
{
    public static MapSearchResult Find(IReadOnlyList<MapInfo> catalog, string query)
    {
        if (!TryParse(query, out var text, out var id))
        {
            return new(SearchStatus.Invalid, []);
        }

        if (id.HasValue)
        {
            var key = "workshop:" + text;
            var map = catalog.FirstOrDefault(m => m.Id.Equals(key, StringComparison.OrdinalIgnoreCase));
            return new(SearchStatus.LocalOnly, map is null ? [] : [new(map, true)]);
        }

        var matches = MapSearch.NameMatches(catalog, text).Select(m => new MapChoice(m, true));
        return new(SearchStatus.LocalOnly, Order(matches, text));
    }

    private static bool TryParse(string query, out string text, out ulong? id)
    {
        text = query.Trim();
        if (text.StartsWith("workshop:", StringComparison.OrdinalIgnoreCase)) text = text[9..];
        id = null;
        if (text.Length is 0 or > 128) return false;
        foreach (var character in text)
            if (char.IsControl(character)) return false;
        if (text.AsSpan().ContainsAnyExceptInRange('0', '9')) return true;
        if (!ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value == 0)
            return false;
        id = value;
        text = value.ToString(CultureInfo.InvariantCulture);
        return true;
    }

    private static MapChoice[] Order(IEnumerable<MapChoice> choices, string text) =>
        choices.OrderByDescending(c => c.Map.Name.Equals(text, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(c => c.Map.Name.StartsWith(text, StringComparison.OrdinalIgnoreCase)).ToArray();
}
