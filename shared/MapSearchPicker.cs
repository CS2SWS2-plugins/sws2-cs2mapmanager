using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Players;
using Sws2Cs2MapManager.Contracts;
using Sws2Cs2Menus.Contracts;

namespace Sws2Cs2MapManager.Shared;

// Compiled into each consumer. The map manager itself stays independent of the HUD.
internal sealed class MapSearchPicker(MenuLayout layout, string prefix, string titleKey, string failureKey)
{
    private readonly Dictionary<int, Guid> _mapSearches = [];

    public void Remove(int slot) => _mapSearches.Remove(slot);
    public void Clear() => _mapSearches.Clear();

    public void Open(ISwiftlyCore core, IPlayer player, IMapManagerService manager, IMenuService? menus, string query,
        Func<bool> hudReady, Func<bool> isCurrent, Func<IPlayer, bool> canOpen, Action<IPlayer, MapChoice> onSelected)
    {
        var localizer = core.Translation.GetPlayerLocalizer(player);
        if (menus is not { IsAvailable: true } || !hudReady())
        {
            player.SendChat(localizer["mapsearch.hud"]);
            return;
        }

        var slot = player.PlayerID;
        var owner = player.SteamID;
        var priorRequest = _mapSearches.GetValueOrDefault(slot);
        var request = _mapSearches[slot] = Guid.NewGuid();
        var previous = menus.GetCurrentMenu(player);
        player.SendChat(localizer["mapsearch.start"]);
        manager.SearchMaps(query, slot, result =>
        {
            if (!isCurrent() || _mapSearches.GetValueOrDefault(slot) != request) return;
            if (priorRequest != Guid.Empty && result.Status is SearchStatus.Busy or SearchStatus.Invalid)
                _mapSearches[slot] = priorRequest;
            else _mapSearches.Remove(slot);
            var current = core.PlayerManager.GetPlayer(slot);
            if (current is not { IsValid: true } || current.SteamID != owner || !hudReady() ||
                menus.GetCurrentMenu(current) != previous || !canOpen(current)) return;

            if (result.Status is SearchStatus.Busy or SearchStatus.Invalid)
            {
                current.SendChat(localizer[result.Status == SearchStatus.Busy ? "mapsearch.busy" : "mapsearch.invalid"]);
                return;
            }
            if (result.Status == SearchStatus.Unavailable) current.SendChat(localizer["mapsearch.error"]);
            if (result.Choices.Count == 0)
            {
                if (result.Status != SearchStatus.Unavailable) current.SendChat(localizer["mapsearch.none"]);
                return;
            }
            if (result.Status == SearchStatus.Success) current.SendChat(localizer["mapsearch.ok"]);
            var builder = menus.CreateMenu(localizer[titleKey, query, result.Choices.Count])
                .Id($"{prefix}.{slot}.{request:N}")
                .Layout(layout)
                .PageSize(5).ShowBack(false).ShowClose().CloseOnSelect();

            foreach (var choice in result.Choices)
            {
                var map = choice.Map;
                var local = map.Kind == MapKind.Local;
                var source = localizer[local ? "mapsearch.local" : choice.Configured ? "mapsearch.listed" : "mapsearch.steam"];
                var author = choice.AuthorId > 0 ? choice.AuthorId.ToString() : localizer["mapsearch.unknown"];
                var detail = local ? map.Value : $"ID {map.Value} · {localizer["mapsearch.author"]} {author}";
                builder.AddOption(option => option.Id($"map-{map.Id}").Text(map.Name)
                    .Comment(detail).Image(choice.PreviewUrl)
                    .Tag(new MapMenuOptionAppearance(map.CkzNubTier, map.CkzProTier, map.VnlNubTier, map.VnlProTier, map.Id)
                    {
                        SourceLabel = source,
                        IsCatalogMap = choice.Configured,
                        AuthorId = choice.AuthorId
                    })
                    .OnSelected(selection =>
                    {
                        var selected = selection.Player;
                        if (!isCurrent() || !selected.IsValid || selected.IsFakeClient || selected.SteamID != owner ||
                            menus.GetCurrentMenu(selected)?.Id != selection.Menu.Id) return;
                        onSelected(selected, choice);
                    }));
            }
            var opened = menus.Open(current, builder.Build());
            if (opened != MenuOpenResult.Opened)
                current.SendChat(localizer[failureKey, opened.ToString()]);
        });
    }
}
