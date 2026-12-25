using System.Globalization;

namespace Sws2Cs2MapManager.Contracts;

/// <summary>Shared local matching rules for player and administrator searches.</summary>
public static class MapSearch
{
    public static MapInfo[] NameMatches(IEnumerable<MapInfo> maps, string query) =>
        maps.Where(map => map.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || map.Id.Equals(query, StringComparison.OrdinalIgnoreCase)
            || map.Value.Equals(query, StringComparison.OrdinalIgnoreCase)).ToArray();
}

public static class WorkshopInput
{
    public static bool TryNormalizeId(string? text, out string id)
    {
        id = string.Empty;
        if (string.IsNullOrEmpty(text) || text.AsSpan().ContainsAnyExceptInRange('0', '9') ||
            !ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
            value is 0 or ulong.MaxValue) return false;
        id = value.ToString(CultureInfo.InvariantCulture);
        return true;
    }

    public static bool ValidName(string? name) => !string.IsNullOrWhiteSpace(name) && name.Length <= 96 &&
        !name.Any(c => char.IsControl(c) || c is ':' or ';' or '"' or '<' or '>' or '[' or ']' or '{' or '}');
}
