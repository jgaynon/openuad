using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenUad.Core;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Client.Godot;

public partial class MainShell
{
    private bool _demoCampaign;
    private const double DemoCruiserCost = 400_000d;
    private Button? _demoShipOrderButton;
    private MenuButton? _newDemoButton;
    private ConfirmationDialog _confirmDemo = null!;
    private DemoScenario? _requestedDemo;

    private sealed record DemoScenario(string Name, string OpponentId, string OpponentName, string OpponentProvinceId,
        string PlayerPort, string OpponentPort, string PatrolArea);

    private static readonly DemoScenario[] DemoScenarios =
    {
        new("North Sea", "germany", "Germany", "home_de", NorthSeaCampaignMap.WesternPort,
            NorthSeaCampaignMap.EasternPort, NorthSeaCampaignMap.NorthSea),
        new("Western Pacific", "japan", "Japan", "home_jp", "hong-kong", "yokosuka", "philippine-sea"),
    };

    private static CampaignSimulation CreateSyntheticCampaign(ParamStore parameters, DemoScenario scenario, bool standalone = false)
    {
        var campaign = new CampaignSimulation(1900, CampaignDifficulty.Normal, parameters,
            new OpenUadRuleset(PeaceAfterFleetDefeat: standalone, FleetPositionBlockades: standalone));
        var britain = new NationState("britain", "Britain", isHuman: true, 250_000, 12_000_000) { TechBudgetPercent = 12f };
        britain.Technologies.Add(new TechState("hull_dreadnought", "hulls", 1900, 1, cost: 1.0f));
        britain.Technologies.Add(new TechState("boiler_oil", "engines", 1901, 1, cost: 1.2f));
        var opponent = new NationState(scenario.OpponentId, scenario.OpponentName, isHuman: false, 200_000, 10_000_000)
            { TechBudgetPercent = 10f };
        opponent.Technologies.Add(new TechState("hull_dreadnought", "hulls", 1900, 1, cost: 1.0f));
        campaign.Nations.Add(britain);
        campaign.Nations.Add(opponent);
        campaign.Provinces.Add(new ProvinceState("home_uk", britain.Id, 40_000_000, 8f));
        campaign.Provinces.Add(new ProvinceState(scenario.OpponentProvinceId, opponent.Id, 50_000_000, 7f));
        campaign.Relations.Add(new DiplomaticRelation(britain.Id, opponent.Id) { Tension = 45f });
        return campaign;
    }

    private void BuildDemoScenarioMenu(HBoxContainer row)
    {
        var menu = new MenuButton { Text = "New demo" };
        _newDemoButton = menu;
        row.AddChild(menu);
        _confirmDemo = new ConfirmationDialog { Title = "Start a new demo", OkButtonText = "Start demo" };
        AddChild(_confirmDemo);
        var popup = menu.GetPopup();
        for (int i = 0; i < DemoScenarios.Length; i++) popup.AddItem(DemoScenarios[i].Name, i);
        popup.IdPressed += id =>
        {
            if (!_sim.IsAtTurnBoundary) return;
            _requestedDemo = DemoScenarios[(int)id];
            _confirmDemo.DialogText = $"Start {_requestedDemo.Name}? Unsaved progress in the current demo will be lost.";
            _confirmDemo.PopupCentered();
        };
        _confirmDemo.Canceled += () => _requestedDemo = null;
        _confirmDemo.Confirmed += () =>
        {
            var scenario = _requestedDemo;
            _requestedDemo = null;
            if (scenario is null || !_sim.IsAtTurnBoundary) return;
            StartDemoScenario(scenario);
            _tabs.CurrentTab = _tabs.GetChildren().OfType<Control>().First(tab => tab.Name == "Campaign Map").GetIndex();
        };
    }

    private DemoScenario? CurrentDemoScenario()
    {
        var homePort = _sim.FleetTheatre?.StationFor("britain")?.HomePortId;
        return DemoScenarios.FirstOrDefault(scenario => scenario.PlayerPort == homePort && scenario.OpponentId == _enemyNation?.Id);
    }

    private void PrepareDemoCampaign()
    {
        // These values describe fictional starter ships and are independent of installed tables.
        var combat = new ParamStore(new Dictionary<string, string> { ["section_damage_gun"] = "180" });
        var penetration = new PenetrationTable(new[]
        {
            new PenetrationRow(8f, new float[] { 220, 200, 155, 110, 70, 45, 25, 15, 8, 3, 0 },
                new float[] { 15, 20, 30, 40, 48, 55, 61, 68, 76 }),
        });
        _battleRules = new BattleRules(combat, penetration);
        StartDemoScenario(DemoScenarios[0]);
    }

    private void StartDemoScenario(DemoScenario scenario)
    {
        var campaign = CreateSyntheticCampaign(_sim.Params, scenario, standalone: true);
        campaign.BattleRules = _battleRules;
        campaign.BattleRangeMeters = 4800f;
        campaign.Nations[0].Fleet.Add(DemoCruiser("Cormorant", 0));
        campaign.Nations[1].Fleet.Add(DemoCruiser("Sea Eagle", 1));
        var map = NorthSeaCampaignMap.Create();
        FleetStation AtPort(string nation, string portId) => new(nation, map.FindPlace(portId)!.Name)
            { HomePortId = portId, LocationId = portId, PatrolAreaId = scenario.PatrolArea };
        campaign.ConfigureFleetTheatre(map, new[] { AtPort("britain", scenario.PlayerPort),
            AtPort(scenario.OpponentId, scenario.OpponentPort) });
        _sim = campaign;
        _fleetOutfits.Clear();
        _enemyNation = FindFleetRival(campaign);
        _listedMap = null;
        _worldChart.SetPressedNoSignal(false);
        _battleLog.Text = "";
        _fleetResultPanel?.Hide();
        SetCampaignFileStatus("");
        RefreshAllViews();
        ResetMapLog($"{_sim.CurrentDate:MMMM yyyy} — Demo campaign.");
    }

    private void BuildDemoShipOrder(VBoxContainer parent)
    {
        var button = new Button { Text = $"Order demo cruiser · ${DemoCruiserCost:N0}" };
        _demoShipOrderButton = button;
        parent.AddChild(button);
        button.Pressed += () =>
        {
            if (_sim.Nations.FirstOrDefault(nation => nation.IsHuman) is not { } player) return;
            string name = NextShipName(player, "Reserve cruiser");
            if (_sim.TryOrderShip(player, DemoCruiser(name, 0, starting: false), DemoCruiserCost))
                RefreshAllViews();
        };
    }

    private void RefreshDemoShipOrder()
    {
        if (_demoShipOrderButton is not { } button) return;
        var player = _sim.Nations.FirstOrDefault(nation => nation.IsHuman);
        button.Disabled = player is null || !_sim.CanPlaceShipOrder(player, DemoCruiserCost);
        button.TooltipText = "The shipyard builds one ship at a time. Order at port when your budget can cover construction.";
    }

    private static FleetShip DemoCruiser(string name, int side, bool starting = true)
    {
        var type = new ShipTypeSpec("ca", "Armoured cruiser", 4f, 3f, 0.00002f, 1e-16f, 0f, 0f, 0f);
        var gun = new GunSpec("demo-8-inch", 8f, 1f, 1f, 1f)
        {
            Ammo = 120,
            Marks = new[] { new GunMark(FireRate: 3f, ShellWeightKg: 95f, MuzzleVelocity: 715f, RangeMeters: 12500f) },
        };
        var mounts = new[]
        {
            new BattleGunSpec("Bow turret", gun, 1, 2, true, 0f, 32f, 0f, 150f),
            new BattleGunSpec("Stern turret", gun, 1, 2, true, 0f, -32f, 180f, 150f),
        };
        var armour = new ArmorScheme(BeltInches: 4f, DeckInches: 1.5f);
        return new FleetShip(name, type.Name,
            new BattleShipSpec(name, side, type, 8400f, 123f, 17f, 21f, armour, -39f, 39f, mounts))
        {
            IsStartingShip = starting,
            DesignCost = (float)DemoCruiserCost,
        };
    }
}
