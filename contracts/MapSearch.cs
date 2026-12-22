namespace Sws2Cs2MapManager.Contracts;

/// <summary>Shared local matching rules for player and administrator searches.</summary>
public static class MapSearch
{
    public static MapInfo[] NameMatches(IEnumerable<MapInfo> maps, string query) =>
        maps.Where(map => map.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || map.Id.Equals(query, StringComparison.OrdinalIgnoreCase)
            || map.Value.Equals(query, StringComparison.OrdinalIgnoreCase)).ToArray();
}
