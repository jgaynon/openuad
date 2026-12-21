using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core.Tests;

/// <summary>Checks that a resolved fleet battle feeds back into the campaign fleets.</summary>
internal static class FleetBattleTests
{
    public static IEnumerable<(string Name, Action Body)> All()
    {
        yield return ("BattleResolver is deterministic and reports every ship", Deterministic);
        yield return ("A ship's battle spec can be replaced in the fleet or the shipyard", ReplacesSpecs);
        yield return ("ResolveFleetBattle removes sunk ships and wears down survivors", AppliesLosses);
        yield return ("A campaign turn fights and applies fleet battles", CampaignTurnFightsBattles);
        yield return ("A tactical engagement commits once to the exact ships and awards wartime points", TacticalCampaignHandoff);
        yield return ("A fleet engagement can be cancelled before it starts and resolves at its time limit", TacticalTimeoutAndCancel);
        yield return ("FleetEngagement.Resolve bounds non-finite maxSeconds", ResolveBounded);
        yield return ("Convoy battle results track total and lost transport cargo tonnage", ConvoyCargoTracking);
        yield return ("A strong fleet beats a weak one", Lopsided);
        yield return ("No battle without ships on both sides", NoFleets);
        yield return ("Ships burn fuel in battle by throttle and size, and the campaign keeps what is left", BattleFuel);
        yield return ("A side may leave once no enemy in sight is within its guns' reach, after half an hour", LeaveBattle);
        yield return ("Campaign battles roll their weather from the battle seed when the campaign has the table", CampaignBattleWeather);
        yield return ("Computer nations take their personalities from the players table and bring them to battle", NationPersonalities);
        yield return ("Without the historical AI, computer nations take random personalities among those marked random", RandomPersonalities);
        yield return ("A new campaign may start in any decade as any enabled major power", NewCampaignChoices);
        yield return ("A nation's designs list each plan among its ships afloat and on order once", NationDesigns);
        yield return ("Crew training levels come from the table, least trained first", TrainingLevels);
        yield return ("Crews train each month by the training budget, up to a ceiling", MonthlyCrewTraining);
        yield return ("Ships short of crew are laid up and refilled from the crew pool", CrewReplenishment);
        yield return ("Campaign battle types come from the table, leaving out kinds OpenUAD cannot stage", BattleTypeTable);
        yield return ("A campaign battle draws a type that decides each side's ships and the starting range", BattleTypePlans);
        yield return ("A campaign turn fights the drawn battle type's ships at its range", BattleTypeCampaign);
        yield return ("Battle objectives decide typed battles as the original's checks do", BattleObjectiveRules);
    }

    internal static BattleRules Rules() => new(
        new ParamStore(new Dictionary<string, string>
        {
            ["section_damage_gun"] = "1035",
            ["ap_damage_mod"] = "1",
            ["he_damage_mod"] = "1.66",
            ["section_damage_torpedo"] = "1750",
            ["section_fire_chance_gun"] = "8",
            ["section_fire_chance_torpedo"] = "15",
            ["section_flooding_chance_gun"] = "0.25",
            ["section_flooding_chance_torpedo"] = "10",
            ["structure_sink"] = "100",
            ["fire_sink"] = "95",
            ["flooding_sink"] = "85",
            ["damage_section_spread_mod"] = "0.975",
            ["over_penetration_threshold"] = "2",
            ["over_penetration_min_armor"] = "12.7",
            ["armor_damage_threshold"] = "0.603",
            ["armor_damage"] = "0.42",
            ["over_penetration"] = "0.32",
            ["no_ricochet_threshold"] = "1.5",
            ["ricochet_angle_from"] = "30",
            ["ricochet_angle_to"] = "50",
            ["ricochet_chance"] = "55",
            ["main_gun_ricochet_chance"] = "75",
        }),
        new PenetrationTable(new[]
        {
            new PenetrationRow(1f, Enumerable.Repeat(1f, 11).ToArray(), Enumerable.Repeat(1f, 9).ToArray()),
        }));

    private static GunSpec Gun(string name, float caliber, float damageMod, float fireRate) =>
        new(name, caliber, damageMod, 1f, 1f)
        {
            Ammo = 500,
            Marks = new[] { new GunMark(0f, fireRate, 100f, 800f, 12000f, 1f, 1f) },
        };

    internal static FleetShip Ship(string name, int side, float caliber, float damageMod, float armorInches)
    {
        var type = new ShipTypeSpec("bb", "Battleship", 4f, 3f, 0.00002f, 1e-16f, 0f, 0f, 0f) { GunDamageTaken = 1f };
        var armor = new ArmorScheme(BeltInches: armorInches, DeckInches: armorInches * 0.5f);
        var guns = new[]
        {
            new BattleGunSpec("a", Gun("g", caliber, damageMod, 12f), 1, 3, true, 0f, 20f, 0f, 180f),
            new BattleGunSpec("b", Gun("g", caliber, damageMod, 12f), 1, 3, true, 0f, -20f, 0f, 180f),
        };
        return new FleetShip(name, "bb", new BattleShipSpec(name, side, type, 30000f, 180f, 25f, 22f, armor, -50f, 50f, guns));
    }

    private static void Deterministic()
    {
        var rules = Rules();
        var a = new[] { Ship("A", 0, 12f, 1f, 2f) };
        var b = new[] { Ship("B", 1, 12f, 1f, 2f) };
        var one = BattleResolver.Resolve(rules, a, b, 4000f, 99, maxSeconds: 900f);
        var two = BattleResolver.Resolve(rules, a, b, 4000f, 99, maxSeconds: 900f);
        Assert(one.Winner == two.Winner && one.Duration == two.Duration, "the same seed must give the same battle");
        Assert(one.Ships.Count == 2, "every ship must be reported");
        Assert(one.Ships.Select(s => s.Side).OrderBy(x => x).SequenceEqual(new[] { 0, 1 }), "ships must keep their sides");

        // Two against two: the resolver assigns each fleet its own side, whatever side the spec was built with.
        var mixed = BattleResolver.Resolve(rules,
            new[] { Ship("A1", 0, 12f, 1f, 2f), Ship("A2", 0, 12f, 1f, 2f) },
            new[] { Ship("B1", 7, 12f, 1f, 2f), Ship("B2", 7, 12f, 1f, 2f) }, 4000f, 3, maxSeconds: 900f);
        Assert(mixed.Ships.Count == 4, "four ships must fight");
        Assert(mixed.Ships.Count(s => s.Side == 0) == 2 && mixed.Ships.Count(s => s.Side == 1) == 2,
            "the resolver must give each fleet its own side");
        Assert(one.Ships.All(s => s.DamageTaken >= 0f && s.DamageShare >= 0f), "damage must be reported");
    }

    private static void AppliesLosses()
    {
        var rules = Rules();
        var sim = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string>()));
        var britain = new NationState("britain", "Britain", true, 1000, 1000);
        var germany = new NationState("germany", "Germany", false, 1000, 1000);
        // A gun-armed battleship against a nearly unarmed one: the second should sink.
        britain.Fleet.Add(Ship("Strong", 0, 14f, 2f, 8f));
        germany.Fleet.Add(Ship("Weak", 1, 2f, 0.05f, 0.2f));

        var result = sim.ResolveFleetBattle(britain, germany, rules, 3000f, 7);
        Assert(result is not null, "a battle between two non-empty fleets must resolve");
        var sunk = result!.Sunk.ToList();
        Assert(sunk.Count >= 1 && sunk.All(s => s.Side == 1), "the weak ship should sink");
        Assert(germany.Fleet.Count == 0, "the sunk ship must leave the German fleet");
        Assert(britain.Fleet.Count == 1 && !britain.Fleet[0].IsSunk, "the strong ship survives");
        Assert(britain.Fleet[0].Condition <= 1f, "survivors keep their condition");

        // Repairs raise a survivor's condition over the next turns.
        float worn = britain.Fleet[0].Condition;
        britain.Fleet[0] = britain.Fleet[0] with { Condition = MathF.Min(worn, 0.4f) };
        float before = britain.Fleet[0].Condition;
        sim.Nations.Add(britain);
        sim.Nations.Add(germany);
        sim.NextTurn();
        Assert(britain.Fleet[0].Condition > before, "a survivor must repair over a turn");
    }

    private static void CampaignTurnFightsBattles()
    {
        var rules = Rules();
        var sim = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string>()))
        {
            BattleRules = rules,
        };
        var britain = new NationState("britain", "Britain", true, 1000, 1000);
        var germany = new NationState("germany", "Germany", false, 1000, 1000);
        sim.Nations.Add(britain);
        sim.Nations.Add(germany);
        var war = new DiplomaticRelation("britain", "germany") { AtWar = true };
        sim.Relations.Add(war);
        britain.Fleet.Add(Ship("Strong", 0, 14f, 2f, 8f));
        germany.Fleet.Add(Ship("Weak", 1, 2f, 0.05f, 0.2f));

        var summary = sim.NextTurn();
        Assert(summary.Battles.Count == 1, $"expected one battle, got {summary.Battles.Count}");
        var (attacker, defender, result) = summary.Battles[0];
        Assert(attacker == "britain" && defender == "germany", "the battle must name both nations");
        Assert(result.Winner == 0, $"Britain should win, got {result.Winner}");
        Assert(germany.Fleet.Count == 0, "Germany lost its only ship");
        Assert(war.VictoryPointsA > 0f, "a win awards victory points");
        var strong = result.Ships.Single(s => s.Side == 0);
        Assert(strong.DamageDealt > 0f, $"the winner is credited with damage: {strong.DamageDealt}");
        float expected = Math.Clamp(CampaignSimulation.BattleExperience(strong.DamageDealt, strong.DamageTaken, strong.CrewLost, false, sim.Params), 0f, 100f);
        Assert(expected > 0f, $"the winner learns from the battle: {expected}");
        float trained = CampaignSimulation.CrewTrainingOf(britain.Fleet[0]);
        // The month's training follows the battle, so the result is the battle's lesson, then the month's change.
        var roll = CampaignSimulation.CrewRandom("britain", sim.CurrentTurn, sim.RandomSeed).NextFloat();
        Assert(MathF.Abs(trained - CampaignSimulation.TrainedCrew(expected, 0.25f, false, roll, sim.Params)) < 1e-4f,
            $"the battle's lesson reaches the crew: {trained} from {expected}");

        // Without battle rules, a war turn fights nothing.
        var quiet = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string>()));
        quiet.Nations.Add(new NationState("a", "A", true, 0, 0));
        quiet.Nations.Add(new NationState("b", "B", false, 0, 0));
        quiet.Relations.Add(new DiplomaticRelation("a", "b") { AtWar = true });
        Assert(quiet.NextTurn().Battles.Count == 0, "no battle rules, no battle");
    }

    private static void Lopsided()
    {
        var rules = Rules();
        var strong = Enumerable.Range(0, 3).Select(i => Ship($"S{i}", 0, 14f, 2f, 8f)).ToArray();
        var weak = Enumerable.Range(0, 2).Select(i => Ship($"W{i}", 1, 3f, 0.1f, 0.3f)).ToArray();
        var result = BattleResolver.Resolve(rules, strong, weak, 3000f, 5, maxSeconds: 1800f);
        Assert(result.Winner == 0, $"the strong fleet should win, got {result.Winner}");
        Assert(result.Sunk.All(s => s.Side == 1), "only the weak side loses ships");
    }

    // Invented rows: two stageable battles and one of each kind of row that must be left out.
    private static IReadOnlyList<CampaignBattleType> BattleTypeRows() =>
        CampaignBattleType.FromGameData(new LoadedGameData(new Dictionary<string, CsvTable>
        {
            ["battleTypeEx"] = UadCsvParser.ParseVanilla("battleTypeEx", (
                "@name,BattleType,ProbabilityWeight,ShipTypesAttacker,ShipTypesDefender,MinShipsAttacker,MaxShipsAttacker,MinShipsDefender,MaxShipsDefender,EngageDistanceMin,EngageDistanceMax,NeedSwap,ObjectivesAttacker,ObjectivesDefender,Disabled,BattleDuration,MinTRDefender,MaxTRDefender\n" +
                "duel,Battle,10,BB,\"bb, dd(0;1)\",1,1,1,2,7000,9000,1,sink,\"sink, protect(100)\",,3600\n" +
                "raid,Ambush,5,dd,bb,2,3,1,1,5000,6000,1,sink,sink,\n" +
                "meet,Meeting,100,bb,bb,1,1,1,1,7000,9000,1,sink,sink,\n" +
                "convoy,Convoy,100,bb,bb,1,1,1,1,7000,9000,1,\"kill(50;tr)\",\"protect(50;tr)\",,,2,3\n" +
                "escort,Battle,100,bb,bb,1,1,1,1,7000,9000,1,\"kill(100;tr), protect(50)\",sink,\n" +
                "never,Battle,0,bb,bb,1,1,1,1,7000,9000,1,sink,sink,\n" +
                "off,Battle,100,bb,bb,1,1,1,1,7000,9000,1,sink,sink,1\n").Select(c => (byte)c).ToArray(), "battleTypeEx"),
        }, new ParamStore(new Dictionary<string, string>()), Array.Empty<string>(), Array.Empty<DataDiagnostic>()));

    private static void BattleTypeTable()
    {
        var types = BattleTypeRows();
        Assert(types.Select(t => t.Id).SequenceEqual(new[] { "duel", "raid", "convoy", "escort" }),
            $"meetings, zero weights and disabled rows are left out: {string.Join(",", types.Select(t => t.Id))}");
        var convoy = types[2];
        Assert(convoy.Kind == CampaignBattleKind.Convoy && convoy.DefenderTransports == (2, 3) && convoy.AttackerTransports == (0, 0) &&
            convoy.NeedsTransports && types[3].NeedsTransports && !types[0].NeedsTransports && !types[1].NeedsTransports,
            "convoys read each side's transports, and a type needs transports when it brings or names them");
        var duel = types[0];
        Assert(duel is { Kind: CampaignBattleKind.Battle, Weight: 10, MinAttackers: 1, MaxAttackers: 1, MaxDefenders: 2, EngageMin: 7000f, EngageMax: 9000f }
            && duel.AttackerTypes.SequenceEqual(new[] { "bb" }) && duel.DefenderTypes.SequenceEqual(new[] { "bb", "dd" }),
            "ship type lists drop their count ranges and case");
        Assert(duel.Allows(true, "BB") && !duel.Allows(true, "dd") && duel.Allows(false, "dd"), "each side has its own ship types");
        Assert(duel.AttackerObjectives.SequenceEqual(new[] { new BattleObjective(BattleObjectiveKind.Sink, 99f) }) &&
            duel.DefenderObjectives.SequenceEqual(new[] { new BattleObjective(BattleObjectiveKind.Sink, 99f), new BattleObjective(BattleObjectiveKind.Protect, 100f) }) &&
            duel.DurationSeconds == 3600f && types[1].DurationSeconds == 0f, "each side's objectives and the time limit are read");
    }

    private static void BattleTypePlans()
    {
        var types = BattleTypeRows().Where(t => !t.NeedsTransports).ToArray();
        var duel = types.Where(t => t.Id == "duel").ToArray();
        FleetShip Typed(string name, string type) => Ship(name, 0, 12f, 1f, 2f) with { ShipClass = type };
        var first = new[] { Typed("B1", "bb"), Typed("B2", "bb"), Typed("B3", "bb"), Typed("D1", "dd") };
        var second = new[] { Typed("E1", "bb"), Typed("E2", "dd"), Typed("E3", "dd"), Typed("C1", "ca") };
        var swaps = new HashSet<bool>();
        for (ulong seed = 1; seed <= 40; seed++)
        {
            var plan = CampaignBattleType.Plan(duel, first, second, seed) ?? throw new Exception($"seed {seed}: the duel fits both fleets");
            swaps.Add(plan.Swapped);
            var (attackers, defenders) = plan.Swapped ? (plan.Second, plan.First) : (plan.First, plan.Second);
            Assert(attackers.Count == 1 && attackers[0].ShipClass == "bb", $"seed {seed}: one battleship attacks");
            Assert(defenders.Count is 1 or 2 && defenders.All(s => s.ShipClass is "bb" or "dd") && defenders.Distinct().Count() == defenders.Count,
                $"seed {seed}: at most two allowed defenders, each once");
            Assert(plan.First.All(first.Contains) && plan.Second.All(second.Contains), $"seed {seed}: each fleet's ships stay on its side");
            Assert(plan.RangeMeters is >= 7000f and <= 9000f, $"seed {seed}: the range lies in the type's span: {plan.RangeMeters}");
            var again = CampaignBattleType.Plan(duel, first, second, seed)!;
            Assert(again.Swapped == plan.Swapped && again.RangeMeters == plan.RangeMeters && again.First.SequenceEqual(plan.First)
                && again.Second.SequenceEqual(plan.Second), $"seed {seed}: the draw follows the seed");
        }
        Assert(swaps.SetEquals(new[] { true, false }), "either fleet may attack");
        // The raid needs two or three destroyers against a battleship.
        var raid = types.Where(t => t.Id == "raid").ToArray();
        Assert(CampaignBattleType.Plan(raid, new[] { Typed("B", "bb") }, new[] { Typed("D", "dd") }, 3) is null,
            "too few ships of the attacker's types: no battle");
        var flotilla = new[] { Typed("D1", "dd"), Typed("D2", "dd"), Typed("D3", "dd"), Typed("D4", "dd") };
        var raided = CampaignBattleType.Plan(raid, first, flotilla, 3) ?? throw new Exception("the flotilla can raid");
        Assert(raided.Swapped && raided.Second.Count is 2 or 3 && raided.First.Count == 1 && raided.First[0].ShipClass == "bb",
            "the destroyers attack and at most three of them go");
        Assert(CampaignBattleType.Plan(duel, new[] { Typed("D", "dd") }, new[] { Typed("C", "ca") }, 1) is null, "no type fits: no battle");
        Assert(CampaignBattleType.Plan(types, new[] { Typed("C", "ca") }, new[] { Typed("C2", "ca") }, 1) is null, "no type of several fits: no battle");
        // Contradictory counts can never be met, on either side.
        var bad = duel[0] with { MinAttackers = 3, MaxAttackers = 2, AttackerTypes = Array.Empty<string>(), DefenderTypes = Array.Empty<string>() };
        Assert(CampaignBattleType.Plan(new[] { bad }, first, second, 1) is null, "a minimum above the maximum fails the attacker");
        Assert(CampaignBattleType.Plan(new[] { bad with { MinAttackers = 0, MaxAttackers = -1, MinDefenders = 3, MaxDefenders = 2 } }, first, second, 1) is null,
            "a minimum above the maximum fails the defender");
        // Draws follow the weights: the duel (10) comes up about twice as often as the raid (5) when both fit.
        var both = new[] { Typed("B1", "bb"), Typed("D1", "dd"), Typed("D2", "dd"), Typed("D3", "dd") };
        int duels = 0, raids = 0;
        for (ulong seed = 1; seed <= 600; seed++)
        {
            var id = CampaignBattleType.Plan(types, both, both, seed)?.Type.Id;
            if (id == "duel") duels++; else if (id == "raid") raids++;
        }
        Assert(duels + raids == 600 && duels > raids * 1.5 && duels < raids * 2.6, $"draws follow the weights: {duels} duels, {raids} raids");
        // A draw that does not fit is passed over for the next.
        var misfit = duel[0] with { Id = "misfit", Weight = 30, AttackerTypes = new[] { "ca" }, DefenderTypes = new[] { "ca" } };
        var fitted = new HashSet<string>();
        for (ulong seed = 1; seed <= 30; seed++)
            fitted.Add(CampaignBattleType.Plan(new[] { misfit, duel[0] }, first, second, seed)?.Type.Id ?? "none");
        Assert(fitted.SetEquals(new[] { "duel" }), $"an unfitting draw is skipped for a fitting one: {string.Join(",", fitted)}");
    }

    private static void BattleObjectiveRules()
    {
        var parsed = BattleObjectives.Parse("sink, kill(100;tr), protect(50), sink_tonnage(55), protect(75;bb), kill(), odd(3), ");
        Assert(parsed.SequenceEqual(new[]
        {
            new BattleObjective(BattleObjectiveKind.Sink, 99f), new BattleObjective(BattleObjectiveKind.Kill, 100f, "tr"),
            new BattleObjective(BattleObjectiveKind.Protect, 50f), new BattleObjective(BattleObjectiveKind.SinkTonnage, 55f),
            new BattleObjective(BattleObjectiveKind.Protect, 75f, "bb"),
        }) && BattleObjectives.Parse(null).Count == 0, $"objectives are read and unreadable ones skipped: {string.Join(" ", parsed)}");

        ObjectiveShip S(int side, string type, float tons, bool lost = false) => new(side, type, tons, lost);
        var none = Array.Empty<BattleObjective>();
        // Side 0 attacks; the main side is 0 unless said otherwise.
        BattleObjectiveSet Set(string attacker, string defender, int main = 0, int attackerSide = 0) =>
            new(attackerSide, main, BattleObjectives.Parse(attacker), BattleObjectives.Parse(defender));
        var fleet = new[] { S(0, "bb", 100f), S(0, "dd", 10f), S(1, "bb", 100f), S(1, "tr", 5f), S(1, "tr", 5f) };
        Assert(BattleObjectives.Winner(Set("sink, kill(100;tr), sink_tonnage(50)", "sink"), fleet, false) is null, "nothing met decides nothing");
        var trLost = new[] { fleet[0], fleet[1], fleet[2], S(1, "tr", 5f, true), S(1, "tr", 5f, true) };
        Assert(BattleObjectives.Winner(Set("kill(100;tr)", "sink"), trLost, false) == 0 &&
            BattleObjectives.Winner(Set("kill(100;tr)", "sink", attackerSide: 1, main: 1), trLost, false) is null &&
            BattleObjectives.Winner(Set("kill(100;dd)", "sink"), trLost, false) is null &&
            BattleObjectives.Winner(Set("kill(100;ca)", "sink"), trLost, false) is null,
            "kill counts the named class of the enemy, and no ship of the class meets nothing");
        var bigLost = new[] { fleet[0], fleet[1], S(1, "bb", 100f, true), fleet[3], fleet[4] };
        Assert(BattleObjectives.Winner(Set("sink_tonnage(90)", "sink"), bigLost, false) == 0 &&
            BattleObjectives.Winner(Set("sink_tonnage(95)", "sink"), bigLost, false) is null &&
            BattleObjectives.Winner(Set("sink_tonnage(100;bb)", "sink"), bigLost, false) == 0 &&
            BattleObjectives.Winner(Set("sink_tonnage(1;tr)", "sink"), bigLost, false) is null, "sink tonnage weighs the enemy's lost tons, of a class if named");
        var allLost = new[] { fleet[0], fleet[1], S(1, "bb", 100f, true), S(1, "tr", 5f, true), S(1, "tr", 5f, true) };
        Assert(BattleObjectives.Winner(Set("sink", "sink", main: 1, attackerSide: 0), new[] { S(0, "bb", 1f, true), S(1, "bb", 1f) }, false) == 1,
            "sink wins for the main side even when it defends");
        Assert(BattleObjectives.Winner(Set("sink", "sink"), allLost, false) == 0, "sink wins for the main side");
        // A failed protect only counts when time is up, and then the attacker wins.
        var ownLost = new[] { S(0, "bb", 100f, true), fleet[1], fleet[2], fleet[3], fleet[4] };
        Assert(BattleObjectives.Winner(Set("sink, protect(100)", "sink"), ownLost, false) is null, "a failed protect does not end the battle");
        Assert(BattleObjectives.Winner(Set("sink", "sink, protect(100)", main: 0, attackerSide: 1), ownLost, true) == 1 &&
            BattleObjectives.Winner(Set("sink", "sink, protect(50)", main: 0, attackerSide: 1), ownLost, true) is null &&
            BattleObjectives.Winner(Set("sink", "sink", main: 0, attackerSide: 1), ownLost, true) is null,
            "when time is up a failed protect gives the attacker the win; a kept one, or none, decides nothing");
        Assert(BattleObjectives.Protected(BattleObjectives.Parse("protect(100;bb), protect(50)"), ownLost, 0) &&
            !BattleObjectives.Protected(BattleObjectives.Parse("protect(100;bb)"), ownLost, 0) &&
            BattleObjectives.Protected(none, ownLost, 0), "one protect kept is enough");
        var oneOfFive = Enumerable.Range(0, 5).Select(i => S(0, "dd", 1f, lost: i > 0)).ToArray();
        Assert(BattleObjectives.Protected(BattleObjectives.Parse("protect(20)"), oneOfFive, 0) &&
            !BattleObjectives.Protected(BattleObjectives.Parse("protect(21)"), oneOfFive, 0), "one of five kept meets exactly 20%");
        var fractional = new[] { S(0, "bb", 1f), S(1, "bb", 1002f, true), S(1, "bb", 8998f) };
        Assert(BattleObjectives.Winner(Set("sink_tonnage(10.02)", "sink"), fractional, false) == 0 &&
            BattleObjectives.Winner(Set("sink_tonnage(10.03)", "sink"), fractional, false) is null, "1,002 of 10,000 tons meets exactly 10.02%");
        Assert(BattleObjectives.Protected(BattleObjectives.Parse("protect(100;bb)"), new[] { S(0, "BB", 1f) }, 0) &&
            BattleObjectives.Winner(Set("kill(100;Bb)", "sink"), new[] { S(0, "bb", 1f), S(1, "BB", 1f, true) }, false) == 0 &&
            BattleObjectives.Winner(Set("sink_tonnage(100;bB)", "sink"), new[] { S(0, "bb", 1f), S(1, "BB", 1f, true) }, false) == 0,
            "ship classes match in any case, as battle eligibility does");

        // An engagement ends as soon as the objectives decide it, and its time limit comes from the type.
        var rules = Rules();
        FleetShip Hull(string name, int side) => Ship(name, side, 4f, 0.1f, 0.1f) with { ShipClass = "bb" };
        var engagement = BattleResolver.Start(rules, new[] { Hull("A", 0) }, new[] { Hull("B1", 1), Hull("B2", 1) }, 20000f, 3);
        engagement.Objectives = new BattleObjectiveSet(0, 0, BattleObjectives.Parse("sink_tonnage(40)"), none);
        var victim = engagement.Simulation.Ships[1];
        engagement.Simulation.DamageShip(victim, 0, 1e9f);
        while (engagement.Result is null && engagement.Simulation.Time < 60f) engagement.Step();
        Assert(victim.IsSunk && engagement.Result is { Winner: 0 } r && r.Duration < 60f && engagement.Simulation.Ships[2].IsSunk == false,
            $"meeting sink tonnage ends the battle for the attacker: {engagement.Result?.Winner} {engagement.Result?.Duration}");
        var timed = BattleResolver.Start(rules, new[] { Hull("A", 0) }, new[] { Hull("B1", 1), Hull("B2", 1) }, 20000f, 3);
        timed.Objectives = new BattleObjectiveSet(0, 1, none, BattleObjectives.Parse("sink, protect(100)"), 30f);
        timed.Simulation.DamageShip(timed.Simulation.Ships[1], 0, 1e9f);
        var timedResult = timed.Resolve();
        Assert(timedResult.Winner == 0 && timedResult.Duration is >= 30f and < 31f,
            $"at the type's time limit the defender's lost protect gives the attacker the win: {timedResult.Winner} {timedResult.Duration}");
        // Objectives given at the start count even when the battle has no time at all.
        var instant = BattleResolver.Start(rules, new[] { Hull("A", 0) }, new[] { Hull("B", 1) }, 20000f, 3, 0f,
            objectives: new BattleObjectiveSet(0, 1, none, BattleObjectives.Parse("protect(100;dd)")));
        Assert(instant.Result is { Winner: 0 }, $"a defender with nothing of the class to protect loses at once when time is up: {instant.Result?.Winner}");
        // A battle that stalls with both fleets afloat is over as if its time were up, so the objectives still decide.
        // Unarmed fleets, one ship lost on each side: the simulation alone would call it a draw.
        FleetShip Unarmed(string name, int side) => Hull(name, side) with { Spec = Hull(name, side).Spec with { Guns = Array.Empty<BattleGunSpec>(), Torpedoes = Array.Empty<TorpedoTubeSpec>() } };
        BattleObjectiveSet? DefenderProtects(bool on) => on ? new BattleObjectiveSet(0, 1, none, BattleObjectives.Parse("protect(100)")) : null;
        FleetBattleResult Stall(bool objectives)
        {
            var stalled = BattleResolver.Start(rules, new[] { Unarmed("A1", 0), Unarmed("A2", 0) }, new[] { Unarmed("B1", 1), Unarmed("B2", 1) }, 30000f, 3,
                objectives: DefenderProtects(objectives));
            stalled.Simulation.DamageShip(stalled.Simulation.Ships[0], 0, 1e9f);
            stalled.Simulation.DamageShip(stalled.Simulation.Ships[2], 0, 1e9f);
            var result = stalled.Resolve();
            Assert(!stalled.Simulation.Ships[1].IsSunk && !stalled.Simulation.Ships[3].IsSunk && result.Duration < BattleResolver.DefaultMaxSeconds,
                $"both fleets stay afloat and the battle stalls early: {result.Duration}");
            return result;
        }
        Assert(Stall(false).Winner == -1 && Stall(true).Winner == 0,
            $"a stalemate still gives a failed protect's attacker the win: {Stall(false).Winner} {Stall(true).Winner}");
    }

    private static void BattleTypeCampaign()
    {
        var rules = Rules();
        var campaign = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string>())) { BattleRules = rules };
        var player = new NationState("player", "Player", true, 1000, 1000);
        var rival = new NationState("rival", "Rival", false, 1000, 1000);
        campaign.Nations.AddRange(new[] { player, rival });
        campaign.Relations.Add(new DiplomaticRelation(player.Id, rival.Id) { AtWar = true });
        player.Fleet.AddRange(new[] { Ship("P1", 0, 12f, 1f, 2f), Ship("P2", 0, 12f, 1f, 2f), Ship("P3", 0, 12f, 1f, 2f) });
        rival.Fleet.AddRange(new[] { Ship("R1", 1, 12f, 1f, 2f), Ship("R2", 1, 12f, 1f, 2f) });
        campaign.BattleTypes = BattleTypeRows().Where(t => t.Id == "duel").Select(t => t with { EngageMin = 5300f, EngageMax = 5300f }).ToArray();
        Assert(campaign.BeginInteractiveTurn() is null && campaign.PendingWartimeEncounter is { } offer, "the war brings an encounter");
        offer = campaign.PendingWartimeEncounter!;
        Assert(offer.BattleType?.Id == "duel" && offer.AvailableShips.Count is 1 or 2 && offer.OpposingShips.Count is 1 or 2
            && offer.AvailableShips.Count + offer.OpposingShips.Count == 3, $"the duel decides who comes: {offer.AvailableShips.Count} against {offer.OpposingShips.Count}");
        var engagement = campaign.BeginWartimeBattle(offer.AvailableShips);
        (float X, float Z) Centre(int side)
        {
            var ships = engagement.Simulation.Ships.Where(s => s.Spec.Side == side).ToArray();
            return (ships.Average(s => s.X), ships.Average(s => s.Z));
        }
        var (c0, c1) = (Centre(0), Centre(1));
        float distance = MathF.Sqrt(MathF.Pow(c0.X - c1.X, 2) + MathF.Pow(c0.Z - c1.Z, 2));
        Assert(engagement.BattleType?.Id == "duel" && MathF.Abs(distance - 5300f) < 1f, $"the fleets' centres start the type's range apart: {distance}");
        Assert(offer.AttackerId is "player" or "rival" && engagement.Objectives is { MainSide: 0, TimeLimitSeconds: 3600f } set &&
            set.AttackerSide == (offer.AttackerId == "player" ? 0 : 1) &&
            ReferenceEquals(set.Attacker, offer.BattleType!.AttackerObjectives) && ReferenceEquals(set.Defender, offer.BattleType.DefenderObjectives),
            $"the battle checks the player's objectives, knowing who attacks: {offer.AttackerId} {engagement.Objectives}");
        // The duel's attacker brings one battleship and the defender two ships, so the counts show who attacks.
        Assert(offer.AttackerId == (offer.AvailableShips.Count == 1 ? "player" : "rival"),
            $"the attacker is the side the type drew as attacker: {offer.AttackerId} with {offer.AvailableShips.Count} ships");

        // A convoy needs transports: without a factory it is never drawn; with one, the defender brings two or three,
        // which retreat from the start and are not written back to any fleet.
        var convoyOnly = BattleTypeRows().Where(t => t.Id == "convoy").Select(t => t with { EngageMin = 5300f, EngageMax = 5300f }).ToArray();
        CampaignSimulation Convoy(bool factory)
        {
            var sim = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string>())) { BattleRules = rules, BattleTypes = convoyOnly };
            var (x, y) = (new NationState("x", "X", false, 1000, 1000), new NationState("y", "Y", false, 1000, 1000));
            sim.Nations.AddRange(new[] { x, y });
            sim.Relations.Add(new DiplomaticRelation(x.Id, y.Id) { AtWar = true });
            x.Fleet.Add(Ship("X1", 0, 12f, 1f, 2f));
            y.Fleet.Add(Ship("Y1", 1, 12f, 1f, 2f));
            if (factory) sim.TransportFactory = (nation, i, random) => Ship($"{nation.Id} transport {i}", 0, 4f, 0.1f, 0.1f);
            return sim;
        }
        Assert(Convoy(false).NextTurn().Battles.Count == 0, "without transports a convoy is never drawn");
        var convoySim = Convoy(true);
        var convoyTurn = convoySim.NextTurn();
        Assert(convoyTurn.Battles.Count == 1 && convoyTurn.Battles[0].Result is { } convoyResult, "with a factory the convoy is fought");
        var transports = convoyTurn.Battles[0].Result.Ships.Where(s => s.Name.Contains("transport")).ToArray();
        Assert(transports.Length is 2 or 3 && transports.Select(s => s.Side).Distinct().Count() == 1,
            $"the defender brings its transports: {transports.Length}");
        Assert(convoySim.Nations.All(n => n.Fleet.All(s => !s.Name.Contains("transport"))), "transports are not written back to a fleet");

        // The factory's per-transport lottery replays: the same battle seed draws the same numbers, and every draw
        // stays inside [0, 1).
        List<float> LotteryDraws()
        {
            var seen = new List<float>();
            var replay = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string>()))
            { BattleRules = rules, BattleTypes = convoyOnly };
            var (rx, ry) = (new NationState("x", "X", false, 1000, 1000), new NationState("y", "Y", false, 1000, 1000));
            replay.Nations.AddRange(new[] { rx, ry });
            replay.Relations.Add(new DiplomaticRelation(rx.Id, ry.Id) { AtWar = true });
            rx.Fleet.Add(Ship("X1", 0, 12f, 1f, 2f));
            ry.Fleet.Add(Ship("Y1", 1, 12f, 1f, 2f));
            replay.TransportFactory = (nation, i, random) => { seen.Add(random.NextFloat()); return Ship($"{nation.Id} transport {i}", 0, 4f, 0.1f, 0.1f); };
            replay.NextTurn();
            return seen;
        }
        var draws = LotteryDraws();
        Assert(draws.Count > 0 && draws.SequenceEqual(LotteryDraws()),
            $"the same battle seed replays the same transport lotteries: {string.Join(",", draws)}");
        Assert(draws.All(d => d >= 0f && d < 1f), "transport draws stay inside [0, 1)");

        // A war whose fleets no type fits brings no battle.
        var other = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string>())) { BattleRules = rules };
        var a = new NationState("a", "A", false, 1000, 1000);
        var b = new NationState("b", "B", false, 1000, 1000);
        other.Nations.AddRange(new[] { a, b });
        other.Relations.Add(new DiplomaticRelation(a.Id, b.Id) { AtWar = true });
        a.Fleet.Add(Ship("A1", 0, 12f, 1f, 2f) with { ShipClass = "ca" });
        b.Fleet.Add(Ship("B1", 1, 12f, 1f, 2f) with { ShipClass = "ca" });
        other.BattleTypes = campaign.BattleTypes;
        Assert(other.NextTurn().Battles.Count == 0, "no type fits two cruisers, so they do not fight");
        other.BattleTypes = Array.Empty<CampaignBattleType>();
        Assert(other.NextTurn().Battles.Count == 0, "an empty type table brings no battles");
        other.BattleTypes = null;
        Assert(other.NextTurn().Battles.Count == 1, "without battle types every meeting is fought");
    }

    private static void CrewReplenishment()
    {
        var p = new ParamStore(new Dictionary<string, string> { ["min_crew_threshold"] = "0.3" });
        SavedVesselState State(SavedVesselStatus status, float share, float repair = 100f) =>
            new(status, null, null, null, null, null, repair) { CrewPercent = share };
        foreach (float share in new[] { 0.2f, 0.25f })
            Assert(CampaignSimulation.CheckLowCrew(State(SavedVesselStatus.InPort, share), p).Status == SavedVesselStatus.LowCrew &&
                CampaignSimulation.CheckLowCrew(State(SavedVesselStatus.Repairing, share), p).Status == SavedVesselStatus.LowCrew,
                $"{share} of the crew is too few to sail");
        Assert(CampaignSimulation.CheckLowCrew(State(SavedVesselStatus.InPort, 0.3f), p).Status == SavedVesselStatus.InPort,
            "exactly the threshold is enough");
        Assert(CampaignSimulation.CheckLowCrew(State(SavedVesselStatus.Sunk, 0.1f), p).Status == SavedVesselStatus.Sunk &&
            CampaignSimulation.CheckLowCrew(State(SavedVesselStatus.Mothballed, 0f), p).Status == SavedVesselStatus.Mothballed,
            "sunk and mothballed ships are not laid up for want of crew");
        Assert(CampaignSimulation.CheckLowCrew(State(SavedVesselStatus.LowCrew, 1f), p).Status == SavedVesselStatus.InPort &&
            CampaignSimulation.CheckLowCrew(State(SavedVesselStatus.LowCrew, 1f, 40f), p).Status == SavedVesselStatus.Repairing,
            "a ship that has its crew back returns to port, or to its repairs");
        Assert(CampaignSimulation.CheckLowCrew(State(SavedVesselStatus.Mothballed, 1f), p) is { Status: SavedVesselStatus.Commissioning, RepairProgress: 0f },
            "a mothballed ship with a crew starts commissioning");

        CampaignSimulation Campaign(int pool)
        {
            var sim = new CampaignSimulation(1900, CampaignDifficulty.Normal, p);
            sim.Nations.Add(new NationState("n", "N", true, 1000, 1000)
            {
                ImportedEconomy = new SavedEconomyInputs(0, 0, 0, 0, 0, 1, 0, 0, false) { CrewPool = pool, AverageCrewPoolTraining = 50f },
            });
            var spec = Ship("s", 0, 10f, 1f, 5f).Spec with { TotalCrew = 1000f };
            sim.Nations[0].Fleet.Add(new FleetShip("port", "c", spec) { ImportedState = State(SavedVesselStatus.InPort, 0.6f) with { CrewTraining = 10f } });
            sim.Nations[0].Fleet.Add(new FleetShip("short", "c", spec) { ImportedState = State(SavedVesselStatus.InPort, 0.1f) with { CrewTraining = 10f } });
            sim.Nations[0].Fleet.Add(new FleetShip("sea", "c", spec) { ImportedState = State(SavedVesselStatus.AtSea, 0.6f) with { CrewTraining = 10f } });
            sim.Nations[0].Fleet.Add(new FleetShip("adrift", "c", spec) { ImportedState = State(SavedVesselStatus.AtSea, 0.1f) with { CrewTraining = 10f } });
            sim.Nations[0].Fleet.Add(new FleetShip("slip", "c", spec) { ImportedState = State(SavedVesselStatus.Building, 0f, 0f) with { CrewTraining = 0f } });
            return sim;
        }
        var full = Campaign(5000);
        full.NextTurn();
        var fleet = full.Nations[0].Fleet;
        for (int month = 0; month < 2; month++)
        {
            Assert(fleet[3].ImportedState is { Status: SavedVesselStatus.AtSea, CrewPercent: 0.1f } && !full.IsDeployable(fleet[3]) &&
                fleet[2].ImportedState is { Status: SavedVesselStatus.AtSea, CrewPercent: 0.6f } && full.IsDeployable(fleet[2]),
                $"ships at sea keep their status and crew until they dock, and one short of crew is not sent to battle ({month})");
            Assert(fleet[4].ImportedState is { Status: SavedVesselStatus.Building, CrewPercent: 0f }, $"a ship on the slip is not crewed ({month})");
            if (month == 0) full.NextTurn();
        }
        Assert(fleet[0].ImportedState is { Status: SavedVesselStatus.InPort, CrewPercent: 1f } && fleet[1].ImportedState is { Status: SavedVesselStatus.InPort, CrewPercent: 1f } &&
            full.Nations[0].ImportedEconomy?.CrewPool == 5000 - 400 - 1000,
            $"the ship in port takes its missing 400 men, the laid-up one a full 1,000, the one at sea none: {full.Nations[0].ImportedEconomy?.CrewPool} " +
            string.Join(" ", fleet.Select(s => $"{s.ImportedState?.Status}/{s.ImportedState?.CrewPercent}")));
        // Training blends towards the pool's by the share of new men, then the month's training follows; budgets here
        // are too small to train, so both only slip from the blended value.
        Assert(CampaignSimulation.CrewTrainingOf(fleet[0]) is > 20f and <= 26f && CampaignSimulation.CrewTrainingOf(fleet[1]) is > 44f and <= 50f,
            $"new men bring the pool's training: {CampaignSimulation.CrewTrainingOf(fleet[0])} {CampaignSimulation.CrewTrainingOf(fleet[1])}");
        // A fractional shortfall leaves a sliver after rounding, which the next month tops up with one man; then no more.
        var odd = Campaign(5000);
        odd.Nations[0].Fleet[0] = odd.Nations[0].Fleet[0] with { ImportedState = odd.Nations[0].Fleet[0].ImportedState! with { CrewPercent = 0.59975f } };
        odd.NextTurn();
        int afterFirst = odd.Nations[0].ImportedEconomy!.CrewPool!.Value;
        float sliver = odd.Nations[0].Fleet[0].ImportedState!.CrewPercent!.Value;
        odd.NextTurn();
        int afterSecond = odd.Nations[0].ImportedEconomy!.CrewPool!.Value;
        odd.NextTurn();
        Assert(sliver is > 0.999f and < 1f && afterFirst == 5000 - 400 - 1000 && afterSecond == afterFirst - 1 &&
            odd.Nations[0].Fleet[0].ImportedState?.CrewPercent == 1f && odd.Nations[0].ImportedEconomy?.CrewPool == afterSecond,
            $"the sliver costs one man, then a full ship takes none: {sliver} {afterFirst} {afterSecond} {odd.Nations[0].ImportedEconomy?.CrewPool}");
        var empty = Campaign(400);
        empty.NextTurn();
        Assert(empty.Nations[0].Fleet[0].ImportedState?.CrewPercent == 0.6f && empty.Nations[0].Fleet[1].ImportedState?.Status == SavedVesselStatus.LowCrew &&
            empty.Nations[0].ImportedEconomy?.CrewPool == 400, "a pool no larger than the need gives nothing");
        Assert(!empty.Nations[0].Fleet[1].IsAvailable && !empty.IsDeployable(empty.Nations[0].Fleet[1]), "a ship short of crew cannot be sent to battle");
        var folder = Directory.CreateTempSubdirectory("openuad-crew-");
        try
        {
            string path = Path.Combine(folder.FullName, "crew.openuad");
            OpenUadCampaignSave.Write(path, empty);
            var loaded = OpenUadCampaignSave.Read(path, empty.Params, empty.BattleRules);
            Assert(loaded.Nations[0].Fleet[1].ImportedState is { Status: SavedVesselStatus.LowCrew, CrewPercent: 0.1f } &&
                loaded.Nations[0].Fleet[3].ImportedState is { Status: SavedVesselStatus.AtSea, CrewPercent: 0.1f } &&
                !loaded.IsDeployable(loaded.Nations[0].Fleet[3]), "a crew shortage survives a save");
        }
        finally { folder.Delete(true); }
    }

    private static void MonthlyCrewTraining()
    {
        var battle = new ParamStore(new Dictionary<string, string>
        {
            ["ship_enemy_damage_training_modifier"] = "0.01", ["ship_own_damage_training_modifier"] = "0.005",
            ["ship_crew_loses_training_modifier"] = "0.2", ["battle_training_points_min"] = "-30", ["battle_training_points_max"] = "20",
            ["limited_training_modifier"] = "0.25",
        });
        Assert(MathF.Abs(CampaignSimulation.BattleExperience(1000f, 400f, 10f, false, battle) - (10f - 2f - 2f)) < 1e-4f,
            "damage done teaches, damage taken and crew lost unteach");
        Assert(CampaignSimulation.BattleExperience(1e6f, 0f, 0f, false, battle) == 20f &&
            CampaignSimulation.BattleExperience(0f, 1e6f, 0f, false, battle) == -30f, "a battle's lesson has limits");
        Assert(CampaignSimulation.BattleExperience(1e6f, 0f, 0f, true, battle) == 5f, "a ship in the limited role learns less");
        Assert(CampaignSimulation.BattleExperience(float.NaN, 0f, 0f, false, battle) == 0f, "an unknown amount teaches nothing");

        var p = new ParamStore(new Dictionary<string, string>
            { ["min_training_points"] = "-4", ["max_training_points"] = "8", ["base_max_crew_training"] = "20" });
        static bool Near(float a, float b) => MathF.Abs(a - b) < 1e-4f;
        // Full funds and a full roll give the most; none give the least; a half roll halves the change.
        Assert(Near(CampaignSimulation.TrainedCrew(5f, 1f, false, 1f, p), 13f), "full funds gain the most");
        Assert(Near(CampaignSimulation.TrainedCrew(5f, 0f, false, 1f, p), 1f), "no funds lose the least");
        Assert(Near(CampaignSimulation.TrainedCrew(5f, 0.5f, false, 0.5f, p), 6f), "funds blend the change and the roll scales it");
        Assert(Near(CampaignSimulation.TrainedCrew(5f, 1f, true, 1f, p), 5f + 8f * 1.15f), "ships at sea train faster");
        Assert(Near(CampaignSimulation.TrainedCrew(15f, 1f, false, 1f, p), 20f), "training stops at the ceiling");
        Assert(Near(CampaignSimulation.TrainedCrew(40f, 1f, false, 1f, p), 40f), "a crew above the ceiling keeps its training");
        Assert(Near(CampaignSimulation.TrainedCrew(40f, 0f, false, 1f, p), 36f), "but still loses it without funds");
        Assert(Near(CampaignSimulation.TrainedCrew(2f, 0f, false, 1f, p), 0f) && Near(CampaignSimulation.TrainedCrew(float.NaN, 1f, false, 1f, p), 8f),
            "training stays within 0 to 100 and an unknown amount counts as none");
        Assert(Near(CampaignSimulation.TrainedCrew(5f, 1f, false, 1f, p, 1.5f), 17f) &&
            Near(CampaignSimulation.TrainedCrew(5f, 0f, false, 1f, p, 1.5f), 1f), "training efficiency raises only the most a month teaches");
        Assert(Near(CampaignSimulation.TrainedCrew(25f, 1f, false, 1f, p, 1f, 1.5f), 30f), "crew training technology raises the ceiling");

        // Researched technologies grant their effects to the whole nation.
        var techTable = UadCsvParser.ParseVanilla("technologies",
            ("@name,effect\nt1,\"training_efficiency(10), max_crew_training(50), cost(gun;5)\"\nt2,max_crew_training(25)\nt3,\n")
                .Select(c => (byte)c).ToArray(), "technologies");
        var techEffects = CampaignSimulation.TechnologyEffectsFromGameData(new LoadedGameData(
            new Dictionary<string, CsvTable> { ["technologies"] = techTable }, new ParamStore(new Dictionary<string, string>()),
            Array.Empty<string>(), Array.Empty<DataDiagnostic>()));
        Assert(techEffects.Count == 2 && techEffects["t1"].Count == 2 && techEffects["t1"]["max_crew_training"] == 50f && !techEffects.ContainsKey("t3"),
            "each technology's one-value effects are read; targeted effects and empty rows are not");
        CampaignSimulation Teched(bool table)
        {
            var sim = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string> { ["training_budget_start"] = "1" }), null, 4)
            {
                TechnologyEffects = table ? techEffects : null,
            };
            var n = new NationState("n0", "N0", true, 1000, 1000);
            n.Technologies.Add(new TechState("t1", "crew", 1900, 1, progress: 100f));
            n.Technologies.Add(new TechState("t2", "crew", 1900, 2, progress: 50f));
            n.Fleet.Add(new FleetShip("s", "c", Ship("s", 0, 10f, 1f, 5f).Spec) { CrewTraining = 25f });
            sim.Nations.Add(n);
            return sim;
        }
        var teched = Teched(true);
        Assert(Near(teched.NationTechAdd(teched.Nations[0], "training_efficiency"), 1.1f) &&
            Near(teched.NationTechAdd(teched.Nations[0], "max_crew_training"), 1.5f) &&
            Teched(false).NationTechAdd(teched.Nations[0], "max_crew_training") == 1f,
            "only researched technologies count, and without the table there are none");
        var untaught = Teched(false);
        teched.NextTurn();
        untaught.NextTurn();
        Assert(untaught.Nations[0].Fleet[0].CrewTraining == 25f && teched.Nations[0].Fleet[0].CrewTraining > 25f,
            $"technology lets crews train past the base ceiling: {untaught.Nations[0].Fleet[0].CrewTraining} {teched.Nations[0].Fleet[0].CrewTraining}");
        float techRoll = CampaignSimulation.CrewRandom("n0", teched.CurrentTurn, teched.RandomSeed).NextFloat();
        Assert(Near(teched.Nations[0].Fleet[0].CrewTraining!.Value, CampaignSimulation.TrainedCrew(25f, 1f, false, techRoll, teched.Params, 1.1f, 1.5f)),
            "the month's training takes both technology effects");

        // Each month every afloat ship trains: built ships in their spec, imported ships in their saved state.
        static CampaignSimulation Campaign(bool funded, int seed)
        {
            var values = new Dictionary<string, string>();
            if (funded) values["training_budget_start"] = "1";
            var sim = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(values), null, seed);
            sim.Nations.Add(new NationState("n0", "N0", true, 1000, 1000));
            return sim;
        }
        var campaign = Campaign(false, 3);
        var nation = campaign.Nations[0];
        var spec = Ship("built", 0, 10f, 1f, 5f).Spec;
        nation.Fleet.Add(new FleetShip("built", "c", spec));
        nation.Fleet.Add(new FleetShip("imported", "c", spec with { Name = "imported" })
            { ImportedState = new SavedVesselState(SavedVesselStatus.InPort, null, null, null, null, null, null) { CrewTraining = 10f } });
        nation.TrainingBudgetPercent = 5f;
        campaign.NextTurn();
        float built = CampaignSimulation.CrewTrainingOf(nation.Fleet[0]);
        float imported = CampaignSimulation.CrewTrainingOf(nation.Fleet[1]);
        Assert(built == 0f && imported < 10f && imported >= 10f - 5f && nation.Fleet[1].CrewTraining is null,
            $"the starting budget is too small to train, so crews slip: {built} {imported}");
        Assert(ReferenceEquals(nation.Fleet[0].Spec, spec), "a ship whose training does not change keeps its record");
        // Training never replaces the spec: the client finds each ship's outfit by its spec's identity.
        var keep = Campaign(true, 2);
        keep.Nations[0].Fleet.Add(new FleetShip("kept", "c", spec));
        keep.NextTurn();
        Assert(ReferenceEquals(keep.Nations[0].Fleet[0].Spec, spec) && keep.Nations[0].Fleet[0].CrewTraining > 0f,
            "a trained ship keeps its spec and carries its training beside it");
        var funded = Campaign(true, 4);
        funded.Nations[0].Fleet.Add(new FleetShip("built", "c", spec));
        funded.Nations[0].Fleet.Add(new FleetShip("lost", "c", spec with { Name = "lost", CrewTrainingAmount = 10f }) { IsSunk = true });
        funded.Nations[0].Fleet.Add(new FleetShip("yard", "c", spec with { Name = "yard" })
            { ImportedState = new SavedVesselState(SavedVesselStatus.Building, null, null, null, null, 10f, null) { CrewTraining = 10f } });
        funded.NextTurn();
        Assert(CampaignSimulation.CrewTrainingOf(funded.Nations[0].Fleet[0]) is > 0f and <= 5f &&
            CampaignSimulation.CrewTrainingOf(funded.Nations[0].Fleet[1]) == 10f &&
            CampaignSimulation.CrewTrainingOf(funded.Nations[0].Fleet[2]) == 10f,
            $"full funds train a crew in service, not one still building or sunk: {CampaignSimulation.CrewTrainingOf(funded.Nations[0].Fleet[0])}");
        var twin = Campaign(false, 3);
        twin.Nations[0].Fleet.AddRange(new[] { new FleetShip("built", "c", spec),
            new FleetShip("imported", "c", spec with { Name = "imported" }) { ImportedState = new SavedVesselState(SavedVesselStatus.InPort, null, null, null, null, null, null) { CrewTraining = 10f } } });
        twin.NextTurn();
        Assert(CampaignSimulation.CrewTrainingOf(twin.Nations[0].Fleet[1]) == imported, "the same seed trains the same way");

        // Exact rolls over two months: each month and nation has its own stream, separate from the campaign's draws.
        var steady = Campaign(true, 9);
        var plain = Campaign(true, 9);
        steady.Nations[0].Fleet.Add(new FleetShip("a", "c", spec));
        // A mixed imported fleet with no theatre: only the ship at sea gets the sea bonus.
        steady.Nations[0].Fleet.Add(new FleetShip("sea", "c", spec with { Name = "sea" })
            { ImportedState = new SavedVesselState(SavedVesselStatus.AtSea, null, null, null, null, null, null) { CrewTraining = 1f } });
        steady.Nations[0].Fleet.Add(new FleetShip("port", "c", spec with { Name = "port" })
            { ImportedState = new SavedVesselState(SavedVesselStatus.InPort, null, null, null, null, null, null) { CrewTraining = 1f } });
        float a = 0f, sea = 1f, port = 1f;
        for (int month = 0; month < 2; month++)
        {
            steady.NextTurn();
            plain.NextTurn();
            var rolls = CampaignSimulation.CrewRandom("n0", steady.CurrentTurn, 9);
            a = CampaignSimulation.TrainedCrew(a, 1f, false, rolls.NextFloat(), steady.Params);
            sea = CampaignSimulation.TrainedCrew(sea, 1f, true, rolls.NextFloat(), steady.Params);
            port = CampaignSimulation.TrainedCrew(port, 1f, false, rolls.NextFloat(), steady.Params);
            var fleet = steady.Nations[0].Fleet;
            Assert(CampaignSimulation.CrewTrainingOf(fleet[0]) == a && CampaignSimulation.CrewTrainingOf(fleet[1]) == sea &&
                CampaignSimulation.CrewTrainingOf(fleet[2]) == port,
                $"month {month}: {a} {sea} {port} against {string.Join(" ", fleet.Select(CampaignSimulation.CrewTrainingOf))}");
        }
        Assert(sea != port, "the ship at sea trains differently from the one in port");
        Assert(steady.RandomDraws.SequenceEqual(plain.RandomDraws), "training leaves the campaign's own draws alone");
    }

    private static void TrainingLevels()
    {
        // Invented rows, with a description line above the header as the game's tables have, and a blank value.
        var table = UadCsvParser.ParseVanilla("crewTrainingLevels",
            "id,note,,,\n@name,Accuracy,Aiming,Reload,DamageControl\ndefault,1,1,1,1\nRaw,0.8,0.7,1.2,\nSharp,1.25,1.5,0.75,1.5\n".Select(c => (byte)c).ToArray(), "crew");
        var data = new LoadedGameData(new Dictionary<string, CsvTable> { ["crewTrainingLevels"] = table },
            new ParamStore(new Dictionary<string, string>()), Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        var levels = CrewTrainingLevel.FromGameData(data);
        Assert(levels.SequenceEqual(new[] { new CrewTrainingLevel("Raw", 0.8f, 0.7f, 1.2f, 1f), new CrewTrainingLevel("Sharp", 1.25f, 1.5f, 0.75f, 1.5f) }),
            $"the rows in order without the default, a blank counting as 1: {string.Join(";", levels)}");
        Assert(CrewTrainingLevel.Percent(0.85f) == "-15.0%" && CrewTrainingLevel.Percent(1.15f) == "+15.0%" && CrewTrainingLevel.Percent(1f) == "0.0%",
            "modifiers read as percentage changes");
    }

    private static void NationDesigns()
    {
        static ShipBlueprint Plan(string name, string hull, float tons, float belt = 6f) =>
            new(name, hull, tons, 21f, new ArmorScheme(BeltInches: belt), Array.Empty<string>(), Array.Empty<PlacedPart>());
        var nation = new NationState("n", "N", true, 1_000_000, 1_000_000);
        // Two ships of one plan under their own names, one of another tonnage, a sunk one, one without a plan, and one on order.
        nation.Fleet.Add(Ship("A", 0, 12f, 1f, 2f) with { Blueprint = Plan("A", "bb_1", 20000f) });
        nation.Fleet.Add(Ship("B", 0, 12f, 1f, 2f) with { Blueprint = Plan("B", "bb_1", 20000f) });
        nation.Fleet.Add(Ship("C", 0, 12f, 1f, 2f) with { Blueprint = Plan("C", "bb_1", 22000f) });
        nation.Fleet.Add(Ship("Sunk", 0, 12f, 1f, 2f) with { Blueprint = Plan("Sunk", "ca_1", 9000f), IsSunk = true });
        nation.Fleet.Add(Ship("Plain", 0, 12f, 1f, 2f));
        var campaign = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string>()));
        campaign.Nations.Add(nation);
        Assert(campaign.TryOrderShip(nation, Ship("D", 0, 12f, 1f, 2f) with { Blueprint = Plan("D", "bb_1", 20000f, belt: 8f), ShipClass = "bc" }, 1000),
            "the order is placed");
        var designs = DesignLibrary.Designs(nation);
        Assert(designs.Select(d => (d.Design.Name, d.Design.TargetDisplacementTons, d.Ships, d.ShipClass)).SequenceEqual(new[]
            { ("A", 20000f, 2, "bb"), ("C", 22000f, 1, "bb"), ("D", 20000f, 1, "bc") }),
            $"one entry per plan, in fleet then yard order, counting its ships: {string.Join(";", designs.Select(d => (d.Design.Name, d.Ships)))}");
    }

    private static void NewCampaignChoices()
    {
        // Invented rows: the table's default and start rows, a disabled power, a minor one, and one without a display name.
        var players = UadCsvParser.ParseVanilla("players",
            ("@name,nameUi,type,enabled\ndefault,,major,\nstart,,major,\nalpha,Alphaland,major,\ngone,Gone,major,0\n" +
             "minor,Minor,minor,\nbeta,,major,1\n").Select(c => (byte)c).ToArray(), "players");
        var data = new LoadedGameData(new Dictionary<string, CsvTable> { ["players"] = players },
            new ParamStore(new Dictionary<string, string>()), Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        var nations = CampaignFactory.PlayableNations(data);
        Assert(nations.SequenceEqual(new[] { ("alpha", "Alphaland"), ("beta", "beta") }),
            $"the enabled major powers in table order, named or by id: {string.Join(",", nations)}");
        Assert(CampaignFactory.StartYears.SequenceEqual(new[] { 1890, 1900, 1910, 1920, 1930, 1940 }), "one start per decade");
        var chosen = CampaignFactory.CreateFromData(data, 1920, "beta", CampaignDifficulty.Hard, new OpenUadRuleset(HistoricalAi: false));
        Assert(chosen.StartYear == 1920 && chosen.Difficulty == CampaignDifficulty.Hard && !chosen.Ruleset.HistoricalAi &&
            chosen.Nations.Single(n => n.IsHuman).Id == "beta", "a new campaign takes the chosen year, nation, difficulty and AI");
        Assert(CampaignFactory.NewCampaignProblem(data, 1920, "beta") is null, "a listed year and power may start");
        foreach (var (year, id) in new[] { (0, "alpha"), (1905, "alpha"), (1900, "nobody"), (1900, "gone"), (1900, "minor"), (1900, "default") })
            Assert(CampaignFactory.NewCampaignProblem(data, year, id) is { Length: > 0 }, $"{year} {id} cannot start a campaign");
    }

    private static void RandomPersonalities()
    {
        // Invented rows: two marked random, one not, and a players table that names the unmarked one for everyone.
        var personalities = UadCsvParser.ParseVanilla("aiPersonalities",
            "@name,random,aiOffense,aiDefense\ncalm,,1,3\nbold,TRUE,3,0.5\nwild,1,2,1\n".Select(c => (byte)c).ToArray(), "personalities");
        var players = UadCsvParser.ParseVanilla("players",
            ("@name,aiPersonality\n" + string.Concat(Enumerable.Range(0, 24).Select(i => $"n{i},calm\n"))).Select(c => (byte)c).ToArray(), "players");
        var data = new LoadedGameData(new Dictionary<string, CsvTable> { ["aiPersonalities"] = personalities, ["players"] = players },
            new ParamStore(new Dictionary<string, string>()), Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        CampaignSimulation Campaign(bool historical, int seed)
        {
            var sim = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string>()),
                new OpenUadRuleset(HistoricalAi: historical), seed);
            sim.Nations.Add(new NationState("n0", "N0", true, 1000, 1000));
            sim.Nations.AddRange(Enumerable.Range(1, 23).Select(i => new NationState($"n{i}", $"N{i}", false, 1000, 1000)));
            sim.AssignPersonalities(data);
            return sim;
        }
        var historical = Campaign(true, 5);
        Assert(historical.Nations.Skip(1).All(n => n.Personality?.Id == "calm") && historical.Nations[0].Personality is null,
            "the historical AI follows the players table");
        var random = Campaign(false, 5);
        var drawn = random.Nations.Skip(1).Select(n => n.Personality?.Id).ToArray();
        Assert(random.Nations[0].Personality is null && drawn.All(id => id is "bold" or "wild") && drawn.Distinct().Count() == 2,
            $"random personalities come only from those marked random, and both turn up: {string.Join(",", drawn)}");
        Assert(Campaign(false, 5).Nations.Select(n => n.Personality?.Id).SequenceEqual(random.Nations.Select(n => n.Personality?.Id)),
            "the same campaign gives each nation the same personality");
        Assert(Enumerable.Range(6, 10).Any(seed => !Campaign(false, seed).Nations.Select(n => n.Personality?.Id).SequenceEqual(random.Nations.Select(n => n.Personality?.Id))),
            "other campaigns draw differently");
        // A nation's draw depends on its id, not on where it stands in the list.
        var reversed = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string>()),
            new OpenUadRuleset(HistoricalAi: false), 5);
        reversed.Nations.AddRange(random.Nations.AsEnumerable().Reverse().Select(n => new NationState(n.Id, n.Id, n.IsHuman, 1000, 1000)));
        reversed.AssignPersonalities(data);
        Assert(random.Nations.All(n => reversed.Nations.Single(r => r.Id == n.Id).Personality == n.Personality),
            "the same nations in another order draw the same personalities");
        // With no personality marked random, nobody gets one.
        var none = new LoadedGameData(new Dictionary<string, CsvTable>
        {
            ["aiPersonalities"] = UadCsvParser.ParseVanilla("aiPersonalities", "@name,random,aiOffense,aiDefense\ncalm,,1,3\n".Select(c => (byte)c).ToArray(), "p"),
            ["players"] = players,
        }, new ParamStore(new Dictionary<string, string>()), Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        var empty = Campaign(false, 5);
        empty.AssignPersonalities(none);
        Assert(empty.Nations.All(n => n.Personality is null), "an empty random pool gives no personalities");

        var folder = System.IO.Directory.CreateTempSubdirectory("openuad-personality-");
        try
        {
            string path = System.IO.Path.Combine(folder.FullName, "random.openuad");
            OpenUadCampaignSave.Write(path, random);
            var loaded = OpenUadCampaignSave.Read(path, random.Params, null);
            // Crew levels change battle outcomes, so a campaign saved with them needs the same levels to load.
            var plainRules = Rules();
            var crewRules = new BattleRules(new ParamStore(new Dictionary<string, string>()), plainRules.PenetrationTable)
                { CrewLevels = new[] { new CrewTrainingLevel("Cadets", 0.8f, 1f, 1.2f, 1f) } };
            var crewed = Campaign(false, 5);
            crewed.BattleRules = crewRules;
            string crewPath = System.IO.Path.Combine(folder.FullName, "crew.openuad");
            OpenUadCampaignSave.Write(crewPath, crewed);
            OpenUadCampaignSave.Read(crewPath, crewed.Params, crewRules);
            bool refused = false;
            try { OpenUadCampaignSave.Read(crewPath, crewed.Params, new BattleRules(new ParamStore(new Dictionary<string, string>()), plainRules.PenetrationTable) { CrewLevels = new[] { new CrewTrainingLevel("Cadets", 0.8f, 1f, 1.2f, 1f) } }); }
            catch (System.IO.InvalidDataException) { refused = true; }
            Assert(!refused, "the same crew levels load");
            foreach (var other in new[] { new BattleRules(new ParamStore(new Dictionary<string, string>()), plainRules.PenetrationTable),
                new BattleRules(new ParamStore(new Dictionary<string, string>()), plainRules.PenetrationTable) { CrewLevels = new[] { new CrewTrainingLevel("Cadets", 0.9f, 1f, 1.2f, 1f) } } })
            {
                refused = false;
                try { OpenUadCampaignSave.Read(crewPath, crewed.Params, other); }
                catch (System.IO.InvalidDataException) { refused = true; }
                Assert(refused, "missing or different crew levels refuse the save");
            }
            loaded.AssignPersonalities(data);
            Assert(!loaded.Ruleset.HistoricalAi && loaded.Nations.Select(n => n.Personality?.Id).SequenceEqual(random.Nations.Select(n => n.Personality?.Id)),
                "a saved campaign keeps its AI choice and gives the same personalities again");
            // A save from before the option existed has no historicalAi field and loads with the historical AI.
            var json = System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(path))!;
            var ruleset = json["ruleset"]!.AsObject();
            Assert(ruleset.Remove("historicalAi"), "the save records the AI choice");
            System.IO.File.WriteAllText(path, json.ToJsonString());
            var older = OpenUadCampaignSave.Read(path, random.Params, null);
            older.AssignPersonalities(data);
            Assert(older.Ruleset.HistoricalAi && older.Nations.Skip(1).All(n => n.Personality?.Id == "calm"),
                "an older save loads with the historical AI");
        }
        finally { folder.Delete(true); }
    }

    private static void NationPersonalities()
    {
        // Invented rows: a default row fills blanks, and one nation names a personality the table lacks.
        var personalities = UadCsvParser.ParseVanilla("aiPersonalities",
            "@name,random,aiOffense,aiDefense\ndefault,,1,2\ncautious,,0.5,\nbold,TRUE,3,0.5\n"u8.ToArray(), "personalities");
        var players = UadCsvParser.ParseVanilla("players",
            "@name,aiPersonality\nplayer,bold\nrival,cautious\nother,missing\n"u8.ToArray(), "players");
        var data = new LoadedGameData(new Dictionary<string, CsvTable> { ["aiPersonalities"] = personalities, ["players"] = players },
            new ParamStore(new Dictionary<string, string>()), Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        var table = AiPersonality.FromGameData(data);
        Assert(table["cautious"] == new AiPersonality("cautious", 0.5f, 2f), $"a blank value takes the default row's: {table["cautious"]}");
        Assert(table["bold"].RetreatScale(0.01f, 1.5f) == 0.5f / 3f && new AiPersonality("z", 0f, 0f).RetreatScale(0.1f, 3f) == 1f,
            "the retreat scale is defence over offence, and 1 when undefined");
        Assert(new AiPersonality("z", -0f, 1f).RetreatScale(0.01f, 1.5f) == 1.5f && AiPersonality.Scale(-0f, 1f, 0.1f, 3f) == 3f
            && AiPersonality.Scale(-0f, 0f, 0.1f, 3f) == 1f,
            "a negative-zero offence counts as zero, so a positive defence takes the maximum scale");

        var campaign = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string>()));
        var player = new NationState("player", "Player", true, 1000, 1000);
        var rival = new NationState("rival", "Rival", false, 1000, 1000);
        var other = new NationState("other", "Other", false, 1000, 1000);
        campaign.Nations.AddRange(new[] { player, rival, other });
        AiPersonality.Assign(campaign.Nations, data);
        Assert(player.Personality is null && rival.Personality == table["cautious"] && other.Personality is null,
            "computer nations take the personality the players table names; the player and unknown names take none");

        campaign.Relations.Add(new DiplomaticRelation(rival.Id, player.Id) { AtWar = true });
        player.Fleet.Add(Ship("Strong", 0, 14f, 2f, 8f));
        rival.Fleet.Add(Ship("Weak", 1, 2f, 0.05f, 0.2f));
        var battle = campaign.BeginFleetBattle(player, rival, Rules(), 3000f, 7)!;
        Assert(battle.Simulation.Personality(1) == (0.5f, 2f) && battle.Simulation.Personality(0) == (1f, 1f),
            "the computer's side fights with its nation's personality, and the player's side keeps the neutral one");
        campaign.CancelUnstartedFleetBattle(battle);
    }

    private static void CampaignBattleWeather()
    {
        var rules = Rules();
        CampaignSimulation Campaign(out NationState player, out NationState rival)
        {
            var campaign = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string>()));
            player = new NationState("player", "Player", true, 1000, 1000);
            rival = new NationState("rival", "Rival", false, 1000, 1000);
            campaign.Nations.AddRange(new[] { player, rival });
            campaign.Relations.Add(new DiplomaticRelation(rival.Id, player.Id) { AtWar = true });
            player.Fleet.Add(Ship("Strong", 0, 14f, 2f, 8f));
            rival.Fleet.Add(Ship("Weak", 1, 2f, 0.05f, 0.2f));
            return campaign;
        }
        var calm = Campaign(out var p0, out var r0);
        var plain = calm.BeginFleetBattle(p0, r0, rules, 3000f, 7)!;
        Assert(plain.Weather is null && plain.Simulation.Conditions is null, "without the table a campaign battle is calm and clear");
        Assert(plain.Simulation.GeneralRetreatAllowed, "the computer may call a general retreat in a campaign battle");
        Assert(!BattleResolver.Start(rules, p0.Fleet, r0.Fleet, 3000f, 7).Simulation.GeneralRetreatAllowed,
            "a battle outside the campaign has no general retreat");
        var priced = BattleResolver.Start(rules, new[] { p0.Fleet[0] with { DesignCost = 12345f } }, r0.Fleet, 3000f, 7);
        Assert(priced.Simulation.Ships[0].Spec.Price == 12345f && priced.Simulation.Ships[1].Spec.Price == r0.Fleet[0].Spec.Price,
            "a built ship carries its design's price into battle");
        var imported = p0.Fleet[0] with
        {
            ImportedState = new SavedVesselState(SavedVesselStatus.AtSea, null, null, null, null, null, null) { DesignCost = 777f, CrewTraining = 40f },
        };
        var carried = BattleResolver.Start(rules, new[] { imported }, r0.Fleet, 3000f, 7).Simulation.Ships[0].Spec;
        Assert(carried.Price == 777f && carried.CrewTrainingAmount == 40f, $"an imported ship carries its saved price and crew training: {carried.Price}, {carried.CrewTrainingAmount}");
        Assert(BattleResolver.Start(rules, new[] { imported with { DesignCost = 555f } }, r0.Fleet, 3000f, 7).Simulation.Ships[0].Spec.Price == 555f,
            "a design OpenUAD priced comes first");
        calm.CancelUnstartedFleetBattle(plain);

        // An imported ship sails into battle with the share of its crew the save has aboard, counts only the men it
        // loses in the battle, and keeps what it has left.
        var manned = imported with
        {
            Spec = imported.Spec with { TotalCrew = 1000f },
            ImportedState = imported.ImportedState! with { CrewPercent = 0.5f },
        };
        var half = BattleResolver.Start(rules, new[] { manned }, r0.Fleet, 3000f, 7).Simulation.Ships[0];
        Assert(half.Crew == 500f && half.StartCrew == 500f && half.CrewLost == 0f && half.CrewPercents == 0.5f,
            $"half the crew aboard: {half.Crew} {half.StartCrew} {half.CrewLost}");
        var built = BattleResolver.Start(rules, new[] { p0.Fleet[0] with { Spec = p0.Fleet[0].Spec with { TotalCrew = 800f } } }, r0.Fleet, 3000f, 7).Simulation.Ships[0];
        Assert(built.Crew == 800f, "a ship OpenUAD built sails fully manned");
        p0.Fleet[0] = manned;
        r0.Fleet[0] = Ship("Hitter", 1, 6f, 0.3f, 0.2f);
        var fought = calm.ResolveFleetBattle(p0, r0, rules, 3000f, 7)!;
        var outcome = fought.Ships.Single(s => s.Side == 0);
        Assert(outcome.CrewShareAfter is float left && left < 0.5f && p0.Fleet.Count == 1 &&
            p0.Fleet[0].ImportedState?.CrewPercent == left && MathF.Abs(outcome.CrewLost - (0.5f - left) * 1000f) < 0.01f,
            $"the crew left goes back to the save: {outcome.CrewShareAfter} {p0.Fleet[0].ImportedState?.CrewPercent} {outcome.CrewLost}");
        Assert(p0.Fleet[0].ImportedState?.Status == SavedVesselStatus.AtSea, "a ship at sea keeps sailing whatever crew it has left");
        p0.Fleet[0] = manned with { ImportedState = manned.ImportedState! with { CrewPercent = 0.3001f } };
        r0.Fleet.Clear();
        r0.Fleet.Add(Ship("Hitter", 1, 6f, 0.3f, 0.2f));
        var adrift = calm.ResolveFleetBattle(p0, r0, rules, 3000f, 7)!.Ships.Single(s => s.Side == 0);
        Assert(adrift.CrewShareAfter is < 0.3f && p0.Fleet[0].ImportedState?.Status == SavedVesselStatus.AtSea && !calm.IsDeployable(p0.Fleet[0]),
            $"a ship at sea left short of crew sails on but is not sent to battle: {adrift.CrewShareAfter}");
        // A save without a crew share starts the ship fully manned and still records its losses.
        p0.Fleet[0] = manned with { ImportedState = manned.ImportedState! with { CrewPercent = null } };
        r0.Fleet.Clear();
        r0.Fleet.Add(Ship("Hitter", 1, 6f, 0.3f, 0.2f));
        var unknown = calm.ResolveFleetBattle(p0, r0, rules, 3000f, 7)!.Ships.Single(s => s.Side == 0);
        Assert(unknown.CrewShareAfter is float rest && rest < 1f && p0.Fleet[0].ImportedState?.CrewPercent == rest,
            $"losses are kept when the save had no crew share: {unknown.CrewShareAfter} {p0.Fleet[0].ImportedState?.CrewPercent}");
        // A ship fighting from port with barely enough men is laid up once it loses some.
        p0.Fleet[0] = manned with { ImportedState = manned.ImportedState! with { Status = SavedVesselStatus.InPort, CrewPercent = 0.3001f } };
        r0.Fleet.Clear();
        r0.Fleet.Add(Ship("Hitter", 1, 6f, 0.3f, 0.2f));
        Assert(calm.IsDeployable(p0.Fleet[0]), "the threshold's worth of crew can still fight");
        var thinned = calm.ResolveFleetBattle(p0, r0, rules, 3000f, 7)!.Ships.Single(s => s.Side == 0);
        Assert(thinned.CrewShareAfter is < 0.3f && p0.Fleet.Count == 1 &&
            p0.Fleet[0].ImportedState is { Status: SavedVesselStatus.LowCrew } && !calm.IsDeployable(p0.Fleet[0]),
            $"a ship left short of crew is laid up: {thinned.CrewShareAfter} {p0.Fleet[0].ImportedState?.Status}");

        // Only storms can be rolled, so the wind must be strong or very strong and the sea must follow it.
        var table = new BattleConditionOptions(new[]
        {
            new BattleConditionOption(BattleConditionOptions.Daytime, "night", "night", "Night", -35f) { Weight = 1f },
            new BattleConditionOption(BattleConditionOptions.Weather, "storm", "storm", "Stormy", -45f) { Weight = 1f, DetectionPercent = -40f },
        }.Concat(BattleConditionOptions.WindClasses.Select((c, i) => new BattleConditionOption(BattleConditionOptions.Wind, "wind_" + c, c, c, -i)))
         .Concat(BattleConditionOptions.WaveClasses.Select((c, i) => new BattleConditionOption(BattleConditionOptions.Waves, "waves_" + c, c, c, -10f * i))));
        var stormy = Campaign(out var p1, out var r1);
        stormy.BattleConditionTable = table;
        var rolled = stormy.BeginFleetBattle(p1, r1, rules, 3000f, 7)!;
        Assert(rolled.Weather is { Daytime.Id: "night", Weather.Id: "storm", Wind.SubName: "strong" or "very_strong" } w &&
            w.Waves?.SubName == (w.Wind!.SubName == "strong" ? "heavy" : "very_heavy"), $"a storm brings a gale and a rough sea: {rolled.Weather}");
        Assert(rolled.Simulation.Conditions == rolled.Weather!.Conditions && rolled.Simulation.Conditions!.WaveClass >= 4,
            "the battle is fought in the rolled conditions");
        stormy.CancelUnstartedFleetBattle(rolled);
        // Each battle seed gets its own roll, and seeds that roll differently must give different battles.
        var winds = new HashSet<string>();
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var battle = stormy.BeginFleetBattle(p1, r1, rules, 3000f, seed)!;
            Assert(battle.Weather == table.Roll(seed), $"seed {seed}: the roll follows the battle seed");
            winds.Add(battle.Weather!.Wind!.SubName);
            stormy.CancelUnstartedFleetBattle(battle);
        }
        Assert(winds.SetEquals(new[] { "strong", "very_strong" }), $"different seeds roll different winds: {string.Join(",", winds)}");
    }

    private static void TacticalCampaignHandoff()
    {
        var rules = Rules();
        var campaign = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string>()));
        var player = new NationState("player", "Player", true, 1000, 1000);
        var rival = new NationState("rival", "Rival", false, 1000, 1000);
        campaign.Nations.AddRange(new[] { player, rival });
        var war = new DiplomaticRelation(rival.Id, player.Id) { AtWar = true };
        campaign.Relations.Add(war);

        var strong = Ship("Strong", 0, 14f, 2f, 8f);
        var docked = Ship("Twin", 1, 2f, 0.05f, 0.2f) with { Condition = 0f };
        var deployed = Ship("Twin", 1, 2f, 0.05f, 0.2f);
        player.Fleet.Add(strong);
        rival.Fleet.AddRange(new[] { docked, deployed });

        var tactical = campaign.BeginFleetBattle(player, rival, rules, 3000f, 7)
            ?? throw new Exception("eligible fleets must open an encounter");
        Assert(tactical.Fleet.Count == 2 && ReferenceEquals(deployed, tactical.Fleet[1]), "only the ready twin deploys");
        Assert(campaign.CompleteFleetBattle(tactical) is null, "an unfinished battle cannot change the campaign");
        Assert(campaign.ResolveFleetBattle(player, rival, rules, 3000f, 7) is null, "auto-resolve cannot start a second battle");
        try
        {
            campaign.NextTurn();
            throw new Exception("advancing the turn should be blocked");
        }
        catch (InvalidOperationException)
        {
            Assert(campaign.CurrentTurn == 0, "the blocked turn did not advance time");
        }

        var expected = BattleResolver.Resolve(rules, new[] { strong }, new[] { deployed }, 3000f, 7);
        while (tactical.Result is null) tactical.Step();
        Assert(rival.Fleet.Count == 2 && war.VictoryPointsA == 0f, "stepping the tactical battle cannot change the campaign");
        var result = campaign.CompleteFleetBattle(tactical)!;
        Assert(result.Winner == expected.Winner && result.Duration == expected.Duration &&
            result.Ships.SequenceEqual(expected.Ships), "auto and tactical resolve the same battle");
        Assert(rival.Fleet.Count == 1 && ReferenceEquals(docked, rival.Fleet[0]), "only the deployed twin is removed");
        float condition = player.Fleet[0].Condition;
        Assert(condition == 1f - result.Ships[0].DamageShare, "the reported damage updates the deployed ship");
        Assert(war.VictoryPointsA == -5f && war.VictoryPointsB == 10f, "wartime points follow nation ids rather than encounter order");
        Assert(campaign.CompleteFleetBattle(tactical) is null && player.Fleet[0].Condition == condition &&
            war.VictoryPointsB == 10f, "the result applies only once");
        campaign.NextTurn();
        Assert(campaign.CurrentTurn == 1 && player.Fleet[0].Condition >= condition, "campaign resumes with the surviving fleet");
    }

    private static void TacticalTimeoutAndCancel()
    {
        var rules = Rules();
        var campaign = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string>()));
        var player = new NationState("a", "A", true, 0, 0);
        var rival = new NationState("b", "B", false, 0, 0);
        player.Fleet.Add(Ship("A", 0, 12f, 1f, 2f));
        rival.Fleet.Add(Ship("B", 1, 12f, 1f, 2f));

        var cancelled = campaign.BeginFleetBattle(player, rival, rules, 8000f, 1)!;
        campaign.CancelUnstartedFleetBattle(cancelled);
        Assert(!campaign.HasPendingFleetBattle && campaign.CompleteFleetBattle(cancelled) is null,
            "a failed tactical setup releases the campaign");
        var next = campaign.BeginFleetBattle(player, rival, rules, 8000f, 1, maxSeconds: 0.5f)!;
        next.Step();
        campaign.CancelUnstartedFleetBattle(next);
        Assert(campaign.HasPendingFleetBattle && next.Result is null, "a running battle cannot be discarded");
        next.Step();
        Assert(next.Result is { Duration: 0.5f, Winner: -1 } && next.Step().Count == 0 && next.Simulation.Time == 0.5f,
            "the time limit freezes the result and simulation");
        Assert(campaign.CompleteFleetBattle(next) is not null && !campaign.HasPendingFleetBattle,
            "a timed-out battle can be collected");
    }

    private static void ResolveBounded()
    {
        var rules = Rules();
        var sim = new BattleSimulation(rules, 1ul) { AutoOrders = false };
        var a = Ship("A", 0, 12f, 1f, 2f);
        var b = Ship("B", 1, 12f, 1f, 2f);
        sim.AddShip(a.Spec, 0f, 0f, 0f, 0f);
        sim.AddShip(b.Spec, 0f, 60000f, 180f, 0f);
        var engagement = new FleetEngagement(sim, new[] { a, b }, float.PositiveInfinity);
        var result = engagement.Resolve();
        Assert(result is not null && engagement.Result is not null, "Resolve terminates and sets Result even with non-finite maxSeconds");
    }

    private static void ConvoyCargoTracking()
    {
        var rules = Rules();
        var trA = Ship("TR-1", 0, 12f, 1f, 2f) with { IsBattleTransport = true, CargoTons = 4500f };
        var trB = Ship("TR-2", 0, 12f, 1f, 2f) with { IsBattleTransport = true, CargoTons = 3000f };
        var escort = Ship("DD-1", 1, 12f, 1f, 2f);
        var sim = new BattleSimulation(rules, 3ul) { AutoOrders = false };
        var sA = sim.AddShip(trA.Spec, 0f, 0f, 0f, 0f);
        sim.AddShip(trB.Spec, 400f, 0f, 0f, 0f);
        sim.AddShip(escort.Spec, 0f, 40000f, 180f, 0f);
        for (int i = 0; i < sA.Sections.Count; i++) sim.DamageShip(sA, i, 100000f);
        var engagement = new FleetEngagement(sim, new[] { trA, trB, escort }, 1f);
        var result = engagement.Resolve();
        Close(result.ConvoyCargoTotal, 7500.0, 1e-4, "total convoy cargo");
        Close(result.ConvoyCargoLost, 4500.0, 1e-4, "lost convoy cargo");
    }

    private static void LeaveBattle()
    {
        FleetEngagement Quiet(float range)
        {
            var engagement = BattleResolver.Start(Rules(), new[] { Ship("A", 0, 12f, 1f, 2f) }, new[] { Ship("B", 1, 12f, 1f, 2f) }, range, 7ul);
            engagement.Simulation.AutoOrders = false;
            foreach (var ship in engagement.Simulation.Ships) (ship.HoldFire, ship.HoldTorpedoes, ship.OrderedSpeedKnots, ship.SpeedKnots) = (true, true, 0f, 0f);
            return engagement;
        }
        var apart = Quiet(60000f);
        var (a, b) = (apart.Simulation.Ships[0], apart.Simulation.Ships[1]);
        Assert(BattleSimulation.Distance(a, b) > a.GunRangeMeters && b.Spotted, "fixture: the enemy is in sight but beyond gun range");
        while (apart.Simulation.Time < BattleSimulation.LeaveAfterSeconds - 1f) apart.Step();
        Assert(!apart.Simulation.CanLeave(0) && !apart.Leave(0) && apart.Result is null, "no one leaves in the first half hour");
        while (apart.Simulation.Time < BattleSimulation.LeaveAfterSeconds) apart.Step();
        Assert(!apart.Simulation.CanLeave(2) && !apart.Leave(2) && apart.Result is null, "a side with no ships cannot leave");
        a.Sections[0].AddDamage(1000f);
        float leftAt = apart.Simulation.Time;
        Assert(apart.Simulation.CanLeave(0) && apart.Leave(0), "after half an hour with the enemy out of reach the side may leave");
        Assert(apart.Result is { Winner: 1 } && apart.Result.Duration == leftAt && !apart.Leave(0) && !apart.Leave(1),
            "leaving ends the battle where it stands, decided by harm taken (the leaver's, here: the enemy wins)");

        var close = Quiet(8000f);
        var (c, d) = (close.Simulation.Ships[0], close.Simulation.Ships[1]);
        Assert(BattleSimulation.Distance(c, d) <= c.GunRangeMeters, "fixture: the enemy is within gun range");
        while (close.Simulation.Time < BattleSimulation.LeaveAfterSeconds) close.Step();
        Assert(!close.Simulation.CanLeave(0) && !close.Leave(0) && close.Result is null, "an enemy in sight and in reach keeps the side in the battle");
        Assert(!close.Simulation.CanLeave(1), "nor may the enemy, who sees and reaches the side");
        d.Spotted = false;
        Assert(close.Simulation.CanLeave(0) && !close.Simulation.CanLeave(1), "an enemy within reach but out of sight does not");
        c.Spotted = false;
        Assert(close.Simulation.CanLeave(1), "and the enemy may leave once the side is out of its sight");
        c.Spotted = true;
        d.Spotted = true;
        foreach (var gun in c.Guns) gun.Ammo = 0;
        (d.X, d.Z) = (c.X, c.Z);
        Assert(close.Simulation.CanLeave(0), "a ship with no usable gun reaches nothing, even alongside");
        foreach (var gun in c.Guns) gun.Ammo = 10;
        Assert(!close.Simulation.CanLeave(0), "fixture: with ammunition the enemy alongside is in reach");
        d.SinkReason = "test";
        Assert(close.Simulation.CanLeave(0), "nor does a sunk one");
    }

    private static void BattleFuel()
    {
        // The rate: every three seconds, Lerp(0, ((tonnage + 5000) / 25000)^0.25 × 0.5, ordered / full speed) × 3 s.
        var sim = new BattleSimulation(Rules(), 1ul) { AutoOrders = false };
        var full = sim.AddShip(Ship("Full", 0, 12f, 1f, 2f).Spec, 0f, 0f, 0f, 0f);
        var half = sim.AddShip(Ship("Half", 0, 12f, 1f, 2f).Spec, 1000f, 0f, 0f, 0f);
        var stopped = sim.AddShip(Ship("Stop", 1, 12f, 1f, 2f).Spec, 0f, 30000f, 0f, 0f);
        full.OrderedSpeedKnots = full.Spec.MaxSpeedKnots;
        half.OrderedSpeedKnots = full.Spec.MaxSpeedKnots / 2f;
        stopped.OrderedSpeedKnots = 0f;
        for (int i = 0; i < 12 * 4 - 1; i++) sim.NextTick();
        float perInterval = MathF.Pow((30000f + 5000f) / 25000f, 0.25f) * 0.5f * 3f;
        Close(full.FuelBurned, 3 * perInterval, 1e-4, "three intervals burned at full throttle");
        sim.NextTick();
        Close(full.FuelBurned, 4 * perInterval, 1e-4, "a fourth interval every twelve seconds");
        Close(half.FuelBurned, 2 * perInterval, 1e-4, "half throttle burns half as fast");
        Assert(stopped.FuelBurned == 0f, "a stopped ship burns none");

        Close(ShipBattleResult.FuelAfter(80f, 10f, 999), 79f, 1e-4, "100 × burned / (range + 1) percent comes off");
        Assert(ShipBattleResult.FuelAfter(1f, 1000f, 99) == 0f && ShipBattleResult.FuelAfter(50f, 10f, 0) == 50f,
            "fuel never goes below empty, and a ship with no range burns none");
        Assert(ShipBattleResult.FuelAfter(50f, 1e12f, int.MaxValue) < 50f, "the longest range still burns");
        var odd = new BattleSimulation(Rules(), 1ul) { AutoOrders = false };
        var nan = odd.AddShip(Ship("N", 0, 12f, 1f, 2f).Spec, 0f, 0f, 0f, 0f);
        odd.AddShip(Ship("M", 1, 12f, 1f, 2f).Spec, 0f, 30000f, 0f, 0f);
        nan.OrderedSpeedKnots = float.NaN;
        for (int i = 0; i < 12; i++) odd.NextTick();
        Assert(nan.FuelBurned == 0f, "an unset order burns none");

        // At or below a known cruising speed the burn follows the square root of the speed in m/s over the moving top speed.
        Close(BattleShipSpec.CruiseKnots(30f, 0f, 1f), 9f, 1e-4, "with no technology a ship cruises at 0.3 of top speed");
        Close(BattleShipSpec.CruiseKnots(30f, 70f, 1f), 21f, 1e-4, "70% cruising technology");
        Close(BattleShipSpec.CruiseKnots(30f, 100f, 1.2f), 27f, 1e-4, "never above 0.9 of top speed");
        Close(BattleShipSpec.CruiseKnots(30f, 70f, float.NaN), 9f, 1e-4, "an unreadable stat effect falls back to the floor");
        Assert(BattleShipSpec.CruiseKnots(-10f, 70f, 1f) == 0f && BattleShipSpec.CruiseKnots(float.NaN, 70f, 1f) == 0f,
            "a ship with no usable top speed has no cruising speed");
        var cruising = new BattleSimulation(Rules(), 1ul) { AutoOrders = false };
        var spec = Ship("Slow", 0, 12f, 1f, 2f).Spec with { CruiseSpeedKnots = 14f };
        var slow = cruising.AddShip(spec, 0f, 0f, 0f, 0f);
        var fast = cruising.AddShip(spec, 1000f, 0f, 0f, 0f);
        cruising.AddShip(Ship("Far", 1, 12f, 1f, 2f).Spec, 0f, 30000f, 0f, 0f);
        slow.OrderedSpeedKnots = 9f;
        fast.OrderedSpeedKnots = 16f;
        float top = MathF.Pow((30000f + 5000f) / 25000f, 0.25f) * 0.5f;
        const float K = Angles.KnotsToMps;
        Close(cruising.BattleFuelRate(slow), top * MathF.Sqrt(9f * K) / (spec.MaxSpeedKnots * K), 1e-5, "below cruising: sqrt of the speed over top speed");
        Close(cruising.BattleFuelRate(fast), top * 16f / spec.MaxSpeedKnots, 1e-5, "above cruising: speed over top speed");
        slow.OrderedSpeedKnots = 14f;
        Close(cruising.BattleFuelRate(slow), top * MathF.Sqrt(14f * K) / (spec.MaxSpeedKnots * K), 1e-5, "at cruising speed the lower branch applies");

        // The campaign takes the burn off the ships that fought, by their own or their saved range.
        var campaign = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string>()));
        var player = new NationState("a", "A", true, 0, 0);
        var rival = new NationState("b", "B", false, 0, 0);
        var own = Ship("A", 0, 12f, 1f, 2f) with { Fuel = 80f, RangeKm = 50 };
        var imported = Ship("B", 1, 12f, 1f, 2f) with
        {
            ImportedState = new SavedVesselState(SavedVesselStatus.AtSea, null, null, null, null, null, null) { Fuel = 60f, RangeKm = 40 },
        };
        player.Fleet.Add(own);
        rival.Fleet.Add(imported);
        var engagement = campaign.BeginFleetBattle(player, rival, Rules(), 40000f, 1, maxSeconds: 60f)!;
        var result = campaign.CompleteFleetBattle(engagement) ?? campaign.CompleteFleetBattle(Finish(engagement))!;
        Assert(result.Ships.Count == 2 && result.Ships.All(s => s.FuelBurned > 0f), "both ships fought and burned fuel");
        Close(player.Fleet[0].Fuel, ShipBattleResult.FuelAfter(80f, result.Ships[0].FuelBurned, 50), 1e-4, "own ship's fuel");
        Close(rival.Fleet[0].ImportedState!.Fuel!.Value, ShipBattleResult.FuelAfter(60f, result.Ships[1].FuelBurned, 40), 1e-4,
            "imported ship's saved fuel");
        Assert(player.Fleet[0].Fuel < 80f && rival.Fleet[0].ImportedState!.Fuel < 60f, "both have less than before");

        static FleetEngagement Finish(FleetEngagement e)
        {
            e.Resolve();
            return e;
        }
    }

    private static void NoFleets()
    {
        var sim = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string>()));
        var a = new NationState("a", "A", true, 0, 0);
        var b = new NationState("b", "B", false, 0, 0);
        Assert(sim.ResolveFleetBattle(a, b, Rules(), 5000f, 1) is null, "no fleet, no battle");
    }

    private static void ReplacesSpecs()
    {
        var campaign = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string>()));
        var nation = new NationState("a", "A", true, 1e12, 1e12);
        campaign.Nations.Add(nation);
        var afloat = Ship("Afloat", 0, 12f, 1f, 8f);
        var building = Ship("Building", 0, 12f, 1f, 8f);
        nation.Fleet.Add(afloat);
        Assert(campaign.TryOrderShip(nation, building, 1000), "the order is placed");
        var seen = afloat.Spec with { VisibilityMeters = 9000f };
        var replaced = campaign.ReplaceShipSpec(nation, afloat, seen);
        Assert(replaced is not null && ReferenceEquals(nation.Fleet.Single(), replaced) && ReferenceEquals(replaced.Spec, seen) &&
            replaced.Name == "Afloat", "a fleet ship keeps its place and gains the new spec");
        var replacedOrder = campaign.ReplaceShipSpec(nation, building, building.Spec with { VisibilityMeters = 7000f });
        Assert(replacedOrder is not null && ReferenceEquals(nation.Shipyard.Single().Ship, replacedOrder) &&
            nation.Shipyard.Single().Ship.Spec.VisibilityMeters == 7000f, "a ship under construction keeps its order");
        Assert(campaign.ReplaceShipSpec(nation, afloat, seen) is null, "a ship no longer in the nation is not replaced");
        var stranger = new NationState("b", "B", false, 0, 0);
        stranger.Fleet.Add(afloat);
        Assert(campaign.ReplaceShipSpec(stranger, afloat, seen) is null, "only the campaign's own nations");
        var rival = new NationState("r", "R", false, 1e12, 1e12);
        rival.Fleet.Add(Ship("Rival", 1, 12f, 1f, 8f));
        campaign.Nations.Add(rival);
        campaign.Relations.Add(new DiplomaticRelation(nation.Id, rival.Id) { AtWar = true });
        campaign.BattleRules = Rules();
        var engagement = campaign.BeginFleetBattle(nation, rival, campaign.BattleRules, 3000f, 1);
        Assert(engagement is not null && campaign.ReplaceShipSpec(nation, replaced!, seen) is null,
            "not while a battle holds the ship");
    }

    private static void Close(double actual, double expected, double tolerance, string message) =>
        Assert(Math.Abs(actual - expected) <= tolerance, $"{message}: expected {expected}, got {actual}");

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
