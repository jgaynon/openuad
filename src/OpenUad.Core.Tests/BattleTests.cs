using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core.Tests;

/// <summary>
/// Independent test design for the OpenUAD battle core. Every expected number below was computed
/// separately (Python) from the clean-room spec text and the shipped parameter table, so these
/// values do not depend on the implementation under test.
///
/// Known spec ambiguities are marked with "AMBIGUITY" and are also listed in the delivery summary.
/// </summary>
internal static class BattleTests
{
    // ---------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception(msg);
    }

    /// <summary>Relative tolerance 1e-4 (with an absolute floor of 1e-4 for values near zero).</summary>
    private static void Close(double actual, double expected, double relTol = 1e-4, string msg = "")
    {
        double tol = relTol * Math.Max(1.0, Math.Abs(expected));
        if (!(Math.Abs(actual - expected) <= tol))
            throw new Exception($"{msg}: expected {expected}, got {actual}");
    }

    private static void AssertFinite(float v, string what)
    {
        if (float.IsNaN(v) || float.IsInfinity(v)) throw new Exception($"{what} is not finite: {v}");
    }

    // Shipped parameter values used by the tested formulas (from params.tsv, "shipped" column).
    private static Dictionary<string, string> ParamValues() => new()
    {
        ["he_penetration_mod"] = "0.25",
        ["no_ricochet_threshold"] = "1.5",
        ["ricochet_angle_from"] = "30",
        ["ricochet_angle_to"] = "50",
        ["ricochet_chance"] = "55",
        ["main_gun_ricochet_chance"] = "75",
        ["over_penetration_min_armor"] = "12.7",
        ["over_penetration_threshold"] = "2",
        ["armor_damage_threshold"] = "0.603",
        ["armor_damage"] = "0.42",
        ["over_penetration"] = "0.32",
        ["section_damage_gun"] = "1035",
        ["ap_damage_mod"] = "1",
        ["he_damage_mod"] = "1.66",
        ["section_damage_torpedo"] = "1750",
        ["torpedo_dud_base_chance"] = "55",
        ["section_fire_chance_gun"] = "8",
        ["section_fire_chance_gun_deck"] = "12.5",
        ["section_fire_chance_torpedo"] = "15",
        ["ap_fire_mod"] = "0.8",
        ["he_fire_mod"] = "4.5",
        ["section_flooding_chance_gun"] = "0.25",
        ["section_flooding_chance_torpedo"] = "10",
        ["flooding_mod_chance_from_damage"] = "1000",
        ["section_damage_ammo_detonation"] = "2150",
        ["surv_ammo_detonation_dam_decrease"] = "40",
        ["ammo_detonation_maxdamage"] = "17500",
        ["section_multiplier_hitpoints_weight_min"] = "5",
        ["section_multiplier_hitpoints_weight_max"] = "32",
        ["structure_sink"] = "100",
        ["damage_section_spread_mod"] = "0.975",
        ["destroyed_section_damage_penalty"] = "0.25",
        ["shell_kinetic_energy_mod"] = "29.2",
        ["air_drag_coef"] = "8.45",
        ["ap_base_weight_modifier"] = "1.25",
        ["he_base_weight_modifier"] = "0.9",
        ["he_use_threshold_low"] = "0.125",
        ["he_use_threshold_low_anglemodifier"] = "2.5",
        ["he_use_threshold_high"] = "6",
        ["gun_length_deck_hit_ratio_max"] = "1.25",
        ["torpedo_inaccuracy"] = "0.0025",
        ["torpedo_premature_explosion_chance_mod"] = "0.1",
        ["torpedo_deviation_chance_mod"] = "0.3",
        ["torpedo_reload"] = "110",
        ["he_crew_damage_multiplier"] = "7.5",
        ["ap_crew_damage_multiplier"] = "5.75",
        ["crew_loss_max_percents"] = "0.65",
        ["crew_hit_shipsize_factor"] = "0.66",
        ["hp_per_crew"] = "12",
        ["crew_percents_surrender_threshold"] = "0.2",
    };

    private static ParamStore Params() => new ParamStore(ParamValues());

    // Penetration table: a 1-inch row carrying the section 9 worked example (vert km1/km5), plus
    // two clean linear synthetic rows (2-inch and 3-inch) for interpolation/extrapolation checks.
    // Vertical keys: km 0,1,5,10,15,20,25,30,35,40,50 (11). Horizontal keys: km 5..50 (9).
    private static PenetrationTable Table() => new PenetrationTable(new PenetrationRow[]
    {
        new PenetrationRow(1.0f,
            new float[] { 200f, 170.0569214f, 98.14429755f, 60f, 45f, 35f, 28f, 23f, 20f, 17f, 12f },
            new float[] { 60f, 45f, 35f, 28f, 23f, 20f, 17f, 12f, 10f }),
        new PenetrationRow(2.0f,
            new float[] { 200f, 196f, 180f, 160f, 140f, 120f, 100f, 80f, 60f, 40f, 0f },
            new float[] { 90f, 80f, 70f, 60f, 50f, 40f, 30f, 20f, 0f }),
        new PenetrationRow(3.0f,
            new float[] { 300f, 296f, 280f, 260f, 240f, 220f, 200f, 180f, 160f, 140f, 100f },
            new float[] { 140f, 130f, 120f, 110f, 100f, 90f, 80f, 70f, 50f }),
    });

    private static BattleRules Rules() => new BattleRules(Params(), Table());

    private static BattleRules RulesWith(params (string Key, string Value)[] changes)
    {
        var values = ParamValues();
        foreach (var (key, value) in changes) values[key] = value;
        return new BattleRules(new ParamStore(values), Table());
    }

    // A gun whose marks can be configured.
    private static GunSpec Gun(string name, float caliberInch, float damageMod = 1f,
        float hitChanceMult = 1f, float k = 0.01f, float b = 1f, int ammo = 100,
        float muzzleVelocity = 800f, float rangeMeters = 15000f, float penetration = 1f,
        float fireRate = 10f, float shellWeightKg = 100f)
    {
        return new GunSpec(name, caliberInch, damageMod, 1f, hitChanceMult)
        {
            Ammo = ammo,
            HitChanceMaxRange = k,
            HitChanceCurver = b,
            Marks = new[] { new GunMark(0f, fireRate, shellWeightKg, muzzleVelocity, rangeMeters, 1f, penetration) },
        };
    }

    private static ShipTypeSpec ShipType(string name = "bb", float gunDamage = 1f, float torpedoDamage = 1f) =>
        new(name, name, 4f, 3f, 0.00002f, 1e-16f, 0f, 0f, 0f)
        {
            GunDamageTaken = gunDamage,
            TorpedoDamageTaken = torpedoDamage,
        };

    private static BattleGunSpec BattleGun(string name, GunSpec gun, float z, float restBearing, float arcHalfAngle, int barrels = 3) =>
        new BattleGunSpec(name, gun, 1, barrels, true, 0f, z, restBearing, arcHalfAngle);

    private static BattleShipSpec Battleship(string name, int side, ShipTypeSpec type, float tonnage,
        ArmorScheme armor, IReadOnlyList<BattleGunSpec> guns)
    {
        return new BattleShipSpec(name, side, type, tonnage, 200f, 30f, 25f,
            armor, 4f, 7f, guns)
        {
            Torpedoes = Array.Empty<TorpedoTubeSpec>(),
            Survivability = 0.5f,
            // Real ships' turning technology and stats multiply their turn rate by about 2 to 7.
            TurningMod = 2.5f,
        };
    }

    // A battleship tuned so that two of them reliably damage each other (low armour, wide arcs,
    // decent base hit chance) for the simulation invariant tests.
    private static void TestDamageCredit()
    {
        var sim = new BattleSimulation(Rules(), 11);
        var a = sim.AddShip(SimShip("a", 0) with { TotalCrew = 900f }, 0f, 0f, 0f, 0f);
        var b = sim.AddShip(SimShip("b", 1) with { TotalCrew = 900f }, 4000f, 0f, 0f, 0f);
        // Each hit names its source; a magazine detonation follows the hit that caused it.
        var expected = new Dictionary<BattleShip, float> { [a] = 0f, [b] = 0f };
        var lastSource = new Dictionary<BattleShip, BattleShip>();
        int hits = 0;
        while (sim.Winner is null && sim.Time < 900f)
        {
            foreach (var e in sim.NextTick())
            {
                if (e.Kind is BattleEventKind.Hit or BattleEventKind.TorpedoHit && e.Source is { } from)
                {
                    lastSource[e.Ship] = from;
                    if (from.Spec.Side != e.Ship.Spec.Side) { expected[from] += e.Damage; hits++; }
                }
                else if (e.Kind == BattleEventKind.Detonation && lastSource.TryGetValue(e.Ship, out var cause) &&
                    cause.Spec.Side != e.Ship.Spec.Side)
                    expected[cause] += e.Damage;
            }
        }
        Assert(hits > 0, "the fixture must score hits");
        foreach (var ship in new[] { a, b })
            Assert(MathF.Abs(ship.DamageDealt - expected[ship]) <= 1e-3f * MathF.Max(1f, expected[ship]),
                $"{ship.Spec.Name} is credited exactly with its hits: {ship.DamageDealt} against {expected[ship]}");
        Assert(a.CrewLost + b.CrewLost > 0f && a.CrewLost == 900f - a.Crew && b.CrewLost == 900f - b.Crew, "crew losses are counted");
    }

    private static void TestCrewStations()
    {
        static bool Near(float a, float b) => MathF.Abs(a - b) < 1e-4f;
        // Invented thresholds and penalties.
        var rules = RulesWith(("crew_quarters_min_threshold", "0.8"), ("crew_quarters_max_threshold", "0.6"),
            ("crew_control_penalty_damage_control", "0.4"), ("crew_control_penalty_aiming", "0.3"),
            ("crew_main_guns_penalty_reload", "0.6"), ("crew_sec_guns_penalty_reload", "0.2"), ("crew_torpedoes_penalty_reload", "0.8"),
            ("crew_main_guns_penalty_long_accuracy", "0.5"), ("crew_sec_guns_penalty_long_accuracy", "0.1"));
        Assert(Near(rules.CrewStationThreshold(0), 0.8f) && Near(rules.CrewStationThreshold(1), 0.7f) && Near(rules.CrewStationThreshold(2), 0.6f) &&
            Near(rules.CrewStationThreshold(7), 0.6f), "cramped quarters need the most men aboard, spacious the fewest, standard halfway");
        var effects = new[] { new ShipStatEffect("pump", 0f, 100f), new ShipStatEffect("fire_stop", 0f, 200f) };
        var spec = SimShip("a", 0) with { TotalCrew = 1000f, DamageControlTotal = 50f, DamageControlEffects = effects };
        var sim = new BattleSimulation(rules, 5) { AutoOrders = false };
        var ship = sim.AddShip(spec, 0f, 0f, 0f, 0f);
        Assert(rules.CrewStationPenalty(ship) == 1f && rules.CrewStationReload(ship, "crew_main_guns_penalty_reload", CrewStation.MainGuns) == 1f &&
            rules.CrewAccuracy(ship, true) == 1f && sim.StationDamageControl(ship, "pump") == 1f, "a full crew works without penalty");
        ship.Crew = 701f;
        Assert(rules.CrewStationPenalty(ship) == 1f, "the stations need 70% of the complement with standard quarters");
        ship.Crew = 350f;
        Assert(Near(rules.CrewStationPenalty(ship), 0.5f) &&
            Near(rules.CrewStationFactor(ship, "crew_control_penalty_aiming"), 0.85f) &&
            Near(rules.CrewStationReload(ship, "crew_main_guns_penalty_reload", CrewStation.MainGuns), 1.3f) &&
            Near(rules.CrewStationReload(ship, "crew_sec_guns_penalty_reload", CrewStation.SecondaryGuns), 1.1f) &&
            Near(rules.CrewStationReload(ship, "crew_torpedoes_penalty_reload", CrewStation.Torpedoes), 1.4f) &&
            Near(rules.CrewAccuracy(ship, true), 0.75f) && Near(rules.CrewAccuracy(ship, false), 0.95f),
            "half the men the stations need costs half of each station's penalty");
        Assert(Near(sim.StationDamageControl(ship, "pump"), 1.4f / 1.5f) && Near(sim.StationDamageControl(ship, "fire_stop"), 1.8f / 2f) &&
            sim.StationDamageControl(ship, "module_repair") == 1f,
            $"an undermanned control station scales the damage-control total down: {sim.StationDamageControl(ship, "pump")}");
        ship.Crew = 0f;
        Assert(rules.CrewStationPenalty(ship) == 0f && Near(rules.CrewStationReload(ship, "crew_main_guns_penalty_reload", CrewStation.MainGuns), 1.6f),
            "an empty station takes the whole penalty");
        var cramped = sim.AddShip(spec with { Name = "b", CrewQuarters = 0 }, 100f, 0f, 0f, 0f);
        cramped.Crew = 700f;
        Assert(Near(rules.CrewStationPenalty(cramped), 0.875f), "cramped quarters need more men aboard");
        cramped.Crew = 799.6f;
        Assert(rules.CrewStationPenalty(cramped) == 1f, "the men aboard are counted whole");
        var uncrewed = sim.AddShip(spec with { Name = "c", TotalCrew = 0f }, 200f, 0f, 0f, 0f);
        Assert(rules.CrewStationPenalty(uncrewed) == 1f, "a ship without a complement has no station penalty");

        // In battle an undermanned ship reloads more slowly.
        BattleGunState FirstShot(float crewShare)
        {
            var duel = new BattleSimulation(rules, 7);
            var gunner = duel.AddShip(SimShip("gunner", 0) with { TotalCrew = 1000f, StartCrewShare = crewShare }, 0f, 0f, 90f, 0f);
            duel.AddShip(SimShip("target", 1), 3000f, 0f, 270f, 0f);
            for (int i = 0; i < 2000; i++)
                if (duel.NextTick().FirstOrDefault(e => e.Kind == BattleEventKind.GunFired && e.Ship == gunner) is { } shot)
                    return gunner.Guns[shot.Index];
            throw new InvalidOperationException("the gunner never fired");
        }
        var full = FirstShot(1f);
        var short_ = FirstShot(0.35f);
        Assert(Near(full.ReloadLeft, full.ReloadInterval) && Near(short_.ReloadLeft, short_.ReloadInterval * (short_.Spec.IsMain ? 1.3f : 1.1f)),
            $"an undermanned gun crew reloads more slowly: {full.ReloadLeft}/{full.ReloadInterval} {short_.ReloadLeft}/{short_.ReloadInterval}");
    }

    private static void TestCrewStationSplit()
    {
        static bool Near(float a, float b) => MathF.Abs(a - b) < 1e-3f;
        // Invented thresholds and multipliers.
        var rules = RulesWith(("crew_quarters_min_threshold", "0.8"), ("crew_quarters_max_threshold", "0.6"),
            ("control_crew_damage_multiplier", "1"), ("main_guns_crew_damage_multiplier", "2"),
            ("sec_guns_crew_damage_multiplier", "3"), ("torpedoes_crew_damage_multiplier", "4"));
        var basic = SimShip("a", 0);
        float fore = 0.35f * basic.Length, aft = -0.35f * basic.Length;
        var spec = basic with
        {
            TotalCrew = 1000f, HullCrew = 400f,
            CrewStationParts = new[]
            {
                new CrewStationPart(CrewStation.Control, 0f, 100f), new CrewStationPart(CrewStation.MainGuns, fore, 300f),
                new CrewStationPart(CrewStation.SecondaryGuns, aft, 100f), new CrewStationPart(CrewStation.Torpedoes, aft, 100f),
            },
        };
        var sim = new BattleSimulation(rules, 5) { AutoOrders = false };
        var ship = sim.AddShip(spec, 0f, 0f, 0f, 0f);
        Assert(Near(ship.StationCrewNeeded(CrewStation.Control), 500f) && Near(ship.StationCrewNeeded(CrewStation.MainGuns), 300f) &&
            Near(ship.StationCrewAboard(CrewStation.Torpedoes), 100f) && Near(ship.Crew, 1000f),
            "each station mans its parts' share of the complement; the hull's crew is the control station's");
        ship.LoseCrewAt(ship.SectionAt(fore, 2), 100f, rules.CrewStationDamageMultiplier);
        Assert(Near(ship.StationCrewAboard(CrewStation.Control), 450f) && Near(ship.StationCrewAboard(CrewStation.MainGuns), 200f) &&
            Near(ship.StationCrewAboard(CrewStation.SecondaryGuns), 100f) && Near(ship.Crew, 850f),
            $"a hit's crew loss divides by the section's station weights, times each station's multiplier: {ship.Crew}");
        Assert(Near(rules.CrewStationPenalty(ship, CrewStation.MainGuns), 200f / 210f) && rules.CrewStationPenalty(ship, CrewStation.Control) == 1f &&
            rules.CrewStationPenalty(ship, CrewStation.Torpedoes) == 1f, "only the station that lost men is penalised");
        ship.LoseCrewAt(ship.SectionAt(aft, 1), 30f, rules.CrewStationDamageMultiplier);
        Assert(Near(ship.StationCrewAboard(CrewStation.Control), 440f) && Near(ship.StationCrewAboard(CrewStation.SecondaryGuns), 70f) &&
            Near(ship.StationCrewAboard(CrewStation.Torpedoes), 60f), "a section with more stations spreads the loss wider");
        ship.LoseCrewAt(ship.SectionAt(-0.05f * basic.Length, 3), 10f, rules.CrewStationDamageMultiplier);
        Assert(Near(ship.StationCrewAboard(CrewStation.Control), 430f), "a section with no station parts hits the control station alone");
        float before = ship.Crew;
        ship.LoseCrew(before / 2f);
        Assert(Near(ship.StationCrewAboard(CrewStation.MainGuns), 100f) && Near(ship.Crew, before / 2f), "a loss with no section halves every station alike");
        // The checksum tells apart ships with the same crew lost from different stations.
        var (gunsHit, controlHit) = (new BattleSimulation(rules, 5) { AutoOrders = false }, new BattleSimulation(rules, 5) { AutoOrders = false });
        var a = gunsHit.AddShip(spec, 0f, 0f, 0f, 0f);
        var b = controlHit.AddShip(spec, 0f, 0f, 0f, 0f);
        a.LoseCrewAt(a.SectionAt(fore, 2), 100f, rules.CrewStationDamageMultiplier);
        b.LoseCrewAt(b.SectionAt(-0.05f * basic.Length, 3), 150f, rules.CrewStationDamageMultiplier);
        Assert(Near(a.Crew, b.Crew) && gunsHit.Checksum() != controlHit.Checksum(), "the checksum covers each station's crew");
        var pooled = sim.AddShip(SimShip("b", 0) with { TotalCrew = 1000f }, 100f, 0f, 0f, 0f);
        pooled.LoseCrewAt(0, 100f, rules.CrewStationDamageMultiplier);
        Assert(Near(pooled.Crew, 900f) && Near(pooled.StationCrewAboard(CrewStation.Torpedoes), 900f), "a ship without station parts keeps one crew pool");
    }

    private static void TestCrewDamageControl()
    {
        static bool Near(float a, float b) => MathF.Abs(a - b) < 1e-4f;
        // Invented effects: the damage-control stat drives pumps, fire fighting and repairs, and something else.
        var effects = new[]
        {
            new ShipStatEffect("pump", 0f, 100f), new ShipStatEffect("fire_stop", 0f, 200f),
            new ShipStatEffect("module_repair", 50f, 50f), new ShipStatEffect("smoke", 0f, 100f),
        };
        var spec = SimShip("a", 0) with
        {
            DamageControlTotal = 50f, DamageControlEffects = effects, PumpMod = 3f, FireStopMod = 1.5f, ModuleRepairMod = 2f,
        };
        var halved = BattleSimulation.WithDamageControl(spec, 0.5f);
        Assert(Near(halved.PumpMod, 3f * 1.25f / 1.5f) && Near(halved.FireStopMod, 1.5f * 1.5f / 2f) && Near(halved.ModuleRepairMod, 2f),
            $"a crew's skill scales the stat total, and each effect takes the scaled factor: {halved.PumpMod} {halved.FireStopMod} {halved.ModuleRepairMod}");
        var doubled = BattleSimulation.WithDamageControl(spec with { DamageControlTotal = 150f }, 2f);
        Assert(Near(doubled.PumpMod, 3f * 3f / 2.5f), $"the scaled total is clamped to 200: {doubled.PumpMod}");
        Assert(halved.DamageControlSkill == 0.5f && Near(BattleSimulation.WithDamageControl(halved, 0.5f).PumpMod, halved.PumpMod) &&
            Near(BattleSimulation.WithDamageControl(halved, 1f).PumpMod, 3f) && Near(BattleSimulation.WithDamageControl(halved, 2f).PumpMod,
                BattleSimulation.WithDamageControl(spec, 2f).PumpMod),
            "a spec that carries a skill is rescaled from it, not compounded");
        Assert(BattleSimulation.WithDamageControl(spec, 1f) == spec && BattleSimulation.WithDamageControl(spec, float.NaN) == spec &&
            BattleSimulation.WithDamageControl(spec with { DamageControlEffects = Array.Empty<ShipStatEffect>() }, 0.5f).PumpMod == 3f,
            "a neutral skill, or a ship without the stat, is unchanged");

        var levels = new[] { new CrewTrainingLevel("Cadets", 1f, 1f, 1f, 0.5f) };
        var crewed = new BattleSimulation(new BattleRules(Params(), Table()) { CrewLevels = levels }, 5) { AutoOrders = false }
            .AddShip(spec, 0f, 0f, 0f, 0f);
        Assert(Near(crewed.Spec.PumpMod, halved.PumpMod), $"campaign crews apply their damage control: {crewed.Spec.PumpMod}");
        Assert(new BattleSimulation(Rules(), 5).AddShip(spec, 0f, 0f, 0f, 0f).Spec.PumpMod == 3f, "custom battles keep neutral crews");
        var again = new BattleSimulation(new BattleRules(Params(), Table()) { CrewLevels = levels }, 5).AddShip(crewed.Spec, 0f, 0f, 0f, 0f);
        var custom = new BattleSimulation(Rules(), 5).AddShip(crewed.Spec, 0f, 0f, 0f, 0f);
        Assert(Near(again.Spec.PumpMod, halved.PumpMod) && Near(custom.Spec.PumpMod, 3f) && custom.Spec.DamageControlSkill == 1f,
            $"a ship from an earlier battle is not crewed twice: {again.Spec.PumpMod} {custom.Spec.PumpMod}");
        var table = new ShipStatTable(new[] { new ShipStatDefinition("s", "sum", new[] { effects[0] }) });
        foreach (var (odd, expected) in new[] { (float.PositiveInfinity, 3f), (250f, 3f), (-5f, 1f), (50f, 1.5f), (float.NaN, float.NaN) })
            Assert(table.Effect("pump", _ => odd).Equals(expected) && ShipStatTable.Factor(effects[0], odd).Equals(expected),
                $"a total of {odd} is clamped to 0..200 as before: {table.Effect("pump", _ => odd)}");

        // Pumps clear water in proportion; fire fighting decides whether a fire goes out.
        var sim = new BattleSimulation(Rules(), 5) { AutoOrders = false };
        var slow = sim.AddShip(SimShip("slow", 0), 0f, 0f, 0f, 0f);
        var fast = sim.AddShip(SimShip("fast", 0) with { PumpMod = 2f }, 0f, 500f, 0f, 0f);
        slow.Sections[2].Water = fast.Sections[2].Water = 50f;
        sim.Upkeep(slow);
        sim.Upkeep(fast);
        Assert(slow.Sections[2].Water < 50f && Near(50f - fast.Sections[2].Water, 2f * (50f - slow.Sections[2].Water)),
            $"pumps clear water by the pump effect: {slow.Sections[2].Water} {fast.Sections[2].Water}");
        var none = sim.AddShip(SimShip("none", 0) with { FireStopMod = 0f }, 0f, 1000f, 0f, 0f);
        var sure = sim.AddShip(SimShip("sure", 0) with { FireStopMod = 100f }, 0f, 1500f, 0f, 0f);
        foreach (var ship in new[] { none, sure })
        {
            ship.Sections[2].OnFire = true;
            ship.Sections[2].FireStart = -20f;
            sim.Upkeep(ship);
        }
        Assert(none.Sections[2].OnFire && !sure.Sections[2].OnFire, "the fire-stop effect scales the chance a fire goes out");
    }

    private static void TestCrewTrainingInBattle()
    {
        // Invented levels; Seasoned is missing and counts as neutral.
        var levels = new[]
        {
            new CrewTrainingLevel("Cadets", 0.8f, 0.5f, 1.2f, 0.6f), new CrewTrainingLevel("Green", 0.9f, 0.7f, 1.1f, 0.8f),
            new CrewTrainingLevel("Trained", 1.1f, 0.9f, 0.9f, 1f), new CrewTrainingLevel("Regular", 1.2f, 1f, 0.8f, 1.1f),
            new CrewTrainingLevel("Veterans", 1.5f, 2f, 0.5f, 2f),
        };
        static bool Near(float a, float b) => MathF.Abs(a - b) < 1e-4f;
        var cadets = CrewTrainingLevel.At(levels, 0f);
        Assert(Near(cadets.Accuracy, 0.8f) && Near(cadets.Reload, 1.2f), $"no training is the first level: {cadets}");
        // 25 points is halfway from Green (16.7) to Trained (33.3).
        var green = CrewTrainingLevel.At(levels, 25f);
        Assert(Near(green.Accuracy, 1f) && Near(green.Reload, 1f) && Near(green.DamageControl, 0.9f), $"between levels the values blend: {green}");
        var top = CrewTrainingLevel.At(levels, 100f);
        Assert(Near(top.Accuracy, 1.5f) && Near(top.Aiming, 2f), $"full training is the last level: {top}");
        var seasoned = CrewTrainingLevel.At(levels, 4 * CrewTrainingLevel.PointsPerLevel + 0.001f);
        Assert(Near(seasoned.Accuracy, 1f) && Near(seasoned.Reload, 1f), $"a level missing from the table is neutral: {seasoned}");
        Assert(Near(CrewTrainingLevel.At(Array.Empty<CrewTrainingLevel>(), 50f).Accuracy, 1f), "no table is neutral");
        Assert(Near(CrewTrainingLevel.At(levels, float.NaN).Accuracy, 0.8f) && Near(CrewTrainingLevel.At(levels, 500f).Accuracy, 1.5f),
            "out-of-range training is clamped");

        float Chance(BattleRules rules, float training, out float reload)
        {
            var sim = new BattleSimulation(rules, 5) { AutoOrders = false };
            // The spec's own multipliers are replaced, not compounded, when the rules carry levels.
            var shooter = sim.AddShip(SimShip("a", 0) with { CrewTrainingAmount = training, CrewTraining = 0.5f, CrewReload = 3f }, 0f, 0f, 0f, 0f);
            var target = sim.AddShip(SimShip("b", 1), 3000f, 0f, 0f, 0f);
            reload = shooter.Guns[0].ReloadInterval;
            return sim.HitChance(shooter, shooter.Spec.Guns[0], target, 3000f);
        }
        float plain = Chance(Rules(), 0f, out float plainReload) / 0.5f;
        plainReload /= 3f;
        var trained = new BattleRules(Params(), Table()) { CrewLevels = levels };
        float raw = Chance(trained, 0f, out float rawReload);
        float veteran = Chance(trained, 100f, out float veteranReload);
        Assert(Near(raw / plain, 0.8f) && Near(veteran / plain, 1.5f), $"accuracy scales the hit chance: {plain} {raw} {veteran}");
        Assert(Near(rawReload / plainReload, 1.2f) && Near(veteranReload / plainReload, 0.5f),
            $"the reload factor scales the gun's reload time: {plainReload} {rawReload} {veteranReload}");
        Assert(CrewTrainingLevel.Index(0f) == 0 && CrewTrainingLevel.Index(16.6f) == 0 && CrewTrainingLevel.Index(16.7f) == 1 &&
            CrewTrainingLevel.Index(100f) == 5 && CrewTrainingLevel.Index(float.NaN) == 0 && CrewTrainingLevel.Index(-3f) == 0,
            "the whole level counts each sixth of the range");
        // Ranging speeds up by the whole level times the blended aiming skill, plus one; Cadets range at the base rate.
        float Ranged(BattleRules rules, float training)
        {
            var sim = new BattleSimulation(rules, 5) { AutoOrders = false };
            var baseShip = SimShip("a", 0);
            var rangingGun = baseShip.Guns[0].Gun with { AimProgress = 0.005f };
            var shipSpec = baseShip with
            {
                CrewTrainingAmount = training,
                Guns = baseShip.Guns.Select(g => g with { Gun = rangingGun }).ToArray(),
            };
            var shooter = sim.AddShip(shipSpec, 0f, 0f, 0f, 0f);
            // Place target dead ahead so guns on restBearing 0 fire on tick 1.
            sim.AddShip(SimShip("b", 1), 0f, 3000f, 180f, 0f);
            for (int i = 0; i < 4; i++) sim.NextTick();
            return shooter.AimProgress;
        }
        float baseRange = Ranged(Rules(), 0f);
        Assert(baseRange > 0f && baseRange < 0.05f, $"the plain ship ranges a little: {baseRange}");
        Assert(Near(Ranged(trained, 0f), baseRange) && Near(Ranged(trained, 25f), baseRange * (1f * 0.8f + 1f)) &&
            Near(Ranged(trained, 100f), baseRange * (5f * 2f + 1f)),
            $"crews range by level times aiming, plus one: {Ranged(trained, 25f)} {Ranged(trained, 100f)}");
        var veteranSpec = new BattleSimulation(trained, 5).AddShip(SimShip("v", 0) with { CrewTrainingAmount = 100f }, 0f, 0f, 0f, 0f).Spec;
        Assert(veteranSpec.CrewAiming == 11f && new BattleSimulation(Rules(), 5).AddShip(veteranSpec, 0f, 0f, 0f, 0f).Spec.CrewAiming == 1f,
            "a ship from a campaign battle ranges at the base rate in a custom battle");
        // Training that is not finite fights, and is weighed, as none.
        var check = new BattleSimulation(trained, 5) { AutoOrders = false };
        var zero = check.AddShip(SimShip("z", 0), 0f, 0f, 0f, 0f);
        var nan = check.AddShip(SimShip("n", 0) with { CrewTrainingAmount = float.NaN }, 0f, 100f, 0f, 0f);
        var inf = check.AddShip(SimShip("i", 0) with { CrewTrainingAmount = float.PositiveInfinity }, 0f, 200f, 0f, 0f);
        Assert(nan.Spec.CrewTrainingAmount == 0f && inf.Spec.CrewTrainingAmount == 0f && Near(inf.Spec.CrewTraining, zero.Spec.CrewTraining),
            $"non-finite training counts as none: {nan.Spec.CrewTrainingAmount} {inf.Spec.CrewTrainingAmount}");
    }

    private static BattleShipSpec SimShip(string name, int side)
    {
        var type = ShipType("bb", gunDamage: 1f, torpedoDamage: 1f);
        var armor = new ArmorScheme(BeltInches: 1f, DeckInches: 1f);
        var gun = Gun("sim_gun", caliberInch: 2.0f, damageMod: 1f, hitChanceMult: 1f, k: 0.001f, b: 1f,
            ammo: 500, muzzleVelocity: 800f, rangeMeters: 10000f, penetration: 1f, fireRate: 15f);
        var guns = new BattleGunSpec[]
        {
            BattleGun("a", gun, z: 2f, restBearing: 0f, arcHalfAngle: 180f),
            BattleGun("b", gun, z: 5f, restBearing: 0f, arcHalfAngle: 180f),
            BattleGun("c", gun, z: 8f, restBearing: 0f, arcHalfAngle: 180f),
        };
        return Battleship(name, side, type, 30000f, armor, guns);
    }

    private static BattleSimulation TwoShipSim(ulong seed, float separation)
    {
        var sim = new BattleSimulation(Rules(), seed);
        sim.AddShip(SimShip("A", 0), 0f, 0f, 0f, 15f);
        sim.AddShip(SimShip("B", 1), 0f, separation, 180f, 15f);
        return sim;
    }

    // ---------------------------------------------------------------------------------------------
    // Test registry
    // ---------------------------------------------------------------------------------------------

    public static IEnumerable<(string Name, Action Body)> All()
    {
        yield return ("BattleSimulation uses prescribed motion at event time and counts shells per salvo", TestPrescribedMotion);
        yield return ("BattleRules.SizeRatio", TestSizeRatio);
        yield return ("BattleRules.HitScale", TestHitScale);
        yield return ("BattleRules.TargetSizeFactor", TestTargetSizeFactor);
        yield return ("PenetrationTable.Lookup", TestPenetrationLookup);
        yield return ("Barrel tuning preserves legacy guns and scales each configured output once", TestBarrelTuning);
        yield return ("Normal volleys use tuned range, flight and reload data", TestTunedVolley);
        yield return ("Battle conditions compose independently and default to neutral", TestBattleConditions);
        yield return ("Battle condition choices come from the accuracy table", TestBattleConditionOptions);
        yield return ("Unchosen battle weather is rolled by weight, with the wind drawn from the weather", TestBattleWeatherRoll);
        yield return ("Flagship, crew, machinery and module damage compose once", TestShipAccuracyFactors);
        yield return ("BattleRules.Penetration", TestPenetration);
        yield return ("BattleRules.BaseHitChance", TestBaseHitChance);
        yield return ("BattleRules.SideHitChance", TestSideHitChance);
        yield return ("BattleRules.SlopedArmor", TestSlopedArmor);
        yield return ("BattleRules.RicochetChance", TestRicochetChance);
        yield return ("BattleRules.OverPenetrates", TestOverPenetrates);
        yield return ("BattleRules.PartiallyPenetrates", TestPartiallyPenetrates);
        yield return ("BattleRules.Classify", TestClassify);
        yield return ("Inner armour checks each plate against its configured penetration", TestInnerArmor);
        yield return ("Hull hits route to the correct armour and barbette", TestProtectionRouting);
        yield return ("Campaign fleets preserve inner armour and tower positions", TestSavedInnerArmor);
        yield return ("Internal barriers prevent gun hits from detonating magazines", TestProtectedMagazines);
        yield return ("BattleRules.DamageFactor", TestDamageFactor);
        yield return ("BattleRules.GunDamage", TestGunDamage);
        yield return ("BattleSimulation applies gun damage multipliers", TestSimGunDamageMultipliers);
        yield return ("BattleSimulation obeys the player's helm and target orders", TestPlayerOrders);
        yield return ("BattleSimulation holds fire on the player's order", TestHoldFire);
        yield return ("BattleShip reports the reach of its working weapons", TestWeaponRanges);
        yield return ("ShipStatTable combines part stats and maps them to effect multipliers", TestShipStatTable);
        yield return ("BattleSimulation only targets ships it has spotted", TestDetection);
        yield return ("A hidden ship that fires may reveal itself for a while", TestFiringReveals);
        yield return ("Smoke screens last, cool down and follow the ships that lay them", TestSmokeScreenLifetime);
        yield return ("Ships form divisions of three or four of one type", TestDivisionsForm);
        yield return ("Following distance scales with size, lengths and spread", TestFollowingDistance);
        yield return ("Followers keep station astern and the leader keeps to the slowest ship", TestColumnFollowing);
        yield return ("In line abreast ships keep station on both beams, two places up the division", TestLineFormation);
        yield return ("Light divisions screen or scout for the flagship's division from their own bearings", TestDivisionGuards);
        yield return ("A ship split off forms its own division; a ship can join any division of its side", TestDivisionSplitJoin);
        yield return ("A screen's station moves toward a near enemy by a share of its weapon reach", TestGuardsCloseOnEnemy);
        yield return ("A light division that follows the flagship's division falls in astern of its last ship", TestDivisionFollow);
        yield return ("Ships turn 85 degrees away from a torpedo whose track passes near them", TestTorpedoEvasion);
        yield return ("A retreating division's leader sails directly away from the enemy it fights", TestDivisionRetreat);
        yield return ("The computer's divisions retreat once their ships are broken and flooded", TestComputerRetreat);
        yield return ("A ship's estimated power weighs its price, armour, crew, speed, firepower, ammunition and damage", TestShipPower);
        yield return ("The computer's whole side retreats when its fleet's power falls below the threshold share of the enemy's", TestGeneralRetreat);
        yield return ("A side's personality scales its retreat thresholds by defence over offence", TestRetreatPersonality);
        yield return ("Ships and torpedoes move along the battle speed curve", TestBattleSpeedCurve);
        yield return ("Ships turn by the original's rudder, turn rate and turn change", TestTurning);
        yield return ("Ships gather and lose speed at the original's acceleration and deceleration", TestAcceleration);
        yield return ("Hits knock out the rudder and engine rooms, which slow the ship until repaired", TestModuleDamage);
        yield return ("Each division lays its own smoke with its leader's technology", TestDivisionSmoke);
        yield return ("The computer lays smoke only in a division that sees the enemy itself", TestDivisionAiSmoke);
        yield return ("A follower abeam of a stopped leader still closes to its station", TestFollowerClosesSideways);
        yield return ("A target is behind smoke when the line of fire passes near a smoke ship", TestTargetBehindSmoke);
        yield return ("Smoke lowers accuracy and detection", TestSmokeEffects);
        yield return ("The hit chance breakdown lists the factors that make up the hit chance", TestHitChanceBreakdown);
        yield return ("Crew training scales hit chance and gun reload by the crew's level", TestCrewTrainingInBattle);
        yield return ("Hits take crew from the stations in the struck section", TestCrewStationSplit);
        yield return ("Undermanned crew stations reload, aim, shoot and fight damage more slowly", TestCrewStations);
        yield return ("Crew damage control scales the damage-control stat, and its effects drive pumps and fire fighting", TestCrewDamageControl);
        yield return ("Each ship is credited with the damage its hits do to enemies, and crews lost are counted", TestDamageCredit);
        yield return ("Ship types with the smoke param can lay smoke", TestSmokeShipTypes);
        yield return ("The computer lays smoke when both sides are in sight, but not for the player", TestAiSmoke);
        yield return ("BattleRules.TorpedoDamage", TestTorpedoDamage);
        yield return ("BattleRules.TorpedoArmorFactor", TestTorpedoArmorFactor);
        yield return ("BattleRules.TorpedoExplodeChance", TestTorpedoExplodeChance);
        yield return ("BattleRules.FireChance", TestFireChance);
        yield return ("BattleRules.FloodingChance", TestFloodingChance);
        yield return ("BattleRules.AmmoDetonationDamage", TestAmmoDetonationDamage);
        yield return ("BattleRules.SectionMaxHp", TestSectionMaxHp);
        yield return ("BattleRules.CrewLoss", TestCrewLoss);
        yield return ("BattleSimulation crew surrender", TestCrewSurrender);
        yield return ("BattleRandom distribution and determinism", TestBattleRandom);
        yield return ("BattleRandom.Skewed mean", TestSkewedMean);
        yield return ("BattleArc path", TestBattleArc);
        yield return ("BattleRules.Arc", TestRulesArc);
        yield return ("BattleRules.ChooseShell", TestChooseShell);
        yield return ("BattleSimulation shell flights", TestShellFlights);
        yield return ("BattleSimulation torpedo expiry", TestTorpedoExpiry);
        yield return ("BattleSimulation torpedo lead", TestTorpedoLead);
        yield return ("BattleSimulation torpedo fan", TestTorpedoFan);
        yield return ("BattleSimulation torpedo hits", TestTorpedoHits);
        yield return ("BattleSimulation torpedo arming", TestTorpedoArming);
        yield return ("BattleSimulation torpedo faults", TestTorpedoFaults);
        yield return ("BattleSection.AddDamage overflow", TestSectionAddDamage);
        yield return ("BattleSimulation damage spread factors", TestSimDamageSpread);
        yield return ("BattleSimulation spread skips full sections", TestSimSpreadSkipsFullSections);
        yield return ("BattleSimulation stops after a winner", TestSimStopsAfterWinner);
        yield return ("BattleSimulation ends a battle without contact", TestSimStalemate);
        yield return ("BattleSimulation checksum covers orders", TestChecksumState);
        yield return ("BattleRandom.Skewed draws the downside first", TestSkewedOrder);
        yield return ("BattleSimulation water spread", TestWaterSpread);
        yield return ("BattleSimulation determinism", TestSimDeterminism);
        yield return ("BattleSimulation battle invariants", TestSimBattle);
        yield return ("BattleSimulation out-of-range no fire", TestSimOutOfRange);
        yield return ("BattleSimulation structure sink", TestSimStructureSink);
        yield return ("A ship is burning or flooding while any section is", TestShipStatus);
        yield return ("Gun aim groups range per caliber, double-add while locked, and decay on maneuver", TestGunAimModel);
        yield return ("Continuous fire and flooding damage crew, and turret hits scale crew damage", TestPerTickCrewLossAndTurretMultiplier);
        yield return ("Ranging gun groups pace salvos by aimSalvoDelay until locked", TestAimSalvoDelay);
        yield return ("Hit chance applies long-range, technology and turret-barrel accuracy factors", TestAccuracyFactors);
    }

    // ---------------------------------------------------------------------------------------------
    // Formula tests
    // ---------------------------------------------------------------------------------------------

    private static void TestSizeRatio()
    {
        Close(BattleRules.SizeRatio(10000f), 0.6, msg: "SizeRatio(10000)");
        Close(BattleRules.SizeRatio(20000f), 1.0, msg: "SizeRatio(20000)");
        Close(BattleRules.SizeRatio(45000f), 2.0, msg: "SizeRatio(45000)");
        Close(BattleRules.SizeRatio(0f), 0.2, msg: "SizeRatio(0)");
    }

    private static void TestHitScale()
    {
        Close(BattleRules.HitScale(20000f), 1.0, msg: "HitScale(20000)");
        Close(BattleRules.HitScale(45000f), 0.6597539553864471, msg: "HitScale(45000)");
        Close(BattleRules.HitScale(10000f), 1.3586551826765378, msg: "HitScale(10000)");
    }

    private static void TestTargetSizeFactor()
    {
        // hit_size stat is 0, so Remap(0,0,3,1,1.2) = 1.0.
        Close(BattleRules.TargetSizeFactor(0f), 0.125, msg: "TargetSizeFactor(0)");
        Close(BattleRules.TargetSizeFactor(32500f), 2.4328125, msg: "TargetSizeFactor(32500)");
        Close(BattleRules.TargetSizeFactor(100000f), 2.8125, msg: "TargetSizeFactor(100000)");
        Close(BattleRules.TargetSizeFactor(200000f), 3.375, msg: "TargetSizeFactor(200000)");
    }

    private static void TestPenetrationLookup()
    {
        var table = Table();
        // Section 9 worked example 8: 1-inch gun, side, 2.5 km.
        Close(table.Lookup(1.0f, 2.5f, true), 143.08968745625, msg: "Lookup(1in,2.5km,side)");
        Close(table.Lookup(1.0f, 1.0f, true), 170.0569214, msg: "Lookup(1in,1km,side) exact key");
        // Synthetic linear row (200-4*km): between km 1 (196) and km 5 (180).
        Close(table.Lookup(2.0f, 2.5f, true), 190.0, msg: "Lookup(2in,2.5km,side)");
        // Extrapolation beyond last key (km 50): uses km 40 (40) and km 50 (0) -> negative -> clamp 0.
        Close(table.Lookup(2.0f, 60f, true), 0.0, msg: "Lookup(2in,60km,side) never below 0");
        // Horizontal (deck) below first key km 5: uses km 5 (90) and km 10 (80) -> extrapolate.
        Close(table.Lookup(2.0f, 2.5f, false), 95.0, msg: "Lookup(2in,2.5km,deck)");
        // Fractional calibre 2.5: lerp between 2-inch (190) and 3-inch (290) rows.
        Close(table.Lookup(2.5f, 2.5f, true), 240.0, msg: "Lookup(2.5in,2.5km,side)");
    }

    private static void TestPenetration()
    {
        var rules = Rules();
        var gun1 = Gun("g1", caliberInch: 1.0f, penetration: 1.0f);
        // table(1in,2.5km,side)=143.0896875; mark.Penetration=1; caliberMod=Lerp(0.125,1.25,1/21)=0.17857143
        Close(rules.Penetration(gun1, 1, true, 2500f, ShellType.AP),
            25.551729902901787, msg: "Penetration 1in AP side 2500m");
        Close(rules.Penetration(gun1, 1, true, 2500f, ShellType.HE),
            6.387932475725447, msg: "Penetration 1in HE side 2500m (he_penetration_mod)");
        // impact velocity 625 -> Lerp(1,1.25,0.5)=1.125
        Close(rules.Penetration(gun1, 1, true, 2500f, ShellType.AP, 625f),
            28.74569614076451, msg: "Penetration 1in AP side 2500m v=625");

        var gun2 = Gun("g2", caliberInch: 2.0f, penetration: 1.5f);
        // table(2in,2.5km,side)=190; mark.Penetration=1.5; caliberMod=Lerp(0.125,1.25,2/21)=0.23214286
        Close(rules.Penetration(gun2, 1, true, 2500f, ShellType.AP),
            66.16071428571429, msg: "Penetration 2in AP side 2500m mark=1.5");
    }

    private static void TestBaseHitChance()
    {
        // Section 9 worked example 12 values.
        var gun = Gun("h12", caliberInch: 12f, hitChanceMult: 1.529304623f, k: 0.00001638748361f, b: 0.437170367f,
            muzzleVelocity: 696.7485f, rangeMeters: 10000f);
        var rules = Rules();
        Close(rules.BaseHitChance(gun, 1, distanceMeters: 5000f), 0.01806789700243662, 1e-3, "BaseHitChance x=0.5");
        Close(rules.BaseHitChance(gun, 1, distanceMeters: 10000f), 0.003755310146064082, 1e-3, "BaseHitChance x=1.0");
        Close(rules.BaseHitChance(gun, 1, distanceMeters: 12000f), 0.0, msg: "BaseHitChance beyond range");
    }

    private static void TestSideHitChance()
    {
        // Section 9 example 6.
        Close(BattleRules.SideHitChance(0f), 99.00990099009901, msg: "SideHitChance 0deg");
        Close(BattleRules.SideHitChance(90f), 0.9900990099009901, msg: "SideHitChance 90deg");
        Close(BattleRules.SideHitChance(45f), 41.42135623730951, msg: "SideHitChance 45deg");
        Close(BattleRules.SideHitChance(45f, 0.5f), 50.0, msg: "SideHitChance 45deg deckRatio 0.5");
    }

    private static void TestSlopedArmor()
    {
        Close(BattleRules.SlopedArmor(300f, true, 0f, 0f), 300.0, msg: "SlopedArmor side flat");
        Close(BattleRules.SlopedArmor(300f, true, 30f, 20f), 368.64199404275047, msg: "SlopedArmor side desc30 obl20");
        Close(BattleRules.SlopedArmor(300f, false, 30f, 0f), 346.4101615137755, msg: "SlopedArmor deck desc30");
        // deck at 0 descent: sin(clamp(0,0.1,90)) = sin(0.1 deg).
        Close(BattleRules.SlopedArmor(300f, false, 0f, 0f), 171887.42580574058, msg: "SlopedArmor deck desc0");
        // section damage 400 -> Lerp(1,1.55,1) = 1.55.
        Close(BattleRules.SlopedArmor(300f, true, 0f, 0f, 1f, 400f), 193.54838709677418,
            msg: "SlopedArmor side sectionDamage 400");
        // sloping 0 -> obliquity folded to 0.
        Close(BattleRules.SlopedArmor(300f, true, 0f, 0f, 0f), 300.0, msg: "SlopedArmor side sloping 0");
    }

    private static void TestRicochetChance()
    {
        // AMBIGUITY: the spec's "random" and the "ricochet_chance" stat effect terms are not applied here;
        // this function returns the deterministic base percent (chance * clamp01((angle-30)/20)).
        var rules = Rules();
        Close(rules.RicochetChance(200f, 100f, 40f, false), 0.0, msg: "RicochetChance above no_ricochet_threshold");
        Close(rules.RicochetChance(100f, 100f, 40f, false), 27.5, msg: "RicochetChance side 40deg");
        Close(rules.RicochetChance(100f, 100f, 40f, true), 37.5, msg: "RicochetChance turret 40deg");
        Close(rules.RicochetChance(100f, 100f, 25f, false), 0.0, msg: "RicochetChance below ricochet_angle_from");
        Close(rules.RicochetChance(100f, 100f, 60f, false), 55.0, msg: "RicochetChance side 60deg");
    }

    private static void TestOverPenetrates()
    {
        // Section 9 example 9.
        var rules = Rules();
        Assert(rules.OverPenetrates(200f, 100f, 0f, 1f), "OverPenetrates(200,100,0,1) must be true");
        Assert(!rules.OverPenetrates(199.0f, 100f, 0f, 1f), "OverPenetrates(199,100,0,1) must be false");
        Assert(rules.OverPenetrates(215f, 100f, 10f, 1f), "OverPenetrates(215,100,10,1) must be true (req 214.5688)");
        Assert(!rules.OverPenetrates(214f, 100f, 10f, 1f), "OverPenetrates(214,100,10,1) must be false");
        // sizeRatio 2 -> req * 2^0.25 = 237.8414.
        Assert(!rules.OverPenetrates(220f, 100f, 0f, 2f), "OverPenetrates(220,100,0,2) must be false");
        Assert(rules.OverPenetrates(238f, 100f, 0f, 2f), "OverPenetrates(238,100,0,2) must be true");
    }

    private static void TestPartiallyPenetrates()
    {
        // Section 9 example 10.
        var rules = Rules();
        Assert(rules.PartiallyPenetrates(ShellType.AP, 30f, 30.15f, 100f), "Partial AP 30deg pen 30.15 must be true");
        Assert(!rules.PartiallyPenetrates(ShellType.AP, 30f, 30.0f, 100f), "Partial AP 30deg pen 30 must be false");
        Assert(rules.PartiallyPenetrates(ShellType.AP, 30f, 10f, 0f), "Partial with zero armour must be true");
        // HE triples the angle before sin.
        Assert(rules.PartiallyPenetrates(ShellType.HE, 10f, 30.15f, 100f), "Partial HE 10deg pen 30.15 must be true");
        // At angle 0 the required pen is 0, so even pen 0 is a partial penetration.
        Assert(rules.PartiallyPenetrates(ShellType.AP, 0f, 0f, 100f), "Partial AP 0deg pen 0 must be true");
    }

    private static void TestClassify()
    {
        var rules = Rules();
        Assert(rules.Classify(ShellType.AP, 250f, 100f, 0f, 1f) == HitResult.OverPenetration, "Classify over");
        Assert(rules.Classify(ShellType.AP, 150f, 100f, 0f, 1f) == HitResult.Penetration, "Classify penetration");
        Assert(rules.Classify(ShellType.AP, 50f, 100f, 30f, 1f) == HitResult.Partial, "Classify partial");
        Assert(rules.Classify(ShellType.AP, 20f, 100f, 30f, 1f) == HitResult.Blocked, "Classify blocked");
    }

    private static void TestDamageFactor()
    {
        var rules = Rules();
        Close(rules.DamageFactor(HitResult.Blocked, ShellType.AP, 30f), 0.0, msg: "DamageFactor blocked");
        Close(rules.DamageFactor(HitResult.Penetration, ShellType.AP, 30f), 1.0, msg: "DamageFactor penetration");
        Close(rules.DamageFactor(HitResult.Ricochet, ShellType.AP, 30f), 0.0, msg: "DamageFactor ricochet");
        // Section 9 example 11.
        Close(rules.DamageFactor(HitResult.Partial, ShellType.AP, 30f), 0.36373066958946426, msg: "DamageFactor partial AP 30");
        Close(rules.DamageFactor(HitResult.Partial, ShellType.AP, 45f), 0.29698484809834996, msg: "DamageFactor partial AP 45");
        Close(rules.DamageFactor(HitResult.Partial, ShellType.HE, 45f), 0.42, msg: "DamageFactor partial HE 45");
        Close(rules.DamageFactor(HitResult.OverPenetration, ShellType.AP, 0f), 0.336, msg: "DamageFactor over 0");
        Close(rules.DamageFactor(HitResult.OverPenetration, ShellType.AP, 30f), 1.288, msg: "DamageFactor over 30");
        Close(rules.DamageFactor(HitResult.OverPenetration, ShellType.AP, 90f), 2.24, msg: "DamageFactor over 90");
    }

    private static void TestBarrelTuning()
    {
        var rules = RulesWith(("gun_length_firerate_max", "-0.6"), ("gun_length_velocity_max", "0.4"),
            ("gun_length_range_max", "0.8"), ("gun_length_penetration_max", "0.2"),
            ("openuad_barrel_accuracy_max", "0.2"), ("openuad_barrel_damage_max", "0.4"));
        var gun = BattleGun("fixture", Gun("fixture", 5f), 0f, 0f, 180f);
        Assert(ReferenceEquals(rules.TuneBarrel(gun), gun), "standard barrels keep the original data");
        Assert(ReferenceEquals(rules.TuneBarrel(gun with { BarrelLengthRatio = float.NaN }).Gun, gun.Gun),
            "an unknown length keeps the original gun");
        Assert(ReferenceEquals(Rules().TuneBarrel(gun with { BarrelLengthRatio = 1.5f }).Gun, gun.Gun),
            "an absent tuning table leaves length neutral");

        var tuned = rules.TuneBarrel(gun with { BarrelLengthRatio = 1.5f });
        var mark = tuned.Gun.Mark(1);
        Assert(ReferenceEquals(rules.TuneBarrel(tuned), tuned), "resolved shell data cannot be tuned twice");
        Close(mark.FireRate, 7);
        Close(mark.MuzzleVelocity, 960);
        Close(mark.RangeMeters, 21000);
        Close(mark.Accuracy, 1.1);
        Close(rules.Penetration(tuned.Gun, 1, true, 6000f, ShellType.AP),
            rules.Penetration(gun.Gun, 1, true, 6000f, ShellType.AP) * 1.1);
        Close(rules.GunDamage(tuned.Gun, ShellType.AP, ShipType()),
            rules.GunDamage(gun.Gun, ShellType.AP, ShipType()) * 1.2);
        Close(gun.Gun.Mark(1).MuzzleVelocity, 800);
        Assert(rules.TuneBarrel(gun with { BarrelLengthRatio = 3f }).Gun.Mark(1) ==
            rules.TuneBarrel(gun with { BarrelLengthRatio = 2f }).Gun.Mark(1), "the long endpoint is bounded");
    }

    private static void TestTunedVolley()
    {
        var rules = RulesWith(("gun_length_firerate_max", "-0.5"), ("gun_length_velocity_max", "0.5"),
            ("gun_length_range_max", "0.6"), ("gun_recoil_factor", "3"), ("gun_recoil_dissipating_speed", "1"));
        var gun = BattleGun("fixture", Gun("fixture", 5f, rangeMeters: 3000f), 0f, 0f, 180f);
        var armor = new ArmorScheme();

        (BattleSimulation Sim, BattleShip Shooter, BattleShip Target, BattleEvent[] Events) Run(BattleGunSpec mount)
        {
            var sim = new BattleSimulation(rules, 23) { AutoOrders = false };
            var a = sim.AddShip(Battleship("A", 0, ShipType(), 30000f, armor, new[] { mount }), 0f, 0f, 0f, 0f);
            var b = sim.AddShip(Battleship("B", 1, ShipType(), 30000f, armor, Array.Empty<BattleGunSpec>()),
                0f, 3500f, 180f, 0f);
            return (sim, a, b, sim.NextTick().ToArray());
        }

        Assert(Run(gun).Events.All(e => e.Kind != BattleEventKind.GunFired), "standard gun is out of range");
        var longGun = gun with { BarrelLengthRatio = 2f };
        var tuned = Run(longGun);
        Assert(tuned.Events.Count(e => e.Kind == BattleEventKind.GunFired) == 1, "long barrel extends firing range");
        Close(tuned.Shooter.Guns[0].ReloadLeft, 12);
        Close(Run(longGun with { ReloadSeconds = 9f }).Shooter.Guns[0].ReloadLeft, 9, msg: "measured reload overrides tuning");
        Close(Run(longGun with { ReloadSeconds = float.PositiveInfinity }).Shooter.Guns[0].ReloadLeft, 12,
            msg: "invalid measured interval falls back to the tuned fire rate");
        var noFireRate = longGun with { Gun = longGun.Gun with { Marks = [longGun.Gun.Mark(1) with { FireRate = 0f }] } };
        Assert(Run(noFireRate with { ReloadSeconds = float.NaN }).Events.All(e => e.Kind != BattleEventKind.GunFired),
            "an invalid interval must not fire when no fallback exists");
        Close(Run(noFireRate with { ReloadSeconds = 9f }).Shooter.Guns[0].ReloadLeft, 9,
            msg: "a measured interval can supply the entire reload time");
        var shell = tuned.Sim.Shells.First();
        var firing = rules.TuneBarrel(longGun);
        var expectedArc = rules.Arc(firing.Gun, firing.Mark, ShellType.AP, 3500f)!;
        Close(shell.Arc.FlightTime, expectedArc.FlightTime, msg: "flight uses the adjusted velocity");
        Close(tuned.Shooter.Recoil, 0.09, msg: "three barrels create one salvo penalty");
        tuned.Sim.NextTick();
        Assert(tuned.Shooter.Recoil < 0.09f && tuned.Shooter.Recoil > 0f, "recoil recovers between salvos");
    }

    private static void TestBattleConditions()
    {
        float Chance(BattleConditions? conditions)
        {
            var sim = new BattleSimulation(Rules(), 23, conditions);
            var gun = BattleGun("fixture", Gun("fixture", 5f, hitChanceMult: 0.1f), 0f, 0f, 180f);
            var a = sim.AddShip(Battleship("A", 0, ShipType(), 30000f, new(), new[] { gun }), 0f, 0f, 0f, 0f);
            var b = sim.AddShip(Battleship("B", 1, ShipType(), 30000f, new(), Array.Empty<BattleGunSpec>()), 0f, 4000f, 0f, 0f);
            return sim.HitChance(a, gun, b, 4000f);
        }

        float standard = Chance(null);
        Assert(standard > 0f, "fixture needs a nonzero base chance");
        Assert(Chance(new()) == standard, "empty conditions are neutral");
        Close(Chance(new(10f, -20f, -40f, -50f, -25f)), standard * 1.1 * 0.8 * 0.6 * 0.5 * 0.75);
        Assert(Chance(new(WindPercent: -1000f)) == 0f, "penalties cannot make a chance negative");
        Assert(Chance(new(WindPercent: float.NaN)) == standard, "invalid weather falls back to neutral");
    }

    private static void TestBattleWeatherRoll()
    {
        // The table's sub-names, spelled out here rather than taken from the code under test.
        string[] winds = { "none", "very_light", "light", "average", "strong", "very_strong" };
        string[] seas = { "none", "very_light", "light", "average", "heavy", "very_heavy" };
        // Invented weights, unequal, with zero and negative weights that must never roll.
        var table = UadCsvParser.ParseVanilla("accuracies",
            ("@name,enabled,type,subName,nameUi,accuracy,detection,weight\n" +
             "daytime,,daytime,,Time,,,\nd_a,,daytime,a,A,0,0,3\nd_b,,daytime,b,B,0,0,1\nd_z,,daytime,z,Z,0,0,0\nd_n,,daytime,n,N,0,0,-1\n" +
             "weather,,weather,,Weather,,,\nw_clear,,weather,clear,Clear,0,0,4\nw_fog,,weather,fog,Fog,0,0,0\nw_cloud,,weather,cloud,Cloud,0,0,2\n" +
             "w_overcast,,weather,overcast,Overcast,0,0,2\nw_haze,,weather,haze,Haze,0,0,-3\nw_rain,,weather,rain,Rain,0,0,1\nw_storm,,weather,storm,Storm,0,0,1\n" +
             string.Concat(winds.Select(c => $"wind_{c},,wind,{c},{c},0,,-1\n")) +
             string.Concat(seas.Select(c => $"waves_{c},,waves,{c},{c},0,,-1\n"))).Select(c => (byte)c).ToArray(), "accuracies");
        var options = BattleConditionOptions.FromGameData(new LoadedGameData(new Dictionary<string, CsvTable> { ["accuracies"] = table },
            new ParamStore(new Dictionary<string, string>()), Array.Empty<string>(), Array.Empty<DataDiagnostic>()));
        Assert(options.Find(BattleConditionOptions.Daytime, "a")?.Weight == 3f && options.Find(BattleConditionOptions.Wind, "none")?.Weight == -1f,
            "weights are read from the table");

        var expectedWinds = new Dictionary<string, int[]>
        {
            ["clear"] = new[] { 0, 1 }, ["cloud"] = new[] { 0, 1 }, ["overcast"] = new[] { 1, 2, 3 }, ["rain"] = new[] { 3, 4 }, ["storm"] = new[] { 4, 5 },
        };
        var expectedShare = new Dictionary<string, float> { ["clear"] = 0.4f, ["cloud"] = 0.2f, ["overcast"] = 0.2f, ["rain"] = 0.1f, ["storm"] = 0.1f };
        var seen = expectedWinds.Keys.ToDictionary(k => k, _ => new HashSet<int>());
        var weatherCount = expectedWinds.Keys.ToDictionary(k => k, _ => 0);
        int a = 0;
        const int Rolls = 8000;
        for (ulong seed = 0; seed < Rolls; seed++)
        {
            var w = options.Roll(seed);
            Assert(w.Daytime is { SubName: "a" or "b" }, $"zero and negative weights never roll: {w.Daytime?.SubName}");
            Assert(w.Weather is not null && expectedWinds.ContainsKey(w.Weather.SubName), $"zero and negative weather weights never roll: {w.Weather?.SubName}");
            if (w.Daytime!.SubName == "a") a++;
            weatherCount[w.Weather!.SubName]++;
            int wind = Array.IndexOf(winds, w.Wind!.SubName);
            seen[w.Weather.SubName].Add(wind);
            Assert(w.Waves?.SubName == seas[wind], $"the sea's class follows the wind's: {w.Wind.SubName} with {w.Waves?.SubName}");
            Assert(w == options.Roll(seed), "the same seed rolls the same weather");
        }
        Assert(Math.Abs(a / (float)Rolls - 0.75f) < 0.03f, $"a three-to-one weight rolls about three times in four: {a}/{Rolls}");
        foreach (var (weather, share) in expectedShare)
            Assert(Math.Abs(weatherCount[weather] / (float)Rolls - share) < 0.025f, $"{weather} rolls by its weight: {weatherCount[weather]}/{Rolls}, expected {share:P0}");
        foreach (var (weather, expected) in expectedWinds)
            Assert(seen[weather].OrderBy(x => x).SequenceEqual(expected), $"{weather} draws winds {string.Join(",", expected)}, got {string.Join(",", seen[weather].OrderBy(x => x))}");
        Assert(BattleConditionOptions.WindRange(null) == (0, 2), "unknown weather draws winds as a clear sky");

        var huge = new BattleConditionOptions(new[] { "x", "y" }.Select(id =>
            new BattleConditionOption(BattleConditionOptions.Weather, id, id, id, 0f) { Weight = 2e38f }));
        Assert(Enumerable.Range(0, 50).All(seed => huge.Roll((ulong)seed).Weather is not null), "very large weights still roll a row");

        var empty = new BattleConditionOptions(Array.Empty<BattleConditionOption>()).Roll(1);
        Assert(empty == new BattleWeather(null, null, null, null) && empty.Conditions == new BattleConditions(),
            "a missing table rolls nothing and the battle stays neutral");
    }

    private static void TestBattleConditionOptions()
    {
        // Invented rows in the table's shape: a header row per group, then its choices.
        var table = UadCsvParser.ParseVanilla("accuracies",
            ("@name,enabled,type,subName,nameUi,accuracy,detection\n" +
             "daytime,,daytime,,Time,0,0\nday_a,,daytime,a,Bright,10,5\nday_b,,daytime,b,,-30,-40\n" +
             "weather,,weather,,Weather,0,0\nwet,,weather,wet,Wet,-20,-25\nwind_x,,wind,x,Breeze,-5,\n" +
             "crew_x,,crew,x,Crew,50\n").Select(c => (byte)c).ToArray(), "accuracies");
        var data = new LoadedGameData(new Dictionary<string, CsvTable> { ["accuracies"] = table },
            new ParamStore(new Dictionary<string, string>()), Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        var options = BattleConditionOptions.FromGameData(data);
        Assert(options.In(BattleConditionOptions.Daytime).Select(o => o.Id).SequenceEqual(new[] { "day_a", "day_b" }), "group headers are skipped");
        Assert(options.Find(BattleConditionOptions.Daytime, "B") is { Label: "b", AccuracyPercent: -30f }, "a blank label falls back to the sub-name");
        Assert(options.In("crew").Count == 0, "only battle-condition groups are offered");
        Assert(options.In(BattleConditionOptions.Waves).Count == 0, "a group the table lacks is empty");
        var conditions = BattleConditionOptions.Conditions(options.Find(BattleConditionOptions.Daytime, "a"),
            options.Find(BattleConditionOptions.Weather, "wet"), options.Find(BattleConditionOptions.Wind, "x"), null);
        Assert(conditions == new BattleConditions(10f, -20f, -5f, 0f, 0f) { DetectionPercent = -20f },
            $"conditions carry the chosen percentages, detection summed and a blank one neutral: {conditions}");
        var glare = new BattleConditionOption(BattleConditionOptions.Glare, "g", "g", "Glare", -10f) { DetectionPercent = -90f };
        Assert(BattleConditionOptions.Conditions(null, null, null, null, glare).DetectionPercent == 0f, "glare does not affect detection");
        var empty = BattleConditionOptions.FromGameData(new LoadedGameData(new Dictionary<string, CsvTable>(),
            new ParamStore(new Dictionary<string, string>()), Array.Empty<string>(), Array.Empty<DataDiagnostic>()));
        Assert(empty.In(BattleConditionOptions.Weather).Count == 0, "a missing table offers nothing");
    }

    private static void TestShipAccuracyFactors()
    {
        var rules = RulesWith(("near_flagman_range", "100"), ("far_flagman_range", "300"),
            ("near_flagman_acc", "0.5"), ("far_flagman_acc", "-0.2"),
            ("conning_tower_damage_acc_loss", "0.6"), ("fire_control_damage_acc_loss", "0.5"),
            ("crew_main_guns_penalty_long_accuracy", "0.5"), ("crew_sec_guns_penalty_long_accuracy", "0.25"),
            ("engine_vibrations_base", "0.4"), ("acc_speed_self_mod", "0.1"));
        var sim = new BattleSimulation(rules, 23);
        var gun = BattleGun("fixture", Gun("fixture", 5f, hitChanceMult: 0.1f), 0f, 0f, 180f);
        var spec = Battleship("A", 0, ShipType(), 30000f, new(), new[] { gun }) with
        {
            TotalCrew = 100f,
            CruiseSpeedKnots = 12.5f
        };
        var a = sim.AddShip(spec, 0f, 0f, 0f, 0f);
        var b = sim.AddShip(spec with { Side = 1, IsFlagship = true }, 0f, 4000f, 0f, 0f);
        float baseline = sim.HitChance(a, gun, b, 4000f);
        Assert(baseline > 0f, "fixture needs a nonzero base chance");
        var flag = sim.AddShip(spec with { IsFlagship = true }, 50f, 0f, 0f, 0f);
        Close(sim.HitChance(a, gun, b, 4000f), baseline * 1.5);
        flag.X = 200f;
        Close(sim.HitChance(a, gun, b, 4000f), baseline);
        flag.X = 500f;
        Close(sim.HitChance(a, gun, b, 4000f), baseline * 0.8);

        a.SpeedKnots = 12.5f;
        a.Recoil = 0.2f;
        a.LoseCrew(50f);
        a.ConningTowerDamaged = true;
        a.FireControlDamaged = true;
        float expected = baseline * 0.8f * 1.1f * 0.9f * 0.8f * 0.6f * 0.5f;
        Close(sim.HitChance(a, gun, b, 4000f), expected * 0.75);
        Close(sim.HitChance(a, gun with { IsMain = false }, b, 4000f), expected * 0.875);
    }

    private static void TestInnerArmor()
    {
        var rules = RulesWith(
            ("penetration_1st_layer_reduction", "0.75"),
            ("penetration_2nd_layer_reduction", "0.5"),
            ("penetration_3rd_layer_reduction", "0.25"));
        HitResult Resolve(InnerArmor layers, float penetration = 200f) =>
            rules.ClassifyProtectedHit(ShellType.AP, penetration, 90f, 30f, 1f, layers, 0f);

        Assert(Resolve(new(4f, 3.5f, 1.5f)) == HitResult.Penetration,
            "All three plates pass at 150, 100 and 50 mm of penetration");
        Assert(Resolve(new(6f, 0f, 0f)) == HitResult.Partial, "first plate stops the shell");
        Assert(Resolve(new(4f, 4f, 0f)) == HitResult.Partial, "second plate stops the shell");
        Assert(Resolve(new(4f, 3f, 2f)) == HitResult.Partial, "third plate stops the shell");
        Assert(Resolve(new(0f, 4f, 0f)) == HitResult.Partial, "missing first plate does not renumber the second");
        Assert(Resolve(new(4f, 3f, 2f), 1f) == HitResult.Blocked, "outer plate still blocks first");
        Assert(Resolve(default) == rules.Classify(ShellType.AP, 200f, 90f, 30f, 1f),
            "existing ships without internal armour retain their classification");

        var increasing = RulesWith(
            ("penetration_1st_layer_reduction", "0.25"),
            ("penetration_2nd_layer_reduction", "0.9"));
        Assert(increasing.ClassifyProtectedHit(ShellType.AP, 200f, 90f, 30f, 1f, new(1f, 3f, 0f), 0f)
            == HitResult.Partial, "a later plate cannot give back lost penetration");
    }

    private static void TestProtectionRouting()
    {
        var rules = RulesWith(("barbette_armor_modifier", "2"), ("penetration_1st_layer_reduction", "0.5"));
        var sim = new BattleSimulation(rules, 3);
        var armor = new ArmorScheme(BarbetteInches: 3f)
        {
            InnerBelt = new(5f, 0f, 0f),
            InnerDeck = new(1f, 0f, 0f),
        };
        var gun = BattleGun("main", Gun("g", 12f), -10f, 0f, 180f);
        var spec = Battleship("target", 1, ShipType(), 30000f, armor, new[] { gun })
            with { CitadelMinZ = -50f, CitadelMaxZ = 50f };
        var ship = sim.AddShip(spec, 0f, 0f, 0f, 0f);
        HitResult Hit(float z, bool side, bool turretHit = false) =>
            sim.ClassifyGunHit(ship, ship.Sections[ship.SectionAt(z, side ? 1 : 3)], side, turretHit,
                ShellType.AP, 200f, 90f, 30f);

        Assert(Hit(10f, true) == HitResult.Partial, "side hit uses the thicker inner belt");
        Assert(Hit(10f, false) == HitResult.Penetration, "deck hit uses the thinner inner deck");
        Assert(Hit(90f, true) == HitResult.Penetration, "bow hit does not cross citadel armour");
        Assert(Hit(-10f, false) == HitResult.Partial, "barbette stops a shell that passes through the inner deck");
        Assert(Hit(-10f, false, turretHit: true) == HitResult.Penetration, "direct turret hit uses its own plates");

        HitResult Under(BattleGunSpec mount)
        {
            var other = new BattleSimulation(rules, 3);
            var target = other.AddShip(Battleship("target", 1, ShipType(), 30000f, armor, new[] { mount })
                with { CitadelMinZ = -50f, CitadelMaxZ = 50f }, 0f, 0f, 0f, 0f);
            return other.ClassifyGunHit(target, target.Sections[target.SectionAt(-10f, 3)], false, false, ShellType.AP, 200f, 90f, 30f);
        }
        Assert(Under(gun with { BarbetteArmorInches = 0f }) == HitResult.Penetration, "a gun's own saved barbette replaces the ship's");
        Assert(Under(gun with { BarbetteArmorInches = 3f }) == HitResult.Partial, "a gun's own barbette protects like the ship's");
        Assert(Under(gun with { IsCasemate = true }) == HitResult.Penetration, "a casemate stands on no barbette");
        Assert(Under(gun with { Gun = Gun("small", 2f) }) == HitResult.Penetration, "a small calibre carries no barbette");

        HitResult UnderPair(BattleGunSpec first, BattleGunSpec second, ArmorScheme scheme)
        {
            var other = new BattleSimulation(rules, 3);
            var target = other.AddShip(Battleship("target", 1, ShipType(), 30000f, scheme, new[] { first, second })
                with { CitadelMinZ = -50f, CitadelMaxZ = 50f }, 0f, 0f, 0f, 0f);
            return other.ClassifyGunHit(target, target.Sections[target.SectionAt(-10f, 3)], false, false, ShellType.AP, 200f, 90f, 30f);
        }
        var thin = gun with { BarbetteArmorInches = 0f };
        var thick = gun with { Name = "second", BarbetteArmorInches = 3f };
        var noBarbette = armor with { BarbetteInches = 0f };
        Assert(UnderPair(thin, thick, noBarbette) == HitResult.Partial && UnderPair(thick, thin, noBarbette) == HitResult.Partial,
            "the thickest barbette in the section counts, in either order, even when the ship has none");

        var plates = new BattleSimulation(RulesWith(("w_small_gun_armor_threshold", "8")), 3);
        var scheme = new ArmorScheme(TurretInches: 9f, TurretTopInches: 4f, SecondaryTurretInches: 2f);
        var big = BattleGun("big", Gun("big", 12f), 0f, 0f, 180f);
        var light = BattleGun("light", Gun("light", 4f), 0f, 0f, 180f);
        Assert(plates.TurretPlate(big, scheme, true) == 9f && plates.TurretPlate(big, scheme, false) == 4f, "main calibre uses the main turret plates");
        Assert(plates.TurretPlate(light, scheme, true) == 2f && plates.TurretPlate(light, scheme, false) == 1f, "small calibre uses secondary plates, half on the roof");
        var own = big with { SideArmorInches = 7f, TopArmorInches = 3f };
        Assert(plates.TurretPlate(own, scheme, true) == 7f && plates.TurretPlate(own, scheme, false) == 3f, "a gun's own side and roof replace the ship's");
        Assert(plates.TurretPlate(light with { SideArmorInches = 0f }, scheme, true) == 0f, "an explicit zero is kept");
    }

    private static void TestProtectedMagazines()
    {
        var rules = RulesWith(("ammo_detonation_chance", "200"), ("ammo_detonation_big_cal", "1"), ("w_armor_barbette_gun_caliber_threshold", "1"));
        var gun = Gun("fixture", 2f, damageMod: 1f, hitChanceMult: 1f, k: 1f, b: 1f,
            ammo: 1000, muzzleVelocity: 950f, rangeMeters: 10000f, fireRate: 10f);

        List<BattleEvent> Run(ArmorScheme armor)
        {
            var sim = new BattleSimulation(rules, 17) { AutoOrders = false };
            var shooter = Battleship("shooter", 0, ShipType(), 30000f, new ArmorScheme(),
                new[] { BattleGun("g", gun, 5f, 0f, 180f, barrels: 96) });
            var mounts = Enumerable.Range(0, 10)
                .Select(i => BattleGun($"mount {i}", gun, -90f + 20f * i, 0f, 0f)).ToArray();
            var target = Battleship("target", 1, ShipType(), 30000f, armor, mounts)
                with { CitadelMinZ = -60f, CitadelMaxZ = 60f };
            sim.AddShip(shooter, 0f, 0f, 0f, 0f);
            var ship = sim.AddShip(target, 0f, 200f, 90f, 0f);
            return Enumerable.Range(0, 30).SelectMany(_ => sim.NextTick()).Where(e => e.Ship == ship).ToList();
        }

        var baseline = new ArmorScheme(TurretInches: 100f, TurretTopInches: 100f, SecondaryTurretInches: 100f);
        var control = Run(baseline);
        Assert(control.Any(e => e.Kind == BattleEventKind.Detonation),
            "control run needs a detonation to exercise the magazine check");
        var protectedHits = Run(baseline with { BarbetteInches = 100f });
        Assert(protectedHits.Any(e => e.Kind == BattleEventKind.Hit && e.Result == HitResult.Partial),
            "barbette produces partial hits in live strike resolution");
        Assert(protectedHits.All(e => e.Kind != BattleEventKind.Detonation),
            "shots stopped by armour cannot trigger magazine rolls");
    }

    private static void TestSavedInnerArmor()
    {
        var type = ShipType();
        var tower = new PartSpec("bridge", "tower_main", "", 0f, 0f, 0f, 0f, 0, 0f, 0f, 0f);
        var catalog = new ShipCatalog(new Dictionary<string, PartSpec> { [tower.Name] = tower }, new Dictionary<string, GunSpec>(),
            new Dictionary<string, ComponentSpec>(), new Dictionary<string, HullDataSpec>(), new Dictionary<string, MountSpec>())
        {
            ShipTypes = new Dictionary<string, ShipTypeSpec> { ["bb"] = type },
        };
        var saved = new SavedShip("Fixture", "bb", "test", "hull", 1000f, 1900, 100f, 12f,
            new Dictionary<string, float>
            {
                ["InnerBelt_1st"] = 25.4f, ["InnerBelt_3rd"] = 50.8f,
                ["InnerDeck_2nd"] = 12.7f, ["Barbette"] = 50.8f,
            }, new[] { new SavedShipPart(tower.Name, 0f, 4f, 14f, 0f) });
        var spec = CampaignFleet.ToFleetShip(saved, catalog)!.Spec;
        Assert(spec.ConningTowerZ == 14f && spec.FireControlZ is null, "saved module locations remain optional");
        var armor = spec.Armor;
        Assert(armor.InnerBelt == new InnerArmor(1f, 0f, 2f), "saved belt plates retain their slots");
        Assert(armor.InnerDeck == new InnerArmor(0f, 0.5f, 0f), "saved deck plates convert to inches");
        Close(armor.BarbetteInches, 2f, msg: "saved barbette armour");
        Assert(armor.BeltBowInches is null && armor.DeckSternInches is null, "ends the save leaves out fall back to the shared thickness");
        var ends = CampaignFleet.ToFleetShip(saved with { Armor = new Dictionary<string, float> { ["BeltBow"] = 50.8f, ["DeckStern"] = 0f } },
            catalog)!.Spec.Armor;
        Assert(ends.BeltBowInches == 2f && ends.BeltSternInches is null && ends.DeckSternInches == 0f && ends.DeckBowInches is null,
            "saved ends are kept, an explicit zero included");
    }

    private static void TestGunDamage()
    {
        var rules = Rules();
        var gun = Gun("d", caliberInch: 12f, damageMod: 1.2f);
        var target = ShipType("bb", gunDamage: 1f) with { GunDamageTaken = 1.05f };
        Close(rules.GunDamage(gun, ShellType.AP, target), 1304.1, msg: "GunDamage AP");
        Close(rules.GunDamage(gun, ShellType.HE, target), 2164.806, msg: "GunDamage HE");
        // Captured vanilla formula: attacker part bonus and target's defensive gun_damage stat both multiply.
        Close(rules.GunDamage(gun, ShellType.AP, target, weaponDamageBonus: 1.225f, gunDamageReceived: 0.745297f), 1190.629, 1e-4, "GunDamage AP captured multipliers");
        Close(rules.GunDamage(gun, ShellType.HE, target, weaponDamageBonus: 1.125f, gunDamageReceived: 0.290374f), 707.179, 1e-4, "GunDamage HE captured multipliers");
    }

    private static void TestSimGunDamageMultipliers()
    {
        (float Damage, int Hits) Run(float weaponBonus, float gunDamageReceived)
        {
            var gun = Gun("g", 2f, damageMod: 1f, hitChanceMult: 1f, k: 1f, b: 1f,
                ammo: 1000, muzzleVelocity: 50f, rangeMeters: 10000f, fireRate: 10f);
            var shooter = Battleship("A", 0, ShipType(), 30000f, new ArmorScheme(),
                new[] { BattleGun("g", gun, 5f, 0f, 180f, barrels: 1) with { WeaponDamageBonus = weaponBonus } });
            var target = Battleship("B", 1, ShipType(), 30000f, new ArmorScheme(), Array.Empty<BattleGunSpec>())
                with { GunDamageReceived = gunDamageReceived };
            var sim = new BattleSimulation(Rules(), 17ul) { AutoOrders = false };
            sim.AddShip(shooter, 0f, 0f, 0f, 0f);
            sim.AddShip(target, 0f, 6000f, 180f, 0f);
            float damage = 0f;
            int hits = 0;
            for (int i = 0; i < 10; i++)
            {
                foreach (var e in sim.NextTick())
                {
                    if (e.Kind != BattleEventKind.Hit || e.Source?.Spec.Name != "A") continue;
                    hits++;
                    damage += e.Damage;
                }
            }
            return (damage, hits);
        }

        var baseline = Run(1f, 1f);
        var boosted = Run(1.5f, 1.25f);
        Assert(baseline.Hits > 0 && boosted.Hits == baseline.Hits, $"Hit count changed: {baseline.Hits} vs {boosted.Hits}");
        Close(boosted.Damage, baseline.Damage * 1.5 * 1.25, 1e-5, "weapon bonus and gun_damage received");
    }

    private static void TestPlayerOrders()
    {
        var gun = Gun("g", 2f, damageMod: 1f, hitChanceMult: 1f, k: 1f, b: 1f,
            ammo: 1000, muzzleVelocity: 400f, rangeMeters: 20000f, fireRate: 2f);
        var player = Battleship("A", 0, ShipType(), 30000f, new ArmorScheme(), new[] { BattleGun("g", gun, 5f, 0f, 180f, barrels: 1) });
        var near = Battleship("B", 1, ShipType(), 30000f, new ArmorScheme(), Array.Empty<BattleGunSpec>());
        var far = Battleship("C", 1, ShipType(), 30000f, new ArmorScheme(), Array.Empty<BattleGunSpec>());
        var sim = new BattleSimulation(Rules(), 5ul);
        var a = sim.AddShip(player, 0f, 0f, 0f, 10f);
        var b = sim.AddShip(near, 0f, 6000f, 180f, 10f);
        var c = sim.AddShip(far, 3000f, 12000f, 180f, 10f);
        a.ManualHelm = true;
        a.OrderedHeading = 90f;
        a.OrderedSpeedKnots = 5f;
        a.OrderedTarget = c;
        sim.NextTick();
        Assert(a.Target == c, "The ordered target should be engaged even though another enemy is closer.");
        for (int i = 0; i < 2400; i++) sim.NextTick(); // ten minutes: a slow ship turns gently
        // The rudder eases off as the heading closes, so a slow ship creeps the last few degrees, as in the original.
        Assert(MathF.Abs(Angles.Delta(a.Heading - 90f)) < 10f && a.TurnRate > 0f, $"Manual helm should come round to 90 degrees, got {a.Heading}");
        for (int i = 0; i < 4800; i++) sim.NextTick();
        Assert(MathF.Abs(Angles.Delta(a.Heading - 90f)) < 1f, $"Manual helm should hold 90 degrees, got {a.Heading}");
        Assert(MathF.Abs(a.SpeedKnots - 5f) < 0.5f, $"Manual helm should hold 5 knots, got {a.SpeedKnots}");
        // Automatic steering still runs for the other ships.
        // B leads C in one division, so it keeps a little below the division's speed.
        float divisionSpeed = c.IsSunk ? b.Spec.MaxSpeedKnots : BattleSimulation.LeaderSpeedShare * sim.DivisionSpeedKnots(b.Division);
        Assert(MathF.Abs(b.OrderedSpeedKnots - divisionSpeed) < 1e-3f, $"Unmanned ships still take automatic orders ({b.OrderedSpeedKnots} vs {divisionSpeed}).");
        a.OrderedTarget = b;
        sim.NextTick();
        Assert(a.Target == b, "A new target order takes effect on the next tick.");

        // A ship from another battle, or a friendly one, is never taken as a target.
        var other = new BattleSimulation(Rules(), 6ul);
        var stranger = other.AddShip(far with { Name = "D" }, 0f, 1000f, 0f, 0f);
        a.OrderedTarget = stranger;
        for (int i = 0; i < 41; i++) sim.NextTick();
        Assert(a.Target != stranger, "A target from another battle must be ignored.");
        var friend = sim.AddShip(player with { Name = "E" }, 500f, 0f, 0f, 0f);
        a.OrderedTarget = friend;
        for (int i = 0; i < 41; i++) sim.NextTick();
        Assert(a.Target != friend, "A friendly target must be ignored.");
    }

    private static void TestHoldFire()
    {
        var gun = Gun("g", 2f, damageMod: 1f, hitChanceMult: 1f, k: 1f, b: 1f,
            ammo: 1000, muzzleVelocity: 400f, rangeMeters: 20000f, fireRate: 6f);
        var shooter = Battleship("A", 0, ShipType(), 30000f, new ArmorScheme(), new[] { BattleGun("g", gun, 5f, 0f, 180f, barrels: 1) });
        var target = Battleship("B", 1, ShipType(), 30000f, new ArmorScheme(), Array.Empty<BattleGunSpec>());
        var sim = new BattleSimulation(Rules(), 9ul) { AutoOrders = false };
        var a = sim.AddShip(shooter, 0f, 0f, 0f, 0f);
        sim.AddShip(target, 0f, 6000f, 180f, 0f);
        a.HoldFire = true;
        int Shots(int ticks) => Enumerable.Range(0, ticks).SelectMany(_ => sim.NextTick()).Count(e => e.Kind == BattleEventKind.GunFired);
        Assert(Shots(120) == 0, "A ship holding fire must not shoot.");
        Assert(a.Guns[0].Ammo == a.Guns[0].Spec.Gun.Ammo, "Holding fire must not spend ammunition.");
        a.HoldFire = false;
        Assert(Shots(120) > 0, "Guns fire again once the order is lifted.");

        var torpedoes = TorpedoSim(RulesWith(NoPremature, NoDeviation), 4000f, targetHeading: 0f);
        var boat = torpedoes.Ships[0];
        boat.HoldTorpedoes = true;
        for (int i = 0; i < 40; i++) torpedoes.NextTick();
        Assert(torpedoes.TorpedoesInWater.Count == 0 && boat.Torpedoes[0].Ammo > 0, "Held tubes must keep their torpedoes.");
        boat.HoldTorpedoes = false;
        Assert(torpedoes.NextTick().Any(e => e.Kind == BattleEventKind.TorpedoLaunched), "Tubes launch as soon as the hold is lifted.");
    }

    private static void TestWeaponRanges()
    {
        var gun = Gun("g", 2f, damageMod: 1f, hitChanceMult: 1f, k: 1f, b: 1f,
            ammo: 10, muzzleVelocity: 400f, rangeMeters: 20000f, fireRate: 6f);
        var spec = Battleship("A", 0, ShipType(), 30000f, new ArmorScheme(), new[] { BattleGun("g", gun, 5f, 0f, 180f, barrels: 1) });
        var ship = new BattleSimulation(Rules(), 1ul).AddShip(spec, 0f, 0f, 0f, 0f);
        Close(ship.GunRangeMeters, 20000.0, msg: "A working, loaded gun reaches its mark's range.");
        ship.Guns[0].Ammo = 0;
        Assert(ship.GunRangeMeters == 0f, "A gun out of ammunition reaches nothing.");
        ship.Guns[0].Ammo = 10;
        ship.Guns[0].IsDestroyed = true;
        Assert(ship.GunRangeMeters == 0f, "A destroyed gun reaches nothing.");

        var boat = TorpedoSim(Rules(), 4000f, targetHeading: 0f).Ships[0];
        Close(boat.TorpedoRangeMeters, boat.Torpedoes[0].Spec.RangeMeters, msg: "Loaded tubes reach their torpedoes' run.");
        Assert(boat.TorpedoRangeMeters > 0f, "The test boat carries torpedoes.");
        foreach (var tube in boat.Torpedoes) tube.Ammo = 0;
        Assert(boat.TorpedoRangeMeters == 0f, "Empty tubes reach nothing.");
    }

    private static void TestShipStatTable()
    {
        var table = new ShipStatTable(new[]
        {
            new ShipStatDefinition("vis", "sum", Array.Empty<ShipStatEffect>()),
            new ShipStatDefinition("tspot", "max", Array.Empty<ShipStatEffect>()),
            new ShipStatDefinition("spot", "sum", Array.Empty<ShipStatEffect>()),
            new ShipStatDefinition("size", "sum", ShipStatTable.ParseEffects("hit_size(0;+60), vis_mod(0;+50)")),
            new ShipStatDefinition("smoke", "sum", ShipStatTable.ParseEffects("vis_mod(0;+10), bad(1), (2;3)")),
            new ShipStatDefinition("beam", "sum", ShipStatTable.ParseEffects("vis_mod(-10;+10)")),
            new ShipStatDefinition("draught", "sum", ShipStatTable.ParseEffects("vis_mod(-20;+20)")),
        });
        Assert(table.Has("vis") && !table.Has("crew"), "Has reports the table's stats");
        var parts = new IReadOnlyDictionary<string, float>[]
        {
            new Dictionary<string, float> { ["vis"] = 8000f, ["spot"] = 500f, ["size"] = 20f, ["beam"] = 100f },
            new Dictionary<string, float> { ["tspot"] = 4000f, ["smoke"] = 50f, ["size"] = 30f },
            new Dictionary<string, float> { ["tspot"] = 6000f, ["smoke"] = -20f, ["vis"] = float.NaN },
        };
        Close(table.Total("vis", parts), 8000.0, msg: "a sum stat adds its parts and skips a NaN");
        Close(table.Total("tspot", parts), 6000.0, msg: "a max stat takes the best part");
        Close(table.Total("crew", parts), 0.0, msg: "a stat no part carries totals 0");
        Close(table.Spotting(parts), 6500.0, msg: "spotting is spot plus the best tspot");
        // size 50 -> +25%; smoke 30 -> +3%; beam is a hull-shape stat and stays neutral.
        Close(table.Effect("vis_mod", stat => table.Total(stat, parts)), 1.25 * 1.03, 1e-5, "vis_mod multiplies each stat's factor");
        Close(table.Effect("hit_size", _ => 500f), 1f + 120f / 100f, 1e-5, "totals clamp to 200 before mapping");
        Close(table.Effect("vis_mod", _ => -50f), 1.0, 1e-5, "totals clamp to 0 from below");
        Close(table.Effect("nothing", _ => 50f), 1.0, msg: "an effect no stat drives is neutral");
        Close(table.Visibility(parts, 30000f, 20000f, 40000f), 8000.0 * 1.25 * 1.03 * 0.975, 1e-2, "visibility scales vis by vis_mod and tonnage");
        Close(table.Visibility(parts, 30000f, 30000f, 30000f), 8000.0 * 1.25 * 1.03, 1e-2, "a hull with one tonnage is not scaled by it");
        Assert(ShipStatTable.ParseEffects("vis_mod(0;+10), bad(1), (2;3)").Count == 1, "malformed effect entries are skipped");
        // With the hull's sliders, beam and draught map their position in the hull's range onto the effect:
        // beam at the middle of -10..30 is neutral, draught three quarters of the way across -20..20 gives +10%.
        var shape = new HullShape(Beam: 10f, BeamMin: -10f, BeamMax: 30f, Draught: 10f, DraughtMin: -20f, DraughtMax: 20f);
        Close(table.Effect("vis_mod", stat => table.Total(stat, parts), shape), 1.25 * 1.03 * 1.1, 1e-5,
            "beam and draught follow the sliders across the hull's range");
        Close(table.Effect("vis_mod", _ => 0f, shape with { Beam = 30f, Draught = -40f }), 1.1 * 0.6, 1e-5,
            "the slider mapping is not clamped to the range");
        Close(table.Effect("vis_mod", _ => 0f, shape with { BeamMax = -10f, DraughtMin = 20f }), 1.0, 1e-5,
            "a hull with no slider range is neutral");
        Close(table.Visibility(parts, 30000f, 30000f, 30000f, shape), 8000.0 * 1.25 * 1.03 * 1.1, 1e-2,
            "visibility includes the hull shape");
        // Technology adds a percentage of the parts' own total to each stat it names.
        var tech = new Dictionary<string, float> { ["vis"] = -10f, ["smoke"] = 100f, ["tspot"] = 50f };
        Close(table.Total("vis", parts, tech), 7200.0, msg: "technology scales a sum stat");
        Close(table.Total("tspot", parts, tech), 9000.0, msg: "technology scales the best part of a max stat");
        Close(table.Total("crew", parts, tech), 0.0, msg: "technology adds nothing to a stat no part carries");
        // smoke 30 doubled to 60 -> +6%.
        Close(table.Visibility(parts, 30000f, 30000f, 30000f, null, tech), 7200.0 * 1.25 * 1.06, 1e-2,
            "visibility uses technology both in vis and in the stats behind vis_mod");
        Close(table.Spotting(parts, tech), 500.0 + 9000.0, msg: "spotting uses technology too");
    }

    private static void TestDetection()
    {
        var gun = Gun("g", 2f, damageMod: 1f, hitChanceMult: 1f, k: 1f, b: 1f,
            ammo: 1000, muzzleVelocity: 400f, rangeMeters: 20000f, fireRate: 6f);
        var hunter = Battleship("A", 0, ShipType(), 30000f, new ArmorScheme(), new[] { BattleGun("g", gun, 5f, 0f, 180f, barrels: 1) })
            with { VisibilityMeters = 9000f, SpottingMeters = 1000f };
        var quarry = Battleship("B", 1, ShipType(), 30000f, new ArmorScheme(), Array.Empty<BattleGunSpec>())
            with { VisibilityMeters = 4000f, SpottingMeters = 1000f };
        // 6 km apart: B (seen at 4 + 1 km) is hidden from A; A (seen at 9 + 1 km) is in plain sight of B.
        var sim = new BattleSimulation(Rules(), 3ul);
        var a = sim.AddShip(hunter, 0f, 0f, 0f, 0f);
        var b = sim.AddShip(quarry, 0f, 6000f, 180f, 0f);
        Assert(!b.Spotted && a.Spotted, "sight is settled as ships deploy, before the first tick");
        Assert(!sim.NextTick().Any(e => e.Kind == BattleEventKind.GunFired), "nothing fires at an unseen ship");
        Assert(!b.Spotted && a.Spotted, "the larger ship is seen first");
        Assert(a.Target is null, "an unseen ship cannot be targeted");
        a.OrderedTarget = b;
        sim.NextTick();
        Assert(a.Target is null, "an order to engage an unseen ship waits until it is seen");
        Close(MathF.Abs(Angles.Delta(a.OrderedHeading)), 35.0, 1.0, "a ship that cannot see the enemy closes with it");
        Close(sim.DetectionRange(a, b), 5000.0, msg: "detection range is the target's visibility plus the spotter's reach");

        // The same pair in fog that halves detection; at 4 km B is still hidden, and clear weather reveals it.
        var fog = new BattleSimulation(Rules(), 3ul, new BattleConditions { DetectionPercent = -50f });
        var fa = fog.AddShip(hunter, 0f, 0f, 0f, 0f);
        var fb = fog.AddShip(quarry, 0f, 4000f, 180f, 0f);
        fog.NextTick();
        Close(fog.DetectionRange(fa, fb), 2500.0, msg: "conditions scale detection");
        Assert(!fb.Spotted, "fog hides a ship clear weather would show");
        var clear = new BattleSimulation(Rules(), 3ul) { AutoOrders = false };
        var ca = clear.AddShip(hunter, 0f, 0f, 0f, 0f);
        var cb = clear.AddShip(quarry, 0f, 4000f, 180f, 0f);
        clear.NextTick();
        Assert(cb.Spotted && ca.Target == cb, "a seen ship is targeted");

        // Sight is only rechecked every detection interval.
        cb.X = 0f; cb.Z = 7000f;
        int ticks = (int)(BattleSimulation.DetectionSeconds / BattleSimulation.TickSeconds);
        for (int i = 2; i < ticks; i++) clear.NextTick();
        Assert(cb.Spotted, "a ship stays seen until the next look");
        clear.NextTick();
        Assert(!cb.Spotted && ca.Target is null, "a ship that slips out of sight is lost as a target");

        var always = new BattleSimulation(Rules(), 3ul);
        always.AddShip(hunter with { VisibilityMeters = 0f }, 0f, 0f, 0f, 0f);
        var far = always.AddShip(quarry with { VisibilityMeters = 0f }, 0f, 90000f, 180f, 0f);
        always.NextTick();
        Assert(far.Spotted, "ships without visibility data are always seen");
    }

    private static void TestFiringReveals()
    {
        var gun = Gun("g", 2f, damageMod: 1f, hitChanceMult: 1f, k: 1f, b: 1f,
            ammo: 1000, muzzleVelocity: 400f, rangeMeters: 20000f, fireRate: 6f);
        var hidden = Battleship("A", 0, ShipType(), 30000f, new ArmorScheme(), new[] { BattleGun("g", gun, 5f, 0f, 180f, barrels: 1) })
            with { VisibilityMeters = 4000f, SpottingMeters = 1000f };
        var visible = Battleship("B", 1, ShipType(), 30000f, new ArmorScheme(), Array.Empty<BattleGunSpec>())
            with { VisibilityMeters = 9000f, SpottingMeters = 1000f };
        // 6 km apart: A sees B (9 + 1 km) but B cannot see A (4 + 1 km) until A gives itself away by firing.
        (BattleSimulation Sim, BattleShip A, float FiredAt) FirstShot(string chance)
        {
            var sim = new BattleSimulation(RulesWith(("reveal_position", chance)), 3ul) { AutoOrders = false };
            var a = sim.AddShip(hidden, 0f, 0f, 0f, 0f);
            sim.AddShip(visible, 0f, 6000f, 180f, 0f);
            Assert(!a.Spotted, "the smaller ship starts hidden");
            for (int i = 0; i < 2000; i++)
            {
                if (sim.NextTick().Any(e => e.Kind == BattleEventKind.GunFired && e.Ship == a))
                {
                    a.HoldFire = true;
                    return (sim, a, sim.Time);
                }
            }
            throw new Exception("the hidden ship never fired");
        }

        var (_, quiet, _) = FirstShot("0");
        Assert(!quiet.Spotted, "with no reveal chance, firing keeps a hidden ship hidden");

        var (sim, a, firedAt) = FirstShot("100");
        Assert(a.Spotted, "a hidden ship that fires is revealed at once");
        // 30,000 t lies a fifth of the way to 150,000 t, so the reveal lasts 15 × 1.2 × (0.8 to 1.2) = 14.4 to 21.6 s.
        Assert(a.RevealedUntil >= firedAt + 14.4f - 1e-3f && a.RevealedUntil <= firedAt + 21.6f + 1e-3f,
            $"the reveal lasts by tonnage and chance ({a.RevealedUntil - firedAt:F1} s)");
        while (sim.Time < a.RevealedUntil - BattleSimulation.TickSeconds)
        {
            sim.NextTick();
            Assert(a.Spotted, "the ship stays revealed while the reveal lasts, through sight checks");
        }
        while (sim.Time < a.RevealedUntil + BattleSimulation.DetectionSeconds + 1f) sim.NextTick();
        Assert(!a.Spotted, "once the reveal lapses the next sight check hides the ship again");
    }

    private static BattleShipSpec SmokeShip(string name, int side, bool smoke) =>
        Battleship(name, side, ShipType() with { CanLaySmoke = smoke }, 30000f, new ArmorScheme(), Array.Empty<BattleGunSpec>())
            with { VisibilityMeters = 6000f, SpottingMeters = 1000f };

    private static void TestDivisionsForm()
    {
        var sizes = new HashSet<int>();
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var sim = new BattleSimulation(Rules(), seed) { AutoOrders = false };
            var types = new[] { "dd", "bb", "dd", "dd", "dd", "bb", "dd", "dd", "dd" };
            for (int i = 0; i < types.Length; i++) sim.AddShip(SmokeShip($"A{i}", 0, false) with { Type = ShipType(types[i]) }, i * 500f, 0f, 0f, 0f);
            sim.AddShip(SmokeShip("B0", 1, false) with { Type = ShipType("dd") }, 0f, 9000f, 0f, 0f);
            sim.AddShip(SmokeShip("B1", 1, false) with { Type = ShipType("dd") }, 500f, 9000f, 0f, 0f);
            Assert(sim.Ships.All(s => s.Division.Ships.Contains(s)), "every ship sails in its own division");
            foreach (var d in sim.Divisions)
            {
                sizes.Add(d.Size);
                Assert(d.Size is 3 or 4, "a division takes three or four ships");
                Assert(d.Ships.Count is > 0 and var c && c <= d.Size, "a division never takes more than its size");
                Assert(d.Ships.All(s => s.Spec.Side == d.Side && s.Spec.Type.Name == d.Type), "a division holds ships of one side and type");
                Assert(d.Ships.Zip(d.Ships.Skip(1)).All(p => p.First.Id < p.Second.Id), "ships keep the order they were added in");
                var later = sim.Divisions.Where(o => o.Id > d.Id && o.Side == d.Side && o.Type == d.Type);
                Assert(!later.Any() || d.Ships.Count == d.Size, "a new division of a type starts only when the last is full");
            }
            Assert(sim.Divisions.Count(d => d.Side == 1) == 1, "the other side's ships form their own division");
            Assert(sim.Divisions.Sum(d => d.Ships.Count) == sim.Ships.Count, "every ship is in exactly one division");
            var again = new BattleSimulation(Rules(), seed) { AutoOrders = false };
            for (int i = 0; i < types.Length; i++) again.AddShip(SmokeShip($"A{i}", 0, false) with { Type = ShipType(types[i]) }, i * 500f, 0f, 0f, 0f);
            Assert(again.Divisions.Select(d => d.Size).SequenceEqual(sim.Divisions.Where(d => d.Side == 0).Select(d => d.Size)), "the same seed forms the same divisions");
        }
        Assert(sizes.SetEquals(new[] { 3, 4 }), "both sizes occur");
    }

    private static void TestFollowingDistance()
    {
        var sim = new BattleSimulation(Rules(), 1ul) { AutoOrders = false };
        var a = sim.AddShip(SmokeShip("A", 0, false) with { Tonnage = 20000f }, 0f, 0f, 0f, 0f);
        var b = sim.AddShip(SmokeShip("B", 0, false) with { Tonnage = 70000f, Length = 300f }, 0f, -500f, 0f, 0f);
        // Size ratio (20000 + 5000) / 25000 = 1, so the factor is 0.6 + 1.9 * 0.1 = 0.79; (200 + 200) * 0.55 + 100 = 320.
        Close(BattleDivision.FollowingDistance(a, a, sim.Rules), 0.79 * 320.0, 1e-3, "normal spread");
        Close(BattleDivision.FollowingDistance(a, a, sim.Rules, DivisionSpread.Close), 0.79 * 320.0 * 0.8, 1e-3, "close spread fallback");
        Close(BattleDivision.FollowingDistance(a, a, sim.Rules, DivisionSpread.Far), 0.79 * 320.0 * 2.0, 1e-3, "far spread fallback");
        // The follower's own size sets the factor: (70000 + 5000) / 25000 = 3, so 0.6 + 1.9 * 0.3 = 1.17.
        Close(BattleDivision.FollowingDistance(b, a, sim.Rules), 1.17 * ((300.0 + 200.0) * 0.55 + 100.0), 1e-3, "the follower's tonnage and both lengths count");
        var gap = RulesWith(("division_following_gap", "50"), ("spread_close", "0.5"));
        Close(BattleDivision.FollowingDistance(a, a, gap, DivisionSpread.Close), 0.79 * 270.0 * 0.5, 1e-3, "the parameters replace the fallbacks");
        var huge = sim.AddShip(SmokeShip("C", 0, false) with { Tonnage = 400000f }, 0f, -900f, 0f, 0f);
        Close(BattleDivision.FollowingDistance(huge, a, sim.Rules), 2.5 * 320.0, 1e-3, "the size factor stops at its upper end");
    }

    private static void TestColumnFollowing()
    {
        var sim = new BattleSimulation(Rules(), 3ul);
        var armed = new[] { BattleGun("g", Gun("g", 2f), 0f, 0f, 180f) };
        var leader = sim.AddShip(SmokeShip("L", 0, false) with { Guns = armed, MaxSpeedKnots = 25f }, 0f, 0f, 0f, 18f);
        var second = sim.AddShip(SmokeShip("M", 0, false) with { Guns = armed, MaxSpeedKnots = 20f }, 400f, -600f, 30f, 10f);
        var third = sim.AddShip(SmokeShip("N", 0, false) with { Guns = armed, MaxSpeedKnots = 28f }, -300f, -1500f, 0f, 10f);
        var other = sim.AddShip(SmokeShip("O", 0, false) with { Type = ShipType("dd"), Guns = armed, MaxSpeedKnots = 30f }, 3000f, 0f, 90f, 10f);
        var foe = sim.AddShip(SmokeShip("F", 1, false) with { Guns = armed }, 0f, 80000f, 180f, 0f);
        foreach (var s in sim.Ships) s.HoldFire = true;
        Assert(leader.Division == second.Division && second.Division == third.Division && other.Division != leader.Division, "fixture: one division of three and one of another type");
        Assert(leader.Division.Leader == leader && leader.Division.Ahead(second) == leader && leader.Division.Ahead(third) == second, "each follows the ship before it");
        while (sim.Time < 900f) sim.NextTick();
        Assert(sim.Winner is null, "fixture: the battle is still on");
        Close(leader.OrderedSpeedKnots, 0.9 * 20.0, 1e-3, "the leader sails a little below the slowest ship");
        foreach (var (ship, ahead) in new[] { (second, leader), (third, second) })
        {
            float gap = BattleDivision.FollowingDistance(ship, ahead, sim.Rules);
            var (fx, fz) = Angles.Forward(ahead.Heading);
            float off = MathF.Sqrt(MathF.Pow(ahead.X - fx * gap - ship.X, 2) + MathF.Pow(ahead.Z - fz * gap - ship.Z, 2));
            Assert(off < 0.25f * gap, $"{ship.Spec.Name} keeps station astern ({off:0} m off a {gap:0} m gap)");
            Assert(MathF.Abs(Angles.Delta(ship.Heading - ahead.Heading)) < 10f, $"{ship.Spec.Name} sails the course of the ship ahead");
        }
        Assert(other.Division.Leader == other && other.Division.Ahead(other) is null, "a division of one is its own leader");
        Close(other.OrderedSpeedKnots, 30.0, 1e-3, "a ship alone in its division sails at its own top speed");

        // When the leader sinks the next ship leads.
        leader.SinkReason = "structure";
        Assert(second.Division.Leader == second && second.Division.Ahead(third) == second && second.Division.Ahead(second) is null, "the next ship afloat takes the lead");
        // A ship on manual helm is left alone.
        third.ManualHelm = true;
        third.OrderedHeading = 270f;
        sim.NextTick();
        Close(third.OrderedHeading, 270.0, msg: "manual helm overrides following");
    }

    private static void TestLineFormation()
    {
        var sim = new BattleSimulation(Rules(), 3ul);
        var armed = new[] { BattleGun("g", Gun("g", 2f), 0f, 0f, 180f) };
        var ships = new[]
        {
            sim.AddShip(SmokeShip("L", 0, false) with { Guns = armed, MaxSpeedKnots = 22f }, 0f, 0f, 0f, 15f),
            sim.AddShip(SmokeShip("P", 0, false) with { Guns = armed, MaxSpeedKnots = 22f }, -500f, -400f, 0f, 15f),
            sim.AddShip(SmokeShip("S", 0, false) with { Guns = armed, MaxSpeedKnots = 22f }, 500f, -400f, 0f, 15f),
        };
        var foe = sim.AddShip(SmokeShip("F", 1, false) with { Guns = armed }, 0f, 80000f, 180f, 0f);
        foreach (var s in sim.Ships) s.HoldFire = true;
        var division = ships[0].Division;
        Assert(ships.All(s => s.Division == division) && division.Formation == DivisionFormation.Column, "fixture: one division, in column by default");
        sim.SetFormation(0, DivisionFormation.Line);
        Assert(division.Formation == DivisionFormation.Line && foe.Division.Formation == DivisionFormation.Column, "the order reaches only that side's divisions");
        Assert(division.Ahead(ships[1]) == ships[0] && division.Ahead(ships[2]) == ships[0] && division.Ahead(ships[0]) is null,
            "the second and third ships both keep station on the leader");

        // Heading north (forward +z, starboard +x): the second ship stands to port, the third to starboard.
        var (px, pz) = division.Station(ships[1], ships[0], 100f);
        var (sx, sz) = division.Station(ships[2], ships[0], 100f);
        Close(px, ships[0].X - 100.0, 1e-3, "port station x");
        Close(pz, ships[0].Z, 1e-3, "port station z");
        Close(sx, ships[0].X + 100.0, 1e-3, "starboard station x");
        Close(sz, ships[0].Z, 1e-3, "starboard station z");

        while (sim.Time < 900f) sim.NextTick();
        Assert(sim.Winner is null, "fixture: the battle is still on");
        var leader = ships[0];
        var (fx, fz) = Angles.Forward(leader.Heading);
        foreach (var (ship, sideSign) in new[] { (ships[1], -1f), (ships[2], 1f) })
        {
            float gap = BattleDivision.FollowingDistance(ship, leader, sim.Rules);
            float wantX = leader.X + fz * sideSign * gap, wantZ = leader.Z - fx * sideSign * gap;
            float off = MathF.Sqrt(MathF.Pow(wantX - ship.X, 2) + MathF.Pow(wantZ - ship.Z, 2));
            Assert(off < 0.25f * gap, $"{ship.Spec.Name} keeps station abeam ({off:0} m off a {gap:0} m gap)");
            Assert(MathF.Abs(Angles.Delta(ship.Heading - leader.Heading)) < 10f, $"{ship.Spec.Name} sails the leader's course");
        }

        // A fourth ship would keep station on the second, to port of it; losing the leader re-forms the line.
        BattleShip[] four = Array.Empty<BattleShip>();
        for (ulong seed = 1; seed < 100 && !(four.Length == 4 && four.All(s => s.Division == four[0].Division)); seed++)
        {
            var fourth = new BattleSimulation(Rules(), seed);
            four = Enumerable.Range(0, 4).Select(i => fourth.AddShip(SmokeShip($"Q{i}", 0, false), i * 300f, 0f, 0f, 0f)).ToArray();
        }
        Assert(four.All(s => s.Division == four[0].Division), "fixture: a division of four");
        {
            four[0].Division.Formation = DivisionFormation.Line;
            Assert(four[0].Division.Ahead(four[3]) == four[1], "the fourth ship keeps station two places up, on the second");
            four[0].SinkReason = "structure";
            Assert(four[0].Division.Ahead(four[2]) == four[1] && four[0].Division.Ahead(four[3]) == four[1] && four[0].Division.Ahead(four[1]) is null,
                "the next ship afloat leads and the rest close up on it");
            var (p2x, _) = four[0].Division.Station(four[2], four[1], 100f);
            var (p3x, _) = four[0].Division.Station(four[3], four[1], 100f);
            Close(p2x, four[1].X - 100.0, 1e-3, "the second ship afloat after the new leader stands to port");
            Close(p3x, four[1].X + 100.0, 1e-3, "the third ship afloat stands to starboard");
            Assert(four[0].Division.Ahead(four[0]) is null, "a sunk ship follows nobody");
        }
        ulong lineHash = sim.Checksum();
        sim.SetFormation(0, DivisionFormation.Column);
        Assert(division.Ahead(ships[2]) == ships[1], "back in column each follows the ship before it");
        ulong columnHash = sim.Checksum();
        Assert(columnHash != lineHash, "the checksum covers the formation");
        sim.SetFormation(0, DivisionFormation.Line);
        Assert(sim.Checksum() == lineHash, "and reverting restores it");
        sim.SetFormation(0, DivisionFormation.Column);
    }

    private static void TestDivisionGuards()
    {
        Assert(BattleSimulation.GuardBearings.Length == 12 &&
            BattleSimulation.GuardBearings.Take(2).SequenceEqual(new[] { 0f, 180f }) &&
            BattleSimulation.GuardBearings.Skip(2).Take(4).SequenceEqual(new[] { 30f, 150f, 210f, 330f }) &&
            BattleSimulation.GuardBearings.Skip(10).SequenceEqual(new[] { 90f, 270f }),
            "guards take the bow and stern first, then bearings nearer them, the beams last");

        BattleSimulation Fleet(params (string Key, string Value)[] rules)
        {
            var sim = new BattleSimulation(RulesWith(rules), 5ul);
            var armed = new[] { BattleGun("g", Gun("g", 2f), 0f, 0f, 180f) };
            sim.AddShip(SmokeShip("Flag", 0, false) with { Type = ShipType("bb"), IsFlagship = true, Guns = armed, MaxSpeedKnots = 18f }, 0f, 0f, 0f, 15f);
            for (int i = 0; i < 6; i++)
                sim.AddShip(SmokeShip($"D{i}", 0, false) with { Type = ShipType(i < 3 ? "dd" : "cl"), Guns = armed, MaxSpeedKnots = 30f }, -3000f - i * 300f, -2000f, 90f, 15f);
            sim.AddShip(SmokeShip("Foe", 1, false) with { Guns = armed }, 0f, 90000f, 180f, 0f);
            foreach (var ship in sim.Ships) ship.HoldFire = true;
            return sim;
        }

        var screened = Fleet(("initial_follow", "0"), ("initial_screen", "100"), ("screen_range", "1500"), ("divisions_space", "500"));
        screened.NextTick();
        var flag = screened.Ships[0].Division;
        var guards = screened.Divisions.Where(d => d.Side == 0 && d != flag).ToArray();
        Assert(guards.Length == 2 && guards.All(d => d.Guards == flag && !d.Scouting), "both light divisions screen the flagship's division");
        Assert(guards.Select(d => d.GuardSlot).OrderBy(i => i).SequenceEqual(new[] { 0, 1 }), "each takes the first free slot");
        foreach (var guard in guards)
        {
            var leader = guard.Leader!;
            var placed = screened.GuardStation(guard)!.Value;
            float off = MathF.Sqrt(MathF.Pow(placed.X - leader.X, 2) + MathF.Pow(placed.Z - leader.Z, 2));
            Assert(off < 50f && MathF.Abs(Angles.Delta(leader.Heading - screened.Ships[0].Heading)) < 1f,
                $"{leader.Spec.Name} starts on its station on the flagship's heading ({off:0} m off)");
            foreach (var follower in guard.Ships.Skip(1))
            {
                var next = guard.Ahead(follower)!;
                var (wx, wz) = guard.Station(follower, next, BattleDivision.FollowingDistance(follower, next, screened.Rules, guard.Spread));
                Assert(MathF.Sqrt(MathF.Pow(wx - follower.X, 2) + MathF.Pow(wz - follower.Z, 2)) < 50f &&
                    MathF.Abs(Angles.Delta(follower.Heading - next.Heading)) < 1f,
                    $"{follower.Spec.Name} starts in column behind {next.Spec.Name}, turned from its own heading to the flagship's");
            }
        }
        var ahead = guards.Single(d => d.GuardSlot == 0);
        var astern = guards.Single(d => d.GuardSlot == 1);
        var (ax, az) = screened.GuardStation(ahead)!.Value is var a ? (a.X, a.Z) : default;
        var (sx, sz) = screened.GuardStation(astern)!.Value is var b ? (b.X, b.Z) : default;
        var lead = screened.Ships[0];
        Assert(MathF.Abs(ax - lead.X) <= 100.5f && MathF.Abs(az - (lead.Z + 1500f)) <= 100.5f, $"the first screen keeps 1,500 m ahead: ({ax:0}, {az:0})");
        Assert(MathF.Abs(sx - (lead.X - 500f)) <= 100.5f && MathF.Abs(sz - (lead.Z - 1500f)) <= 100.5f,
            $"the second keeps astern, shifted a division space to port: ({sx:0}, {sz:0})");

        while (screened.Time < 900f) screened.NextTick();
        foreach (var guard in guards)
        {
            var leader = guard.Leader!;
            var station = screened.GuardStation(guard)!.Value;
            float off = MathF.Sqrt(MathF.Pow(station.X - leader.X, 2) + MathF.Pow(station.Z - leader.Z, 2));
            Assert(off < 400f, $"{leader.Spec.Name} reaches its screen station ({off:0} m off)");
            Assert(guard.Ahead(guard.Ships[1]) == leader, "the rest of the division follows its leader");
        }
        ulong before = screened.Checksum();
        screened.Guard(ahead, null);
        Assert(ahead.Guards is null && screened.Checksum() != before && !flag.TakenGuardSlots.Contains(0), "an order to sail alone frees the slot");
        screened.Guard(ahead, flag);
        Assert(ahead.GuardSlot == 0, "and a new screen takes it again");

        var scouted = Fleet(("initial_follow", "0"), ("initial_screen", "0"), ("initial_scout", "100"), ("scout_range", "4000"));
        scouted.NextTick();
        var scout = scouted.Divisions.First(d => d.Side == 0 && d.Guards is not null && d.GuardSlot == 0);
        var scoutStation = scouted.GuardStation(scout)!.Value;
        Assert(scout.Scouting && MathF.Abs(scoutStation.Z - (scouted.Ships[0].Z + 4000f)) <= 100.5f, "a scout keeps the scout range out");

        var alone = Fleet(("initial_follow", "100"));
        alone.NextTick();
        Assert(alone.Divisions.All(d => d.Guards is null), "a division that follows keeps its own course");

        // A lost guard frees its slot for the next, even with nobody steering automatically.
        screened.AutoOrders = false;
        foreach (var ship in ahead.Ships) ship.SinkReason = "structure";
        screened.NextTick();
        Assert(ahead.Guards is null && flag.TakenGuardSlots.SequenceEqual(new[] { 1 }), "a sunk guard gives up its slot");
        foreach (var ship in screened.Ships[0].Division.Ships) ship.SinkReason = "structure";
        screened.NextTick();
        Assert(guards.All(d => d.Guards is null) && flag.TakenGuardSlots.Count == 0, "guards are released when the guarded division is lost");
    }

    private static void TestDivisionRetreat()
    {
        var armed = new[] { BattleGun("g", Gun("g", 2f), 0f, 0f, 180f) };
        var sim = new BattleSimulation(RulesWith(("initial_follow", "0"), ("initial_screen", "100")), 3ul) { PlayerSide = 0 };
        var flag = sim.AddShip(SmokeShip("Flag", 0, false) with { Type = ShipType("bb"), IsFlagship = true, Guns = armed, SpottingMeters = 30000f }, 0f, 0f, 0f, 0f);
        var lead = sim.AddShip(SmokeShip("L", 0, false) with { Type = ShipType("dd"), Guns = armed, SpottingMeters = 30000f }, 3000f, 0f, 0f, 0f);
        var second = sim.AddShip(SmokeShip("S", 0, false) with { Type = ShipType("dd"), Guns = armed, SpottingMeters = 30000f }, 3000f, -400f, 0f, 0f);
        var enemy = sim.AddShip(SmokeShip("E", 1, false) with { Guns = armed, SpottingMeters = 30000f }, 8000f, 12000f, 0f, 0f);
        foreach (var ship in sim.Ships) ship.HoldFire = true;
        sim.NextTick();
        var division = lead.Division;
        Assert(division == second.Division && division.Guards == flag.Division, "fixture: a screen of two");
        Assert(sim.Retreat(division) && division.Retreating && division.Guards is null, "a retreat ends the screen order");
        for (int i = 0; i < 4; i++) sim.NextTick();
        float away = Angles.Wrap360(Angles.Bearing(lead.X - enemy.X, lead.Z - enemy.Z));
        Assert(Math.Abs(Angles.Delta(lead.OrderedHeading - away)) < 0.5f, "the leader sails directly away from the enemy");
        Assert(second.Division.Ahead(second) == lead, "the rest follow it");
        ulong before = sim.Checksum();
        var split = sim.SplitOff(second)!;
        Assert(split.Retreating, "a ship split off a retreating division retreats too");
        Assert(sim.FollowShip(split, flag) && !split.Retreating, "a follow order ends the retreat");
        Assert(sim.Retreat(division, false) && !division.Retreating && sim.Checksum() != before, "the retreat can be called off");
        Assert(!sim.Retreat(new BattleSimulation(Rules(), 1ul).AddShip(SmokeShip("X", 0, false), 0f, 0f, 0f, 0f).Division),
            "a division of another battle is ignored");

        // Ordered before the battle opens, the retreat stands against the opening screen order.
        var early = new BattleSimulation(RulesWith(("initial_follow", "0"), ("initial_screen", "100")), 3ul) { PlayerSide = 0 };
        var earlyFlag = early.AddShip(SmokeShip("Flag", 0, false) with { Type = ShipType("bb"), IsFlagship = true, Guns = armed }, 0f, 0f, 0f, 0f);
        var earlyDd = early.AddShip(SmokeShip("D", 0, false) with { Type = ShipType("dd"), Guns = armed }, 3000f, 0f, 0f, 0f);
        early.AddShip(SmokeShip("E", 1, false) with { Guns = armed }, 8000f, 12000f, 0f, 0f);
        foreach (var ship in early.Ships) ship.HoldFire = true;
        Assert(early.Retreat(earlyDd.Division), "fixture: the order is given before the first tick");
        early.NextTick();
        Assert(earlyDd.Division.Retreating && earlyDd.Division.Guards is null, "the opening orders leave a retreating division alone");
        ulong retreating = early.Checksum();
        early.Retreat(earlyDd.Division, false);
        Assert(early.Checksum() != retreating, "the retreat is part of the checksum");

        // A screen order replaced by a retreat leaves no scouting behind; an emptied division keeps no retreat.
        var scout = new BattleSimulation(RulesWith(("initial_follow", "0"), ("initial_screen", "0"), ("initial_scout", "100")), 3ul) { PlayerSide = 0 };
        scout.AddShip(SmokeShip("Flag", 0, false) with { Type = ShipType("bb"), IsFlagship = true, Guns = armed }, 0f, 0f, 0f, 0f);
        var scoutDd = scout.AddShip(SmokeShip("D", 0, false) with { Type = ShipType("dd"), Guns = armed }, 3000f, 0f, 0f, 0f);
        scout.AddShip(SmokeShip("E", 1, false) with { Guns = armed }, 8000f, 12000f, 0f, 0f);
        scout.NextTick();
        var scouts = scoutDd.Division;
        Assert(scouts.Scouting && scout.Retreat(scouts) && !scouts.Scouting, "the retreat ends scouting");
        Assert(scout.Join(scoutDd, scout.Ships[0].Division) && !scouts.Retreating, "an emptied division keeps no retreat");
    }

    // Test values, not the game's: everything doubles from zero, then past 10 knots a further half.
    private static readonly (string, string)[] SpeedCurve =
        { ("speed_modifiers_total", "2"), ("speed_threshold_1", "0"), ("speed_mult_1", "2"), ("speed_threshold_2", "10"), ("speed_mult_2", "1.5") };

    private static void TestBattleSpeedCurve()
    {
        const float K = Angles.KnotsToMps;
        var plain = Rules();
        Close(plain.MovingSpeed(20f * K), 20f * K, msg: "with no curve a ship moves at its rated speed");
        var rules = RulesWith(SpeedCurve);
        Close(rules.MovingSpeed(20f * K), 55f * K, msg: "20 knots doubles to 40, then (40 - 10) x 1.5 + 10 = 55");
        Close(rules.MovingSpeed(4f * K), 8f * K, msg: "below the second threshold only the first applies");
        Close(rules.RatedSpeed(55f * K), 20f * K, msg: "the backward walk undoes the curve");
        Close(rules.MovingSpeed(0f), 0f, msg: "a stopped ship stays stopped");
        Assert(rules.MovingSpeed(-1f) == -1f, "speeds below the first threshold pass through");
        var partial = RulesWith(("speed_modifiers_total", "1"), ("speed_threshold_1", "0"), ("speed_mult_1", "2"), ("speed_threshold_2", "10"), ("speed_mult_2", "1.5"));
        Close(partial.MovingSpeed(20f * K), 40f * K, msg: "pairs past the total are ignored");

        var none = Array.Empty<BattleGunSpec>();
        var sim = new BattleSimulation(rules, 1ul) { AutoOrders = false };
        var ship = sim.AddShip(Battleship("mover", 0, ShipType(), 1000f, new ArmorScheme(), none), 0f, 0f, 0f, 20f);
        ship.OrderedSpeedKnots = 20f;
        sim.AddShip(Battleship("far", 1, ShipType(), 1000f, new ArmorScheme(), none), 0f, 60000f, 180f, 0f);
        for (int i = 0; i < 40; i++) sim.NextTick();
        Assert(Math.Abs(ship.Z - 55f * K * 10f) < 1f, $"ten seconds at 20 knots rated covers 55 knots' worth of sea, got {ship.Z:F1} m");
        Close(ship.SpeedKnots, 20f, msg: "the ship's own speed stays its rated speed");

        var torpedoes = TorpedoSim(RulesWith(SpeedCurve.Append(NoPremature).Append(NoDeviation).Append(("torpedo_inaccuracy", "0")).Append(("speed_torpedo_mod", "1.1")).ToArray()), 4000f, targetHeading: 0f, tubes: 1);
        torpedoes.NextTick();
        Close(torpedoes.TorpedoesInWater[0].SpeedMps, 1.1f * rules.MovingSpeed(40f * K), msg: "torpedoes run at the curve's speed times speed_torpedo_mod");

        // Guns lead a target by the distance it moves, not the distance its rated speed would take it.
        var gunSim = new BattleSimulation(RulesWith(SpeedCurve), 5ul) { AutoOrders = false };
        var armed = new[] { BattleGun("g", Gun("g", 12f), 0f, 0f, 180f) };
        var gunner = gunSim.AddShip(Battleship("gunner", 0, ShipType(), 20000f, new ArmorScheme(), armed), 0f, 0f, 0f, 0f);
        var crossing = gunSim.AddShip(Battleship("crossing", 1, ShipType(), 20000f, new ArmorScheme(), none), 0f, 8000f, 90f, 20f);
        crossing.OrderedSpeedKnots = 20f;
        gunner.Target = crossing;
        ShellInFlight? shell = null;
        float atFire = 0f;
        for (int i = 0; i < 2400 && shell is null; i++)
        {
            gunSim.NextTick();
            if (gunSim.Shells.FirstOrDefault(sh => sh.WillHit) is { } first) (shell, atFire) = (first, crossing.X);
        }
        Assert(shell is not null, "fixture: the gunner lands a hit");
        float moved = gunSim.MovingMps(crossing) * shell!.Arc.FlightTime, rated = crossing.SpeedMps * shell.Arc.FlightTime;
        Assert(Math.Abs(shell.EndX - atFire - moved) < (moved - rated) / 4f, $"the aim point leads by the moving speed: {shell.EndX - atFire:F0} m against {moved:F0} (rated {rated:F0})");

        var crossingTorpedo = TorpedoSim(RulesWith(SpeedCurve.Append(NoPremature).Append(NoDeviation).Append(("torpedo_inaccuracy", "0")).ToArray()), 4000f, targetHeading: 90f, tubes: 1);
        var aimedAt = crossingTorpedo.Ships[1];
        float targetMoving = crossingTorpedo.MovingMps(aimedAt), fish = rules.MovingSpeed(40f * K);
        float run = BattleSimulation.TorpedoRunTime(aimedAt.X, aimedAt.Z, targetMoving, 0f, fish)!.Value;
        float intercept = Angles.Bearing(aimedAt.X + targetMoving * run, aimedAt.Z);
        crossingTorpedo.NextTick();
        Assert(MathF.Abs(Angles.Delta(crossingTorpedo.TorpedoesInWater[0].Heading - intercept)) < 0.5f,
            $"a torpedo aims where a crossing target will be at its moving speed: {crossingTorpedo.TorpedoesInWater[0].Heading:F1} against {intercept:F1}");
        Close(rules.MovingSpeed(30f * K), RulesWith(SpeedCurve.Skip(1).Prepend(("speed_modifiers_total", "3")).Append(("speed_threshold_3", "5")).Append(("speed_mult_3", "0")).ToArray()).MovingSpeed(30f * K),
            msg: "a pair that would stop ships is left out");

        // Battle fuel's throttle is the rated speed over the moving top speed.
        var fuelSim = new BattleSimulation(rules, 1ul) { AutoOrders = false };
        var full = fuelSim.AddShip(Battleship("full", 0, ShipType(), 1000f, new ArmorScheme(), none) with { MaxSpeedKnots = 20f }, 0f, 0f, 0f, 20f);
        full.OrderedSpeedKnots = 20f;
        float top = MathF.Pow((full.Spec.Tonnage + 5000f) / 25000f, 0.25f) * 0.5f;
        Close(fuelSim.BattleFuelRate(full), top * 20f / 55f, msg: "full rated speed is 20/55 of the moving top speed's burn");
    }

    private static void TestAcceleration()
    {
        var none = Array.Empty<BattleGunSpec>();
        var rules = RulesWith(SpeedCurve.Concat(new[] { ("acceleration_mod", "0.5"), ("deceleration_mod", "1.5"),
            ("acceleration_bottom_from", "0.25"), ("acceleration_bottom_mod", "2"), ("acceleration_top_start", "0.6") }).ToArray());
        var sim = new BattleSimulation(rules, 1ul) { AutoOrders = false };
        // Tonnage 45,000 doubles the size ratio, (45000 + 5000) / 25000.
        var spec = Battleship("acc", 0, ShipType(), 45000f, new ArmorScheme(), none) with
        {
            MaxSpeedKnots = 30f, AccelerationTech = 1.2f, AccelerationStat = 1.5f, AccelerationTopStat = 2f, DecelerationMod = 0.8f,
        };
        var ship = sim.AddShip(spec, 0f, 0f, 0f, 0f);
        sim.AddShip(Battleship("far", 1, ShipType(), 20000f, new ArmorScheme(), none), 0f, 60000f, 180f, 0f);
        float top = rules.MovingSpeed(30f * Angles.KnotsToMps);
        float accBase = 0.5f * MathF.Pow(2f, -0.5f) * 1.2f * 1.5f;
        float decBase = 1.5f * MathF.Pow(2f, -0.7f) * 0.8f;
        float Pace(float moving) => 5f + (0.0575f - 5f) * Math.Clamp(moving / 19f, 0f, 1f);
        void At(float share) => ship.SpeedKnots = share * top / Angles.KnotsToMps;

        Close(sim.Acceleration(ship), 5f * sim.AccelerationWave * 2f * 1.5f * accBase,
            msg: "from a standstill: full pace, the low-speed band (mod x acceleration stat) and the base");
        Close(sim.AccelerationWave, (0.013 + 4.0) / 2.0, msg: "the calm wave's average");
        Close(sim.DecelerationWave, (1.46 + 0.03) / 2.0, msg: "the calm deceleration wave's average");
        // The sea's wave class sets the wave power (the lower edge of its band, 0 when calm), which sets the wave's rate.
        foreach (var (waveClass, power) in new[] { (0, 0f), (1, 4f), (2, 6f), (3, 8f), (4, 10f), (5, 12f), (9, 12f), (-3, 0f) })
        {
            var conditions = new BattleConditions { WaveClass = waveClass };
            Close(conditions.WavePower, power, msg: $"wave class {waveClass} has wave power {power}");
            var sea = new BattleSimulation(rules, 1ul, conditions);
            float waveRate = 2f + 11f * power / 12f;
            Close(sea.AccelerationWave, (0.013f + 8f / waveRate) / 2f, msg: $"wave class {waveClass}: acceleration's wave averages at rate {waveRate}");
            Close(sea.DecelerationWave, (1.46f + 0.015f * waveRate) / 2f, msg: $"wave class {waveClass}: deceleration's too");
        }
        Assert(BattleSimulation.WaveRate(float.NaN) == 2f && BattleSimulation.WaveRate(99f) == 13f && BattleSimulation.WaveRate(float.PositiveInfinity) == 13f,
            "bad wave powers fall back to calm, and huge ones to the roughest");
        var seaNames = new[] { ("none", 0), ("very_light", 1), ("light", 2), ("average", 3), ("heavy", 4), ("very_heavy", 5) };
        var options = new BattleConditionOptions(seaNames.Select(c => new BattleConditionOption("waves", $"waves_{c.Item1}", c.Item1, c.Item1, 0f)));
        foreach (var (sub, index) in seaNames)
            Assert(BattleConditionOptions.Conditions(null, null, null, options.Find("waves", sub)).WaveClass == index, $"the {sub} sea is wave class {index}");
        // The sea reaches the ship's actual rates: rough water slows gathering speed and quickens losing it.
        var calmSea = new BattleSimulation(rules, 1ul) { AutoOrders = false };
        var roughSea = new BattleSimulation(rules, 1ul, new BattleConditions { WaveClass = 5 }) { AutoOrders = false };
        var calmShip = calmSea.AddShip(spec, 0f, 0f, 0f, 5f);
        var roughShip = roughSea.AddShip(spec, 0f, 0f, 0f, 5f);
        Close(roughSea.Acceleration(roughShip) / calmSea.Acceleration(calmShip), roughSea.AccelerationWave / ((0.013 + 4.0) / 2.0),
            msg: "acceleration scales with the sea's wave average");
        Close(roughSea.Deceleration(roughShip) / calmSea.Deceleration(calmShip), roughSea.DecelerationWave / ((1.46 + 0.03) / 2.0),
            msg: "and deceleration with its own");
        Assert(roughSea.Acceleration(roughShip) < calmSea.Acceleration(calmShip) && roughSea.Deceleration(roughShip) > calmSea.Deceleration(calmShip),
            "fixture: the rough sea changes both");
        Assert(BattleConditionOptions.Conditions(null, null, null, null).WaveClass == 0
            && BattleConditionOptions.Conditions(null, null, null, new BattleConditionOption("waves", "x", "tsunami", "x", 0f)).WaveClass == 0,
            "no sea, or an unknown one, is calm");
        At(0.3f);
        Close(sim.SpeedShare(ship), 0.3, msg: "the speed share is rated over moving top speed");
        Close(sim.Acceleration(ship), Pace(sim.MovingMps(ship)) * sim.AccelerationWave * 0.5f * 2f * accBase,
            msg: "the middle band is half the top-acceleration stat");
        At(0.8f);
        Close(sim.Acceleration(ship), Pace(sim.MovingMps(ship)) * sim.AccelerationWave * 2f * accBase,
            msg: "the top band is the top-acceleration stat");
        Close(sim.Deceleration(ship), (1f - 0.75f * 0.64f) * sim.DecelerationWave * decBase,
            msg: "deceleration falls with the square of the speed share");
        At(0.1f);
        Close(sim.Deceleration(ship), (1f - 0.75f * 0.01f) * sim.DecelerationWave * decBase, msg: "and is near full when slow");
        Assert(sim.MovingMps(ship) is > 1f and < 18f, "fixture: slow enough that the pace has not bottomed out");
        Close(sim.Acceleration(ship), Pace(sim.MovingMps(ship)) * sim.AccelerationWave * 2f * 1.5f * accBase,
            msg: "the pace falls from 5 toward 0.0575 as the moving speed nears 19 m/s");

        // A tick moves the moving speed by the rate times the tick, up or down, and lands exactly on the order.
        At(0.3f);
        float moving = sim.MovingMps(ship), rate = sim.Acceleration(ship);
        ship.OrderedSpeedKnots = 30f;
        sim.NextTick();
        Close(sim.MovingMps(ship), moving + rate * BattleSimulation.TickSeconds, msg: "speeding up gains the acceleration");
        moving = sim.MovingMps(ship);
        rate = sim.Deceleration(ship);
        ship.OrderedSpeedKnots = 5f;
        sim.NextTick();
        Close(sim.MovingMps(ship), moving - rate * BattleSimulation.TickSeconds, msg: "slowing loses the deceleration");
        for (int i = 0; i < 4000 && ship.SpeedKnots != 5f; i++) sim.NextTick();
        Assert(ship.SpeedKnots == 5f, $"the speed settles exactly on the order ({ship.SpeedKnots})");

        // Flooding cuts acceleration and multiplies deceleration.
        At(0.3f);
        float dryAcc = sim.Acceleration(ship), dryDec = sim.Deceleration(ship);
        for (float water = 0f; ship.FloodingRatio < 0.4f && water < 100f; water += 0.5f)
            foreach (var section in ship.Sections) section.Water = water;
        float flood = ship.FloodingRatio;
        Assert(flood > 0.3f && flood < 0.6f, $"fixture: the ship is part flooded ({flood})");
        Close(sim.Acceleration(ship), dryAcc * (1f - 0.75f * flood), msg: "flooding takes three quarters of acceleration at most");
        Close(sim.Deceleration(ship), dryDec * (1f + 9f * flood), msg: "and adds up to nine times the deceleration");

        // A flooded ship above its reduced limit slows at its (flooded) deceleration and settles on the limit.
        ship.SpeedKnots = 28f;
        ship.OrderedSpeedKnots = 30f;
        float limit = sim.SpeedLimitKnots(ship);
        Assert(limit < 25f, $"fixture: flooding brings the limit under the speed ({limit})");
        moving = sim.MovingMps(ship);
        rate = sim.Deceleration(ship);
        sim.NextTick();
        Close(sim.MovingMps(ship), moving - rate * BattleSimulation.TickSeconds, msg: "a flooded ship over its limit slows at its deceleration");
        for (int i = 0; i < 4000 && ship.SpeedKnots != sim.SpeedLimitKnots(ship); i++) sim.NextTick();
        Close(ship.SpeedKnots, sim.SpeedLimitKnots(ship), msg: "and settles on the reduced limit");

        // Bad technology, stats or tables stop the ship changing speed rather than poisoning it; two bad tables do not
        // cancel out.
        foreach (float bad in new[] { float.NaN, -1f, 0f })
        {
            var stuck = sim.AddShip(spec with { Name = $"bad {bad}", AccelerationTech = bad, DecelerationMod = bad }, 5000f, 0f, 0f, 12f);
            stuck.OrderedSpeedKnots = 20f;
            Assert(sim.Acceleration(stuck) == 0f && sim.Deceleration(stuck) == 0f, $"invalid modifiers ({bad}) give no rate");
            sim.NextTick();
            Assert(stuck.SpeedKnots == 12f, $"and the ship holds its speed exactly ({bad}: {stuck.SpeedKnots})");
        }
        var negative = new BattleSimulation(RulesWith(("acceleration_mod", "-1"), ("acceleration_bottom_mod", "-3"), ("deceleration_mod", "-2")), 1ul)
            { AutoOrders = false };
        var still = negative.AddShip(spec, 0f, 0f, 0f, 0f);
        Assert(negative.Acceleration(still) == 0f && negative.Deceleration(still) == 0f, "negative tables give no rate, even in pairs");
    }

    private static void TestModuleDamage()
    {
        var none = Array.Empty<BattleGunSpec>();
        var rules = RulesWith(("engine_slowdown", "60"), ("structure_slowdown", "40"), ("flooding_slowdown", "70"),
            ("surv_flooding_slowdown_decrease", "50"), ("slowdown_max_single", "90"), ("slowdown_max_all", "95"),
            ("module_damage_chance_gun", "40"), ("repair_module_chance", "8"), ("section_multiplier_hitpoints_weight_max", "1.5"));
        var sim = new BattleSimulation(rules, 1ul) { AutoOrders = false };
        var spec = Battleship("mod", 0, ShipType(), 20000f, new ArmorScheme(), none) with
        {
            MaxSpeedKnots = 30f, Survivability = 0.5f, EngineHitMod = 0.7f, EngineSlowdownMod = 0.5f, ModuleRepairMod = 1.5f,
            EngineRepairMod = 2f, StructureSlowdownStat = 1.2f, FloodingSlowdownStat = 0.9f,
        };
        var ship = sim.AddShip(spec, 0f, 0f, 0f, 0f);
        sim.AddShip(Battleship("far", 1, ShipType(), 20000f, new ArmorScheme(), none), 0f, 60000f, 180f, 0f);
        Close(sim.SpeedDamageFactor(ship), 1.0, msg: "an undamaged ship keeps full speed");

        // Which sections hold modules, and the chance a hit there knocks one out.
        Close(sim.GunModuleChance(HitResult.Penetration), 40.0, msg: "a penetration carries the full module chance");
        Close(sim.GunModuleChance(HitResult.OverPenetration), 40.0, msg: "as does an over-penetration");
        Close(sim.GunModuleChance(HitResult.Partial), 0.4, msg: "a partial hit a hundredth of it");
        Close(sim.GunModuleChance(HitResult.Blocked), 0.4, msg: "as does a blocked one");
        Assert(sim.GunModuleChance(HitResult.Ricochet) == 0f, "a ricochet none");
        Close(sim.ModuleHitChance(ship, ship.Sections[BattleSimulation.RudderSection], 40f), 32.0, msg: "the rudder is hit at 0.8 of the chance");
        foreach (int index in ship.EngineSections)
            Close(sim.ModuleHitChance(ship, ship.Sections[index], 40f), 28.0, msg: $"engine room {index} at the chance times engine protection");
        foreach (int index in new[] { 0, 2, 6, 9, 11, 14, 24 })
            Assert(sim.ModuleHitChance(ship, ship.Sections[index], 40f) == 0f, $"section {index} holds no module");
        Assert(BattleSimulation.RudderSection == 1 && ship.EngineSections.SequenceEqual(new[] { 3, 4, 5 }),
            "the rudder is second from the stern in the lowest row, the engine rooms fourth to sixth with no engine room given");
        // A hull's engine room centres the three rooms, kept clear of the rudder and the bow.
        int[] Rooms(float? z) => sim.AddShip(spec with { Name = $"rooms {z}", EngineRoomZ = z }, 3000f, 0f, 0f, 0f).EngineSections;
        float length = spec.Length;
        Assert(Rooms(0f).SequenceEqual(new[] { 4, 5, 6 }), "an engine room amidships takes the middle three");
        Assert(Rooms(-0.45f * length).SequenceEqual(new[] { 2, 3, 4 }), "one near the stern stops clear of the rudder");
        Assert(Rooms(0.49f * length).SequenceEqual(new[] { 7, 8, 9 }), "one near the bow stops at the bow");
        Assert(Rooms(float.NaN).SequenceEqual(new[] { 3, 4, 5 }), "a bad position keeps the default rooms");
        Assert(sim.AddShip(spec with { Name = "endless", EngineRoomZ = 50f, Length = float.PositiveInfinity }, 6000f, 0f, 0f, 0f)
            .EngineSections.SequenceEqual(new[] { 3, 4, 5 }), "as does a bad hull length");

        // A certain hit knocks the module out; it cannot be knocked out twice.
        ulong before = sim.Checksum();
        sim.DamageModule(ship, ship.Sections[BattleSimulation.RudderSection], 1000f);
        Assert(ship.RudderDamaged && sim.Checksum() != before, "a certain hit jams the rudder, and the checksum sees it");
        Assert(sim.ModuleHitChance(ship, ship.Sections[BattleSimulation.RudderSection], 40f) == 0f, "a jammed rudder is not hit again");
        sim.DamageModule(ship, ship.Sections[4], 1000f);
        Assert(ship.EngineDamaged.SequenceEqual(new[] { false, true, false }), "a hit on the middle engine room knocks out that one");
        sim.DamageModule(ship, ship.Sections[7], 1000f);
        Assert(ship.EngineDamage == 1f / 3f && !ship.EngineDamaged[0], "a hit on a section with no module changes nothing");

        // A jammed rudder makes turns build five times slower.
        float rate = sim.TurnRateLimit(ship);
        float jammed = sim.TurnChange(ship, rate);
        ship.RudderDamaged = false;
        Close(jammed, sim.TurnChange(ship, rate) * 0.2, msg: "a jammed rudder builds turns at a fifth");
        ship.RudderDamaged = true;

        // Speed: each kind of damage takes its share, capped alone and together.
        float engines = 1f - 0.6f * 0.5f / 3f;
        Close(sim.SpeedDamageFactor(ship), engines, msg: "one engine room of three takes a third of the engine slowdown (halved by technology)");
        Close(sim.SpeedLimitKnots(ship), 30f * engines, msg: "the speed limit is top speed times the share left");
        ship.Sections[12].AddDamage(1000f);
        float structureRatio = Math.Clamp(ship.StructureRatio, 0f, 1f);
        Assert(structureRatio > 0f && structureRatio < 1f, $"fixture: part structure damage ({structureRatio})");
        float structure = 1f - 1.2f * 0.4f * structureRatio;
        Close(sim.SpeedDamageFactor(ship), engines * structure, msg: "structure damage takes its share times the stat");
        for (float water = 0f; ship.FloodingRatio < 0.3f && water < 100f; water += 0.5f)
            foreach (var section in ship.Sections) section.Water = water;
        float flood = Math.Clamp(ship.FloodingRatio, 0f, 1f);
        float flooding = 1f - 0.9f * 0.7f * flood * (1f - 0.5f * 0.5f);
        Close(sim.SpeedDamageFactor(ship), engines * structure * flooding, msg: "flooding takes its share, less with better bulkheads");
        foreach (var section in ship.Sections) section.Water = 0f;

        var heavy = new BattleSimulation(RulesWith(("engine_slowdown", "200"), ("slowdown_max_single", "60"), ("structure_slowdown", "200"),
            ("slowdown_max_all", "70")), 1ul) { AutoOrders = false };
        var wreck = heavy.AddShip(spec with { EngineSlowdownMod = 1f, StructureSlowdownStat = 1f }, 0f, 0f, 0f, 0f);
        foreach (int i in Enumerable.Range(0, 3)) wreck.EngineRooms[i] = true;
        Close(heavy.SpeedDamageFactor(wreck), 0.4, msg: "no single kind of damage takes more than slowdown_max_single");
        foreach (var section in wreck.Sections) section.AddDamage(10000f);
        Close(heavy.SpeedDamageFactor(wreck), 0.3, msg: "and all of them together no more than slowdown_max_all");
        foreach (var (single, all) in new[] { ("150", "150"), ("-20", "-20"), ("NaN", "NaN") })
        {
            var odd = new BattleSimulation(RulesWith(("engine_slowdown", "150"), ("slowdown_max_single", single), ("slowdown_max_all", all)), 1ul)
                { AutoOrders = false };
            var oddShip = odd.AddShip(spec with { EngineSlowdownMod = 1f }, 0f, 0f, 0f, 0f);
            foreach (int i in Enumerable.Range(0, 3)) oddShip.EngineRooms[i] = true;
            float factor = odd.SpeedDamageFactor(oddShip);
            Assert(factor >= 0f && factor <= 1f, $"caps of {single}/{all} percent keep the share left between 0 and 1 ({factor})");
        }
        var bad = heavy.AddShip(spec with { EngineSlowdownMod = float.NaN, StructureSlowdownStat = -1f, FloodingSlowdownStat = float.NaN }, 900f, 0f, 0f, 0f);
        foreach (int i in Enumerable.Range(0, 3)) bad.EngineRooms[i] = true;
        foreach (var section in bad.Sections) section.AddDamage(10000f);
        Close(heavy.SpeedDamageFactor(bad), 1.0, msg: "invalid modifiers slow nothing rather than poisoning the speed");

        // Repairs: every ten seconds each knocked-out module may come back, unless its section is wrecked or flooded.
        Close(sim.ModuleRepairChance(ship, engine: false), 8.0 * 1.5, msg: "the repair chance times technology and stats");
        Close(sim.ModuleRepairChance(ship, engine: true), 8.0 * 1.5 * 2.0, msg: "and for engines the engine repair technology too");
        var rudderSection = ship.Sections[BattleSimulation.RudderSection];
        Assert(!sim.ModuleBeyondRepair(rudderSection), "an intact section can be repaired");
        rudderSection.Water = 100f;
        Assert(sim.ModuleBeyondRepair(rudderSection), "a flooded one cannot");
        rudderSection.Water = 99f;
        Assert(!sim.ModuleBeyondRepair(rudderSection), "nor one not quite full");
        rudderSection.Water = 0f;
        // An end section has 100 hit points; with the strongest at 1.0 x 100 a wrecked end section is beyond repair.
        var weak = new BattleSimulation(RulesWith(("section_multiplier_hitpoints_weight_max", "1")), 1ul) { AutoOrders = false };
        var hulk = weak.AddShip(spec, 0f, 0f, 0f, 0f);
        var end = hulk.Sections[BattleSimulation.RudderSection];
        end.AddDamage(99f);
        Assert(end.MaxHp == 100f && !weak.ModuleBeyondRepair(end), "a section below the strongest section's hit points can be repaired");
        end.AddDamage(1000f);
        Assert(end.Damage == 100f && weak.ModuleBeyondRepair(end), "one at them cannot");
        Assert(!sim.ModuleBeyondRepair(ship.Sections[0]) && ship.Sections[0].MaxHp < 150f,
            "with the default 1.5 an end section can never be wrecked beyond repair");

        var armed = new[] { BattleGun("g", Gun("g", 2f), 0f, 0f, 180f) };
        // Gun hits on module sections knock modules out at the table's chance; with no chance they never do.
        bool Knocked(string chance)
        {
            var fight = new BattleSimulation(RulesWith(("module_damage_chance_gun", chance), ("repair_module_chance", "0"), ("ammo_detonation_chance", "0")), 17)
                { AutoOrders = false };
            var gun = Gun("fixture", 2f, damageMod: 1f, hitChanceMult: 1f, k: 1f, b: 1f, ammo: 1000, muzzleVelocity: 950f, rangeMeters: 10000f, fireRate: 10f);
            fight.AddShip(Battleship("shooter", 0, ShipType(), 30000f, new ArmorScheme(), new[] { BattleGun("g", gun, 5f, 0f, 180f, barrels: 96) }), 0f, 0f, 0f, 0f);
            var target = fight.AddShip(Battleship("target", 1, ShipType(), 30000f, new ArmorScheme(), armed), 0f, 200f, 90f, 0f);
            var hits = Enumerable.Range(0, 40).SelectMany(_ => fight.NextTick()).Where(e => e.Ship == target && e.Kind == BattleEventKind.Hit
                && e.Index is 1 or 3 or 4 or 5 && e.Result is HitResult.Penetration or HitResult.OverPenetration or HitResult.Partial or HitResult.Blocked).ToList();
            Assert(hits.Count > 0, "fixture: shells land on module sections");
            return target.RudderDamaged || target.EngineDamage > 0f;
        }
        bool high = Knocked("100000"), zero = Knocked("0");
        Assert(high && !zero, $"gun hits knock out modules at module_damage_chance_gun ({high}, {zero})");

        // A magazine detonation rolls for the module low in its part of the hull.
        (bool Knocked, int Detonations) Blast(string chance, bool column = false)
        {
            var rules = RulesWith(("ammo_detonation_chance", "200"), ("ammo_detonation_big_cal", "1"), ("module_damage_chance_gun", "0"),
                ("module_damage_chance_ammo_detonation", chance), ("repair_module_chance", "0"));
            var big = Gun("fixture", 2f, damageMod: 1f, hitChanceMult: 1f, k: 1f, b: 1f, ammo: 1000, muzzleVelocity: 950f, rangeMeters: 10000f, fireRate: 10f);
            var blast = new BattleSimulation(rules, 17) { AutoOrders = false };
            blast.AddShip(Battleship("shooter", 0, ShipType(), 30000f, new ArmorScheme(), new[] { BattleGun("g", big, 5f, 0f, 180f, barrels: 96) }), 0f, 0f, 0f, 0f);
            // With column set, every magazine sits over the middle of three engine rooms moved forward to sections 6 to 8.
            var mounts = Enumerable.Range(0, 10).Select(i => BattleGun($"mount {i}", big, column ? 50f : -90f + 20f * i, 0f, 0f)).ToArray();
            var targetSpec = Battleship("target", 1, ShipType(), 30000f, new ArmorScheme(), mounts) with { EngineRoomZ = column ? 50f : null };
            var target = blast.AddShip(targetSpec, 0f, 200f, 90f, 0f);
            if (column)
            {
                var columnBlasts = Enumerable.Range(0, 30).SelectMany(_ => blast.NextTick())
                    .Count(e => e.Ship == target && e.Kind == BattleEventKind.Detonation);
                Assert(target.EngineSections.SequenceEqual(new[] { 6, 7, 8 }) && columnBlasts > 0, "fixture: magazines detonate over moved engine rooms");
                Assert(target.EngineDamaged.SequenceEqual(new[] { false, true, false }) && !target.RudderDamaged,
                    "a detonation knocks out only the module under its own magazine");
                return (true, columnBlasts);
            }
            var modules = new HashSet<int>(target.EngineSections) { BattleSimulation.RudderSection };
            int detonations = Enumerable.Range(0, 30).SelectMany(_ => blast.NextTick())
                .Count(e => e.Ship == target && e.Kind == BattleEventKind.Detonation && modules.Contains(e.Index % 10));
            return (target.RudderDamaged || target.EngineDamage > 0f, detonations);
        }
        var (blasted, detonated) = Blast("100000");
        Assert(detonated > 0, "fixture: magazines detonate under module sections");
        Assert(blasted && !Blast("0").Knocked, "detonations knock out modules at module_damage_chance_ammo_detonation");
        Blast("100000", column: true);

        // A torpedo under the rudder jams it at the torpedo table's chance.
        bool Torpedoed(string chance)
        {
            var tube = new TorpedoTubeSpec("t", 0f, 0f, 0f, 180f, 1, 1f, 100000f);
            var water = new BattleSimulation(RulesWith(("module_damage_chance_torpedo", chance), ("torpedo_evade_range", "0")), 2ul) { AutoOrders = false };
            var target = water.AddShip(spec with { Guns = armed }, 0f, 0f, 0f, 0f);
            var from = water.AddShip(Battleship("sub", 1, ShipType(), 20000f, new ArmorScheme(), armed), 0f, 60000f, 180f, 0f);
            foreach (var x in water.Ships) x.HoldFire = true;
            float z = target.Sections[BattleSimulation.RudderSection].CenterZ;
            water.PlaceTorpedo(new TorpedoInWater
            {
                From = from, Tube = tube, SpeedMps = 20f, LaunchedAt = 0f, X = -300f, Z = z, TimeLeft = 10000f, Heading = 90f, TargetHeading = 90f,
            });
            for (int i = 0; i < 400 && target.Sections[BattleSimulation.RudderSection].Damage == 0f; i++) water.NextTick();
            Assert(target.Sections[BattleSimulation.RudderSection].Damage > 0f, "fixture: the torpedo strikes under the rudder");
            return target.RudderDamaged;
        }
        Assert(Torpedoed("100000") && !Torpedoed("0"), "torpedo hits knock out modules at module_damage_chance_torpedo");

        // Repairs that cannot happen draw no random numbers.
        ulong Rolled(string chance, bool damaged)
        {
            var quiet = new BattleSimulation(RulesWith(("repair_module_chance", chance)), 9ul) { AutoOrders = false };
            var a = quiet.AddShip(spec with { Guns = armed }, 0f, 0f, 0f, 0f);
            quiet.AddShip(Battleship("far", 1, ShipType(), 20000f, new ArmorScheme(), armed), 0f, 60000f, 180f, 0f);
            foreach (var x in quiet.Ships) x.HoldFire = true;
            a.RudderDamaged = damaged;
            for (int i = 0; i < 40; i++) quiet.NextTick();
            a.RudderDamaged = false;
            return quiet.Checksum();
        }
        Assert(Rolled("0", damaged: true) == Rolled("0", damaged: false), "a repair chance of zero rolls nothing");
        Assert(Rolled("5", damaged: true) != Rolled("5", damaged: false), "fixture: a real repair chance rolls");

        var sure = new BattleSimulation(RulesWith(("repair_module_chance", "200"), ("pump_water", "0")), 1ul) { AutoOrders = false };
        var fixer = sure.AddShip(spec with { Guns = armed }, 0f, 0f, 0f, 0f);
        sure.AddShip(Battleship("far", 1, ShipType(), 20000f, new ArmorScheme(), armed), 0f, 60000f, 180f, 0f);
        foreach (var s in sure.Ships) s.HoldFire = true;
        fixer.RudderDamaged = true;
        fixer.EngineRooms[0] = fixer.EngineRooms[2] = true;
        fixer.Sections[fixer.EngineSections[2]].Water = 100f;
        for (int i = 0; i < 39; i++) sure.NextTick();
        Assert(fixer.RudderDamaged && fixer.EngineDamaged[0], "nothing is repaired before ten seconds");
        sure.NextTick();
        Assert(!fixer.RudderDamaged && !fixer.EngineDamaged[0] && fixer.EngineDamaged[2],
            "at ten seconds a certain repair restores all but the flooded room");
    }

    private static void TestTurning()
    {
        var none = Array.Empty<BattleGunSpec>();
        var rules = RulesWith(("rotation_speed_mod", "1.2"), ("rotation_speed_change", "0.1"));
        var sim = new BattleSimulation(rules, 1ul) { AutoOrders = false };
        var spec = Battleship("turner", 0, ShipType(), 20000f, new ArmorScheme(), none) with { TurningMod = 2f, RudderMod = 1.5f, TurnChangeMod = 1.6f };
        var ship = sim.AddShip(spec, 0f, 0f, 0f, 20f);
        ship.OrderedSpeedKnots = 20f;
        sim.AddShip(Battleship("far", 1, ShipType(), 20000f, new ArmorScheme(), none), 0f, 60000f, 180f, 0f);
        float size = 25000f / 25000f;
        Close(sim.TurnRateLimit(ship), 1.2 * MathF.Pow(size, -0.63f) * 2f, msg: "turn rate: mod x size^-0.63 x technology and stats");
        float baseline = 1f / (MathF.Pow(size, -0.25f) * 0.1f);
        float drag = baseline * MathF.Sqrt(size) * (0.5f + 2f * 20f * Angles.KnotsToMps / 35f);
        Close(sim.TurnChange(ship, sim.TurnRateLimit(ship)), sim.TurnRateLimit(ship) / (baseline / 1.6f + drag), msg: "turn change: rate over steering plus drag");
        Close(sim.TurnSpeedFactor(ship), 20f * Angles.KnotsToMps / 10.8033f, msg: "a ship at 10.3 m/s for size ratio 1 turns at that share of its rate");

        // A first tick toward a 60 degree turn: the rudder asks for 1.5 x rate x (0.05 + 0.95 x 60/90), reached at the turn change.
        ship.OrderedHeading = 60f;
        float change = sim.TurnChange(ship, sim.TurnRateLimit(ship));
        sim.NextTick();
        float wanted = BattleSimulation.WantedTurn(ship, 60f, sim.TurnRateLimit(ship));
        Close(wanted, 1.5f * sim.TurnRateLimit(ship) * (0.05f + 0.95f * 60f / 90f), msg: "the rudder asks for its multiplier x rate x (0.05 + 0.95 x 60/90)");
        Close(BattleSimulation.WantedTurn(ship, -0.5f, 2f), 1.5f * -0.5f * (0.05f + 0.95f * 0.5f / 90f), msg: "a small error asks for a turn in proportion");
        Close(ship.AngularVelocity, MathF.Min(wanted, change * BattleSimulation.TickSeconds), msg: "the turn builds at the turn change");
        Close(ship.TurnRate, ship.AngularVelocity * sim.TurnSpeedFactor(ship), msg: "the ship turns at the rudder's rate times its speed share");
        for (int i = 0; i < 4 * 600; i++) sim.NextTick();
        Assert(MathF.Abs(Angles.Delta(ship.Heading - 60f)) < 1f, $"ten minutes on, the ship has come round, at {ship.Heading:F1}");
        var heavy = sim.AddShip(spec with { Name = "heavy", Tonnage = 70000f }, 2000f, 0f, 0f, 20f);
        Close(sim.TurnRateLimit(heavy), 1.2 * MathF.Pow(3f, -0.63f) * 2f, msg: "size ratio 3 cuts the rate to 3^-0.63");
        var odd = sim.AddShip(spec with { Name = "odd", RudderMod = float.NaN, TurningMod = -1f }, 4000f, 0f, 0f, 20f);
        odd.OrderedHeading = 90f;
        var reversed = new BattleSimulation(RulesWith(("rotation_speed_mod", "-1")), 1ul) { AutoOrders = false };
        var backwards = reversed.AddShip(spec, 0f, 0f, 0f, 20f);
        backwards.OrderedHeading = 90f;
        reversed.AddShip(Battleship("far", 1, ShipType(), 20000f, new ArmorScheme(), none), 0f, 60000f, 180f, 0f);
        for (int i = 0; i < 40; i++) { sim.NextTick(); reversed.NextTick(); }
        Assert(odd.Heading == 0f && float.IsFinite(odd.X) && backwards.Heading == 0f && float.IsFinite(backwards.Z),
            "unusable turning values or a negative rate setting leave the ship holding its course");
        Assert(sim.TurnRateLimit(heavy) < sim.TurnRateLimit(ship) && sim.TurnSpeedFactor(heavy) < sim.TurnSpeedFactor(ship),
            "a heavier ship turns more slowly and needs more speed to turn at its full rate");
    }

    private static BattleRules PowerRules(string threshold = "0.5") => RulesWith(("initial_follow", "0"), ("initial_screen", "0"), ("initial_scout", "0"),
        ("power_armor_exp", "0.7"), ("power_crew_exp", "0.2"), ("power_speed_exp", "0.6"), ("power_firepower_exp", "0.8"),
        ("power_ammo_exp", "0.3"), ("power_estimation_cost_exp", "0.4"), ("section_damage_gun", "15"), ("section_damage_torpedo", "70"),
        ("general_retreat_threshold", threshold), ("division_retreat_threshold", "0"));

    private static BattleShipSpec PowerShip(string name, int side, float price = 1000f, int mounts = 2) =>
        Battleship(name, side, ShipType() with { ArmorMax = 13f }, 20000f, new ArmorScheme(BeltInches: 10f, DeckInches: 3.4f),
            Enumerable.Range(0, mounts).Select(i => BattleGun("12in", Gun("g12", 12f, damageMod: 1.5f, ammo: 50), i * 20f, 0f, 180f, barrels: 2) with { WeaponDamageBonus = 1.1f }).ToArray())
        with
        {
            Price = price, PenetrationTech = 1.2f, CrewTrainingAmount = 50f,
            Torpedoes = new[] { new TorpedoTubeSpec("tt", 0f, 0f, 90f, 30f, 3, 30f, 5000f) { DamageMod = 1.3f } },
        };

    private static void TestShipPower()
    {
        var rules = PowerRules();
        var sim = new BattleSimulation(rules, 1ul);
        var ship = sim.AddShip(PowerShip("P", 0), 0f, 0f, 0f, 0f);
        sim.AddShip(PowerShip("E", 1), 0f, 30000f, 180f, 0f);

        // Worked out here from the traced formula: one gun group however many mounts, one torpedo group.
        double armourMm = (10.0 + 3.4) / 17.0 * 25.4;
        double firepower = 15 * 1.2 * 1.1 * 4 * 1.5 + 70 * 1.2 * 1.3 * 20;
        double speed = rules.MovingSpeed(25f * 0.514444f);
        double x = Math.Pow(14, 1.75) * Math.Pow(armourMm + 0.1, 0.7) * Math.Pow(51, 0.2) * Math.Pow(speed, 0.6) * Math.Pow(firepower, 0.8) * Math.Pow(2, 0.3);
        double expected = Math.Pow(1000, 0.4) * Math.Sqrt(x * 0.001 + 1);
        Close(sim.ShipPower(ship, 1f), expected, msg: "a whole ship's power");
        Close(sim.EstimatePower(0), expected, msg: "a side of one ship has that ship's power");

        var s4 = new BattleSimulation(rules, 1ul);
        var four = PowerShip("P", 0, mounts: 4);
        // Mounts named apart still carry one kind of gun, and two launchers of one kind are one torpedo kind.
        four = four with
        {
            Guns = four.Guns.Select((g, i) => g with { Name = $"turret {i}" }).ToArray(),
            Torpedoes = new[] { four.Torpedoes[0], four.Torpedoes[0] with { Name = "tt aft", Z = -20f } },
        };
        Close(s4.ShipPower(s4.AddShip(four, 0f, 0f, 0f, 0f), 1f), expected, msg: "more mounts of the same weapon add no firepower");

        // Half the shells gone from every group: each ammunition share is (left + 1) / (loaded + 1).
        foreach (var gun in ship.Guns) gun.Ammo = gun.FullAmmo / 2;
        foreach (var tube in ship.Torpedoes) tube.Ammo = 0;
        double shells = ((ship.Guns.Sum(g => g.Ammo) + 1.0) / (ship.Guns.Sum(g => g.FullAmmo) + 1.0) + 1.0 / (ship.Torpedoes.Sum(t => t.FullAmmo) + 1.0)) / 2;
        double spent = Math.Pow(1000, 0.4) * Math.Sqrt(x / Math.Pow(2, 0.3) * Math.Pow(shells + 1, 0.3) * 0.001 + 1);
        Close(sim.ShipPower(ship, 1f), spent, msg: "spent ammunition lowers the power");

        var unpriced = sim.AddShip(PowerShip("U", 0, price: 0f), 0f, 500f, 0f, 0f);
        Close(sim.ShipPower(unpriced, 0.05f), Math.Pow(0.05 * 20000, 0.4) * Math.Sqrt(x * 0.001 + 1), msg: "an unpriced ship is priced by its tonnage");

        // Broken and flooded: the product shrinks by the ship's remaining health.
        foreach (var section in unpriced.Sections) { section.AddDamage(section.MaxHp * 0.6f); section.Water = 60f; }
        double health = BattleSimulation.RetreatHealth(unpriced);
        Assert(health < 0.99 && health > 0, $"fixture: damage left health {health}");
        Close(sim.ShipPower(unpriced, 0.05f), Math.Pow(1000, 0.4) * Math.Sqrt(x * health * 0.001 + 1), msg: "damage lowers the power");
    }

    private static void TestGeneralRetreat()
    {
        (BattleSimulation Sim, BattleShip[] Strong, BattleShip[] Weak) Setup(bool allowed = true, int? playerSide = null, string threshold = "0.5")
        {
            var sim = new BattleSimulation(PowerRules(threshold), 5ul) { PlayerSide = playerSide, GeneralRetreatAllowed = allowed };
            var strong = Enumerable.Range(0, 3).Select(i => sim.AddShip(PowerShip($"S{i}", 0), i * 600f, 0f, 0f, 0f)).ToArray();
            // The weak ship starts facing the enemy, so a retreat must turn it round.
            var weak = new[] { sim.AddShip(PowerShip("W", 1, price: 100f), 0f, 12000f, 180f, 0f) };
            foreach (var ship in sim.Ships) ship.HoldFire = true;
            return (sim, strong, weak);
        }
        var (sim, strong, weak) = Setup();
        Assert(0.5f * sim.EstimatePower(0) > sim.EstimatePower(1) && 0.5f * sim.EstimatePower(1) < sim.EstimatePower(0), "fixture: one side far weaker");
        sim.NextTick();
        Assert(sim.GeneralRetreat(1) && !sim.GeneralRetreat(0), "the weaker side calls a general retreat and the stronger does not");
        for (int i = 0; i < 40; i++) sim.NextTick();
        Assert(weak[0].Spotted || strong.Any(s => s.Spotted), "fixture: the sides see each other");
        float away = Angles.Wrap360(Angles.Bearing(weak[0].X - strong[0].X, weak[0].Z - strong[0].Z));
        Assert(MathF.Abs(Angles.Delta(weak[0].OrderedHeading - away)) < 25f, $"the retreating side turns away from the enemy: heading {weak[0].OrderedHeading:F0}, away {away:F0}");

        // The balance turns: the strong side shoots itself dry, so it no longer counts, and the retreat is called off.
        foreach (var ship in strong)
        {
            foreach (var gun in ship.Guns) gun.Ammo = 0;
            foreach (var tube in ship.Torpedoes) tube.Ammo = 0;
        }
        Assert(sim.EstimatePower(0) == 1f, "a side with no ammunition left counts as the minimum power");
        // Checks fall on ticks 1, 121, 241...: the flag stands through tick 120 and is called off at tick 121.
        while (sim.Time < 120f * BattleSimulation.TickSeconds - 1e-3f) sim.NextTick();
        Assert(sim.GeneralRetreat(1), "the retreat stands until the next check, 30 s after the last");
        sim.NextTick();
        Assert(!sim.GeneralRetreat(1), "the retreat is called off at the next check once the side is no longer outmatched");

        (sim, _, _) = Setup(allowed: false);
        sim.NextTick();
        Assert(!sim.GeneralRetreat(1), "a skirmish never calls a general retreat");
        (sim, _, _) = Setup(playerSide: 1);
        sim.NextTick();
        Assert(!sim.GeneralRetreat(1), "the player's side retreats only on order");
        (sim, _, _) = Setup(threshold: "0");
        sim.NextTick();
        Assert(!sim.GeneralRetreat(1), "a zero threshold never retreats");
        Assert(!sim.GeneralRetreat(2) && !sim.GeneralRetreat(-1), "unknown sides never retreat");
    }

    private static void TestRetreatPersonality()
    {
        // General retreat: the weak side holds at a threshold just under the power ratio, and retreats once a cautious
        // personality scales the enemy's power up; the scale is clamped to 0.01..1.5.
        float Ratio()
        {
            var probe = new BattleSimulation(PowerRules(), 5ul) { GeneralRetreatAllowed = true };
            for (int i = 0; i < 3; i++) probe.AddShip(PowerShip($"S{i}", 0), i * 600f, 0f, 0f, 0f);
            probe.AddShip(PowerShip("W", 1, price: 100f), 0f, 12000f, 180f, 0f);
            return probe.EstimatePower(1) / probe.EstimatePower(0);
        }
        float ratio = Ratio();
        string threshold = (ratio * 0.8f).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        bool Retreats(float offense, float defense)
        {
            var sim = new BattleSimulation(PowerRules(threshold), 5ul) { GeneralRetreatAllowed = true };
            for (int i = 0; i < 3; i++) sim.AddShip(PowerShip($"S{i}", 0), i * 600f, 0f, 0f, 0f);
            sim.AddShip(PowerShip("W", 1, price: 100f), 0f, 12000f, 180f, 0f);
            foreach (var ship in sim.Ships) ship.HoldFire = true;
            sim.SetPersonality(1, offense, defense);
            sim.NextTick();
            return sim.GeneralRetreat(1);
        }
        Assert(!Retreats(1f, 1f), "a neutral personality holds just above the threshold");
        Assert(Retreats(1f, 1.3f), "a cautious personality (more defence than offence) retreats sooner");
        Assert(!Retreats(1f, 1.2f), "but only once the scale passes the margin");
        Assert(!Retreats(2f, 1f), "an aggressive personality holds");
        Assert(Retreats(0f, 1f), "no offence clamps the scale to its 1.5 cap, which still retreats here");
        threshold = (ratio * 0.6f).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        Assert(!Retreats(0f, 1f), "the general retreat scale goes no higher than 1.5");

        // Division retreat: a division at about 40% health holds at the 0.3 threshold and retreats when defence over
        // offence doubles it; the scale is clamped to 0.1..3.
        var armed = new[] { BattleGun("g", Gun("g", 2f), 0f, 0f, 180f) };
        bool DivisionRetreats(float offense, float defense, string threshold = "0.3")
        {
            var rules = RulesWith(("initial_follow", "0"), ("initial_screen", "0"), ("initial_scout", "0"), ("division_retreat_threshold", threshold));
            var sim = new BattleSimulation(rules, 3ul) { PlayerSide = 0 };
            sim.AddShip(SmokeShip("M", 0, false) with { Type = ShipType("dd"), Guns = armed }, 0f, 0f, 0f, 0f);
            var them = sim.AddShip(SmokeShip("T", 1, false) with { Type = ShipType("dd"), Guns = armed }, 0f, 40000f, 0f, 0f);
            foreach (var ship in sim.Ships) ship.HoldFire = true;
            for (float water = 0f; them.FloodingRatio < 0.775f && water < 100f; water += 0.5f)
                foreach (var section in them.Sections) section.Water = water;
            while (them.StructureRatio < 0.775f) foreach (var section in them.Sections) section.AddDamage(section.MaxHp * 0.01f);
            float health = BattleSimulation.RetreatHealth(them);
            Assert(health > 0.32f && health < 0.48f && !them.IsSunk, $"fixture: the division is at {health:P0} health");
            sim.SetPersonality(1, offense, defense);
            sim.NextTick();
            return them.Division.Retreating;
        }
        Assert(!DivisionRetreats(1f, 1f), "a neutral division holds above its threshold");
        Assert(DivisionRetreats(1f, 2f), "a cautious division retreats sooner");
        Assert(!DivisionRetreats(1f, 0.5f), "an aggressive division holds");
        Assert(DivisionRetreats(1f, 100f, threshold: "0.15"), "the division scale is capped at 3, which still reaches past 40% here");
        Assert(!DivisionRetreats(1f, 100f, threshold: "0.1"), "and no higher");
    }

    private static void TestComputerRetreat()
    {
        var armed = new[] { BattleGun("g", Gun("g", 2f), 0f, 0f, 180f) };
        (BattleSimulation Sim, BattleShip[] Mine, BattleShip[] Theirs) Setup(int theirCount = 3, int? playerSide = 0, string threshold = "0.3")
        {
            var rules = RulesWith(("initial_follow", "0"), ("initial_screen", "0"), ("initial_scout", "0"), ("division_retreat_threshold", threshold));
            var sim = new BattleSimulation(rules, 3ul) { PlayerSide = playerSide };
            var mine = Enumerable.Range(0, 2).Select(i => sim.AddShip(SmokeShip($"M{i}", 0, false) with { Type = ShipType("dd"), Guns = armed }, i * 400f, 0f, 0f, 0f)).ToArray();
            var theirs = Enumerable.Range(0, theirCount).Select(i => sim.AddShip(SmokeShip($"T{i}", 1, false) with { Type = ShipType("dd"), Guns = armed }, i * 400f, 40000f, 0f, 0f)).ToArray();
            foreach (var ship in sim.Ships) ship.HoldFire = true;
            return (sim, mine, theirs);
        }
        void Break(BattleShip ship, float share)
        {
            while (ship.StructureRatio < share) foreach (var section in ship.Sections) section.AddDamage(section.MaxHp * 0.01f);
        }
        void Wreck(BattleShip ship, float share)
        {
            for (float water = 0f; ship.FloodingRatio < share && water < 100f; water += 0.5f)
                foreach (var section in ship.Sections) section.Water = water;
            Break(ship, share);
        }
        void Run(BattleSimulation sim, int ticks = 1) { for (int i = 0; i < ticks; i++) sim.NextTick(); }

        var whole = Setup().Theirs[0];
        Close(BattleSimulation.RetreatHealth(whole), 1.0, msg: "an undamaged ship is whole");
        Break(whole, 0.9f);
        Assert(BattleSimulation.RetreatHealth(whole) > 0.99f, "a broken ship that is not flooded still counts as whole");

        var (sim, mine, theirs) = Setup();
        Wreck(theirs[0], 0.86f);
        Wreck(theirs[1], 0.86f);
        Wreck(mine[0], 0.86f);
        Wreck(mine[1], 0.86f);
        Assert(theirs.Take(2).All(s => BattleSimulation.RetreatHealth(s) < 0.3f && !s.IsSunk), "fixture: two of three broken and flooded");
        Run(sim);
        Assert(theirs[0].Division.Retreating, "the computer's division retreats once its median ship is past saving");
        Assert(!mine[0].Division.Retreating, "the player's divisions retreat only on order");

        (sim, mine, theirs) = Setup();
        Wreck(theirs[0], 0.86f);
        Run(sim);
        Assert(!theirs[0].Division.Retreating, "one broken ship of three does not turn the division");

        (sim, mine, theirs) = Setup();
        Wreck(theirs[0], 0.86f);
        Wreck(theirs[1], 0.86f);
        sim.AutoOrders = false;
        Run(sim);
        Assert(!theirs[0].Division.Retreating, "without automatic orders nobody decides to retreat");

        // The look comes every thirty seconds: damage after the first look waits for the next (wrecked ships flood
        // fast, so the damage lands just before it).
        (sim, mine, theirs) = Setup();
        Run(sim, 118);
        Wreck(theirs[0], 0.86f);
        Wreck(theirs[1], 0.86f);
        Run(sim, 2);
        Assert(!theirs[0].Division.Retreating, "no look between the thirty-second checks");
        Run(sim);
        Assert(theirs[0].Division.Retreating && !theirs[0].IsSunk, "the next look, thirty seconds after the first, turns the division");

        // An even count takes the mean of the middle two: 0.26 and 1 average above the threshold.
        (sim, mine, theirs) = Setup(theirCount: 2);
        Wreck(theirs[0], 0.86f);
        Run(sim);
        Assert(!theirs[0].Division.Retreating, "one broken ship of two averages above the threshold");

        // Sunk ships do not count; the survivors decide.
        (sim, mine, theirs) = Setup();
        Wreck(theirs[0], 0.86f);
        Wreck(theirs[1], 0.86f);
        theirs[0].SinkReason = "test";
        theirs[1].SinkReason = "test";
        Run(sim);
        Assert(!theirs[2].Division.Retreating, "a whole survivor does not retreat for its sunk consorts");

        // The threshold is a rule, and with no player side every division is the computer's.
        (sim, mine, theirs) = Setup(threshold: "0.8");
        Wreck(theirs[0], 0.5f);
        Wreck(theirs[1], 0.5f);
        Run(sim);
        Assert(theirs[0].Division.Retreating, "a higher threshold turns a division sooner");
        (sim, mine, theirs) = Setup(playerSide: null);
        Wreck(mine[0], 0.86f);
        Wreck(mine[1], 0.86f);
        Run(sim);
        Assert(mine[0].Division.Retreating, "with no player every side's divisions decide for themselves");
    }

    private static void TestTorpedoEvasion()
    {
        var tube = new TorpedoTubeSpec("t", 0f, 0f, 0f, 180f, 1, 1f, 100000f);
        (BattleSimulation Sim, BattleShip Lead, BattleShip Second, BattleShip Enemy) Setup()
        {
            var armed = new[] { BattleGun("g", Gun("g", 2f), 0f, 0f, 180f) };
            var sim = new BattleSimulation(RulesWith(("torpedo_evade_range", "800")), 3ul) { PlayerSide = 0 };
            var lead = sim.AddShip(SmokeShip("L", 0, false) with { Type = ShipType("dd"), Guns = armed }, 0f, 0f, 0f, 0f);
            var second = sim.AddShip(SmokeShip("S", 0, false) with { Type = ShipType("dd"), Guns = armed }, 0f, -400f, 0f, 0f);
            // The evading ship barely moves, so where it turns to can be checked against where it is.
            var enemy = sim.AddShip(SmokeShip("E", 1, false) with { Type = ShipType("dd"), Guns = armed, MaxSpeedKnots = 0.01f }, 0f, 30000f, 0f, 0f);
            foreach (var ship in sim.Ships) ship.HoldFire = true;
            return (sim, lead, second, enemy);
        }
        TorpedoInWater Aimed(BattleShip from, float x, float z, BattleShip at) => new()
        {
            From = from, Tube = tube, SpeedMps = 0.01f, LaunchedAt = 0f, X = x, Z = z, TimeLeft = 10000f,
            Heading = Angles.Wrap360(Angles.Bearing(at.X - x, at.Z - z)), TargetHeading = Angles.Wrap360(Angles.Bearing(at.X - x, at.Z - z)),
        };
        void Run(BattleSimulation sim) { for (int i = 0; i < 8; i++) sim.NextTick(); }

        // A torpedo on the computer's ship's starboard bow: it turns 85 degrees to port, the evade range out.
        var (sim, lead, second, enemy) = Setup();
        Assert(lead.Division == second.Division && sim.SetAvoidTorpedoes(lead.Division, false), "fixture: two ships in one division");
        sim.PlaceTorpedo(Aimed(lead, enemy.X + 400f, enemy.Z + 300f, enemy));
        Run(sim);
        Assert(enemy.EvadeTo is { } toPort, "the computer's ship evades");
        var (px, pz) = Angles.Forward(enemy.Heading - 85f);
        Assert(Math.Abs(enemy.EvadeTo!.Value.X - (enemy.X + px * 800f)) < 2f, "to port (x)");
        Assert(Math.Abs(enemy.EvadeTo!.Value.Z - (enemy.Z + pz * 800f)) < 2f, "to port (z)");
        Close(Angles.Delta(enemy.OrderedHeading - Angles.Bearing(enemy.EvadeTo!.Value.X - enemy.X, enemy.EvadeTo!.Value.Z - enemy.Z)), 0.0, 1.0,
            "and steers for it");

        // On the port bow it turns to starboard; a torpedo running away, or out of range, is ignored.
        (sim, lead, second, enemy) = Setup();
        sim.PlaceTorpedo(Aimed(lead, enemy.X - 400f, enemy.Z + 300f, enemy));
        Run(sim);
        var (sx, sz) = Angles.Forward(enemy.Heading + 85f);
        Assert(Math.Abs(enemy.EvadeTo!.Value.X - (enemy.X + sx * 800f)) < 2f, "to starboard");
        (sim, lead, second, enemy) = Setup();
        var away = Aimed(lead, enemy.X + 400f, enemy.Z + 300f, enemy);
        away.Heading = Angles.Wrap360(away.Heading + 180f);
        sim.PlaceTorpedo(away);
        sim.PlaceTorpedo(Aimed(lead, enemy.X + 900f, enemy.Z, enemy));
        Run(sim);
        Assert(enemy.EvadeTo is null, "a torpedo running away or beyond the evade range is ignored");

        // The player's ships evade only in a division avoiding torpedoes, and never its leader.
        (sim, lead, second, enemy) = Setup();
        sim.PlaceTorpedo(Aimed(enemy, second.X + 400f, second.Z + 300f, second));
        sim.PlaceTorpedo(Aimed(enemy, lead.X + 400f, lead.Z + 300f, lead));
        Run(sim);
        Assert(second.EvadeTo is null && lead.EvadeTo is null, "the player's ships hold on by default");
        Assert(sim.SetAvoidTorpedoes(second.Division, true), "a division of two can avoid torpedoes");
        Run(sim);
        Assert(second.EvadeTo is not null && lead.EvadeTo is null, "then the follower evades, not the leader");
        // Its evasion stops at once when the order is lifted or the ship comes to lead; a sunk ship keeps none.
        Assert(sim.SetAvoidTorpedoes(second.Division, false), "the order can be lifted");
        sim.NextTick();
        Assert(second.EvadeTo is not null && Math.Abs(Angles.Delta(second.OrderedHeading -
            Angles.Bearing(second.EvadeTo!.Value.X - second.X, second.EvadeTo!.Value.Z - second.Z))) > 1f,
            "a lifted order stops the turn before the next look");
        sim.SetAvoidTorpedoes(second.Division, true);
        Run(sim);
        lead.SinkReason = "structure";
        sim.NextTick();
        Assert(second.Division.Leader == second && Math.Abs(Angles.Delta(second.OrderedHeading -
            Angles.Bearing(second.EvadeTo?.X ?? second.X + 1f - second.X, (second.EvadeTo?.Z ?? second.Z) - second.Z))) > 1f,
            "a follower that comes to lead stops evading");
        var lone = sim.AddShip(SmokeShip("C", 0, false) with { Type = ShipType("cl") }, 5000f, 0f, 0f, 0f);
        Assert(!sim.SetAvoidTorpedoes(lone.Division, true), "a division of one cannot");
    }

    private static void TestDivisionFollow()
    {
        var sim = new BattleSimulation(RulesWith(("initial_follow", "100"), ("follow_range", "300")), 5ul) { AutoOrders = false };
        var flag = sim.AddShip(SmokeShip("Flag", 0, false) with { Type = ShipType("bb"), IsFlagship = true }, 0f, 0f, 90f, 0f);
        var last = sim.AddShip(SmokeShip("Bb", 0, false) with { Type = ShipType("bb") }, -800f, 0f, 90f, 0f);
        var dd = sim.AddShip(SmokeShip("D", 0, false) with { Type = ShipType("dd") }, 0f, 3000f, 0f, 0f);
        var cl = sim.AddShip(SmokeShip("C", 0, false) with { Type = ShipType("cl") }, 0f, -3000f, 0f, 0f);
        sim.AddShip(SmokeShip("X", 1, false), 0f, 60000f, 0f, 0f);
        Assert(flag.Division == last.Division && flag.Division.Ahead(last) == flag, "fixture: the flagship leads a column of two");
        sim.NextTick();
        foreach (var ship in new[] { dd, cl })
        {
            var division = ship.Division;
            Assert(division.FollowTarget == last && division.Guards is null, "it follows the last ship of the flagship's division");
            Assert(division.FollowAngle is { } angle && BattleSimulation.FollowAngles.Contains(angle), "it holds one of the five bearings");
            float distance = 300f * (0.45f + 1.05f * (ship.Id * 79 % 101) / 100f);
            var (bx, bz) = Angles.Forward(last.Heading + division.FollowAngle!.Value);
            Assert(Math.Abs(ship.X - (last.X - bx * distance)) < 0.01f, "it starts that far astern on its bearing (x)");
            Assert(Math.Abs(ship.Z - (last.Z - bz * distance)) < 0.01f, "it starts that far astern on its bearing (z)");
            Assert(Math.Abs(Angles.Delta(ship.Heading - flag.Heading)) <= 6f, "it starts on about the flagship's course");
        }
        Assert(dd.Division.FollowAngle != cl.Division.FollowAngle, "two divisions following one ship take different bearings");
        var pairDd = sim.AddShip(SmokeShip("D2", 0, false) with { Type = ShipType("dd") }, 0f, 3000f, 0f, 0f);
        Assert((pairDd.Division == dd.Division || sim.Join(pairDd, dd.Division)) && sim.SplitOff(pairDd) is { FollowTarget: var passed } && passed == last,
            "a ship split off a following division follows too");
        Assert(!sim.FollowShip(flag.Division, dd), "a division never follows one that follows it");
        ulong before = sim.Checksum();
        var station = sim.FollowStation(dd.Division, _ => 4)!.Value;
        Assert(station.Guide == last && sim.Checksum() != before, "the bearing taken is part of the checksum");

        // Once the other bearings are held, a leader falls back on the spare pair.
        var crowd = new BattleSimulation(RulesWith(("initial_follow", "0"), ("initial_screen", "0"), ("initial_scout", "0")), 3ul) { AutoOrders = false };
        var guide = crowd.AddShip(SmokeShip("G", 0, false) with { Type = ShipType("bb") }, 0f, 0f, 0f, 0f);
        var followers = new[] { "dd", "cl", "ca", "tb", "kk", "ss" }.Select((t, i) =>
            crowd.AddShip(SmokeShip($"F{i}", 0, false) with { Type = ShipType(t) }, 2000f * (i + 1), 0f, 0f, 0f).Division).ToArray();
        foreach (var division in followers)
        {
            Assert(crowd.FollowShip(division, guide), "fixture: every division follows the one ship");
            crowd.FollowStation(division, _ => 0);
        }
        Assert(followers.Take(5).Select(d => d.FollowAngle!.Value).SequenceEqual(BattleSimulation.FollowAngles), "each takes the first free bearing");
        Assert(followers[5].FollowAngle == -45f, "the sixth falls back on the spare pair");

        // A screen order ends the follow order, and a sunk ship is followed no more.
        crowd.Guard(followers[0], guide.Division);
        Assert(followers[0].FollowTarget is null && followers[0].FollowAngle is null && followers[0].Guards == guide.Division, "screening ends following");
        Assert(crowd.FollowShip(followers[0], guide) && followers[0].Guards is null, "following ends screening");
        guide.SinkReason = "structure";
        crowd.NextTick();
        Assert(followers.All(d => d.FollowTarget is null), "nobody follows a sunk ship");
        Assert(!crowd.FollowShip(followers[0], guide), "nor can be ordered to");

        // A join that brings the followed ship into the follower, or into a division following it, ends the order.
        var loop = new BattleSimulation(RulesWith(("initial_follow", "0"), ("initial_screen", "0"), ("initial_scout", "0")), 3ul) { AutoOrders = false };
        var a = loop.AddShip(SmokeShip("A", 0, false) with { Type = ShipType("dd") }, 0f, 0f, 0f, 0f);
        var b = loop.AddShip(SmokeShip("B", 0, false) with { Type = ShipType("cl") }, 3000f, 0f, 0f, 0f);
        var c = loop.AddShip(SmokeShip("C", 0, false) with { Type = ShipType("ca") }, 6000f, 0f, 0f, 0f);
        loop.AddShip(SmokeShip("X", 1, false), 0f, 60000f, 0f, 0f);
        Assert(loop.FollowShip(a.Division, b) && loop.Join(b, a.Division) && a.Division.FollowTarget is null, "a division never follows its own ship");
        var aDivision = a.Division;
        var bDivision = loop.SplitOff(b)!;
        Assert(bDivision is not null && loop.FollowShip(c.Division, a) && loop.FollowShip(bDivision, c),
            "fixture: c follows a, and b's division follows c");
        Assert(loop.Join(a, bDivision) && new[] { c.Division, bDivision }.Count(d => d.FollowTarget is not null) == 1,
            "a loop made by a join is broken at once");

        // Under automatic orders a following leader keeps taking the bearing nearest to it.
        var auto = new BattleSimulation(RulesWith(("initial_follow", "100")), 5ul);
        var autoGuns = new[] { BattleGun("g", Gun("g", 2f), 0f, 0f, 180f) };
        auto.AddShip(SmokeShip("Flag", 0, false) with { Type = ShipType("bb"), IsFlagship = true, Guns = autoGuns }, 0f, 0f, 90f, 0f);
        var autoDd = auto.AddShip(SmokeShip("D", 0, false) with { Type = ShipType("dd"), Guns = autoGuns }, 0f, 3000f, 0f, 0f);
        auto.AddShip(SmokeShip("X", 1, false) with { Guns = autoGuns }, 0f, 60000f, 0f, 0f);
        foreach (var ship in auto.Ships) ship.HoldFire = true;
        auto.NextTick();
        float placed = autoDd.Division.FollowAngle!.Value;
        auto.FollowStation(autoDd.Division, places => places.Select((p, i) => (p, i)).First(x => x.p.Angle != placed).i);
        Assert(autoDd.Division.FollowAngle != placed, "fixture: another bearing is taken");
        auto.NextTick();
        Assert(autoDd.Division.FollowAngle == placed, "the leader goes back to the bearing nearest to it");

        // A replay makes the same random draws at the start, so later divisions get the same orders.
        BattleSimulation Orders(bool replay)
        {
            var o = new BattleSimulation(RulesWith(("initial_follow", "50")), 3ul) { AutoOrders = false };
            o.AddShip(SmokeShip("Flag", 0, false) with { Type = ShipType("bb"), IsFlagship = true }, 0f, 0f, 0f, 0f);
            foreach (var (t, i) in new[] { "dd", "cl", "ca", "tb", "kk", "ss" }.Select((t, i) => (t, i)))
                o.AddShip(SmokeShip($"L{i}", 0, false) with { Type = ShipType(t) }, 2000f * (i + 1), 0f, 0f, 0f);
            o.AddShip(SmokeShip("X", 1, false), 0f, 60000f, 0f, 0f);
            if (replay) o.NextTick(recordedMotion: (_, _) => { });
            else o.NextTick();
            return o;
        }
        string Summary(BattleSimulation o) => string.Join(";", o.Divisions.Select(d =>
            $"{d.FollowTarget?.Id}/{d.FollowAngle}/{d.Guards?.Id}/{d.Scouting}/{d.GuardSlot}/{d.GuardOffset}"));
        var live = Orders(false);
        Assert(live.Divisions.Any(d => d.FollowTarget is not null) && live.Divisions.Any(d => d.Guards is not null),
            "fixture: some divisions follow and some guard");
        Assert(Summary(live) == Summary(Orders(true)), "replayed starts give the same orders");
    }

    private static void TestGuardsCloseOnEnemy()
    {
        BattleSimulation Setup(float enemyZ, int? playerSide)
        {
            var sim = new BattleSimulation(RulesWith(("initial_follow", "0"), ("initial_screen", "100"), ("screen_range", "1500"),
                ("screen_range_away", "14000")), 5ul) { AutoOrders = false, PlayerSide = playerSide };
            var armed = new[] { BattleGun("g", Gun("g", 2f), 0f, 0f, 180f) };
            sim.AddShip(SmokeShip("Flag", 0, false) with { Type = ShipType("bb"), IsFlagship = true, Guns = armed, SpottingMeters = 30000f }, 0f, 0f, 0f, 0f);
            sim.AddShip(SmokeShip("D", 0, false) with { Type = ShipType("dd") with { OptimalEnemyDistance = 1f }, Guns = armed, SpottingMeters = 30000f }, 500f, 0f, 0f, 0f);
            sim.AddShip(SmokeShip("E", 1, false) with { Guns = armed, SpottingMeters = 30000f }, 0f, enemyZ, 90f, 0f);
            foreach (var ship in sim.Ships) ship.HoldFire = true;
            sim.NextTick();
            return sim;
        }
        float Shift(BattleSimulation sim, out BattleDivision guard)
        {
            guard = sim.Ships[1].Division;
            var near = sim.GuardStation(guard)!.Value;
            var target = guard.GuardTarget;
            guard.GuardTarget = null;
            var plain = sim.GuardStation(guard)!.Value;
            guard.GuardTarget = target;
            float mx = near.X - plain.X, mz = near.Z - plain.Z;
            if (target is not null && (mx != 0f || mz != 0f))
            {
                // Toward a point 750 m ahead of the enemy, which heads east.
                float tx = target.X + 750f - plain.X, tz = target.Z - plain.Z;
                float cos = (mx * tx + mz * tz) / (MathF.Sqrt(mx * mx + mz * mz) * MathF.Sqrt(tx * tx + tz * tz));
                Assert(cos > 0.9999f, $"the station moves toward the point ahead of the enemy (cos {cos})");
            }
            return MathF.Sqrt(mx * mx + mz * mz);
        }

        var ai = Setup(9000f, null);
        float reach = BattleSimulation.AverageWeaponRange(ai.Ships[1]);
        Assert(reach > 0f, "fixture: the screen has a weapon reach");
        float aiShift = Shift(ai, out var aiGuard);
        Assert(aiGuard.GuardTarget == ai.Ships[2], "the screen picks the enemy in sight");
        Close(aiShift, 0.7 * reach, 1e-3, "the computer's screen moves seven tenths of its reach toward it");
        var player = Setup(9000f, 0);
        Close(Shift(player, out _), 0.1 * reach, 1e-3, "the player's only a tenth");

        var far = Setup(70000f, null);
        far.Ships[2].Spotted = true;
        far.Ships[1].Division.GuardTargetCheckAt = 0f;
        far.UpdateGuardTarget(far.Ships[1].Division, far.Ships[1]);
        Assert(far.Ships[1].Division.GuardTarget is null, "an enemy in sight but beyond the search radius is not picked");
        far.Ships[1].Division.GuardTarget = far.Ships[2];
        Assert(Shift(far, out _) == 0f, "and one beyond the away range leaves the station alone");
        ai.Guard(aiGuard, null);
        Assert(aiGuard.GuardTarget is null, "a released guard forgets its enemy");
    }

    private static void TestDivisionSplitJoin()
    {
        var sim = new BattleSimulation(Rules(), 2ul) { AutoOrders = false };
        var ships = Enumerable.Range(0, 3).Select(i => sim.AddShip(SmokeShip($"S{i}", 0, true) with { Type = ShipType("dd") with { CanLaySmoke = true } }, i * 300f, 0f, 0f, 0f)).ToArray();
        var heavy = sim.AddShip(SmokeShip("H", 0, false) with { Type = ShipType("bb") }, 0f, -2000f, 0f, 0f);
        var foe = sim.AddShip(SmokeShip("F", 1, false), 0f, 60000f, 0f, 0f);
        var first = ships[0].Division;
        Assert(ships.All(s => s.Division == first), "fixture: one division of three");
        first.Formation = DivisionFormation.Line;
        first.Spread = DivisionSpread.Far;
        Assert(sim.LaySmoke(first) && sim.IsLayingSmoke(ships[1]), "fixture: the division makes smoke");
        ulong before = sim.Checksum();

        var split = sim.SplitOff(ships[1]);
        Assert(split is not null && ships[1].Division == split && split.Ships.SequenceEqual(new[] { ships[1] }) &&
            first.Ships.SequenceEqual(new[] { ships[0], ships[2] }), "the ship leaves for a division of its own");
        Assert(split!.Formation == DivisionFormation.Column && split.Spread == DivisionSpread.Normal && split.Side == 0,
            "the new division starts in column at normal spread");
        Assert(sim.IsLayingSmoke(ships[1]) && sim.IsLayingSmoke(ships[2]) && sim.SmokeEndsAt(split) == sim.SmokeEndsAt(first),
            "it keeps making the smoke screen it shares with its old division");
        Assert(first.Ahead(ships[2]) == ships[0] && split.Ahead(ships[1]) is null, "it leads itself, and the column closes up");
        Assert(sim.Checksum() != before, "the checksum sees the split");
        Assert(sim.SplitOff(ships[1]) is null, "a ship alone cannot split again");

        Assert(sim.Join(ships[1], heavy.Division) && heavy.Division.Ships.SequenceEqual(new[] { heavy, ships[1] }) &&
            heavy.Division.Ahead(ships[1]) == heavy, "a ship joins the end of any division of its side");
        Assert(split.Leader is null, "the division it left is empty");
        Assert(!sim.Join(ships[1], heavy.Division) && !sim.Join(ships[1], foe.Division) && !sim.Join(ships[1], split),
            "not its own division, the enemy's, or an empty one");

        var late = sim.AddShip(SmokeShip("Late", 0, true) with { Type = ShipType("dd") }, 0f, 500f, 0f, 0f);
        Assert(late.Division != split, "a ship added later never joins an emptied split division");

        // The last smoke maker leaving ends its division's screen at once.
        var lone = sim.SplitOff(ships[2])!;
        Assert(lone is not null, "fixture: the smoke maker splits off");
        var smoker = new BattleSimulation(Rules(), 4ul) { AutoOrders = false };
        var dd = smoker.AddShip(SmokeShip("D", 0, true) with { Type = ShipType("dd") with { CanLaySmoke = true } }, 0f, 0f, 0f, 0f);
        var bb = smoker.AddShip(SmokeShip("B", 0, false) with { Type = ShipType("bb") }, 0f, -1000f, 0f, 0f);
        smoker.AddShip(SmokeShip("Z", 1, false), 0f, 60000f, 0f, 0f);
        var screen = dd.Division;
        Assert(smoker.LaySmoke(screen) && smoker.Join(dd, bb.Division), "fixture: a smoking destroyer joins the battleship");
        smoker.NextTick();
        Assert(float.IsNaN(smoker.SmokeEndsAt(screen)) && !smoker.IsLayingSmoke(dd), "its old division's screen ends with it gone");

        // Splitting off one ship or the other leaves different checksums.
        ulong Hash(int which)
        {
            var twin = new BattleSimulation(Rules(), 6ul) { AutoOrders = false };
            var a = twin.AddShip(SmokeShip("A", 0, false) with { Type = ShipType("dd") }, 0f, 0f, 0f, 0f);
            var b = twin.AddShip(SmokeShip("B", 0, false) with { Type = ShipType("bb") }, 0f, -500f, 0f, 0f);
            twin.Join(a, b.Division);
            var moved = which == 0 ? a : b;
            twin.SplitOff(moved);
            twin.Join(moved, (which == 0 ? b : a).Division);
            return twin.Checksum();
        }
        Assert(Hash(0) != Hash(1), "different split histories leave different checksums");

        // A guard that loses its last ship by a transfer gives up its slot.
        var flagSim = new BattleSimulation(RulesWith(("initial_follow", "0"), ("initial_screen", "100")), 5ul) { AutoOrders = false };
        var flag = flagSim.AddShip(SmokeShip("Flag", 0, false) with { Type = ShipType("bb"), IsFlagship = true }, 0f, 0f, 0f, 0f);
        var escort = flagSim.AddShip(SmokeShip("E", 0, false) with { Type = ShipType("dd") }, 500f, 0f, 0f, 0f);
        flagSim.AddShip(SmokeShip("X", 1, false), 0f, 60000f, 0f, 0f);
        flagSim.NextTick();
        var guard = escort.Division;
        Assert(guard.Guards == flag.Division, "fixture: the escort screens");
        Assert(flagSim.Join(escort, flag.Division) && guard.Guards is null && flag.Division.TakenGuardSlots.Count == 0,
            "an emptied guard frees its slot");

        // A ship split off a screen screens too, from the next free slot.
        var pairSim = new BattleSimulation(RulesWith(("initial_follow", "0"), ("initial_screen", "100")), 5ul) { AutoOrders = false };
        var pairFlag = pairSim.AddShip(SmokeShip("Flag", 0, false) with { Type = ShipType("bb"), IsFlagship = true }, 0f, 0f, 0f, 0f);
        var pair = Enumerable.Range(0, 2).Select(i => pairSim.AddShip(SmokeShip($"P{i}", 0, false) with { Type = ShipType("dd") }, 500f + i * 300f, 0f, 0f, 0f)).ToArray();
        pairSim.AddShip(SmokeShip("X", 1, false), 0f, 60000f, 0f, 0f);
        pairSim.NextTick();
        Assert(pair[0].Division == pair[1].Division && pair[0].Division.Guards == pairFlag.Division, "fixture: a screen of two");
        var alone = pairSim.SplitOff(pair[1])!;
        Assert(alone.Guards == pairFlag.Division && !alone.Scouting && alone.GuardSlot == 1, "the split ship screens from the next slot");

        // A ship split off a scout scouts too; emptying the original frees only its slot.
        var scoutSim = new BattleSimulation(RulesWith(("initial_follow", "0"), ("initial_screen", "0"), ("initial_scout", "100")), 5ul) { AutoOrders = false };
        var scoutFlag = scoutSim.AddShip(SmokeShip("Flag", 0, false) with { Type = ShipType("bb"), IsFlagship = true }, 0f, 0f, 0f, 0f);
        var scouts = Enumerable.Range(0, 2).Select(i => scoutSim.AddShip(SmokeShip($"Q{i}", 0, false) with { Type = ShipType("dd") }, 500f + i * 300f, 0f, 0f, 0f)).ToArray();
        scoutSim.AddShip(SmokeShip("X", 1, false), 0f, 60000f, 0f, 0f);
        scoutSim.NextTick();
        var scoutDivision = scouts[0].Division;
        Assert(scoutDivision == scouts[1].Division && scoutDivision.Scouting && scoutDivision.GuardSlot == 0, "fixture: a scout of two");
        var scoutAlone = scoutSim.SplitOff(scouts[1])!;
        Assert(scoutAlone.Guards == scoutFlag.Division && scoutAlone.Scouting && scoutAlone.GuardSlot == 1, "the split ship scouts from the next slot");
        Assert(scoutSim.Join(scouts[0], scoutFlag.Division) && scoutDivision.Guards is null &&
            scoutFlag.Division.TakenGuardSlots.SequenceEqual(new[] { 1 }), "emptying the original frees slot 0 and keeps slot 1");

        // The split division shares the smoke cooldown and its leader's cooldown technology.
        var coolSim = new BattleSimulation(RulesWith(("smoke_duration", "1"), ("smoke_cooldown", "100")), 7ul) { AutoOrders = false };
        var cool = Enumerable.Range(0, 3).Select(i => coolSim.AddShip(SmokeShip($"C{i}", 0, true) with
            { Type = ShipType("dd") with { CanLaySmoke = true }, SmokeCooldownMod = i == 0 ? 2f : 1f }, i * 300f, 0f, 0f, 0f)).ToArray();
        coolSim.AddShip(SmokeShip("X", 1, false), 0f, 60000f, 0f, 0f);
        var coolFirst = cool[0].Division;
        Assert(cool.All(c => c.Division == coolFirst) && coolSim.LaySmoke(coolFirst), "fixture: three smoke makers lay smoke");
        var early = coolSim.SplitOff(cool[1])!;
        Assert(early.SmokeCooldownMod == 2f, "a ship split off mid-screen keeps the leader's cooldown technology");
        float screenEnds = coolFirst.SmokeEndsAt;
        for (int i = 0; i < 1000 && (coolFirst.SmokeActive || early.SmokeActive); i++) coolSim.NextTick();
        Assert(coolFirst.SmokeCoolingDown && early.SmokeCoolingDown && early.SmokeCooldownEndsAt == coolFirst.SmokeCooldownEndsAt,
            "both screens cool down together");
        Assert(coolFirst.SmokeCooldownEndsAt >= screenEnds + 200f && coolFirst.SmokeCooldownEndsAt < screenEnds + 201f,
            "the cooldown lasts twice as long");
        var late2 = coolSim.SplitOff(cool[2])!;
        Assert(late2.SmokeCoolingDown && late2.SmokeCooldownEndsAt == coolFirst.SmokeCooldownEndsAt && !coolSim.CanLaySmoke(late2),
            "a ship split off during the cooldown cannot lay smoke until it ends");
    }

    private static void TestDivisionSmoke()
    {
        var sim = new BattleSimulation(RulesWith(("smoke_duration", "10")), 1ul) { AutoOrders = false };
        var ships = Enumerable.Range(0, 8).Select(i => sim.AddShip(SmokeShip($"D{i}", 0, true) with { SmokeDurationMod = i == 0 ? 2f : 1f }, i * 300f, 0f, 0f, 0f)).ToArray();
        var first = ships[0].Division;
        var next = sim.Divisions.First(d => d != first && d.Side == 0);
        Assert(sim.LaySmoke(first), "a division lays smoke on order");
        Assert(!sim.CanLaySmoke(first) && sim.CanLaySmoke(next) && sim.CanLaySmoke(0), "another division of the side can still lay smoke");
        Assert(ships.All(s => sim.IsLayingSmoke(s) == (s.Division == first)), "only the ordered division's ships make smoke");
        Close(sim.SmokeEndsAt(first), 20.0, msg: "the leader's technology sets the duration");
        Assert(float.IsNaN(sim.SmokeEndsAt(next)), "the other division has no screen");
        Assert(sim.LaySmoke(0), "the side order lays smoke in every division that can");
        Close(sim.SmokeEndsAt(next), 10.0, msg: "the second division's leader has no technology bonus");
        Close(sim.SmokeEndsAt(0), 20.0, msg: "the side's smoke lasts until its last screen clears");
        Assert(!sim.CanLaySmoke(0) && !sim.LaySmoke(0), "no division of the side can lay smoke again while it lasts");
        var foreign = new BattleSimulation(Rules(), 1ul).AddShip(SmokeShip("X", 0, true), 0f, 0f, 0f, 0f).Division;
        Assert(!sim.CanLaySmoke(foreign) && !sim.LaySmoke(foreign), "a division from another battle is ignored");
        var otherBattle = new BattleSimulation(RulesWith(("smoke_duration", "10")), 1ul);
        var foreignShip = otherBattle.AddShip(SmokeShip("Y", 0, true), 0f, 0f, 0f, 0f);
        Assert(otherBattle.LaySmoke(0), "fixture: the other battle lays smoke");
        Assert(!sim.IsLayingSmoke(foreignShip) && float.IsNaN(sim.SmokeEndsAt(foreignShip.Division)), "another battle's screen is not reported");
    }

    private static void TestDivisionAiSmoke()
    {
        var sim = new BattleSimulation(RulesWith(("smoke_duration", "1000")), 9ul);
        var armed = new[] { BattleGun("g", Gun("g", 2f), 0f, 0f, 180f) };
        // A battleship in sight of the enemy, and far away a destroyer division that sees nothing.
        var engaged = sim.AddShip(SmokeShip("B", 1, false) with { Guns = armed }, 0f, 0f, 0f, 0f);
        var distant = sim.AddShip(SmokeShip("D", 1, true) with { Type = ShipType("dd") with { CanLaySmoke = true }, Guns = armed, VisibilityMeters = 500f, SpottingMeters = 8000f }, 200000f, 0f, 0f, 0f);
        var foe = sim.AddShip(SmokeShip("F", 0, false) with { Guns = armed }, 0f, 3000f, 180f, 0f);
        sim.PlayerSide = 0;
        foreach (var x in sim.Ships) { x.HoldFire = true; x.ManualHelm = true; }
        while (sim.Time < 1200f) sim.NextTick();
        Assert(engaged.Spotted && foe.Spotted, "fixture: the engaged ships see each other");
        Assert(!sim.IsLayingSmoke(distant), "a division with no enemy in its own sight lays no smoke");
        Assert(sim.CanLaySmoke(distant.Division), "fixture: it still could");
        // Brought where it sees the enemy but stays hidden itself, the destroyer division lays smoke because its side is seen.
        distant.X = 0f; distant.Z = -2000f;
        while (sim.Time < 2400f && !sim.IsLayingSmoke(distant)) sim.NextTick();
        Assert(!distant.Spotted && engaged.Spotted, "fixture: the destroyer is hidden and the battleship is seen");
        Assert(sim.IsLayingSmoke(distant), "a division that sees the enemy while its side is seen lays smoke");
    }

    private static void TestFollowerClosesSideways()
    {
        var sim = new BattleSimulation(Rules(), 4ul);
        var armed = new[] { BattleGun("g", Gun("g", 2f), 0f, 0f, 180f) };
        var leader = sim.AddShip(SmokeShip("L", 0, false) with { Guns = armed }, 0f, 0f, 0f, 0f);
        float gap = BattleDivision.FollowingDistance(leader, leader, sim.Rules);
        // Abeam of its station and well beyond a turning circle (7 lengths of 200 m).
        var follower = sim.AddShip(SmokeShip("M", 0, false) with { Guns = armed }, 3000f, -gap, 0f, 0f);
        sim.AddShip(SmokeShip("F", 1, false) with { Guns = armed }, 0f, 90000f, 180f, 0f);
        foreach (var x in sim.Ships) x.HoldFire = true;
        leader.ManualHelm = true;
        leader.OrderedSpeedKnots = 0f;
        float near = BattleSimulation.StoppedStationLengths * 200f + 1f;
        float Off() => MathF.Sqrt(follower.X * follower.X + (follower.Z + gap) * (follower.Z + gap));
        while (sim.Time < 900f) sim.NextTick();
        Assert(Off() < near, $"the follower closes on its station behind a stopped leader ({Off():0} m off)");
        while (sim.Time < 2400f) { sim.NextTick(); Assert(Off() < near, $"the follower stays near its station ({Off():0} m off at {sim.Time:0} s)"); }
        Assert(follower.SpeedKnots < 0.5f, "and stops there rather than circling");

        // With no turning technology or stats a ship turns about a third as fast; it still closes, given longer.
        var plain = new BattleSimulation(Rules(), 4ul);
        var plainLeader = plain.AddShip(SmokeShip("L", 0, false) with { Guns = armed, TurningMod = 1f }, 0f, 0f, 0f, 0f);
        var plainFollower = plain.AddShip(SmokeShip("M", 0, false) with { Guns = armed, TurningMod = 1f }, 3000f, -gap, 0f, 0f);
        plain.AddShip(SmokeShip("F", 1, false) with { Guns = armed, TurningMod = 1f }, 0f, 90000f, 180f, 0f);
        foreach (var x in plain.Ships) x.HoldFire = true;
        plainLeader.ManualHelm = true;
        plainLeader.OrderedSpeedKnots = 0f;
        while (plain.Time < 2400f) plain.NextTick();
        float plainOff = MathF.Sqrt(plainFollower.X * plainFollower.X + (plainFollower.Z + gap) * (plainFollower.Z + gap));
        Assert(plainOff < near, $"a follower with neutral turning closes on its station within forty minutes ({plainOff:0} m off)");

        // Starting well ahead of its station, it turns back to it.
        var ahead = new BattleSimulation(Rules(), 4ul);
        var stoppedLeader = ahead.AddShip(SmokeShip("L", 0, false) with { Guns = armed }, 0f, 0f, 0f, 0f);
        var forward = ahead.AddShip(SmokeShip("M", 0, false) with { Guns = armed }, 30f, 3000f, 0f, 0f);
        ahead.AddShip(SmokeShip("F", 1, false) with { Guns = armed }, 0f, 90000f, 180f, 0f);
        foreach (var x in ahead.Ships) x.HoldFire = true;
        stoppedLeader.ManualHelm = true;
        stoppedLeader.OrderedSpeedKnots = 0f;
        while (ahead.Time < 1800f) ahead.NextTick();
        float back = MathF.Sqrt(forward.X * forward.X + (forward.Z + gap) * (forward.Z + gap));
        Assert(back < near, $"a follower ahead of a stopped leader returns to its station ({back:0} m off)");
    }

    private static void TestSmokeScreenLifetime()
    {
        var sim = new BattleSimulation(RulesWith(("smoke_duration", "10"), ("smoke_cooldown", "5")), 1ul) { AutoOrders = false };
        // Armed ships holding fire keep the battle from ending.
        var armed = new[] { BattleGun("g", Gun("g", 2f), 0f, 0f, 180f) };
        var layer = sim.AddShip(SmokeShip("A", 0, true) with { SmokeDurationMod = 2f, SmokeCooldownMod = 0.6f, Guns = armed }, 0f, 0f, 0f, 10f);
        var plain = sim.AddShip(SmokeShip("B", 0, false), 500f, 0f, 0f, 0f);
        sim.AddShip(SmokeShip("C", 1, true) with { Guns = armed }, 0f, 30000f, 0f, 0f);
        layer.HoldFire = true; sim.Ships[2].HoldFire = true;
        Assert(sim.CanLaySmoke(0), "a side with a smoke-capable ship can lay smoke");
        var bare = new BattleSimulation(Rules(), 1ul);
        bare.AddShip(SmokeShip("D", 0, false), 0f, 0f, 0f, 0f);
        Assert(!bare.CanLaySmoke(0) && !bare.LaySmoke(0), "a side with no smoke-capable hull cannot lay smoke");

        Assert(sim.SmokePoints.Count == 0, "no smoke before it is laid");
        Assert(sim.LaySmoke(0), "smoke is laid on order");
        Assert(!sim.CanLaySmoke(0) && !sim.LaySmoke(0), "smoke cannot be laid again while it lasts");
        Assert(sim.CanLaySmoke(1), "each side has its own smoke");
        Assert(sim.SmokePoints.Count == 1, "only smoke-capable ships make smoke");
        Assert(sim.IsLayingSmoke(layer) && !sim.IsLayingSmoke(plain), "the smoke-capable ship is the one laying smoke");
        Assert(!sim.CanLaySmoke(7) && !sim.LaySmoke(7) && float.IsNaN(sim.SmokeEndsAt(7)), "a side with no ships cannot lay smoke");
        Close(sim.SmokeEndsAt(0), 20.0, msg: "duration is the parameter times the layer's technology multiplier");
        float startZ = layer.Z;
        for (int i = 0; i < 8; i++) sim.NextTick();
        Assert(layer.Z > startZ + 1f, "fixture ship must move");
        Close(sim.SmokePoints[0].Z, layer.Z, msg: "smoke moves with the ship that lays it");
        while (sim.Time < 20f - BattleSimulation.TickSeconds - 1e-3f) { sim.NextTick(); Assert(sim.SmokePoints.Count == 1, "smoke lasts its duration"); }
        sim.NextTick();
        Assert(sim.SmokePoints.Count == 0, "smoke clears when its time is up");
        Assert(!sim.CanLaySmoke(0), "the side cools down after smoke clears");
        // The cooldown is the parameter times the laying leader's technology multiplier: 5 s * 0.6.
        while (sim.Time < 23f - BattleSimulation.TickSeconds - 1e-3f) { sim.NextTick(); Assert(!sim.CanLaySmoke(0), "still cooling down"); }
        while (sim.Time < 23f + 1e-3f) sim.NextTick();
        Assert(sim.CanLaySmoke(0), "smoke can be laid again after the shortened cooldown");

        var sunk = new BattleSimulation(Rules(), 1ul) { AutoOrders = false };
        var s = sunk.AddShip(SmokeShip("E", 0, true), 0f, 0f, 0f, 0f);
        sunk.AddShip(SmokeShip("F", 0, true), 100f, 0f, 0f, 0f);
        sunk.LaySmoke(0);
        s.SinkReason = "structure";
        Assert(sunk.SmokePoints.Count == 1, "a sunk ship makes no smoke");

        // The leader's cooldown multiplier still applies after it sinks.
        var led = new BattleSimulation(RulesWith(("smoke_duration", "2"), ("smoke_cooldown", "10")), 1ul) { AutoOrders = false };
        var leader = led.AddShip(SmokeShip("L", 0, true) with { SmokeCooldownMod = 0.5f, Guns = armed }, 0f, 0f, 0f, 0f);
        var follower = led.AddShip(SmokeShip("M", 0, true) with { Guns = armed }, 100f, 0f, 0f, 0f);
        var foe = led.AddShip(SmokeShip("N", 1, true) with { Guns = armed }, 0f, 30000f, 0f, 0f);
        leader.HoldFire = follower.HoldFire = foe.HoldFire = true;
        led.LaySmoke(0);
        leader.SinkReason = "structure";
        while (led.Time < 2f + 5f - BattleSimulation.TickSeconds - 1e-3f) led.NextTick();
        Assert(!led.CanLaySmoke(0), "still cooling down just before the leader's cooldown ends");
        while (led.Time < 7f + 1e-3f) led.NextTick();
        Assert(led.CanLaySmoke(0), "the sunk leader's halved cooldown, not the follower's, applies");

        var over = new BattleSimulation(Rules(), 1ul) { AutoOrders = false };
        over.AddShip(SmokeShip("G", 0, true), 0f, 0f, 0f, 0f);
        over.AddShip(SmokeShip("H", 1, true), 0f, 5000f, 0f, 0f);
        over.NextTick();
        Assert(over.Winner is not null, "fixture: an unarmed battle ends at once");
        Assert(!over.CanLaySmoke(0) && !over.LaySmoke(0), "no smoke once the battle is decided");
    }

    private static void TestTargetBehindSmoke()
    {
        var sim = new BattleSimulation(RulesWith(("smoke_range", "700")), 1ul) { AutoOrders = false };
        var shooter = sim.AddShip(SmokeShip("A", 0, false), 0f, 0f, 0f, 0f);
        var target = sim.AddShip(SmokeShip("B", 1, false), 0f, 10000f, 0f, 0f);
        var smoker = sim.AddShip(SmokeShip("C", 1, true), 600f, 5000f, 0f, 0f);
        Assert(!sim.TargetBehindSmoke(shooter, target), "no smoke, nothing is behind it");
        sim.LaySmoke(1);
        Assert(sim.TargetBehindSmoke(shooter, target), "smoke 600 m off the line of fire, nearer than the target, screens it");
        smoker.X = 800f;
        Assert(!sim.TargetBehindSmoke(shooter, target), "smoke 800 m off the line does not");
        // Nearer than the target, the line is unbounded: smoke behind the shooter still screens.
        smoker.X = 300f; smoker.Z = -2000f;
        Assert(sim.TargetBehindSmoke(shooter, target), "the line test extends past the shooter");
        // Farther than the target, only smoke around the target counts.
        smoker.X = 0f; smoker.Z = 15000f;
        Assert(!sim.TargetBehindSmoke(shooter, target), "smoke well beyond the target does not screen it");
        smoker.Z = 10650f;
        Assert(sim.TargetBehindSmoke(shooter, target), "smoke just beyond the target screens it");
    }

    private static void TestSmokeEffects()
    {
        var gun = BattleGun("fixture", Gun("fixture", 5f, hitChanceMult: 0.1f), 0f, 0f, 180f);
        var rules = RulesWith(("smoke_range", "700"), ("smoke_accuracy_incoming", "-20"), ("smoke_accuracy_outgoing", "-10"),
            ("behind_smoke_detection", "0.5"));
        var sim = new BattleSimulation(rules, 1ul) { AutoOrders = false };
        var a = sim.AddShip(SmokeShip("A", 0, true) with { Guns = new[] { gun } }, 0f, 0f, 0f, 0f);
        var b = sim.AddShip(SmokeShip("B", 1, true) with { Guns = new[] { gun } }, 0f, 4000f, 0f, 0f);
        float baseline = sim.HitChance(a, gun, b, 4000f);
        float detect = sim.DetectionRange(a, b);
        sim.LaySmoke(1);
        Close(sim.HitChance(a, gun, b, 4000f), baseline * 0.8, msg: "firing at a ship behind smoke");
        Close(sim.DetectionRange(a, b), detect * 0.5, msg: "a ship behind smoke is harder to see");
        // From inside its own smoke, B both fires through it and sees its target past it.
        Close(sim.HitChance(b, gun, a, 4000f), baseline * 0.8 * 0.9, msg: "firing out of your own smoke");
        sim.LaySmoke(0);
        Close(sim.HitChance(a, gun, b, 4000f), baseline * 0.8 * 0.9, msg: "both effects stack");
    }

    private static void TestAiSmoke()
    {
        BattleSimulation Run(int? playerSide, bool smoke, float apart, out float firstSmoke)
        {
            var sim = new BattleSimulation(RulesWith(("smoke_duration", "30")), 5ul) { PlayerSide = playerSide };
            // Armed ships holding fire keep the battle going without anyone being hurt.
            var gun = BattleGun("g", Gun("g", 2f), 0f, 0f, 180f);
            sim.AddShip(SmokeShip("A", 0, smoke) with { Guns = new[] { gun } }, 0f, 0f, 0f, 0f).HoldFire = true;
            sim.AddShip(SmokeShip("B", 1, smoke) with { Guns = new[] { gun } }, 0f, apart, 180f, 0f).HoldFire = true;
            firstSmoke = float.NaN;
            for (int i = 0; i < 4000 && float.IsNaN(firstSmoke); i++)
            {
                sim.NextTick();
                if (!float.IsNaN(sim.SmokeEndsAt(0)) || !float.IsNaN(sim.SmokeEndsAt(1))) firstSmoke = sim.Time;
            }
            return sim;
        }
        var ai = Run(null, true, 5000f, out float at);
        Assert(!float.IsNaN(at), "computer sides in sight of each other lay smoke");
        Assert(at % 10f < 1e-3f, $"smoke is only considered every 10 s (first at {at})");
        var player = Run(0, true, 5000f, out _);
        Assert(float.IsNaN(player.SmokeEndsAt(0)) || player.SmokeEndsAt(0) < 0f, "the player's side never lays smoke by itself");
        Run(null, true, 50000f, out float hidden);
        Assert(float.IsNaN(hidden), "no smoke while the sides cannot see each other");
        Run(null, false, 5000f, out float none);
        Assert(float.IsNaN(none), "no smoke without smoke-capable hulls");
        var manual = new BattleSimulation(Rules(), 5ul) { PlayerSide = 0 };
        manual.AddShip(SmokeShip("A", 0, true), 0f, 0f, 0f, 0f);
        manual.AddShip(SmokeShip("B", 1, false), 0f, 5000f, 180f, 0f);
        Assert(manual.LaySmoke(0), "the player can still order smoke");
    }

    private static void TestSmokeShipTypes()
    {
        // Invented rows in the table's shape.
        var table = UadCsvParser.ParseVanilla("shipTypes",
            ("@name,nameFull,param\nbig,Big,\"avoid_barrels(1), smoke, gun_damage(-50)\"\nsmall,Small,\"smoke\"\nplain,Plain,\"smokeless, flee\"\n")
            .Select(c => (byte)c).ToArray(), "shipTypes");
        var data = new LoadedGameData(new Dictionary<string, CsvTable> { ["shipTypes"] = table },
            new ParamStore(new Dictionary<string, string>()), Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        var types = ShipCatalog.FromGameData(data).ShipTypes;
        Assert(types["big"].CanLaySmoke && types["small"].CanLaySmoke, "the smoke param marks a type that can lay smoke");
        Assert(!types["plain"].CanLaySmoke, "other params do not");
        Close(types["big"].GunDamageTaken, 0.5, msg: "other params still read");
    }

    private static void TestHitChanceBreakdown()
    {
        var gun = BattleGun("fixture", Gun("fixture", 5f, hitChanceMult: 0.1f), 0f, 0f, 180f);
        var rules = RulesWith(("smoke_range", "700"), ("smoke_accuracy_incoming", "-20"), ("conning_tower_damage_acc_loss", "0.6"),
            ("openuad_barrel_accuracy_max", "0.3"), ("gun_length_range_max", "0.5"));
        var sim = new BattleSimulation(rules, 1ul) { AutoOrders = false };
        var a = sim.AddShip(SmokeShip("A", 0, false) with { Guns = new[] { gun } }, 0f, 0f, 0f, 0f);
        var b = sim.AddShip(SmokeShip("B", 1, true) with { Guns = new[] { gun } }, 0f, 4000f, 0f, 12f);
        a.ConningTowerDamaged = true;
        sim.LaySmoke(1);
        var factors = sim.HitChanceBreakdown(a, gun, b, 4000f);
        Assert(factors.Count > 2 && factors[0].IsBase && factors.Skip(1).All(f => !f.IsBase), "the base chance comes first");
        Assert(factors.Skip(1).All(f => f.Multiplier != 1f), "multipliers of 1 are left out");
        // Multiplying the factors in order repeats the simulation's own steps, so the result is bit-for-bit the same.
        float product = factors.Aggregate(1f, (p, f) => p * f.Multiplier);
        Assert(Math.Clamp(product, 0f, 1f) == sim.HitChance(a, gun, b, 4000f), "the factors multiply exactly to the hit chance");
        Assert(factors.Select(f => f.Label).SequenceEqual(new[] { HitChanceFactor.BaseLabel, "Gun, ship, crew training and target size",
            "Range finding", "Target's slow speed", "Conning tower damaged", "Target behind smoke" }),
            "factors are listed in the order they apply: " + string.Join(", ", factors.Select(f => f.Label)));
        // A long barrel is tuned for both: its breakdown must use the tuned gun too.
        var longGun = gun with { BarrelLengthRatio = 1.5f };
        foreach (float range in new[] { 2000f, 4000f, 9000f })
        {
            float tuned = sim.HitChanceBreakdown(a, longGun, b, range).Aggregate(1f, (p, f) => p * f.Multiplier);
            Assert(Math.Clamp(tuned, 0f, 1f) == sim.HitChance(a, longGun, b, range), $"a tuned barrel's breakdown matches at {range} m");
        }
        Assert(sim.HitChance(a, longGun, b, 4000f) != sim.HitChance(a, gun, b, 4000f), "fixture: barrel tuning changes the hit chance");
        Assert(factors.Any(f => f.Label == "Target behind smoke" && MathF.Abs(f.Multiplier - 0.8f) < 1e-6f), "smoke is listed");
        Assert(factors.Any(f => f.Label == "Conning tower damaged" && MathF.Abs(f.Multiplier - 0.6f) < 1e-6f), "damage is listed");
        Assert(factors.Any(f => f.Label == "Range finding"), "aim is listed");
        var none = sim.HitChanceBreakdown(a, gun, b, 1e9f);
        Assert(none.Count == 1 && none[0].IsBase && none[0].Multiplier <= 0f, "out of range there is only a zero base");
    }

    private static void TestTorpedoDamage()
    {
        var rules = Rules();
        var target = ShipType("bb");
        Close(rules.TorpedoDamage(20000f, target), 1750.0, msg: "TorpedoDamage 20000t");
        Close(rules.TorpedoDamage(45000f, target), 2562.1499679048443, msg: "TorpedoDamage 45000t (SizeRatio^0.55)");
        var target2 = ShipType("bb") with { TorpedoDamageTaken = 1.1f };
        Close(rules.TorpedoDamage(20000f, target2), 1925.0, msg: "TorpedoDamage 20000t taken 1.1");
    }

    private static void TestTorpedoArmorFactor()
    {
        Close(BattleRules.TorpedoArmorFactor(0f), 1.0, msg: "TorpedoArmorFactor 0deg");
        Close(BattleRules.TorpedoArmorFactor(60f), 0.5, msg: "TorpedoArmorFactor 60deg");
        Close(BattleRules.TorpedoArmorFactor(85f), 0.1, msg: "TorpedoArmorFactor 85deg (clamped)");
        Close(BattleRules.TorpedoArmorFactor(90f), 0.1, msg: "TorpedoArmorFactor 90deg (clamped)");
    }

    private static void TestTorpedoExplodeChance()
    {
        var rules = Rules();
        Close(rules.TorpedoExplodeChance(0f), 100.0, msg: "TorpedoExplodeChance 0deg");
        Close(rules.TorpedoExplodeChance(30f), 72.5, msg: "TorpedoExplodeChance 30deg");
        Close(rules.TorpedoExplodeChance(90f), 45.0, msg: "TorpedoExplodeChance 90deg");
    }

    private static void TestFireChance()
    {
        var rules = Rules();
        Close(rules.FireChance(HitResult.Penetration, ShellType.AP, 1250f, 20000f), 5.312, msg: "FireChance pen AP");
        Close(rules.FireChance(HitResult.Penetration, ShellType.HE, 1250f, 20000f), 29.88, msg: "FireChance pen HE");
        Close(rules.FireChance(HitResult.Ricochet, ShellType.AP, 1250f, 20000f), 0.0, msg: "FireChance ricochet");
        Close(rules.FireChance(HitResult.Torpedo, ShellType.AP, 1250f, 20000f), 15.0, msg: "FireChance torpedo");
        Close(rules.FireChance(HitResult.Penetration, ShellType.AP, 2500f, 20000f), 8.512, msg: "FireChance pen AP d2500");
        Close(rules.FireChance(HitResult.Penetration, ShellType.AP, 1250f, 45000f), 3.504613011012808,
            msg: "FireChance pen AP hitScale");
        Close(rules.FireChance(HitResult.Penetration, ShellType.AP, 1250f, 20000f, deck: true), 8.3,
            msg: "FireChance deck parameter");
        Close(rules.FireChance(HitResult.Penetration, ShellType.AP, 1250f, 20000f, antiFire: 0.5f), 2.656,
            msg: "FireChance anti_fire stat");
    }

    private static void TestFloodingChance()
    {
        // AMBIGUITY: "flooding_mod_chance_from_damage" ships at 1000, producing very large chances for
        // damaged sections; the small damageRatio points below keep the numbers bounded.
        var rules = Rules();
        Close(rules.FloodingChance(HitResult.Penetration, 20000f, 1f, 0f), 0.25, msg: "Flooding pen");
        Close(rules.FloodingChance(HitResult.Penetration, 20000f, 0.5f, 0.001f), 0.249875, msg: "Flooding pen dr0.001");
        Close(rules.FloodingChance(HitResult.Blocked, 20000f, 1f, 0f), 0.00025, msg: "Flooding blocked (*0.001)");
        Close(rules.FloodingChance(HitResult.Partial, 20000f, 1f, 0f), 0.00025, msg: "Flooding partial (*0.001)");
        Close(rules.FloodingChance(HitResult.Torpedo, 20000f, 0.5f, 0f), 5.0, msg: "Flooding torpedo");
        Close(rules.FloodingChance(HitResult.Penetration, 20000f, 1f, 0f, 0.5f), 0.125, msg: "Flooding defensive stat");
    }

    private static void TestAmmoDetonationDamage()
    {
        var rules = Rules();
        var gun12 = Gun("a12", caliberInch: 12f, damageMod: 1.0f);
        Close(rules.AmmoDetonationDamage(gun12, 20000f, 0.5f), 1505.0, msg: "AmmoDet survivability 0.5");
        Close(rules.AmmoDetonationDamage(gun12, 20000f, 0f), 1720.0, msg: "AmmoDet survivability 0");
        Close(rules.AmmoDetonationDamage(gun12, 20000f, 1f), 1290.0, msg: "AmmoDet survivability 1");
        // Big caliber (>=21 -> max = 17500) with small target (SizeAntiRatio = 5) -> clamped to 17500.
        var gun30 = Gun("a30", caliberInch: 30f, damageMod: 2.5f);
        Close(rules.AmmoDetonationDamage(gun30, 0f, 0f), 17500.0, msg: "AmmoDet clamped to max");
    }

    private static void TestSectionMaxHp()
    {
        // The native code measures from the nearer end of the citadel, so the middle is strongest.
        var rules = Rules();
        Close(rules.SectionMaxHp(2f, 3f, 7f), 100.0, msg: "SectionMaxHp outside citadel");
        Close(rules.SectionMaxHp(5f, 3f, 7f), 2800.0, msg: "SectionMaxHp citadel centre");
        Close(rules.SectionMaxHp(4f, 3f, 7f), 1450.0, msg: "SectionMaxHp citadel mid");
        Close(rules.SectionMaxHp(7f, 3f, 7f), 500.0, msg: "SectionMaxHp citadel edge");
    }

    private static void TestCrewLoss()
    {
        // ConvertCrewDamage: min(cp²·totalCrew·crew_loss_max_percents, SizeRatio^0.66·crewMult·damage·random·cp) / hp_per_crew.
        var rules = Rules();
        // HE, below the cap (SizeRatio = 1 at 20000 t): min(1·500·0.65=325, 1·7.5·100·0.5·1=375)/12.
        Close(rules.CrewLoss(100f, useHe: true, crewPercents: 1f, totalCrew: 500f, tonnage: 20000f, random: 0.5f), 325.0 / 12.0, msg: "HE below cap");
        // AP: min(325, 5.75·50·0.5=143.75)/12.
        Close(rules.CrewLoss(50f, useHe: false, crewPercents: 1f, totalCrew: 500f, tonnage: 20000f, random: 0.5f), 143.75 / 12.0, msg: "AP below cap");
        // Capped at crew_loss_max_percents of the remaining crew: 0.5²·1000·0.65 = 162.5.
        Close(rules.CrewLoss(1000f, useHe: true, crewPercents: 0.5f, totalCrew: 1000f, tonnage: 45000f, random: 1f), 162.5 / 12.0, msg: "capped");
        // No crew or negligible damage: no loss.
        Close(rules.CrewLoss(100f, useHe: true, crewPercents: 1f, totalCrew: 0f, tonnage: 20000f, random: 0.5f), 0.0, msg: "no crew");
        Close(rules.CrewLoss(0.005f, useHe: true, crewPercents: 1f, totalCrew: 500f, tonnage: 20000f, random: 0.5f), 0.0, msg: "tiny damage");
    }

    private static void TestCrewSurrender()
    {
        var sim = new BattleSimulation(Rules(), 1ul);
        var ship = sim.AddShip(SimShip("C", 0) with { TotalCrew = 100f }, 0f, 0f, 0f, 15f);
        sim.AddShip(SimShip("D", 1), 0f, 50000f, 180f, 15f); // out of gun range
        Assert(!ship.IsSunk, "ship starts afloat");
        Assert(MathF.Abs(ship.CrewPercents - 1f) < 1e-6f, "full crew at start");
        ship.LoseCrew(85f); // 15/100 = 15% < 20% surrender threshold
        Assert(ship.CrewPercents < 0.2f, "crew below the surrender threshold");
        sim.NextTick();
        Assert(ship.IsSunk, "ship below the crew threshold must surrender");
        Assert(ship.SinkReason == "surrender", $"SinkReason must be 'surrender', got '{ship.SinkReason}'");
    }

    // ---------------------------------------------------------------------------------------------
    // BattleRandom
    // ---------------------------------------------------------------------------------------------

    private static void TestBattleRandom()
    {
        var rng = new BattleRandom(12345ul);
        float min = float.MaxValue, max = float.MinValue;
        for (int i = 0; i < 20000; i++)
        {
            float v = rng.NextFloat();
            Assert(v >= 0f && v < 1f, $"NextFloat out of [0,1): {v}");
            min = Math.Min(min, v);
            max = Math.Max(max, v);
        }
        Assert(min < 0.01f && max > 0.99f, $"NextFloat did not spread across [0,1): min {min} max {max}");

        var range = new BattleRandom(999ul);
        for (int i = 0; i < 10000; i++)
        {
            float v = range.Range(10f, 20f);
            Assert(v >= 10f && v < 20f, $"Range(10,20) out of bounds: {v}");
        }

        var chance = new BattleRandom(7ul);
        int zeroHits = 0, hundredMisses = 0, fiftyHits = 0;
        const int fiftyN = 20000;
        for (int i = 0; i < fiftyN; i++)
        {
            if (chance.Chance(0f)) zeroHits++;
            if (!chance.Chance(100f)) hundredMisses++;
            if (chance.Chance(50f)) fiftyHits++;
        }
        Assert(zeroHits == 0, "Chance(0) must never succeed");
        Assert(hundredMisses == 0, "Chance(100) must always succeed");
        double frac = (double)fiftyHits / fiftyN;
        Assert(frac > 0.45 && frac < 0.55, $"Chance(50) frequency {frac} out of expected ~0.5");

        var a = new BattleRandom(424242ul);
        var b = new BattleRandom(424242ul);
        var c = new BattleRandom(424243ul);
        bool same = true, diff = false;
        for (int i = 0; i < 1000; i++)
        {
            float va = a.NextFloat(), vb = b.NextFloat(), vc = c.NextFloat();
            if (va != vb) same = false;
            if (va != vc) diff = true;
        }
        Assert(same, "BattleRandom same seed must produce identical sequence");
        Assert(diff, "BattleRandom different seed must produce a different sequence");
    }

    private static void TestSkewedMean()
    {
        var rng = new BattleRandom(20241217ul);
        const int n = 200000;
        double sum = 0.0;
        for (int i = 0; i < n; i++) sum += rng.Skewed(1f, 0.99f, 9f);
        double mean = sum / n;
        // Theoretical mean factor = 1 + 0.99 * 0.4 * (1 + 9/2) = 3.178.
        Assert(mean > 3.08 && mean < 3.28, $"Skewed(1,0.99,9) mean {mean} out of ~3.178 +-3%");
    }

    // ---------------------------------------------------------------------------------------------
    // Shell flight, choice of shell and torpedoes
    // ---------------------------------------------------------------------------------------------

    private static void TestBattleArc()
    {
        const double speed = 800, k = 0.02, terminal = 440;
        // The range at a given elevation, straight from the path: y = 0 at t = vy / (k * terminal).
        double Range(double degrees)
        {
            double vx = speed * Math.Cos(degrees * Math.PI / 180), vy = speed * Math.Sin(degrees * Math.PI / 180), t = vy / (k * terminal);
            return vx * t / (1 + k * t);
        }
        foreach (double angle in new[] { 1.0, 5, 12, 25 })
        {
            var arc = BattleArc.Solve(speed, k, terminal, Range(angle))!;
            Close(arc.LaunchDegrees, angle, msg: $"launch angle {angle}");
            Close(arc.FlightTime, speed * Math.Sin(angle * Math.PI / 180) / (k * terminal), msg: $"flight time {angle}");
            Assert(arc.DescentDegrees > angle && arc.ImpactVelocity < speed, "a shell must fall steeper and slower than it leaves");
            var (along, height) = arc.At(arc.FlightTime);
            Close(along, 1, msg: "end of the path");
            Close(height, 0, 1e-2, "height at the end");
            Close(arc.At(0f).Along, 0, msg: "start of the path");
            float highest = Enumerable.Range(0, 2001).Max(i => arc.At(arc.FlightTime * i / 2000f).Height);
            Close(highest, arc.ApexMeters, 1e-3, "apex");
            // The slope and speed at the end of the drawn path are the impact's.
            var (a0, h0) = arc.At(arc.FlightTime * 0.999f);
            double dx = (1 - a0) * arc.DistanceMeters, dt = arc.FlightTime * 0.001;
            Close(Math.Atan2(h0, dx) * 180 / Math.PI, arc.DescentDegrees, 2e-2, "descent");
            Close(Math.Sqrt(dx * dx + h0 * h0) / dt, arc.ImpactVelocity, 1e-2, "impact speed");
        }
        double longest = Enumerable.Range(1, 8900).Max(i => Range(i / 100.0));
        Assert(BattleArc.Solve(speed, k, terminal, longest * 0.999) is not null, "the longest range must be reachable");
        Assert(BattleArc.Solve(speed, k, terminal, longest * 1.001) is null, "nothing beyond the longest range is reachable");
        AssertFinite(BattleArc.Solve(speed, k, terminal, 0)!.FlightTime, "flight to a target alongside");
        foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            try { BattleArc.Solve(speed, k, terminal, bad); }
            catch (ArgumentOutOfRangeException) { continue; }
            throw new Exception($"a distance of {bad} must be rejected");
        }
        Assert(BattleArc.Solve(speed, k, terminal, 1e300) is null, "an extreme distance is out of reach");
        BattleArc.Solve(speed, 1e-300, 1e-300, 1e300); // must return at all
    }

    private static void TestRulesArc()
    {
        var rules = Rules();
        var gun = Gun("12", 12f, muzzleVelocity: 800f, rangeMeters: 20000f, shellWeightKg: 390f);
        // By hand: weight 487.5 kg, ratio 487.5 * 9.81 * 0.78 / 1.44 = 2590.45; v = 75641; k = 7.6518 / (2590.45 * 25.35) = 1.16524e-4.
        var arc = rules.Arc(gun, 1, ShellType.AP, 15000f)!;
        var expected = BattleArc.Solve(800, 1.165238e-4, 75641.1, 15000)!;
        Close(arc.FlightTime, expected.FlightTime, msg: "flight time from the gun's data");
        Close(arc.DescentDegrees, expected.DescentDegrees, msg: "descent from the gun's data");
        Assert(rules.Arc(gun, 1, ShellType.HE, 15000f)!.FlightTime != arc.FlightTime, "HE shells are lighter");
        Assert(rules.Arc(gun with { DragX = 3f }, 1, ShellType.AP, 15000f)!.ImpactVelocity < arc.ImpactVelocity, "drag slows shells");
        Assert(rules.Arc(gun, 1, ShellType.AP, 500000f) is null, "500 km is out of reach");
        var bare = new BattleRules(new ParamStore(new Dictionary<string, string>()), Table());
        Assert(bare.Arc(gun, 1, ShellType.HE, 5000f)!.FlightTime != bare.Arc(gun, 1, ShellType.AP, 5000f)!.FlightTime, "HE is lighter by default too");
        // Missing data must not break a battle.
        AssertFinite(rules.Arc(Gun("bare", 2f, shellWeightKg: 0f), 1, ShellType.AP, 5000f)!.ImpactVelocity, "impact speed without a shell weight");
    }

    private static void TestPrescribedMotion()
    {
        var sim = new BattleSimulation(Rules(), 1);
        var spec = SimShip("Shooter", 0);
        var mount = spec.Guns[0] with { X = 0f, Z = 0f, Barrels = 3 };
        var shooter = sim.AddShip(spec with { Guns = new[] { mount } }, 0f, 0f, 0f, 0f);
        shooter.Guns[0].Ammo = 2;
        var target = sim.AddShip(SimShip("Target", 1), 0f, 20000f, 180f, 0f);

        var events = sim.NextTick((ship, time) =>
        {
            Close(time, BattleSimulation.TickSeconds, msg: "motion uses elapsed tick time");
            ship.SetPose(0f, (ship == shooter ? 100f : 5000f) + 40f * time, ship.Heading);
            ship.SpeedKnots = 40f / Angles.KnotsToMps;
            ship.TurnRate = 2f;
        });

        var salvo = events.Single(e => e.Kind == BattleEventKind.GunFired && e.Ship == shooter);
        Close(salvo.Time, BattleSimulation.TickSeconds, msg: "salvo event time");
        Close(salvo.Z, 110f, msg: "salvo originates at the recorded tick pose");
        Close(target.Z, 5010f, msg: "target uses the same tick pose");
        Close(shooter.SpeedMps, 40f, msg: "movement does not overwrite the recorded speed");
        Close(shooter.TurnRate, 2f, msg: "movement does not overwrite the recorded turn rate");
        Assert(salvo.Shots == 2 && shooter.Guns[0].Ammo == 0, "a partial salvo reports the shells actually fired");
    }

    private static void TestChooseShell()
    {
        var rules = Rules();
        var gun = Gun("2", 2f, muzzleVelocity: 900f, shellWeightKg: 1000f);
        var flat = rules.Arc(gun, 1, ShellType.AP, 5000f)!;
        Assert(BattleRules.SideHitChance(BattleRules.ImpactSlope(flat.DescentDegrees), 1.25f) >= 50f, "a flat shot counts as a side hit");
        float pen = rules.Penetration(gun, 1, true, 5000f, ShellType.AP, flat.ImpactVelocity);
        ShellType Choose(float belt, float eastWest) => rules.ChooseShell(gun, 1, flat, belt, 1f, eastWest);
        Assert(Choose(pen / 5.9f, 0f) == ShellType.AP && Choose(pen / 6.1f, 0f) == ShellType.HE, "HE against thin armour");
        Assert(Choose(pen / 0.13f, 0f) == ShellType.AP && Choose(pen / 0.12f, 0f) == ShellType.HE, "HE against armour AP cannot scratch");
        Assert(Choose(pen / 2.6f, 1f) == ShellType.AP && Choose(pen / 2.4f, 1f) == ShellType.HE, "the angle raises the lower limit");
        Assert(Choose(pen / 2.4f, -0.5f) == ShellType.AP, "the angle's sign does not matter");
        Assert(Choose(0f, 0f) == ShellType.HE, "HE against no armour");

        // Plunging fire is judged by the deck.
        var slow = Gun("2s", 2f, muzzleVelocity: 400f, shellWeightKg: 1000f);
        var steep = rules.Arc(slow, 1, ShellType.AP, 8000f)!;
        Assert(BattleRules.SideHitChance(BattleRules.ImpactSlope(steep.DescentDegrees), 1.25f) < 50f, "a plunging shot counts as a deck hit");
        float deckPen = rules.Penetration(slow, 1, false, 8000f, ShellType.AP, steep.ImpactVelocity);
        Assert(rules.ChooseShell(slow, 1, steep, 0f, deckPen / 3f, 0f) == ShellType.AP, "the deck decides, not the belt");
        Close(BattleRules.ImpactSlope(10f), 30, msg: "slope");
        Close(BattleRules.ImpactSlope(60f), 89, msg: "steepest slope");
    }

    private static void TestShellFlights()
    {
        // HE keeps the flight that was solved for AP.
        var gun = Gun("g", 2f, k: 1f, rangeMeters: 10000f, shellWeightKg: 1f, ammo: 100000);
        BattleSimulation Sim(GunSpec g)
        {
            var sim = new BattleSimulation(Rules(), 3ul) { AutoOrders = false };
            sim.AddShip(Battleship("a", 0, ShipType(), 30000f, new ArmorScheme(), new[] { BattleGun("g", g, 5f, 0f, 180f, barrels: 50) }), 0f, 0f, 0f, 0f);
            sim.AddShip(Battleship("b", 1, ShipType(), 30000f, new ArmorScheme(), Array.Empty<BattleGunSpec>()), 0f, 6000f, 90f, 0f);
            return sim;
        }
        var fight = Sim(gun);
        fight.NextTick();
        var shell = fight.Shells[0];
        Assert(shell.Type == ShellType.HE, "an unarmoured ship draws HE");
        Close(shell.Arc.FlightTime, Rules().Arc(gun, 1, ShellType.AP, 6000f)!.FlightTime, 1e-6, "HE flight time");

        // A gun that cannot throw that far hits at once or not at all.
        var weak = Sim(gun with { Marks = new[] { gun.Marks[0] with { MuzzleVelocity = 50f } } });
        var events = weak.NextTick();
        Assert(weak.Shells.Count == 0 && !events.Any(e => e.Kind == BattleEventKind.Splash), "no shell may fly or splash");
        Assert(events.Any(e => e.Kind == BattleEventKind.Hit), "hits land at once");
    }

    private static void TestTorpedoExpiry()
    {
        // Stop the torpedo on the very tick it would touch the ship.
        BattleSimulation Sim() => TorpedoSim(RulesWith(NoPremature, NoDeviation, ("torpedo_inaccuracy", "0"), ("torpedo_dud_base_chance", "0")), 1000f, tubes: 1);
        var sim = Sim();
        var hit = RunTorpedoes(sim, 100f).Single(e => e.Kind == BattleEventKind.TorpedoHit);
        sim = Sim();
        RunTorpedoes(sim, hit.Time - BattleSimulation.TickSeconds);
        sim.TorpedoesInWater[0].TimeLeft = BattleSimulation.TickSeconds;
        Assert(!sim.NextTick().Any(e => e.Kind == BattleEventKind.TorpedoHit) && sim.TorpedoesInWater.Count == 0, "a spent torpedo must not hit");
    }

    private static void TestTorpedoLead()
    {
        foreach (var (dx, dz, vx, vz) in new[] { (0f, 5000f, 10f, 0f), (3000f, 4000f, -5f, 8f), (-2000f, 1000f, 0f, -14f), (0f, 4000f, 0f, 0f), (0f, 4000f, 0f, 10f) })
        {
            float time = BattleSimulation.TorpedoRunTime(dx, dz, vx, vz, 20f)!.Value;
            double x = dx + vx * time, z = dz + vz * time;
            Close(Math.Sqrt(x * x + z * z), 20 * time, 1e-2, $"torpedo and target must meet ({dx}, {dz}, {vx}, {vz})");
        }
        Assert(BattleSimulation.TorpedoRunTime(0f, 4000f, 0f, 25f, 20f) is null, "a faster ship running away cannot be caught");
    }

    private static BattleSimulation TorpedoSim(BattleRules rules, float distance, float targetHeading = 90f, int tubes = 3, ulong seed = 11ul)
    {
        var none = Array.Empty<BattleGunSpec>();
        var type = ShipType();
        var sim = new BattleSimulation(rules, seed) { AutoOrders = false };
        var boat = Battleship("boat", 0, type, 1000f, new ArmorScheme(), none) with
        {
            Torpedoes = new[] { new TorpedoTubeSpec("tube", 0f, 0f, 0f, 180f, tubes, 40f, 8000f) },
        };
        sim.AddShip(boat, 0f, 0f, 0f, 0f);
        var target = sim.AddShip(Battleship("target", 1, type, 20000f, new ArmorScheme(), none), 0f, distance, targetHeading, 20f);
        target.OrderedSpeedKnots = 20f;
        return sim;
    }

    private static readonly (string, string) NoPremature = ("torpedo_premature_explosion_chance_mod", "0"), NoDeviation = ("torpedo_deviation_chance_mod", "0");

    private static void TestTorpedoFan()
    {
        var sim = TorpedoSim(RulesWith(NoPremature, NoDeviation, ("torpedo_inaccuracy", "0")), 4000f, targetHeading: 0f);
        sim.NextTick();
        var fan = sim.TorpedoesInWater;
        Assert(fan.Count == 3, $"three tubes must launch three torpedoes, got {fan.Count}");
        double edge = Math.Atan(0.05) * 180 / Math.PI;
        Close(Angles.Delta(fan[0].Heading), -edge, 1e-3, "left tube");
        Close(Angles.Delta(fan[1].Heading), 0, 1e-3, "middle tube");
        Close(Angles.Delta(fan[2].Heading), edge, 1e-3, "right tube");
        Assert(fan[0].X < -2.9f && fan[2].X > 2.9f, "the outer tubes sit three metres off the middle");
        float listed = 8000f / fan[1].SpeedMps;
        Assert(fan[1].TimeLeft > listed * 1.225f + 59f && fan[1].TimeLeft < listed * 1.275f + 61f, "torpedoes run on past their listed range");

        var single = TorpedoSim(RulesWith(NoPremature, NoDeviation, ("torpedo_inaccuracy", "0")), 4000f, targetHeading: 0f, tubes: 1);
        single.NextTick();
        Close(Angles.Delta(single.TorpedoesInWater[0].Heading), 0, 1e-3, "a single tube shoots straight");

        var loose = TorpedoSim(Rules(), 4000f, targetHeading: 0f, tubes: 200);
        loose.NextTick();
        Assert(loose.TorpedoesInWater.All(t => MathF.Abs(Angles.Delta(t.Heading)) < edge + 0.15), "the random error is small");
    }

    private static List<BattleEvent> RunTorpedoes(BattleSimulation sim, float seconds)
    {
        var events = new List<BattleEvent>();
        while (sim.Time < seconds)
        {
            events.AddRange(sim.NextTick());
            sim.Ships[0].Torpedoes[0].ReloadLeft = 1000f;
        }
        return events;
    }

    private static void TestTorpedoHits()
    {
        // A steady target abeam, a perfect torpedo: the middle one must hit close to amidships.
        var events = RunTorpedoes(TorpedoSim(RulesWith(NoPremature, NoDeviation, ("torpedo_inaccuracy", "0"), ("torpedo_dud_base_chance", "0")), 4000f), 400f);
        var hits = events.Where(e => e.Kind == BattleEventKind.TorpedoHit).ToList();
        Assert(hits.Count >= 1, "a steady target must be hit");
        // The launching ship is credited exactly with its torpedo hits and the detonations they set off.
        float expected = 0f;
        BattleShip? cause = null;
        foreach (var e in events)
        {
            if (e.Kind is BattleEventKind.Hit or BattleEventKind.TorpedoHit) cause = e.Source;
            if (e.Kind == BattleEventKind.TorpedoHit || (e.Kind == BattleEventKind.Detonation && cause is not null && cause.Spec.Side != e.Ship.Spec.Side))
                expected += e.Damage;
        }
        var launcher = hits[0].Source!;
        Assert(MathF.Abs(launcher.DamageDealt - expected) <= 1e-3f * MathF.Max(1f, expected),
            $"torpedo damage is credited once: {launcher.DamageDealt} against {expected}");
        Assert(hits.Any(e => e.Index is 4 or 5), $"the aimed torpedo must hit amidships, not sections {string.Join(",", hits.Select(e => e.Index))}");
    }

    private static void TestTorpedoArming()
    {
        var sim = TorpedoSim(RulesWith(NoPremature, NoDeviation, ("torpedo_dud_base_chance", "0")), 40f);
        var events = RunTorpedoes(sim, 30f);
        Assert(events.Any(e => e.Kind == BattleEventKind.TorpedoLaunched) && sim.TorpedoesInWater.Count == 0, "the torpedoes must have reached the ship");
        Assert(!events.Any(e => e.Kind is BattleEventKind.TorpedoHit or BattleEventKind.TorpedoDud), "torpedoes need two seconds to arm");
    }

    private static void TestTorpedoFaults()
    {
        Close(Rules().TorpedoPrematureChance, 5.5, msg: "premature chance");
        Close(Rules().TorpedoDeviationChance, 16.5, msg: "deviation chance");

        var bad = TorpedoSim(RulesWith(("torpedo_premature_explosion_chance_mod", "10"), NoDeviation), 4000f);
        var events = RunTorpedoes(bad, 5f);
        Assert(events.Count(e => e.Kind == BattleEventKind.TorpedoPremature) == 3 && bad.TorpedoesInWater.Count == 0, "faulty torpedoes must explode at once");
        Assert(bad.Ships[1].Sections.All(x => x.Damage == 0f), "an early explosion harms nobody");

        // Roughly 5.5% of torpedoes fail per roll, at 0, 20 and 40 seconds.
        var many = TorpedoSim(RulesWith(NoDeviation), 4000f, tubes: 10000);
        int lost = RunTorpedoes(many, 45f).Count(e => e.Kind == BattleEventKind.TorpedoPremature);
        Close(lost, 10000 * (1 - Math.Pow(0.945, 3)), 0.06, "torpedoes lost in 45 seconds");

        var stray = TorpedoSim(RulesWith(NoPremature, ("torpedo_deviation_chance_mod", "1.9"), ("torpedo_inaccuracy", "0")), 4000f, targetHeading: 0f, tubes: 1);
        stray.NextTick();
        var torpedo = stray.TorpedoesInWater[0];
        float start = torpedo.Heading, wanted = torpedo.TargetHeading;
        Assert(wanted != start, "a deviating torpedo must get a new course");
        for (int i = 0; i < 12; i++) stray.NextTick();
        // After one time constant of three seconds it has made 63% of the turn.
        Close(Angles.Delta(torpedo.Heading - start) / Angles.Delta(wanted - start), 1 - Math.Exp(-1), 1e-2, "turn after three seconds");

        // Wide turns are slower: compare with the game's normalized rotation blend in steps of a fiftieth of a second.
        torpedo.TargetHeading = Angles.Wrap360(torpedo.Heading + 90f);
        float x = torpedo.X, course = torpedo.Heading;
        double half = Math.PI / 4;
        for (int i = 0; i < 150; i++) half -= Math.Atan2(0.02 / 3 * Math.Sin(half), 1 - 0.02 / 3 + 0.02 / 3 * Math.Cos(half));
        stray.NextTick();
        Close(torpedo.X - x, Math.Sin(course * Math.PI / 180) * torpedo.SpeedMps * BattleSimulation.TickSeconds, 1e-2, "it moves before it turns");
        for (int i = 0; i < 11; i++) stray.NextTick();
        Close(Angles.Delta(torpedo.TargetHeading - torpedo.Heading), 2 * half * 180 / Math.PI, 1e-2, "a 90 degree turn after three seconds");
    }

    // ---------------------------------------------------------------------------------------------
    // BattleSection / BattleSimulation damage
    // ---------------------------------------------------------------------------------------------

    private static void TestSectionAddDamage()
    {
        var sim = TwoShipSim(seed: 1ul, separation: 2000f);
        var ship = sim.Ships[0];
        var s0 = ship.Sections[0]; // lower row z=1, outside citadel -> MaxHp 100
        Close(s0.MaxHp, 100.0, msg: "section 0 MaxHp (outside citadel)");

        float o1 = s0.AddDamage(70f);
        Close(s0.Damage, 70.0, msg: "AddDamage(70) damage");
        Close(o1, 0.0, msg: "AddDamage(70) overflow");

        float o2 = s0.AddDamage(70f);
        Close(s0.Damage, 100.0, msg: "AddDamage(70)+70 clamped to max");
        Close(o2, 40.0, msg: "AddDamage second overflow");

        float o3 = s0.AddDamage(10f);
        Close(s0.Damage, 100.0, msg: "AddDamage on full section stays full");
        Close(o3, 10.0, msg: "AddDamage on full section returns full overflow");
    }

    private static void TestSimDamageSpread()
    {
        // Spread factors: first overflow uses damage_section_spread_mod (0.975), later damage into an
        // already-full section uses destroyed_section_damage_penalty (0.25). We assert total damage,
        // which is destination-independent.
        var sim = TwoShipSim(seed: 2ul, separation: 2000f);
        var ship = sim.Ships[0];

        static double Total(BattleShip s) => s.Sections.Sum(x => (double)x.Damage);

        // Fresh: exactly fill section 0 (MaxHp 100) -> no overflow, no spread.
        sim.DamageShip(ship, 0, 100f);
        Close(ship.Sections[0].Damage, 100.0, msg: "exact-fill section damage");
        Close(Total(ship), 100.0, msg: "exact-fill total damage (no spread)");

        // Overfill a fresh ship: section 0 fills, overflow (150-100)*0.975 = 48.75 spreads.
        var sim2 = TwoShipSim(seed: 3ul, separation: 2000f);
        var ship2 = sim2.Ships[0];
        sim2.DamageShip(ship2, 0, 150f);
        Close(ship2.Sections[0].Damage, 100.0, msg: "overfill section damage");
        Close(Total(ship2), 148.75, msg: "overfill total damage (spread_mod 0.975)");

        // Damage into an already-full section: overflow 100 * 0.25 = 25 spreads, and fits whichever neighbour it goes to.
        sim2.DamageShip(ship2, 0, 100f);
        Close(Total(ship2), 173.75, msg: "destroyed-section overflow (penalty 0.25)");
    }

    private static void TestSimSpreadSkipsFullSections()
    {
        // With every section full but one, damage must reach that one without losing the penalty on the way.
        var sim = TwoShipSim(seed: 4ul, separation: 2000f);
        var ship = sim.Ships[0];
        foreach (var section in ship.Sections.Where(x => x.Index != 19)) section.AddDamage(section.MaxHp);
        sim.DamageShip(ship, 0, 100f);
        Close(ship.Sections[19].Damage, 25.0, msg: "the only open section takes the spread damage");
    }

    private static void TestSimStopsAfterWinner()
    {
        var sim = TwoShipSim(seed: 5ul, separation: 2000f);
        for (int i = 0; i < 8; i++) sim.NextTick();
        foreach (var section in sim.Ships[1].Sections) sim.DamageShip(sim.Ships[1], section.Index, 10f * section.MaxHp);
        sim.NextTick();
        Assert(sim.Winner == sim.Ships[0].Spec.Side, $"expected the first ship to win, got {sim.Winner}");
        double damage = sim.Ships[0].Sections.Sum(x => (double)x.Damage);
        for (int i = 0; i < 2000; i++) Assert(sim.NextTick().Count == 0, "nothing may happen after the battle");
        Close(sim.Ships[0].Sections.Sum(x => (double)x.Damage), damage, msg: "the winner takes no more damage");
    }

    private static void TestSimStalemate()
    {
        var sim = TwoShipSim(seed: 6ul, separation: 500000f);
        sim.AutoOrders = false;
        while (sim.Winner is null && sim.Time < 7200f) sim.NextTick();
        Assert(sim.Winner == -1, "two ships that never meet must end in a draw");
    }

    private static void TestSkewedOrder()
    {
        var rng = new BattleRandom(42ul);
        var same = new BattleRandom(42ul);
        double sum = 0;
        for (int i = 0; i < 3; i++)
        {
            double down = same.NextFloat() - 1.0, downSkew = 1.0 + 9.0 * same.NextFloat();
            double up = same.NextFloat(), upSkew = 1.0 + 9.0 * same.NextFloat();
            sum += 0.2 * down * downSkew + up * upSkew;
        }
        Close(rng.Skewed(1f, 0.5f, 9f), 1.0 + 0.5 * sum / 3.0, msg: "one skewed sample");
    }

    private static void TestWaterSpread()
    {
        var sim = TwoShipSim(seed: 8ul, separation: 2000f);
        var (wet, dry) = (sim.Ships[0], sim.Ships[1]);
        // Sections 1 and 3 leak alike, but only 3 is next to section 4. Section 4 spreads although its own leak has stopped, into both lower neighbours.
        foreach (var ship in new[] { wet, dry }) ship.Sections[4].Water = 90f;
        wet.Sections[1].Water = wet.Sections[3].Water = 10f;
        wet.Sections[1].Flooding = wet.Sections[3].Flooding = true;
        sim.Upkeep(wet);
        sim.Upkeep(dry);
        Assert(wet.Sections[5].Water > 0f, "a wet section must run over into a dry neighbour");
        Assert(wet.Sections[3].Water > wet.Sections[1].Water, "a leaking neighbour also takes the spread");
        Assert(wet.Sections[6].Water == 0f, "water moves one section at a time");
        Assert(dry.Sections[3].Water == 0f && dry.Sections[5].Water == 0f, "no spread without a leak");
    }

    private static void TestChecksumState()
    {
        var sim = TwoShipSim(seed: 7ul, separation: 2000f);
        ulong before = sim.Checksum();
        sim.AutoOrders = !sim.AutoOrders;
        Assert(sim.Checksum() != before, "the checksum must cover AutoOrders");
        sim.AutoOrders = !sim.AutoOrders;
        var ship = sim.Ships[0];
        ship.ManualHelm = true;
        ulong helm = sim.Checksum();
        Assert(helm != before, "the checksum must cover ManualHelm");
        var elsewhere = TwoShipSim(seed: 7ul, separation: 2000f).Ships[1];
        ship.OrderedTarget = elsewhere;
        Assert(sim.Checksum() == helm, "an order naming a ship from another battle hashes as no order");
        ship.OrderedTarget = sim.Ships[1];
        ulong ordered = sim.Checksum();
        Assert(ordered != helm, "the checksum must cover OrderedTarget");
        ship.HoldFire = true;
        ulong held = sim.Checksum();
        Assert(held != ordered, "the checksum must cover HoldFire");
        ship.HoldTorpedoes = true;
        ulong torpedoes = sim.Checksum();
        Assert(torpedoes != held, "the checksum must cover HoldTorpedoes");
        ship.RevealedUntil = 30f;
        ulong revealed = sim.Checksum();
        Assert(revealed != torpedoes, "the checksum must cover RevealedUntil");
        sim.PlayerSide = 0;
        ulong player = sim.Checksum();
        Assert(player != revealed, "the checksum must cover PlayerSide");

        // Smoke state: asking about it changes nothing; laying it and its cooldown do.
        BattleSimulation Smoky()
        {
            var smoky = new BattleSimulation(RulesWith(("smoke_duration", "1"), ("smoke_cooldown", "100")), 7ul) { AutoOrders = false };
            var gun = BattleGun("g", Gun("g", 2f), 0f, 0f, 180f);
            smoky.AddShip(SmokeShip("A", 0, true) with { Guns = new[] { gun } }, 0f, 0f, 0f, 0f).HoldFire = true;
            smoky.AddShip(SmokeShip("B", 1, true) with { Guns = new[] { gun } }, 0f, 50000f, 0f, 0f).HoldFire = true;
            return smoky;
        }
        var asked = Smoky();
        var quiet = Smoky();
        _ = asked.CanLaySmoke(0); _ = asked.CanLaySmoke(5); _ = asked.SmokeEndsAt(1); _ = asked.SmokeEndsAt(9);
        _ = asked.TargetBehindSmoke(asked.Ships[0], asked.Ships[1]);
        Assert(asked.Checksum() == quiet.Checksum(), "querying smoke must not change the checksum");
        Assert(asked.LaySmoke(0), "the smoke fixture lays smoke");
        ulong laid = asked.Checksum();
        Assert(laid != quiet.Checksum(), "the checksum must cover an active smoke screen");
        quiet.LaySmoke(0);
        for (int i = 0; i < 8; i++) { asked.NextTick(); quiet.NextTick(); }
        Assert(float.IsNaN(asked.SmokeEndsAt(0)) && !asked.CanLaySmoke(0), "fixture is cooling down");
        Assert(asked.Checksum() == quiet.Checksum(), "the same smoke history gives the same checksum");
    }

    // ---------------------------------------------------------------------------------------------
    // BattleSimulation behaviour
    // ---------------------------------------------------------------------------------------------

    private static void TestSimDeterminism()
    {
        var sim1 = TwoShipSim(seed: 12345ul, separation: 2000f);
        var sim2 = TwoShipSim(seed: 12345ul, separation: 2000f);
        var sim3 = TwoShipSim(seed: 99999ul, separation: 2000f);
        ulong[] s1 = RunChecksums(sim1, 2000);
        ulong[] s2 = RunChecksums(sim2, 2000);
        ulong[] s3 = RunChecksums(sim3, 2000);
        bool diff = false;
        for (int i = 0; i < s1.Length; i++)
        {
            Assert(s1[i] == s2[i], $"same seed must give identical Checksum at tick {(i + 1) * 100}");
            if (s1[i] != s3[i]) diff = true;
        }
        Assert(diff, "different seed must give a different Checksum somewhere in 2000 ticks");
    }

    private static ulong[] RunChecksums(BattleSimulation sim, int ticks)
    {
        var sums = new ulong[ticks / 100];
        for (int t = 0; t < ticks; t++)
        {
            sim.NextTick();
            if ((t + 1) % 100 == 0) sums[(t + 1) / 100 - 1] = sim.Checksum();
        }
        return sums;
    }

    private static void TestSimBattle()
    {
        var sim = TwoShipSim(seed: 777ul, separation: 2000f);
        var ships = sim.Ships;
        int n = ships.Count;
        var initialAmmo = ships.Select(s => s.Guns.Select(g => g.Ammo).ToArray()).ToArray();
        var prevAmmo = ships.Select(s => s.Guns.Select(g => g.Ammo).ToArray()).ToArray();
        bool[] sunk = new bool[n];
        var sunkAmmo = ships.Select(s => s.Guns.Select(g => -1).ToArray()).ToArray();

        int maxTicks = (int)Math.Ceiling(14400.0 / BattleSimulation.TickSeconds);
        int ticks = 0;
        for (; ticks < maxTicks; ticks++)
        {
            sim.NextTick();
            AssertFinite(sim.Time, "simulation time");
            for (int i = 0; i < n; i++)
            {
                var ship = ships[i];
                AssertFinite(ship.X, "ship X");
                AssertFinite(ship.Z, "ship Z");

                for (int si = 0; si < ship.Sections.Count; si++)
                {
                    var sec = ship.Sections[si];
                    AssertFinite(sec.Damage, "section damage");
                    AssertFinite(sec.Water, "section water");
                    AssertFinite(sec.MaxHp, "section max hp");
                    Assert(sec.Water >= 0f && sec.Water <= 100f, $"water out of [0,100]: {sec.Water}");
                    Assert(sec.Damage >= 0f && sec.Damage <= sec.MaxHp + 1e-3f,
                        $"damage {sec.Damage} exceeds MaxHp {sec.MaxHp}");
                }

                for (int gi = 0; gi < ship.Guns.Count; gi++)
                {
                    int ammo = ship.Guns[gi].Ammo;
                    Assert(ammo >= 0, $"ammo negative: {ammo}");
                    Assert(ammo <= initialAmmo[i][gi], $"ammo rose above initial: {ammo} > {initialAmmo[i][gi]}");
                    Assert(ammo <= prevAmmo[i][gi], $"ammo increased between ticks: {prevAmmo[i][gi]} -> {ammo}");
                    prevAmmo[i][gi] = ammo;
                }

                if (ship.IsSunk)
                {
                    if (!sunk[i])
                    {
                        sunk[i] = true;
                        for (int gi = 0; gi < ship.Guns.Count; gi++) sunkAmmo[i][gi] = ship.Guns[gi].Ammo;
                    }
                    else
                    {
                        for (int gi = 0; gi < ship.Guns.Count; gi++)
                            Assert(ship.Guns[gi].Ammo == sunkAmmo[i][gi], "a sunk ship must stop firing");
                    }
                }
                else
                {
                    Assert(!sunk[i], "a sunk ship must stay sunk");
                }
            }

            if (sim.Winner != null) break;
        }

        Assert(sim.Winner != null, $"battle did not produce a Winner within 4 simulated hours ({ticks} ticks)");
    }

    private static void TestSimOutOfRange()
    {
        // Ships 60 km apart (gun range 10 km). Over 100 ticks they cannot close into range, so no gun
        // may fire and no shell may be in flight.
        var sim = TwoShipSim(seed: 5ul, separation: 60000f);
        var ships = sim.Ships;
        var initialAmmo = ships.Select(s => s.Guns.Select(g => g.Ammo).ToArray()).ToArray();

        for (int t = 0; t < 100; t++)
        {
            sim.NextTick();
            Assert(sim.Shells.Count == 0, "no shells should be in flight while out of range");
        }
        for (int i = 0; i < ships.Count; i++)
        {
            for (int gi = 0; gi < ships[i].Guns.Count; gi++)
            {
                Assert(ships[i].Guns[gi].Ammo == initialAmmo[i][gi],
                    "out-of-range guns must not expend ammo");
            }
        }
    }

    private static void TestShipStatus()
    {
        var ship = TwoShipSim(seed: 6ul, separation: 2000f).Ships[0];
        Assert(!ship.OnFire && !ship.Flooding, "an undamaged ship neither burns nor floods");
        ship.Sections[17].OnFire = true;
        ship.Sections[2].Flooding = true;
        Assert(ship.OnFire && ship.Flooding, "one burning section sets the ship on fire, one leaking section floods it");
        ship.Sections[17].OnFire = false;
        Assert(!ship.OnFire && ship.Flooding, "the fire flag clears when the last fire is out");
    }

    private static void TestSimStructureSink()
    {
        var sim = TwoShipSim(seed: 6ul, separation: 2000f);
        var ship = sim.Ships[0];
        // Fill every section directly so that structure ratio reaches 1.
        for (int i = 0; i < ship.Sections.Count; i++)
        {
            sim.DamageShip(ship, i, 100000f);
        }
        // Give the per-tick loop a chance to evaluate the structure sink.
        sim.NextTick();
        Assert(ship.IsSunk, "ship with all sections full must be sunk");
        Assert(ship.SinkReason == "structure", $"SinkReason must be 'structure', got '{ship.SinkReason}'");
    }

    private static void TestGunAimModel()
    {
        var p = ParamValues();
        p["accuracy_aim_lowest"] = "0.4";
        p["aim_close_modifier"] = "10";
        p["aim_far_modifier"] = "5";
        p["aim_bearing_change_convert"] = "700";
        p["aim_bearing_penalty_max"] = "1000";
        p["aim_range_change_convert"] = "450";
        p["aim_range_penalty_max"] = "1000";
        p["aim_decrease_base"] = "7.35";
        p["aim_decrease_factor"] = "21";
        p["aim_convertion_lock"] = "9900000";
        p["aim_convertion_lock_to_unlocked"] = "15800";
        p["max_targeting_confidence"] = "0.15";
        p["targeting_confidence_smoothen"] = "0.01";
        var rules = new BattleRules(new ParamStore(p), Table());

        var mainGun = Gun("main12", caliberInch: 12f, damageMod: 1f, hitChanceMult: 1f, k: 0.0001f, b: 1f,
            ammo: 100, muzzleVelocity: 800f, rangeMeters: 20000f, penetration: 1f, fireRate: 6f)
            with { AimProgress = 0.08f, LockedProgress = 50f };
        var secGun = Gun("sec6", caliberInch: 6f, damageMod: 1f, hitChanceMult: 1f, k: 0.01f, b: 1f,
            ammo: 100, muzzleVelocity: 800f, rangeMeters: 12000f, penetration: 1f, fireRate: 6f)
            with { AimProgress = 0.25f, LockedProgress = 200f };
        var type = ShipType("bb", gunDamage: 1f, torpedoDamage: 1f);
        var armor = new ArmorScheme(BeltInches: 10f, DeckInches: 2f);
        var shooterSpec = Battleship("shooter", 0, type, 30000f, armor, new[]
        {
            BattleGun("m1", mainGun, z: 10f, restBearing: 0f, arcHalfAngle: 180f),
            BattleGun("m2", mainGun, z: -10f, restBearing: 0f, arcHalfAngle: 180f),
            BattleGun("s1", secGun, z: 0f, restBearing: 0f, arcHalfAngle: 180f) with { IsMain = false },
        });
        var targetSpec = Battleship("target", 1, type, 30000f, armor, Array.Empty<BattleGunSpec>());

        var sim = new BattleSimulation(rules, 11ul) { AutoOrders = false };
        var shooter = sim.AddShip(shooterSpec, 0f, 0f, 0f, 0f);
        var target = sim.AddShip(targetSpec, 0f, 8000f, 180f, 0f);
        shooter.Target = target;

        // Baseline ranging multiplier at 8 km (>2500m -> distFactor=1.0) with progress=0 is accuracy_aim_lowest (0.4).
        float before = sim.HitChance(shooter, shooter.Guns[0].Spec, target, 8000f);
        var beforeFactors = sim.HitChanceBreakdown(shooter, shooter.Guns[0].Spec, target, 8000f);
        var rfBefore = beforeFactors.Single(f => f.Label == "Range finding");
        Close(rfBefore.Multiplier, 0.4, 1e-4, "ranging starts at accuracy_aim_lowest beyond 2500 m");

        // First salvo advances main group by aimProgress * Lerp(10, 5, 8001/20001) = 0.08 * 7.999875 = 0.63999,
        // synced across m1 and m2 while keeping the 6-inch group separate.
        sim.NextTick();
        float m1 = shooter.Guns[0].AimProgress, m2 = shooter.Guns[1].AimProgress, s1 = shooter.Guns[2].AimProgress;
        Close(m1, m2, 1e-6, "same-caliber non-casemate guns share aim progress");
        Close(m1, 0.08 * (10.0 + (5.0 - 10.0) * (8001.0 / 20001.0)), 1e-3, "ranging delta matches distance-scaled aimProgress");
        Assert(s1 > 1f, $"6-inch group locked in one salvo at 8 km: {s1}");
        Assert(shooter.AimProgress == 1f, "ship-level AimProgress is clamped to 0..1 for display");

        // Locked hit-chance multiplier at 8 km scales smoothly from 1.01x up to ~1.95x (never a flat 2.4x).
        shooter.Guns[0].AimProgress = 1f;
        shooter.Guns[0].LastAimDelta = 0f;
        var lockLow = sim.HitChanceBreakdown(shooter, shooter.Guns[0].Spec, target, 8000f).Single(f => f.Label == "Range found");
        Close(lockLow.Multiplier, 1.01, 1e-4, "initial lock at 8 km clamps to 1.01x");

        shooter.Guns[0].AimProgress = 100000f;
        var lockHigh = sim.HitChanceBreakdown(shooter, shooter.Guns[0].Spec, target, 8000f).Single(f => f.Label == "Range found");
        Assert(lockHigh.Multiplier > lockLow.Multiplier && lockHigh.Multiplier < 2.2f,
            $"full lock at 8 km climbs smoothly (~1.95x): {lockHigh.Multiplier}");
        float after = sim.HitChance(shooter, shooter.Guns[0].Spec, target, 8000f);
        Assert(after > before, $"locked hit chance exceeds ranging: before={before} after={after} lockLow={lockLow.Multiplier} lockHigh={lockHigh.Multiplier}");

        // Verify double-add exponential growth capped at 100,000 when steady, and decay on large bearing+range jump.
        shooter.Guns[0].AimProgress = 1000f;
        shooter.Guns[1].AimProgress = 1000f;
        shooter.Guns[0].LastAimBearing = 0f;
        shooter.Guns[0].LastAimRange = 8000f;
        shooter.Guns[0].ReloadLeft = 0f;
        shooter.Guns[1].ReloadLeft = 0f;
        sim.NextTick();
        Close(shooter.Guns[0].AimProgress, 100000.0, 1e-4, "steady locked salvo double-adds and caps at 100,000");

        shooter.Guns[0].AimProgress = 50000f;
        shooter.Guns[1].AimProgress = 50000f;
        shooter.Guns[0].LastAimBearing = 40f;
        shooter.Guns[1].LastAimBearing = 40f;
        shooter.Guns[0].LastAimRange = 7500f;
        shooter.Guns[1].LastAimRange = 7500f;
        shooter.Guns[0].ReloadLeft = 0f;
        shooter.Guns[1].ReloadLeft = 0f;
        sim.NextTick();
        Assert(shooter.Guns[0].AimProgress < 50000f, $"large bearing+range change decays locked progress: {shooter.Guns[0].AimProgress}");
    }

    private static void TestPerTickCrewLossAndTurretMultiplier()
    {
        var p = ParamValues();
        p["hp_per_crew"] = "12";
        p["crew_fire_damage"] = "0.59";
        p["section_total_flood_crew_damage"] = "0.62";
        p["crew_damage_section_shipsize_factor"] = "0.12";
        p["crew_damage_section_flood_threshold"] = "20";
        p["crew_damage_gun_torpedo_multiplier"] = "8";
        var rules = new BattleRules(new ParamStore(p), Table());

        // Raw damage helpers match 1fb20e0.asm gating and scaling.
        Assert(rules.FireCrewRawDamage(5f, 30000f, 0.5f, 0f) == 0f, "non-positive burst roll deals no fire crew loss");
        Assert(rules.FireCrewRawDamage(5f, 30000f, 0.5f, -0.5f) == 0f, "negative burst roll deals no fire crew loss");
        Assert(rules.FireCrewRawDamage(5f, 30000f, 0.8f, 1f) > rules.FireCrewRawDamage(5f, 30000f, 0.1f, 1f),
            "fire crew damage scales up with structure damage ratio");
        Assert(rules.FloodCrewRawDamage(20f, 30000f, 1f) == 0f, "flooding at threshold deals no crew loss");
        Assert(rules.FloodCrewRawDamage(20.1f, 30000f, 1f) > 0f, "flooding above threshold deals crew loss");
        Assert(rules.FloodCrewRawDamage(80f, 30000f, -0.2f) == 0f, "negative flood burst roll deals no crew loss");

        // Upkeep ticks kill crew on burning and heavily flooded ships.
        var sim = new BattleSimulation(rules, 7ul) { AutoOrders = false };
        var ship = sim.AddShip(SimShip("burning", 0) with { TotalCrew = 1000f }, 0f, 0f, 0f, 0f);
        ship.Sections[15].OnFire = true;
        ship.Sections[15].FireStart = sim.Time;
        ship.Sections[5].Flooding = true;
        ship.Sections[5].FloodStart = sim.Time;
        ship.Sections[5].Water = 85f;
        float startCrew = ship.Crew;
        for (int i = 0; i < 20; i++) sim.Upkeep(ship);
        Assert(ship.Crew < startCrew, $"burning and flooded upkeep ticks must reduce crew: {ship.Crew} vs {startCrew}");

        // CrewLoss scales linearly with incoming damage below the cap, confirming turret multiplier path increases loss.
        float baseLoss = rules.CrewLoss(10f, false, 1f, 1000f, 30000f, 0.5f);
        float multLoss = rules.CrewLoss(10f * rules.Param("crew_damage_gun_torpedo_multiplier", 1.5f), false, 1f, 1000f, 30000f, 0.5f);
        Close(multLoss, baseLoss * 8.0, 1e-4, $"turret crew damage multiplier scales crew loss 8x: {baseLoss} vs {multLoss}");
    }

    private static void TestAimSalvoDelay()
    {
        var p = ParamValues();
        p["aim_close_modifier"] = "1";
        p["aim_far_modifier"] = "1";
        p["aim_decrease_base"] = "7.35";
        p["aim_decrease_factor"] = "21";
        p["aim_convertion_lock"] = "9900000";
        p["aim_convertion_lock_to_unlocked"] = "15800";
        var rules = new BattleRules(new ParamStore(p), Table());
        var gun = Gun("paced", caliberInch: 12f, damageMod: 1f, hitChanceMult: 1f, k: 0.0001f, b: 1f,
            ammo: 100, muzzleVelocity: 800f, rangeMeters: 20000f, penetration: 1f, fireRate: 60f)
            with { AimProgress = 0.6f, LockedProgress = 50f, AimSalvoDelay = 5f };
        var type = ShipType("bb", gunDamage: 1f, torpedoDamage: 1f);
        var armor = new ArmorScheme(BeltInches: 10f, DeckInches: 2f);
        var sim = new BattleSimulation(rules, 19ul) { AutoOrders = false };
        var shooter = sim.AddShip(Battleship("a", 0, type, 30000f, armor, new[] { BattleGun("g1", gun, 0f, 0f, 180f) }), 0f, 0f, 0f, 0f);
        var target = sim.AddShip(Battleship("b", 1, type, 30000f, armor, Array.Empty<BattleGunSpec>()), 0f, 8000f, 180f, 0f);
        shooter.Target = target;

        // Tick 1 fires the first ranging salvo (aim 0 -> 0.6) and sets NextRangingSalvoAt = Time + 5s.
        int ammo0 = shooter.Guns[0].Ammo;
        sim.NextTick();
        Assert(shooter.Guns[0].Ammo < ammo0, "first ranging salvo fires immediately");
        int ammoAfterFirst = shooter.Guns[0].Ammo;
        Assert(shooter.Guns[0].AimProgress < 1f, $"still ranging after first salvo: {shooter.Guns[0].AimProgress}");

        // Over the next 4 seconds (16 ticks at 0.25s/tick), reload (1s) elapses multiple times, but aimSalvoDelay (5s) blocks firing.
        for (int i = 0; i < 16; i++) sim.NextTick();
        Assert(shooter.Guns[0].Ammo == ammoAfterFirst, $"aimSalvoDelay holds second ranging salvo: {shooter.Guns[0].Ammo} vs {ammoAfterFirst}");

        // Once 5s elapses, the second ranging salvo fires and pushes aim >= 1.0 (locked).
        for (int i = 0; i < 10; i++) sim.NextTick();
        Assert(shooter.Guns[0].Ammo < ammoAfterFirst && shooter.Guns[0].AimProgress >= 1f,
            $"second ranging salvo fires after aimSalvoDelay and locks: ammo={shooter.Guns[0].Ammo} aim={shooter.Guns[0].AimProgress}");

        // Once locked, the gun fires again at its normal reload rate (1s), ignoring aimSalvoDelay (5s).
        int ammoAtLock = shooter.Guns[0].Ammo;
        for (int i = 0; i < 10; i++) sim.NextTick();
        Assert(shooter.Guns[0].Ammo < ammoAtLock, "locked gun bypasses aimSalvoDelay and fires on normal reload");
    }

    private static void TestAccuracyFactors()
    {
        var p = ParamValues();
        p["long_range_start"] = "-1500";
        p["long_range_end"] = "48000";
        var rules = new BattleRules(new ParamStore(p), Table());
        var gun = Gun("acc", caliberInch: 12f, damageMod: 1f, hitChanceMult: 1f, k: 0.0000001f, b: 1f,
            ammo: 100, muzzleVelocity: 800f, rangeMeters: 20000f, penetration: 1f, fireRate: 10f);
        var type = ShipType("bb", gunDamage: 1f, torpedoDamage: 1f);
        var armor = new ArmorScheme(BeltInches: 10f, DeckInches: 2f);
        BattleGunSpec BaseGun() => new("g", gun, 1, 3, true, 0f, 0f, 0f, 180f);
        BattleShipSpec Boat(BattleGunSpec gunSpec, float techAcc, float longTech, float longTower) => Battleship(
            "a", 0, type, 30_000f, armor, new[] { gunSpec }) with
        {
            TechnologyAccuracy = techAcc,
            LongRangeTech = longTech,
            AccuracyLong = longTower,
        };

        static float Chance(BattleRules rules, BattleShipSpec spec)
        {
            var sim = new BattleSimulation(rules, 7ul) { AutoOrders = false };
            var shooter = sim.AddShip(spec, 0f, 0f, 0f, 0f);
            var target = sim.AddShip(BoatTarget(spec), 8_000f, 0f, 0f, 0f);
            shooter.Guns[0].AimProgress = 100_000f;
            return sim.HitChance(shooter, shooter.Guns[0].Spec, target, 8_000f);
        }

        static BattleShipSpec BoatTarget(BattleShipSpec spec) => Battleship(
            "b", 1, spec.Type, 30_000f, spec.Armor, Array.Empty<BattleGunSpec>());

        float plain = Chance(rules, Boat(BaseGun(), 1f, 1f, 1f));
        var boostedGun = BaseGun() with { TurretAccuracy = 0.85f };
        float boosted = Chance(rules, Boat(boostedGun, 1.39f, 1.44f, 1.44f));
        float t = (8_000f + 1_500f) / (48_000f + 1_500f);
        float expectedLong = 1f + ((1.44f - 1f) + (1.44f - 1f)) * t;
        float expected = 1.39f * 0.85f * expectedLong;
        Close(boosted / plain, expected, 2e-2f, "long-range, technology and turret accuracy factors multiply the hit chance");
    }
}
