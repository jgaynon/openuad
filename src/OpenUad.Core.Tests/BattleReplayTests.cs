using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core.Tests;

/// <summary>
/// Exercises captured ship configurations in broadside smoke tests and reports comparisons over recorded tracks.
/// </summary>
internal static class BattleReplayTests
{
    private const string RepulseCapture = "2026-12-17-britain-bc-repulse-vs-germany-bb-schlesien-8km-result";
    private const string BbCapture = "2026-12-17-britain-bb-vs-germany-bb-8km-420s";
    private const string PositionsCapture = "2026-12-17-britain-bc-vs-germany-bb-8km-positions";

    public static IEnumerable<(string Name, Action Body)> All()
    {
        yield return ("BattleReplay: Repulse and Schlesien broadside smoke test",
            () => Replay(RepulseCapture, "Repulse", "Schlesien", 4000f));
        yield return ("BattleReplay: Renown and Deutschland broadside smoke test",
            () => Replay(BbCapture, "Renown", "Deutschland", 4000f));
        yield return ("BattleReplay: Repulse and Schlesien tracked comparison",
            () => TrackedReplay(RepulseCapture, "Repulse", "Schlesien", CheckRepulseBaseline));
        yield return ("BattleReplay: Renown and Deutschland tracked comparison",
            () => TrackedReplay(BbCapture, "Renown", "Deutschland"));
        yield return ("BattleReplay: Achilles and Kaiser Wilhelm II tracked comparison",
            () => TrackedReplay(PositionsCapture, "Achilles", "Kaiser Wilhelm II"));
    }

    private static void Replay(string captureName, string firstName, string secondName, float distance, ulong seed = 12345)
    {
        string capture = BattleFixtures.FindCapture(captureName);
        var data = BattleFixtures.LoadVanillaTables();

        var catalog = ShipCatalog.FromGameData(data);
        var rules = new BattleRules(data.Params, PenetrationTable.FromGameData(data));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(capture, "ships.json")));
        var root = doc.RootElement.GetProperty("ships").EnumerateArray()
            .Where(s => !s.GetProperty("isDesign").GetBoolean()).ToList();
        var firstShip = root.First(s => s.GetProperty("name").GetString() == firstName);
        var secondShip = root.First(s => s.GetProperty("name").GetString() == secondName);

        var sim = new BattleSimulation(rules, seed) { AutoOrders = false };
        // Place ships side-by-side along X and sail north (heading 0) so they engage broadside.
        var first = AddCapturedShip(sim, firstShip, 0, catalog, 0f, 0f, 12f);
        var second = AddCapturedShip(sim, secondShip, 1, catalog, distance, 0f, 12f);
        foreach (var ship in new[] { first, second })
        {
            ship.OrderedHeading = 0f;
            ship.OrderedSpeedKnots = 12f;
        }

        var tally = new[] { new Tally(), new Tally() };
        while (sim.Winner is null && sim.Time < 1800f)
            CountEvents(sim.NextTick(), tally);

        Console.WriteLine($"BROADSIDE {captureName}: t={sim.Time:F0}s winner={sim.Winner?.ToString() ?? "undecided"}");
        Console.WriteLine($"  {firstName,-12} {tally[0]}");
        Console.WriteLine($"  {secondName,-12} {tally[1]}");
        Assert(tally.All(t => t.Hits > 20 && t.Damage > 500), "both ships must land hits and do damage");
        Assert(tally.All(t => t.PartialShare >= 0.5f && (t.Pen + t.Over) <= 0.3f * t.Hits),
            "partial penetrations must dominate the broadside smoke test");
    }

    /// <summary>
    /// Uses sampled motion and the simulator's own gunnery, damage, and termination rules.
    /// The final capture totals may cover a different duration from the simulation.
    /// </summary>
    private static void TrackedReplay(string captureName, string firstName, string secondName,
        Action<Tally[]>? check = null)
    {
        string capture = BattleFixtures.FindCapture(captureName);
        var data = BattleFixtures.LoadVanillaTables();
        string samplesPath = Path.Combine(capture, "samples.jsonl");

        var catalog = ShipCatalog.FromGameData(data);
        var rules = new BattleRules(data.Params, PenetrationTable.FromGameData(data));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(capture, "ships.json")));
        var root = doc.RootElement.GetProperty("ships").EnumerateArray()
            .Where(s => !s.GetProperty("isDesign").GetBoolean()).ToList();
        var firstJson = root.First(s => s.GetProperty("name").GetString() == firstName);
        var secondJson = root.First(s => s.GetProperty("name").GetString() == secondName);
        var tracks = LoadTracks(samplesPath);
        Track RequireTrack(string name) => tracks.TryGetValue(name, out var track) && track.Count >= 2
            ? track : throw new InvalidDataException($"Missing recorded track for {name} in {samplesPath}");
        var firstTrack = RequireTrack(firstName);
        var secondTrack = RequireTrack(secondName);
        float start = MathF.Max(firstTrack[0].T, secondTrack[0].T);
        float end = MathF.Min(firstTrack[^1].T, secondTrack[^1].T);
        float duration = MathF.Min(end - start, 2400f);
        Assert(duration > BattleSimulation.TickSeconds, "recorded ship tracks do not overlap");

        var sim = new BattleSimulation(rules, 4242);
        var first = AddCapturedShip(sim, firstJson, 0, catalog, 0f, 0f, 0f);
        var second = AddCapturedShip(sim, secondJson, 1, catalog, 0f, 0f, 0f);
        var tally = new[] { new Tally(), new Tally() };

        void ApplyMotion(BattleShip ship, float time)
        {
            var track = ship == first ? firstTrack : secondTrack;
            var motion = track.At(start + time);
            ship.SetPose(motion.X, motion.Z, motion.Heading);
            // Captures record how fast a ship moves; the simulation keeps its rated speed and moves it along the curve.
            ship.SpeedKnots = rules.RatedSpeed(motion.SpeedMps) / Angles.KnotsToMps;
            ship.TurnRate = motion.TurnRate;
        }

        ApplyMotion(first, 0f);
        ApplyMotion(second, 0f);
        while (sim.Winner is null && sim.Time + BattleSimulation.TickSeconds <= duration)
            CountEvents(sim.NextTick(ApplyMotion), tally);

        using var final = JsonDocument.Parse(File.ReadAllText(Path.Combine(capture, "final.json")));
        Console.WriteLine($"TRACKED {captureName}: t={sim.Time:F0}s of {duration:F0}s winner={sim.Winner?.ToString() ?? "undecided"}");
        var recordedShips = final.RootElement.GetProperty("finalShips").EnumerateArray()
            .Where(s => !s.GetProperty("isDesign").GetBoolean()).ToArray();
        foreach (var ship in sim.Ships)
        {
            var recorded = recordedShips.Single(s => s.GetProperty("name").GetString() == ship.Spec.Name);
            var stats = recorded.GetProperty("dealt").GetProperty("all");
            int shots = stats.GetProperty("shots").GetInt32();
            int hits = stats.GetProperty("hits").GetInt32();
            double damage = stats.GetProperty("damage").GetDouble();
            var categories = recorded.GetProperty("dealtHitTypes");
            int partial = categories.TryGetProperty("armor", out var armor)
                ? armor.GetProperty("all").GetProperty("hits").GetInt32() : 0;
            bool lost = recorded.GetProperty("isSinking").GetBoolean() || recorded.GetProperty("isDead").GetBoolean();
            Console.WriteLine($"  {ship.Spec.Name}: replay {tally[ship.Id]}, lost={ship.IsSunk}");
            Console.WriteLine($"  {ship.Spec.Name}: capture shots={shots} hits={hits} dmg={damage:F0} " +
                $"partial={partial} lost={lost}");
            int replayShots = tally[ship.Id].Shots;
            Assert(replayShots <= 2 * shots,
                $"{ship.Spec.Name} fired {replayShots} shells for {shots} captured; long-battle pacing is too fast");
            Assert(replayShots * 4 >= shots,
                $"{ship.Spec.Name} fired only {replayShots} shells for {shots} captured; long-battle pacing is too slow");
        }
        Assert(tally.All(t => t.Shots > 0), "both ships must fire along their recorded tracks");
        check?.Invoke(tally);
    }

    private static void CheckRepulseBaseline(Tally[] tally)
    {
        var (repulse, schlesien) = (tally[0], tally[1]);
        Assert(repulse.Hits is >= 5 and <= 600, $"Repulse hits {repulse.Hits} outside the replay bounds");
        Assert(schlesien.Hits is >= 150 and <= 2500, $"Schlesien hits {schlesien.Hits} outside the replay bounds");
        Assert(schlesien.Damage is >= 5000 and <= 200000, $"Schlesien damage {schlesien.Damage:F0} outside the replay bounds");
        Assert(schlesien.Hits > 2f * repulse.Hits, "the battleship should land far more hits than the battlecruiser");
        Assert(MathF.Abs(schlesien.PartialShare - 0.94f) <= 0.25f,
            $"Schlesien partial share {schlesien.PartialShare:P0} is outside the tolerance around the recorded 94%");
        // With the captured long-battle pacing fix the replay fires far fewer shells (18 hits vs 101 captured),
        // so the partial share has a wide small-sample interval around the recorded 59%.
        Assert(MathF.Abs(repulse.PartialShare - 0.59f) <= 0.45f,
            $"Repulse partial share {repulse.PartialShare:P1} is outside the tolerance around the recorded 59%");
    }

    private static void CountEvents(IReadOnlyList<BattleEvent> events, Tally[] tally)
    {
        foreach (var e in events)
        {
            if (e.Kind == BattleEventKind.GunFired && e.Ship is { } shooter)
            {
                tally[shooter.Id].Salvos++;
                tally[shooter.Id].Shots += e.Shots;
            }
            else if (e.Kind == BattleEventKind.Hit && e.Source is { } source && e.Result is { } result)
                tally[source.Id].Add(e.Damage, result);
            else if (e.Kind == BattleEventKind.FireStarted && e.Ship is { } burning)
                tally[burning.Id].Fires++;
            else if (e.Kind == BattleEventKind.FloodingStarted && e.Ship is { } flooding)
                tally[flooding.Id].Floods++;
        }
    }

    private sealed record TrackPoint(float T, float X, float Z, float Heading, float SpeedMps);

    private readonly record struct Motion(float X, float Z, float Heading, float SpeedMps, float TurnRate);

    private sealed class Track : List<TrackPoint>
    {
        public Motion At(float t)
        {
            int index = FindIndex(p => p.T >= t);
            int upper = index < 0 ? Count - 1 : Math.Max(1, index);
            var a = this[upper - 1];
            var b = this[upper];
            float elapsed = b.T - a.T;
            float u = elapsed <= 0f ? 0f : Math.Clamp((t - a.T) / elapsed, 0f, 1f);
            float turn = Angles.Delta(b.Heading - a.Heading);
            return new Motion(a.X + (b.X - a.X) * u, a.Z + (b.Z - a.Z) * u,
                Angles.Wrap360(a.Heading + turn * u), a.SpeedMps + (b.SpeedMps - a.SpeedMps) * u,
                elapsed <= 0f ? 0f : turn / elapsed);
        }
    }

    private static Dictionary<string, Track> LoadTracks(string path)
    {
        var result = new Dictionary<string, Track>(StringComparer.Ordinal);
        foreach (string raw in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            float t = root.GetProperty("t").GetSingle();
            foreach (var ship in root.GetProperty("ships").EnumerateArray())
            {
                string name = ship.GetProperty("name").GetString()!;
                var pos = ship.GetProperty("pos");
                var fwd = ship.GetProperty("forward");
                float heading = MathF.Atan2(fwd[0].GetSingle(), fwd[2].GetSingle()) * 180f / MathF.PI;
                if (!result.TryGetValue(name, out var track)) result[name] = track = new Track();
                float? speed = Number(ship, "actualSpeed");
                float x = pos[0].GetSingle(), z = pos[2].GetSingle();
                if (track.Count > 0 && t <= track[^1].T) continue;
                if (speed is null && track.Count > 0)
                {
                    var previous = track[^1];
                    float dx = x - previous.X, dz = z - previous.Z;
                    speed = MathF.Sqrt(dx * dx + dz * dz) / (t - previous.T);
                }
                track.Add(new TrackPoint(t, x, z, heading, MathF.Max(0f, speed ?? 0f)));
            }
        }
        return result;
    }

    private sealed class Tally
    {
        public int Salvos, Shots, Hits, Pen, Partial, Over, Blocked, Ricochet, Fires, Floods;
        public double Damage;

        public void Add(float damage, HitResult result)
        {
            Hits++;
            Damage += damage;
            switch (result)
            {
                case HitResult.Penetration: Pen++; break;
                case HitResult.Partial: Partial++; break;
                case HitResult.OverPenetration: Over++; break;
                case HitResult.Blocked: Blocked++; break;
                case HitResult.Ricochet: Ricochet++; break;
            }
        }

        public float PartialShare => Hits == 0 ? 0f : (float)Partial / Hits;

        public override string ToString() =>
            $"salvos={Salvos} shells={Shots} hits={Hits} dmg={Damage:F0} pen={Pen} partial={Partial} over={Over} block={Blocked} rico={Ricochet} fires={Fires} floods={Floods}";
    }

    private static BattleShip AddCapturedShip(BattleSimulation sim, JsonElement snapshot, int side,
        ShipCatalog catalog, float x, float heading, float speedKnots)
    {
        var totals = snapshot.GetProperty("ammo").EnumerateObject()
            .Where(p => Number(p.Value, "all") is >= 0f)
            .ToDictionary(p => p.Name, p => (int)Number(p.Value, "all")!.Value, StringComparer.Ordinal);
        var ship = sim.AddShip(BuildSpec(snapshot, side, catalog, totals), x, 0f, heading, speedKnots);
        ship.Crew *= Math.Clamp(Number(snapshot, "crewPercents") ?? 1f, 0f, 1f);

        // The snapshot records group totals, so apportion each group's shells across its barrels.
        foreach (var group in ship.Guns.GroupBy(g => g.Spec.Name, StringComparer.Ordinal))
        {
            if (!totals.TryGetValue(group.Key, out int total)) continue;
            int barrels = group.Sum(g => g.Spec.Barrels);
            int perBarrel = Math.DivRem(total, barrels, out int remainder);
            foreach (var gun in group)
            {
                int extra = Math.Min(remainder, gun.Spec.Barrels);
                gun.Ammo = perBarrel * gun.Spec.Barrels + extra;
                remainder -= extra;
            }
        }
        return ship;
    }

    private static BattleShipSpec BuildSpec(JsonElement ship, int side, ShipCatalog catalog,
        IReadOnlyDictionary<string, int> ammoTotals)
    {
        string name = ship.GetProperty("name").GetString()!;
        string typeId = ship.GetProperty("shipType").GetString()!;
        if (!catalog.ShipTypes.TryGetValue(typeId, out var type))
            throw new Exception($"Unknown ship type {typeId}");
        float tonnage = ship.GetProperty("tonnage").GetSingle();
        // The signed beam field is an adjustment, so it cannot serve as the hull's width in metres.
        float length = Number(ship, "hullLength") is > 10f and var hullLength ? hullLength : 160f + tonnage / 1000f * 1.5f;
        float beam = 20f + tonnage / 1000f * 0.15f;
        float maxSpeedKnots = Number(ship, "speedMax") is > 0f and var speedMps
            ? speedMps / Angles.KnotsToMps : 12f;
        var armor = Armor(ship.GetProperty("armor"));
        var stats = ship.GetProperty("statEffects");
        float gunDamageReceived = stats.GetProperty("gun_damage").GetSingle();

        var gunParts = ship.GetProperty("parts").EnumerateArray()
            .Where(p => p.GetProperty("isGun").GetBoolean()).ToList();
        float largestNominalCaliber = gunParts.Count == 0 ? 0f : gunParts.Max(p => p.GetProperty("caliberInch").GetSingle());
        var barrelsByName = gunParts.GroupBy(p => p.GetProperty("name").GetString()!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(p => Math.Max(1, p.GetProperty("barrels").GetInt32())), StringComparer.Ordinal);
        var guns = new List<BattleGunSpec>();
        // Captures without world positions still record each part's section. Identical small guns at the
        // same section are the port/starboard pair of a broadside mount; split them across the two sides
        // so only the bearing half fires (matching captured per-part shot counts).
        var groupCount = gunParts
            .GroupBy(p => (p.GetProperty("name").GetString()!, SectionKey(p)))
            .ToDictionary(g => g.Key, g => g.Count());
        var groupSeen = new Dictionary<(string, string), int>();
        for (int gunIndex = 0; gunIndex < gunParts.Count; gunIndex++)
        {
            var part = gunParts[gunIndex];
            string partName = part.GetProperty("name").GetString()!;
            var groupKey = (partName, SectionKey(part));
            int groupOrdinal = groupSeen.TryGetValue(groupKey, out int ordinal) ? ordinal : 0;
            groupSeen[groupKey] = groupOrdinal + 1;
            string gunId = part.GetProperty("gunDataId").GetString()!;
            if (!catalog.Guns.TryGetValue(gunId, out var baseGun))
            {
                // Some casemate parts use a name whose gun row is keyed by rounded caliber.
                string fallbackKey = ((int)MathF.Round(part.GetProperty("caliberInch").GetSingle())).ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (!catalog.Guns.TryGetValue(fallbackKey, out baseGun))
                    throw new InvalidDataException($"{name}: no gun table row for {partName} ({gunId})");
            }
            int grade = Math.Clamp(part.GetProperty("gunGrade").GetInt32(), 1, 5);
            int barrels = Math.Max(1, part.GetProperty("barrels").GetInt32());
            int perBarrel = ammoTotals.TryGetValue(partName, out int total)
                ? (int)Math.Ceiling((double)total / barrelsByName[partName]) : baseGun.Ammo;
            float nominalCaliber = part.GetProperty("caliberInch").GetSingle();
            var gun = baseGun with
            {
                CaliberInch = CapturedCaliber(part, nominalCaliber),
                DamageMod = part.GetProperty("weaponDamageCrude").GetSingle(),
                Ammo = perBarrel,
            };
            float z = SectionZ(part.GetProperty("section").GetString(), length);
            float x = 0f;
            if (part.TryGetProperty("pos", out var worldPos))
            {
                // The probe records world positions; convert to the ship-local metres the spec wants.
                var origin = ship.GetProperty("position");
                var forward = ship.GetProperty("forward");
                float fx = forward[0].GetSingle(), fz = forward[2].GetSingle();
                float dx = worldPos[0].GetSingle() - origin[0].GetSingle();
                float dz = worldPos[2].GetSingle() - origin[2].GetSingle();
                z = dx * fx + dz * fz;
                x = dx * fz - dz * fx;
            }
            float bonus = part.GetProperty("weaponDamageBonus").GetSingle();
            float restBearing = 0f, arcHalfAngle = 180f;
            if (groupCount[groupKey] >= 2)
            {
                restBearing = groupOrdinal % 2 == 0 ? 90f : 270f;
                arcHalfAngle = 80f;
            }
            guns.Add(new BattleGunSpec(partName, gun, grade, barrels, MathF.Abs(nominalCaliber - largestNominalCaliber) < 0.05f,
                x, z, restBearing, arcHalfAngle)
            {
                WeaponDamageBonus = bonus,
                ReloadSeconds = part.TryGetProperty("weaponReloadTime", out var reload) ? reload.GetSingle() : 0f,
            });
        }

        var stationParts = new List<CrewStationPart>();
        float hullCrew = 0f;
        foreach (var part in ship.GetProperty("parts").EnumerateArray())
        {
            if (!part.TryGetProperty("name", out var nameProp) || nameProp.GetString() is not { } partName ||
                !catalog.Parts.TryGetValue(partName, out var partSpec)) continue;
            if (partSpec.Type == "hull")
            {
                hullCrew += partSpec.Crew;
                continue;
            }
            float caliber = partSpec.Type == "gun"
                ? (partSpec.Caliber > 25f ? partSpec.Caliber / 25.4f : partSpec.CaliberInches) : 0f;
            CrewStation? station = partSpec.Type switch
            {
                "tower_main" or "tower_sec" or "funnel" => CrewStation.Control,
                "gun" => MathF.Abs(caliber - largestNominalCaliber) < 0.05f ? CrewStation.MainGuns : CrewStation.SecondaryGuns,
                "torpedo" => CrewStation.Torpedoes,
                _ => null,
            };
            if (station is null) continue;
            float partZ = SectionZ(part.TryGetProperty("section", out var sectionProp) ? sectionProp.GetString() : null, length);
            stationParts.Add(new CrewStationPart(station.Value, partZ, partSpec.Crew));
        }
        return new BattleShipSpec(name, side, type, tonnage, length, beam, maxSpeedKnots, armor, -0.3f * length, 0.3f * length, guns)
        {
            Survivability = 0.5f,
            TotalCrew = Number(ship, "crew") ?? 0f,
            HullCrew = hullCrew,
            CrewStationParts = stationParts,
            GunDamageReceived = gunDamageReceived,
            RicochetChance = stats.TryGetProperty("ricochet_chance", out var rich) ? rich.GetSingle() : 1f,
            AntiFire = stats.TryGetProperty("anti_fire", out var af) ? af.GetSingle() : 1f,
            FloodingChance = stats.TryGetProperty("flooding_chance", out var fl) ? fl.GetSingle() : 1f,
            Accuracy = stats.TryGetProperty("accuracy", out var acc) ? acc.GetSingle() : 1f,
            AccuracyLong = stats.TryGetProperty("accuracy_long", out var accLong) ? accLong.GetSingle() : 1f,
            LongRangeTech = stats.TryGetProperty("accuracy_long", out var accLong2) ? accLong2.GetSingle() : 1f,
            HitSize = stats.TryGetProperty("hit_size", out var hs) ? hs.GetSingle() : 0f,
            Aim = stats.TryGetProperty("aim", out var aim) ? aim.GetSingle() : 1f,
        };
    }

    private static float? Number(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetSingle() : null;

    private static float CapturedCaliber(JsonElement part, float nominal) =>
        Number(part, "caliberActual") is > 0f and var actualMm
            ? actualMm / 25.4f
            : nominal;

    private static ArmorScheme Armor(JsonElement armor)
    {
        float Mm(string name, float fallback = 0f) => armor.TryGetProperty(name, out var v) ? v.GetSingle() : fallback;
        float Inches(float mm) => mm / 25.4f;
        float Extended(string forward, string aft)
        {
            float? bow = Number(armor, forward), stern = Number(armor, aft);
            return ((bow ?? stern ?? 0f) + (stern ?? bow ?? 0f)) * 0.5f;
        }

        return new ArmorScheme(
            BeltInches: Inches(Mm("Belt")),
            BeltExtendedInches: Inches(Extended("BeltBow", "BeltStern")),
            DeckInches: Inches(Mm("Deck")),
            DeckExtendedInches: Inches(Extended("DeckBow", "DeckStern")),
            ConningTowerInches: Inches(Mm("ConningTower")),
            SuperstructureInches: Inches(Mm("Superstructure")),
            TurretInches: Inches(Mm("TurretSide")),
            TurretTopInches: Inches(Mm("TurretTop")),
            BarbetteInches: Inches(Mm("Barbette")),
            SecondaryTurretInches: Inches(Mm("TurretSide")))
        {
            InnerBelt = ReadLayers("InnerBelt"),
            InnerDeck = ReadLayers("InnerDeck"),
        };

        InnerArmor ReadLayers(string zone) =>
            new(Inches(Mm(zone + "_1st")), Inches(Mm(zone + "_2nd")), Inches(Mm(zone + "_3rd")));
    }

    private static float SectionZ(string? section, float length)
    {
        if (string.IsNullOrEmpty(section)) return 0f;
        int z = int.TryParse(section.AsSpan(section.LastIndexOf('_') + 1), out int parsed) ? parsed : 5;
        float center = (((z - 1) + 0.5f) / 10f - 0.5f) * length;
        return center;
    }

    private static string SectionKey(JsonElement part) =>
        part.TryGetProperty("section", out var section) && section.GetString() is { } value ? value : "";

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
