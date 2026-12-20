using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core.Tests;

/// <summary>The numeric fixtures of <c>docs/research/openuad-ship-weight-formulas.md</c> and the part rules the designer relies on.</summary>
internal static class ShipDesignTests
{
    public static IEnumerable<(string Name, Action Body)> All()
    {
        yield return ("ShipWeightModel reproduces the twelve documented weight and cost fixtures", WeightFixtures);
        yield return ("ShipWeightModel prices and weighs whole designs row by row", WeightRows);
        yield return ("PartParams parses tags, calls, needs, generations and stats", Params);
        yield return ("ShipCatalog picks gun models by nation, ship type and mark", GunModels);
        yield return ("DesignTech and TorpedoTech take the newest technology of a year", Technologies);
        yield return ("ShipDesignEvaluator does not treat a barbette's capacity as a gun", BarbetteCapacity);
        yield return ("A ship's technologies set its part, gun, shell, armour, fuel and anti-torpedo prices", TechnologyPrices);
        yield return ("Belt and deck rows follow their own technologies, end thicknesses and inner layers", HullArmourRows);
        yield return ("Imported guns take their calibre's saved length and armour and their technology's mark", ImportedFittings);
        yield return ("A widened bore moves gun weights toward the next calibre's", BoredGuns);
        yield return ("Barbette thickness technologies lighten only guns of the smallest needed calibre and up", BarbetteTechnology);
        yield return ("Mines and depth charges add tons and cost, component choice weights do not, and campaign ships pay no training", ShipExtras);
        yield return ("Hull form, beam and draught set engine weight through the summed crude stat effect", EngineStatEffect);
        yield return ("The citadel runs between the end funnels and main turrets, padded, with defaults for sparse designs", CitadelExtents);
    }

    private static readonly ParamStore Shipped = new(new Dictionary<string, string>
    {
        ["w_turret_barrels_2"] = "1.6",
        ["w_hull_weight_modifier"] = "0.4",
        ["w_citadel_length"] = "0.00585",
        ["w_armor_belt"] = "0.011",
        ["w_armor_deck"] = "0.019",
        ["price_armor"] = "578.29668",
        ["crew_weight_min"] = "0.25",
        ["crew_weight_max"] = "0.6",
        ["quarters_weight_expfactor"] = "0.5",
        ["quarters_weight_linearfactor"] = "0.015",
        ["hull_crew_base_factor"] = "1",
        ["price_fuel"] = "50",
        ["price_ammo"] = "1000",
    });

    private static readonly ShipTypeSpec Battleship = new("bb", "Battleship", 1.1f, 2.6f, 0.00016f, 3.5f, 15f, 39f, 0f);

    private static readonly GunSpec TwelveInch = new("12", 12f, 1f, 0f, 1f)
    {
        BaseWeight = 99.7f, Ammo = 63, Marks = new[] { new GunMark(BarrelWeight: 21.9f, ShellWeightKg: 388f) },
    };

    private static readonly PartSpec Hull = new("hull", "hull", "hull", 0f, 0f, 920f, 0f, 0, 55000f, 65000f, 18f)
    {
        HullWeightRatio = 0.225f, SpeedLimiter = 32f, CostMod = 1.55f, Params = PartParams.Parse("type(bb), g4"),
    };

    private static readonly PartSpec Turret = new("gun_12_x2", "gun", "", 0f, 0f, 90f, 305f, 2, 0f, 0f, 0f) { MountPoints = new HashSet<string> { "center" } };
    private static readonly PartSpec Funnel = new("funnel", "funnel", "funnel", 880f, 5_200_000f, 75f, 0f, 0, 0f, 0f, 0f);
    private static readonly PartSpec Barbette = new("barbette", "barbette", "barbette", 100f, 0f, 0f, 508f, 0, 0f, 0f, 0f);

    private static ShipCatalog Catalog() => new(
        new[] { Hull, Turret, Funnel, Barbette }.ToDictionary(p => p.Name),
        new Dictionary<string, GunSpec> { ["12"] = TwelveInch, ["13"] = TwelveInch with { Name = "13", CaliberInch = 13f } },
        new Dictionary<string, ComponentSpec>(), new Dictionary<string, HullDataSpec>(), new Dictionary<string, MountSpec>())
    {
        ShipTypes = new Dictionary<string, ShipTypeSpec> { ["bb"] = Battleship },
    };

    private static ShipBlueprint Design(params PlacedPart[] parts) =>
        new("Test", "hull", 60000f, 20f, new ArmorScheme(BeltInches: 10f, DeckInches: 4f), Array.Empty<string>(), parts) { CitadelLength = 100f };

    private static void Near(float expected, float actual, string what)
    {
        if (!(MathF.Abs(actual - expected) <= MathF.Abs(expected) * 1e-5f)) throw new Exception($"{what}: expected {expected}, got {actual}");
    }

    private static void True(bool condition, string what)
    {
        if (!condition) throw new Exception(what);
    }

    private static void EngineStatEffect()
    {
        // Invented tables in the game's shape: empty slider ranges take the "default" row's values.
        CsvTable Table(string name, string text) => UadCsvParser.ParseVanilla(name, text.Select(c => (byte)c).ToArray(), name);
        var data = new LoadedGameData(new Dictionary<string, CsvTable>
            {
                ["parts"] = Table("parts", "@name,enabled,type,param,stats,beamMin,beamMax,draughtMin,draughtMax\n" +
                    "default,,,,,-10,10,-20,20\n" +
                    "h,,hull,type(bb),\"hull_form(50), beam(0), draught(0)\",,0,,\n"),
                ["stats"] = Table("stats", "@name,op,effect\n" +
                    "hull_form,max,\"engine_weight(+100;-20), vis_mod(0;5)\"\n" +
                    "beam,sum,\"engine_weight(-30;30)\"\n" +
                    "draught,sum,\"engine_weight(-10;10)\"\n"),
            },
            new ParamStore(new Dictionary<string, string>()), Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        var catalog = ShipCatalog.FromGameData(data);
        var hull = catalog.Parts["h"];
        True(hull is { BeamMin: -10f, BeamMax: 0f, DraughtMin: -20f, DraughtMax: 20f }, "empty slider ranges fall back to the default row");
        var stats = catalog.Stats!;
        HullShape Shape(float beam, float draught) => new(beam, hull.BeamMin, hull.BeamMax, draught, hull.DraughtMin, hull.DraughtMax);
        var parts = new[] { hull.Stats };
        // hull_form 50 -> +40; beam at the bottom of its range -> -30; draught at the top -> +10. Summed, not multiplied.
        Near(1.2f, stats.EngineWeight(parts, Shape(-10f, 20f)), "the percentages are summed");
        // A beam three times its range past the bottom clamps to 200 -> +90.
        Near(2.3f, stats.EngineWeight(parts, Shape(20f, 0f)), "the slider stats clamp to 0..200 like any stat");
        // hull_form 200 -> -140, beam -30, draught -10: the sum stops at -99.2.
        Near(0.008f, stats.EngineWeight(new[] { new Dictionary<string, float> { ["hull_form"] = 300f } }, Shape(-10f, -20f)), "the sum is held at -99.2");
        Near(1f, new ShipStatTable(Array.Empty<ShipStatDefinition>()).EngineWeight(parts, Shape(0f, 0f)), "no stats is neutral");
        // hull_form 250 clamps to 200 -> -140; beam +90 and draught +10 keep the sum (-40) above the floor.
        Near(0.6f, stats.EngineWeight(new[] { new Dictionary<string, float> { ["hull_form"] = 250f } }, Shape(20f, 20f)), "ordinary stats clamp to 0..200");
        // Fittings count: the largest hull_form of any part, and a summed stat over hull and fittings.
        var mixed = new ShipStatTable(new[]
        {
            new ShipStatDefinition("hull_form", "max", ShipStatTable.ParseEffects("engine_weight(+100;-20)")),
            new ShipStatDefinition("s", "sum", ShipStatTable.ParseEffects("engine_weight(0;10)")),
        });
        var hullAndFitting = new[]
        {
            new Dictionary<string, float> { ["hull_form"] = 50f, ["s"] = 30f },
            new Dictionary<string, float> { ["hull_form"] = 90f, ["s"] = 20f },
        };
        // hull_form 90 -> -8; s 50 -> +5.
        Near(0.97f, mixed.EngineWeight(hullAndFitting, Shape(0f, 0f)), "max and sum run over hull and fittings");

        // The design sheet multiplies the engine row by it, using the design's sliders.
        var plain = Catalog();
        var shaped = new ShipCatalog(plain.Parts.Values.Select(p => p.Name == "hull"
                ? p with { Stats = hull.Stats, BeamMin = -10f, BeamMax = 0f, DraughtMin = -20f, DraughtMax = 20f } : p).ToDictionary(p => p.Name),
            plain.Guns, plain.Components, plain.HullData, plain.Mounts) { ShipTypes = plain.ShipTypes, Stats = stats };
        float Engines(ShipCatalog c, ShipBlueprint d) => ShipWeightModel.Rows(d, c.Parts["hull"], c, Shipped).Single(r => r.Name == "engines").Weight;
        var design = Design() with { BeamPercent = -10f, DraughtPercent = 20f };
        Near(Engines(plain, design) * 1.2f, Engines(shaped, design), "the engine row carries the stat effect");
        // A fitting with a higher hull_form wins the max: 90 -> -8, beam +30, draught 0 -> 1.22.
        var withFunnel = new ShipCatalog(shaped.Parts.Values.Select(p => p.Name == "funnel"
                ? p with { Stats = new Dictionary<string, float> { ["hull_form"] = 90f } } : p).ToDictionary(p => p.Name),
            plain.Guns, plain.Components, plain.HullData, plain.Mounts) { ShipTypes = plain.ShipTypes, Stats = stats };
        var funnelDesign = Design(new PlacedPart("m", "funnel"));
        Near(Engines(plain, funnelDesign) * 1.22f, Engines(withFunnel, funnelDesign), "the design's fittings count once, with the hull");
        // Sliders at zero: beam at the top of -10..0 -> +30, draught mid-range -> 0, hull_form +40.
        Near(Engines(plain, design) * 1.7f, Engines(shaped, Design()), "sliders at zero sit inside the hull's range");
    }

    private static void WeightFixtures()
    {
        var tech = new DesignTech();
        Near(159.52f, ShipWeightModel.TurretWeight(TwelveInch, 2, false, 1f, Shipped), "turret");
        Near(67.9f, ShipWeightModel.AmmoWeight(TwelveInch, 1, Shipped), "ammo");
        True(ShipWeightModel.AmmoSplit(63, Shipped) == (38, 25), "ammo split");
        Near(8293.671f, ShipWeightModel.HullWeight(0.225f, 60000f, 100f, tech, Shipped), "hull");
        Near(69624.861906f, ShipWeightModel.Horsepower(Battleship, 60000f, 20f), "power");
        Near(2416.223699f, ShipWeightModel.EngineWeight(Battleship, 60000f, 20f, 32f, tech), "engines");
        Near(2915.342714f, ShipWeightModel.BeltWeight(10f, 60000f, 0.6f, "bb", tech, Shipped), "belt");
        Near(1130.555792f, ShipWeightModel.DeckWeight(4f, 60000f, 0.6f, "bb", tech, Shipped), "deck");
        int crew = ShipWeightModel.TotalCrew(Design(), Hull, Catalog(), Shipped);
        True(crew == 722, $"crew: expected 722, got {crew}");
        var (people, quarters) = ShipWeightModel.CrewWeight(crew, 60000f, 0.225f, 2, 1, tech, Shipped);
        Near(306.85f, people, "crew weight");
        Near(454.572539f, quarters, "quarters");
    }

    private static void WeightRows()
    {
        var rows = ShipWeightModel.Rows(Design(new PlacedPart("a", "gun_12_x2") { IsMainGun = true }, new PlacedPart("b", "funnel")), Hull, Catalog(), Shipped);
        WeightRow Row(string name, string part) => rows.Single(r => r.Name == name && r.Part == part);
        Near(43.8f, Row("turret_barrels", "gun_12_x2").Weight, "barrels");
        Near(1100f, Row("part", "funnel").Weight, "funnel");
        Near(9_880_000f, Row("part", "funnel").Cost, "funnel cost");
        Near(17_769_733.952419f, Row("armor_belt", "hull").Cost, "belt cost");

        var plain = ShipDesignEvaluator.Evaluate(Design(), Catalog(), Shipped);
        var armed = ShipDesignEvaluator.Evaluate(Design(new PlacedPart("a", "gun_12_x2")), Catalog(), Shipped);
        True(armed.TotalWeightTons > plain.TotalWeightTons + 250f && armed.TotalCost > plain.TotalCost, "a turret must add weight and cost");
        True(MathF.Abs(armed.TotalWeightTons + armed.RemainingTonnage - 60000f) < 1f, "weight and remaining tonnage must add up");
    }

    private static void Params()
    {
        var hull = PartParams.Parse("type(bb), BB_Modern, var(a;b), g2, g4");
        True(hull.ShipType == "bb" && hull.Generation == 4 && hull.Variations.SequenceEqual(new[] { "a", "b" }), "hull parameters");
        True(PartParams.Parse("need(bc;bb), need(g3;g4)").AreNeedsMetBy(hull), "one option of each need is enough");
        True(!PartParams.Parse("need(bc;bb), need(g3)").AreNeedsMetBy(hull), "every need must be met");
        True(PartParams.Parse("").AreNeedsMetBy(hull), "no needs");
        var stats = PartParams.ParseStats("size(6.5), gun_damage(-92.5), smoke");
        True(stats["gun_damage"] == -92.5f && stats.Count == 2, "stats");
    }

    private static void GunModels()
    {
        GunModelGrade G(string model) => new(model, 1f, 1f, 1f, 1f);
        var none = new HashSet<string>();
        var catalog = new ShipCatalog(new Dictionary<string, PartSpec>(), new Dictionary<string, GunSpec>(), new Dictionary<string, ComponentSpec>(),
            new Dictionary<string, HullDataSpec>(), new Dictionary<string, MountSpec>())
        {
            GunModels = new[]
            {
                new GunModelSpec("gun_6_x1", "", none, none, new[] { G("base1"), G("base2"), G("base3"), G("base4"), G("base5") }),
                new GunModelSpec("gun_6_x1_uk", "gun_6_x1", new HashSet<string> { "britain" }, new HashSet<string> { "dd" }, new[] { G("uk1"), G(""), G("uk3"), G("uk4"), G("uk5") }),
            },
        };
        True(catalog.FindGunModel("gun_6_x1", "britain", "dd", 1)?.Model == "uk1", "national model");
        True(catalog.FindGunModel("gun_6_x1", "britain", "bb", 1)?.Model == "base1", "other ship type");
        True(catalog.FindGunModel("gun_6_x1_side", "france", "dd", 3)?.Model == "base3", "side suffix and other nation");
        True(catalog.FindGunModel("gun_6_x1", "britain", "dd", 2)?.Model == "base2", "override without this mark");
        True(catalog.FindGunModel("gun_9_x1", "britain", "dd", 1) is null, "unknown gun");
    }

    private static void Technologies()
    {
        const string csv = "@name,type,year,effect,component\n"
            + "default,,,,\n"
            + "e1,engine_engine,1890,\"hp(24)\"\n"
            + "e2,engine_engine,1910,\"hp(40), engine(10), boiler(20)\"\n"
            + "e3,engine_engine,1920,\"hp(60)\"\n"
            + "p1,torpedo_prop,1890,\"start, torpedo_range(850), torpedo_speed(25), torpedo_dud(1), torpedo_accuracy(3)\"\n"
            + "p2,torpedo_prop,1906,\"torpedo_range(6000), torpedo_speed(32), torpedo_dud(2.5), torpedo_accuracy(75)\"\n"
            + "p3,torpedo_prop,1909,\"end, torpedo_range(1), torpedo_speed(1)\"\n"
            + "p4,torpedo_prop,1893,\"torpedo_dud(-50), torpedo_accuracy(-50)\",torpedo_prop_fast\n"
            + "x1,projectile_explosive,1900,\"torpedo_dud(5)\"\n"
            + "x2,projectile_explosive,1920,\"torpedo_dud(5)\"\n"
            + "s0,torpedo_size,1899,\"torpedo_damage(60), torpedo_dud(-4.5)\",torpedo_diameter_3\n"
            + "s1,torpedo_size,1909,\"torpedo_damage(120), torpedo_dud(-5.5)\",torpedo_diameter_4\n"
            + "v1,hull,1895,\"stat(vis;-10), stat(smoke; 30)\"\n"
            + "v2,hull,1905,\"stat(vis;4),stat(tspot;25)\"\n"
            + "v3,hull,1915,\"stat(vis;-50)\"\n"
            + "v4,hull,1911,\"stat (smoke ; 5), unstat(vis;99)\"\n";
        var table = UadCsvParser.ParseVanilla("technologies", System.Text.Encoding.UTF8.GetBytes(csv), "technologies.csv");
        var data = new LoadedGameData(new Dictionary<string, CsvTable> { ["technologies"] = table }, Shipped, Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        var tech = DesignTech.ForYear(data, 1912);
        True(tech.HpPerTon == 40f && MathF.Abs(tech.EngineWeight - 0.9f) < 1e-6f && MathF.Abs(tech.BoilerWeight - 0.8f) < 1e-6f, $"engine of 1912: {tech}");
        True(DesignTech.ForYear(data, 1800).HpPerTon == new DesignTech().HpPerTon, "no engine yet");
        var stats = tech.StatPercents;
        True(stats.Count == 3 && stats["vis"] == -6f && stats["smoke"] == 35f && stats["tspot"] == 25f,
            $"stat technologies up to 1912 add up per stat: {string.Join(", ", stats)}");
        True(DesignTech.ForYear(data, 1800).StatPercents.Count == 0, "no stat technologies yet");
        True(DesignTech.ForYear(data, 1912) == tech && DesignTech.ForYear(data, 1912).GetHashCode() == tech.GetHashCode() &&
            new DesignTech() == new DesignTech(), "equal technology compares equal, stat percentages by content");
        True(tech != tech with { StatPercents = new Dictionary<string, float> { ["vis"] = -6f } }, "different stat percentages differ");
        var torpedo = TorpedoTech.ForYear(data, 1912);
        True(torpedo.SpeedKnots == 32f && torpedo.RangeMeters == 6000f && MathF.Abs(torpedo.DamageMod - 2.2f) < 1e-6f, $"torpedo of 1912: {torpedo}");
        // 1 + 2.5 + 5 for the known technologies, -5.5 for the chosen size, nothing for the optional fast propulsion.
        True(MathF.Abs(torpedo.DudMod - 0.97f) < 1e-5f && MathF.Abs(torpedo.AccuracyMod - 1.78f) < 1e-5f, $"reliability of 1912: {torpedo}");
    }

    private static void BarbetteCapacity()
    {
        var result = ShipDesignEvaluator.Evaluate(Design(new PlacedPart("a", "barbette")), Catalog(), Shipped);
        True(result.IsValid, string.Join(", ", result.Issues.Select(i => i.Message)));
    }

    private static void HullArmourRows()
    {
        var tech = new DesignTech
        {
            Effects = new Dictionary<string, float> { ["belt"] = 10f, ["deck"] = -20f, ["belt_c"] = -30f, ["deck_c"] = -50f },
        };
        var armor = new ArmorScheme(BeltInches: 10f, BeltExtendedInches: 2f, DeckInches: 4f, DeckExtendedInches: 1f)
        {
            InnerBelt = new InnerArmor(1f, 0f, 2f),
            InnerDeck = new InnerArmor(0f, 0.5f, 0f),
        };
        var design = Design() with { Armor = armor, CitadelShare = 0.6f };
        var plain = ShipWeightModel.Rows(design, Hull, Catalog(), Shipped);
        var rich = ShipWeightModel.Rows(design with { Tech = tech }, Hull, Catalog(), Shipped);
        WeightRow Row(IReadOnlyList<WeightRow> rows, string name) => rows.Single(r => r.Name == name);
        float PerTon(IReadOnlyList<WeightRow> rows, string name) => Row(rows, name).Cost / Row(rows, name).Weight;
        foreach (var (row, weight, cost) in new[]
                 {
                     ("armor_belt", 0.9f, 1.3f), ("armor_belt_bow", 0.9f, 1.3f), ("armor_inner_belt_1st", 0.9f, 1.3f),
                     ("armor_deck", 1.2f, 1.5f), ("armor_deck_stern", 1.2f, 1.5f), ("armor_inner_deck_2nd", 1.2f, 1.5f),
                 })
        {
            Near(weight, Row(rich, row).Weight / Row(plain, row).Weight, row + " weight technology");
            Near(cost, PerTon(rich, row) / PerTon(plain, row), row + " price technology");
        }

        // Inner layers: d x L(1, high, d/7) x coefficient x T x citadel share, priced at L(5, 12, T/200000).
        float t = design.TargetDisplacementTons;
        Near(2f * ShipWeightModel.Lerp(1f, 5f, 2f / 7f) * Shipped.GetFloat("w_3rd_belt", 0.0001f) * t * 0.6f * ShipWeightModel.Lerp(20f, 1f, t / 5000f),
            Row(plain, "armor_inner_belt_3rd").Weight, "third inner belt weight");
        Near(ShipWeightModel.Lerp(5f, 12f, t / 200000f) / ShipWeightModel.Lerp(5f, 11f, t / 200000f),
            PerTon(plain, "armor_inner_belt_1st") / PerTon(plain, "armor_belt"), "inner plates cost more per ton than outer ones");
        True(!plain.Any(r => r.Name is "armor_inner_belt_2nd" or "armor_inner_deck_1st" or "armor_inner_deck_3rd"), "empty layers add no row");

        // Bow and stern take their own thicknesses when known, otherwise the shared end thickness.
        True(Row(plain, "armor_belt_bow").Weight == Row(plain, "armor_belt_stern").Weight, "a shared end thickness weighs the same at both ends");
        var ends = ShipWeightModel.Rows(design with { Armor = armor with { BeltBowInches = 3f, BeltSternInches = 1f, DeckBowInches = 0f } },
            Hull, Catalog(), Shipped);
        Near(3f * ShipWeightModel.Lerp(1.3f, 6f, 0.75f) / ShipWeightModel.Lerp(1.3f, 6f, 0.25f),
            Row(ends, "armor_belt_bow").Weight / Row(ends, "armor_belt_stern").Weight, "bow and stern belts by their own thickness");
        True(!ends.Any(r => r.Name == "armor_deck_bow") && Row(ends, "armor_deck_stern").Weight == Row(plain, "armor_deck_stern").Weight,
            "an unarmoured bow deck adds no row; the stern keeps the shared thickness");
    }

    private static void TechnologyPrices()
    {
        const string csv = "@name,type,year,effect,component\n"
            + "default,,,,\n"
            + "r1,gun_mech,1890,\"cost(gun;-30), cost(hull;-20), shell_cost(-50), he_cost(-20), armor_c(-10), fuel_c(-100), anti_torp_weight(-40), tech_gun_length_limit(5), weight(gun;-20), weight(funnel;50), gun(12;3), ammo_amount(20), shell_weight(-10), ap_ratio_main(50), ap_ratio_sec(-50), ap_weight(-20), he_weight(40)\"\n"
            + "r2,gun_mech,1900,\"tech_gun_length_limit(10), cost(funnel;10), gun(12;2), gun(12.0;4)\"\n"
            + "c1,gun_mech,1950,\"cost(gun;-1000)\",comp_a\n"
            + "c2,armor_quality,1890,\"armor_c(-20)\",comp_b\n";
        var table = UadCsvParser.ParseVanilla("technologies", System.Text.Encoding.UTF8.GetBytes(csv), "technologies.csv");
        var data = new LoadedGameData(new Dictionary<string, CsvTable> { ["technologies"] = table }, Shipped, Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        var tech = DesignTech.FromTechnologies(data, new[] { "r1", "r2", "c1", "c2", "missing" }, new[] { "comp_b" });
        Near(1.3f, tech.PartCost("gun"), "gun cost, without the component the ship does not carry");
        Near(1.2f, tech.PartCost("hull"), "hull cost");
        Near(0.9f, tech.PartCost("funnel"), "funnel cost");
        Near(1f, tech.PartCost("tower_main"), "no technology for the tower");
        Near(1.3f, tech.ArmorCost, "armour cost sums the researched and the carried component");
        Near(10f, tech.Maxima["tech_gun_length_limit"], "longest gun length");
        True(tech != DesignTech.FromTechnologies(data, new[] { "r1", "r2", "c1", "c2" }, new[] { "comp_a", "comp_b" }), "a different component changes the technology");
        True(tech == DesignTech.FromTechnologies(data, new[] { "c2", "r2", "r1", "c1" }, new[] { "comp_b" }) &&
            tech.GetHashCode() == DesignTech.FromTechnologies(data, new[] { "c2", "r2", "r1" }, new[] { "comp_b" }).GetHashCode(), "order does not matter");
        var year = DesignTech.ForYear(data, 1895);
        Near(1.3f, year.PartCost("gun"), "a year's technology");
        Near(1.3f, year.ArmorCost, "a year's armour cost");
        Near(5f, year.Maxima["tech_gun_length_limit"], "a year's longest gun");

        // Fractional sums do not depend on the order of the list.
        const string fractions = "@name,type,year,effect,component\n" + "default,,,,\n"
            + "f1,hull,1890,\"shell_cost(0.1)\"\n" + "f2,hull,1890,\"shell_cost(0.2)\"\n" + "f3,hull,1890,\"shell_cost(1)\"\n";
        var fractionData = new LoadedGameData(new Dictionary<string, CsvTable>
            { ["technologies"] = UadCsvParser.ParseVanilla("technologies", System.Text.Encoding.UTF8.GetBytes(fractions), "technologies.csv") },
            Shipped, Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        var forward = DesignTech.FromTechnologies(fractionData, new[] { "f1", "f2", "f3" }, Array.Empty<string>());
        var backward = DesignTech.FromTechnologies(fractionData, new[] { "f3", "f2", "f1" }, Array.Empty<string>());
        True(forward == backward && forward.GetHashCode() == backward.GetHashCode(), "fractional sums in any order");

        // A year keeps only the newest component of each kind.
        const string kinds = "@name,type,year,effect,component\n" + "default,,,,\n"
            + "a1,armor_quality,1890,\"armor_c(-10)\",armor_a\n" + "a2,armor_quality,1900,\"armor_c(-30)\",armor_b\n"
            + "a3,armor_quality,1910,\"armor_c(-70)\",armor_c\n";
        const string componentRows = "@name,type\n" + "default,\n" + "armor_a,armor\n" + "armor_b,armor\n" + "armor_c,armor\n";
        var kindData = new LoadedGameData(new Dictionary<string, CsvTable>
            {
                ["technologies"] = UadCsvParser.ParseVanilla("technologies", System.Text.Encoding.UTF8.GetBytes(kinds), "technologies.csv"),
                ["components"] = UadCsvParser.ParseVanilla("components", System.Text.Encoding.UTF8.GetBytes(componentRows), "components.csv"),
            }, Shipped, Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        Near(1.3f, DesignTech.ForYear(kindData, 1905).ArmorCost, "only the newer armour component of 1905 counts");
        Near(1.1f, DesignTech.ForYear(kindData, 1895).ArmorCost, "the only armour component of 1895");

        // Unclamped length remap from -20 to the longest researched length, 10, onto -0.2..0.3, for a gun of standard length.
        Near(1.3f + (-0.2f + 20f / 30f * 0.5f), ShipWeightModel.GunCost(12f, false, tech, Shipped, 0f), "gun cost with the standard length");
        Near(1.3f, ShipWeightModel.GunCost(12f, false, tech, Shipped), "gun cost without a length step");
        Near(1.5f + (38f * 1f + 25f * 1.2f) / 63f, ShipWeightModel.ShellCost(63, tech, Shipped), "shell cost");

        var design = Design(new PlacedPart("a", "gun_12_x2") { IsMainGun = true }, new PlacedPart("b", "funnel")) with { Armor = new ArmorScheme(BeltInches: 10f, DeckInches: 4f, TurretInches: 10f) };
        var plain = ShipWeightModel.Rows(design, Hull, Catalog(), Shipped);
        var rich = ShipWeightModel.Rows(design with { Tech = tech }, Hull, Catalog(), Shipped);
        WeightRow Row(IReadOnlyList<WeightRow> rows, string name) => rows.Single(r => r.Name == name);
        float PerTon(IReadOnlyList<WeightRow> rows, string name) => Row(rows, name).Cost / Row(rows, name).Weight;
        Near(1.1f * 1.1f, PerTon(rich, "hull") / PerTon(plain, "hull"), "hull price goes with (C + 1) squared");
        float turretCost = ShipWeightModel.GunCost(12f, false, tech, Shipped);
        Near(turretCost * ShipWeightModel.MaterialPrice(ShipMaterial.Turret, Shipped), PerTon(rich, "turret"), "turret price");
        Near(turretCost * ShipWeightModel.MaterialPrice(ShipMaterial.Barrel, Shipped), PerTon(rich, "turret_barrels"), "barrel price");
        // A main calibre: 57 AP rounds (63 x 0.6 x 1.5, rounded up) and 6 HE.
        Near(1.5f + (57f * 1f + 6f * 1.2f) / 63f, ShipWeightModel.ShellCost(63, tech, Shipped, ShipWeightModel.ApRatioPercent(12f, tech, Shipped)),
            "shell cost with the main gun AP ratio");
        Near((1.5f + (57f * 1f + 6f * 1.2f) / 63f) * ShipWeightModel.MaterialPrice(ShipMaterial.Ammo, Shipped), PerTon(rich, "ammo"), "ammunition price");
        Near(63f * 2.5f * 1.2f * (388f * 1.1f * (57f * 1.25f * 1.2f + 6f * 0.9f * 0.6f) / 63f) / 1000f, Row(rich, "ammo").Weight, "ammunition weight");
        Near(-50f, ShipWeightModel.ApRatioPercent(4f, tech, Shipped), "a secondary calibre uses the secondary AP ratio");
        Near(turretCost * 1.3f / ShipWeightModel.GunCost(12f, false, new DesignTech(), Shipped), PerTon(rich, "armor_turret") / PerTon(plain, "armor_turret"),
            "turret armour price");
        Near(5_200_000f * 0.9f * 1.9f, rich.Single(r => r.Part == "funnel").Cost, "part price");
        Near(2f, PerTon(rich, "op_range") / PerTon(plain, "op_range"), "fuel price");
        Near(1.2f, Row(rich, "turret").Weight / Row(plain, "turret").Weight, "gun weight technology");
        Near(1100f * 0.5f, rich.Single(r => r.Part == "funnel").Weight, "part weight technology");
        Near(1f, Row(rich, "turret_barrels").Weight / Row(plain, "turret_barrels").Weight, "barrels keep their weight");
        Near(1.2f, Row(rich, "armor_turret").Weight / Row(plain, "armor_turret").Weight, "turret armour follows the turret once");
        True(tech.GunGrade(12f) == 4 && tech.GunGrade(11f) == 1, "the highest gun mark of a calibre, however it is written");

        // A gun's length step: unclamped remaps from -20 to the longest researched length, 10.
        var gun = new PlacedPart("a", "gun_12_x2") { Length = 4f };
        var longGun = ShipWeightModel.Rows(design with { Tech = tech, PlacedParts = new[] { gun } }, Hull, Catalog(), Shipped);
        float step = 24f / 30f;
        Near(Row(rich, "turret").Weight * (0.9f + step * 0.25f), Row(longGun, "turret").Weight, "turret weight with length");
        Near(Row(rich, "turret_barrels").Weight * (1f - 0.2f + step * 0.4f), Row(longGun, "turret_barrels").Weight,
            "barrel weight with length");
        Near(ShipWeightModel.GunCost(12f, false, tech, Shipped, 4f), PerTon(longGun, "turret") / ShipWeightModel.MaterialPrice(ShipMaterial.Turret, Shipped),
            "gun price with length");

        // A gun's own armour replaces the ship's, and calibre alone decides main or secondary armour.
        var ownArmor = ShipWeightModel.Rows(design with { PlacedParts = new[] { new PlacedPart("a", "gun_12_x2") { SideArmorInches = 5f, TopArmorInches = 2f, BarbetteArmorInches = 3f } } },
            Hull, Catalog(), Shipped);
        float turretWeight = Row(ownArmor, "turret").Weight;
        Near(5f * Lerp(1.6f, 3.15f, 5f / 25f) * 0.06f * turretWeight, Row(ownArmor, "armor_turret").Weight, "a gun's own side armour, as a main gun");
        Near(2f * Lerp(1.7f, 2.5f, 2f / 25f) * 0.03f * turretWeight, Row(ownArmor, "armor_turret_top").Weight, "a gun's own top armour");
        Near(3f * Lerp(1f, 3f, 3f / 15f) * 0.03f * turretWeight, Row(ownArmor, "armor_turret_barbette").Weight, "a gun's own barbette armour");
        var threshold = new ParamStore(new Dictionary<string, string> { ["w_small_gun_armor_threshold"] = "13" });
        var secondary = ShipWeightModel.Rows(design with { PlacedParts = new[] { new PlacedPart("a", "gun_12_x2") { IsMainGun = true, SideArmorInches = 5f } } }, Hull, Catalog(), threshold);
        True(secondary.Any(r => r.Name == "small_gun_side") && secondary.All(r => r.Name != "armor_turret"), "below the threshold a gun is secondary");
        True(plain.All(r => r.Name != "antitorpedo"), "no anti-torpedo weight without its technology");
        Near(0.05882353f * 60000f * 0.4f, Row(rich, "antitorpedo").Weight, "anti-torpedo weight");
        Near(Lerp(8f, 16f, 0.6f), Row(rich, "antitorpedo").Cost / (Row(rich, "antitorpedo").Weight * ShipWeightModel.MaterialPrice(ShipMaterial.AntiTorp, Shipped) * Hull.CostMod),
            "anti-torpedo price");
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static void BoredGuns()
    {
        var thirteen = new GunSpec("13", 13f, 1f, 0f, 1f)
        {
            BaseWeight = 120f, Ammo = 63, Marks = new[] { new GunMark(BarrelWeight: 30f, ShellWeightKg: 500f) },
        };
        var bored = ShipWeightModel.Bored(TwelveInch, thirteen, 0.4f, 1);
        Near(99.7f + (120f * 0.975f - 99.7f) * 0.4f, bored.BaseWeight, "turret weight");
        Near(21.9f + (30f * 0.975f - 21.9f) * 0.4f, bored.Mark(1).BarrelWeight, "barrel weight");
        Near(388f + (500f * 0.975f - 388f) * 0.4f, bored.Mark(1).ShellWeightKg, "shell weight");
        True(ReferenceEquals(ShipWeightModel.Bored(TwelveInch, null, 0.4f, 1), TwelveInch), "no next calibre: unchanged");
        True(ReferenceEquals(ShipWeightModel.Bored(TwelveInch, thirteen, -0.3f, 1), TwelveInch), "a narrowed bore counts as none");
        Near(120f * 0.975f, ShipWeightModel.Bored(TwelveInch, thirteen, 1.5f, 1).BaseWeight, "widening clamps at one inch");
        // A lighter next turret never makes the bored turret lighter; barrels and shells have no such floor.
        var light = thirteen with { BaseWeight = 50f, Marks = new[] { new GunMark(BarrelWeight: 10f, ShellWeightKg: 100f) } };
        var down = ShipWeightModel.Bored(TwelveInch, light, 0.5f, 1);
        Near(99.7f, down.BaseWeight, "turret floor");
        Near(21.9f + (10f * 0.975f - 21.9f) * 0.5f, down.Mark(1).BarrelWeight, "barrels follow down");

        // Through the weight sheet: barrels skip the length adjustment when no next calibre exists.
        ShipCatalog Only(params GunSpec[] guns) => new(new[] { Hull, Turret }.ToDictionary(p => p.Name),
            guns.ToDictionary(g => g.Name), new Dictionary<string, ComponentSpec>(),
            new Dictionary<string, HullDataSpec>(), new Dictionary<string, MountSpec>()) { ShipTypes = new Dictionary<string, ShipTypeSpec> { ["bb"] = Battleship } };
        ShipCatalog withNext = Only(TwelveInch, thirteen), alone = Only(TwelveInch);
        var gun = new PlacedPart("a", Turret.Name) { BoreInches = 0.4f };
        float Row(ShipCatalog catalog, PlacedPart placed, string name) =>
            ShipWeightModel.Rows(Design(placed), Hull, catalog, Shipped).Single(r => r.Name == name).Weight;
        Near(2 * bored.Mark(1).BarrelWeight, Row(withNext, gun, "turret_barrels"), "bored barrels in the sheet");
        Near(2 * 21.9f, Row(alone, gun, "turret_barrels"), "no next calibre in the sheet");
        var tech = new DesignTech { Maxima = new Dictionary<string, float> { ["tech_gun_length_limit"] = 20f } };
        float Barrels(ShipCatalog catalog) => ShipWeightModel.Rows(Design(gun with { Length = 20f }) with { Tech = tech }, Hull, catalog, Shipped)
            .Single(r => r.Name == "turret_barrels").Weight;
        True(Barrels(withNext) > 2 * bored.Mark(1).BarrelWeight * 1.1f, "length lengthens barrels with a next calibre");
        Near(2 * 21.9f, Barrels(alone), "length skipped without a next calibre");
    }

    private static void BarbetteTechnology()
    {
        var technologies = UadCsvParser.ParseVanilla("technologies",
            ("@name,effect,component\nlayout,\"weight(gun;-20), weight(barbette;-10)\",barbette_thickness_2\n" +
             "casting,weight(gun;-5),\n").Select(c => (byte)c).ToArray(), "synthetic technologies");
        var compTypes = UadCsvParser.ParseVanilla("compTypes",
            "@name,Comp_Needs,#\nbarbette,needs_caliber(5),\nother,,needs_caliber(7)\n"u8.ToArray(), "synthetic component types");
        LoadedGameData Data(params (string Name, CsvTable Table)[] tables) => new(tables.ToDictionary(t => t.Name, t => t.Table),
            new ParamStore(new Dictionary<string, string>()), Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        var tech = DesignTech.FromTechnologies(Data(("technologies", technologies), ("compTypes", compTypes)),
            new[] { "layout", "casting" }, new[] { "barbette_thickness_2" });
        Near(5f, tech.BarbetteMinCaliber, "smallest needed calibre across component types");
        Near(1.25f, tech.PartWeight("gun", 5f), "at the threshold every technology counts");
        Near(1.05f, tech.PartWeight("gun", 4f), "below it barbette technologies do not");
        Near(1.1f, tech.PartWeight("barbette", 12f), "barbettes of a large calibre");
        Near(1f, tech.PartWeight("barbette", 0f), "a barbette below the threshold");
        Near(1.25f, tech.PartWeight("gun"), "no calibre given counts everything");
        var unlimited = DesignTech.FromTechnologies(Data(("technologies", technologies)), new[] { "layout", "casting" }, new[] { "barbette_thickness_2" });
        Near(1.25f, unlimited.PartWeight("gun", 2f), "without a calibre need there is no threshold");
        True(!tech.Equals(unlimited), "the threshold is part of equality");
        // Through the weight sheet: a four-inch turret and a barbette skip the barbette technology, a five-inch turret takes it.
        var four = new PartSpec("gun_4_x1", "gun", "", 0f, 0f, 10f, 102f, 1, 0f, 0f, 0f) { MountPoints = new HashSet<string> { "center" } };
        var five = new PartSpec("gun_5_x1", "gun", "", 0f, 0f, 10f, 127f, 1, 0f, 0f, 0f) { MountPoints = new HashSet<string> { "center" } };
        var gunRow = TwelveInch with { BaseWeight = 10f };
        var sheet = new ShipCatalog(new[] { Hull, four, five, Barbette }.ToDictionary(p => p.Name),
            new Dictionary<string, GunSpec> { ["4"] = gunRow with { Name = "4", CaliberInch = 4f }, ["5"] = gunRow with { Name = "5", CaliberInch = 5f } },
            new Dictionary<string, ComponentSpec>(), new Dictionary<string, HullDataSpec>(), new Dictionary<string, MountSpec>())
            { ShipTypes = new Dictionary<string, ShipTypeSpec> { ["bb"] = Battleship } };
        var light = Barbette with { Name = "small_barbette", Caliber = 76f, Weight = 100f };
        var sheetWithBarbette = new ShipCatalog(sheet.Parts.Values.Append(light).ToDictionary(p => p.Name), sheet.Guns,
            new Dictionary<string, ComponentSpec>(), new Dictionary<string, HullDataSpec>(), new Dictionary<string, MountSpec>())
            { ShipTypes = sheet.ShipTypes };
        var rows = ShipWeightModel.Rows(Design(new PlacedPart("a", four.Name), new PlacedPart("b", five.Name), new PlacedPart("c", light.Name))
            with { Tech = tech }, Hull, sheetWithBarbette, Shipped);
        Near(10f * 1.05f, rows.Single(r => r.Name == "turret" && r.Part == four.Name).Weight, "four-inch turret");
        Near(10f * 1.25f, rows.Single(r => r.Name == "turret" && r.Part == five.Name).Weight, "five-inch turret");
        Near(1.25f * 100f, rows.Single(r => r.Part == light.Name).Weight, "small barbette: raw rows weigh 1.25 times the part");

        // A two-inch gun narrowed by 0.3 inch is weighed from the one-inch gun toward the two-inch, 0.7 of the way.
        var one = new GunSpec("1", 1f, 1f, 0f, 1f) { BaseWeight = 1f, Ammo = 10, Marks = new[] { new GunMark(BarrelWeight: 0.2f, ShellWeightKg: 0.5f) } };
        var two = new GunSpec("2", 2f, 1f, 0f, 1f) { BaseWeight = 3f, Ammo = 10, Marks = new[] { new GunMark(BarrelWeight: 1f, ShellWeightKg: 2f) } };
        var small = new PartSpec("gun_2_x1", "gun", "", 0f, 0f, 3f, 51f, 1, 0f, 0f, 0f) { MountPoints = new HashSet<string> { "center" } };
        var catalog = new ShipCatalog(new[] { Hull, small }.ToDictionary(p => p.Name), new Dictionary<string, GunSpec> { ["1"] = one, ["2"] = two },
            new Dictionary<string, ComponentSpec>(), new Dictionary<string, HullDataSpec>(), new Dictionary<string, MountSpec>())
            { ShipTypes = new Dictionary<string, ShipTypeSpec> { ["bb"] = Battleship } };
        float Barrels(PlacedPart placed) => ShipWeightModel.Rows(Design(placed), Hull, catalog, Shipped).Single(r => r.Name == "turret_barrels").Weight;
        // The shortest length step gives the barrels the low end of the length adjustment (0.8 here).
        var narrowed = new PlacedPart("a", small.Name) { BoreInches = -0.3f, Length = -10f };
        Near((0.2f + (1f * 0.975f - 0.2f) * 0.7f) * 0.8f, Barrels(narrowed), "narrowed two-inch barrels");
        Near(1f, Barrels(narrowed with { Length = null }), "without a saved calibre choice the bore is ignored below two inches");
    }

    private static void ShipExtras()
    {
        var p = new ParamStore(new Dictionary<string, string>
        {
            ["mines_cost_mod"] = "8250", ["minesweep_cost_mod"] = "11250", ["quarters_weight_to_cost_mod"] = "5000",
            ["training_cost_min"] = "0.1", ["training_cost_max"] = "0.33",
        });
        var tech = new DesignTech { Effects = new Dictionary<string, float> { ["minesweight"] = 40f, ["minesweep_weight"] = 10f, ["depth_charge"] = 20f } };
        Near(70f, ShipWeightModel.MineWeight(tech), "mine, sweep and depth charge tons");
        Near(40f * 8250f + 10f * 11250f + 20f * 8250f, ShipWeightModel.MineCost(tech, p), "depth charges use the mine rate");
        Near(20f * 3.5f, ShipWeightModel.MineCost(new DesignTech { Effects = new Dictionary<string, float> { ["depth_charge"] = 20f } },
            new ParamStore(new Dictionary<string, string>())), "depth charge fallback rate");
        Near(1000f * 0.1f * 1f + 2f * 5000f, ShipWeightModel.ExtraCost(1000f, 2f, 0, 2, p), "training and quarters outside the campaign");
        Near(2f * 5000f, ShipWeightModel.ExtraCost(1000f, 2f, 0, 2, p, chargeTraining: false), "quarters only in the campaign");

        // Through the evaluator: a component's table weight is a choice probability, not tons.
        var heavy = new ComponentSpec("heavy_choice", "armor", 500f);
        var catalog = new ShipCatalog(new[] { Hull }.ToDictionary(x => x.Name), new Dictionary<string, GunSpec>(),
            new Dictionary<string, ComponentSpec> { [heavy.Name] = heavy }, new Dictionary<string, HullDataSpec>(), new Dictionary<string, MountSpec>())
            { ShipTypes = new Dictionary<string, ShipTypeSpec> { ["bb"] = Battleship } };
        var plain = Design() with { Quarters = 2 };
        float sheetOf(ShipBlueprint b) => ShipWeightModel.Rows(b, Hull, catalog, p).Sum(r => r.Cost);
        var baseline = ShipDesignEvaluator.Evaluate(plain, catalog, p);
        var chosen = ShipDesignEvaluator.Evaluate(plain with { ComponentNames = new[] { heavy.Name } }, catalog, p);
        Near(baseline.TotalWeightTons, chosen.TotalWeightTons, "a chosen component adds no tons by itself");
        var mined = ShipDesignEvaluator.Evaluate(plain with { Tech = tech }, catalog, p);
        Near(baseline.TotalWeightTons + 70f, mined.TotalWeightTons, "mine technology tons");
        float minedSheet = ShipWeightModel.Rows(plain with { Tech = tech }, Hull, catalog, p).Sum(r => r.Cost);
        Near(minedSheet - sheetOf(plain) + baseline.TotalCost + ShipWeightModel.MineCost(tech, p)
            + (minedSheet - sheetOf(plain)) * 0.1f, mined.TotalCost, "mine technology cost");
        var campaign = ShipDesignEvaluator.Evaluate(plain with { InCampaign = true }, catalog, p);
        float sheet = sheetOf(plain);
        Near(baseline.TotalCost - sheet * 0.1f, campaign.TotalCost, "campaign ships skip the training cost");

        // A default design for a year leaves optional mines and depth charges out but keeps other components.
        var dated = UadCsvParser.ParseVanilla("technologies",
            ("@name,year,effect,component\nmine_tech,1900,minesweight(40),mines_1\ndc_tech,1900,depth_charge(20),dc_1\n" +
             "belt_tech,1900,belt(5),belt_1\nold_sweep,1895,hull(3),sweep_old\nnew_sweep,1905,\"minesweep_weight(30), hull(9)\",sweep_new\n")
            .Select(c => (byte)c).ToArray(), "dated technologies");
        // Both sweep technologies are one component kind: the newer, which adds tons, is skipped and the older kept.
        var kinds = UadCsvParser.ParseVanilla("components", "@name,type\nsweep_old,minesweep\nsweep_new,minesweep\n"u8.ToArray(), "component kinds");
        var year = DesignTech.ForYear(new LoadedGameData(new Dictionary<string, CsvTable> { ["technologies"] = dated, ["components"] = kinds },
            new ParamStore(new Dictionary<string, string>()), Array.Empty<string>(), Array.Empty<DataDiagnostic>()), 1910);
        Near(0f, ShipWeightModel.MineWeight(year), "no mines or depth charges by default");
        Near(5f, year.Effects.GetValueOrDefault("belt"), "other component technologies still count");
        Near(3f, year.Effects.GetValueOrDefault("hull"), "the older technology of a kind whose newest adds tons");
    }

    private static void CitadelExtents()
    {
        // Two markers: padded by four at each end.
        var (min, max) = CitadelExtent.Of(-100f, 100f, new[] { -30f, 50f, 10f });
        Near(-34f, min, "aft end"); Near(54f, max, "fore end");
        // Fewer than two: a fifth of the hull in from each end.
        (min, max) = CitadelExtent.Of(-100f, 100f, new[] { 10f });
        Near(-60f, min, "default aft"); Near(60f, max, "default fore");
        // Too short a stretch grows forward to a fifth of the hull.
        (min, max) = CitadelExtent.Of(-100f, 100f, new[] { 0f, 1f });
        Near(-4f, min, "short aft"); Near(36f, max, "short fore");
        Near(1f, CitadelExtent.Share(-5f, 200f), "reversed share counts as whole");
        Near(1f, CitadelExtent.Share(5f, 0f), "no hull counts as whole");
        Near(0.25f, CitadelExtent.Share(50f, 200f), "share");

        var bb = Battleship with { MainFrom = 11f, MainTo = 18f };
        var dd = new ShipTypeSpec("dd", "Destroyer", 1f, 1f, 1f, 1f, 0f, 0f, 0f) { MainFrom = 3f, MainTo = 5f };
        var main = new PartSpec("gun_12_x1", "gun", "", 0f, 0f, 60f, 305f, 1, 0f, 0f, 0f) { MountPoints = new HashSet<string> { "center" } };
        var casemate = new PartSpec("casemate_12", "gun", "", 0f, 0f, 30f, 305f, 1, 0f, 0f, 0f) { MountPoints = new HashSet<string> { "casemate" } };
        var small = new PartSpec("gun_6_x1", "gun", "", 0f, 0f, 5f, 152f, 1, 0f, 0f, 0f) { MountPoints = new HashSet<string> { "center" } };
        var tube = new PartSpec("torpedo_x2", "torpedo", "", 0f, 0f, 5f, 0f, 2, 0f, 0f, 0f);
        True(CitadelExtent.IsMarker(main, bb) && CitadelExtent.IsMarker(Funnel, bb), "main turret and funnel mark the citadel");
        True(!CitadelExtent.IsMarker(casemate, bb) && !CitadelExtent.IsMarker(small, bb), "casemates and secondaries do not");
        True(!CitadelExtent.IsMarker(tube, bb) && CitadelExtent.IsMarker(tube, dd), "torpedo tubes only on destroyers and torpedo boats");
        True(CitadelExtent.IsMarker(tube, null, "tb") && !CitadelExtent.IsMarker(tube, null, "ca"), "the ship class decides tubes without a type");
        PartSpec Gun(float mm) => new($"gun_{mm}", "gun", "", 0f, 0f, 10f, mm, 1, 0f, 0f, 0f) { MountPoints = new HashSet<string> { "center" } };
        True(CitadelExtent.IsMarker(Gun(11f * 25.4f), bb) && CitadelExtent.IsMarker(Gun(18f * 25.4f), bb), "main calibre bounds are inclusive");
        True(!CitadelExtent.IsMarker(Gun(10f * 25.4f), bb) && !CitadelExtent.IsMarker(Gun(19f * 25.4f), bb), "outside the main calibre range");
        True(CitadelExtent.IsMarker(Gun(152f), null), "any turret marks the citadel without a type");
        (min, max) = CitadelExtent.Of(-100f, 100f, new[] { float.NaN, 20f, float.PositiveInfinity });
        Near(-60f, min, "non-finite positions are ignored"); Near(60f, max, "non-finite positions are ignored");

        // An imported design: hull bounds from its length, markers from its saved parts.
        var catalog = new ShipCatalog(new[] { Hull, main, casemate, small, Funnel }.ToDictionary(p => p.Name),
            new Dictionary<string, GunSpec>(), new Dictionary<string, ComponentSpec>(), new Dictionary<string, HullDataSpec>(),
            new Dictionary<string, MountSpec>()) { ShipTypes = new Dictionary<string, ShipTypeSpec> { ["bb"] = bb } };
        var saved = new SavedShip("Imported", "bb", "britain", "hull", 60000f, 1910, 200f, 30f, new Dictionary<string, float>(), new[]
        {
            new SavedShipPart("hull", 0f, 0f, 0f, 0f), new SavedShipPart("gun_12_x1", 0f, 0f, 66f, 0f),
            new SavedShipPart("gun_12_x1", 0f, 0f, -40f, 0f), new SavedShipPart("funnel", 0f, 0f, 10f, 0f),
            new SavedShipPart("casemate_12", 0f, 0f, 90f, 0f), new SavedShipPart("gun_6_x1", 0f, 0f, -90f, 0f),
        });
        var shares = CampaignFleet.ImportedCitadel(saved, catalog);
        Near(114f, shares.Length, "imported citadel length");
        Near(114f / 200f, shares.CitadelShare, "imported citadel share");
        Near(30f / 200f, shares.BowShare, "imported bow share");
        Near(56f / 200f, shares.SternShare, "imported stern share");
    }

    private static void ImportedFittings()
    {
        var single = new PartSpec("gun_12_x1", "gun", "", 0f, 0f, 60f, 305f, 1, 0f, 0f, 0f) { MountPoints = new HashSet<string> { "center" } };
        var casemate = new PartSpec("casemate_12", "gun", "", 0f, 0f, 30f, 305f, 1, 0f, 0f, 0f) { MountPoints = new HashSet<string> { "casemate" } };
        var small = new PartSpec("gun_3_x1", "gun", "", 0f, 0f, 5f, 76f, 1, 0f, 0f, 0f) { MountPoints = new HashSet<string> { "center" } };
        var catalog = new ShipCatalog(new[] { Hull, Turret, single, casemate, small, Funnel }.ToDictionary(p => p.Name),
            new Dictionary<string, GunSpec> { ["12"] = TwelveInch }, new Dictionary<string, ComponentSpec>(), new Dictionary<string, HullDataSpec>(),
            new Dictionary<string, MountSpec>()) { ShipTypes = new Dictionary<string, ShipTypeSpec> { ["bb"] = Battleship } };
        var saved = new SavedShip("Imported", "bb", "britain", "hull", 60000f, 1910, 200f, 30f, new Dictionary<string, float>(),
            new[] { "hull", "gun_12_x2", "gun_12_x1", "casemate_12", "gun_3_x1", "funnel", "unknown" }.Select(n => new SavedShipPart(n, 0f, 0f, 0f, 0f)).ToArray());
        // The turret choice was saved on the single mount; the casemate of the same calibre has its own.
        var inputs = new SavedShipDesignInputs(new Dictionary<string, string>(), Array.Empty<string>(), null, null, null, null, null, null)
        {
            TurretCalibers = new[] { new SavedTurretCaliber("gun_12_x1", 7.62f, 3, false), new SavedTurretCaliber("casemate_12", -5.08f, -2, true) },
            TurretArmors = new[] { new SavedTurretArmor("gun_12_x1", 50.8f, 254f, 127f, false), new SavedTurretArmor("casemate_12", 25.4f, 76.2f, 0f, true) },
        };
        var tech = new DesignTech { Maxima = new Dictionary<string, float> { ["gun;12"] = 3f } };
        var fittings = CampaignFleet.ImportedFittings(saved, inputs, tech, catalog);
        True(fittings.Length == 5, $"every known part but the hull: {fittings.Length}");
        // The saved bore offset, in millimetres, becomes inches to one decimal; guns without a saved calibre have none.
        True(fittings.Where(f => f.PartName.StartsWith("gun_12", StringComparison.Ordinal)).All(f => f.BoreInches == 0.3f), "widened bore");
        True(fittings.Single(f => f.PartName == "casemate_12").BoreInches == -0.2f, "narrowed casemate bore");
        True(fittings.Single(f => f.PartName == "gun_3_x1").BoreInches == 0f, "no saved calibre, no bore");
        True(new DesignTech().TorpedoGrade == 1 && new DesignTech { Maxima = new Dictionary<string, float> { ["torp_mark"] = 7f } }.TorpedoGrade == 5,
            "torpedo mark defaults to 1 and stops at 5");
        var tube = new PartSpec("torpedo_x2", "torpedo", "", 0f, 0f, 5f, 0f, 2, 0f, 0f, 0f);
        var withTube = new ShipCatalog(catalog.Parts.Values.Append(tube).ToDictionary(p => p.Name), catalog.Guns,
            new Dictionary<string, ComponentSpec>(), new Dictionary<string, HullDataSpec>(), new Dictionary<string, MountSpec>()) { ShipTypes = catalog.ShipTypes };
        var torpedoed = CampaignFleet.ImportedFittings(saved with { Parts = saved.Parts.Append(new SavedShipPart(tube.Name, 0f, 0f, 0f, 0f)).ToArray() },
            inputs, tech with { Maxima = new Dictionary<string, float>(tech.Maxima) { ["torp_mark"] = 3f } }, withTube);
        True(torpedoed.Single(f => f.PartName == tube.Name).Grade == 3, "imported torpedo tubes take the technology's torpedo mark");
        // From technologies: the highest mark wins and a fractional mark is truncated; the sheet uses that mark's multipliers.
        var marks = UadCsvParser.ParseVanilla("technologies",
            "@name,effect\nmk2,torp_mark(2)\nmk3,torp_mark(3.7)\nmk1,\"start, torp_mark(1)\"\n"u8.ToArray(), "torpedo marks");
        var marked = DesignTech.FromTechnologies(new LoadedGameData(new Dictionary<string, CsvTable> { ["technologies"] = marks },
            new ParamStore(new Dictionary<string, string>()), Array.Empty<string>(), Array.Empty<DataDiagnostic>()), new[] { "mk1", "mk2", "mk3" }, Array.Empty<string>());
        True(marked.TorpedoGrade == 3, $"highest torpedo mark, truncated: {marked.TorpedoGrade}");
        var tubeCatalog = new ShipCatalog(new[] { Hull, tube }.ToDictionary(p => p.Name), new Dictionary<string, GunSpec>(),
            new Dictionary<string, ComponentSpec>(), new Dictionary<string, HullDataSpec>(), new Dictionary<string, MountSpec>())
        {
            ShipTypes = new Dictionary<string, ShipTypeSpec> { ["bb"] = Battleship },
            TorpedoTubes = new Dictionary<string, TorpedoTubeRow> { [tube.Name] = new(2f, 3f, new[] { 1f, 1.1f, 1.2f, 1.3f, 1.4f }, new[] { 1f, 2f, 3f, 4f, 5f }) },
        };
        var priced = new ParamStore(new Dictionary<string, string> { ["price_torpedoes"] = "2000" });
        var tubeRow = ShipWeightModel.Rows(Design(new PlacedPart("t", tube.Name) { Grade = marked.TorpedoGrade }), Hull, tubeCatalog, priced)
            .Single(r => r.Name == "torpedo");
        Near(2f * 1.2f, tubeRow.Weight, "mark three tube weight");
        Near(3f * 3f, tubeRow.Cost / tubeRow.Weight / 2000f, "mark three tube price");
        foreach (var gun in fittings.Where(f => f.PartName.StartsWith("gun_12", StringComparison.Ordinal)))
        {
            True(gun.Grade == 3 && gun.Length == 3f, $"{gun.PartName}: calibre choice from the other mount of that calibre, {gun}");
            Near(10f, gun.SideArmorInches!.Value, gun.PartName + " side armour");
            Near(2f, gun.TopArmorInches!.Value, gun.PartName + " top armour");
            Near(5f, gun.BarbetteArmorInches!.Value, gun.PartName + " barbette armour");
        }
        var side = fittings.Single(f => f.PartName == "casemate_12");
        True(side.Length == -2f && MathF.Abs(side.SideArmorInches!.Value - 3f) < 1e-5f && side.BarbetteArmorInches == 0f, $"casemate keeps its own choice: {side}");
        var light = fittings.Single(f => f.PartName == "gun_3_x1");
        True(light.Grade == 1 && light.Length is null && light.SideArmorInches is null, $"no saved choice for the calibre: {light}");
        True(fittings.Single(f => f.PartName == "funnel") is { Length: null, Grade: 1 }, "non-gun parts unchanged");

        // The same saved armour reaches the battle specification.
        var fleet = CampaignFleet.ToFleetShip(saved with { DesignInputs = inputs }, catalog);
        True(fleet is not null, "imported ship");
        foreach (var battleGun in fleet!.Spec.Guns.Where(g => g.Name.StartsWith("gun_12", StringComparison.Ordinal)))
            True(!battleGun.IsCasemate && MathF.Abs(battleGun.SideArmorInches!.Value - 10f) < 1e-4f && MathF.Abs(battleGun.TopArmorInches!.Value - 2f) < 1e-4f &&
                MathF.Abs(battleGun.BarbetteArmorInches!.Value - 5f) < 1e-4f, $"battle turret armour: {battleGun}");
        var battleCasemate = fleet.Spec.Guns.Single(g => g.Name == "casemate_12");
        True(battleCasemate.IsCasemate && MathF.Abs(battleCasemate.SideArmorInches!.Value - 3f) < 1e-4f && battleCasemate.BarbetteArmorInches == 0f,
            $"battle casemate armour: {battleCasemate}");
        True(fleet.Spec.Guns.Count(g => g.Name.StartsWith("gun_12", StringComparison.Ordinal)) == 2, "both turrets of the calibre");
    }
}
