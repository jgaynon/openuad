using System;
using System.Linq;
using Godot;
using OpenUad.Core;

namespace OpenUad.Client.Godot;

public partial class MainShell
{
    private CampaignChart _campaignChart = null!;
    private Button _worldChart = null!;
    private OptionButton _mapPlaces = null!;
    private OptionButton _mapWaypoints = null!;
    private Label _mapFleet = null!;
    private Label _mapRoute = null!;
    private Label _mapDestination = null!;
    private Button _mapPatrol = null!;
    private Button _mapReturn = null!;
    private Button _mapCancel = null!;
    private Label _mapRival = null!;
    private Label _mapBlockades = null!;
    private CampaignMap? _listedMap;
    private string? _selectedPlace;

    private Control BuildCampaignMap()
    {
        var frame = new MarginContainer { Name = "Campaign Map" };
        foreach (string edge in new[] { "left", "right", "top", "bottom" })
            frame.AddThemeConstantOverride($"margin_{edge}", 12);
        var root = new HBoxContainer();
        root.AddThemeConstantOverride("separation", 12);
        frame.AddChild(root);

        var atlas = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        root.AddChild(atlas);
        var key = new HBoxContainer();
        key.AddThemeConstantOverride("separation", 16);
        atlas.AddChild(key);
        _worldChart = new Button { Text = "Show world", ToggleMode = true };
        key.AddChild(_worldChart);
        _worldChart.Toggled += _ => RefreshCampaignMap();
        AddLegend(key, "Your fleet", "#80e1d1");
        AddLegend(key, "Other fleets", "#e59481");
        AddLegend(key, "Ports", "#e3c281");
        _campaignChart = new CampaignChart
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(320, 300),
            ClipContents = true,
        };
        _campaignChart.PlaceSelected += SelectMapPlace;
        atlas.AddChild(_campaignChart);

        var sidebar = new PanelContainer { CustomMinimumSize = new Vector2(275, 0) };
        root.AddChild(sidebar);
        var pad = new MarginContainer();
        foreach (string edge in new[] { "left", "right", "top", "bottom" })
            pad.AddThemeConstantOverride($"margin_{edge}", 14);
        sidebar.AddChild(pad);
        var controls = new VBoxContainer();
        controls.AddThemeConstantOverride("separation", 10);
        pad.AddChild(controls);

        _mapFleet = ChartLabel(controls, 18);
        _mapRoute = ChartLabel(controls);
        controls.AddChild(new HSeparator());
        _mapPlaces = new OptionButton { FitToLongestItem = false, ClipText = true };
        _mapPlaces.ItemSelected += index => SelectMapPlace(_mapPlaces.GetItemMetadata((int)index).AsString());
        controls.AddChild(_mapPlaces);
        _mapWaypoints = new OptionButton { FitToLongestItem = false, ClipText = true, TooltipText = "Optional sea waypoint" };
        _mapWaypoints.ItemSelected += _ => RefreshCampaignMap();
        controls.AddChild(_mapWaypoints);
        _mapDestination = ChartLabel(controls);
        _mapPatrol = new Button { Text = "Patrol selected area" };
        _mapReturn = new Button { Text = "Return to port" };
        _mapCancel = new Button { Text = "Cancel order" };
        _mapPatrol.Pressed += () =>
        {
            if (_selectedPlace is not { } id || _sim.Nations.FirstOrDefault(n => n.IsHuman) is not { } player)
                return;
            bool ordered = _sim.FleetTheatre?.Map.FindPlace(id)?.Kind == CampaignPlaceKind.Port
                ? _sim.TrySetDockOrder(player.Id, id, SelectedWaypoint) : _sim.TrySetPatrolOrder(player.Id, id, SelectedWaypoint);
            if (ordered) RefreshFleetView();
        };
        _mapReturn.Pressed += () => SetFleetOrder(FleetOrder.ReturnToPort);
        _mapCancel.Pressed += () => SetFleetOrder(null);
        controls.AddChild(_mapPatrol);
        controls.AddChild(_mapReturn);
        controls.AddChild(_mapCancel);
        _mapRival = ChartLabel(controls);
        _mapBlockades = ChartLabel(controls);
        return frame;
    }

    private void SelectMapPlace(string id)
    {
        if (id != _selectedPlace)
        {
            var player = _sim.Nations.FirstOrDefault(n => n.IsHuman);
            var order = player is null ? null : _sim.FleetTheatre?.StationFor(player.Id)?.Route;
            SelectWaypoint(order is { } route && route.DestinationId == id ? route.WaypointId : null);
        }
        _selectedPlace = id;
        RefreshCampaignMap();
    }

    private string? SelectedWaypoint => _mapWaypoints.Selected > 0
        ? _mapWaypoints.GetItemMetadata(_mapWaypoints.Selected).AsString() : null;

    private void SelectWaypoint(string? id)
    {
        if (_mapWaypoints.ItemCount == 0) return;
        for (int i = 1; id is not null && i < _mapWaypoints.ItemCount; i++)
        {
            if (_mapWaypoints.GetItemMetadata(i).AsString() != id) continue;
            _mapWaypoints.Select(i);
            return;
        }
        _mapWaypoints.Select(0);
    }

    private void RefreshCampaignMap()
    {
        if (_sim.FleetTheatre is not { } theatre || _sim.Nations.FirstOrDefault(n => n.IsHuman) is not { } player ||
            theatre.StationFor(player.Id) is not { } station)
        {
            _mapFleet.Text = "No campaign fleets on this map";
            _mapRoute.Text = "";
            _mapDestination.Text = "";
            _mapPlaces.Hide();
            _mapWaypoints.Hide();
            _mapPatrol.Hide();
            _mapReturn.Hide();
            _mapCancel.Hide();
            _mapRival.Hide();
            _mapBlockades.Hide();
            _worldChart.Disabled = true;
            _worldChart.Text = "World overview";
            _campaignChart.SetTerritories(Territories());
            _campaignChart.SetState(null, null, null, null, world: true);
            return;
        }

        if (!ReferenceEquals(_listedMap, theatre.Map))
        {
            _listedMap = theatre.Map;
            _selectedPlace = station.Route?.DestinationId ?? station.PatrolAreaId;
            _mapPlaces.Clear();
            _mapWaypoints.Clear();
            _mapWaypoints.AddItem("Fastest route");
            foreach (var place in theatre.Map.Places)
            {
                _mapPlaces.AddItem(place.Name);
                _mapPlaces.SetItemMetadata(_mapPlaces.ItemCount - 1, place.Id);
                if (place.Kind == CampaignPlaceKind.SeaArea)
                {
                    _mapWaypoints.AddItem($"Via {place.Name}");
                    _mapWaypoints.SetItemMetadata(_mapWaypoints.ItemCount - 1, place.Id);
                }
            }
            SelectWaypoint(station.Route?.WaypointId);
        }
        for (int i = 0; i < _mapPlaces.ItemCount; ++i)
            if (_mapPlaces.GetItemMetadata(i).AsString() == _selectedPlace) _mapPlaces.Select(i);
        _worldChart.Disabled = false;
        _worldChart.Text = _worldChart.ButtonPressed ? "Show region" : "Show world";
        _mapFleet.Text = FleetLocationText(theatre, station);
        _mapRoute.Text = station.Route is not null ? FleetRouteText(theatre, station) : "Fleet holding position";
        var placeSelected = _selectedPlace is { } selected ? theatre.Map.FindPlace(selected) : null;
        bool isPatrolArea = placeSelected?.Kind == CampaignPlaceKind.SeaArea;
        bool isPort = placeSelected?.Kind == CampaignPlaceKind.Port;
        bool dockAllowed = isPort && _sim.CanDockAt(player.Id, placeSelected!.Id);
        bool mayPlan = (isPatrolArea || dockAllowed) && placeSelected!.Id != station.LocationId &&
            station.Position != FleetPosition.InTransit && _sim.IsAtTurnBoundary;
        if (mayPlan && SelectedWaypoint is { } selectedWaypoint &&
            (selectedWaypoint == station.LocationId || selectedWaypoint == placeSelected!.Id))
            SelectWaypoint(null);
        _mapWaypoints.Visible = mayPlan && _mapWaypoints.ItemCount > 1;
        for (int i = 1; mayPlan && i < _mapWaypoints.ItemCount; i++)
        {
            string waypoint = _mapWaypoints.GetItemMetadata(i).AsString();
            _mapWaypoints.SetItemDisabled(i, waypoint == station.LocationId || waypoint == placeSelected!.Id);
        }
        var preview = mayPlan ? theatre.Map.FindRoute(station.LocationId!, placeSelected!.Id, SelectedWaypoint) : null;
        string travel = preview is not null ? $"Travel time · {TravelTime(preview.Months)}" :
            placeSelected?.Id != station.LocationId ? "" :
            station.Route?.NextLocationId is null ? "Current position" : "Departure point for current passage";
        if (mayPlan && preview is null) travel = "No route to this destination";
        if (placeSelected?.Id == station.Route?.DestinationId && station.Route?.WaypointId == SelectedWaypoint) travel = "";
        if (isPort)
        {
            string? ownerId = theatre.PortOwner(placeSelected!);
            string owner = _sim.Nations.Find(n => n.Id == ownerId)?.DisplayName ?? ownerId ?? "Unassigned";
            _mapDestination.Text = $"Owner · {owner}" + (!dockAllowed ? "\nDocking unavailable" : travel.Length > 0 ? $"\n{travel}" : "");
        }
        else _mapDestination.Text = travel;
        _mapDestination.Visible = _mapDestination.Text.Length > 0;
        _mapPlaces.Show();
        _mapPatrol.Show();
        _mapPatrol.Text = isPort ? "Dock at selected port" : "Patrol selected area";
        _mapReturn.Show();
        _mapCancel.Visible = station.Route is not null && station.Position != FleetPosition.InTransit;
        _mapPatrol.Disabled = isPort ? !_sim.CanSetDockOrder(player.Id, placeSelected!.Id, SelectedWaypoint) :
            !isPatrolArea || !_sim.CanSetPatrolOrder(player.Id, placeSelected!.Id, SelectedWaypoint);
        _mapReturn.Disabled = !_sim.CanSetFleetOrder(player.Id, FleetOrder.ReturnToPort);
        _mapCancel.Disabled = !_sim.CanSetFleetOrder(player.Id, null);
        var nationsWithShips = _sim.Nations.Where(nation => nation.Fleet.Any(ship => !ship.IsSunk))
            .Select(nation => nation.Id).ToHashSet(StringComparer.Ordinal);
        if (_enemyNation is { } opponent && theatre.StationFor(opponent.Id) is { } contact)
        {
            string route = FleetRouteText(theatre, contact);
            _mapRival.Text = nationsWithShips.Contains(opponent.Id)
                ? $"{opponent.DisplayName} · {FleetLocationText(theatre, contact)}" + (route.Length > 0 ? $"\n{route}" : "")
                : $"{opponent.DisplayName} · No surviving ships";
            _mapRival.Show();
        }
        else _mapRival.Hide();
        var blockades = _sim.Relations.Where(relation => relation.AtWar &&
            (relation.NationA == player.Id || relation.NationB == player.Id));
        var details = blockades.SelectMany(relation => new[]
        {
            relation.ABlockadesB ? BlockadeText(relation.NationA, relation.NationB) : "",
            relation.BBlockadesA ? BlockadeText(relation.NationB, relation.NationA) : "",
        }).Where(detail => detail.Length > 0);
        _mapBlockades.Text = string.Join("\n", details);
        _mapBlockades.Visible = _sim.IsAtTurnBoundary && _mapBlockades.Text.Length > 0;
        _campaignChart.SetTerritories(Territories());
        _campaignChart.SetState(theatre, player.Id, _selectedPlace, preview ?? theatre.RemainingRoute(station),
            _worldChart.ButtonPressed, nationsWithShips);
    }

    /// <summary>
    /// Every province with a position in the game's province table, coloured by the nation that holds it now
    /// (the player's colour from the players table, or neutral land for a holder without one).
    /// </summary>
    private CampaignChart.Territory[] Territories()
    {
        if (_gameData?.GetTable("provinces") is not { } provinces) return Array.Empty<CampaignChart.Territory>();
        var players = _gameData.GetTable("players");
        var holders = _sim.Provinces.ToDictionary(p => p.Id, p => p.ControllerId, StringComparer.Ordinal);
        var territories = new List<CampaignChart.Territory>();
        foreach (string id in provinces.Order)
        {
            var row = provinces.Rows[id];
            if (!float.TryParse(row.GetValueOrDefault("latitude", ""), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float latitude) ||
                !float.TryParse(row.GetValueOrDefault("longitude", ""), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float longitude) ||
                !float.IsFinite(latitude) || !float.IsFinite(longitude)) continue;
            string holder = holders.GetValueOrDefault(id) ?? row.GetValueOrDefault("controller", "").Trim();
            string hex = players?.GetCell(holder, "color")?.Trim() ?? "";
            var color = hex.Length == 6 && Color.HtmlIsValid(hex) ? Color.FromHtml(hex) : new Color("#364d53");
            territories.Add(new CampaignChart.Territory(longitude, latitude, color));
        }
        return territories.ToArray();
    }

    private string BlockadeText(string attackerId, string defenderId)
    {
        string attacker = _sim.Nations.Find(nation => nation.Id == attackerId)?.DisplayName ?? attackerId;
        string defender = _sim.FleetTheatre?.StationFor(defenderId)?.HomePort ??
            _sim.Nations.Find(nation => nation.Id == defenderId)?.DisplayName ?? defenderId;
        return $"{attacker} blockades {defender}";
    }

    private static Label ChartLabel(Control parent, int size = 15)
    {
        var label = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        label.AddThemeFontSizeOverride("font_size", size);
        parent.AddChild(label);
        return label;
    }

    private static void AddLegend(Control parent, string label, string color)
    {
        var entry = new Label { Text = $"●  {label}" };
        entry.AddThemeColorOverride("font_color", new Color(color));
        parent.AddChild(entry);
    }
}
