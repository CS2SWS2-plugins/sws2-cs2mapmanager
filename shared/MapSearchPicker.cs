using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Players;
using Sws2Cs2MapManager.Contracts;
using Sws2Cs2Menus.Contracts;

namespace Sws2Cs2MapManager.Shared;

// Compiled into each consumer. The map manager itself stays independent of the HUD.
internal sealed class MapSearchPicker(MenuLayout layout, string prefix, string titleKey, string failureKey)
{
    public void Open(ISwiftlyCore core, IPlayer player, IMapManagerService manager, IMenuService? menus, string query,
        bool hudReady, Func<bool> isCurrent, Func<IPlayer, bool> canOpen, Action<IPlayer, MapChoice> onSelected)
    {
        var localizer = core.Translation.GetPlayerLocalizer(player);
        if (menus is not { IsAvailable: true } || !hudReady)
        {
            player.SendChat(localizer["mapsearch.hud"]);
            return;
        }

        var owner = player.SteamID;
        var result = MapCommandSearch.Find(manager.GetMaps(), query);
        if (result.Choices.Count == 0)
        {
            player.SendChat(localizer[result.Status == SearchStatus.Invalid ? "mapsearch.invalid" : "mapsearch.catalog_empty"]);
            return;
        }
        if (!canOpen(player)) return;
        var source = localizer["mapsearch.catalog"];
        var builder = menus.CreateMenu(localizer[titleKey, source, query, result.Choices.Count])
            .Id($"{prefix}.{player.PlayerID}.{Guid.NewGuid():N}")
            .Layout(layout)
            .PageSize(5).ShowBack(false).ShowClose().CloseOnSelect();

        foreach (var choice in result.Choices)
        {
            var map = choice.Map;
            var local = map.Kind == MapKind.Local;
            var detail = local ? map.Value : $"ID {map.Value} · {localizer["mapsearch.author"]} {localizer["mapsearch.unknown"]}";
            builder.AddOption(option => option.Id($"map-{map.Id}").Text(map.Name)
                .Comment($"[{source}] {detail}")
                .Tag(new MapMenuOptionAppearance(map.CkzNubTier, map.CkzProTier, map.VnlNubTier, map.VnlProTier, map.Id)
                {
                    IsCatalogMap = true
                })
                .OnSelected(selection =>
                {
                    var selected = selection.Player;
                    if (!isCurrent() || !selected.IsValid || selected.IsFakeClient || selected.SteamID != owner ||
                        menus.GetCurrentMenu(selected)?.Id != selection.Menu.Id) return;
                    onSelected(selected, choice);
                }));
        }
        var opened = menus.Open(player, builder.Build());
        if (opened != MenuOpenResult.Opened)
            player.SendChat(localizer[failureKey, opened.ToString()]);
    }
}
