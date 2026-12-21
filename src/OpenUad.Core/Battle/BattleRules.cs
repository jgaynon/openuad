using System;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core.Battle;

public enum ShellType { AP, HE }

public enum HitResult { Blocked, Partial, Penetration, OverPenetration, Ricochet, Torpedo, TorpedoDud }

/// <summary>
/// Combat rules for the battle simulation. Armour is in millimetres and angles in degrees.
/// </summary>
public sealed class BattleRules
{
    private readonly ParamStore _p;

    public BattleRules(ParamStore parameters, PenetrationTable penetration)
    {
        _p = parameters;
        PenetrationTable = penetration;
    }

    public PenetrationTable PenetrationTable { get; }
    /// <summary>
    /// The crew training levels. When set, each ship's training amount sets its accuracy and gun reload multipliers;
    /// when empty, ships keep the multipliers in their specs.
    /// </summary>
    public IReadOnlyList<CrewTrainingLevel> CrewLevels { get; init; } = Array.Empty<CrewTrainingLevel>();
    internal string ParameterFingerprint => _p.ContentFingerprint();

    internal float Param(string key, float fallback) => _p.GetFloat(key, fallback);

    private (float Threshold, float Mult)[]? _speedCurve;

    // The speed curve: for each of speed_modifiers_total pairs in turn, the part of the speed above the pair's
    // threshold (knots) is multiplied by its multiplier. Ships and torpedoes move at the result; the ship's rated
    // speed stays its own. With no pairs set the curve changes nothing.
    private (float Threshold, float Mult)[] SpeedCurve => _speedCurve ??= Enumerable
        .Range(1, Math.Max(0, (int)Param("speed_modifiers_total", 1f)))
        .Select(n => (Threshold: Param($"speed_threshold_{n}", 0f) * Angles.KnotsToMps, Mult: Param($"speed_mult_{n}", 1f)))
        // A pair that would stop or reverse speeds (or is not a number) cannot be undone, so it is left out.
        .Where(pair => float.IsFinite(pair.Threshold) && float.IsFinite(pair.Mult) && pair.Mult > 0f)
        .ToArray();

    /// <summary>The speed, in m/s, that a ship rated at <paramref name="ratedMps"/> moves at in battle.</summary>
    internal float MovingSpeed(float ratedMps)
    {
        float speed = ratedMps;
        foreach (var (threshold, mult) in SpeedCurve)
            if (threshold <= speed) speed = (speed - threshold) * mult + threshold;
        return speed;
    }

    /// <summary>The rated speed, in m/s, of a ship moving at <paramref name="movingMps"/>: the curve walked backwards.</summary>
    internal float RatedSpeed(float movingMps)
    {
        float speed = movingMps;
        var curve = SpeedCurve;
        for (int i = curve.Length - 1; i >= 0; i--)
            if (curve[i].Threshold <= speed) speed = (speed - curve[i].Threshold) / curve[i].Mult + curve[i].Threshold;
        return speed;
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * Math.Clamp(t, 0f, 1f);
    private static float Sin(float degrees) => MathF.Sin(degrees * MathF.PI / 180f);
    private static float Cos(float degrees) => MathF.Cos(degrees * MathF.PI / 180f);

    /// <summary>
    /// Adjusts the firing data from the model's length ratio. Table adjustments are fractional changes
    /// relative to standard length (1). Adjustment saturates at twice standard length or as length approaches zero.
    /// </summary>
    internal BattleGunSpec TuneBarrel(BattleGunSpec spec)
    {
        float ratio = spec.BarrelLengthRatio;
        if (!float.IsFinite(ratio) || ratio <= 0f || ratio == 1f) return spec;
        float blend = Math.Clamp(MathF.Abs(ratio - 1f), 0f, 1f);
        string endpoint = ratio < 1f ? "min" : "max";
        float fireRate = Scale("gun_length_firerate");
        float velocity = Scale("gun_length_velocity");
        float range = Scale("gun_length_range");
        float penetration = Scale("gun_length_penetration");
        float accuracy = Scale("openuad_barrel_accuracy");
        float damage = Scale("openuad_barrel_damage");
        if (fireRate == 1f && velocity == 1f && range == 1f && penetration == 1f &&
            accuracy == 1f && damage == 1f)
            return spec;

        var marks = new GunMark[spec.Gun.Marks.Count];
        for (int i = 0; i < marks.Length; i++)
        {
            var mark = spec.Gun.Marks[i];
            marks[i] = mark with
            {
                FireRate = mark.FireRate * fireRate,
                MuzzleVelocity = mark.MuzzleVelocity * velocity,
                RangeMeters = mark.RangeMeters * range,
                Penetration = mark.Penetration * penetration,
                Accuracy = mark.Accuracy * accuracy,
            };
        }
        return spec with
        {
            // The shot carries the resolved spec. A caller reading it back must not apply length twice.
            BarrelLengthRatio = 1f,
            Gun = spec.Gun with { Marks = Array.AsReadOnly(marks), DamageMod = spec.Gun.DamageMod * damage },
        };

        float Scale(string key) => Math.Clamp(1f + Param(key + "_" + endpoint, 0f) * blend, 0.01f, 4f);
    }

    internal float FlagshipAccuracy(float distance, float bonus)
    {
        float near = MathF.Max(0f, Param("near_flagman_range", 0f));
        float far = MathF.Max(near, Param("far_flagman_range", near));
        if (distance <= near) return 1f + Param("near_flagman_acc", 0f) * bonus;
        if (distance >= far) return 1f + Param("far_flagman_acc", 0f);
        return 1f;
    }

    internal float CrewAccuracy(BattleShip ship, bool main) =>
        CrewStationFactor(ship, main ? "crew_main_guns_penalty_long_accuracy" : "crew_sec_guns_penalty_long_accuracy",
            main ? CrewStation.MainGuns : CrewStation.SecondaryGuns);

    /// <summary>How much more of a hit's crew loss a station takes than its share.</summary>
    internal float CrewStationDamageMultiplier(CrewStation station) => Param(station switch
    {
        CrewStation.MainGuns => "main_guns_crew_damage_multiplier",
        CrewStation.SecondaryGuns => "sec_guns_crew_damage_multiplier",
        CrewStation.Torpedoes => "torpedoes_crew_damage_multiplier",
        _ => "control_crew_damage_multiplier",
    }, 1f);

    /// <summary>
    /// The share of the complement a station needs aboard to work without penalty: the cramped-quarters threshold for
    /// cramped quarters, the spacious one for spacious, and halfway between for standard.
    /// </summary>
    internal float CrewStationThreshold(int quarters)
    {
        float cramped = Param("crew_quarters_min_threshold", 1f), spacious = Param("crew_quarters_max_threshold", 1f);
        return cramped + (spacious - cramped) * Math.Clamp(quarters, 0, 2) * 0.5f;
    }

    /// <summary>
    /// How well manned a ship's stations are, from 0 to 1: the whole men aboard over the men the stations need, and 1 when
    /// they have all they need. OpenUAD keeps one crew pool, so every station is as well manned as the ship.
    /// </summary>
    internal float CrewStationPenalty(BattleShip ship, CrewStation station = CrewStation.Control)
    {
        float need = CrewStationThreshold(ship.Spec.CrewQuarters) * ship.StationCrewNeeded(station);
        if (!(need > 0f) || !float.IsFinite(need)) return 1f;
        float aboard = MathF.Round(ship.StationCrewAboard(station));
        return aboard < need ? Math.Clamp(aboard / need, 0f, 1f) : 1f;
    }

    /// <summary>A multiplier that an undermanned station loses, up to the named penalty when it is empty.</summary>
    internal float CrewStationFactor(BattleShip ship, string penalty, CrewStation station = CrewStation.Control) =>
        CrewStationPenalty(ship, station) is var manned and < 1f ? 1f - (1f - manned) * Math.Clamp(Param(penalty, 0f), 0f, 1f) : 1f;

    /// <summary>How much longer an undermanned station takes to reload, up to the named penalty more when it is empty.</summary>
    internal float CrewStationReload(BattleShip ship, string penalty, CrewStation station) =>
        CrewStationPenalty(ship, station) is var manned and < 1f ? 1f + (1f - manned) * MathF.Max(0f, Param(penalty, 0f)) : 1f;

    internal float CruiseAccuracy(BattleShip ship)
    {
        float speed = ship.Spec.MaxSpeedKnots;
        if (speed <= 0f) return 1f;
        float cruise = ship.Spec.CruiseSpeedKnots > 0f && ship.Spec.CruiseSpeedKnots < speed
            ? ship.Spec.CruiseSpeedKnots : speed * 0.65f;
        float deviation = ship.SpeedKnots - cruise;
        float proximity = 1f - MathF.Abs(deviation) / (deviation < 0f ? cruise : speed - cruise);
        float from = Param("acc_speed_self_away", 0f), to = Param("acc_speed_self_close", 1f);
        float blend = to <= from ? 0f : Math.Clamp((proximity - from) / (to - from), 0f, 1f);
        return MathF.Max(0f, 1f + Param("acc_speed_self_mod", 0f) * blend);
    }

    internal float MachineryAccuracy(BattleShip ship)
    {
        float throttle = ship.Spec.MaxSpeedKnots <= 0f ? 0f : Math.Clamp(ship.SpeedKnots / ship.Spec.MaxSpeedKnots, 0f, 1f);
        float vibration = Math.Clamp(Param("engine_vibrations_base", 0f), 0f, 1f) * throttle * throttle;
        return (1f - vibration) * (1f - ship.Recoil);
    }

    internal float AdvanceRecoil(float current, int barrels, float seconds)
    {
        if (current == 0f && barrels == 0) return 0f;
        float decay = MathF.Max(0f, Param("gun_recoil_dissipating_speed", 1f));
        // An OpenUAD salvo adds a small penalty per barrel, independent of turret processing order.
        float added = MathF.Max(0f, Param("gun_recoil_factor", 0f)) * 0.01f * barrels;
        return Math.Clamp(current * MathF.Exp(-decay * seconds) + added,
            0f, Math.Clamp(Param("gun_recoil_maxfactor", 1f), 0f, 1f));
    }

    public static float SizeRatio(float tonnage) => (tonnage + 5000f) / 25000f;

    /// <summary>Multiplies the damage, fire and flooding of every hit on a ship of this size.</summary>
    public static float HitScale(float tonnage) => MathF.Pow(SizeRatio(tonnage), -0.6f);

    /// <summary>How much easier a bigger target is to hit.</summary>
    public static float TargetSizeFactor(float tonnage) => Lerp(0.125f, 2.25f, tonnage / 32500f) * Lerp(1f, 1.5f, tonnage / 200000f);

    /// <summary>
    /// Crew lost to a hit of <paramref name="damage"/> on a ship, in crewmen — the game's
    /// <c>ConvertCrewDamage</c>. A hit is capped at <c>crew_loss_max_percents</c> (65%) of the remaining
    /// crew, and scaled by the shell type, the ship's size and a random roll. The game then distributes
    /// this across four crew stations (control 1.1 / main 1.3 / secondary 1.2 / torpedo 11); OpenUAD uses
    /// a single crew pool and does not yet apply those per-station multipliers.
    /// </summary>
    public float CrewLoss(float damage, bool useHe, float crewPercents, float totalCrew, float tonnage, float random)
    {
        if (damage < 0.01f || totalCrew <= 0f) return 0f;
        float cp = Math.Clamp(crewPercents, 0f, 1f);
        float crewMult = useHe ? Param("he_crew_damage_multiplier", 7.5f) : Param("ap_crew_damage_multiplier", 5.75f);
        float cap = cp * cp * totalCrew * Param("crew_loss_max_percents", 0.65f);
        float scale = MathF.Pow(SizeRatio(tonnage), Param("crew_hit_shipsize_factor", 0.66f)) * crewMult * damage * random * cp;
        return MathF.Min(cap, scale) / Param("hp_per_crew", 12f);
    }

    /// <summary>The crew remaining below which the game surrenders the ship.</summary>
    public float SurrenderThreshold => Param("crew_percents_surrender_threshold", 0.2f);

    /// <summary>
    /// Raw damage equivalent for continuous fire crew loss on one upkeep tick (1fb20e0.asm:181fb26d1-181fb2782).
    /// Returns 0 when the random burst roll is non-positive.
    /// </summary>
    internal float FireCrewRawDamage(float fireDamage, float tonnage, float structureRatio, float burstRoll)
    {
        if (fireDamage <= 0f || burstRoll <= 0f) return 0f;
        float hpPerCrew = Param("hp_per_crew", 50f);
        float fireCrew = Param("crew_fire_damage", 20f);
        float sizePow = MathF.Pow(SizeRatio(tonnage), Param("crew_damage_section_shipsize_factor", 1.5f));
        float structScale = Lerp(0.0002f, 1.4f, structureRatio);
        return hpPerCrew * fireDamage * fireCrew * burstRoll * sizePow * structScale;
    }

    /// <summary>
    /// Raw damage equivalent for continuous flooding crew loss on one upkeep tick (1fb20e0.asm:181fb2a55-181fb2b4f).
    /// Returns 0 below <c>crew_damage_section_flood_threshold</c> or when the random burst roll is non-positive.
    /// </summary>
    internal float FloodCrewRawDamage(float sectionWater, float tonnage, float burstRoll)
    {
        if (burstRoll <= 0f || sectionWater <= Param("crew_damage_section_flood_threshold", 20f)) return 0f;
        float hpPerCrew = Param("hp_per_crew", 50f);
        float floodCrew = Param("section_total_flood_crew_damage", 10f);
        float sizePow = MathF.Pow(SizeRatio(tonnage), Param("crew_damage_section_shipsize_factor", 1.5f));
        return floodCrew * hpPerCrew * (sectionWater * 0.01f) * burstRoll * sizePow;
    }

    public float Penetration(GunSpec gun, int mark, bool sideHit, float distanceMeters, ShellType shell, float? impactVelocity = null)
    {
        float pen = PenetrationTable.Lookup(gun.CaliberInch, distanceMeters / 1000f, sideHit)
            * gun.Mark(mark).Penetration * Lerp(0.125f, 1.25f, gun.CaliberInch / 21f);
        if (shell == ShellType.HE) pen *= Param("he_penetration_mod", 0.2f);
        if (impactVelocity is { } v) pen *= Lerp(1f, 1.25f, MathF.Abs(v) / 1250f);
        return pen;
    }

    /// <summary>A shell's flight to a target at this distance, or null beyond the gun's reach.</summary>
    public BattleArc? Arc(GunSpec gun, int mark, ShellType shell, float distanceMeters)
    {
        const float Gravity = 9.81f, Pull = Gravity * 0.78f;
        var m = gun.Mark(mark);
        float weight = MathF.Max(0.01f, m.ShellWeightKg * (shell == ShellType.HE ? Param("he_base_weight_modifier", 0.9f) : Param("ap_base_weight_modifier", 1.25f)));
        float area = MathF.Max(0.0001f, gun.DragX * gun.CaliberInch * gun.CaliberInch / 100f), velocity = MathF.Max(1f, m.MuzzleVelocity);
        float energy = Param("shell_kinetic_energy_mod", 1.2f), air = Param("air_drag_coef", 1.2f);
        // The game tries again with half the drag before it gives up.
        foreach (float tune in stackalloc[] { 1f, 0.5f })
        {
            float ratio = weight * Pull / (tune * area);
            if (BattleArc.Solve(velocity, Pull / (ratio * 3f * air), energy * ratio, distanceMeters) is { } arc) return arc;
        }
        return null;
    }

    /// <summary>
    /// The game's automatic choice of shell: HE when AP would barely scratch the belt (or the deck, for plunging fire) or would
    /// go straight through it.
    /// </summary>
    /// <param name="ap">The flight of an AP shell.</param>
    /// <param name="eastWest">How far the shell flies along the world's X axis, 0 to 1. The game measures the angle of
    /// impact from that axis here, not from the target's side, so ships firing north or south use more AP.</param>
    public ShellType ChooseShell(GunSpec gun, int mark, BattleArc ap, float beltMm, float deckMm, float eastWest)
    {
        bool side = SideHitChance(ImpactSlope(ap.DescentDegrees), DeckHitRatio) >= 50f;
        float armor = side ? beltMm : deckMm;
        float pen = Penetration(gun, mark, side, ap.DistanceMeters, ShellType.AP, ap.ImpactVelocity);
        return pen <= 0f || pen < Param("he_use_threshold_low", 0.5f) * armor
            || pen < Param("he_use_threshold_low_anglemodifier", 1.2f) * MathF.Abs(eastWest) * armor
            || pen > Param("he_use_threshold_high", 10f) * armor ? ShellType.HE : ShellType.AP;
    }

    /// <summary>The game counts every shell as falling three times as steeply as it does when it picks side or deck and slopes the armour.</summary>
    public static float ImpactSlope(float descentDegrees) => Math.Clamp(descentDegrees * 3f, 0.01f, 89f);

    /// <summary>For guns of standard length without barrel technology.</summary>
    public float DeckHitRatio => Param("gun_length_deck_hit_ratio_max", 0.8f);
    /// <summary>Percent chance that a shell fired by a ship the enemy cannot see gives its position away.</summary>
    public float RevealChancePercent => Param("reveal_position", 0f);

    /// <summary>Fraction of shells that hit before the target, movement and aiming factors. 0 beyond the gun's range.</summary>
    public float BaseHitChance(GunSpec gun, int mark, float distanceMeters)
    {
        var m = gun.Mark(mark);
        if (m.RangeMeters <= 0f || distanceMeters > m.RangeMeters) return 0f;
        float k = gun.HitChanceMaxRange * Lerp(295f, 45f, m.MuzzleVelocity / 1200f);
        return MathF.Pow(k, MathF.Pow(MathF.Max(0f, distanceMeters) / m.RangeMeters, gun.HitChanceCurver)) * gun.HitChanceMult;
    }

    /// <summary>Chance that a hit strikes the side and not the deck.</summary>
    /// <param name="slopeDegrees">From <see cref="ImpactSlope"/>.</param>
    public static float SideHitChance(float slopeDegrees, float deckRatio = 1f)
    {
        float side = Math.Clamp(Cos(slopeDegrees), 0.01f, 1f);
        float deck = Math.Clamp(2f * Sin(slopeDegrees) * deckRatio, 0.01f, 1f);
        return side * 100f / (side + deck);
    }

    /// <param name="slopeDegrees">From <see cref="ImpactSlope"/>.</param>
    /// <param name="obliquityDegrees">Angle off the side's normal; 0 is square on.</param>
    public static float SlopedArmor(float armorMm, bool sideHit, float slopeDegrees, float obliquityDegrees, float sloping = 1f, float sectionDamage = 0f)
    {
        float worn = Lerp(1f, 1.55f, sectionDamage / 400f);
        if (sideHit)
            return armorMm / (Cos(Math.Clamp(obliquityDegrees * sloping, 0f, 85f)) * Cos(Math.Clamp(slopeDegrees, 0f, 85f)) * worn);
        return armorMm / (Sin(Math.Clamp(slopeDegrees * 2f, 0.1f, 90f)) * worn);
    }

    public float RicochetChance(float penetrationMm, float slopedArmorMm, float obliquityDegrees, bool turret, float ricochetChance = 1f)
    {
        if (penetrationMm > Param("no_ricochet_threshold", 10f) * slopedArmorMm) return 0f;
        float from = Param("ricochet_angle_from", 45f), to = Param("ricochet_angle_to", 60f);
        float t = to == from ? 0f : Math.Clamp((obliquityDegrees - from) / (to - from), 0f, 1f);
        return t * (turret ? Param("main_gun_ricochet_chance", 30f) : Param("ricochet_chance", 70f) * ricochetChance);
    }

    public bool OverPenetrates(float penetrationMm, float armorMm, float angleDegrees, float sizeRatio) =>
        penetrationMm >= Param("over_penetration_threshold", 5f) * MathF.Pow(sizeRatio, 0.25f)
            * (Sin(angleDegrees * 3.5f) * Param("over_penetration_min_armor", 25.4f) + armorMm);

    public bool PartiallyPenetrates(ShellType shell, float angleDegrees, float penetrationMm, float armorMm) =>
        armorMm == 0f || penetrationMm >= Sin(shell == ShellType.HE ? angleDegrees * 3f : angleDegrees) * armorMm * Param("armor_damage_threshold", 0.8f);

    public HitResult Classify(ShellType shell, float penetrationMm, float armorMm, float angleDegrees, float sizeRatio)
    {
        if (OverPenetrates(penetrationMm, armorMm, angleDegrees, sizeRatio)) return HitResult.OverPenetration;
        if (penetrationMm >= armorMm) return HitResult.Penetration;
        return PartiallyPenetrates(shell, angleDegrees, penetrationMm, armorMm) ? HitResult.Partial : HitResult.Blocked;
    }

    /// <summary>Classify a gun hit that may have to cross internal protection after the outer plate.</summary>
    internal HitResult ClassifyProtectedHit(ShellType shell, float penetrationMm, float outerMm,
        float angleDegrees, float sizeRatio, InnerArmor inner, float barbetteInches)
    {
        if (inner == default && !(barbetteInches > 0f))
            return Classify(shell, penetrationMm, outerMm, angleDegrees, sizeRatio);
        if (penetrationMm < outerMm)
            return PartiallyPenetrates(shell, angleDegrees, penetrationMm, outerMm) ? HitResult.Partial : HitResult.Blocked;

        // Each table factor applies to the original penetration, limited by what was
        // left at the previous plate. Absent plates keep their slot but cost no penetration.
        float remaining = penetrationMm;
        float exitArmor = outerMm;
        if (!Cross(inner.FirstInches, "penetration_1st_layer_reduction") ||
            !Cross(inner.SecondInches, "penetration_2nd_layer_reduction") ||
            !Cross(inner.ThirdInches, "penetration_3rd_layer_reduction"))
            return HitResult.Partial;

        if (barbetteInches > 0f)
        {
            float barbetteMm = barbetteInches * 25.4f * MathF.Max(0f, Param("barbette_armor_modifier", 1f));
            if (remaining < barbetteMm) return HitResult.Partial;
            remaining -= barbetteMm;
            exitArmor = MathF.Max(exitArmor, barbetteMm);
        }

        return OverPenetrates(remaining, exitArmor, angleDegrees, sizeRatio)
            ? HitResult.OverPenetration
            : HitResult.Penetration;

        bool Cross(float inches, string reduction)
        {
            if (!(inches > 0f)) return true;
            float thickness = inches * 25.4f;
            remaining = MathF.Min(remaining, penetrationMm * Math.Clamp(Param(reduction, 1f), 0f, 1f));
            exitArmor = MathF.Max(exitArmor, thickness);
            return remaining >= thickness;
        }
    }

    public float DamageFactor(HitResult result, ShellType shell, float angleDegrees) => result switch
    {
        HitResult.Penetration => 1f,
        HitResult.Partial => Param("armor_damage", 0.33f) * (shell == ShellType.HE ? Sin(angleDegrees * 2f) : Cos(angleDegrees)),
        HitResult.OverPenetration => Param("over_penetration", 0.33f) * (1f + Lerp(0.05f, 6f, Sin(angleDegrees))),
        HitResult.Torpedo => TorpedoArmorFactor(angleDegrees),
        _ => 0f,
    };

    /// <summary>
    /// Damage of one shell before randomness, the hit scale and the armour factor. The game multiplies the
    /// section damage, target ship-type modifier, gun damage modifier and shell type modifier by the firing
    /// part's <c>WeaponDamageBonus</c> and the target ship's defensive <c>gun_damage</c> stat effect.
    /// </summary>
    public float GunDamage(GunSpec gun, ShellType shell, ShipTypeSpec target, float weaponDamageBonus = 1f, float gunDamageReceived = 1f) =>
        Param("section_damage_gun", 15f) * target.GunDamageTaken * gun.DamageMod
            * (shell == ShellType.HE ? Param("he_damage_mod", 3f) : Param("ap_damage_mod", 3f))
            * weaponDamageBonus * gunDamageReceived;

    public float TorpedoDamage(float targetTonnage, ShipTypeSpec target) =>
        Param("section_damage_torpedo", 70f) * MathF.Pow(SizeRatio(targetTonnage), 0.55f) * target.TorpedoDamageTaken;

    public static float TorpedoArmorFactor(float angleDegrees) => Math.Clamp(Cos(angleDegrees), 0.1f, 1f);

    public float TorpedoExplodeChance(float angleDegrees, float dudMod = 1f) =>
        Math.Clamp(100f - Sin(angleDegrees) * Param("torpedo_dud_base_chance", 35f) * dudMod, 0f, 100f);

    /// <summary>Chance, every 20 seconds, that a torpedo explodes on its way.</summary>
    public float TorpedoPrematureChance => Param("torpedo_dud_base_chance", 35f) * Param("torpedo_premature_explosion_chance_mod", 0.1f);

    /// <summary>Chance, every 30 seconds, that a torpedo veers off by up to 15 degrees. A fiftieth of it is the chance of up to 90.</summary>
    public float TorpedoDeviationChance => Param("torpedo_dud_base_chance", 35f) * Param("torpedo_deviation_chance_mod", 0.3f);

    public float FireChance(HitResult result, ShellType shell, float damage, float targetTonnage, float antiFire = 1f, bool deck = false) => result switch
    {
        HitResult.Ricochet or HitResult.TorpedoDud => 0f,
        HitResult.Torpedo => Param("section_fire_chance_torpedo", 15f) * HitScale(targetTonnage),
        _ => Lerp(0.33f, 1.33f, damage / 2500f)
            * Param(deck ? "section_fire_chance_gun_deck" : "section_fire_chance_gun", 10f)
            * (shell == ShellType.HE ? Param("he_fire_mod", 3f) : Param("ap_fire_mod", 3f)) * HitScale(targetTonnage) * antiFire,
    };

    /// <param name="damageRatio">The section's damage over its limit, after this hit.</param>
    public float FloodingChance(HitResult result, float targetTonnage, float underwater, float damageRatio, float floodingChance = 1f)
    {
        float chance = result switch
        {
            HitResult.Penetration or HitResult.OverPenetration => Param("section_flooding_chance_gun", 20f),
            HitResult.Partial or HitResult.Blocked => Param("section_flooding_chance_gun", 20f) * 0.001f,
            HitResult.Torpedo => Param("section_flooding_chance_torpedo", 80f),
            _ => 0f,
        };
        return chance * floodingChance * HitScale(targetTonnage) * underwater * Lerp(1f, Param("flooding_mod_chance_from_damage", 3f), damageRatio);
    }

    /// <summary>First roll: whether a hit on a section reaches the magazine of its biggest gun.</summary>
    public float MagazineHitChance(float caliberInch)
    {
        float t = Math.Clamp(caliberInch / Param("ammo_detonation_big_cal", 12f), 0f, 1f);
        return 100f * t * t;
    }

    /// <summary>Second roll: whether the magazine goes up.</summary>
    public float DetonationChance(float shellsLeftShare, bool torpedo, float damage) => shellsLeftShare * (torpedo
        ? Param("ammo_detonation_chance_torp", 35f) * Lerp(0.1f, 1f, Param("ammo_detonation_torp_dam_to_pen", 1f) * damage / 1000f)
        : Param("ammo_detonation_chance", 20f));

    public float AmmoDetonationDamage(GunSpec gun, float targetTonnage, float survivability01)
    {
        float damage = Param("section_damage_ammo_detonation", 1000f) / SizeRatio(targetTonnage) * gun.DamageMod
            * (1f - Lerp(0.5f, 1f, survivability01) * Param("surv_ammo_detonation_dam_decrease", 65f) / 100f);
        return Math.Clamp(damage, 0f, Param("ammo_detonation_maxdamage", 2500f) * Lerp(0.05f, 1f, gun.CaliberInch / 21f));
    }

    /// <summary>Sections near the middle of the citadel are much tougher than the ends of the ship.</summary>
    public float SectionMaxHp(float centerZ, float citadelMinZ, float citadelMaxZ)
    {
        if (citadelMaxZ <= citadelMinZ || centerZ < citadelMinZ || centerZ > citadelMaxZ) return 100f;
        float min = Param("section_multiplier_hitpoints_weight_min", 1.1f), max = Param("section_multiplier_hitpoints_weight_max", 1.5f);
        float fromEnd = MathF.Min(centerZ - citadelMinZ, citadelMaxZ - centerZ);
        return 100f * Math.Clamp(fromEnd / ((citadelMaxZ - citadelMinZ) * 0.5f) * (max - min) + 1f, min, max);
    }

    // Upkeep. The game applies each of these every three seconds.

    public float FireDamage(float tonnage, float survivability01) =>
        Param("fire_damage", 0.5f) * 4f * MathF.Pow(SizeRatio(tonnage), -0.25f) * (1f - Param("surv_fire_decrease", 65f) * 0.01f * Lerp(0.5f, 1f, survivability01));

    // Flooding and fire spread grow with the ship's structural damage.
    public float FloodingWater(float tonnage, float survivability01, float structureRatio = 0f) =>
        Param("flooding_water", 0.5f) * 3f * Lerp(1f, 1.625f, structureRatio) / SizeRatio(tonnage) * (1f - Param("surv_flooding_decrease", 80f) * 0.01f * Lerp(0.5f, 1f, survivability01));

    /// <summary>The water a section needs before it runs over into its neighbours. Damaged ships need far less.</summary>
    public float WaterSpreadThreshold(float structureRatio) =>
        Param("water_spread_threshold", 20f) * Lerp(0.4f, 0.001f, structureRatio);

    /// <summary>The water each lower neighbour gets.</summary>
    public float WaterSpread(float tonnage, float survivability01, float structureRatio) =>
        Param("flooding_water", 0.5f) * 2.5f * Param("water_spread_flood_mod", 0.2f) * Lerp(0.381f, 2.971f, structureRatio) / SizeRatio(tonnage)
            * (1f - Param("surv_flooding_decrease", 80f) * 0.01f * Lerp(0.55f, 1f, survivability01));

    public float PumpedWater(float tonnage, float survivability01) =>
        Param("pump_water", 0.1f) * 3.895f / SizeRatio(tonnage) * (1f + Param("surv_pump_increase", 100f) * 0.01f * Lerp(0.625f, 0.85f, survivability01));

    public float FireSpreadChance(float survivability01, float structureRatio) =>
        Param("fire_spread_chance", 5f) * Lerp(0.1f, 1.54f, structureRatio)
            * (1f - Param("surv_fire_decrease", 65f) * 0.01f * Lerp(0.5f, 1f, survivability01));
}
