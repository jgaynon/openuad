using System.Collections.Generic;
using OpenUad.Core;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Client.Godot;

public partial class MainShell
{
    private bool _demoCampaign;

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
        _sim.BattleRules = _battleRules;
        _sim.BattleRangeMeters = 4800f;
        _sim.Nations[0].Fleet.Add(DemoCruiser("Cormorant", 0));
        _sim.Nations[1].Fleet.Add(DemoCruiser("Sea Eagle", 1));
        _enemyNation = FindFleetRival(_sim);
        ConfigureDefaultFleetTheatre(_sim);
        RefreshFleetView();
    }

    private static FleetShip DemoCruiser(string name, int side)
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
            IsStartingShip = true,
        };
    }
}
