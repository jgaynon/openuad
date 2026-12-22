using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.ShipDesign;

namespace OpenUad.Core.Battle;

/// <param name="Z">Metres forward of amidships.</param>
/// <param name="RestBearing">Degrees clockwise from the bow.</param>
/// <param name="ArcHalfAngle">How far the gun trains to either side of its rest bearing.</param>
/// <summary>The four crew stations of a ship.</summary>
public enum CrewStation { Control, MainGuns, SecondaryGuns, Torpedoes }

/// <summary>A part that a crew station mans: its station, where it sits along the ship and the crew it needs.</summary>
public sealed record CrewStationPart(CrewStation Station, float Z, float Crew);

public sealed record BattleGunSpec(string Name, GunSpec Gun, int Mark, int Barrels, bool IsMain, float X, float Z, float RestBearing, float ArcHalfAngle)
{
    /// <summary>The gun part's <c>WeaponDamageBonus</c>: its shell and gun damage technology bonuses.</summary>
    public float WeaponDamageBonus { get; init; } = 1f;
    /// <summary>Technology multiplier for this gun's barrel count (<c>turret_b_accuracy</c>); 1 is neutral.</summary>
    public float TurretAccuracy { get; init; } = 1f;
    /// <summary>Actual seconds between shots when known; 0 uses 60 / fire rate.</summary>
    public float ReloadSeconds { get; init; }
    /// <summary>Barrel length relative to the standard model. Missing or invalid measurements use 1.</summary>
    public float BarrelLengthRatio { get; init; } = 1f;
    /// <summary>A casemate gun, which stands on no barbette.</summary>
    public bool IsCasemate { get; init; }
    /// <summary>This gun's own turret side, roof and barbette armour in inches; null uses the ship's turret armour.</summary>
    public float? SideArmorInches { get; init; }
    public float? TopArmorInches { get; init; }
    public float? BarbetteArmorInches { get; init; }
}

public sealed record TorpedoTubeSpec(string Name, float X, float Z, float RestBearing, float ArcHalfAngle, int Tubes, float SpeedKnots, float RangeMeters)
{
    /// <summary>Scales the torpedoes' damage, for bigger or newer warheads.</summary>
    public float DamageMod { get; init; } = 1f;
    /// <summary>Scales every chance of a fault. Better technology lowers it.</summary>
    public float DudMod { get; init; } = 1f;
    /// <summary>Divides the random error at launch.</summary>
    public float AccuracyMod { get; init; } = 1f;
    /// <summary>On the centreline: also covers the same arc on the other side.</summary>
    public bool BothSides { get; init; }
}

public sealed record BattleShipSpec(
    string Name,
    int Side,
    ShipTypeSpec Type,
    float Tonnage,
    float Length,
    float Beam,
    float MaxSpeedKnots,
    ArmorScheme Armor,
    float CitadelMinZ,
    float CitadelMaxZ,
    IReadOnlyList<BattleGunSpec> Guns)
{
    public IReadOnlyList<TorpedoTubeSpec> Torpedoes { get; init; } = Array.Empty<TorpedoTubeSpec>();
    /// <summary>Bulkheads, 0 to 1.</summary>
    public float Survivability { get; init; } = 0.5f;
    /// <summary>The ship's defensive <c>"gun_damage"</c> stat effect (Gun Damage Received): 1 is neutral.</summary>
    public float GunDamageReceived { get; init; } = 1f;
    /// <summary>The ship's <c>"ricochet_chance"</c> stat effect.</summary>
    public float RicochetChance { get; init; } = 1f;
    /// <summary>The ship's <c>"anti_fire"</c> stat effect.</summary>
    public float AntiFire { get; init; } = 1f;
    /// <summary>The ship's defensive <c>"flooding_chance"</c> stat effect.</summary>
    public float FloodingChance { get; init; } = 1f;
    /// <summary>How far away the ship can be seen, in metres, before weather. 0 (no data, as in older saves): always seen.</summary>
    public float VisibilityMeters { get; init; }
    /// <summary>How far beyond a target's own visibility the ship's lookouts and rangefinders see, in metres.</summary>
    public float SpottingMeters { get; init; }
    /// <summary>The ship's offensive <c>"accuracy"</c> stat effect multiplier (hull stability/tower).</summary>
    public float Accuracy { get; init; } = 1f;
    /// <summary>The technology <c>accuracy</c> multiplier (<c>Technologies</c> factor).</summary>
    public float TechnologyAccuracy { get; init; } = 1f;
    /// <summary>The ship's <c>"accuracy_long"</c> tower stat effect multiplier.</summary>
    public float AccuracyLong { get; init; } = 1f;
    /// <summary>The technology <c>accuracy_long</c> multiplier used by the long-range firing curve.</summary>
    public float LongRangeTech { get; init; } = 1f;
    /// <summary>The crew training accuracy multiplier (from the crew-training table).</summary>
    public float CrewTraining { get; init; } = 1f;
    /// <summary>The target's <c>"hit_size"</c> stat effect; 0 means neutral (1.0 in the size remap).</summary>
    public float HitSize { get; init; }
    /// <summary>The ship's <c>"aim"</c> stat effect multiplier on aiming progress.</summary>
    public float Aim { get; init; } = 1f;
    /// <summary>Total crew complement. 0 disables the crew/surrender model (OpenUAD does not compute crew from parts yet).</summary>
    public float TotalCrew { get; init; }
    /// <summary>The design's crew quarters: 0 cramped, 1 standard, 2 spacious. They set how much of the complement the stations need aboard.</summary>
    public int CrewQuarters { get; init; } = 1;
    /// <summary>
    /// The towers, funnels, guns (with their barbettes) and torpedoes the crew stations man. Empty: the crew is one pool.
    /// </summary>
    public IReadOnlyList<CrewStationPart> CrewStationParts { get; init; } = Array.Empty<CrewStationPart>();
    /// <summary>The hull's own crew, which the control station takes.</summary>
    public float HullCrew { get; init; }
    public bool IsFlagship { get; init; }
    public float FlagshipBonus { get; init; } = 1f;
    /// <summary>Technology's multiplier on how long this ship's smoke screen lasts.</summary>
    public float SmokeDurationMod { get; init; } = 1f;
    /// <summary>Technology's multiplier on how long the side waits after this ship's smoke screen before laying another.</summary>
    public float SmokeCooldownMod { get; init; } = 1f;
    /// <summary>Technology's <c>turning</c> "add" multiplier times the <c>rotation_speed</c> stat effect: scales the turn rate.</summary>
    public float TurningMod { get; init; } = 1f;
    /// <summary>Technology's <c>rudder_max</c> "add" multiplier: scales the rate the rudder asks for.</summary>
    public float RudderMod { get; init; } = 1f;
    /// <summary>Technology's <c>turning_change</c> "add" multiplier times the <c>rotation_speed_change</c> stat effect: how fast a turn builds.</summary>
    public float TurnChangeMod { get; init; } = 1f;
    /// <summary>Technology's <c>accel</c> "add" multiplier: scales how fast the ship gathers speed.</summary>
    public float AccelerationTech { get; init; } = 1f;
    /// <summary>The <c>acceleration</c> stat effect: scales acceleration, and again at low speed.</summary>
    public float AccelerationStat { get; init; } = 1f;
    /// <summary>The <c>acceleration_top</c> stat effect: scales acceleration from the middle of the speed range up.</summary>
    public float AccelerationTopStat { get; init; } = 1f;
    /// <summary>Technology's <c>decel</c> "add" multiplier times the <c>deceleration</c> stat effect: scales how fast the ship loses speed.</summary>
    public float DecelerationMod { get; init; } = 1f;
    /// <summary>Technology's <c>engine_d</c> "reduce" multiplier: scales the chance a hit knocks out an engine room.</summary>
    public float EngineHitMod { get; init; } = 1f;
    /// <summary>Technology's <c>engine_r</c> "reduce" multiplier: scales how much knocked-out engines slow the ship.</summary>
    public float EngineSlowdownMod { get; init; } = 1f;
    /// <summary>Technology's <c>module_repair</c> "add" multiplier times the <c>module_repair</c> stat effect: scales module repairs.</summary>
    public float ModuleRepairMod { get; init; } = 1f;
    /// <summary>Technology's <c>pump</c> "add" multiplier times the <c>pump</c> stat effect: scales how fast water is pumped out.</summary>
    public float PumpMod { get; init; } = 1f;
    /// <summary>Technology's <c>fire_stop</c> "add" multiplier times the <c>fire_stop</c> stat effect: scales the chance a fire goes out.</summary>
    public float FireStopMod { get; init; } = 1f;
    /// <summary>
    /// The ship's damage-control stat total (<c>fire_ex</c>) and the effects it drives. Crews scale this total by their
    /// damage-control skill, which rescales <see cref="PumpMod"/>, <see cref="FireStopMod"/> and <see cref="ModuleRepairMod"/>.
    /// </summary>
    public float DamageControlTotal { get; init; }
    /// <summary>The damage-control skill the mods above already include (1 for a design's own values).</summary>
    public float DamageControlSkill { get; init; } = 1f;
    /// <summary>The stat a crew's damage-control skill scales.</summary>
    public const string DamageControlStat = "fire_ex";
    public IReadOnlyList<ShipStatEffect> DamageControlEffects { get; init; } = Array.Empty<ShipStatEffect>();
    /// <summary>Technology's <c>module_repair_engine</c> "add" multiplier: scales engine repairs further.</summary>
    public float EngineRepairMod { get; init; } = 1f;
    /// <summary>The <c>structure_slowdown</c> stat effect: scales how much structure damage slows the ship.</summary>
    public float StructureSlowdownStat { get; init; } = 1f;
    /// <summary>The <c>flooding_slowdown</c> stat effect: scales how much flooding slows the ship.</summary>
    public float FloodingSlowdownStat { get; init; } = 1f;
    /// <summary>Cruising speed in knots. Zero (unknown) uses the simulation's standard fraction of top speed.</summary>
    public float CruiseSpeedKnots { get; init; }
    /// <summary>The mean of the AP and HE penetration technology bonuses, which scales the ship's estimated firepower.</summary>
    public float PenetrationTech { get; init; } = 1f;
    /// <summary>The ship's price, for estimating its fighting power. Zero (unknown) estimates it from its tonnage.</summary>
    public float Price { get; init; }
    /// <summary>Crew training, 0 to 100.</summary>
    public float CrewTrainingAmount { get; init; }
    /// <summary>The share of the complement aboard when the battle starts, 0 to 1.</summary>
    public float StartCrewShare { get; init; } = 1f;
    /// <summary>The crew training multiplier on gun reload time (above 1 is slower).</summary>
    public float CrewReload { get; init; } = 1f;
    /// <summary>
    /// The crew's multiplier on ranging progress: the whole training level times the blended aiming skill, plus one,
    /// so the least trained crews range at the base rate.
    /// </summary>
    public float CrewAiming { get; init; } = 1f;

    /// <summary>The mean thickness of the ship's armour zones, in millimetres.</summary>
    public float AverageArmorMm
    {
        get
        {
            var a = Armor;
            float[] zones =
            {
                a.BeltInches, a.BeltBowInches ?? a.BeltExtendedInches, a.BeltSternInches ?? a.BeltExtendedInches,
                a.DeckInches, a.DeckBowInches ?? a.DeckExtendedInches, a.DeckSternInches ?? a.DeckExtendedInches,
                a.ConningTowerInches, a.SuperstructureInches, a.TurretTopInches, a.TurretInches, a.BarbetteInches,
                a.InnerBelt.FirstInches, a.InnerBelt.SecondInches, a.InnerBelt.ThirdInches,
                a.InnerDeck.FirstInches, a.InnerDeck.SecondInches, a.InnerDeck.ThirdInches,
            };
            return zones.Select(z => float.IsFinite(z) ? MathF.Max(0f, z) : 0f).Average() * 25.4f;
        }
    }

    /// <summary>
    /// A ship's cruising speed: its top speed times its best <c>cruising_speed</c> technology percentage and its
    /// <c>cruise_speed_stat</c> stat effect, held between 0.3 and 0.9 of top speed.
    /// </summary>
    public static float CruiseKnots(float maxKnots, float cruisingTechPercent, float statEffect)
    {
        if (!(maxKnots > 0f) || !float.IsFinite(maxKnots)) return 0f;
        float cruise = maxKnots * 0.01f * cruisingTechPercent * statEffect;
        return Math.Clamp(float.IsFinite(cruise) ? cruise : 0f, 0.3f * maxKnots, 0.9f * maxKnots);
    }
    /// <summary>Longitudinal position in metres from amidships. Null means that the module has no hit location.</summary>
    public float? ConningTowerZ { get; init; }
    /// <inheritdoc cref="ConningTowerZ"/>
    public float? FireControlZ { get; init; }
    /// <summary>Where the engine rooms are centred, in metres along the hull; null keeps them in their default sections.</summary>
    public float? EngineRoomZ { get; init; }
}

/// <summary>One tenth of the hull's length in one of the hull's three rows: lower side, upper side or deck.</summary>
public sealed class BattleSection
{
    // All three rows of factors run from stern to bow and come from the game's section definitions.
    private static readonly float[] UnderwaterFactors = { 0.05f, 0.1f, 0.13f, 0.75f, 1f, 1f, 1f, 0.75f, 0.15f, 0.1f };
    private static readonly float[] LowerSloping = { 0.45f, 0.55f, 0.75f, 1f, 1f, 1f, 0.85f, 0.75f, 0.65f, 0.35f };
    private static readonly float[] UpperSloping = { 0.55f, 0.75f, 0.85f, 1f, 1f, 1f, 1f, 0.75f, 0.7f, 0.3f };
    private static readonly float[] DeckSloping = { 0.55f, 0.75f, 0.85f, 1f, 1f, 1f, 1f, 0.85f, 0.6f, 0.45f };

    internal BattleSection(int index, float centerZ, float maxHp)
    {
        Index = index;
        CenterZ = centerZ;
        MaxHp = maxHp;
    }

    /// <summary>0 to 9 lower side, 10 to 19 upper side, 20 to 29 deck; each row runs from stern to bow.</summary>
    public int Index { get; }
    public int Row => Index / 10 + 1;
    public bool IsLower => Row == 1;
    public bool IsUpper => Row == 2;
    public bool IsDeck => Row == 3;
    /// <summary>Outside the main belt and deck.</summary>
    public bool IsEnd => Index % 10 is < 2 or > 7;
    public float CenterZ { get; }
    public float MaxHp { get; }
    /// <summary>Scales the chance that a hit here lets in water.</summary>
    public float Underwater => IsLower ? UnderwaterFactors[Index] : 0f;
    internal float Sloping => Row switch { 1 => LowerSloping[Index], 2 => UpperSloping[Index - 10], _ => DeckSloping[Index - 20] };
    public float Damage { get; internal set; }
    public float DamageRatio => Damage / MaxHp;
    /// <summary>0 to 100.</summary>
    public float Water { get; internal set; }
    public bool OnFire { get; internal set; }
    public bool Flooding { get; internal set; }
    internal float FireStart { get; set; }
    internal float FloodStart { get; set; }

    /// <summary>Returns the damage that did not fit.</summary>
    public float AddDamage(float amount)
    {
        float total = Damage + MathF.Max(0f, amount);
        Damage = MathF.Min(total, MaxHp);
        return MathF.Max(0f, total - MaxHp);
    }
}

public sealed class BattleGunState
{
    internal BattleGunState(BattleGunSpec spec, int index, BattleRules rules, float crewReload = 1f)
    {
        Spec = spec;
        FiringSpec = rules.TuneBarrel(spec);
        float fireRate = FiringSpec.Gun.Mark(spec.Mark).FireRate;
        ReloadInterval = (spec.ReloadSeconds > 0f && float.IsFinite(spec.ReloadSeconds)
            ? spec.ReloadSeconds
            : 60f / fireRate) * crewReload;
        Index = index;
        Bearing = spec.RestBearing;
        Ammo = FullAmmo;
    }

    public BattleGunSpec Spec { get; }
    internal BattleGunSpec FiringSpec { get; }
    internal float ReloadInterval { get; }
    public int Index { get; }
    /// <summary>Where the gun points, in degrees clockwise from the bow.</summary>
    public float Bearing { get; internal set; }
    public float ReloadLeft { get; internal set; }
    /// <summary>Shells left for all barrels.</summary>
    public int Ammo { get; internal set; }
    internal int FullAmmo => Spec.Gun.Ammo * Spec.Barrels;
    public float Damage { get; internal set; }
    // The game's hit points for parts were not traced; this scale is OpenUAD's.
    public float MaxHp => 60f * Spec.Gun.CaliberInch;
    public bool IsDestroyed { get; internal set; }
    /// <summary>Per-group aim progress: 0 to 1 while ranging, 1 to 100,000 once target-locked.</summary>
    public float AimProgress { get; internal set; }
    internal float? LastAimBearing { get; set; }
    internal float? LastAimRange { get; set; }
    internal bool LastSalvoHit { get; set; }
    internal float LastAimDelta { get; set; }
    internal float NextRangingSalvoAt { get; set; }
}

public sealed class TorpedoTubeState
{
    internal TorpedoTubeState(TorpedoTubeSpec spec, int ammo) => (Spec, Ammo, FullAmmo) = (spec, ammo, ammo);

    internal int FullAmmo { get; }

    public TorpedoTubeSpec Spec { get; }
    public int Ammo { get; internal set; }
    public float ReloadLeft { get; internal set; }
}

public sealed partial class BattleShip
{
    private readonly float _structureLimit, _floodingLimit, _fireLimit;

    internal BattleShip(BattleRules rules, BattleShipSpec spec, float x, float z, float heading, float speedKnots)
    {
        if (!(spec.Length > 0f) || !(spec.Tonnage > 0f)) throw new ArgumentException($"'{spec.Name}' needs a positive length and tonnage.", nameof(spec));
        Spec = spec;
        (X, Z, Heading, SpeedKnots) = (x, z, Angles.Wrap360(heading), speedKnots);
        (OrderedHeading, OrderedSpeedKnots) = (Heading, speedKnots);
        // The engine rooms sit side by side around the engine room's centre, clear of the rudder's section.
        if (spec.EngineRoomZ is { } engineZ && float.IsFinite(engineZ) && float.IsFinite(spec.Length) && spec.Length > 0f)
        {
            int centre = Math.Clamp(SectionAt(engineZ, 1), BattleSimulation.RudderSection + 2, 8);
            EngineSections = new[] { centre - 1, centre, centre + 1 };
        }
        Sections = Enumerable.Range(0, 30).Select(i =>
        {
            float center = ((i % 10 + 0.5f) / 10f - 0.5f) * spec.Length;
            return new BattleSection(i, center, rules.SectionMaxHp(center, spec.CitadelMinZ, spec.CitadelMaxZ));
        }).ToArray();
        float crewReload = spec.CrewReload > 0f && float.IsFinite(spec.CrewReload) ? spec.CrewReload : 1f;
        Guns = spec.Guns.Select((g, i) => new BattleGunState(g, i, rules, crewReload)).ToArray();
        int loads = (int)rules.Param("torpedo_ammo", 3f);
        Torpedoes = spec.Torpedoes.Select(t => new TorpedoTubeState(t, t.Tubes * loads)).ToArray();
        TotalHp = Sections.Sum(s => s.MaxHp);
        _structureLimit = TotalHp * rules.Param("structure_sink", 40f) / 100f;
        _floodingLimit = 10f * rules.Param("flooding_sink", 80f);
        _fireLimit = Sections.Count * rules.Param("fire_sink", 80f) / 100f;
        Crew = spec.TotalCrew * (float.IsFinite(spec.StartCrewShare) ? Math.Clamp(spec.StartCrewShare, 0f, 1f) : 1f);
        StartCrew = Crew;
        if (StationShares(spec) is { } shares)
        {
            _stationShares = shares;
            _stationCrew = shares.Select(share => share * Crew).ToArray();
            _stationWeights = StationWeights(spec);
        }
    }

    public BattleShipSpec Spec { get; }
    public int Id { get; internal init; }
    /// <summary>The division the ship sails in.</summary>
    public BattleDivision Division { get; internal set; } = null!;
    public float X { get; internal set; }
    public float Z { get; internal set; }
    /// <summary>Degrees clockwise from +Z.</summary>
    public float Heading { get; internal set; }
    public float SpeedKnots { get; internal set; }
    /// <summary>Degrees per second, positive to starboard.</summary>
    public float TurnRate { get; internal set; }
    /// <summary>The rudder's angular velocity in degrees per second, before it is scaled by how fast the ship moves.</summary>
    internal float AngularVelocity { get; set; }
    public bool ConningTowerDamaged { get; set; }
    public bool FireControlDamaged { get; set; }
    /// <summary>Whether a hit has jammed the rudder: turns build five times slower until it is repaired.</summary>
    public bool RudderDamaged { get; set; }
    /// <summary>Which of the three engine rooms a hit has knocked out, stern first; each slows the ship until repaired.</summary>
    public IReadOnlyList<bool> EngineDamaged => EngineRooms;
    internal bool[] EngineRooms { get; } = new bool[3];
    /// <summary>The lowest-row sections holding the three engine rooms, stern first.</summary>
    internal int[] EngineSections { get; private set; } = BattleSimulation.DefaultEngineSections;
    /// <summary>The share of the engine rooms knocked out, 0 to 1.</summary>
    public float EngineDamage => EngineRooms.Count(d => d) / (float)EngineRooms.Length;
    /// <summary>Temporary fractional aiming penalty from recent salvos.</summary>
    public float Recoil { get; internal set; }
    /// <summary>Last time this ship passed its locked-fire <c>shoot_timer_spread</c> gate.</summary>
    internal float LastSpreadShotAt { get; set; } = float.NegativeInfinity;
    public float OrderedHeading { get; set; }
    public float OrderedSpeedKnots { get; set; }
    public BattleShip? Target { get; internal set; }
    /// <summary>The player steers this ship: automatic orders leave its course and speed alone.</summary>
    public bool ManualHelm { get; set; }
    /// <summary>An enemy the player told this ship to engage. It is kept while that ship is afloat.</summary>
    public BattleShip? OrderedTarget { get; set; }
    /// <summary>The player's shell choice for this ship: automatic, armour-piercing or high-explosive.</summary>
    public BattleShellOrder ShellOrder { get; set; } = BattleShellOrder.Auto;
    /// <summary>The player's fire discipline: off, conserve ammunition, normal or aggressive.</summary>
    public BattleShootMode ShootMode { get; set; } = BattleShootMode.Normal;
    /// <summary>Guns keep training on the target but do not fire.</summary>
    public bool HoldFire { get; set; }
    /// <summary>Torpedo tubes keep their torpedoes.</summary>
    public bool HoldTorpedoes { get; set; }
    /// <summary>Whether the other side has the ship in sight, rechecked every few seconds. Only spotted ships can be targeted.</summary>
    public bool Spotted { get; internal set; } = true;
    /// <summary>Battle time in seconds until which firing has given the ship's position away.</summary>
    public float RevealedUntil { get; internal set; }
    /// <summary>0 to 1: how well the guns have found the target's range (clamped max across active gun groups).</summary>
    public float AimProgress { get; internal set; }
    public IReadOnlyList<BattleSection> Sections { get; }
    public IReadOnlyList<BattleGunState> Guns { get; }
    public IReadOnlyList<TorpedoTubeState> Torpedoes { get; }
    public float TotalHp { get; }
    /// <summary>Current crew count; falls as hits kill crew.</summary>
    public float Crew { get; internal set; }
    /// <summary>0 to 1: the crew remaining, as the game's <c>CrewPercents</c>.</summary>
    public float CrewPercents => Spec.TotalCrew <= 0f ? 1f : Math.Clamp(Crew / Spec.TotalCrew, 0f, 1f);
    /// <summary>True once the crew fell to the surrender threshold.</summary>
    public bool Surrendered { get; internal set; }
    /// <summary>Removes <paramref name="amount"/> crewmen, clamped at 0.</summary>
    public void LoseCrew(float amount)
    {
        float before = Crew;
        Crew = MathF.Max(0f, Crew - amount);
        if (_stationCrew is not null && before > 0f)
            for (int i = 0; i < _stationCrew.Length; i++) _stationCrew[i] *= Crew / before;
    }

    // Each station's share of the complement, its men aboard and, per lengthwise section, how a hit there divides
    // among the stations; null when the ship's crew is one pool.
    private readonly float[]? _stationShares, _stationCrew;
    private readonly float[][]? _stationWeights;

    /// <summary>The men a station needs: its share of the complement, or the whole complement with one crew pool.</summary>
    public float StationCrewNeeded(CrewStation station) =>
        _stationShares is { } shares ? shares[(int)station] * Spec.TotalCrew : Spec.TotalCrew;

    /// <summary>The men aboard a station, or the whole crew with one crew pool.</summary>
    public float StationCrewAboard(CrewStation station) => _stationCrew is { } crew ? crew[(int)station] : Crew;

    /// <summary>
    /// Crew lost to a hit in a section: each station loses its weight in that section times the loss times its own
    /// damage multiplier. With one crew pool the whole loss comes off it.
    /// </summary>
    internal void LoseCrewAt(int section, float amount, Func<CrewStation, float> multiplier)
    {
        if (_stationCrew is null || _stationWeights is null)
        {
            LoseCrew(amount);
            return;
        }
        if (!(amount > 0f) || !float.IsFinite(amount)) return;
        var weights = _stationWeights[Math.Clamp(section, 0, 29) % 10];
        for (int i = 0; i < _stationCrew.Length; i++)
            if (weights[i] > 0f)
                _stationCrew[i] = MathF.Max(0f, _stationCrew[i] - weights[i] * amount * MathF.Max(0f, multiplier((CrewStation)i)));
        Crew = MathF.Max(0f, _stationCrew.Sum());
    }

    private static float[]? StationShares(BattleShipSpec spec)
    {
        if (!(spec.TotalCrew > 0f) || spec.CrewStationParts.Count == 0) return null;
        var crew = new float[4];
        if (float.IsFinite(spec.HullCrew) && spec.HullCrew > 0f) crew[0] += spec.HullCrew;
        foreach (var part in spec.CrewStationParts)
            if (float.IsFinite(part.Crew) && part.Crew > 0f && (int)part.Station is >= 0 and < 4) crew[(int)part.Station] += part.Crew;
        float total = crew.Sum();
        return total > 0f && float.IsFinite(total) ? crew.Select(c => c / total).ToArray() : null;
    }

    // Every lengthwise section counts the control station once, then each station part in it once; the counts are
    // normalised so a section's weights add up to one.
    private float[][] StationWeights(BattleShipSpec spec)
    {
        var weights = Enumerable.Range(0, 10).Select(_ => new float[] { 1f, 0f, 0f, 0f }).ToArray();
        foreach (var part in spec.CrewStationParts)
            if (float.IsFinite(part.Z) && (int)part.Station is >= 0 and < 4) weights[SectionAt(part.Z, 1)][(int)part.Station] += 1f;
        foreach (var column in weights)
        {
            float sum = column.Sum();
            for (int i = 0; i < column.Length; i++) column[i] /= sum;
        }
        return weights;
    }
    /// <summary>The crew aboard when the battle started.</summary>
    public float StartCrew { get; }
    /// <summary>The crew lost so far in this battle.</summary>
    public float CrewLost => MathF.Max(0f, StartCrew - Crew);
    /// <summary>The damage this ship's shells and torpedoes have done to enemy ships.</summary>
    public float DamageDealt { get; internal set; }
    public bool IsSunk => SinkReason is not null;
    /// <summary>Whether any section is burning.</summary>
    public bool OnFire => Sections.Any(s => s.OnFire);
    /// <summary>Whether any section is taking in water.</summary>
    public bool Flooding => Sections.Any(s => s.Flooding);
    public string? SinkReason { get; internal set; }
    /// <summary>
    /// Fuel burned so far, in full loads times kilometres of range: a ship with range R km has used 100 × this / (R + 1)
    /// percent of its fuel.
    /// </summary>
    public float FuelBurned { get; internal set; }
    /// <summary>Where the ship is turning to get clear of a torpedo heading its way; null when none threatens it.</summary>
    public (float X, float Z)? EvadeTo { get; internal set; }
    public float SunkAt { get; internal set; }

    // The ship is lost when any of these three reaches 1.
    public float StructureRatio => Ratio(Sections.Sum(s => s.Damage), _structureLimit);
    public float FloodingRatio => Ratio(Sections.Sum(s => s.Water), _floodingLimit);
    public float FireRatio => Ratio(Sections.Count(s => s.OnFire), _fireLimit);

    /// <summary>The farthest reach of any gun still working and loaded, in metres; 0 when none can fire.</summary>
    public float GunRangeMeters
    {
        get
        {
            float range = 0f;
            // Compared rather than MathF.Max, so a bad (NaN) range is skipped instead of poisoning the result.
            for (int i = 0; i < Guns.Count; i++)
            {
                var gun = Guns[i];
                if (gun.IsDestroyed || gun.Ammo <= 0) continue;
                float reach = gun.FiringSpec.Gun.Mark(gun.Spec.Mark).RangeMeters;
                if (reach > range) range = reach;
            }
            return range;
        }
    }

    /// <summary>The farthest run of any torpedo still aboard, in metres; 0 when none is left.</summary>
    public float TorpedoRangeMeters
    {
        get
        {
            float range = 0f;
            for (int i = 0; i < Torpedoes.Count; i++)
                if (Torpedoes[i].Ammo > 0 && Torpedoes[i].Spec.RangeMeters > range) range = Torpedoes[i].Spec.RangeMeters;
            return range;
        }
    }

    public bool CanFight => !IsSunk && (Guns.Any(g => !g.IsDestroyed && g.Ammo > 0) || Torpedoes.Any(t => t.Ammo > 0));

    internal float SpeedMps => SpeedKnots * Angles.KnotsToMps;

    /// <summary>
    /// Places the ship exactly, for capture replays and tests. The simulation still moves it normally
    /// afterwards, so call this every tick to follow a recorded track.
    /// </summary>
    public void SetPose(float x, float z, float heading)
    {
        (X, Z, Heading) = (x, z, Angles.Wrap360(heading));
    }

    /// <summary>The section at this longitudinal position in row 1 (lower side), 2 (upper side) or 3 (deck).</summary>
    internal int SectionAt(float z, int row) =>
        Math.Clamp((int)MathF.Floor((z / Spec.Length + 0.5f) * 10f), 0, 9) + (Math.Clamp(row, 1, 3) - 1) * 10;

    private static float Ratio(float value, float limit) => limit <= 0f ? 0f : Math.Clamp(value / limit, 0f, 1f);
}

internal static class Angles
{
    public const float KnotsToMps = 0.514444f;

    public static float Wrap360(float a) => a - 360f * MathF.Floor(a / 360f);

    /// <summary>Into -180 to 180.</summary>
    public static float Delta(float a) => Wrap360(a + 180f) - 180f;

    public static float Bearing(float dx, float dz) => MathF.Atan2(dx, dz) * 180f / MathF.PI;

    public static (float X, float Z) Forward(float heading)
    {
        float r = heading * MathF.PI / 180f;
        return (MathF.Sin(r), MathF.Cos(r));
    }

    public static float Approach(float value, float target, float step) =>
        value < target ? MathF.Min(target, value + step) : MathF.Max(target, value - step);
}

/// <summary>One step of a hit chance: the base chance at the range, or a multiplier applied to it.</summary>
public sealed record HitChanceFactor(string Label, float Multiplier)
{
    public const string BaseLabel = "Base";
    public bool IsBase => Label == BaseLabel;
}
