using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.ShipDesign;

namespace OpenUad.Core.Battle;

/// <summary>
/// A deterministic battle: the same ships, orders and seed always give the same result. Hits, damage, fire and flooding
/// follow the game's formulas through <see cref="BattleRules"/>, and so do shell flight, the choice of shell and torpedoes.
/// Ship handling, target choice, aiming progress, where on the ship a shell lands and gun hit points are OpenUAD's own simple rules.
/// </summary>
public sealed partial class BattleSimulation
{
    public const float TickSeconds = 0.25f;
    private const float UpkeepSeconds = 3f;
    private const float StalemateSeconds = 600f, FirstShotSeconds = 3600f;
    private const int TicksPerUpkeep = (int)(UpkeepSeconds / TickSeconds);
    /// <summary>How often each ship looks for the enemy.</summary>
    public const float DetectionSeconds = 12.5f;
    private const int TicksPerDetection = (int)(DetectionSeconds / TickSeconds);
    private const int TicksPerPrematureRoll = (int)(20f / TickSeconds), TicksPerDeviationRoll = (int)(30f / TickSeconds);
    private const float MainTurretShare = 0.04f, SecondaryShare = 0.01f, MaxTurretShare = 0.3f;

    private readonly BattleRules _rules;
    private readonly BattleRandom _random;
    private readonly float _environmentAccuracy;
    private readonly List<BattleShip> _ships = new();
    private readonly List<ShellInFlight> _shells = new();
    private readonly List<TorpedoInWater> _torpedoes = new();
    private List<BattleEvent> _events = new();
    private long _tick;
    private long _lastShot = -1;

    public BattleSimulation(BattleRules rules, ulong seed, BattleConditions? conditions = null)
    {
        _rules = rules;
        _random = new BattleRandom(seed);
        _divisionRandom = new BattleRandom(seed ^ 0x9E3779B97F4A7C15ul);
        _guardRandom = new BattleRandom(seed ^ 0xD1B54A32D192ED03ul);
        Conditions = conditions;
        _environmentAccuracy = conditions?.Accuracy ?? 1f;
        _detection = conditions?.Detection ?? 1f;
        float rate = WaveRate(conditions?.WavePower ?? 0f);
        AccelerationWave = (0.013f + 8f / rate) / 2f;
        DecelerationWave = (1.46f + 0.015f * rate) / 2f;
    }

    private readonly float _detection;

    /// <summary>The weather and sea the battle is fought in; none is a calm, clear day.</summary>
    public BattleConditions? Conditions { get; }

    /// <summary>
    /// The range at which <paramref name="spotter"/> sees <paramref name="whom"/>: the target's visibility plus the
    /// spotter's own reach, scaled by the conditions.
    /// </summary>
    public float DetectionRange(BattleShip spotter, BattleShip whom) =>
        (whom.Spec.VisibilityMeters + spotter.Spec.SpottingMeters) * _detection
        * (TargetBehindSmoke(spotter, whom) ? _rules.Param("behind_smoke_detection", 0.5f) : 1f);

    // Ships are formed into divisions as they are added: each side's ships of one type fill a division of three or
    // four, then start the next. Division sizes come from their own random stream so forming them leaves the battle's
    // rolls unchanged.
    private readonly List<BattleDivision> _divisions = new();
    private readonly BattleRandom _divisionRandom;
    private readonly BattleRandom _guardRandom;

    /// <summary>Every division, in the order it was formed.</summary>
    public IReadOnlyList<BattleDivision> Divisions => _divisions;

    private BattleDivision DivisionFor(BattleShipSpec spec)
    {
        string type = spec.Type.Name ?? "";
        var open = _divisions.LastOrDefault(d => d.Side == spec.Side && d.Type == type);
        if (open is not null && !open.IsFull) return open;
        int size = 3 + _divisionRandom.Index(2);
        var division = new BattleDivision(_divisions.Count, spec.Side, type, size);
        _divisions.Add(division);
        return division;
    }

    /// <summary>
    /// Splits <paramref name="ship"/> off into a division of its own, which keeps its old division's smoke screen and
    /// follow, screen or scout order. Returns null when the ship is sunk or already alone.
    /// </summary>
    public BattleDivision? SplitOff(BattleShip ship)
    {
        if (ship.IsSunk || !_ships.Contains(ship) || ship.Division.Ships.Count(s => !s.IsSunk) < 2) return null;
        var old = ship.Division;
        // Size 0: ships added later never join it as they would a division still forming, even once it is empty.
        // As the original, the new division starts in column at normal spread, shares its old division's smoke screen
        // and cooldown, and takes up the same screen or scout order.
        var division = new BattleDivision(_divisions.Count, old.Side, ship.Spec.Type.Name ?? "", 0)
        {
            SmokeEndsAt = old.SmokeEndsAt,
            SmokeCooldownEndsAt = old.SmokeCooldownEndsAt,
            SmokeCooldownMod = old.SmokeCooldownMod,
        };
        _divisions.Add(division);
        bool laying = old.SmokeLayers.Contains(ship);
        Transfer(ship, division);
        if (laying && division.SmokeActive) division.SmokeLayers.Add(ship);
        if (old.FollowTarget is { } followed) FollowShip(division, followed);
        else if (old.Guards is { } guarded) Guard(division, guarded, old.Scouting);
        else if (old.Retreating) division.Retreating = true;
        return division;
    }

    /// <summary>
    /// Moves <paramref name="ship"/> to the end of <paramref name="division"/>, a division of its own side of any type.
    /// Returns false when either is gone or the ship is already there.
    /// </summary>
    public bool Join(BattleShip ship, BattleDivision division)
    {
        if (ship.IsSunk || !_ships.Contains(ship) || !_divisions.Contains(division) || division == ship.Division ||
            division.Side != ship.Spec.Side || division.Leader is null) return false;
        Transfer(ship, division);
        return true;
    }

    private void Transfer(BattleShip ship, BattleDivision division)
    {
        var old = ship.Division;
        old.Remove(ship);
        // A screen with no ship left to make it is over; its cooldown runs from now.
        if (old.SmokeActive && old.SmokeLayers.Count == 0) old.SmokeEndsAt = Time;
        ship.Division = division;
        division.Add(ship);
        ReleaseLostGuards();
    }

    // Each division lays one smoke screen at a time: every smoke-capable ship of the division makes smoke where it
    // sails until the screen's time is up, then the division waits out a cooldown before it can lay another.

    /// <summary>Whether <paramref name="division"/> has a ship afloat whose type can lay smoke and no smoke screen or cooldown running.</summary>
    public bool CanLaySmoke(BattleDivision division) =>
        Winner is null && !division.SmokeActive && !division.SmokeCoolingDown && _divisions.Contains(division)
        && division.Ships.Any(s => !s.IsSunk && s.Spec.Type.CanLaySmoke);

    /// <summary>Orders <paramref name="division"/> to lay a smoke screen. Returns false when it cannot.</summary>
    public bool LaySmoke(BattleDivision division)
    {
        if (!CanLaySmoke(division)) return false;
        var leader = division.Leader!;
        division.SmokeLayers.Clear();
        division.SmokeLayers.AddRange(division.Ships.Where(s => !s.IsSunk && s.Spec.Type.CanLaySmoke));
        // The leader's technology sets the duration and, when the screen clears, the cooldown.
        division.SmokeEndsAt = Time + _rules.Param("smoke_duration", 300f) * leader.Spec.SmokeDurationMod;
        division.SmokeCooldownMod = leader.Spec.SmokeCooldownMod;
        return true;
    }

    /// <summary>Whether any division of <paramref name="side"/> can lay smoke now.</summary>
    public bool CanLaySmoke(int side) => _divisions.Any(d => d.Side == side && CanLaySmoke(d));

    /// <summary>Sets the shell choice for one ship in this battle.</summary>
    public bool SetShellOrder(BattleShip ship, BattleShellOrder order)
    {
        if (!_ships.Contains(ship) || ship.IsSunk) return false;
        ship.ShellOrder = order;
        return true;
    }

    /// <summary>Sets the fire discipline for one ship; Off stops fire, the others change when and how far it fires.</summary>
    public bool SetShootMode(BattleShip ship, BattleShootMode mode)
    {
        if (!_ships.Contains(ship) || ship.IsSunk) return false;
        ship.ShootMode = mode;
        return true;
    }

    /// <summary>Sets the guard, follow or independent order of one division.</summary>
    public bool SetDivisionGuard(BattleDivision division, DivisionGuardOrder order)
    {
        if (!_divisions.Contains(division) || division.Leader is null) return false;
        if (order == DivisionGuardOrder.None)
        {
            Guard(division, null);
            StopFollowing(division);
            return true;
        }
        var own = _divisions.Where(d => d.Side == division.Side && d != division && d.Leader is not null)
            .OrderByDescending(d => d.Ships.Any(s => s.Spec.IsFlagship && !s.IsSunk)).ThenBy(d => d.Id).ToArray();
        if (own.Length == 0) return false;
        var guarded = own[0];
        if (order == DivisionGuardOrder.Follow)
        {
            var target = guarded.Ships.LastOrDefault(s => !s.IsSunk) ?? guarded.Leader;
            return target is not null && FollowShip(division, target);
        }
        Guard(division, guarded, scouting: order == DivisionGuardOrder.Scout);
        return division.Guards == guarded;
    }

    /// <summary>Sets the spread of one division.</summary>
    public bool SetDivisionSpread(BattleDivision division, DivisionSpread spread)
    {
        if (!_divisions.Contains(division)) return false;
        division.Spread = spread;
        return true;
    }

    /// <summary>Sets a single division's formation.</summary>
    public bool SetDivisionFormation(BattleDivision division, DivisionFormation formation)
    {
        if (!_divisions.Contains(division)) return false;
        division.Formation = formation;
        return true;
    }

    /// <summary>Sets the formation of every division of <paramref name="side"/>.</summary>
    public void SetFormation(int side, DivisionFormation formation)
    {
        foreach (var division in _divisions.Where(d => d.Side == side)) division.Formation = formation;
    }

    /// <summary>Orders every division of <paramref name="side"/> that can to lay smoke. Returns false when none could.</summary>
    public bool LaySmoke(int side)
    {
        bool any = false;
        foreach (var division in _divisions.Where(d => d.Side == side).ToArray()) any |= LaySmoke(division);
        return any;
    }

    /// <summary>Whether <paramref name="ship"/> is making smoke for its division's screen now.</summary>
    public bool IsLayingSmoke(BattleShip ship) =>
        !ship.IsSunk && ship.Division is { SmokeActive: true } d && _divisions.Contains(d) && d.SmokeLayers.Contains(ship);

    /// <summary>When the side's last smoke screen to clear does so, or NaN when it has none.</summary>
    public float SmokeEndsAt(int side)
    {
        float ends = float.NaN;
        foreach (var d in _divisions)
            if (d.Side == side && d.SmokeActive && !(d.SmokeEndsAt <= ends)) ends = d.SmokeEndsAt;
        return ends;
    }

    /// <summary>When <paramref name="division"/>'s smoke screen clears, or NaN when it has none.</summary>
    public float SmokeEndsAt(BattleDivision division) => _divisions.Contains(division) ? division.SmokeEndsAt : float.NaN;

    /// <summary>Where smoke lies now: the position of every ship afloat that is laying it.</summary>
    public IReadOnlyList<(float X, float Z)> SmokePoints =>
        _divisions.Where(d => d.SmokeActive).SelectMany(d => d.SmokeLayers).Where(s => !s.IsSunk).Select(s => (s.X, s.Z)).ToArray();

    /// <summary>The side the player commands, which lays smoke only on order. Every other side lays it by itself.</summary>
    public int? PlayerSide { get; set; }

    private const int TicksPerSmokeRoll = (int)(10f / TickSeconds);

    // A computer-commanded division whose leader can lay smoke, that has an enemy in its own sight while some ship of
    // its side is seen by the enemy, may lay smoke, with a small chance every few seconds.
    private void AiSmoke()
    {
        if (!AutoOrders || _tick % TicksPerSmokeRoll != 0) return;
        foreach (var division in _divisions)
        {
            if (division.Side == PlayerSide || division.Leader is not { Spec.Type.CanLaySmoke: true } || !CanLaySmoke(division)) continue;
            int side = division.Side;
            bool seesEnemy = _ships.Any(e => e.Spec.Side != side && !e.IsSunk &&
                division.Ships.Any(m => !m.IsSunk && Distance(m, e) < DetectionRange(m, e)));
            bool isSeen = _ships.Any(s => s.Spec.Side == side && !s.IsSunk && s.Spotted);
            if (seesEnemy && isSeen && _random.Chance(10f)) LaySmoke(division);
        }
    }

    private const float EvasionSeconds = 2f, EvasionTurn = 85f;
    private const int TicksPerEvasion = (int)(EvasionSeconds / TickSeconds);

    /// <summary>
    /// Lets the player's ships of <paramref name="division"/>, other than its leader, turn away from torpedoes, or stops
    /// them. A division of one ship cannot; returns false then, or for a division of another battle.
    /// </summary>
    public bool SetAvoidTorpedoes(BattleDivision division, bool enable)
    {
        if (!_divisions.Contains(division)) return false;
        if (enable && division.Ships.Count(s => !s.IsSunk) < 2) return false;
        division.AvoidTorpedoes = enable;
        return true;
    }

    // Every two seconds each ship the computer steers, and each of the player's ships (not the leader) in a division
    // avoiding torpedoes, looks for a torpedo within the evade range whose track passes within it: one of its own side,
    // or the enemy's (OpenUAD has no torpedo spotting, so these count as seen). It then makes for a point the evade range
    // away, 85 degrees off its heading, turning away from the side the torpedo is on.
    /// <summary>
    /// Orders <paramref name="division"/> to retreat, ending any follow, screen or scout order, or ends the retreat so it
    /// sails on its own. Returns false for a division of another battle.
    /// </summary>
    public bool Retreat(BattleDivision division, bool retreat = true)
    {
        if (!_divisions.Contains(division)) return false;
        Guard(division, null);
        StopFollowing(division);
        division.Retreating = retreat;
        return true;
    }

    private const int TicksPerRetreatCheck = (int)(30f / TickSeconds);

    /// <summary>A ship's health for retreat decisions: 1 less its structure damage times its flooding, each 0 to 1.</summary>
    internal static float RetreatHealth(BattleShip ship) => 1f - Math.Clamp(ship.StructureRatio * ship.FloodingRatio, 0f, 1f);

    // Every thirty seconds each division the computer commands that is not already retreating retreats when the median
    // health of its ships afloat falls below the division retreat threshold, scaled by its side's personality's
    // defence over offence, clamped to 0.1..3.
    private void ComputerRetreats()
    {
        float threshold = _rules.Param("division_retreat_threshold", 0.3f);
        foreach (var division in _divisions)
        {
            if (division.Retreating || division.Leader is not { } leader || (PlayerSide is { } player && leader.Spec.Side == player)) continue;
            var health = division.Ships.Where(s => !s.IsSunk).Select(RetreatHealth).OrderBy(h => h).ToList();
            if (health.Count == 0) continue;
            int mid = health.Count / 2;
            float median = health.Count % 2 == 1 ? health[mid] : (health[mid - 1] + health[mid]) / 2f;
            if (median < threshold * RetreatScale(leader.Spec.Side, 0.1f, 3f)) Retreat(division);
        }
    }

    /// <summary>Whether the computer's sides may call a general retreat. Campaign battles allow it; skirmishes, like the original's custom battles, do not.</summary>
    public bool GeneralRetreatAllowed { get; set; }

    private readonly bool[] _generalRetreat = new bool[2];
    private readonly (float Offense, float Defense)[] _personality = { (1f, 1f), (1f, 1f) };

    /// <summary>
    /// Sets the computer's temperament for <paramref name="side"/>: its retreat thresholds scale by defence over
    /// offence. Both are 1 until set.
    /// </summary>
    public void SetPersonality(int side, float offense, float defense)
    {
        if (side is 0 or 1) _personality[side] = (offense, defense);
    }

    /// <summary>The offence and defence set for <paramref name="side"/>; both 1 when none is set.</summary>
    public (float Offense, float Defense) Personality(int side) => side is 0 or 1 ? _personality[side] : (1f, 1f);

    private float RetreatScale(int side, float min, float max)
    {
        if (side is not (0 or 1)) return Math.Clamp(1f, min, max);
        return AiPersonality.Scale(_personality[side].Offense, _personality[side].Defense, min, max);
    }

    /// <summary>Whether <paramref name="side"/> has called a general retreat, which turns all its divisions away.</summary>
    public bool GeneralRetreat(int side) => side is 0 or 1 && _generalRetreat[side];

    // Every thirty seconds each side the computer commands calls a general retreat, or calls it off, when its fleet's
    // estimated power falls below the general retreat threshold times the enemy's, scaled by the side's personality's
    // defence over offence, clamped to 0.01..1.5.
    private void GeneralRetreats()
    {
        if (!GeneralRetreatAllowed) return;
        float threshold = _rules.Param("general_retreat_threshold", 0.5f);
        for (int side = 0; side < 2; side++)
        {
            if (PlayerSide == side || !_ships.Any(s => s.Spec.Side == side && !s.IsSunk && !s.Surrendered)) continue;
            _generalRetreat[side] = threshold * EstimatePower(1 - side) * RetreatScale(side, 0.01f, 1.5f) > EstimatePower(side);
        }
    }

    /// <summary>
    /// A side's estimated fighting power, as the original weighs it for a general retreat: the sum over its ships afloat
    /// that still have weapons and ammunition of each ship's power (<see cref="ShipPower"/>), at least 1.
    /// </summary>
    public float EstimatePower(int side)
    {
        float tons = 0f, price = 0f;
        foreach (var ship in _ships)
            if (ship.Spec.Price > 0f && ship.Spec.Tonnage > 0f && float.IsFinite(ship.Spec.Price)) (tons, price) = (tons + ship.Spec.Tonnage, price + ship.Spec.Price);
        float perTon = tons > 0f ? price / tons : 1f;
        double total = 0d;
        foreach (var ship in _ships)
        {
            if (ship.Spec.Side != side || ship.IsSunk || ship.Surrendered || !WeaponGroups(ship).Any(g => g.Ammo > 0)) continue;
            total += ShipPower(ship, perTon);
        }
        return (float)Math.Clamp(total, 1d, 1e37d);
    }

    // One entry per kind of weapon, however many mounts carry it: its share of the ship's firepower and its ammunition.
    private IEnumerable<(double Firepower, int Ammo, int Full)> WeaponGroups(BattleShip ship)
    {
        double pen = ship.Spec.PenetrationTech;
        // A kind is the part the mounts share (its gun, calibre and barrels), whatever each mount is called.
        foreach (var group in ship.Guns.GroupBy(g => (g.Spec.Gun.Name, g.Spec.Gun.CaliberInch, g.Spec.Barrels, g.Spec.IsCasemate)))
        {
            var spec = group.First().Spec;
            yield return (_rules.Param("section_damage_gun", 15f) * pen * spec.WeaponDamageBonus * 4d * spec.Gun.DamageMod,
                group.Sum(g => g.Ammo), group.Sum(g => g.FullAmmo));
        }
        foreach (var group in ship.Torpedoes.GroupBy(t => (t.Spec.Tubes, t.Spec.DamageMod)))
            yield return (_rules.Param("section_damage_torpedo", 70f) * pen * group.First().Spec.DamageMod * 20d,
                group.Sum(t => t.Ammo), group.Sum(t => t.FullAmmo));
    }

    /// <summary>
    /// One ship's estimated power: its price (or <paramref name="pricePerTon"/> times its tonnage when unknown) raised to
    /// the cost exponent, times the square root of one plus a thousandth of the product of its type's armour limit,
    /// mean armour, crew, top speed, firepower and ammunition, each to its own exponent, and its remaining health.
    /// </summary>
    internal float ShipPower(BattleShip ship, float pricePerTon)
    {
        var groups = WeaponGroups(ship).ToList();
        double Exp(string key, float fallback) => _rules.Param(key, fallback);
        double firepower = groups.Sum(g => g.Firepower);
        double ammo = groups.Count == 0 ? 0d : groups.Average(g => (g.Ammo + 1d) / (g.Full + 1d));
        double speed = _rules.MovingSpeed(ship.Spec.MaxSpeedKnots * Angles.KnotsToMps);
        double crew = (Math.Clamp(ship.Spec.CrewTrainingAmount, 0f, 100f) + 1d) * ship.CrewPercents;
        double x = Math.Pow(Math.Max(0f, ship.Spec.Type.ArmorMax) + 1d, 1.75)
            * Math.Pow(ship.Spec.AverageArmorMm + 0.1d, Exp("power_armor_exp", 0.5f))
            * Math.Pow(crew, Exp("power_crew_exp", 0.25f))
            * Math.Pow(Math.Max(0d, speed), Exp("power_speed_exp", 0.5f))
            * Math.Pow(Math.Max(0d, firepower), Exp("power_firepower_exp", 0.5f))
            * Math.Pow(ammo + 1d, Exp("power_ammo_exp", 0.5f))
            * RetreatHealth(ship);
        if (double.IsNaN(x)) x = 0d;
        double price = ship.Spec.Price > 0f && float.IsFinite(ship.Spec.Price) ? ship.Spec.Price : pricePerTon * (double)ship.Spec.Tonnage;
        double term = Math.Pow(Math.Max(0d, price), Exp("power_estimation_cost_exp", 0.6f)) * Math.Sqrt(Math.Clamp(x, 0d, 1e30) * 0.001 + 1d);
        return (float)(double.IsNaN(term) ? 0d : Math.Clamp(term, 0d, 1e37));
    }

    // A retreating leader turns directly away from the enemy it is shooting at, or else the nearest enemy in sight;
    // with none in sight it holds its course.
    private void SteerAway(BattleShip ship)
    {
        var enemy = ship.Target is { IsSunk: false } target && target.Spec.Side != ship.Spec.Side ? target
            : _ships.Where(s => s.Spec.Side != ship.Spec.Side && !s.IsSunk && s.Spotted).MinBy(s => Distance(ship, s));
        if (enemy is null) return;
        ship.OrderedHeading = Angles.Wrap360(Angles.Bearing(ship.X - enemy.X, ship.Z - enemy.Z));
    }

    // Ships the computer steers evade; the player's only in a division avoiding torpedoes, and not its leader.
    private bool Evades(BattleShip ship) =>
        PlayerSide is not { } player || ship.Spec.Side != player || (ship.Division.AvoidTorpedoes && ship.Division.Leader != ship);

    private void UpdateEvasion()
    {
        float range = _rules.Param("torpedo_evade_range", 800f);
        foreach (var ship in _ships)
        {
            if (ship.IsSunk)
            {
                ship.EvadeTo = null;
                continue;
            }
            if (!Evades(ship))
            {
                ship.EvadeTo = null;
                continue;
            }
            TorpedoInWater? threat = null;
            foreach (var torpedo in _torpedoes)
            {
                float dx = torpedo.X - ship.X, dz = torpedo.Z - ship.Z;
                if (dx * dx + dz * dz > range * range) continue;
                var (tx, tz) = Angles.Forward(torpedo.Heading);
                float ax = torpedo.X + tx * range - ship.X, az = torpedo.Z + tz * range - ship.Z;
                if (ax * ax + az * az >= 0.99f * range * (0.99f * range)) continue;
                threat = torpedo;
                break;
            }
            if (threat is null)
            {
                ship.EvadeTo = null;
                continue;
            }
            float side = Angles.Delta(Angles.Bearing(threat.X - ship.X, threat.Z - ship.Z) - ship.Heading);
            var (ex, ez) = Angles.Forward(ship.Heading + (side <= 0f ? EvasionTurn : -EvasionTurn));
            ship.EvadeTo = (ship.X + ex * range, ship.Z + ez * range);
        }
    }

    private const float FuelSeconds = 3f;
    private const int TicksPerFuel = (int)(FuelSeconds / TickSeconds);

    // Every three seconds a ship afloat burns fuel at a rate rising with its ordered share of full speed, up to a
    // maximum that grows slowly with displacement: (tonnage + 5000) / 25000 to the quarter power, times the full-throttle
    // modifier.
    internal float BattleFuelRate(BattleShip ship)
    {
        float sizeRatio = (ship.Spec.Tonnage + 5000f) / 25000f;
        float full = MathF.Pow(sizeRatio, 0.25f) * _rules.Param("fuel_battle_max_throttle_mod", 0.5f);
        // The rated speed asked for over the top speed the ship moves at, so full speed is under full throttle. At or below
        // a known cruising speed the square root of the speed in m/s takes its place, so cruising burns far less.
        float topMps = _rules.MovingSpeed(ship.Spec.MaxSpeedKnots * Angles.KnotsToMps);
        float wanted = ship.OrderedSpeedKnots;
        float throttle = !(topMps > 0f) ? 0f
            : ship.Spec.CruiseSpeedKnots > 0f && wanted <= ship.Spec.CruiseSpeedKnots ? MathF.Sqrt(MathF.Max(0f, wanted * Angles.KnotsToMps)) / topMps
            : wanted * Angles.KnotsToMps / topMps;
        return float.IsFinite(throttle) ? Lerp(0f, full, throttle) : 0f;
    }

    private void UpdateSmoke()
    {
        foreach (var d in _divisions)
        {
            if (d.SmokeActive && Time >= d.SmokeEndsAt)
            {
                d.SmokeEndsAt = float.NaN;
                d.SmokeLayers.Clear();
                d.SmokeCooldownEndsAt = Time + _rules.Param("smoke_cooldown", 0f) * d.SmokeCooldownMod;
            }
            if (d.SmokeCoolingDown && Time >= d.SmokeCooldownEndsAt) d.SmokeCooldownEndsAt = float.NaN;
        }
    }

    /// <summary>
    /// Whether smoke screens <paramref name="target"/> from <paramref name="from"/>. Smoke nearer than the target
    /// screens it when it lies within the smoke range of the line through both ships; smoke farther away only when it
    /// lies within that range of the target itself.
    /// </summary>
    public bool TargetBehindSmoke(BattleShip from, BattleShip target)
    {
        if (!_divisions.Any(d => d.SmokeActive)) return false;
        float range = _rules.Param("smoke_range", 700f);
        float lx = target.X - from.X, lz = target.Z - from.Z, lineSq = lx * lx + lz * lz;
        foreach (var (sx, sz) in SmokePoints)
        {
            float vx = sx - from.X, vz = sz - from.Z;
            float dx, dz;
            if (vx * vx + vz * vz <= lineSq)
            {
                float t = lineSq > 1e-6f ? (vx * lx + vz * lz) / lineSq : 0f;
                dx = vx - t * lx; dz = vz - t * lz;
            }
            else
            {
                dx = sx - target.X; dz = sz - target.Z;
            }
            if (MathF.Sqrt(dx * dx + dz * dz) <= range) return true;
        }
        return false;
    }

    // The shooter sits in smoke when any smoke lies strictly within the smoke range of it.
    private bool ShootingThroughSmoke(BattleShip ship)
    {
        if (!_divisions.Any(d => d.SmokeActive)) return false;
        float range = _rules.Param("smoke_range", 700f);
        foreach (var (sx, sz) in SmokePoints)
            if (MathF.Sqrt((sx - ship.X) * (sx - ship.X) + (sz - ship.Z) * (sz - ship.Z)) < range) return true;
        return false;
    }

    private void Detect()
    {
        foreach (var ship in _ships)
        {
            if (ship.IsSunk) continue;
            // A ship without visibility data is always in sight, as before detection was modelled.
            // A ship that gave itself away by firing stays in sight until the reveal lapses.
            bool seen = !(ship.Spec.VisibilityMeters > 0f) || Time < ship.RevealedUntil;
            foreach (var enemy in _ships)
            {
                if (enemy.IsSunk || enemy.Spec.Side == ship.Spec.Side) continue;
                if (Distance(enemy, ship) < DetectionRange(enemy, ship)) { seen = true; break; }
            }
            ship.Spotted = seen;
        }
    }

    public BattleRules Rules => _rules;
    public float Time => _tick * TickSeconds;
    public IReadOnlyList<BattleShip> Ships => _ships;
    public IReadOnlyList<ShellInFlight> Shells => _shells;
    public IReadOnlyList<TorpedoInWater> TorpedoesInWater => _torpedoes;
    /// <summary>Whether <paramref name="side"/> has closed within <paramref name="thresholdMeters"/> of the enemy flagship.</summary>
    public bool CloseObjectiveMet(int side, float thresholdMeters = 1500f)
    {
        var own = _ships.Where(s => !s.IsSunk && s.Spec.Side == side).OrderByDescending(s => s.Spec.IsFlagship).FirstOrDefault();
        var enemy = _ships.Where(s => !s.IsSunk && s.Spec.Side != side).OrderByDescending(s => s.Spec.IsFlagship).FirstOrDefault();
        return own is not null && enemy is not null && Distance(own, enemy) <= MathF.Max(1f, thresholdMeters);
    }

    /// <summary>Steer every ship. When off, ships follow <c>OrderedHeading</c> and <c>OrderedSpeedKnots</c>.</summary>
    public bool AutoOrders { get; set; } = true;
    /// <summary>The winning side, -1 for a draw, or null while the battle goes on.</summary>
    public int? Winner { get; private set; }

    public BattleShip AddShip(BattleShipSpec spec, float x, float z, float heading, float speedKnots)
    {
        // Without crew levels every crew is neutral, also a ship that sailed in a campaign battle before.
        if (_rules.CrewLevels.Count == 0) spec = WithDamageControl(spec, 1f) with { CrewAiming = 1f };
        else
        {
            float training = float.IsFinite(spec.CrewTrainingAmount) ? Math.Clamp(spec.CrewTrainingAmount, 0f, 100f) : 0f;
            var crew = CrewTrainingLevel.At(_rules.CrewLevels, training);
            spec = WithDamageControl(spec with
            {
                CrewTrainingAmount = training, CrewTraining = crew.Accuracy, CrewReload = crew.Reload,
                CrewAiming = CrewTrainingLevel.Index(training) * crew.Aiming + 1f,
            }, crew.DamageControl);
        }
        var ship = new BattleShip(_rules, spec, x, z, heading, Math.Clamp(speedKnots, 0f, spec.MaxSpeedKnots)) { Id = _ships.Count };
        _ships.Add(ship);
        ship.Division = DivisionFor(spec);
        ship.Division.Add(ship);
        // Sight is settled as the fleets deploy, so nothing out of view is shown before the first tick.
        Detect();
        return ship;
    }

    /// <summary>Applies scripted pre-battle structural damage evenly across a ship's sections (fraction 0..0.99).</summary>
    public void ApplyPreBattleStructureDamage(BattleShip ship, float fraction)
    {
        if (ship.IsSunk || !(fraction > 0f)) return;
        float share = Math.Clamp(fraction, 0f, 0.99f);
        if (share <= 0f) return;
        foreach (var section in ship.Sections) section.AddDamage(section.MaxHp * share);
    }

    /// <summary>Applies pre-battle minehull damage to a ship entering a mined sea area.</summary>
    public void ApplyMinePreBattleDamage(BattleShip ship, float structureFraction, float floodingChance = 0f)
    {
        if (ship.IsSunk || _ships.Count == 0 || !(structureFraction > 0f)) return;
        float totalHp = ship.Sections.Sum(s => s.MaxHp);
        float damage = totalHp * Math.Clamp(structureFraction, 0.01f, 0.4f);
        if (damage <= 0f) return;
        int section = _random.Index(10);
        DamageSections(ship, section, damage);
        if (floodingChance > 0f)
        {
            var underwater = ship.Sections.Where(s => s.Underwater > 0f).ToList();
            var target = underwater.Count > 0 ? underwater[_random.Index(underwater.Count)] : ship.Sections[section];
            Flood(ship, target, Math.Clamp(floodingChance, 0f, 1f) * 100f);
        }
    }

    /// <summary>Advances one tick and returns what happened in it. Once there is a winner, ships only sail on.</summary>
    public IReadOnlyList<BattleEvent> NextTick() => NextTick(recordedMotion: null);

    // Replay supplies position, heading and speed for each ship at this tick's time.
    // Normal steering would overwrite those inputs before the shot is resolved.
    internal IReadOnlyList<BattleEvent> NextTick(Action<BattleShip, float>? recordedMotion)
    {
        _events = new List<BattleEvent>();
        _tick++;
        if (recordedMotion is not null)
        {
            foreach (var ship in _ships)
                if (!ship.IsSunk) recordedMotion(ship, Time);
        }
        UpdateSmoke();
        if (_tick % TicksPerFuel == 0)
            foreach (var ship in _ships)
                if (!ship.IsSunk) ship.FuelBurned += BattleFuelRate(ship) * FuelSeconds;
        // Orders on sunk ships end even once the battle is decided, so the final state holds none.
        ReleaseLostGuards();
        if (Winner is not null)
        {
            if (recordedMotion is null)
                foreach (var ship in _ships.Where(s => !s.IsSunk)) Move(ship);
            return _events;
        }
        // A replay drives positions from its recording, so its guards are not moved onto their stations.
        if (_tick == 1) AssignGuards(place: recordedMotion is null);
        if (_tick == 1 || _tick % TicksPerDetection == 0) Detect();
        foreach (var division in _divisions)
            if (division.Guards is not null && division.Leader is { } guardLeader) UpdateGuardTarget(division, guardLeader);
        if (_tick % TicksPerEvasion == 0) UpdateEvasion();
        // The original's timer fires on its first call, so the first look is at the start.
        if (AutoOrders && (_tick - 1) % TicksPerRetreatCheck == 0)
        {
            ComputerRetreats();
            GeneralRetreats();
        }
        AiSmoke();
        foreach (var ship in _ships)
        {
            if (ship.IsSunk) continue;
            ChooseTarget(ship);
            if (recordedMotion is null)
            {
                if (AutoOrders && !ship.ManualHelm)
                {
                    if (ship.EvadeTo is { } evade && Evades(ship)) ship.OrderedHeading = Angles.Wrap360(Angles.Bearing(evade.X - ship.X, evade.Z - ship.Z));
                    else if (ship.Division.Ahead(ship) is { } ahead) Follow(ship, ahead);
                    else if (ship.Division.Retreating || GeneralRetreat(ship.Spec.Side)) SteerAway(ship);
                    else if (GuardStation(ship.Division) is { } station) KeepGuardStation(ship, station);
                    else if (FollowStation(ship.Division, NearestTo(ship)) is { } place) KeepGuardStation(ship, place);
                    else
                    {
                        Steer(ship, ship.Target ?? NearestEnemy(ship));
                        // The leader keeps below the division's slowest ship, so the column holds together and a
                        // straggler, even the slowest, can still close up.
                        if (ship.Division.Ships.Any(s => s != ship && !s.IsSunk))
                            ship.OrderedSpeedKnots = MathF.Min(ship.OrderedSpeedKnots, LeaderSpeedShare * DivisionSpeedKnots(ship.Division));
                    }
                }
                Move(ship);
            }
        }
        foreach (var ship in _ships)
        {
            if (ship.IsSunk) continue;
            WorkGuns(ship);
            WorkTorpedoTubes(ship);
        }
        LandShells();
        RunTorpedoes();
        if (_tick % TicksPerUpkeep == 0)
        {
            foreach (var ship in _ships)
            {
                if (!ship.IsSunk) Upkeep(ship);
            }
        }
        foreach (var ship in _ships) CheckSunk(ship);
        // After the sinking checks, so a ship lost this tick is not repaired first.
        if (_tick % TicksPerModuleRepair == 0)
            foreach (var ship in _ships)
                if (!ship.IsSunk) RepairModules(ship);
        CheckWinner();
        return _events;
    }

    private void ChooseTarget(BattleShip ship)
    {
        // Orders naming a friendly ship or one from another battle are ignored.
        // A target lost from sight cannot be fired on.
        if (ship.Target is { Spotted: false })
        {
            ship.Target = null;
            ResetAim(ship);
        }
        if (ship.OrderedTarget is { IsSunk: false, Spotted: true } ordered && ordered.Spec.Side != ship.Spec.Side && _ships.Contains(ordered))
        {
            if (ship.Target == ordered) return;
            ship.Target = ordered;
            ResetAim(ship);
            return;
        }
        if (ship.Target is { IsSunk: false } && _tick % 40 != 0) return;
        var best = _ships.Where(s => s.Spec.Side != ship.Spec.Side && !s.IsSunk && s.Spotted).OrderBy(s => Distance(ship, s)).ThenBy(s => s.Id).FirstOrDefault();
        // Stay on a target until another is clearly closer, since a switch loses the range.
        if (best is not null && ship.Target is { IsSunk: false } current && Distance(ship, best) > 0.7f * Distance(ship, current)) return;
        if (best == ship.Target) return;
        ship.Target = best;
        ResetAim(ship);
    }

    private static void ResetAim(BattleShip ship)
    {
        ship.AimProgress = 0f;
        foreach (var gun in ship.Guns)
        {
            gun.AimProgress = 0f;
            gun.LastAimBearing = null;
            gun.LastAimRange = null;
            gun.LastSalvoHit = false;
            gun.LastAimDelta = 0f;
            gun.NextRangingSalvoAt = 0f;
        }
    }

    private static bool SameAimGroup(BattleGunSpec a, BattleGunSpec b) =>
        a.Gun.CaliberInch == b.Gun.CaliberInch && a.IsCasemate == b.IsCasemate;

    private static float Remap(float value, float inMin, float inMax, float outMin, float outMax)
    {
        float t = inMax == inMin ? 0f : (value - inMin) / (inMax - inMin);
        return outMin + (outMax - outMin) * t;
    }

    /// <summary>How long a battle runs before a side may leave it, in seconds.</summary>
    public const float LeaveAfterSeconds = 1800f;

    /// <summary>
    /// Whether <paramref name="side"/> may leave the battle: half an hour has passed, and no enemy afloat is both in its
    /// sight and within reach of a gun on one of its ships afloat.
    /// </summary>
    public bool CanLeave(int side) =>
        Winner is null && Time >= LeaveAfterSeconds && _ships.Any(own => own.Spec.Side == side) &&
        !_ships.Any(enemy => enemy.Spec.Side != side && !enemy.IsSunk && enemy.Spotted &&
            _ships.Any(own => own.Spec.Side == side && !own.IsSunk && own.GunRangeMeters > 0f && Distance(own, enemy) <= own.GunRangeMeters));

    public static float Distance(BattleShip a, BattleShip b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));

    /// <summary>Closes to a good fighting range, then keeps the target abeam so every turret bears.</summary>
    /// <summary>The closest enemy afloat, seen or not: ships unable to see the enemy still head for where it is.</summary>
    private BattleShip? NearestEnemy(BattleShip ship)
    {
        BattleShip? nearest = null;
        foreach (var s in _ships)
            if (s.Spec.Side != ship.Spec.Side && !s.IsSunk && (nearest is null || Distance(ship, s) < Distance(ship, nearest))) nearest = s;
        return nearest;
    }

    private static void Steer(BattleShip ship, BattleShip? target)
    {
        ship.OrderedSpeedKnots = ship.Spec.MaxSpeedKnots;
        if (target is null) return;
        float range = ship.GunRangeMeters;
        float wanted = MathF.Max(1500f, range * 0.5f), distance = Distance(ship, target);
        float bearing = Angles.Bearing(target.X - ship.X, target.Z - ship.Z);
        // An enemy out of sight is closed with until it is found, rather than held at fighting range.
        float offset = !target.Spotted || distance > wanted * 1.2f ? 35f : distance < wanted * 0.8f ? 115f : 80f;
        // Show the side that can still shoot; otherwise stay on the present side.
        float starboard = Broadside(ship, 80f), port = Broadside(ship, -80f);
        bool targetToStarboard = Angles.Delta(bearing - ship.Heading) >= 0f;
        if (starboard < port * 0.5f) targetToStarboard = false;
        else if (port < starboard * 0.5f) targetToStarboard = true;
        float side = targetToStarboard ? -1f : 1f;
        ship.OrderedHeading = Angles.Wrap360(bearing + side * offset);
    }

    /// <summary>Weight of shell the guns bearing on this side could still fire.</summary>
    private static float Broadside(BattleShip ship, float relativeBearing) =>
        ship.Guns.Where(g => !g.IsDestroyed && MathF.Abs(Angles.Delta(relativeBearing - g.Spec.RestBearing)) <= g.Spec.ArcHalfAngle)
            .Sum(g => Math.Min(g.Ammo, g.Spec.Barrels) * MathF.Pow(g.Spec.Gun.CaliberInch, 3f));

    /// <summary>The fastest the ship can sail now: its top speed times <see cref="SpeedDamageFactor"/>.</summary>
    public float SpeedLimitKnots(BattleShip ship) => ship.Spec.MaxSpeedKnots * SpeedDamageFactor(ship);

    /// <summary>
    /// The share of top speed damage leaves: knocked-out engines, structure damage and flooding each take up to their
    /// table's share (flooding less with better bulkheads), no one of them more than <c>slowdown_max_single</c> and all
    /// together no more than <c>slowdown_max_all</c>.
    /// </summary>
    internal float SpeedDamageFactor(BattleShip ship)
    {
        var spec = ship.Spec;
        // Caps outside 0 to 100 percent are held there, so damage never reverses the ship or speeds it up.
        float single = Math.Clamp(1f - _rules.Param("slowdown_max_single", 95f) * 0.01f, 0f, 1f);
        if (!float.IsFinite(single)) single = 0f;
        float Share(float value) => float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f;
        float Keep(float lost) => Math.Clamp(float.IsFinite(lost) ? 1f - lost : 1f, single, 1f);
        float engines = Keep(Lerp(0f, _rules.Param("engine_slowdown", 90f) * 0.01f * Positive(spec.EngineSlowdownMod), ship.EngineDamage));
        float structure = Keep(Positive(spec.StructureSlowdownStat) * Lerp(0f, _rules.Param("structure_slowdown", 50f) * 0.01f, Share(ship.StructureRatio)));
        float bulkheads = Lerp(0f, _rules.Param("surv_flooding_slowdown_decrease", 30f) * 0.01f, Share(spec.Survivability));
        float flooding = Keep(Positive(spec.FloodingSlowdownStat) * Lerp(0f, _rules.Param("flooding_slowdown", 80f) * 0.01f, Share(ship.FloodingRatio))
            * (1f - bulkheads));
        float all = Math.Clamp(1f - _rules.Param("slowdown_max_all", 99f) / 100f, 0f, 1f);
        if (!float.IsFinite(all)) all = 0f;
        return Math.Clamp(engines * structure * flooding, all, 1f);
    }

    // Modules sit in sections of the lowest row, counted from the stern: the rudder in the second, and the three engine
    // rooms around the engine room between the funnels, or in the fourth to sixth when the hull gives no engine room.
    internal const int RudderSection = 1;
    internal static readonly int[] DefaultEngineSections = { 3, 4, 5 };
    private const float RudderHitMod = 0.8f;
    private const float ModuleRepairSeconds = 10f;
    private const int TicksPerModuleRepair = (int)(ModuleRepairSeconds / TickSeconds);

    /// <summary>
    /// The percentage chance a hit on <paramref name="section"/> knocks out the module there: the hit's chance times the
    /// module's (the rudder is harder to hit) and, for an engine room, the ship's engine protection. Zero when the section
    /// has no working module.
    /// </summary>
    internal float ModuleHitChance(BattleShip ship, BattleSection section, float hitChance)
    {
        float chance;
        if (section.Index == RudderSection) chance = ship.RudderDamaged ? 0f : RudderHitMod * hitChance;
        else if (Array.IndexOf(ship.EngineSections, section.Index) is var engine and >= 0)
            chance = ship.EngineRooms[engine] ? 0f : hitChance * Positive(ship.Spec.EngineHitMod);
        else chance = 0f;
        return float.IsFinite(chance) && chance > 0f ? chance : 0f;
    }

    /// <summary>The module chance a gun hit carries: full for a penetration, a hundredth for a partial or blocked hit.</summary>
    internal float GunModuleChance(HitResult result) => result switch
    {
        HitResult.Penetration or HitResult.OverPenetration => _rules.Param("module_damage_chance_gun", 20f),
        HitResult.Partial or HitResult.Blocked => _rules.Param("module_damage_chance_gun", 20f) * 0.01f,
        _ => 0f,
    };

    internal void DamageModule(BattleShip ship, BattleSection section, float hitChance)
    {
        float chance = ModuleHitChance(ship, section, hitChance);
        if (chance <= 0f || !_random.Chance(chance)) return;
        if (section.Index == RudderSection) ship.RudderDamaged = true;
        else ship.EngineRooms[Array.IndexOf(ship.EngineSections, section.Index)] = true;
    }

    /// <summary>A module whose section is wrecked (at the strongest section's hit points) or full of water stays out.</summary>
    internal bool ModuleBeyondRepair(BattleSection section) =>
        section.Damage >= 100f * _rules.Param("section_multiplier_hitpoints_weight_max", 1.5f) || section.Water >= 100f;

    /// <summary>The percentage chance, every ten seconds, that the crew repairs a module.</summary>
    internal float ModuleRepairChance(BattleShip ship, bool engine)
    {
        float chance = _rules.Param("repair_module_chance", 5f) * Positive(ship.Spec.ModuleRepairMod) * StationDamageControl(ship, "module_repair") * (engine ? Positive(ship.Spec.EngineRepairMod) : 1f);
        return float.IsFinite(chance) && chance > 0f ? chance : 0f;
    }

    // A repair that cannot happen draws nothing, so turning repairs off leaves the rest of the battle's rolls alone.
    private bool Repaired(BattleShip ship, BattleSection section, bool engine) =>
        !ModuleBeyondRepair(section) && ModuleRepairChance(ship, engine) is var chance and > 0f && _random.Chance(chance);

    private void RepairModules(BattleShip ship)
    {
        if (ship.RudderDamaged && Repaired(ship, ship.Sections[RudderSection], engine: false))
            ship.RudderDamaged = false;
        for (int i = 0; i < ship.EngineSections.Length; i++)
            if (ship.EngineRooms[i] && Repaired(ship, ship.Sections[ship.EngineSections[i]], engine: true))
                ship.EngineRooms[i] = false;
    }

    /// <summary>How near, in its own lengths (a turning circle), a follower of a stopped ship counts as on station.</summary>
    public const float StoppedStationLengths = 7f;

    /// <summary>The share of the division's speed its leader sails at, leaving followers room to close up.</summary>
    public const float LeaderSpeedShare = 0.9f;

    /// <summary>The speed of the division's slowest ship afloat.</summary>
    public float DivisionSpeedKnots(BattleDivision division)
    {
        float speed = float.PositiveInfinity;
        foreach (var s in division.Ships)
            if (!s.IsSunk) speed = MathF.Min(speed, SpeedLimitKnots(s));
        return float.IsPositiveInfinity(speed) ? 0f : speed;
    }

    // A follower keeps station the following distance astern of the ship ahead, on that ship's course. It steers for
    // a point a little ahead of its station, so it closes sideways without turning back, and trims its speed by how far
    // its station lies ahead of or behind it.
    private void Follow(BattleShip ship, BattleShip ahead)
    {
        float gap = BattleDivision.FollowingDistance(ship, ahead, _rules, ship.Division.Spread);
        var (sx, sz) = ship.Division.Station(ship, ahead, gap);
        SteerForStation(ship, ahead, sx, sz, gap);
    }

    // A guard's leader keeps its station around the guarded division as a follower keeps station on the ship ahead,
    // matching the guarded leader's course and speed.
    private void KeepGuardStation(BattleShip ship, (BattleShip Guide, float X, float Z) station) =>
        SteerForStation(ship, station.Guide, station.X, station.Z, BattleDivision.FollowingDistance(ship, station.Guide, _rules, ship.Division.Spread));

    private void SteerForStation(BattleShip ship, BattleShip ahead, float sx, float sz, float gap)
    {
        var (fx, fz) = Angles.Forward(ahead.Heading);
        float dx = sx - ship.X, dz = sz - ship.Z;
        float along = dx * fx + dz * fz;
        float lateral = MathF.Abs(dx * fz - dz * fx);
        // The aim point runs ahead with the ship ahead, so the follower closes without turning back. Behind a ship that
        // has all but stopped there is nothing to keep pace with: the follower makes for the station itself, and stops
        // once within a turning circle of it rather than circling the spot.
        bool stopped = ahead.SpeedKnots < 1f;
        float dist = MathF.Sqrt(dx * dx + dz * dz);
        if (stopped && dist <= StoppedStationLengths * ship.Spec.Length)
        {
            ship.OrderedHeading = ship.Heading;
            ship.OrderedSpeedKnots = 0f;
            return;
        }
        float lead = stopped ? 0f : MathF.Max(0f, -along) + 2f * ship.Spec.Length * Math.Clamp(ahead.SpeedKnots / 5f, 0f, 1f);
        ship.OrderedHeading = Angles.Wrap360(Angles.Bearing(dx + fx * lead, dz + fz * lead));
        // Off station but not ahead of it, the ship keeps steerage way so it can close sideways on a slow or stopped leader.
        float minimum = dist > 0.25f * gap && (stopped || lateral > 0.25f * gap || along > -0.25f * gap) ? 5f : 0f;
        ship.OrderedSpeedKnots = Math.Clamp(ahead.SpeedKnots + along / 50f, MathF.Min(minimum, ship.Spec.MaxSpeedKnots), ship.Spec.MaxSpeedKnots);
    }

    // Guard bearings, 30 degrees apart from dead ahead, ranked by how much each lies off the bow or stern: a division
    // screening or scouting takes the bow and stern first, the beams last. Equal ranks keep the order of their bearings.
    private const float GuardSideWeight = 2f, GuardBowSternWeight = 0.5f;
    internal static readonly float[] GuardBearings = Enumerable.Range(0, 12).Select(i => i * 30f)
        .OrderBy(bearing =>
        {
            // The angle between the bearing and the beam: 0 abeam, a right angle ahead or astern.
            double offBeam = Math.Acos(Math.Abs(Math.Sin(bearing * Math.PI / 180))) * 2 / Math.PI;
            return Math.Round((1 - offBeam) * GuardSideWeight + offBeam * GuardBowSternWeight, 4);
        }).ThenBy(bearing => bearing).ToArray();

    // At the start each division that is not of battleships or battlecruisers may follow the flagship's division, or
    // else screen it, or else scout ahead of it, each at its own chance. A division following it falls in behind its
    // last ship.
    private void AssignGuards(bool place)
    {
        foreach (var division in _divisions)
        {
            // A division already guarding, or already ordered to retreat, keeps its order.
            if (division.Type is "bb" or "bc" || division.Guards is not null || division.Retreating) continue;
            var flagship = _divisions.FirstOrDefault(d => d.Side == division.Side && d.Ships.Any(s => s.Spec.IsFlagship && !s.IsSunk));
            if (flagship is null || flagship == division) continue;
            if (_guardRandom.Chance(_rules.Param("initial_follow", 25f)))
            {
                if (flagship.Ships.LastOrDefault(s => !s.IsSunk) is { } last && FollowShip(division, last))
                    PlaceOnFollowStation(division, place);
                continue;
            }
            bool screen = _guardRandom.Chance(_rules.Param("initial_screen", 65f));
            if (!screen && !_guardRandom.Chance(_rules.Param("initial_scout", 35f))) continue;
            Guard(division, flagship, scouting: !screen);
            if (place) PlaceOnGuardStation(division);
        }
    }

    // At the start a guard's leader is put on its station facing the guarded leader's heading, and the rest of its
    // division on their stations behind it.
    private void PlaceOnGuardStation(BattleDivision division)
    {
        if (GuardStation(division) is not { } station) return;
        PlaceDivision(division, station.X, station.Z, station.Guide.Heading);
    }

    // At the start a following division's leader is put on a bearing astern of the ship it follows picked at random,
    // facing about the course of that ship's division leader, and the rest of the division on their stations behind it.
    // A replay makes the same draws but leaves the ships where its recording puts them.
    private void PlaceOnFollowStation(BattleDivision division, bool place)
    {
        if (division.FollowTarget?.Division.Leader is not { } guide ||
            FollowStation(division, places => _guardRandom.Index(places.Count)) is not { } station) return;
        var (fx, fz) = Angles.Forward(guide.Heading);
        float radius = MathF.Sqrt(_guardRandom.NextFloat()), turn = _guardRandom.Range(0f, 2f * MathF.PI);
        float heading = Angles.Wrap360(Angles.Bearing(fx + 0.1f * radius * MathF.Sin(turn), fz + 0.1f * radius * MathF.Cos(turn)));
        if (place) PlaceDivision(division, station.X, station.Z, heading);
    }

    private void PlaceDivision(BattleDivision division, float x, float z, float heading)
    {
        if (division.Leader is not { } leader) return;
        leader.X = x;
        leader.Z = z;
        leader.Heading = leader.OrderedHeading = heading;
        foreach (var ship in division.Ships)
        {
            if (ship.IsSunk || ship == leader || division.Ahead(ship) is not { } ahead) continue;
            ship.Heading = ship.OrderedHeading = ahead.Heading;
            (ship.X, ship.Z) = division.Station(ship, ahead, BattleDivision.FollowingDistance(ship, ahead, _rules, division.Spread));
        }
    }

    /// <summary>Orders <paramref name="division"/> to screen or scout for <paramref name="guarded"/>, or to sail on its own when null.</summary>
    public void Guard(BattleDivision division, BattleDivision? guarded, bool scouting = false)
    {
        if (guarded is not null && _divisions.Contains(division) && _divisions.Contains(guarded) && guarded != division &&
            guarded.Side == division.Side)
        {
            StopFollowing(division);
            division.Retreating = false;
        }
        if (division.Guards is { } old)
        {
            old.TakenGuardSlots.Remove(division.GuardSlot);
            division.Guards = null;
            division.Scouting = false;
            division.GuardSlot = -1;
            division.GuardTarget = null;
            division.GuardTargetCheckAt = 0f;
        }
        if (guarded is null || guarded == division || guarded.Side != division.Side || !_divisions.Contains(guarded) ||
            !_divisions.Contains(division)) return;
        int slot = 0;
        while (guarded.TakenGuardSlots.Contains(slot)) slot++;
        guarded.TakenGuardSlots.Add(slot);
        division.Guards = guarded;
        division.Scouting = scouting;
        division.GuardSlot = slot;
        float radius = _guardRandom.Range(0f, 100f);
        float angle = _guardRandom.Range(0f, 2f * MathF.PI);
        division.GuardOffset = (radius * MathF.Sin(angle), radius * MathF.Cos(angle));
    }

    // A guard with no ship afloat, or whose guarded division has none, gives up its slot, whoever is steering; a
    // division with none afloat, or whose followed ship is sunk, stops following.
    private void ReleaseLostGuards()
    {
        foreach (var division in _divisions)
        {
            if (division.Guards is { } guarded && (division.Leader is null || guarded.Leader is null)) Guard(division, null);
            if (division.FollowTarget is { } target && (division.Leader is null || target.IsSunk || FollowsItself(division)))
                StopFollowing(division);
            // A division with no ship afloat keeps no orders a later ship could take on.
            if (division.Leader is null) division.Retreating = division.AvoidTorpedoes = false;
        }
    }

    // Bearings from dead astern a following leader may take, and the pair it falls back on when others following the
    // same ship hold them all.
    internal static readonly float[] FollowAngles = { -70f, -40f, 0f, 40f, 70f };
    private static readonly float[] CrowdedFollowAngles = { -45f, 45f };

    /// <summary>
    /// Orders <paramref name="division"/> to fall in behind <paramref name="target"/>, a ship of its own side in another
    /// division, ending any screen or scout order. Refused, returning false, when the ship is sunk or not in this
    /// battle, or when its division already follows this one, directly or through others.
    /// </summary>
    public bool FollowShip(BattleDivision division, BattleShip target)
    {
        if (!_divisions.Contains(division) || !_ships.Contains(target) || target.IsSunk || target.Spec.Side != division.Side ||
            target.Division == division) return false;
        var seen = new HashSet<BattleDivision>();
        for (var d = target.Division; d.FollowTarget is { } next && seen.Add(d); d = next.Division)
            if (next.Division == division) return false;
        Guard(division, null);
        division.Retreating = false;
        division.FollowTarget = target;
        division.FollowAngle = null;
        return true;
    }

    // Whether following from this division leads back to it, as when the ship followed has since joined it or a
    // division that follows it.
    private static bool FollowsItself(BattleDivision division)
    {
        var seen = new HashSet<BattleDivision>();
        for (var d = division; d.FollowTarget is { } next && seen.Add(d); d = next.Division)
            if (next.Division == division) return true;
        return false;
    }

    /// <summary>Ends <paramref name="division"/>'s follow order, leaving it to sail on its own.</summary>
    public void StopFollowing(BattleDivision division)
    {
        division.FollowTarget = null;
        division.FollowAngle = null;
    }

    private static Func<IReadOnlyList<(float Angle, float X, float Z)>, int> NearestTo(BattleShip ship) => places =>
    {
        int best = 0;
        float bestSq = float.PositiveInfinity;
        for (int i = 0; i < places.Count; i++)
        {
            float dx = places[i].X - ship.X, dz = places[i].Z - ship.Z, sq = dx * dx + dz * dz;
            if (sq < bestSq) (best, bestSq) = (i, sq);
        }
        return best;
    };

    /// <summary>
    /// Where a following division's leader keeps station: astern of the followed ship at a bearing no other division
    /// following that ship holds (or one of two spare bearings when all are held), at the follow range scaled by a
    /// factor from 0.45 to 1.5 fixed for each leader. <paramref name="pick"/> chooses among the free bearings, and the
    /// division remembers the one taken. Null when the division follows no ship or has none afloat.
    /// </summary>
    internal (BattleShip Guide, float X, float Z)? FollowStation(BattleDivision division, Func<IReadOnlyList<(float Angle, float X, float Z)>, int> pick)
    {
        if (division.FollowTarget is not { IsSunk: false } target || division.Leader is not { } leader) return null;
        var held = _divisions.Where(d => d != division && d.FollowTarget == target && d.Leader is not null && d.FollowAngle is not null)
            .Select(d => d.FollowAngle!.Value).ToHashSet();
        var angles = FollowAngles.Where(a => !held.Contains(a)).ToArray();
        if (angles.Length == 0) angles = CrowdedFollowAngles;
        // Each leader keeps its own distance astern, from 0.45 to 1.5 of the follow range.
        float spread = Math.Abs(leader.Id * 79 % 101) / 100f;
        float distance = _rules.Param("follow_range", 300f) * Lerp(0.45f, 1.5f, spread);
        var places = angles.Select(a =>
        {
            var (bx, bz) = Angles.Forward(target.Heading + a);
            return (Angle: a, X: target.X - bx * distance, Z: target.Z - bz * distance);
        }).ToList();
        var place = places[Math.Clamp(pick(places), 0, places.Count - 1)];
        division.FollowAngle = place.Angle;
        return (target, place.X, place.Z);
    }

    /// <summary>
    /// Where a guarding division's leader keeps station: from the middle of the guarded division, the screen or scout
    /// range out along its slot's bearing from the guarded leader's heading (a further 30% out for every twelve slots),
    /// shifted to port by the division spacing for each place in the slot order, plus the division's small offset.
    /// Null when the division guards nothing or the guarded division has no ship afloat.
    /// </summary>
    internal (BattleShip Guide, float X, float Z)? GuardStation(BattleDivision division)
    {
        if (division.Guards is not { } guarded) return null;
        if (guarded.Leader is not { } leader)
        {
            Guard(division, null);
            return null;
        }
        var afloat = guarded.Ships.Where(s => !s.IsSunk).ToList();
        float cx = afloat.Average(s => s.X), cz = afloat.Average(s => s.Z);
        float range = division.Scouting ? _rules.Param("scout_range", 2000f) : _rules.Param("screen_range", 1500f);
        int index = division.GuardSlot;
        float reach = 1f;
        while (index >= GuardBearings.Length)
        {
            reach += 0.3f;
            index -= GuardBearings.Length;
        }
        var (bx, bz) = Angles.Forward(leader.Heading + GuardBearings[index]);
        var (fx, fz) = Angles.Forward(leader.Heading);
        float shift = index * _rules.Param("divisions_space", 1000f);
        // Starboard of a heading (fx, fz) is (fz, -fx); the shift is to port.
        float sx = cx + bx * range * reach - fz * shift + division.GuardOffset.X;
        float sz = cz + bz * range * reach + fx * shift + division.GuardOffset.Z;

        // With an enemy near, the station moves toward a point ahead of it, by a share of the guard's weapon reach
        // set by its type: the computer's guards go most of the way, the player's only a tenth.
        if (division.GuardTarget is { IsSunk: false } enemy && division.Leader is { } own)
        {
            float weaponRange = AverageWeaponRange(own);
            float dx = enemy.X - sx, dz = enemy.Z - sz;
            float distance = MathF.Sqrt(dx * dx + dz * dz);
            float closeIn = Lerp(1f, 1.5f, weaponRange / RangeScaleMeters);
            float away = division.Scouting ? _rules.Param("scout_range_away", 8000f) : _rules.Param("screen_range_away", 1000f);
            float leash = _rules.Param("optimal_battle_range_mulitplier", 1f) * weaponRange *
                Math.Clamp(own.Spec.Type.OptimalEnemyDistance, 0f, 1f);
            if (away * closeIn > distance - leash)
            {
                var (ex, ez) = Angles.Forward(enemy.Heading);
                float offset = _rules.Param("division_attack_offset", 750f);
                float vx = dx + ex * offset, vz = dz + ez * offset;
                float length = MathF.Sqrt(vx * vx + vz * vz);
                if (length > 0f)
                {
                    float share = own.Spec.Side == PlayerSide ? 0.1f : 0.7f;
                    sx += vx / length * share * leash;
                    sz += vz / length * share * leash;
                }
            }
        }
        return (leader, sx, sz);
    }

    private const float GuardTargetSeconds = 15f, RangeScaleMeters = 45000f;

    private static float Lerp(float a, float b, float t) => a + (b - a) * Math.Clamp(t, 0f, 1f);

    // Half the sum of the mean main-gun reach and the mean torpedo run, each counted only when the ship carries them.
    internal static float AverageWeaponRange(BattleShip ship)
    {
        // A bad (non-finite) range is left out rather than poisoning the mean.
        var main = ship.Guns.Where(g => g.Spec.IsMain).Select(g => g.FiringSpec.Gun.Mark(g.Spec.Mark).RangeMeters)
            .Where(float.IsFinite).ToList();
        var runs = ship.Torpedoes.Select(t => t.Spec.RangeMeters).Where(float.IsFinite).ToList();
        return 0.5f * ((main.Count == 0 ? 0f : main.Average()) + (runs.Count == 0 ? 0f : runs.Average()));
    }

    // Every 15 seconds a guard's leader picks the nearest enemy in sight within its gun reach plus a multiple of the
    // screen or scout range, the multiple rising with its weapon reach; with none, it has no enemy to close on.
    internal void UpdateGuardTarget(BattleDivision division, BattleShip leader)
    {
        if (Time < division.GuardTargetCheckAt) return;
        division.GuardTargetCheckAt = Time + GuardTargetSeconds;
        float multiple = Lerp(16f, 30f, AverageWeaponRange(leader) / RangeScaleMeters);
        float range = division.Scouting ? _rules.Param("scout_range", 8000f) : _rules.Param("screen_range", 1000f);
        float gunReach = leader.Guns.Count > 0 ? leader.GunRangeMeters : -1f;
        float radius = gunReach + range * multiple;
        division.GuardTarget = null;
        if (!(radius > 0f)) return;
        float best = float.MaxValue;
        foreach (var enemy in _ships)
        {
            if (enemy.IsSunk || enemy.Spec.Side == leader.Spec.Side || !enemy.Spotted) continue;
            float dx = enemy.X - leader.X, dz = enemy.Z - leader.Z;
            float squared = dx * dx + dz * dz;
            if (squared < radius * radius && squared < best)
            {
                division.GuardTarget = enemy;
                best = squared;
            }
        }
    }

    private static float SizeRatio(BattleShip ship) => (ship.Spec.Tonnage + 5000f) / 25000f;

    /// <summary>The fastest the ship turns, in degrees per second: smaller for bigger ships, raised by technology and stats.</summary>
    internal float TurnRateLimit(BattleShip ship)
    {
        float rate = _rules.Param("rotation_speed_mod", 1f) * MathF.Pow(SizeRatio(ship), -0.63f) * Positive(ship.Spec.TurningMod);
        return float.IsFinite(rate) && rate > 0f ? rate : 0f;
    }

    // A modifier that cannot be used (not a number, or not positive) counts as no turning at all.
    private static float Positive(float mod) => float.IsFinite(mod) && mod > 0f ? mod : 0f;

    /// <summary>The turn rate the rudder asks for at a heading error, easing off as the error closes.</summary>
    internal static float WantedTurn(BattleShip ship, float error, float rate) =>
        Positive(ship.Spec.RudderMod) * Math.Clamp(error, -MathF.Max(0f, rate), MathF.Max(0f, rate)) * (0.05f + 0.95f * MathF.Min(MathF.Abs(error), 90f) / 90f);

    /// <summary>How fast a turn builds, in degrees per second per second.</summary>
    internal float TurnChange(BattleShip ship, float rate)
    {
        float size = SizeRatio(ship);
        float baseline = 1f / (MathF.Pow(size, -0.25f) * _rules.Param("rotation_speed_change", 0.05f));
        float drag = baseline * MathF.Sqrt(size) * (0.5f + 2f * ship.SpeedMps / 35f);
        float steering = Positive(ship.Spec.TurnChangeMod) > 0f ? baseline / ship.Spec.TurnChangeMod : float.PositiveInfinity;
        // A jammed rudder makes a turn build five times slower.
        float change = rate / (steering + drag) * (ship.RudderDamaged ? 0.2f : 1f);
        return float.IsFinite(change) && change > 0f ? change : 0f;
    }

    /// <summary>The share of the rudder's rate the ship turns at: full once it moves at 10.8 m/s for each unit of size ratio.</summary>
    internal float TurnSpeedFactor(BattleShip ship) => Math.Clamp(MovingMps(ship) / (10.8033f * SizeRatio(ship)), -1f, 1f);

    // The original's acceleration and deceleration also swing with a sine of wall-clock time, whose rate rises with a
    // wave power. OpenUAD takes the sine's average at the battle's wave power, so a battle replays the same:
    // acceleration's wave runs 0.013 to 8 / rate, deceleration's 1.46 to 0.015 × rate.
    internal float AccelerationWave { get; }
    internal float DecelerationWave { get; }

    /// <summary>The wave's rate for a wave power of 0 to 12: 2 in a calm sea, rising to 13.</summary>
    internal static float WaveRate(float wavePower) => 1f + 11f * Math.Clamp(float.IsNaN(wavePower) ? 0f : wavePower, 0f, 12f) / 12f + 1f;

    /// <summary>The rated speed over the top speed the ship moves at, from 0 to 1.</summary>
    internal float SpeedShare(BattleShip ship)
    {
        float top = _rules.MovingSpeed(ship.Spec.MaxSpeedKnots * Angles.KnotsToMps);
        float share = ship.SpeedMps / top;
        return float.IsFinite(share) && top > 0f ? Math.Clamp(share, 0f, 1f) : 0f;
    }

    private float Flooding(BattleShip ship) => float.IsFinite(ship.FloodingRatio) ? Math.Clamp(ship.FloodingRatio, 0f, 1f) : 0f;

    /// <summary>
    /// How fast the ship gathers speed, in m/s²: high from a standstill and falling off toward 19 m/s, larger for small
    /// ships, raised at low speed by the acceleration stat and above it by the top-acceleration stat, and cut by flooding.
    /// </summary>
    internal float Acceleration(BattleShip ship)
    {
        var spec = ship.Spec;
        float base_ = Positive(_rules.Param("acceleration_mod", 1f)) * MathF.Pow(SizeRatio(ship), -0.5f) * Positive(spec.AccelerationTech)
            * Positive(spec.AccelerationStat);
        float share = SpeedShare(ship);
        float band = share < _rules.Param("acceleration_bottom_from", 0.2f) ? Positive(_rules.Param("acceleration_bottom_mod", 3f)) * Positive(spec.AccelerationStat)
            : share < _rules.Param("acceleration_top_start", 0.7f) ? 0.5f * Positive(spec.AccelerationTopStat)
            : Positive(spec.AccelerationTopStat);
        float pace = Lerp(5f, 0.0575f, MathF.Abs(MovingMps(ship)) / 19f);
        float rate = pace * (1f - 0.75f * Flooding(ship)) * AccelerationWave * band * base_;
        return float.IsFinite(rate) && rate > 0f ? rate : 0f;
    }

    /// <summary>How fast the ship loses speed, in m/s²: larger for small ships, less near top speed, more when flooded.</summary>
    internal float Deceleration(BattleShip ship)
    {
        float share = SpeedShare(ship);
        float rate = (1f - 0.75f * share * share) * DecelerationWave * (1f + 9f * Flooding(ship))
            * Positive(_rules.Param("deceleration_mod", 2f)) * MathF.Pow(SizeRatio(ship), -0.7f) * Positive(ship.Spec.DecelerationMod);
        return float.IsFinite(rate) && rate > 0f ? rate : 0f;
    }

    /// <summary>Moves the ship's speed toward its order: the moving speed changes at its acceleration or deceleration.</summary>
    private void ChangeSpeed(BattleShip ship)
    {
        float wanted = Math.Clamp(ship.OrderedSpeedKnots, 0f, MathF.Max(0f, SpeedLimitKnots(ship)));
        if (!float.IsFinite(wanted)) wanted = 0f;
        float moving = MovingMps(ship), target = _rules.MovingSpeed(wanted * Angles.KnotsToMps);
        float rate = target > moving ? Acceleration(ship) : Deceleration(ship);
        // No rate (bad modifiers) or nothing to change holds the speed exactly, without a round trip through the curve.
        if (!(rate > 0f) || moving == target) return;
        float next = Angles.Approach(moving, target, rate * TickSeconds);
        ship.SpeedKnots = next == target ? wanted : _rules.RatedSpeed(next) / Angles.KnotsToMps;
    }

    /// <summary>How fast the ship actually moves, in m/s: its speed through the battle speed curve.</summary>
    internal float MovingMps(BattleShip ship) => _rules.MovingSpeed(ship.SpeedMps);

    private void Move(BattleShip ship)
    {
        ChangeSpeed(ship);
        // The rudder asks for a turn rate that grows with the heading error up to the ship's turn rate; the turn builds
        // toward it at the ship's turn change, and the ship turns at that rate scaled by how fast it moves for its size.
        float error = Angles.Delta(ship.OrderedHeading - ship.Heading);
        float rate = TurnRateLimit(ship);
        ship.AngularVelocity = Angles.Approach(ship.AngularVelocity, WantedTurn(ship, error, rate), TurnChange(ship, rate) * TickSeconds);
        ship.TurnRate = ship.AngularVelocity * TurnSpeedFactor(ship);
        ship.Heading = Angles.Wrap360(ship.Heading + ship.TurnRate * TickSeconds);
        var (fx, fz) = Angles.Forward(ship.Heading);
        float moving = MovingMps(ship);
        ship.X += fx * moving * TickSeconds;
        ship.Z += fz * moving * TickSeconds;
    }

    private void WorkGuns(BattleShip ship)
    {
        var target = ship.Target;
        float distance = target is null ? 0f : Distance(ship, target);
        int barrelsFired = 0;
        List<BattleGunState>? firedGuns = null;
        ship.Recoil = _rules.AdvanceRecoil(ship.Recoil, 0, TickSeconds);
        foreach (var gun in ship.Guns)
        {
            gun.ReloadLeft = MathF.Max(0f, gun.ReloadLeft - TickSeconds);
            if (gun.IsDestroyed) continue;
            var mark = gun.FiringSpec.Gun.Mark(gun.Spec.Mark);
            float wanted = gun.Spec.RestBearing;
            bool bears = false;
            float fireReach = ship.ShootMode == BattleShootMode.Aggressive ? mark.RangeMeters * 1.05f : mark.RangeMeters;
            if (target is not null && distance <= fireReach)
            {
                float bearing = Angles.Delta(Angles.Bearing(target.X - ship.X, target.Z - ship.Z) - ship.Heading);
                if (MathF.Abs(Angles.Delta(bearing - gun.Spec.RestBearing)) <= gun.Spec.ArcHalfAngle)
                {
                    bears = true;
                    wanted = bearing;
                }
            }
            // Train by way of the rest bearing, never through the dead arc behind it.
            float from = Angles.Delta(gun.Bearing - gun.Spec.RestBearing), to = Angles.Delta(wanted - gun.Spec.RestBearing);
            gun.Bearing = Angles.Delta(gun.Spec.RestBearing + Angles.Approach(from, to, (gun.Spec.IsMain ? 3f : 8f) * TickSeconds));
            float aimTolerance = ship.ShootMode == BattleShootMode.Aggressive ? 5f : 1.5f;
            if (ship.HoldFire || ship.ShootMode == BattleShootMode.Off || !bears || MathF.Abs(from - to) > aimTolerance ||
                gun.ReloadLeft > 0f || gun.Ammo <= 0) continue;
            // "Save" fire conserves ammunition: no long-range ranging salvos until the guns are locked on the target.
            if (ship.ShootMode == BattleShootMode.Save && gun.AimProgress < 1f &&
                distance > mark.RangeMeters * 0.5f) continue;
            if (!(gun.ReloadInterval > 0f && float.IsFinite(gun.ReloadInterval))) continue;
            if (gun.AimProgress < 1f && gun.FiringSpec.Gun.AimSalvoDelay > 0f)
            {
                if (Time < gun.NextRangingSalvoAt) continue;
                // Vanilla breaks out after firing one ranging slot per aimSalvoDelay cycle (1f18c90.asm:4030-4098).
                if (firedGuns is not null && firedGuns.Any(f => f.AimProgress < 1f && SameAimGroup(f.Spec, gun.Spec))) continue;
            }
            // Once locked, each ship throttles its firing parts through one shoot_timer_spread gate
            // (Ship.AimAndShoot 1f18c90.asm:5300-5410): a random delay between shootDelayMin and an
            // aim-scaled shootDelayMax bound. The bound interpolates 0.3..3x from aimProgress * 1e-5.
            if (gun.AimProgress >= 1f && gun.FiringSpec.Gun.ShootDelayMax > 0f)
            {
                float minDelay = MathF.Max(0f, gun.FiringSpec.Gun.ShootDelayMin);
                float maxDelay = MathF.Max(minDelay, gun.FiringSpec.Gun.ShootDelayMax);
                float spread = Lerp(0.3f, 3f, Math.Clamp(gun.AimProgress * 1e-5f, 0f, 1f));
                float upper = Math.Clamp(spread * maxDelay, minDelay, maxDelay);
                if (Time - ship.LastSpreadShotAt < _random.Range(minDelay, upper)) continue;
                ship.LastSpreadShotAt = Time;
            }
            barrelsFired += Fire(ship, gun, target!, distance);
            (firedGuns ??= new List<BattleGunState>()).Add(gun);
        }
        if (barrelsFired > 0) ship.Recoil = _rules.AdvanceRecoil(ship.Recoil, barrelsFired, 0f);
        if (target is not null && firedGuns is not null)
        {
            // Group fired guns by (CaliberInch, IsCasemate), matching Ship.CommonProgressForSameCaliber (1f32750).
            var done = new List<BattleGunSpec>();
            foreach (var fired in firedGuns)
            {
                if (done.Any(d => SameAimGroup(d, fired.Spec))) continue;
                done.Add(fired.Spec);
                UpdateAimGroup(ship, fired, target, distance);
            }
            float maxProgress = 0f;
            foreach (var gun in ship.Guns)
                if (!gun.IsDestroyed && gun.AimProgress > maxProgress)
                    maxProgress = gun.AimProgress;
            ship.AimProgress = Math.Clamp(maxProgress, 0f, 1f);
        }
    }

    private void UpdateAimGroup(BattleShip ship, BattleGunState representative, BattleShip target, float distance)
    {
        float old = 0f;
        bool anyHit = false;
        float? lastBearing = null;
        float? lastRange = null;
        foreach (var g in ship.Guns)
        {
            if (g.IsDestroyed || !SameAimGroup(g.Spec, representative.Spec)) continue;
            if (g.AimProgress > old) old = g.AimProgress;
            if (g.LastSalvoHit) anyHit = true;
            if (g.LastAimBearing is { } b) lastBearing = b;
            if (g.LastAimRange is { } r) lastRange = r;
        }

        const float MaxLockProgress = 100000f;
        float updated;
        float? nextBearing = lastBearing;
        float? nextRange = lastRange;

        if (old < 1f)
        {
            // Ranging phase (Ship.AimAndShoot 1f18c90.asm:5957-6060).
            float closeMod = _rules.Param("aim_close_modifier", 3f);
            float farMod = _rules.Param("aim_far_modifier", 0.3f);
            float weaponRange = MathF.Max(1f, representative.FiringSpec.Gun.Mark(representative.Spec.Mark).RangeMeters);
            float distMod = Lerp(closeMod, farMod, (distance + 1f) / (weaponRange + 1f));
            float crewMod = Positive(ship.Spec.CrewAiming) * _rules.CrewStationFactor(ship, "crew_control_penalty_aiming");
            float delta = representative.FiringSpec.Gun.AimProgress * Positive(ship.Spec.Aim) * distMod * crewMod;
            updated = Math.Clamp(old + delta, 0f, MaxLockProgress);
        }
        else
        {
            // Locked phase (Ship.AimAndShoot 1f18c90.asm:5635-5940).
            float relBearing = Angles.Delta(Angles.Bearing(target.X - ship.X, target.Z - ship.Z) - ship.Heading);
            float bearingPenalty = lastBearing is { } lb
                ? Lerp(1f, _rules.Param("aim_bearing_penalty_max", 0.2f),
                    MathF.Abs(Angles.Delta(relBearing - lb)) / MathF.Max(0.001f, _rules.Param("aim_bearing_change_convert", 90f)))
                : 1f;
            float rangePenalty = lastRange is { } lr
                ? Lerp(1f, _rules.Param("aim_range_penalty_max", 0.5f),
                    MathF.Abs(distance - lr) / MathF.Max(0.001f, _rules.Param("aim_range_change_convert", 200f)))
                : 1f;
            float decreaseScale = Remap(old, 0f, MaxLockProgress, 1f, _rules.Param("aim_decrease_factor", 1e18f));
            float decrease = Math.Clamp(_rules.Param("aim_decrease_base", 1000f) * decreaseScale * bearingPenalty * rangePenalty, 1f, MaxLockProgress);
            float conv = anyHit
                ? _rules.Param("aim_convertion_lock", 1000f)
                : _rules.Param("aim_convertion_lock_to_unlocked", 1000f);
            float delta = Math.Clamp((conv - decrease) * representative.FiringSpec.Gun.LockedProgress, -MaxLockProgress, MaxLockProgress);
            // Vanilla literally computes Clamp(old + (old + delta), 0, 100000) (1f18c90.asm:5923-5934).
            updated = Math.Clamp(old + (old + delta), 0f, MaxLockProgress);
            nextBearing = relBearing;
            nextRange = distance;
        }

        float stepDelta = updated - old;
        float nextRanging = old < 1f && representative.FiringSpec.Gun.AimSalvoDelay > 0f
            ? Time + representative.FiringSpec.Gun.AimSalvoDelay
            : 0f;
        foreach (var g in ship.Guns)
        {
            if (g.IsDestroyed || !SameAimGroup(g.Spec, representative.Spec)) continue;
            g.AimProgress = updated;
            g.LastAimDelta = stepDelta;
            g.LastSalvoHit = false;
            g.LastAimBearing = nextBearing;
            g.LastAimRange = nextRange;
            if (old < 1f && representative.FiringSpec.Gun.AimSalvoDelay > 0f)
                g.NextRangingSalvoAt = nextRanging;
        }
    }

    private int Fire(BattleShip ship, BattleGunState gun, BattleShip target, float distance)
    {
        var spec = gun.FiringSpec;
        float chance = 100f * HitChanceForFiring(ship, spec, target, distance, aimProgress: gun.AimProgress, lastAimDelta: gun.LastAimDelta);
        var (gx, gz) = ToWorld(ship, gun.Spec.X, gun.Spec.Z);
        var (tx, tz) = Angles.Forward(target.Heading);
        var (dx, dz) = Angles.Forward(Angles.Bearing(target.X - ship.X, target.Z - ship.Z));
        // The game solves the flight for an AP shell and keeps it when it then picks HE.
        var arc = _rules.Arc(spec.Gun, spec.Mark, ShellType.AP, distance) ?? BattleArc.Instant(distance);
        var armor = target.Spec.Armor;
        var shell = ship.ShellOrder switch
        {
            BattleShellOrder.Ap => ShellType.AP,
            BattleShellOrder.He => ShellType.HE,
            _ => arc.IsInstant ? ShellType.AP : _rules.ChooseShell(spec.Gun, spec.Mark, arc, armor.BeltInches * 25.4f, armor.DeckInches * 25.4f, dx),
        };
        float lead = MovingMps(target) * arc.FlightTime;
        int shots = Math.Min(gun.Spec.Barrels, gun.Ammo);
        for (int i = 0; i < shots; i++)
        {
            bool hit = _random.Chance(chance);
            if (arc.IsInstant && !hit) continue;
            float over = hit ? 0f : Miss(target.Spec.Beam * 1.5f, distance * 0.02f);
            float across = hit ? 0f : _random.Range(-1f, 1f) * (20f + distance * 0.006f);
            _shells.Add(new ShellInFlight
            {
                From = ship, Target = target, Gun = spec, Type = shell, Arc = arc, WillHit = hit, FiredAt = Time,
                StartX = gx, StartZ = gz,
                EndX = target.X + tx * lead + dx * over + dz * across,
                EndZ = target.Z + tz * lead + dz * over - dx * across,
            });
            MaybeReveal(ship);
        }
        _lastShot = _tick;
        gun.Ammo -= shots;
        gun.ReloadLeft = gun.ReloadInterval * _rules.CrewStationReload(ship, spec.IsMain ? "crew_main_guns_penalty_reload" : "crew_sec_guns_penalty_reload",
            spec.IsMain ? CrewStation.MainGuns : CrewStation.SecondaryGuns);
        _events.Add(new BattleEvent(BattleEventKind.GunFired, Time, ship, gx, 8f, gz) { Index = gun.Index, CaliberInch = spec.Gun.CaliberInch, Shots = shots });
        return shots;
    }

    /// <summary>
    /// Each shell a hidden ship fires may give its position away: for 15 s, up to twice that for the heaviest ships,
    /// varied by a fifth either way. A ship already in sight is unaffected.
    /// </summary>
    private void MaybeReveal(BattleShip ship)
    {
        float chance = _rules.RevealChancePercent;
        if (ship.Spotted || !(chance > 0f) || !_random.Chance(chance)) return;
        float weight = 1f + Math.Clamp(ship.Spec.Tonnage / 150000f, 0f, 1f);
        ship.RevealedUntil = Time + _random.Range(0.8f, 1.2f) * weight * 15f;
        ship.Spotted = true;
    }

    /// <summary>A shell that misses lands at least <paramref name="clear"/> metres short or over.</summary>
    private float Miss(float clear, float spread)
    {
        float side = _random.NextFloat() < 0.5f ? -1f : 1f;
        return side * (clear + _random.NextFloat() * spread);
    }

    /// <summary>The chance, 0 to 1, that one shell hits for this gun setup.</summary>
    public float HitChance(BattleShip ship, BattleGunSpec gun, BattleShip target, float distance)
    {
        var (aimProgress, lastDelta) = FindAimState(ship, gun);
        return HitChanceForFiring(ship, _rules.TuneBarrel(gun), target, distance, aimProgress: aimProgress, lastAimDelta: lastDelta);
    }

    /// <summary>
    /// Why <see cref="HitChance"/> comes out as it does: the base chance at this range, then each multiplier that is not 1,
    /// in the order they apply. Their product, capped to 0 to 1, is the hit chance.
    /// </summary>
    public IReadOnlyList<HitChanceFactor> HitChanceBreakdown(BattleShip ship, BattleGunSpec gun, BattleShip target, float distance)
    {
        var factors = new List<HitChanceFactor>();
        var (aimProgress, lastDelta) = FindAimState(ship, gun);
        HitChanceForFiring(ship, _rules.TuneBarrel(gun), target, distance, factors, aimProgress, lastDelta);
        return factors;
    }

    private static (float AimProgress, float LastAimDelta) FindAimState(BattleShip ship, BattleGunSpec gun)
    {
        foreach (var state in ship.Guns)
            if (ReferenceEquals(state.Spec, gun) || ReferenceEquals(state.FiringSpec, gun))
                return (state.AimProgress, state.LastAimDelta);
        foreach (var state in ship.Guns)
            if (!state.IsDestroyed && SameAimGroup(state.Spec, gun))
                return (state.AimProgress, state.LastAimDelta);
        return (ship.AimProgress, 0f);
    }

    private float HitChanceForFiring(BattleShip ship, BattleGunSpec gun, BattleShip target, float distance,
        List<HitChanceFactor>? factors = null, float aimProgress = 0f, float lastAimDelta = 0f)
    {
        float chance = _rules.BaseHitChance(gun.Gun, gun.Mark, distance);
        factors?.Add(new HitChanceFactor(HitChanceFactor.BaseLabel, chance));
        if (chance <= 0f) return 0f;
        // Each step multiplies by one already-computed value, so recording the steps cannot change the result.
        void Apply(string label, float multiplier)
        {
            chance *= multiplier;
            if (factors is not null && multiplier != 1f) factors.Add(new HitChanceFactor(label, multiplier));
        }
        float InverseLerp(float a, float b, float v) => a == b ? 0f : Math.Clamp((v - a) / (b - a), 0f, 1f);
        Apply("Gun, ship, crew training and target size",
            gun.Gun.Mark(gun.Mark).Accuracy * gun.TurretAccuracy * ship.Spec.Accuracy * ship.Spec.TechnologyAccuracy *
            ship.Spec.CrewTraining * BattleRules.TargetSizeFactor(target.Spec.Tonnage));
        // Long-range fire-control technology/tower factor (Ship.HitChance 0x1F5D770):
        // (((accuracy_long_tech - 1) + (accuracy_long_tower - 1)) * InverseLerp(long_range_start, long_range_end, distance) + 1).
        float longRangeT = InverseLerp(_rules.Param("long_range_start", 0f), _rules.Param("long_range_end", 1f), distance);
        float longRange = MathF.Max(0f,
            1f + ((ship.Spec.LongRangeTech - 1f) + (ship.Spec.AccuracyLong - 1f)) * longRangeT);
        Apply("Long-range fire control", longRange * _rules.CrewAccuracy(ship, gun.IsMain));
        if (target.Spec.HitSize > 0f)
            Apply("Target's hit size", 1f + 0.2f * Math.Clamp(target.Spec.HitSize / 3f, 0f, 1f));
        // Aim multiplier (Ship.HitChance 1f5d770.asm:2800-3200).
        float confidence = Lerp(0f, _rules.Param("max_targeting_confidence", 0.5f), Math.Max(0f, lastAimDelta) * 0.01f);
        if (aimProgress < 1f)
        {
            float distFactor = Lerp(2f, 1f, distance / 2500f);
            float lowest = _rules.Param("accuracy_aim_lowest", 0.2f);
            Apply("Range finding", Remap(aimProgress, 0f, 1f, (1f + confidence) * distFactor * lowest, 1f));
        }
        else
        {
            float t = aimProgress * 1e-5f;
            float lockScale = Lerp(0.95f, 6.0f, t);
            float r = distance / 30000f;
            float dist1 = Lerp(15.0f, 0.025f, r);
            float dist2 = Lerp(1.0f, 0.02f, r);
            float smooth = _rules.Param("targeting_confidence_smoothen", 0.5f);
            float aimMult = Math.Clamp(lockScale * Positive(ship.Spec.Aim) * (1f + confidence * smooth) * dist1 * dist2 * 0.04f, 1.01f, 50.0f);
            Apply("Range found", aimMult);
        }
        float speed = target.SpeedMps;
        Apply("Target's high speed", 1f + _rules.Param("acc_speed_target_fast_mod", -0.3f)
            * InverseLerp(_rules.Param("acc_speed_target_fast_from", 15f), _rules.Param("acc_speed_target_fast_to", 35f), speed));
        Apply("Target's slow speed", 1f + _rules.Param("acc_speed_target_slow_mod", 0.3f)
            * (1f - InverseLerp(_rules.Param("acc_speed_target_slow_from", -0.1f), _rules.Param("acc_speed_target_slow_to", 10f), speed)));
        float turn = MathF.Max(0.01f, _rules.Param("rotation_speed_for_accuracy", 1f));
        Apply("Own turning", 1f + _rules.Param("acc_turning_self", -0.15f) * Math.Clamp(MathF.Abs(ship.TurnRate) / turn, 0f, 1f));
        Apply("Target's turning", 1f + _rules.Param("acc_turning_target", -0.15f) * Math.Clamp(MathF.Abs(target.TurnRate) / turn, 0f, 1f));
        Apply("Damage instability", 1f + _rules.Param("acc_instab_damage", -30f) / 100f * ship.StructureRatio);
        Apply("Flooding instability", 1f + _rules.Param("acc_instab_flooding", -30f) / 100f * ship.FloodingRatio);
        Apply("Conditions and crew", _environmentAccuracy);
        Apply("Cruise speed and engine vibrations", _rules.CruiseAccuracy(ship) * _rules.MachineryAccuracy(ship));
        float flagshipDistance = float.PositiveInfinity;
        foreach (var ally in _ships)
        {
            if (ally.Spec.IsFlagship && ally.Spec.Side == ship.Spec.Side && !ally.IsSunk)
                flagshipDistance = MathF.Min(flagshipDistance, Distance(ship, ally));
        }
        if (float.IsFinite(flagshipDistance))
            Apply("Flagship communications", MathF.Max(0f, _rules.FlagshipAccuracy(flagshipDistance, ship.Spec.FlagshipBonus)));
        if (ship.ConningTowerDamaged)
            Apply("Conning tower damaged", Math.Clamp(_rules.Param("conning_tower_damage_acc_loss", 1f), 0f, 1f));
        if (ship.FireControlDamaged)
            Apply("Fire control damaged", Math.Clamp(_rules.Param("fire_control_damage_acc_loss", 1f), 0f, 1f));
        if (ShootingThroughSmoke(ship)) Apply("Shooting through smoke", 1f + _rules.Param("smoke_accuracy_outgoing", 0f) / 100f);
        if (TargetBehindSmoke(ship, target)) Apply("Target behind smoke", 1f + _rules.Param("smoke_accuracy_incoming", 0f) / 100f);
        return Math.Clamp(chance, 0f, 1f);
    }

    private static (float X, float Z) ToWorld(BattleShip ship, float x, float z)
    {
        var (fx, fz) = Angles.Forward(ship.Heading);
        return (ship.X + fx * z + fz * x, ship.Z + fz * z - fx * x);
    }

    private void LandShells()
    {
        for (int i = 0; i < _shells.Count;)
        {
            var shell = _shells[i];
            if (shell.LandsAt > Time)
            {
                i++;
                continue;
            }
            _shells.RemoveAt(i);
            if (shell.WillHit && !shell.Target.IsSunk) Strike(shell);
            else _events.Add(new BattleEvent(BattleEventKind.Splash, Time, null, shell.EndX, 0f, shell.EndZ) { Source = shell.From, CaliberInch = shell.Gun.Gun.CaliberInch });
        }
    }

    /// <summary>Degrees between a path and the normal of the ship's side.</summary>
    private static float Obliquity(BattleShip ship, float pathBearing)
    {
        float across = MathF.Abs(MathF.Sin((pathBearing - ship.Heading) * MathF.PI / 180f));
        return MathF.Acos(Math.Clamp(across, 0f, 1f)) * 180f / MathF.PI;
    }

    /// <summary>3D angle between the falling shell vector and the target's side normal (Shell.ImpactForwardToAngleSideForward 1f0ef20).</summary>
    private static float ImpactAngle(BattleShip ship, float pathBearing, float descentDegrees)
    {
        float across = MathF.Abs(MathF.Sin((pathBearing - ship.Heading) * MathF.PI / 180f));
        float level = MathF.Cos(Math.Clamp(descentDegrees, 0f, 89f) * MathF.PI / 180f);
        return MathF.Acos(Math.Clamp(across * level, 0f, 1f)) * 180f / MathF.PI;
    }

    private void Strike(ShellInFlight shell)
    {
        var ship = shell.Target;
        var gun = shell.Gun.Gun;
        var armor = ship.Spec.Armor;
        float tonnage = ship.Spec.Tonnage, distance = shell.Arc.DistanceMeters, slope = BattleRules.ImpactSlope(shell.Arc.DescentDegrees);
        float pathBearing = Angles.Bearing(shell.EndX - shell.StartX, shell.EndZ - shell.StartZ);
        float oblique = shell.Arc.IsInstant ? 0f : Obliquity(ship, pathBearing);
        float impactAngle = shell.Arc.IsInstant ? 0f : ImpactAngle(ship, pathBearing, shell.Arc.DescentDegrees);
        bool side = _random.Chance(BattleRules.SideHitChance(slope, _rules.DeckHitRatio));

        var turret = PickTurret(ship);
        int row = turret is not null ? 3 : side ? (_random.NextFloat() < 0.55f ? 1 : 2) : 3;
        int zIndex = turret is not null ? ship.SectionAt(turret.Spec.Z, 3) % 10 : _random.Index(10);
        var section = ship.Sections[(row - 1) * 10 + zIndex];
        float plate = turret is null
            ? side ? (section.IsEnd ? armor.BeltExtendedInches : armor.BeltInches) : section.IsEnd ? armor.DeckExtendedInches : armor.DeckInches
            // Turret armour follows the gun's calibre, as the designer priced it; the firing role is separate.
            : TurretPlate(turret.Spec, armor, side);
        float sloped = turret is null
            ? BattleRules.SlopedArmor(plate * 25.4f, side, slope, oblique, section.Sloping, section.Damage)
            : BattleRules.SlopedArmor(plate * 25.4f, side, slope, oblique);

        float pen = _random.Skewed(_rules.Penetration(gun, shell.Gun.Mark, side, distance, shell.Type),
            _rules.Param("penetration_randomness", 0.1f), _rules.Param("penetration_skewing", 0f));
        var result = shell.Type == ShellType.AP && side && _random.Chance(_rules.RicochetChance(pen, sloped, oblique, turret is not null, ship.Spec.RicochetChance))
            ? HitResult.Ricochet
            : ClassifyGunHit(ship, section, side, turret is not null, shell.Type, pen, sloped, oblique);

        float raw = MathF.Max(0f, _random.Skewed(_rules.GunDamage(gun, shell.Type, ship.Spec.Type,
            shell.Gun.WeaponDamageBonus, ship.Spec.GunDamageReceived),
            _rules.Param("damage_randomness", 0.2f), _rules.Param("damage_skewing", 0f)));
        float damage = MathF.Max(0f, raw * BattleRules.HitScale(tonnage) * _rules.DamageFactor(result, shell.Type, impactAngle));
        float facing = Angles.Delta(Angles.Bearing(shell.StartX - ship.X, shell.StartZ - ship.Z) - ship.Heading);
        var (x, z) = ToWorld(ship, side ? MathF.CopySign(ship.Spec.Beam * 0.5f, facing) : 0f, section.CenterZ);
        _events.Add(new BattleEvent(BattleEventKind.Hit, Time, ship, x, section.Row == 1 ? 2f : section.Row == 2 ? 5f : 8f, z)
        {
            Source = shell.From, Result = result, Damage = damage, CaliberInch = gun.CaliberInch, Index = section.Index,
        });

        // Magazines lie low in the ship, so only turret and waterline hits reach them.
        if (result is HitResult.Penetration or HitResult.OverPenetration && (turret is not null || section.IsLower))
            damage += Detonate(ship, section, torpedo: false, raw);
        // The shooter is credited with everything the hit did, including what a struck turret takes.
        if (shell.From.Spec.Side != ship.Spec.Side) shell.From.DamageDealt += damage;
        if (shell.From.Target == ship)
        {
            foreach (var g in shell.From.Guns)
                if (!g.IsDestroyed && SameAimGroup(g.Spec, shell.Gun))
                    g.LastSalvoHit = true;
        }
        bool turretHit = turret is not null;
        if (turret is not null) damage = DamageGun(ship, turret, damage);
        else if (!section.IsLower && damage > 0f && result is (HitResult.Penetration or HitResult.OverPenetration))
        {
            // The outfitter identifies the two stations. A penetrating upper-hull hit in
            // that longitudinal section disables the exposed module for the rest of the battle.
            if (ship.Spec.ConningTowerZ is { } tower && ship.SectionAt(tower, section.Row) == section.Index)
                ship.ConningTowerDamaged = true;
            if (ship.Spec.FireControlZ is { } control && ship.SectionAt(control, section.Row) == section.Index)
                ship.FireControlDamaged = true;
        }
        DamageSections(ship, section.Index, damage);
        if (ship.Spec.TotalCrew > 0f)
        {
            // Gun/torpedo hits apply crew_damage_gun_torpedo_multiplier to leftover crew damage (1f39190.c).
            float crewDamage = turretHit ? damage * _rules.Param("crew_damage_gun_torpedo_multiplier", 1.5f) : damage;
            ship.LoseCrewAt(section.Index, _rules.CrewLoss(crewDamage, shell.Type == ShellType.HE, ship.CrewPercents, ship.Spec.TotalCrew, tonnage, _random.NextFloat()),
                _rules.CrewStationDamageMultiplier);
        }
        Ignite(ship, section, _rules.FireChance(result, shell.Type, damage, tonnage, ship.Spec.AntiFire, section.IsDeck));
        Flood(ship, section, _rules.FloodingChance(result, tonnage, section.Underwater, section.DamageRatio, ship.Spec.FloodingChance));
        DamageModule(ship, section, GunModuleChance(result));
    }

    internal HitResult ClassifyGunHit(BattleShip ship, BattleSection section, bool side, bool turretHit,
        ShellType shell, float penetrationMm, float outerMm, float obliquity)
    {
        var spec = ship.Spec;
        float sizeRatio = BattleRules.SizeRatio(spec.Tonnage);
        if (turretHit) return _rules.Classify(shell, penetrationMm, outerMm, obliquity, sizeRatio);

        bool inCitadel = !section.IsEnd && spec.CitadelMaxZ > spec.CitadelMinZ &&
            section.CenterZ >= spec.CitadelMinZ && section.CenterZ <= spec.CitadelMaxZ;
        var layers = inCitadel ? (side ? spec.Armor.InnerBelt : spec.Armor.InnerDeck) : default;

        // The thickest barbette under a gun in this section: casemates have none, and small calibres carry none.
        float barbetteCaliber = _rules.Param("w_armor_barbette_gun_caliber_threshold", 5f), barbette = 0f;
        foreach (var gun in ship.Guns)
        {
            if (gun.Spec.IsCasemate || gun.Spec.Gun.CaliberInch < barbetteCaliber || ship.SectionAt(gun.Spec.Z, section.Row) != section.Index) continue;
            barbette = MathF.Max(barbette, gun.Spec.BarbetteArmorInches ?? spec.Armor.BarbetteInches);
        }

        return _rules.ClassifyProtectedHit(shell, penetrationMm, outerMm, obliquity, sizeRatio, layers, barbette);
    }

    /// <summary>
    /// The plate a hit on a gun meets: the gun's own saved side or roof armour, otherwise the ship's main turret armour
    /// for main calibres or its secondary turret armour (half on the roof) for smaller ones.
    /// </summary>
    internal float TurretPlate(BattleGunSpec gun, ArmorScheme armor, bool side) =>
        (side ? gun.SideArmorInches : gun.TopArmorInches)
            ?? (gun.Gun.CaliberInch >= _rules.Param("w_small_gun_armor_threshold", 8f)
                ? (side ? armor.TurretInches : armor.TurretTopInches) : armor.SecondaryTurretInches * (side ? 1f : 0.5f));

    /// <summary>The gun this hit lands on, or null for the hull.</summary>
    private BattleGunState? PickTurret(BattleShip ship)
    {
        float total = ship.Guns.Sum(g => g.Spec.IsMain ? MainTurretShare : SecondaryShare);
        float roll = _random.NextFloat() * MathF.Max(1f, total / MaxTurretShare);
        foreach (var gun in ship.Guns)
        {
            roll -= gun.Spec.IsMain ? MainTurretShare : SecondaryShare;
            if (roll < 0f) return gun;
        }
        return null;
    }

    /// <summary>Returns the damage that passes through a wrecked gun into the hull.</summary>
    private float DamageGun(BattleShip ship, BattleGunState gun, float damage)
    {
        float total = gun.Damage + damage;
        gun.Damage = MathF.Min(gun.MaxHp, total);
        if (total >= gun.MaxHp) Wreck(ship, gun);
        return MathF.Max(0f, total - gun.MaxHp);
    }

    private void Wreck(BattleShip ship, BattleGunState gun)
    {
        if (gun.IsDestroyed) return;
        gun.IsDestroyed = true;
        gun.Damage = gun.MaxHp;
        var (x, z) = ToWorld(ship, gun.Spec.X, gun.Spec.Z);
        _events.Add(new BattleEvent(BattleEventKind.GunDestroyed, Time, ship, x, 8f, z) { Index = gun.Index });
    }

    /// <summary>The extra damage of a magazine explosion, or 0.</summary>
    private float Detonate(BattleShip ship, BattleSection section, bool torpedo, float damage)
    {
        // The biggest gun above or below the section hit decides.
        var gun = ship.Guns.Where(g => g.Ammo > 0 && ship.SectionAt(g.Spec.Z, 1) % 10 == section.Index % 10)
            .OrderByDescending(g => g.Spec.Gun.CaliberInch).FirstOrDefault();
        if (gun is null || !_random.Chance(_rules.MagazineHitChance(gun.Spec.Gun.CaliberInch))) return 0f;
        float share = (float)ship.Guns.Sum(g => g.Ammo) / Math.Max(1, ship.Guns.Sum(g => g.FullAmmo));
        if (!_random.Chance(_rules.DetonationChance(share, torpedo, damage))) return 0f;
        float extra = _rules.AmmoDetonationDamage(gun.Spec.Gun, ship.Spec.Tonnage, ship.Spec.Survivability);
        var (x, z) = ToWorld(ship, gun.Spec.X, gun.Spec.Z);
        _events.Add(new BattleEvent(BattleEventKind.Detonation, Time, ship, x, 8f, z) { Damage = extra, CaliberInch = gun.Spec.Gun.CaliberInch, Index = section.Index });
        gun.Ammo = 0;
        Wreck(ship, gun);
        // The blast reaches the module low in the magazine's part of the hull.
        DamageModule(ship, ship.Sections[section.Index % 10], _rules.Param("module_damage_chance_ammo_detonation", 80f));
        return extra;
    }

    /// <summary>Damages a section; what it cannot take spreads to the nearest others.</summary>
    public void DamageShip(BattleShip ship, int sectionIndex, float damage)
    {
        if (!_ships.Contains(ship)) throw new ArgumentException("The ship is not in this battle.", nameof(ship));
        DamageSections(ship, sectionIndex, damage);
    }

    private void DamageSections(BattleShip ship, int index, float damage)
    {
        if (damage <= 0f) return;
        var visited = new HashSet<int>();
        var section = ship.Sections[index];
        while (true)
        {
            bool full = section.Damage >= section.MaxHp;
            damage = section.AddDamage(damage) * (full ? _rules.Param("destroyed_section_damage_penalty", 0.25f) : _rules.Param("damage_section_spread_mod", 1f));
            visited.Add(section.Index);
            if (damage <= 0f) return;
            // On to the nearest section that can still take damage, at random among equals.
            var open = ship.Sections.Where(s => !visited.Contains(s.Index) && s.Damage < s.MaxHp).ToList();
            if (open.Count == 0) return;
            int nearest = open.Min(s => GridDistanceSquared(s, section));
            open.RemoveAll(s => GridDistanceSquared(s, section) > nearest);
            section = open.Count == 1 ? open[0] : open[_random.Index(open.Count)];
        }
    }

    private static int GridDistanceSquared(BattleSection a, BattleSection b)
    {
        int along = a.Index % 10 - b.Index % 10, up = a.Row - b.Row;
        return along * along + up * up;
    }

    private void Ignite(BattleShip ship, BattleSection section, float chance)
    {
        if (section.OnFire || chance <= 0f || !_random.Chance(chance)) return;
        section.OnFire = true;
        section.FireStart = Time;
        AddSectionEvent(BattleEventKind.FireStarted, ship, section);
    }

    private void Flood(BattleShip ship, BattleSection section, float chance)
    {
        if (section.Flooding || chance <= 0f || !_random.Chance(chance)) return;
        section.Flooding = true;
        section.FloodStart = Time;
        AddSectionEvent(BattleEventKind.FloodingStarted, ship, section);
    }

    private void AddSectionEvent(BattleEventKind kind, BattleShip ship, BattleSection section)
    {
        var (x, z) = ToWorld(ship, 0f, section.CenterZ);
        _events.Add(new BattleEvent(kind, Time, ship, x, section.Row == 1 ? 2f : section.Row == 2 ? 5f : 8f, z) { Index = section.Index });
    }

    private void WorkTorpedoTubes(BattleShip ship)
    {
        foreach (var tube in ship.Torpedoes)
        {
            tube.ReloadLeft = MathF.Max(0f, tube.ReloadLeft - TickSeconds);
            if (ship.HoldTorpedoes || tube.Ammo <= 0 || tube.ReloadLeft > 0f || ship.Target is not { } target) continue;
            float speed = _rules.Param("speed_torpedo_mod", 1f) * _rules.MovingSpeed(tube.Spec.SpeedKnots * Angles.KnotsToMps);
            if (speed <= 0f || Distance(ship, target) > tube.Spec.RangeMeters) continue;
            var (x, z) = ToWorld(ship, tube.Spec.X, tube.Spec.Z);
            var (vx, vz) = Angles.Forward(target.Heading);
            float targetSpeed = MovingMps(target);
            if (TorpedoRunTime(target.X - x, target.Z - z, vx * targetSpeed, vz * targetSpeed, speed) is not { } time) continue;
            if (time > tube.Spec.RangeMeters / speed * 1.3f) continue;
            float bearing = Angles.Bearing(target.X + vx * targetSpeed * time - x, target.Z + vz * targetSpeed * time - z);
            float relative = Angles.Delta(bearing - ship.Heading);
            bool Bears(float rest) => MathF.Abs(Angles.Delta(relative - rest)) <= tube.Spec.ArcHalfAngle;
            if (!Bears(tube.Spec.RestBearing) && !(tube.Spec.BothSides && Bears(-tube.Spec.RestBearing))) continue;
            int shots = Math.Min(tube.Spec.Tubes, tube.Ammo);
            for (int i = 0; i < shots; i++) Launch(ship, tube.Spec, x, z, bearing, shots == 1 ? 0f : 2f * i / (shots - 1) - 1f, speed);
            _lastShot = _tick;
            tube.Ammo -= shots;
            tube.ReloadLeft = _rules.Param("torpedo_reload", 120f) * _rules.CrewStationReload(ship, "crew_torpedoes_penalty_reload", CrewStation.Torpedoes);
            _events.Add(new BattleEvent(BattleEventKind.TorpedoLaunched, Time, ship, x, 2f, z));
        }
    }

    /// <summary>Seconds a torpedo needs to meet a target that keeps its course, or null when it cannot.</summary>
    internal static float? TorpedoRunTime(float dx, float dz, float targetVx, float targetVz, float speed)
    {
        // The law of sines in the triangle of launcher, target and meeting point.
        float distance = MathF.Sqrt(dx * dx + dz * dz), targetSpeed = MathF.Sqrt(targetVx * targetVx + targetVz * targetVz);
        if (distance <= 0f) return 0f;
        float cos = targetSpeed <= 0f ? 0f : -(dx * targetVx + dz * targetVz) / (distance * targetSpeed);
        float atTarget = MathF.Acos(Math.Clamp(cos, -0.9999f, 0.9999f));
        float atLauncher = MathF.Asin(targetSpeed / speed * MathF.Sin(atTarget));
        if (float.IsNaN(atLauncher)) return null;
        float time = distance / speed * MathF.Sin(atTarget) / MathF.Sin(atTarget + atLauncher);
        return time >= 0f && float.IsFinite(time) ? time : null;
    }

    /// <param name="across">Where the tube sits in its mount, -1 (left) to 1 (right).</param>
    private void Launch(BattleShip ship, TorpedoTubeSpec tube, float x, float z, float bearing, float across, float speed)
    {
        var (fx, fz) = Angles.Forward(bearing);
        // The outer tubes point about three degrees outwards, plus a small random error inside a circle.
        float fan = 0.05f * across, length = MathF.Sqrt(1f + fan * fan);
        float error = _rules.Param("torpedo_inaccuracy", 0.01f) / tube.AccuracyMod * MathF.Sqrt(_random.NextFloat()), errorAngle = _random.Range(0f, 2f * MathF.PI);
        float dx = (fx + fz * fan) / length + error * MathF.Cos(errorAngle), dz = (fz - fx * fan) / length + error * MathF.Sin(errorAngle);
        float heading = Angles.Wrap360(Angles.Bearing(dx, dz));
        _torpedoes.Add(new TorpedoInWater
        {
            From = ship, Tube = tube, SpeedMps = speed, LaunchedAt = Time, Heading = heading, TargetHeading = heading,
            X = x + fz * 3f * across, Z = z - fx * 3f * across,
            TimeLeft = tube.RangeMeters / speed * (1f + _random.Range(-0.02f, 0.02f)) * 1.25f + 60f,
        });
    }

    internal void PlaceTorpedo(TorpedoInWater torpedo) => _torpedoes.Add(torpedo);

    private void RunTorpedoes()
    {
        for (int i = 0; i < _torpedoes.Count;)
        {
            if (RunTorpedo(_torpedoes[i])) i++;
            else _torpedoes.RemoveAt(i);
        }
    }

    /// <summary>Returns false once the torpedo is gone.</summary>
    private bool RunTorpedo(TorpedoInWater torpedo)
    {
        // Faults are rolled at launch and then at fixed intervals.
        int age = (int)MathF.Round((Time - torpedo.LaunchedAt) / TickSeconds);
        var (fx, fz) = Angles.Forward(torpedo.Heading);
        float step = torpedo.SpeedMps * TickSeconds;
        torpedo.X += fx * step;
        torpedo.Z += fz * step;
        // The game interpolates between the two rotations by a third per second; this is that turn, independent of the step.
        float turn = Angles.Delta(torpedo.TargetHeading - torpedo.Heading) * MathF.PI / 180f;
        float left = 4f * MathF.Atan(MathF.Tan(turn / 4f) * MathF.Exp(-TickSeconds / 3f));
        torpedo.Heading = Angles.Wrap360(torpedo.TargetHeading - left * 180f / MathF.PI);
        torpedo.TimeLeft -= TickSeconds;
        if (torpedo.TimeLeft <= 0f) return false;
        var victim = _ships.FirstOrDefault(s => !s.IsSunk && s.Spec.Side != torpedo.From.Spec.Side && Touches(s, torpedo.X, torpedo.Z, step * 0.5f));
        if (victim is not null)
        {
            // It arms itself after two seconds; until then it breaks up harmlessly.
            if (age * TickSeconds >= 2f) StrikeTorpedo(victim, torpedo);
            return false;
        }
        if (age % TicksPerPrematureRoll == 0 && _random.Chance(_rules.TorpedoPrematureChance * torpedo.Tube.DudMod))
        {
            _events.Add(new BattleEvent(BattleEventKind.TorpedoPremature, Time, null, torpedo.X, 0f, torpedo.Z) { Source = torpedo.From });
            return false;
        }
        if (age % TicksPerDeviationRoll == 0)
        {
            float chance = _rules.TorpedoDeviationChance * torpedo.Tube.DudMod;
            if (_random.Chance(chance)) torpedo.TargetHeading = Angles.Wrap360(torpedo.Heading + _random.Range(-15f, 15f));
            if (_random.Chance(chance * 0.02f)) torpedo.TargetHeading = Angles.Wrap360(torpedo.Heading + _random.Range(-90f, 90f));
        }
        return true;
    }

    private static bool Touches(BattleShip ship, float x, float z, float margin)
    {
        var (fx, fz) = Angles.Forward(ship.Heading);
        float dx = x - ship.X, dz = z - ship.Z;
        return MathF.Abs(dx * fx + dz * fz) <= ship.Spec.Length * 0.5f && MathF.Abs(dx * fz - dz * fx) <= ship.Spec.Beam * 0.5f + margin;
    }

    private void StrikeTorpedo(BattleShip ship, TorpedoInWater torpedo)
    {
        float angle = Obliquity(ship, torpedo.Heading);
        if (!_random.Chance(_rules.TorpedoExplodeChance(angle, torpedo.Tube.DudMod)))
        {
            _events.Add(new BattleEvent(BattleEventKind.TorpedoDud, Time, ship, torpedo.X, 0f, torpedo.Z) { Source = torpedo.From, Result = HitResult.TorpedoDud });
            return;
        }
        var (fx, fz) = Angles.Forward(ship.Heading);
        var section = ship.Sections[ship.SectionAt((torpedo.X - ship.X) * fx + (torpedo.Z - ship.Z) * fz, 1)];
        float tonnage = ship.Spec.Tonnage;
        float raw = MathF.Max(0f, _random.Skewed(_rules.TorpedoDamage(tonnage, ship.Spec.Type) * torpedo.Tube.DamageMod,
            _rules.Param("damage_randomness_torpedo", 0.2f), _rules.Param("damage_skewing_torpedo", 0f)));
        float damage = raw * BattleRules.HitScale(tonnage) * BattleRules.TorpedoArmorFactor(angle);
        _events.Add(new BattleEvent(BattleEventKind.TorpedoHit, Time, ship, torpedo.X, 0f, torpedo.Z)
        {
            Source = torpedo.From, Result = HitResult.Torpedo, Damage = damage, Index = section.Index,
        });
        damage += Detonate(ship, section, torpedo: true, raw);
        DamageSections(ship, section.Index, damage);
        if (torpedo.From.Spec.Side != ship.Spec.Side) torpedo.From.DamageDealt += damage;
        Ignite(ship, section, _rules.FireChance(HitResult.Torpedo, ShellType.HE, damage, tonnage, ship.Spec.AntiFire));
        Flood(ship, section, _rules.FloodingChance(HitResult.Torpedo, tonnage, section.Underwater, section.DamageRatio, ship.Spec.FloodingChance));
        DamageModule(ship, section, _rules.Param("module_damage_chance_torpedo", 50f));
    }

    /// <summary>
    /// A crew's damage-control skill scales the ship's damage-control stat total, so each effect that stat drives
    /// (pumps, fire fighting, module repair) takes the factor of the scaled total in place of the one it had. A spec
    /// that already carries a skill (a ship from an earlier battle) is rescaled from that skill, not compounded.
    /// </summary>
    internal static BattleShipSpec WithDamageControl(BattleShipSpec spec, float skill)
    {
        if (!float.IsFinite(skill) || skill < 0f) skill = 1f;
        float applied = float.IsFinite(spec.DamageControlSkill) && spec.DamageControlSkill >= 0f ? spec.DamageControlSkill : 1f;
        if (skill == applied || spec.DamageControlEffects.Count == 0 || !float.IsFinite(spec.DamageControlTotal)) return spec;
        float pump = 1f, fireStop = 1f, repair = 1f;
        foreach (var effect in spec.DamageControlEffects)
        {
            float before = ShipStatTable.Factor(effect, spec.DamageControlTotal * applied);
            if (before <= 0f) continue;
            float ratio = ShipStatTable.Factor(effect, spec.DamageControlTotal * skill) / before;
            switch (effect.Effect)
            {
                case "pump": pump *= ratio; break;
                case "fire_stop": fireStop *= ratio; break;
                case "module_repair": repair *= ratio; break;
            }
        }
        return spec with
        {
            PumpMod = spec.PumpMod * pump, FireStopMod = spec.FireStopMod * fireStop, ModuleRepairMod = spec.ModuleRepairMod * repair,
            DamageControlSkill = skill,
        };
    }

    /// <summary>
    /// An undermanned control station scales the damage-control stat total down, by up to the control station's
    /// damage-control penalty, so the named effect takes the factor of the reduced total in place of the one it has.
    /// </summary>
    internal float StationDamageControl(BattleShip ship, string effect)
    {
        float scale = _rules.CrewStationFactor(ship, "crew_control_penalty_damage_control");
        var spec = ship.Spec;
        if (scale >= 1f || spec.DamageControlEffects.Count == 0 || !float.IsFinite(spec.DamageControlTotal)) return 1f;
        float total = spec.DamageControlTotal * (float.IsFinite(spec.DamageControlSkill) && spec.DamageControlSkill >= 0f ? spec.DamageControlSkill : 1f);
        float ratio = 1f;
        foreach (var e in spec.DamageControlEffects)
        {
            if (e.Effect != effect || ShipStatTable.Factor(e, total) is not (> 0f and var before)) continue;
            ratio *= ShipStatTable.Factor(e, total * scale) / before;
        }
        return float.IsFinite(ratio) && ratio >= 0f ? ratio : 1f;
    }

    internal void Upkeep(BattleShip ship)
    {
        float tonnage = ship.Spec.Tonnage, surv = ship.Spec.Survivability, structure = ship.StructureRatio;
        foreach (var section in ship.Sections)
        {
            if (section.OnFire) Burn(ship, section);
            if (section.Flooding) LetInWater(ship, section, structure);
            if (section.Water > 0f && section.Damage < section.MaxHp)
                section.Water = MathF.Max(0f, section.Water - _rules.PumpedWater(tonnage, surv) * Positive(ship.Spec.PumpMod) * StationDamageControl(ship, "pump"));
        }

        // Fire and water spread from the state above, all at once, so the order of the sections does not matter.
        var ignited = new List<BattleSection>();
        foreach (var section in ship.Sections)
        {
            if (section.OnFire && SpreadFire(ship, section, structure) is { } next) ignited.Add(next);
        }
        SpreadWater(ship, structure);
        foreach (var section in ignited) Ignite(ship, section, 101f);
    }

    private void Burn(BattleShip ship, BattleSection section)
    {
        float fireDamage = _rules.FireDamage(ship.Spec.Tonnage, ship.Spec.Survivability);
        section.AddDamage(fireDamage);
        if (ship.Spec.TotalCrew > 0f)
        {
            float raw = _rules.FireCrewRawDamage(fireDamage, ship.Spec.Tonnage, ship.StructureRatio, _random.Range(-1f, 1.75f));
            if (raw >= 0.01f)
                ship.LoseCrewAt(section.Index, _rules.CrewLoss(raw, false, ship.CrewPercents, ship.Spec.TotalCrew, ship.Spec.Tonnage, _random.NextFloat()),
                    _rules.CrewStationDamageMultiplier);
        }
        // Deep water puts a fire out at once.
        if (Time - section.FireStart >= _rules.Param("fire_min_dur", 15f) &&
            (section.Water >= _rules.Param("water_stop_fire", 80f) || Due(section.FireStart, 10f) &&
             _random.Chance(_rules.Param("fire_stop_chance", 10f) * Positive(ship.Spec.FireStopMod) * StationDamageControl(ship, "fire_stop"))))
            section.OnFire = false;
    }

    /// <summary>Returns the section the fire spreads to, if any.</summary>
    private BattleSection? SpreadFire(BattleShip ship, BattleSection section, float structure)
    {
        if (!Due(section.FireStart, 10f) || !_random.Chance(_rules.FireSpreadChance(ship.Spec.Survivability, structure))) return null;
        var others = ship.Sections.Where(s => !s.OnFire && s.Water < 100f &&
            Math.Abs(s.Row - section.Row) + Math.Abs(s.Index % 10 - section.Index % 10) == 1).ToList();
        return others.Count > 0 ? others[_random.Index(others.Count)] : null;
    }

    private void LetInWater(BattleShip ship, BattleSection section, float structure)
    {
        float surv = ship.Spec.Survivability;
        section.Water = MathF.Min(100f, section.Water + _rules.FloodingWater(ship.Spec.Tonnage, surv, structure));
        if (ship.Spec.TotalCrew > 0f)
        {
            float raw = _rules.FloodCrewRawDamage(section.Water, ship.Spec.Tonnage, _random.Range(-1f, 1.75f));
            if (raw >= 0.01f)
                ship.LoseCrewAt(section.Index, _rules.CrewLoss(raw, false, ship.CrewPercents, ship.Spec.TotalCrew, ship.Spec.Tonnage, _random.NextFloat()),
                    _rules.CrewStationDamageMultiplier);
        }
        if (Time - section.FloodStart >= _rules.Param("flooding_min_dur", 15f) && Due(section.FloodStart, 30f) &&
            _random.Chance(_rules.Param("flooding_stop_chance", 10f) + (0.5f + 0.5f * surv) * _rules.Param("surv_flooding_stop", 10f)))
            section.Flooding = false;
    }

    /// <summary>While the ship has any leak, every section with enough water runs over into neighbours that hold less.</summary>
    private void SpreadWater(BattleShip ship, float structure)
    {
        if (!ship.Sections.Any(s => s.Flooding)) return;
        float threshold = _rules.WaterSpreadThreshold(structure), water = _rules.WaterSpread(ship.Spec.Tonnage, ship.Spec.Survivability, structure);
        var gained = new float[10];
        for (int i = 0; i < gained.Length; i++)
        {
            float level = ship.Sections[i].Water;
            if (level < threshold) continue;
            if (i > 0 && ship.Sections[i - 1].Water < level) gained[i - 1] += water;
            if (i < 9 && ship.Sections[i + 1].Water < level) gained[i + 1] += water;
        }
        for (int i = 0; i < gained.Length; i++) ship.Sections[i].Water = MathF.Min(100f, ship.Sections[i].Water + gained[i]);
    }

    /// <summary>True once per <paramref name="period"/> seconds after <paramref name="start"/>, as seen from the upkeep.</summary>
    private bool Due(float start, float period)
    {
        float age = Time - start;
        return age >= period && MathF.Floor(age / period) > MathF.Floor((age - UpkeepSeconds) / period);
    }

    private void CheckSunk(BattleShip ship)
    {
        if (ship.IsSunk) return;
        if (!ship.Surrendered && ship.Spec.TotalCrew > 0f && ship.CrewPercents <= _rules.SurrenderThreshold)
            ship.Surrendered = true;
        string? reason = ship.Surrendered ? "surrender"
            : ship.StructureRatio >= 0.9999f ? "structure"
            : ship.FloodingRatio >= 0.9999f ? "flooding"
            : ship.FireRatio >= 0.9999f ? "fire"
            : null;
        if (reason is null) return;
        ship.SinkReason = reason;
        ship.EvadeTo = null;
        ship.SunkAt = Time;
        ship.SpeedKnots = 0f;
        ship.TurnRate = 0f;
        ship.AngularVelocity = 0f;
        ship.Target = null;
        _events.Add(new BattleEvent(BattleEventKind.Sunk, Time, ship, ship.X, 0f, ship.Z));
    }

    private void CheckWinner()
    {
        var sides = _ships.GroupBy(s => s.Spec.Side).ToList();
        if (sides.Count < 2) return;
        var afloat = sides.Where(g => g.Any(s => !s.IsSunk)).ToList();
        if (afloat.Count == 0) Winner = -1;
        else if (afloat.Count == 1) Winner = afloat[0].Key;
        else if (_shells.Count == 0 && _torpedoes.Count == 0 &&
            (!_ships.Any(s => s.CanFight) || (_tick - Math.Max(0, _lastShot)) * TickSeconds >= (_lastShot < 0 ? FirstShotSeconds : StalemateSeconds)))
        {
            // Nobody can shoot any more, or nobody has for a while: the side with the least damage wins.
            var order = sides.Select(g => (Side: g.Key, Harm: g.Average(s => s.IsSunk ? 1f : MathF.Max(s.StructureRatio, s.FloodingRatio))))
                .OrderBy(x => x.Harm).ThenBy(x => x.Side).ToList();
            Winner = order[0].Harm == order[1].Harm ? -1 : order[0].Side;
        }
        if (Winner is null) return;
        _shells.Clear();
        _torpedoes.Clear();
    }

    /// <summary>
    /// A hash of everything that changes during a battle, for comparing replays. It leaves out the rules and the ships'
    /// specifications, so only compare battles that were set up with the same ones.
    /// </summary>
    public ulong Checksum()
    {
        ulong hash = 14695981039346656037UL;
        void Add(ulong v)
        {
            hash = (hash ^ v) * 1099511628211UL;
            hash ^= hash >> 29;
        }
        void AddFloat(float v) => Add((uint)BitConverter.SingleToInt32Bits(v));

        Add((ulong)_tick);
        Add((ulong)(_lastShot + 1));
        Add(_random.State);
        Add(AutoOrders ? 1UL : 0UL);
        Add((ulong)((PlayerSide ?? -1) + 1));
        Add((ulong)((Winner ?? -2) + 2));
        Add(_divisionRandom.State);
        // Hashed only when called, so replays recorded before general retreats keep their checksums.
        for (int side = 0; side < 2; side++) if (_generalRetreat[side]) Add(0x6E4E0UL + (ulong)side);
        if (_divisions.Any(d => d.Guards is not null || d.FollowTarget is not null)) Add(_guardRandom.State);
        foreach (var d in _divisions)
        {
            Add((ulong)d.Id);
            Add((ulong)d.Spread);
            // Hashed only off the default, so replays recorded before formations keep their checksums.
            if (d.Formation != DivisionFormation.Column) Add(0xF0UL + (ulong)d.Formation);
            // Divisions made by splitting also hash their type, which decides nothing for divisions formed at the start.
            if (d.Size == 0)
            {
                Add(0x5B117UL);
                foreach (char c in d.Type) Add(c);
            }
            if (d.Guards is { } guarded)
            {
                Add(0x6A0UL + (ulong)guarded.Id);
                Add((ulong)d.GuardSlot + (d.Scouting ? 0x10000UL : 0UL));
                AddFloat(d.GuardOffset.X);
                AddFloat(d.GuardOffset.Z);
                Add((ulong)((d.GuardTarget?.Id ?? -1) + 1));
                AddFloat(d.GuardTargetCheckAt);
            }
            if (d.AvoidTorpedoes) Add(0xA701DUL);
            if (d.Retreating) Add(0x2E7EA7UL);
            if (d.FollowTarget is { } followed)
            {
                Add(0xF011UL + (ulong)followed.Id);
                AddFloat(d.FollowAngle ?? float.NaN);
            }
            AddFloat(d.SmokeEndsAt);
            AddFloat(d.SmokeCooldownEndsAt);
            AddFloat(d.SmokeCooldownMod);
            foreach (var ship in d.Ships) Add((ulong)ship.Id);
            foreach (var layer in d.SmokeLayers) Add((ulong)layer.Id);
        }
        Add((ulong)_ships.Count);
        foreach (var s in _ships)
        {
            foreach (float v in new[] { s.X, s.Z, s.Heading, s.SpeedKnots, s.TurnRate, s.AngularVelocity, s.AimProgress, s.OrderedHeading, s.OrderedSpeedKnots }) AddFloat(v);
            Add((ulong)((s.Target?.Id ?? -1) + 1));
            Add(s.ManualHelm ? 1UL : 0UL);
            Add((s.HoldFire ? 1UL : 0UL) | (s.HoldTorpedoes ? 2UL : 0UL));
            // Hashed only off the defaults, so replays recorded before shell and fire orders keep their checksums.
            if (s.ShellOrder != BattleShellOrder.Auto) Add(0x5E11UL + (ulong)s.ShellOrder);
            if (s.ShootMode != BattleShootMode.Normal) Add(0xF12EUL + (ulong)s.ShootMode);
            // An order naming a ship from another battle is ignored, so it hashes as no order.
            Add((ulong)((s.OrderedTarget is { } ordered && _ships.Contains(ordered) ? ordered.Id : -1) + 1));
            Add(s.IsSunk ? 1UL : 0UL);
            Add(s.Spotted ? 1UL : 0UL);
            AddFloat(s.RevealedUntil);
            Add(s.ConningTowerDamaged ? 1UL : 0UL);
            Add(s.FireControlDamaged ? 1UL : 0UL);
            // Hashed only once damaged, so battles without module damage keep their checksums.
            if (s.RudderDamaged || s.EngineDamage > 0f)
            {
                Add(s.RudderDamaged ? 1UL : 0UL);
                foreach (bool engine in s.EngineRooms) Add(engine ? 1UL : 0UL);
            }
            AddFloat(s.Recoil);
            AddFloat(s.LastSpreadShotAt < 0f ? float.NaN : s.LastSpreadShotAt);
            AddFloat(s.Crew);
            foreach (var station in Enum.GetValues<CrewStation>()) AddFloat(s.StationCrewAboard(station));
            // Hashed only while set, so battles without torpedoes keep their checksums.
            if (s.EvadeTo is { } evade)
            {
                Add(0xE7ADEUL);
                AddFloat(evade.X);
                AddFloat(evade.Z);
            }
            foreach (var x in s.Sections)
            {
                AddFloat(x.Damage);
                AddFloat(x.Water);
                AddFloat(x.FireStart);
                AddFloat(x.FloodStart);
                Add((x.OnFire ? 1UL : 0UL) | (x.Flooding ? 2UL : 0UL));
            }
            foreach (var g in s.Guns)
            {
                AddFloat(g.Bearing);
                AddFloat(g.ReloadLeft);
                AddFloat(g.Damage);
                Add((ulong)g.Ammo);
                AddFloat(g.AimProgress);
                AddFloat(g.LastAimDelta);
                Add(g.LastSalvoHit ? 1UL : 0UL);
                AddFloat(g.LastAimBearing ?? float.NaN);
                AddFloat(g.LastAimRange ?? float.NaN);
                AddFloat(g.NextRangingSalvoAt);
            }
            foreach (var t in s.Torpedoes)
            {
                AddFloat(t.ReloadLeft);
                Add((ulong)t.Ammo);
            }
        }
        Add((ulong)_shells.Count);
        foreach (var s in _shells)
        {
            Add((ulong)s.From.Id);
            Add((ulong)s.Target.Id);
            Add((ulong)s.Type);
            AddFloat(s.Gun.Gun.CaliberInch);
            AddFloat(s.Gun.Mark);
            AddFloat(s.Arc.DistanceMeters);
            AddFloat(s.StartX);
            AddFloat(s.StartZ);
            AddFloat(s.LandsAt);
            AddFloat(s.EndX);
            AddFloat(s.EndZ);
            Add(s.WillHit ? 1UL : 0UL);
        }
        Add((ulong)_torpedoes.Count);
        foreach (var t in _torpedoes)
        {
            Add((ulong)t.From.Id);
            AddFloat(t.SpeedMps);
            AddFloat(t.LaunchedAt);
            AddFloat(t.TimeLeft);
            AddFloat(t.TargetHeading);
            AddFloat(t.Tube.DamageMod);
            AddFloat(t.Tube.DudMod);
            AddFloat(t.X);
            AddFloat(t.Z);
            AddFloat(t.Heading);
        }
        return hash;
    }
}
