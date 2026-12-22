using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using OpenUad.Assets;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Assets.Tests;

/// <summary>Assembles real ships from the player's installation. Skipped where the game is not installed.</summary>
internal static class ShipAssemblyTests
{
    private static readonly string[] Sample = { "bb_2_britain", "bb_7_bismarck", "bc_5_britain", "ca_3", "cl_2_medium", "dd_2", "dd_4_japan" };

    public static IEnumerable<(string Name, Action Body)> All()
    {
        yield return ("Prefab hulls grow by whole midsections and carry mounts and decks if present", () => WithGame(Hulls));
        yield return ("ShipOutfitter respects mounts, gun limits and footprints on real hulls if present", () => WithGame(Outfits));
        yield return ("Default designs are valid and weigh in under their displacement if present", () => WithGame(Designs));
        yield return ("Outfitted gun carries its model barrel length into battle", ModelBarrelLength);
        yield return ("Outfitted ships become battle ships whose guns face the right way if present", () => WithGame(BattleSpecs));
        yield return ("A battle between real ships replays identically and ends if present", () => WithGame(Battle));
        yield return ("Real ships are seen and see at plausible ranges if present", () => WithGame(Detection));
        yield return ("Real ships man their crew stations, and the transport hull outfits unarmed, if present", () => WithGame(Stations));
    }

    private sealed record Game(LoadedGameData Data, ShipCatalog Catalog, ShipModelBuilder Builder, ShipOutfitter Outfitter)
    {
        public IEnumerable<PartSpec> Hulls => Sample.Select(n => Catalog.Parts[n]);

        public OutfittedShip Outfit(PartSpec hull) => Outfitter.Outfit(hull, Tonnage(hull)) ?? throw new Exception($"{hull.Name}: no hull model");

        public ShipBlueprint Design(OutfittedShip ship) => OutfittedDesign.Fit(ship, ship.Tonnage, OutfittedDesign.DefaultSpeed(ship.Hull, Catalog),
            DesignTech.ForYear(Data, OutfittedDesign.YearOf(ship.Hull)), Catalog, Data.Params);

        public BattleShipSpec Spec(string hull, int side)
        {
            var ship = Outfit(Catalog.Parts[hull]);
            return OutfittedDesign.ToBattleSpec(ship, Design(ship), Catalog, TorpedoTech.ForYear(Data, OutfittedDesign.YearOf(ship.Hull)), side);
        }
    }

    private static void Stations(Game game)
    {
        foreach (var hull in game.Hulls)
        {
            var parts = OutfittedDesign.CrewStationParts(game.Outfit(hull));
            True(parts.Any(p => p.Station == CrewStation.Control) && parts.Any(p => p.Station == CrewStation.MainGuns),
                $"{hull.Name}: towers, funnels and main guns man their stations");
            True(parts.All(p => float.IsFinite(p.Z) && p.Crew >= 0f), $"{hull.Name}: station parts have a place and a crew");
        }
        var transportHull = game.Catalog.Parts.Values.FirstOrDefault(p => p.Type == "hull" && p.Params.ShipType == "tr");
        True(transportHull is not null, "the game has a transport hull");
        var transport = game.Outfit(transportHull!);
        True(transport.Fittings.Any(f => f.Role == FittingRole.MainTower) && transport.Fittings.Any(f => f.Role == FittingRole.Funnel),
            "the transport gets its tower and funnel");
        var spec = OutfittedDesign.ToBattleSpec(transport, game.Design(transport), game.Catalog,
            TorpedoTech.ForYear(game.Data, OutfittedDesign.YearOf(transportHull!)), 1);
        True(spec.Type.Name == "tr" && spec.Tonnage > 0f && spec.Length > 0f, $"the transport becomes a battle ship: {spec.Type.Name} {spec.Tonnage}");
    }

    private static void Detection(Game game)
    {
        var stats = ShipStatTable.FromGameData(game.Data);
        True(stats.Has("vis"), "the stat table defines visibility");
        var seen = new Dictionary<string, BattleShipSpec>();
        foreach (var hull in game.Hulls)
        {
            var ship = game.Outfit(hull);
            var design = game.Design(ship);
            var spec = OutfittedDesign.WithDetection(OutfittedDesign.ToBattleSpec(ship, design, game.Catalog,
                TorpedoTech.ForYear(game.Data, OutfittedDesign.YearOf(ship.Hull)), 0), ship, design, stats);
            True(float.IsFinite(spec.VisibilityMeters) && spec.VisibilityMeters > 1000f && spec.VisibilityMeters < 40000f,
                $"{hull.Name}: visibility {spec.VisibilityMeters} m is implausible");
            True(float.IsFinite(spec.SpottingMeters) && spec.SpottingMeters >= 0f && spec.SpottingMeters < 40000f,
                $"{hull.Name}: spotting {spec.SpottingMeters} m is implausible");
            var campaignSpec = OutfittedDesign.ToBattleSpec(ship, design, game.Catalog,
                TorpedoTech.ForYear(game.Data, OutfittedDesign.YearOf(ship.Hull)), 0, stats: stats);
            True(campaignSpec.VisibilityMeters == spec.VisibilityMeters && campaignSpec.SpottingMeters == spec.SpottingMeters,
                $"{hull.Name}: a battle spec built with the stat table carries the detection ranges");
            True(spec.CruiseSpeedKnots >= 0.3f * spec.MaxSpeedKnots - 1e-3f && spec.CruiseSpeedKnots <= 0.9f * spec.MaxSpeedKnots + 1e-3f,
                $"{hull.Name}: cruising speed {spec.CruiseSpeedKnots} kn lies outside 0.3..0.9 of {spec.MaxSpeedKnots} kn");
            True(campaignSpec.CruiseSpeedKnots == spec.CruiseSpeedKnots, $"{hull.Name}: a battle spec built with the stat table carries the cruising speed");
            True(spec.Accuracy > 0f && spec.TechnologyAccuracy > 0f && spec.AccuracyLong > 0f && spec.LongRangeTech > 0f && spec.Aim > 0f &&
                spec.Guns.All(g => g.TurretAccuracy > 0f),
                $"{hull.Name}: firing accuracy technology/stat factors and turret accuracy are carried into battle");
            True(spec.TurningMod > 0.2f && spec.TurningMod < 20f && spec.TurnChangeMod > 0.1f && spec.TurnChangeMod < 20f && spec.RudderMod > 0f,
                $"{hull.Name}: turning {spec.TurningMod}, turn change {spec.TurnChangeMod} and rudder {spec.RudderMod} are implausible");
            var funnels = ship.Fittings.Where(f => f.Role == FittingRole.Funnel).Select(f => f.Position.Z).ToList();
            if (funnels.Count > 0)
            {
                float expected = Math.Clamp((funnels.Min() + funnels.Max()) * 0.5f, spec.CitadelMinZ, spec.CitadelMaxZ);
                True(spec.EngineRoomZ is { } engineZ && Math.Abs(engineZ - expected) < 1e-3f,
                    $"{hull.Name}: the engine room {spec.EngineRoomZ} is midway between the end funnels, inside the citadel ({expected})");
            }
            else True(spec.EngineRoomZ is null, $"{hull.Name}: a hull with no funnels keeps the default engine rooms");
            var plain = OutfittedDesign.ToBattleSpec(ship, design, game.Catalog, TorpedoTech.ForYear(game.Data, OutfittedDesign.YearOf(ship.Hull)), 0);
            True(plain.EngineRoomZ == spec.EngineRoomZ, $"{hull.Name}: a battle spec built without stats places the engine rooms too");
            var legacy = OutfittedDesign.WithDetection(plain with { EngineRoomZ = null }, ship, design, stats);
            True(legacy.EngineRoomZ == spec.EngineRoomZ && legacy == OutfittedDesign.WithDetection(legacy, ship, design, stats),
                $"{hull.Name}: reworking a saved spec without an engine room places it, and reworking again changes nothing");
            seen[hull.Name] = spec;
        }
        // Controlled tables: technology's best cruising percentage times the stat effect, and no visibility stat at all.
        var sample = game.Outfit(game.Hulls.First(h => h.Name == "bb_7_bismarck"));
        var sampleDesign = game.Design(sample);
        sampleDesign = sampleDesign with { Tech = sampleDesign.Tech with { Maxima = new Dictionary<string, float> { ["cruising_speed"] = 60f } } };
        var bare = OutfittedDesign.ToBattleSpec(sample, sampleDesign, game.Catalog, TorpedoTech.ForYear(game.Data, OutfittedDesign.YearOf(sample.Hull)), 0);
        var none = OutfittedDesign.WithDetection(bare, sample, sampleDesign, new ShipStatTable(Array.Empty<ShipStatDefinition>()));
        True(Math.Abs(none.CruiseSpeedKnots - 0.6f * bare.MaxSpeedKnots) < 1e-3f && none.VisibilityMeters == bare.VisibilityMeters,
            $"60% cruising technology with no stats cruises at 0.6 of top speed ({none.CruiseSpeedKnots} of {bare.MaxSpeedKnots} kn) and leaves detection alone");
        var boosted = OutfittedDesign.WithDetection(bare, sample, sampleDesign, new ShipStatTable(new[]
            { new ShipStatDefinition("no_part_has_this", "sum", new[] { new ShipStatEffect("cruise_speed_stat", 10f, 50f) }) }));
        True(Math.Abs(boosted.CruiseSpeedKnots - 0.66f * bare.MaxSpeedKnots) < 1e-3f,
            $"a +10% cruise speed stat effect lifts it to 0.66 of top speed ({boosted.CruiseSpeedKnots} kn)");
        var turnTech = sampleDesign with { Tech = sampleDesign.Tech with { Effects = new Dictionary<string, float> { ["turning"] = 50f, ["rudder_max"] = 20f, ["turning_change"] = 10f } } };
        var turning = OutfittedDesign.WithDetection(bare, sample, turnTech, new ShipStatTable(new[]
        {
            new ShipStatDefinition("no_part_has_this", "sum", new[] { new ShipStatEffect("rotation_speed", 100f, 0f), new ShipStatEffect("rotation_speed_change", -50f, 0f) }),
        }));
        True(Math.Abs(turning.TurningMod - 1.5f * 2f) < 1e-4f && Math.Abs(turning.RudderMod - 1.2f) < 1e-4f && Math.Abs(turning.TurnChangeMod - 1.1f * 0.5f) < 1e-4f,
            $"turning takes technology's add multipliers times the stat effects: {turning.TurningMod}, {turning.RudderMod}, {turning.TurnChangeMod}");
        var accelTech = sampleDesign with { Tech = sampleDesign.Tech with { Effects = new Dictionary<string, float> { ["accel"] = 30f, ["decel"] = -20f } } };
        var accel = OutfittedDesign.WithDetection(bare, sample, accelTech, new ShipStatTable(new[]
        {
            new ShipStatDefinition("no_part_has_this", "sum", new[]
            {
                new ShipStatEffect("acceleration", 50f, 0f), new ShipStatEffect("acceleration_top", -25f, 0f), new ShipStatEffect("deceleration", 20f, 0f),
            }),
        }));
        True(Math.Abs(accel.AccelerationTech - 1.3f) < 1e-4f && Math.Abs(accel.AccelerationStat - 1.5f) < 1e-4f
                && Math.Abs(accel.AccelerationTopStat - 0.75f) < 1e-4f && Math.Abs(accel.DecelerationMod - 0.8f * 1.2f) < 1e-4f,
            $"acceleration takes technology's add multipliers and the stat effects: {accel.AccelerationTech}, {accel.AccelerationStat}, {accel.AccelerationTopStat}, {accel.DecelerationMod}");
        var penTech = sampleDesign with { Tech = sampleDesign.Tech with { Effects = new Dictionary<string, float> { ["ap_penetration"] = 20f, ["he_penetration"] = 10f } } };
        var pen = OutfittedDesign.WithDetection(bare, sample, penTech, new ShipStatTable(Array.Empty<ShipStatDefinition>()));
        True(Math.Abs(pen.PenetrationTech - 1.15f) < 1e-4f, $"penetration technology is the mean of the AP and HE add multipliers: {pen.PenetrationTech}");
        var moduleTech = sampleDesign with { Tech = sampleDesign.Tech with { Effects = new Dictionary<string, float>
            { ["engine_d"] = 30f, ["engine_r"] = 20f, ["module_repair"] = 50f, ["module_repair_engine"] = 100f } } };
        var modules = OutfittedDesign.WithDetection(bare, sample, moduleTech, new ShipStatTable(new[]
        {
            new ShipStatDefinition("no_part_has_this", "sum", new[]
            {
                new ShipStatEffect("module_repair", 20f, 0f), new ShipStatEffect("structure_slowdown", -10f, 0f), new ShipStatEffect("flooding_slowdown", -30f, 0f),
            }),
        }));
        True(Math.Abs(modules.EngineHitMod - 0.7f) < 1e-4f && Math.Abs(modules.EngineSlowdownMod - 0.8f) < 1e-4f
                && Math.Abs(modules.ModuleRepairMod - 1.5f * 1.2f) < 1e-4f && Math.Abs(modules.EngineRepairMod - 2f) < 1e-4f
                && Math.Abs(modules.StructureSlowdownStat - 0.9f) < 1e-4f && Math.Abs(modules.FloodingSlowdownStat - 0.7f) < 1e-4f,
            $"module damage takes engine technology's reduce multipliers, repair's add multipliers and the slowdown stats: {modules.EngineHitMod}, "
            + $"{modules.EngineSlowdownMod}, {modules.ModuleRepairMod}, {modules.EngineRepairMod}, {modules.StructureSlowdownStat}, {modules.FloodingSlowdownStat}");

        var dcTech = sampleDesign with { Tech = sampleDesign.Tech with { Effects = new Dictionary<string, float> { ["pump"] = 50f, ["fire_stop"] = 100f } } };
        var dcEffects = new[] { new ShipStatEffect("pump", 10f, 10f), new ShipStatEffect("fire_stop", -20f, -20f) };
        var dcStats = new ShipStatTable(new[] { new ShipStatDefinition(BattleShipSpec.DamageControlStat, "sum", dcEffects) });
        var dc = OutfittedDesign.WithDetection(bare, sample, dcTech, dcStats);
        var dcParts = new List<IReadOnlyDictionary<string, float>> { sample.Hull.Stats };
        dcParts.AddRange(sample.Fittings.Select(f => f.Part.Stats));
        True(Math.Abs(dc.PumpMod - 1.5f * 1.1f) < 1e-4f && Math.Abs(dc.FireStopMod - 2f * 0.8f) < 1e-4f &&
                dc.DamageControlEffects.SequenceEqual(dcEffects) &&
                dc.DamageControlTotal == dcStats.Total(BattleShipSpec.DamageControlStat, dcParts, dcTech.Tech.StatPercents),
            $"pumps and fire fighting take technology's add multipliers and the stat effects, and the damage-control stat is carried: "
            + $"{dc.PumpMod} {dc.FireStopMod} {dc.DamageControlTotal}");
        True(bare.PumpMod == 1f && bare.FireStopMod == 1f && bare.DamageControlEffects.Count == 0, "a bare battle ship has neutral damage control");

        // A battleship stands out further than a destroyer.
        True(seen["bb_7_bismarck"].VisibilityMeters > seen["dd_4_japan"].VisibilityMeters,
            $"battleship visibility {seen["bb_7_bismarck"].VisibilityMeters} m should exceed destroyer {seen["dd_4_japan"].VisibilityMeters} m");
        Console.WriteLine(string.Join(", ", seen.Select(p => $"{p.Key} vis {p.Value.VisibilityMeters:F0} spot {p.Value.SpottingMeters:F0} turn {p.Value.TurningMod:F2}/{p.Value.TurnChangeMod:F2}")));
    }

    private static float Tonnage(PartSpec hull) => (hull.TonnageMin + hull.TonnageMax) * 0.5f;

    private static void WithGame(Action<Game> test)
    {
        string resources = Path.Combine(UadInstallLocator.DefaultSteamPath, "Ultimate Admiral Dreadnoughts_Data", "resources.assets");
        if (!File.Exists(resources)) return;
        var data = VanillaAssetsDataLoader.LoadFromInstall(UadInstallLocator.DefaultSteamPath);
        var catalog = ShipCatalog.FromGameData(data);
        using var reader = UnityAssetsReader.Open(resources);
        var builder = new ShipModelBuilder(reader);
        test(new Game(data, catalog, builder, new ShipOutfitter(catalog, builder)));
    }

    private static void True(bool condition, string what)
    {
        if (!condition) throw new Exception(what);
    }

    private static void Hulls(Game game)
    {
        foreach (var hull in game.Hulls)
        {
            int few = ShipModelBuilder.MiddleSectionCount(hull, hull.TonnageMin), many = ShipModelBuilder.MiddleSectionCount(hull, hull.TonnageMax);
            True(few == hull.SectionsMin && many == hull.SectionsMax, $"{hull.Name}: {few} to {many} midsections, expected {hull.SectionsMin} to {hull.SectionsMax}");
            var small = game.Builder.BuildHull(hull, hull.TonnageMin)!;
            var big = game.Builder.BuildHull(hull, hull.TonnageMax)!;
            True(small.Mounts.Count > 0 && small.Decks.Count > 0 && small.Pieces.Count > 0, $"{hull.Name}: empty model");
            True(many == few || big.Size.Z > small.Size.Z + 1f, $"{hull.Name}: no longer with more midsections");
            True(small.Size.Z > 4f * small.Size.X, $"{hull.Name}: {small.Size} is not shaped like a ship");
            True(MathF.Abs(small.Min.X + small.Max.X) < 1.5f, $"{hull.Name}: not symmetrical");
        }
    }

    private static void Outfits(Game game)
    {
        foreach (var hull in game.Hulls)
        {
            var ship = game.Outfit(hull);
            True(ship.Fittings.Count(f => f.Role == FittingRole.MainGun) >= 2, $"{hull.Name}: fewer than two main turrets");
            True(ship.Fittings.Any(f => f.Role == FittingRole.MainTower) && ship.Fittings.Any(f => f.Role == FittingRole.Funnel), $"{hull.Name}: no tower or funnel");
            True(ship.Fittings.Select(f => f.MountKey).Distinct().Count() == ship.Fittings.Count, $"{hull.Name}: a mount is used twice");
            foreach (var f in ship.Fittings)
            {
                True(hull.MaxAllowedCaliber <= 0f || f.Part.Barrels == 0 || f.Part.Type != "gun" || f.Part.CaliberInches <= hull.MaxAllowedCaliber, $"{hull.Name}: {f.Part.Name} is too big");
                True(MathF.Abs(f.Position.X) <= ship.HullModel.Size.X * 0.5f + 1f && f.Position.Z >= ship.HullModel.Min.Z && f.Position.Z <= ship.HullModel.Max.Z, $"{hull.Name}: {f.Part.Name} is off the ship");
            }
            var solid = ship.Fittings.Where(f => f.Role != FittingRole.Casemate).ToList();
            for (int i = 0; i < solid.Count; i++)
            {
                for (int j = i + 1; j < solid.Count; j++)
                {
                    bool nested = solid[i].MountKey.StartsWith(solid[j].MountKey + ">", StringComparison.Ordinal) || solid[j].MountKey.StartsWith(solid[i].MountKey + ">", StringComparison.Ordinal);
                    True(nested || !Feet(solid[i]).Any(a => Feet(solid[j]).Any(b => Overlap(a, b))), $"{hull.Name}: {solid[i].Part.Name} overlaps {solid[j].Part.Name}");
                }
            }
        }
        True(game.Outfit(game.Catalog.Parts["dd_4_japan"]).Fittings.Any(f => f.Role == FittingRole.Torpedo), "a destroyer needs torpedoes");
    }

    private static IEnumerable<(float X0, float X1, float Z0, float Z1)> Feet(ShipFitting f) => f.Model.Footprints.Select(r =>
    {
        var a = Vector3.Transform(new Vector3(r.MinX, r.Y, r.MinZ), f.World);
        var b = Vector3.Transform(new Vector3(r.MaxX, r.Y, r.MaxZ), f.World);
        return (MathF.Min(a.X, b.X), MathF.Max(a.X, b.X), MathF.Min(a.Z, b.Z), MathF.Max(a.Z, b.Z));
    });

    private static bool Overlap((float X0, float X1, float Z0, float Z1) a, (float X0, float X1, float Z0, float Z1) b) =>
        a.X0 < b.X1 - 0.01f && b.X0 < a.X1 - 0.01f && a.Z0 < b.Z1 - 0.01f && b.Z0 < a.Z1 - 0.01f;

    private static void Designs(Game game)
    {
        foreach (var hull in game.Hulls)
        {
            var ship = game.Outfit(hull);
            var design = game.Design(ship);
            var result = ShipDesignEvaluator.Evaluate(design, game.Catalog, game.Data.Params);
            True(result.IsValid, $"{hull.Name}: {string.Join(" ", result.Issues.Select(i => i.Message))}");
            True(result.PartsWeightTons > 0f && result.PropulsionWeightTons > 0f && result.TotalCost > 0f, $"{hull.Name}: missing weights");
            True(hull.Params.ShipType is "dd" || design.Armor.BeltInches > 0f, $"{hull.Name}: no armour");
        }
    }

    private static void ModelBarrelLength()
    {
        var hull = new PartSpec("fixture-hull", "hull", "", 0f, 0f, 0f, 0f, 0, 0f, 0f, 0f);
        var gun = hull with { Name = "fixture-gun", Type = "gun", Caliber = 6f, Barrels = 2 };
        var catalog = new ShipCatalog(new Dictionary<string, PartSpec> { [gun.Name] = gun },
            new Dictionary<string, GunSpec> { ["6"] = new GunSpec("fixture", 6f, 1f, 0f, 1f) },
            new Dictionary<string, ComponentSpec>(), new Dictionary<string, HullDataSpec>(), new Dictionary<string, MountSpec>());
        var model = new ShipModel();
        var fitting = new ShipFitting(FittingRole.MainGun, gun, model, "fixture", Matrix4x4.Identity,
            new GunModelGrade("fixture-variant", 1f, 1f, 1f, 1.35f));
        var outfit = new OutfittedShip(hull, 500f, model, new[] { fitting });
        True(OutfittedDesign.Guns(outfit, catalog).Single().Spec.BarrelLengthRatio == 1.35f, "selected model length");
        outfit = outfit with { Fittings = new[] { fitting with { GunModel = null } } };
        True(OutfittedDesign.Guns(outfit, catalog).Single().Spec.BarrelLengthRatio == 1f, "missing model length is neutral");
        var placed = new PlacedPart("fixture", "fixture-gun", CaliberOverride: 6f, BarrelsOverride: 4) { Length = 10f, BoreInches = 0.5f };
        var tuned = OutfittedDesign.Guns(outfit, catalog, 1f, null, new[] { placed }).Single().Spec;
        True(tuned.Barrels == 4 && MathF.Abs(tuned.BarrelLengthRatio - 1.2f) < 0.001f, "placed gun overrides barrels and barrel length");
    }

    private static void BattleSpecs(Game game)
    {
        var spec = game.Spec("bb_2_britain", 0);
        True(spec.Guns.Where(g => g.IsMain).All(g => MathF.Abs(g.RestBearing) < 1f == g.Z > 0f), "bow turrets face forward and stern turrets aft");
        True(spec.Guns.Where(g => !g.IsMain && MathF.Abs(g.X) > 3f && MathF.Abs(MathF.Abs(g.RestBearing) - 90f) < 30f).All(g => MathF.Sign(g.RestBearing) == MathF.Sign(g.X)), "side guns face outboard");
        True(spec.CitadelMaxZ > spec.CitadelMinZ && spec.CitadelMaxZ - spec.CitadelMinZ < spec.Length, "citadel");
        var destroyer = game.Spec("dd_4_japan", 0);
        True(destroyer.Torpedoes.Count > 0 && destroyer.Torpedoes.All(t => t.BothSides && t.RangeMeters > 5000f), "destroyer torpedoes");
    }

    private static void Battle(Game game)
    {
        var rules = new BattleRules(game.Data.Params, PenetrationTable.FromGameData(game.Data));
        var first = game.Spec("bb_2_britain", 0);
        var second = game.Spec("bb_2_britain", 1);
        BattleSimulation Run()
        {
            var sim = new BattleSimulation(rules, 7);
            sim.AddShip(first, 0f, 0f, 0f, 15f);
            sim.AddShip(second, 9000f, 0f, 0f, 15f);
            while (sim.Winner is null && sim.Time < 4f * 3600f) sim.NextTick();
            return sim;
        }
        var a = Run();
        var b = Run();
        True(a.Winner is not null, "no result after four hours");
        True(a.Checksum() == b.Checksum(), "the same seed gave two different battles");
        True(a.Ships.Any(s => s.StructureRatio > 0.1f), "nobody was damaged");
    }
}
