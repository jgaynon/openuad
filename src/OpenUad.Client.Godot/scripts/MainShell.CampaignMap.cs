using System;
using System.IO;
using System.Linq;
using Godot;
using OpenUad.Core;
using OpenUad.Core.Battle;

namespace OpenUad.Client.Godot;

public partial class MainShell
{
    private CampaignChart _campaignChart = null!;
    private MapMinimap _minimap = null!;
    private VanillaWorldMap? _vanillaWorldMap;
    private bool _vanillaWorldMapTried;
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
    private VBoxContainer _importedPanel = null!;
    private OptionButton _importedPlacePicker = null!;
    private OptionButton _importedTfPicker = null!;
    private Label _importedDetails = null!;
    private OptionButton _importedDestPicker = null!;
    private Button _importedMoveButton = null!;
    private VBoxContainer _importedShipList = null!;
    private OptionButton _importedTargetPicker = null!, _importedPortPicker = null!, _importedRolePicker = null!, _importedPriorityPicker = null!;
    private Button _importedSplitButton = null!, _importedMoveShipButton = null!, _importedMovePortButton = null!;
    private Button _importedRoleButton = null!, _importedPriorityButton = null!, _importedFavButton = null!;
    private string _importedShipSignature = "";
    private string _importedFavoriteSignature = "";
    private OptionButton _importedOpponentPicker = null!;
    private OptionButton _importedCapPicker = null!;
    private Button _importedBattleButton = null!;
    private string? _importedOrderNote;
    private CampaignMap? _listedMap;
    private string? _selectedPlace;
    private string? _selectedImportedTf;
    private int _importedTaskForceCount = -1;
    private int _importedTurn = -1;
    private string? _selectedProvince;
    private Label _mapProvince = null!;
    private VBoxContainer _mapInfoBox = null!;
    private RichTextLabel _mapLogText = null!;
    private readonly EventFeed _eventFeed = new();
    private NationTurnSnapshot? _lastPlayerSnapshot;

    private Control BuildCampaignMap()
    {
        var frame = new Control { Name = "Campaign Map", ClipContents = true };
        _campaignChart = new CampaignChart();
        _campaignChart.SetFlagDirectories(MissionFlags.DefaultDirectories(_installRoot));
        _campaignChart.WorldMapLoader = LoadVanillaWorldMap;
        _campaignChart.StartWorldView = OS.GetCmdlineUserArgs().Contains("--world-map");
        _campaignChart.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _campaignChart.PlaceSelected += SelectMapPlace;
        _campaignChart.TaskForceSelected += SelectImportedTaskForce;
        _campaignChart.ProvinceSelected += SelectProvince;
        frame.AddChild(_campaignChart);

        // Top-left: legend and pan/zoom hint as a small floating card.
        var topLeft = new PanelContainer();
        topLeft.SetAnchorsPreset(LayoutPreset.TopLeft);
        topLeft.OffsetLeft = 12;
        topLeft.OffsetTop = 10;
        topLeft.OffsetRight = 520;
        topLeft.OffsetBottom = 52;
        frame.AddChild(topLeft);
        var key = new HBoxContainer();
        key.AddThemeConstantOverride("separation", 14);
        topLeft.AddChild(key);
        AddLegend(key, Loc.T("map.legendYourFleet", "Your fleet"), "#d9b877");
        AddLegend(key, Loc.T("map.legendOtherFleets", "Other fleets"), "#d0624f");
        AddLegend(key, Loc.T("map.legendPorts", "Ports"), "#c99a45");
    AddLegend(key, Loc.T("map.legendMinefields", "Minefields"), "#d9534f");
        key.AddChild(Ui.Label(Loc.T("map.panZoom", "Drag to pan - wheel to zoom"), 13, UiTheme.TextSecondary));

        // Top-left overview map, below the toggle and legend, with the current region framed.
        var minimapCard = new PanelContainer();
        minimapCard.SetAnchorsPreset(LayoutPreset.TopLeft);
        minimapCard.OffsetLeft = 12;
        minimapCard.OffsetTop = 60;
        minimapCard.OffsetRight = 236;
        minimapCard.OffsetBottom = 240;
        frame.AddChild(minimapCard);
        _minimap = new MapMinimap { WorldMapLoader = LoadVanillaWorldMap };
        minimapCard.AddChild(_minimap);
        _campaignChart.ViewChanged += geography => _minimap.SetView(geography);

        // Top-right: nation info card over the fleet orders card, as floating panels over the map.
        var right = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        right.AnchorLeft = 1f;
        right.AnchorRight = 1f;
        right.AnchorTop = 0f;
        right.AnchorBottom = 1f;
        right.OffsetLeft = -326f;
        right.OffsetRight = -14f;
        right.OffsetTop = 10f;
        right.OffsetBottom = -170f;
        right.AddThemeConstantOverride("separation", 8);
        frame.AddChild(right);
        var (infoCard, infoBox) = Ui.Panel();
        _mapInfoBox = infoBox;
        right.AddChild(infoCard);
        var controlsScroll = new ScrollContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            MouseFilter = MouseFilterEnum.Pass,
        };
        right.AddChild(controlsScroll);
        var controlsCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        controlsScroll.AddChild(controlsCard);
        var controls = new VBoxContainer();
        controls.AddThemeConstantOverride("separation", 8);
        controlsCard.AddChild(controls);

        _mapProvince = ChartLabel(controls, 14);
        _mapProvince.Hide();
        _mapFleet = ChartLabel(controls, 18);
        _mapRoute = ChartLabel(controls);
        controls.AddChild(new HSeparator());
        _mapPlaces = new OptionButton { FitToLongestItem = false, ClipText = true };
        _mapPlaces.ItemSelected += index => SelectMapPlace(_mapPlaces.GetItemMetadata((int)index).AsString());
        controls.AddChild(_mapPlaces);
        _mapWaypoints = new OptionButton { FitToLongestItem = false, ClipText = true, TooltipText = Loc.T("map.waypointTip", "Optional sea waypoint") };
        _mapWaypoints.ItemSelected += _ => RefreshCampaignMap();
        controls.AddChild(_mapWaypoints);
        _mapDestination = ChartLabel(controls);
        _mapPatrol = new Button { Text = Loc.T("map.patrol", "Patrol selected area") };
        _mapReturn = new Button { Text = Loc.T("map.returnPort", "Return to port") };
        _mapCancel = new Button { Text = Loc.T("map.cancelOrder", "Cancel order") };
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
        BuildTaskForceManagement(controls);
        BuildBlockadeManagement(controls);

        _importedPanel = new VBoxContainer { Visible = false };
        _importedPanel.AddThemeConstantOverride("separation", 8);
        controls.AddChild(_importedPanel);
        _importedTfPicker = new OptionButton { FitToLongestItem = false, ClipText = true, TooltipText = Loc.T("map.importedTaskForces", "Imported task forces") };
        _importedTfPicker.ItemSelected += i => SelectImportedTaskForce(_importedTfPicker.GetItemMetadata((int)i).AsString());
        _importedPanel.AddChild(_importedTfPicker);
        _importedPlacePicker = new OptionButton { FitToLongestItem = false, ClipText = true, TooltipText = Loc.T("map.importedPlaces", "Imported ports and sea areas") };
        _importedPlacePicker.ItemSelected += i => SelectMapPlace(_importedPlacePicker.GetItemMetadata((int)i).AsString());
        _importedPanel.AddChild(_importedPlacePicker);
        _importedDetails = ChartLabel(_importedPanel, 14);
        _importedDestPicker = new OptionButton
        {
            FitToLongestItem = false, ClipText = true,
            TooltipText = Loc.T("map.destinationTip", "Destination port or sea area for the selected task force"),
        };
        _importedDestPicker.ItemSelected += _ => _importedOrderNote = null;
        _importedPanel.AddChild(_importedDestPicker);
        _importedMoveButton = new Button
        {
            Text = Loc.T("map.orderTaskForce", "Order task force movement"),
            TooltipText = Loc.T("map.orderTaskForceTip", "Sails the selected task force along a charted monthly route to the chosen destination."),
        };
        _importedMoveButton.Pressed += OrderImportedMovement;
        _importedPanel.AddChild(_importedMoveButton);
        _importedPanel.AddChild(new HSeparator());
        _importedPanel.AddChild(Ui.Label(Loc.T("map.taskForceShips", "Task force ships (tick to split or move):"), 12, UiTheme.TextSecondary));
        var shipScroll = new ScrollContainer { CustomMinimumSize = new Vector2(0, 82), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _importedShipList = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        shipScroll.AddChild(_importedShipList);
        _importedPanel.AddChild(shipScroll);
        _importedSplitButton = new Button { Text = Loc.T("map.splitSelected", "Split selected into new task force") };
        _importedSplitButton.Pressed += SplitImportedSelection;
        _importedPanel.AddChild(_importedSplitButton);
        _importedTargetPicker = new OptionButton { FitToLongestItem = false, ClipText = true, TooltipText = Loc.T("map.otherTaskForceTip", "Other task force of the same nation") };
        _importedPanel.AddChild(_importedTargetPicker);
        _importedMoveShipButton = new Button { Text = Loc.T("map.moveSelected", "Move selected ships to task force") };
        _importedMoveShipButton.Pressed += MoveImportedSelectionToTaskForce;
        _importedPanel.AddChild(_importedMoveShipButton);
        _importedPortPicker = new OptionButton { FitToLongestItem = false, ClipText = true, TooltipText = Loc.T("map.portTip", "Destination port (hot favourite ports are marked with a star)") };
        _importedPanel.AddChild(_importedPortPicker);
        _importedMovePortButton = new Button { Text = Loc.T("map.moveToPort", "Move selected ships to port (tonnage limit)") };
        _importedMovePortButton.Pressed += MoveImportedSelectionToPort;
        _importedPanel.AddChild(_importedMovePortButton);
        _importedRolePicker = new OptionButton { FitToLongestItem = false, ClipText = true };
        for (int role = 0; role <= 5; role++) _importedRolePicker.AddItem(OverviewRoleName(role));
        _importedPanel.AddChild(_importedRolePicker);
        _importedRoleButton = new Button { Text = Loc.T("map.setRole", "Set task force role") };
        _importedRoleButton.Pressed += SetImportedSelectionRole;
        _importedPanel.AddChild(_importedRoleButton);
        _importedPriorityPicker = new OptionButton { FitToLongestItem = false, ClipText = true };
        for (int priority = 0; priority <= 3; priority++) _importedPriorityPicker.AddItem(CampaignSimulation.RepairPriorityName(priority));
        _importedPanel.AddChild(_importedPriorityPicker);
        _importedPriorityButton = new Button { Text = Loc.T("map.setRepair", "Set task force repair priority") };
        _importedPriorityButton.Pressed += SetImportedSelectionPriority;
        _importedPanel.AddChild(_importedPriorityButton);
        _importedFavButton = new Button { Text = Loc.T("map.favPort", "Favourite / unfavourite port"), Visible = false };
        _importedFavButton.Pressed += ToggleImportedPortFavorite;
        _importedPanel.AddChild(_importedFavButton);
        _importedPanel.AddChild(new HSeparator());
        _importedOpponentPicker = new OptionButton { FitToLongestItem = false, ClipText = true, TooltipText = Loc.T("map.opponentTip", "Opponent nation") };
        _importedOpponentPicker.ItemSelected += _ => RefreshImportedBattleButton();
        _importedPanel.AddChild(_importedOpponentPicker);
        _importedCapPicker = new OptionButton { FitToLongestItem = false, ClipText = true, TooltipText = Loc.T("map.shipsPerSideTip", "Ships per side") };
        _importedCapPicker.AddItem(Loc.T("map.shipsPerSide3", "3 ships per side"));
        _importedCapPicker.SetItemMetadata(0, 3);
        _importedCapPicker.AddItem(Loc.T("map.shipsPerSide6", "6 ships per side"));
        _importedCapPicker.SetItemMetadata(1, 6);
        _importedCapPicker.AddItem(Loc.T("map.allSailable", "All sailable ships"));
        _importedCapPicker.SetItemMetadata(2, 0);
        _importedPanel.AddChild(_importedCapPicker);
        _importedBattleButton = new Button { Text = Loc.T("map.launchTactical", "Launch tactical battle") };
        _importedBattleButton.Pressed += LaunchImportedBattle;
        _importedPanel.AddChild(_importedBattleButton);

        // Bottom-left: event log card, as in the original.
        var logCard = new PanelContainer();
        logCard.AnchorLeft = 0f;
        logCard.AnchorTop = 1f;
        logCard.AnchorRight = 0f;
        logCard.AnchorBottom = 1f;
        logCard.OffsetLeft = 12f;
        logCard.OffsetTop = -172f;
        logCard.OffsetRight = 392f;
        logCard.OffsetBottom = -14f;
        logCard.GrowVertical = GrowDirection.Begin;
        frame.AddChild(logCard);
        var logBox = new VBoxContainer();
        logBox.AddThemeConstantOverride("separation", 4);
        logCard.AddChild(logBox);
        logBox.AddChild(Ui.Label(Loc.T("map.log", "Log"), 17, UiTheme.TextPrimary));
        logBox.AddChild(new HSeparator());
        _mapLogText = new RichTextLabel
        {
            BbcodeEnabled = true,
            ScrollFollowing = true,
            SelectionEnabled = true,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        _mapLogText.AddThemeFontSizeOverride("normal_font_size", 13);
        logBox.AddChild(_mapLogText);

        // Floating map cards hide labels underneath them (the Log, legend/minimap and right sidebar cards).
        _campaignChart.OverlayObstacles = () =>
        {
            var origin = _campaignChart.GetGlobalRect().Position;
            var obstacles = new System.Collections.Generic.List<Rect2>();
            void Add(Control? card)
            {
                if (card is null || !card.IsVisibleInTree()) return;
                var rect = card.GetGlobalRect();
                if (rect.Size.X <= 0f || rect.Size.Y <= 0f) return;
                obstacles.Add(new Rect2(rect.Position - origin, rect.Size));
            }
            Add(topLeft);
            Add(minimapCard);
            Add(right);
            Add(logCard);
            Add(_turnPanel);
            return obstacles;
        };
        RefreshMapLog();
        return frame;
    }

    /// <summary>Loads the vanilla world map once and shares it between the chart and the overview minimap.</summary>
    private VanillaWorldMap? LoadVanillaWorldMap()
    {
        if (_vanillaWorldMapTried) return _vanillaWorldMap;
        _vanillaWorldMapTried = true;
        try
        {
            _vanillaWorldMap = VanillaWorldMap.TryLoad(_assetsReader);
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[OpenUAD] Vanilla world map unavailable: {ex.Message}");
        }
        return _vanillaWorldMap;
    }

    /// <summary>Appends an event line to the map log, inferring period and category from its text.</summary>
    private void AppendMapLog(string entry)
    {
        if (string.IsNullOrWhiteSpace(entry)) return;
        _eventFeed.AddLine(entry);
        RefreshMapLog();
    }

    private void AppendMapLog(string category, string period, string text, bool important = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        _eventFeed.Add(period, category, text, important);
        RefreshMapLog();
    }

    private void ResetMapLog(string firstEntry, params string[] more)
    {
        _eventFeed.Clear();
        _lastPlayerSnapshot = null;
        if (!string.IsNullOrWhiteSpace(firstEntry)) _eventFeed.AddLine(firstEntry);
        foreach (string line in more)
            if (!string.IsNullOrWhiteSpace(line)) _eventFeed.AddLine(line);
        RefreshMapLog();
    }

    private void RefreshMapLog()
    {
        if (_mapLogText is null) return;
        _mapLogText.Text = _eventFeed.ToBbcode();
    }

    private void SelectImportedTaskForce(string id)
    {
        _selectedImportedTf = id;
        _selectedPlace = null;
        _selectedProvince = null;
        _importedOrderNote = null;
        if (_sim.ImportedTaskForces.FirstOrDefault(tf => tf.Id == id) is { } tf &&
            !_sim.Nations.Any(n => n.Id == tf.Nation && n.IsHuman))
        {
            for (int i = 0; i < _importedOpponentPicker.ItemCount; i++)
                if (_importedOpponentPicker.GetItemMetadata(i).AsString() == tf.Nation)
                {
                    _importedOpponentPicker.Select(i);
                    break;
                }
        }
        RefreshCampaignMap();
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
        _selectedImportedTf = null;
        _selectedProvince = null;
        RefreshCampaignMap();
    }

    private void SelectProvince(string id)
    {
        _selectedProvince = id;
        _selectedPlace = null;
        _selectedImportedTf = null;
        RefreshCampaignMap();
    }

    /// <summary>Makes the Campaign Map the tab the player lands on, so the map is the campaign hub.</summary>
    private void ShowCampaignMap()
    {
        for (int i = 0; i < _tabs.GetTabCount(); i++)
            if (_tabs.GetChild(i).Name == "Campaign Map") { _tabs.CurrentTab = i; return; }
    }

    /// <summary>The nation info card at the top-right of the map, as in the original's world view.</summary>
    private void RefreshMapInfoCard()
    {
        if (_mapInfoBox is null) return;
        Ui.ClearChildren(_mapInfoBox);
        var human = _sim.Nations.FirstOrDefault(n => n.IsHuman);
        if (human is null)
        {
            _mapInfoBox.AddChild(Ui.Label(Loc.T("overview.noPlayer", "No player nation.")));
            return;
        }
        var dt = _sim.CurrentDate;
        _mapInfoBox.AddChild(Ui.Label(human.DisplayName, 19, UiTheme.Accent));
        _mapInfoBox.AddChild(Ui.Label($"{dt:MMMM yyyy}", 0, UiTheme.TextSecondary));
        _mapInfoBox.AddChild(new HSeparator());
        int provinces = _sim.Provinces.Count(p => p.ControllerId == human.Id);
        _mapInfoBox.AddChild(Ui.KeyValueRow(Loc.T("map.provinces", "Provinces controlled"), provinces.ToString()));
        _mapInfoBox.AddChild(Ui.KeyValueRow(Loc.T("map.unrest", "Unrest"), $"{human.Unrest:F1}"));
        var afloat = human.Fleet.Where(s => !s.IsSunk).ToList();
        _mapInfoBox.AddChild(Ui.KeyValueRow(Loc.T("map.activeFleet", "Active fleet"),
            Loc.Format("map.activeFleetValue", "{0} ships", afloat.Count)));
        if (afloat.Count > 0)
        {
            string classes = string.Join(", ", afloat.GroupBy(s => s.ShipClass.ToUpperInvariant())
                .OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}"));
            var breakdown = Ui.Label(classes, UiTheme.FontSizeSmall, UiTheme.TextSecondary);
            breakdown.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _mapInfoBox.AddChild(breakdown);
        }
        _mapInfoBox.AddChild(Ui.KeyValueRow(Loc.T("map.building", "Building"), human.Shipyard.Count(o => o.MonthsRemaining > 0).ToString()));
        var fleetSummary = _sim.FleetSummary(human);
        _mapInfoBox.AddChild(Ui.KeyValueRow(Loc.T("map.taskForces", "Task forces"),
            Loc.Format("map.taskForcesValue", "{0} ({1} power)", fleetSummary.TaskForces, $"{fleetSummary.NavyPower:N0}")));
        _mapInfoBox.AddChild(Ui.KeyValueRow(Loc.T("map.submarines", "Submarines"),
            Loc.Format("map.submarinesValue", "{0} ({1} building)", fleetSummary.Submarines, fleetSummary.SubmarinesBuilding)));
        _mapInfoBox.AddChild(Ui.KeyValueRow(Loc.T("map.blockade", "Blockade"), human.IsBlockaded ? Loc.T("map.tradeBlockaded", "Trade blockaded") : fleetSummary.Blockades > 0 ? Loc.T("map.wagingBlockade", "Waging blockade") : Loc.T("map.none", "None")));
        int researched = human.Technologies.Count(t => t.IsResearched);
        _mapInfoBox.AddChild(Ui.KeyValueRow(Loc.T("map.technology", "Technology"), human.Technologies.Count > 0
            ? Loc.Format("map.researched", "{0}% researched",
                $"{100f * researched / human.Technologies.Count:F0}") : "—"));
        var bd = EconomyEngine.ComputeMonthlyBreakdown(human, _sim.Params);
        _mapInfoBox.AddChild(new HSeparator());
        _mapInfoBox.AddChild(Ui.KeyValueRow(Loc.T("map.monthlyBalance", "Monthly balance"), Ui.Signed(bd.NetMonthlyIncome)));
        _mapInfoBox.AddChild(Ui.KeyValueRow(Loc.T("map.navalFunds", "Naval funds"), $"${Ui.Money(human.Cash)}"));
    }

    private void RefreshMapProvince()
    {
        _campaignChart.SetSelectedProvince(_selectedProvince);
        if (_selectedProvince is null)
        {
            _mapProvince.Text = "";
            _mapProvince.Hide();
            return;
        }
        var prov = _sim.Provinces.FirstOrDefault(p => p.Id == _selectedProvince);
        string name = ProvinceName(_selectedProvince);
        if (prov is null)
        {
            _mapProvince.Text = Loc.Format("map.provinceTitle", "Province - {0}", name);
            _mapProvince.Show();
            return;
        }
        string controller = NationName(prov.ControllerId);
        string ops = "";
        var conquest = _sim.ConquestEvents.FirstOrDefault(c => c.Active && c.ProvinceId == prov.Id);
        if (conquest is not null) ops += "\n" + Loc.Format("map.operationShort",
            "Operation: {0} {1}/{2} months",
            conquest.IsRebellion ? Loc.T("map.rebellionLower", "rebellion")
                : Loc.T("map.navalInvasionLower", "naval invasion"),
            conquest.DurationCurrent, conquest.DurationTotal);
        var landBattle = _sim.ProvinceBattles.FirstOrDefault(b => b.Active && b.ProvinceId == prov.Id);
        if (landBattle is not null)
            ops += "\n" + Loc.Format("map.landBattleShort",
                "{0}: advance {1}%, supply {2}, entrenchment {3}, losses {4}/{5}",
                landBattle.IsRebellion ? Loc.T("overview.rebellion", "Rebellion")
                    : Loc.T("overview.landBattle", "Land battle"),
                $"{landBattle.AttackerAdvance:F0}", $"{landBattle.AttackerSupply:P0}",
                $"{landBattle.DefenderEntrenchment:P0}", landBattle.AttackerLosses, landBattle.DefenderLosses);
        string revolt = prov.RevoltChance > 0f
            ? Loc.Format("map.cooldown", "{0} (cooldown {1} mo)", $"{prov.RevoltChance:P0}", prov.RevoltCooldown) : "-";
        string ownerOf = NationName(prov.ControllerId);
        string tag = prov.HasPort ? Loc.T("map.coastalPort", "coastal port") : Loc.T("map.inland", "inland");
        _mapProvince.Text = Loc.Format("map.provinceCard",
            "Province - {0} ({1})\nController - {2}\nPopulation - {3}\nDevelopment - {4}\nRevolt risk - {5}",
            name, tag, ownerOf, $"{prov.Population:N0}", $"{prov.Development:F2}", revolt) + ops;
        _mapProvince.Show();
    }

    private string ProvinceName(string id)
    {
        if (_gameData?.GetTable("provinces") is { } provinces &&
            provinces.Rows.TryGetValue(id, out var row) && row is not null)
        {
            string name = row.GetValueOrDefault("nameUi", "").Trim();
            if (name.Length > 0) return name;
        }
        return id;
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
        _campaignChart.SetOwnerColors(OwnerColors());
        _campaignChart.SetFlagGovernments(OwnerGovernments());
        _campaignChart.SetMinefields(_sim.Minefields);
        if (_sim.FleetTheatre is null && HasImportedMapData())
        {
            RefreshImportedCampaignMap();
            return;
        }
        _importedPanel.Hide();
        RefreshMapInfoCard();
        RefreshMapProvince();
        if (_sim.FleetTheatre is not { } theatre || _sim.Nations.FirstOrDefault(n => n.IsHuman) is not { } player ||
            theatre.StationFor(player.Id) is not { } station)
        {
            _mapFleet.Text = Loc.T("map.noFleets", "No campaign fleets on this map");
            _mapRoute.Text = "";
            _mapDestination.Text = "";
            _mapPlaces.Hide();
            _mapWaypoints.Hide();
            _mapPatrol.Hide();
            _mapReturn.Hide();
            _mapCancel.Hide();
            _mapRival.Hide();
            _mapBlockades.Hide();
            _campaignChart.SetTerritories(Territories());
            _campaignChart.SetState(null, null, null, null);
            return;
        }

        if (!ReferenceEquals(_listedMap, theatre.Map))
        {
            _listedMap = theatre.Map;
            _selectedPlace = station.Route?.DestinationId ?? station.PatrolAreaId;
            _mapPlaces.Clear();
            _mapWaypoints.Clear();
            _mapWaypoints.AddItem(Loc.T("map.fastestRoute", "Fastest route"));
            foreach (var place in theatre.Map.Places)
            {
                _mapPlaces.AddItem(place.Name);
                _mapPlaces.SetItemMetadata(_mapPlaces.ItemCount - 1, place.Id);
                if (place.Kind == CampaignPlaceKind.SeaArea)
                {
                    _mapWaypoints.AddItem(Loc.Format("map.via", "Via {0}", place.Name));
                    _mapWaypoints.SetItemMetadata(_mapWaypoints.ItemCount - 1, place.Id);
                }
            }
            SelectWaypoint(station.Route?.WaypointId);
        }
        for (int i = 0; i < _mapPlaces.ItemCount; ++i)
            if (_mapPlaces.GetItemMetadata(i).AsString() == _selectedPlace) _mapPlaces.Select(i);
        _mapFleet.Text = FleetLocationText(theatre, station);
        _mapRoute.Text = station.Route is not null ? FleetRouteText(theatre, station)
            : Loc.T("map.holdingPosition", "Fleet holding position");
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
        string travel = preview is not null
            ? Loc.Format("map.travelTime", "Travel time - {0}", TravelTime(preview.Months))
            : placeSelected?.Id != station.LocationId ? ""
            : station.Route?.NextLocationId is null
                ? Loc.T("map.currentPosition", "Current position")
                : Loc.T("map.departurePoint", "Departure point for current passage");
        if (mayPlan && preview is null) travel = Loc.T("map.noRoute", "No route to this destination");
        if (placeSelected?.Id == station.Route?.DestinationId && station.Route?.WaypointId == SelectedWaypoint) travel = "";
        if (isPort)
        {
            string? ownerId = theatre.PortOwner(placeSelected!);
            string owner = _sim.Nations.Find(n => n.Id == ownerId)?.DisplayName ?? ownerId ??
                Loc.T("map.unassigned", "Unassigned");
            _mapDestination.Text = Loc.Format("map.owner", "Owner - {0}", owner) +
                (!dockAllowed ? "\n" + Loc.T("map.dockingUnavailable", "Docking unavailable")
                    : travel.Length > 0 ? $"\n{travel}" : "");
        }
        else _mapDestination.Text = travel;
        _mapDestination.Visible = _mapDestination.Text.Length > 0;
        _mapPlaces.Show();
        _mapPatrol.Show();
        _mapPatrol.Text = isPort ? Loc.T("map.dockAtPort", "Dock at selected port")
            : Loc.T("map.patrolArea", "Patrol selected area");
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
                ? $"{opponent.DisplayName} - {FleetLocationText(theatre, contact)}" + (route.Length > 0 ? $"\n{route}" : "")
                : Loc.Format("map.noSurvivingShips", "{0} - No surviving ships", opponent.DisplayName);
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
        _campaignChart.SetState(theatre, player.Id, _selectedPlace, preview ?? theatre.RemainingRoute(station), nationsWithShips,
            OwnTaskForceMarkers(theatre));
    }

    /// <summary>Non-station task forces plotted as their own map tokens (main national fleets keep the existing station token).</summary>
    private IReadOnlyList<CampaignChart.ImportedTaskForce> OwnTaskForceMarkers(FleetTheatre theatre)
    {
        var markers = new List<CampaignChart.ImportedTaskForce>();
        foreach (var taskForce in _sim.TaskForces.Where(t => !t.IsMain))
        {
            if (string.IsNullOrEmpty(taskForce.LocationId) || theatre.Map.FindPlace(taskForce.LocationId) is not { } place) continue;
            double lon = place.Longitude, lat = place.Latitude;
            double? destLon = null, destLat = null;
            if (taskForce.Route.Count > 0)
            {
                var next = theatre.Map.FindPlace(taskForce.Route[0]);
                if (next is not null)
                {
                    var passage = theatre.Map.FindPassage(taskForce.LocationId, next.Id);
                    int months = Math.Max(1, passage?.Months ?? 1);
                    float fraction = 1f - Math.Clamp(taskForce.LegMonthsRemaining, 0, months) / (float)months;
                    lon = place.Longitude + (next.Longitude - place.Longitude) * fraction;
                    lat = place.Latitude + (next.Latitude - place.Latitude) * fraction;
                }
                if (theatre.Map.FindPlace(taskForce.Route[^1]) is { } destination)
                {
                    destLon = destination.Longitude; destLat = destination.Latitude;
                }
            }
            markers.Add(new CampaignChart.ImportedTaskForce(taskForce.Id, taskForce.NationId, taskForce.Name, lon, lat,
                taskForce.NationId == _sim.Nations.FirstOrDefault(n => n.IsHuman)?.Id, taskForce.ShipNames.Count,
                destLon is not null ? lon : null, destLat is not null ? lat : null, destLon, destLat));
        }
        return markers;
    }

    private Dictionary<string, string> OwnerGovernments()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var nation in _sim.Nations)
            if (!nation.IsDisabled)
                result[nation.Id] = MissionFlags.GovernmentTag(nation.Government, nation.MainParty);
        return result;
    }

    /// <summary>Nation colours from the game's players table for map flags, with a fallback palette.</summary>
    private Dictionary<string, Color> OwnerColors()
    {
        var colors = new Dictionary<string, Color>(StringComparer.Ordinal);
        if (_gameData?.GetTable("players") is { } players)
        {
            foreach (var id in players.Order)
            {
                string hex = players.GetCell(id, "color")?.Trim() ?? "";
                if (hex.Length == 6 && Color.HtmlIsValid(hex)) colors[id] = Color.FromHtml(hex);
            }
        }
        Color[] fallback =
        {
            new("#b4493a"), new("#3f7a9a"), new("#c08d3c"), new("#5d8a5a"), new("#8a5c9a"),
            new("#b06a4a"), new("#4f8f8a"), new("#9a9a4a"), new("#7a6aa0"), new("#aa4f78"),
        };
        int index = 0;
        foreach (var nation in _sim.Nations)
            if (!colors.ContainsKey(nation.Id)) colors[nation.Id] = fallback[index++ % fallback.Length];
        return colors;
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
            string name = row.GetValueOrDefault("nameUi", "").Trim();
            if (name.Length == 0) name = id;
            territories.Add(new CampaignChart.Territory(id, name, longitude, latitude, color));
        }
        return territories.ToArray();
    }

    private static string ImportedPriorityName(int priority) => priority switch
    {
        0 => Loc.T("map.priority.low", "Low"),
        2 => Loc.T("map.priority.high", "High"),
        3 => Loc.T("map.priority.veryHigh", "Very High"),
        _ => Loc.T("map.priority.medium", "Medium"),
    };

    private string BlockadeText(string attackerId, string defenderId)
    {
        string attacker = _sim.Nations.Find(nation => nation.Id == attackerId)?.DisplayName ?? attackerId;
        string defender = _sim.FleetTheatre?.StationFor(defenderId)?.HomePort ??
            _sim.Nations.Find(nation => nation.Id == defenderId)?.DisplayName ?? defenderId;
        return Loc.Format("map.blockadeLine", "{0} blockades {1}", attacker, defender);
    }

    private static Label ChartLabel(Control parent, int size = 15)
    {
        var label = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        label.AddThemeFontSizeOverride("font_size", size);
        parent.AddChild(label);
        return label;
    }

    private bool HasImportedMapData() =>
        _gameData is not null && (_sim.ImportedPorts.Count > 0 || _sim.ImportedSeaAreas.Count > 0 || _sim.ImportedTaskForces.Count > 0);

    private static bool CanSailImported(FleetShip s) =>
        !s.IsSunk && s.Condition > 0f &&
        s.ImportedState is null or { Status: SavedVesselStatus.InPort or SavedVesselStatus.AtSea };

    private (List<CampaignChart.ImportedPlace> Places, List<CampaignChart.ImportedTaskForce> TaskForces,
        Dictionary<string, SavedPort> PortsById, Dictionary<string, SavedSeaArea> AreasById) BuildImportedMapModel()
    {
        var places = new List<CampaignChart.ImportedPlace>();
        var placeCoords = new Dictionary<string, (double Lon, double Lat)>(StringComparer.Ordinal);
        var portOwners = new Dictionary<string, string>(StringComparer.Ordinal);
        var provinceHolders = _sim.Provinces.ToDictionary(p => p.Id, p => p.ControllerId, StringComparer.Ordinal);
        var portsById = _sim.ImportedPorts.GroupBy(p => p.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var areasById = _sim.ImportedSeaAreas.GroupBy(a => a.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        static bool TryCoord(OpenUad.Data.CsvTable? table, string id, out double lat, out double lon, out string name)
        {
            lat = 0; lon = 0; name = id;
            if (table?.Rows.TryGetValue(id, out var row) != true || row is null) return false;
            name = row.GetValueOrDefault("nameUi", "").Trim();
            if (name.Length == 0) name = id;
            return double.TryParse(row.GetValueOrDefault("latitude", ""), System.Globalization.NumberStyles.Float,
                       System.Globalization.CultureInfo.InvariantCulture, out lat) &&
                   double.TryParse(row.GetValueOrDefault("longitude", ""), System.Globalization.NumberStyles.Float,
                       System.Globalization.CultureInfo.InvariantCulture, out lon) &&
                   double.IsFinite(lat) && double.IsFinite(lon) && Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180;
        }

        var portsTable = _gameData?.GetTable("ports");
        var areasTable = _gameData?.GetTable("areas");
        foreach (var port in portsById.Values)
        {
            if (!TryCoord(portsTable, port.Id, out double lat, out double lon, out string name)) continue;
            string? owner = port.ProvinceId is not null ? provinceHolders.GetValueOrDefault(port.ProvinceId) : null;
            places.Add(new CampaignChart.ImportedPlace(port.Id, name, CampaignPlaceKind.Port, lon, lat, owner));
            placeCoords[port.Id] = (lon, lat);
            if (owner is not null) portOwners[port.Id] = owner;
        }
        foreach (var area in areasById.Values)
        {
            if (TryCoord(areasTable, area.Id, out double lat, out double lon, out string name))
            {
                places.Add(new CampaignChart.ImportedPlace(area.Id, name, CampaignPlaceKind.SeaArea, lon, lat));
                placeCoords[area.Id] = (lon, lat);
            }
            else if (area.ProvinceIds.Count > 0 && _gameData?.GetTable("provinces") is { } provTable)
            {
                double sumLat = 0, sumLon = 0; int count = 0;
                foreach (string pid in area.ProvinceIds)
                {
                    if (!TryCoord(provTable, pid, out double pLat, out double pLon, out _)) continue;
                    sumLat += pLat; sumLon += pLon; count++;
                }
                if (count > 0)
                {
                    places.Add(new CampaignChart.ImportedPlace(area.Id, area.Id, CampaignPlaceKind.SeaArea, sumLon / count, sumLat / count));
                    placeCoords[area.Id] = (sumLon / count, sumLat / count);
                }
            }
        }

        string? playerId = _sim.Nations.FirstOrDefault(n => n.IsHuman)?.Id;
        var nations = _sim.Nations.ToDictionary(n => n.Id, n => n.DisplayName, StringComparer.Ordinal);
        var taskForces = new List<CampaignChart.ImportedTaskForce>();
        foreach (var tf in _sim.ImportedTaskForces)
        {
            if (tf.VesselIds.Count == 0) continue;
            (double Lon, double Lat)? origin = null;
            if (!string.IsNullOrEmpty(tf.OriginPort) && placeCoords.TryGetValue(tf.OriginPort, out var originPort)) origin = originPort;
            else if (!string.IsNullOrEmpty(tf.Origin) && placeCoords.TryGetValue(tf.Origin, out var originPlace)) origin = originPlace;
            (double Lon, double Lat)? destination = !string.IsNullOrEmpty(tf.Destination) && placeCoords.TryGetValue(tf.Destination, out var dest) ? dest : null;
            origin ??= destination;
            if (origin is not { } start) continue;
            // While a force is moving along its route, place its marker partway between its origin and destination.
            double lon = start.Lon, lat = start.Lat;
            float progress = tf.Path.Count > 1 && tf.PathIndex > 0
                ? Math.Clamp(tf.PathIndex / (float)(tf.Path.Count - 1), 0f, 1f) : 0f;
            if (destination is { } end && progress > 0f)
            {
                double lonDelta = ((end.Lon - start.Lon + 540.0) % 360.0) - 180.0;
                lon = start.Lon + lonDelta * progress;
                lat = start.Lat + (end.Lat - start.Lat) * progress;
            }
            string nationName = nations.GetValueOrDefault(tf.Nation, tf.Nation);
            taskForces.Add(new CampaignChart.ImportedTaskForce(tf.Id, tf.Nation,
                Loc.Format("map.importedTfName", "{0} TF", nationName), lon, lat,
                tf.Nation == playerId, tf.VesselIds.Count,
                destination is null ? null : start.Lon, destination is null ? null : start.Lat,
                destination?.Lon, destination?.Lat));
        }
        return (places, taskForces, portsById, areasById);
    }

    /// <summary>Orders the selected imported task force to the chosen destination on the imported campaign map.</summary>
    private void OrderImportedMovement()
    {
        if (_selectedImportedTf is not { } forceId || _importedDestPicker.ItemCount == 0) return;
        string destinationId = _importedDestPicker.GetItemMetadata(_importedDestPicker.Selected).AsString();
        string destinationName = _importedDestPicker.GetItemText(_importedDestPicker.Selected);
        if (_sim.OrderImportedTaskForce(forceId, destinationId) is { } problem)
        {
            _importedOrderNote = problem;
            RefreshImportedCampaignMap();
            return;
        }
        var ordered = _sim.ImportedTaskForces.FirstOrDefault(f => f.Id == forceId);
        int months = ordered is null ? 0 : Math.Max(0, ordered.Path.Count - 1 - ordered.PathIndex);
        _importedOrderNote = Loc.Format("map.importedOrdered", "Ordered to {0} - about {1} month{2}.",
            destinationName, months, months == 1 ? "" : "s");
        UiSfx.Click(this);
        RefreshAllViews();
    }

    private void RefreshImportedCampaignMap()
    {
        RefreshMapInfoCard();
        RefreshMapProvince();
        var (places, taskForces, portsById, areasById) = BuildImportedMapModel();
        var player = _sim.Nations.FirstOrDefault(n => n.IsHuman);
        _mapPlaces.Hide();
        _mapWaypoints.Hide();
        _mapPatrol.Hide();
        _mapReturn.Hide();
        _mapCancel.Hide();
        _mapRival.Hide();
        _mapBlockades.Hide();
        _importedPanel.Show();

        string favSignature = string.Join(",", portsById.Values.Where(p => p.IsFavorite).Select(p => p.Id).OrderBy(id => id, StringComparer.Ordinal));
        if (_importedTaskForceCount != taskForces.Count || _importedTurn != _sim.CurrentTurn || _importedFavoriteSignature != favSignature)
        {
            _importedTaskForceCount = taskForces.Count;
            _importedTurn = _sim.CurrentTurn;
            _importedFavoriteSignature = favSignature;
            _importedPlacePicker.Clear();
            foreach (var p in places.OrderBy(p => p.Name, StringComparer.Ordinal))
            {
                string star = p.Kind == CampaignPlaceKind.Port && portsById.TryGetValue(p.Id, out var favPort) && favPort.IsFavorite ? " *" : "";
                string placeTag = p.Kind == CampaignPlaceKind.Port
                    ? Loc.Format("map.importedPortTag", "[Port] {0}", p.Name)
                    : Loc.Format("map.importedSeaTag", "[Sea] {0}", p.Name);
                _importedPlacePicker.AddItem(placeTag + star);
                _importedPlacePicker.SetItemMetadata(_importedPlacePicker.ItemCount - 1, p.Id);
            }
            _importedTfPicker.Clear();
            foreach (var tf in taskForces.OrderByDescending(t => t.IsPlayer).ThenByDescending(t => t.ShipCount))
            {
                _importedTfPicker.AddItem($"{tf.Name} ({tf.ShipCount})");
                _importedTfPicker.SetItemMetadata(_importedTfPicker.ItemCount - 1, tf.Id);
            }
            _importedDestPicker.Clear();
            foreach (var p in places.Where(p => _sim.IsChartedImportedDestination(p.Id)).OrderBy(p => p.Name, StringComparer.Ordinal))
            {
                _importedDestPicker.AddItem(p.Kind == CampaignPlaceKind.Port
                    ? Loc.Format("map.importedPortTag", "[Port] {0}", p.Name)
                    : Loc.Format("map.importedSeaTag", "[Sea] {0}", p.Name));
                _importedDestPicker.SetItemMetadata(_importedDestPicker.ItemCount - 1, p.Id);
            }
            if (_importedDestPicker.ItemCount > 0 && _importedDestPicker.Selected < 0) _importedDestPicker.Select(0);
            _importedOpponentPicker.Clear();
            var warNations = _sim.Relations.Where(r => r.AtWar && player is not null && (r.NationA == player.Id || r.NationB == player.Id))
                .Select(r => r.NationA == player!.Id ? r.NationB : r.NationA).ToHashSet(StringComparer.Ordinal);
            foreach (var n in _sim.Nations.Where(n => !n.IsHuman && n.IsMajorPower && n.Fleet.Any(CanSailImported))
                .OrderByDescending(n => warNations.Contains(n.Id)).ThenBy(n => n.DisplayName, StringComparer.Ordinal))
            {
                int ready = n.Fleet.Count(CanSailImported);
                string warTag = warNations.Contains(n.Id) ? Loc.T("map.importedWarTag", " [WAR]") : "";
                _importedOpponentPicker.AddItem(Loc.Format("map.importedOpponentItem", "{0}{1} - {2}",
                    n.DisplayName, warTag, ready));
                _importedOpponentPicker.SetItemMetadata(_importedOpponentPicker.ItemCount - 1, n.Id);
            }
            if (_selectedImportedTf is not null && taskForces.All(t => t.Id != _selectedImportedTf))
                _selectedImportedTf = null;
            if (_selectedImportedTf is null &&
                (taskForces.FirstOrDefault(item => item.IsPlayer).Id ?? taskForces.OrderByDescending(t => t.ShipCount).FirstOrDefault().Id) is { } firstChoice)
                _selectedImportedTf = firstChoice;
        }

        for (int i = 0; i < _importedPlacePicker.ItemCount; i++)
            if (_importedPlacePicker.GetItemMetadata(i).AsString() == _selectedPlace) _importedPlacePicker.Select(i);
        for (int i = 0; i < _importedTfPicker.ItemCount; i++)
            if (_importedTfPicker.GetItemMetadata(i).AsString() == _selectedImportedTf) _importedTfPicker.Select(i);

        int portCount = places.Count(p => p.Kind == CampaignPlaceKind.Port);
        int seaCount = places.Count(p => p.Kind == CampaignPlaceKind.SeaArea);
        _mapFleet.Text = Loc.Format("map.importedSummary", "Imported map - {0} ports - {1} sea areas",
            portCount, seaCount);
        _mapRoute.Text = Loc.Format("map.importedPlotted", "{0} task forces plotted ({1} yours)",
            taskForces.Count, taskForces.Count(t => t.IsPlayer));
        _mapDestination.Text = "";
        _mapDestination.Hide();

        var names = places.ToDictionary(p => p.Id, p => p.Name, StringComparer.Ordinal);
        string PlaceName(string? id) => id is { Length: > 0 } key && names.TryGetValue(key, out var placeName) ? placeName : id ?? "—";
        var lines = new List<string>();
        if (_selectedImportedTf is not null && _sim.ImportedTaskForces.FirstOrDefault(t => t.Id == _selectedImportedTf) is { } selectedTf)
        {
            string nationName = _sim.Nations.Find(n => n.Id == selectedTf.Nation)?.DisplayName ?? selectedTf.Nation;
            lines.Add(Loc.Format("map.importedTfHeader", "{0} task force - {1} ships",
                nationName, selectedTf.VesselIds.Count));
            if (!string.IsNullOrEmpty(selectedTf.OriginPort))
                lines.Add(Loc.Format("map.importedPort", "Port: {0}", PlaceName(selectedTf.OriginPort)));
            else if (!string.IsNullOrEmpty(selectedTf.Origin))
                lines.Add(Loc.Format("map.importedOrigin", "Origin: {0}", PlaceName(selectedTf.Origin)));
            if (!string.IsNullOrEmpty(selectedTf.Destination))
                lines.Add(Loc.Format("map.importedDestination", "Destination: {0}", PlaceName(selectedTf.Destination)));
            if (selectedTf.Path.Count > 1 && selectedTf.PathIndex >= 0 && selectedTf.PathIndex < selectedTf.Path.Count - 1)
            {
                int months = selectedTf.Path.Count - 1 - selectedTf.PathIndex;
                lines.Add(Loc.Format("map.importedUnderway", "Under way - about {0} month{1} to go",
                    months, months == 1 ? "" : "s"));
            }
        }
        else if (_selectedPlace is not null && places.FirstOrDefault(p => p.Id == _selectedPlace) is { Id: not null } sel)
        {
            lines.Add($"{sel.Name} ({sel.Kind})");
            if (sel.OwnerId is { } oid)
                lines.Add(Loc.Format("map.importedOwner", "Owner: {0}",
                    _sim.Nations.Find(n => n.Id == oid)?.DisplayName ?? oid));
            if (portsById.TryGetValue(sel.Id, out var sp))
            {
                lines.Add(Loc.Format("map.importedVessels", "Vessels: {0} - Subs: {1}",
                    sp.VesselCount, sp.SubmarineCount));
                if (sp.EffectiveCapacity is { } cap)
                    lines.Add(Loc.Format("map.importedCapacity", "Capacity: {0}", $"{cap:N0}"));
            }
            else if (areasById.TryGetValue(sel.Id, out var sa))
            {
                lines.Add(Loc.Format("map.importedProvinces", "Provinces: {0}", sa.ProvinceIds.Count));
            }
        }
        if (taskForces.Count == 0) lines.Add(Loc.T("map.noImportedTf", "No task forces at sea in this save."));
        // Region forces and VP flags for the selected place (or the selected force's destination).
        string? regionPlace = _selectedPlace;
        if (regionPlace is null && _selectedImportedTf is not null &&
            _sim.ImportedTaskForces.FirstOrDefault(t => t.Id == _selectedImportedTf) is { } regionTf)
            regionPlace = regionTf.Destination ?? regionTf.Origin ?? regionTf.OriginPort;
        if (regionPlace is not null && names.ContainsKey(regionPlace))
        {
            var region = _sim.ImportedRegion(regionPlace);
            lines.Add(Loc.Format("map.importedRegion", "Region: {0} ports, {1} provinces",
                region.Ports, region.Provinces));
            foreach (string flag in region.Flags) lines.Add(flag);
        }
        if (!string.IsNullOrEmpty(_importedOrderNote)) lines.Add(_importedOrderNote);
        _importedDetails.Text = string.Join("\n", lines);
        bool canOrder = _sim.IsAtTurnBoundary && !_sim.HasPendingFleetBattle && _selectedImportedTf is not null &&
            _sim.ImportedTaskForces.Any(f => f.Id == _selectedImportedTf) && _importedDestPicker.ItemCount > 0;
        _importedDestPicker.Disabled = !canOrder;
        _importedMoveButton.Disabled = !canOrder;
        RefreshImportedFleetControls(places, portsById, lines.Count > 0 && _sim.Nations.FirstOrDefault(n => n.IsHuman) is not null);
        RefreshImportedBattleButton();
        _campaignChart.SetTerritories(Territories());
        _campaignChart.SetImportedState(places, taskForces, _selectedPlace, _selectedImportedTf);
    }

    private IReadOnlyList<string> CheckedImportedShipIds()
    {
        if (_importedShipList is null) return Array.Empty<string>();
        return _importedShipList.GetChildren().OfType<CheckBox>()
            .Where(cb => cb.ButtonPressed && cb.HasMeta("vessel"))
            .Select(cb => cb.GetMeta("vessel").AsString()).Where(id => id.Length > 0).ToArray();
    }

    private void RefreshImportedFleetControls(List<CampaignChart.ImportedPlace> places,
        Dictionary<string, SavedPort> portsById, bool hasPlayer)
    {
        if (_importedShipList is null) return;
        var selectedForce = _selectedImportedTf is null ? null : _sim.ImportedTaskForces.FirstOrDefault(t => t.Id == _selectedImportedTf);
        string shipSignature = selectedForce is null ? "" : $"{selectedForce.Id}:{string.Join(",", selectedForce.VesselIds)}";
        if (shipSignature != _importedShipSignature)
        {
            _importedShipSignature = shipSignature;
            foreach (Node child in _importedShipList.GetChildren()) child.QueueFree();
            if (selectedForce is not null)
            {
                var nation = _sim.Nations.FirstOrDefault(n => n.Id == selectedForce.Nation);
                foreach (string vesselId in selectedForce.VesselIds)
                {
                    var ship = nation?.Fleet.FirstOrDefault(s => s.ImportedState?.VesselId == vesselId);
                    string label = ship is null ? vesselId : $"{ship.Name} ({ship.ShipClass.ToUpperInvariant()}, {ship.Spec.Tonnage:N0} t)";
                    var check = new CheckBox { Text = label, ButtonPressed = false };
                    check.SetMeta("vessel", vesselId);
                    _importedShipList.AddChild(check);
                }
                if (selectedForce.VesselIds.Count == 0)
                    _importedShipList.AddChild(Ui.Label(Loc.T("map.noShipsInTf", "No ships in this task force."), 11, UiTheme.TextSecondary));
            }
        }
        // Other task forces of the same nation as the selected force.
        string? previousTarget = _importedTargetPicker.ItemCount > 0 ? _importedTargetPicker.GetItemMetadata(_importedTargetPicker.Selected).AsString() : null;
        _importedTargetPicker.Clear();
        if (selectedForce is not null)
            foreach (var target in _sim.ImportedTaskForces.Where(f => f.Id != selectedForce.Id && f.Nation == selectedForce.Nation))
            {
                _importedTargetPicker.AddItem($"{target.Id} ({target.VesselIds.Count})");
                _importedTargetPicker.SetItemMetadata(_importedTargetPicker.ItemCount - 1, target.Id);
                if (target.Id == previousTarget) _importedTargetPicker.Select(_importedTargetPicker.ItemCount - 1);
            }
        if (_importedTargetPicker.ItemCount > 0 && _importedTargetPicker.Selected < 0) _importedTargetPicker.Select(0);
        // Ports list with favourites marked; only ports owned by the selected nation are dockable targets.
        string? previousPort = _importedPortPicker.ItemCount > 0 ? _importedPortPicker.GetItemMetadata(_importedPortPicker.Selected).AsString() : null;
        _importedPortPicker.Clear();
        var placeNames = places.ToDictionary(p => p.Id, p => p.Name, StringComparer.Ordinal);
        foreach (var port in portsById.Values.OrderBy(p => placeNames.GetValueOrDefault(p.Id, p.Id), StringComparer.Ordinal))
        {
            _importedPortPicker.AddItem($"{(port.IsFavorite ? "* " : "")}{placeNames.GetValueOrDefault(port.Id, port.Id)}" +
                (port.EffectiveCapacity is int cap ? $" ({_sim.ImportedPortOccupancy(port.Id):N0}/{cap:N0} t)" : ""));
            _importedPortPicker.SetItemMetadata(_importedPortPicker.ItemCount - 1, port.Id);
            if (port.Id == previousPort) _importedPortPicker.Select(_importedPortPicker.ItemCount - 1);
        }
        if (_importedPortPicker.ItemCount > 0 && _importedPortPicker.Selected < 0) _importedPortPicker.Select(0);
        bool canEdit = _sim.IsAtTurnBoundary && !_sim.HasPendingFleetBattle && hasPlayer && selectedForce is not null &&
            selectedForce.Nation == _sim.Nations.FirstOrDefault(n => n.IsHuman)?.Id;
        bool hasChecked = CheckedImportedShipIds().Count > 0 && canEdit;
        foreach (var control in new[] { _importedSplitButton, _importedMoveShipButton, _importedMovePortButton, _importedRoleButton, _importedPriorityButton })
            control.Disabled = !canEdit;
        _importedSplitButton.Disabled = !hasChecked || selectedForce is null || selectedForce.VesselIds.Count < 2;
        _importedMoveShipButton.Disabled = !hasChecked || _importedTargetPicker.ItemCount == 0;
        _importedMovePortButton.Disabled = !hasChecked || _importedPortPicker.ItemCount == 0;
        _importedRolePicker.Disabled = !canEdit;
        _importedPriorityPicker.Disabled = !canEdit;
        if (selectedForce is not null)
        {
            _importedPriorityPicker.Select(Math.Clamp(selectedForce.RepairPriority, 0, 3));
            var nation = _sim.Nations.FirstOrDefault(n => n.Id == selectedForce.Nation);
            var firstShip = nation?.Fleet.FirstOrDefault(s => selectedForce.VesselIds.Contains(s.ImportedState?.VesselId ?? ""));
            _importedRolePicker.Select(Math.Clamp(firstShip?.ImportedState?.Role ?? 0, 0, 5));
        }
        var selectedPort = _selectedPlace is not null && portsById.TryGetValue(_selectedPlace, out var p) ? p : null;
        _importedFavButton.Visible = selectedPort is not null;
        _importedFavButton.Text = selectedPort is { IsFavorite: true }
            ? Loc.T("map.removeFavourite", "Remove port favourite")
            : Loc.T("map.markFavourite", "Mark port as favourite");
    }

    private void ApplyImportedFleetEdit(bool ok, string? problem, string successNote)
    {
        _importedOrderNote = ok ? successNote : problem ?? Loc.T("map.operationRefused", "Operation refused.");
        RefreshAllViews();
    }

    private void SplitImportedSelection()
    {
        if (_selectedImportedTf is not { } forceId) return;
        bool ok = _sim.TrySplitImportedTaskForce(forceId, CheckedImportedShipIds(), out string? newId, out string? problem);
        if (ok) _selectedImportedTf = newId;
        _importedShipSignature = "";
        ApplyImportedFleetEdit(ok, problem, Loc.Format("map.splitInto", "Split into {0}.", newId ?? ""));
    }

    private void MoveImportedSelectionToTaskForce()
    {
        if (_selectedImportedTf is not { } forceId || _importedTargetPicker.ItemCount == 0) return;
        string targetId = _importedTargetPicker.GetItemMetadata(_importedTargetPicker.Selected).AsString();
        bool ok = _sim.TryMoveImportedShips(forceId, targetId, CheckedImportedShipIds(), out string? problem);
        _importedShipSignature = "";
        ApplyImportedFleetEdit(ok, problem, Loc.Format("map.movedShipsTf", "Moved ships to {0}.", targetId));
    }

    private void MoveImportedSelectionToPort()
    {
        if (_selectedImportedTf is not { } forceId || _importedPortPicker.ItemCount == 0) return;
        string portId = _importedPortPicker.GetItemMetadata(_importedPortPicker.Selected).AsString();
        bool ok = _sim.TryMoveImportedShipsToPort(forceId, portId, CheckedImportedShipIds(), out string? problem);
        _importedShipSignature = "";
        ApplyImportedFleetEdit(ok, problem, Loc.Format("map.movedShipsPort", "Moved ships to port {0}.", portId));
    }

    private void SetImportedSelectionRole()
    {
        if (_selectedImportedTf is not { } forceId) return;
        int role = _importedRolePicker.Selected;
        bool ok = _sim.TrySetImportedTaskForceRole(forceId, role, out string? problem);
        ApplyImportedFleetEdit(ok, problem, Loc.Format("map.roleSet", "Task force role set to {0}.",
            OverviewRoleName(role)));
    }

    private void SetImportedSelectionPriority()
    {
        if (_selectedImportedTf is not { } forceId) return;
        int priority = _importedPriorityPicker.Selected;
        bool ok = _sim.TrySetImportedTaskForceRepairPriority(forceId, priority, out string? problem);
        ApplyImportedFleetEdit(ok, problem, Loc.Format("map.repairPrioritySet",
            "Task force repair priority set to {0}.", ImportedPriorityName(priority)));
    }

    private void ToggleImportedPortFavorite()
    {
        if (_selectedPlace is not { } placeId) return;
        var port = _sim.ImportedPorts.FirstOrDefault(p => p.Id == placeId);
        if (port is null) return;
        bool favorite = !port.IsFavorite;
        bool ok = _sim.SetImportedPortFavorite(placeId, favorite, out string? problem);
        ApplyImportedFleetEdit(ok, problem, favorite
            ? Loc.Format("map.favouriteMarked", "Marked {0} as favourite.", placeId)
            : Loc.Format("map.favouriteRemoved", "Removed {0} from favourites.", placeId));
    }

    private void RefreshImportedBattleButton()
    {
        var player = _sim.Nations.FirstOrDefault(n => n.IsHuman);
        bool ready = _battle is not null && _battleRules is not null && _sim.IsAtTurnBoundary &&
                     player is not null && player.Fleet.Any(CanSailImported) && _importedOpponentPicker.ItemCount > 0;
        _importedBattleButton.Disabled = !ready;
    }

    private void LaunchImportedBattle()
    {
        if (_battle is null || _battleRules is null || !_sim.IsAtTurnBoundary) return;
        var player = _sim.Nations.FirstOrDefault(n => n.IsHuman);
        if (player is null || _importedOpponentPicker.ItemCount == 0) return;
        string oppId = _importedOpponentPicker.GetItemMetadata(_importedOpponentPicker.Selected).AsString();
        var opponent = _sim.Nations.FirstOrDefault(n => n.Id == oppId);
        if (opponent is null) return;

        int cap = _importedCapPicker.GetItemMetadata(_importedCapPicker.Selected).AsInt32();
        var selectedTf = _selectedImportedTf is not null ? _sim.ImportedTaskForces.FirstOrDefault(t => t.Id == _selectedImportedTf) : null;
        var playerPreferred = selectedTf is not null && selectedTf.Nation == player.Id
            ? selectedTf.VesselIds.ToHashSet(StringComparer.Ordinal) : null;
        var oppPreferred = selectedTf is not null && selectedTf.Nation == opponent.Id
            ? selectedTf.VesselIds.ToHashSet(StringComparer.Ordinal) : null;

        List<FleetShip> PickShips(NationState nation, HashSet<string>? preferred)
        {
            var sailable = nation.Fleet.Where(CanSailImported)
                .OrderByDescending(s => preferred?.Contains(s.Name) == true)
                .ThenByDescending(s => s.Spec.Tonnage)
                .ToList();
            return cap > 0 ? sailable.Take(cap).ToList() : sailable;
        }

        var playerSlice = PickShips(player, playerPreferred);
        var oppSlice = PickShips(opponent, oppPreferred);
        if (playerSlice.Count == 0 || oppSlice.Count == 0) return;

        var keepP = player.Fleet.ToList();
        var keepO = opponent.Fleet.ToList();
        FleetEngagement? encounter;
        try
        {
            player.Fleet.Clear(); player.Fleet.AddRange(playerSlice);
            opponent.Fleet.Clear(); opponent.Fleet.AddRange(oppSlice);
            encounter = _sim.BeginFleetBattle(player, opponent, _battleRules, 6000f, (ulong)(_sim.CurrentTurn + 1));
        }
        finally
        {
            player.Fleet.Clear(); player.Fleet.AddRange(keepP);
            opponent.Fleet.Clear(); opponent.Fleet.AddRange(keepO);
        }
        if (encounter is null) return;

        _enemyNation = opponent;
        try
        {
            _battle.BattleKind = "campaign";
        _battle.StandaloneEngagement = false;
        _battle.CanSaveBattle = false;
        _battle.StartFleetBattle(encounter, _fleetOutfits);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or KeyNotFoundException)
        {
            _sim.CancelUnstartedFleetBattle(encounter);
            _battleLog.Text = $"Cannot open the tactical battle: {ex.Message}";
            return;
        }

        int tacticalTab = _battle.GetIndex();
        _tabs.CurrentTab = tacticalTab;
        for (int i = 0; i < _tabs.GetTabCount(); i++)
            if (i != tacticalTab) _tabs.SetTabDisabled(i, true);
        RefreshAllViews();
    }

    private static void AddLegend(Control parent, string label, string color)
    {
        var entry = new Label { Text = $"●  {label}" };
        entry.AddThemeColorOverride("font_color", new Color(color));
        parent.AddChild(entry);
    }
}
