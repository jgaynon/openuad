using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenUad.Core.Battle;

public sealed partial class BattleShip
{
    internal ShipRuntimeState CaptureState() => new()
    {
        X = X, Z = Z, Heading = Heading, SpeedKnots = SpeedKnots, TurnRate = TurnRate,
        AngularVelocity = AngularVelocity, OrderedHeading = OrderedHeading, OrderedSpeedKnots = OrderedSpeedKnots,
        TargetId = Target?.Id ?? -1, OrderedTargetId = OrderedTarget?.Id ?? -1,
        ManualHelm = ManualHelm, HoldFire = HoldFire, HoldTorpedoes = HoldTorpedoes,
        ShellOrder = (int)ShellOrder, ShootMode = (int)ShootMode,
        Spotted = Spotted, RevealedUntil = RevealedUntil, AimProgress = AimProgress, Recoil = Recoil,
        LastSpreadShotAt = float.IsFinite(LastSpreadShotAt) ? LastSpreadShotAt : null,
        ConningTowerDamaged = ConningTowerDamaged, FireControlDamaged = FireControlDamaged, RudderDamaged = RudderDamaged,
        EngineRooms = EngineRooms.ToArray(), Crew = Crew,
        StationCrew = _stationCrew?.ToArray(),
        Surrendered = Surrendered, IsSunk = IsSunk, SinkReason = SinkReason, SunkAt = SunkAt,
        FuelBurned = FuelBurned, DamageDealt = DamageDealt,
        EvadeX = EvadeTo?.X, EvadeZ = EvadeTo?.Z,
        Sections = Sections.Select(s => new SectionRuntimeState
        {
            Damage = s.Damage, Water = s.Water, OnFire = s.OnFire, Flooding = s.Flooding,
            FireStart = s.FireStart, FloodStart = s.FloodStart,
        }).ToArray(),
        Guns = Guns.Select(g => new GunRuntimeState
        {
            Bearing = g.Bearing, ReloadLeft = g.ReloadLeft, Ammo = g.Ammo, Damage = g.Damage,
            IsDestroyed = g.IsDestroyed, AimProgress = g.AimProgress, LastAimDelta = g.LastAimDelta,
            LastSalvoHit = g.LastSalvoHit, LastAimBearing = g.LastAimBearing, LastAimRange = g.LastAimRange,
            NextRangingSalvoAt = g.NextRangingSalvoAt,
        }).ToArray(),
        Torpedoes = Torpedoes.Select(t => new TorpedoRuntimeState { ReloadLeft = t.ReloadLeft, Ammo = t.Ammo }).ToArray(),
    };

    internal void RestoreState(ShipRuntimeState s)
    {
        X = s.X; Z = s.Z; Heading = s.Heading; SpeedKnots = s.SpeedKnots; TurnRate = s.TurnRate;
        AngularVelocity = s.AngularVelocity; OrderedHeading = s.OrderedHeading; OrderedSpeedKnots = s.OrderedSpeedKnots;
        ManualHelm = s.ManualHelm; HoldFire = s.HoldFire; HoldTorpedoes = s.HoldTorpedoes;
        ShellOrder = (BattleShellOrder)s.ShellOrder; ShootMode = (BattleShootMode)s.ShootMode;
        Spotted = s.Spotted; RevealedUntil = s.RevealedUntil; AimProgress = s.AimProgress; Recoil = s.Recoil;
        LastSpreadShotAt = s.LastSpreadShotAt ?? float.NegativeInfinity;
        ConningTowerDamaged = s.ConningTowerDamaged; FireControlDamaged = s.FireControlDamaged; RudderDamaged = s.RudderDamaged;
        for (int i = 0; i < EngineRooms.Length; i++)
            EngineRooms[i] = i < s.EngineRooms.Length && s.EngineRooms[i];
        Crew = s.Crew;
        if (_stationCrew is not null && s.StationCrew is { } savedCrew && savedCrew.Length == _stationCrew.Length)
            for (int i = 0; i < savedCrew.Length; i++) _stationCrew[i] = savedCrew[i];
        Surrendered = s.Surrendered; SinkReason = s.IsSunk ? (s.SinkReason ?? "structure") : null; SunkAt = s.SunkAt;
        FuelBurned = s.FuelBurned; DamageDealt = s.DamageDealt;
        EvadeTo = s.EvadeX is float ex && s.EvadeZ is float ez ? (ex, ez) : null;
        for (int i = 0; i < Sections.Count && i < s.Sections.Length; i++)
        {
            var section = Sections[i];
            var saved = s.Sections[i];
            section.Damage = saved.Damage; section.Water = saved.Water; section.OnFire = saved.OnFire;
            section.Flooding = saved.Flooding; section.FireStart = saved.FireStart; section.FloodStart = saved.FloodStart;
        }
        for (int i = 0; i < Guns.Count && i < s.Guns.Length; i++)
        {
            var gun = Guns[i];
            var saved = s.Guns[i];
            gun.Bearing = saved.Bearing; gun.ReloadLeft = saved.ReloadLeft; gun.Ammo = saved.Ammo; gun.Damage = saved.Damage;
            gun.IsDestroyed = saved.IsDestroyed; gun.AimProgress = saved.AimProgress; gun.LastAimDelta = saved.LastAimDelta;
            gun.LastSalvoHit = saved.LastSalvoHit; gun.LastAimBearing = saved.LastAimBearing; gun.LastAimRange = saved.LastAimRange;
            gun.NextRangingSalvoAt = saved.NextRangingSalvoAt;
        }
        for (int i = 0; i < Torpedoes.Count && i < s.Torpedoes.Length; i++)
        {
            Torpedoes[i].ReloadLeft = s.Torpedoes[i].ReloadLeft;
            Torpedoes[i].Ammo = s.Torpedoes[i].Ammo;
        }
    }
}

public sealed partial class BattleSimulation
{
    internal BattleSaveState CaptureRuntime()
    {
        var ships = _ships.Select(s => new BattleShipSave
        {
            Id = s.Id,
            Ship = new FleetShip(s.Spec.Name, s.Spec.Type.Name ?? "", s.Spec),
            State = s.CaptureState(),
        }).ToArray();
        var divisions = _divisions.Select(d => new BattleDivisionSave
        {
            Id = d.Id, Side = d.Side, Type = d.Type, Size = d.Size, Spread = (int)d.Spread, Formation = (int)d.Formation,
            GuardsId = d.Guards?.Id ?? -1, Scouting = d.Scouting, GuardSlot = d.GuardSlot,
            GuardOffsetX = d.GuardOffset.X, GuardOffsetZ = d.GuardOffset.Z,
            GuardTargetId = d.GuardTarget?.Id ?? -1, GuardTargetCheckAt = d.GuardTargetCheckAt,
            FollowTargetId = d.FollowTarget?.Id ?? -1, FollowAngle = d.FollowAngle,
            AvoidTorpedoes = d.AvoidTorpedoes, Retreating = d.Retreating,
            SmokeEndsAt = float.IsNaN(d.SmokeEndsAt) ? null : d.SmokeEndsAt,
            SmokeCooldownEndsAt = float.IsNaN(d.SmokeCooldownEndsAt) ? null : d.SmokeCooldownEndsAt,
            SmokeCooldownMod = d.SmokeCooldownMod,
            SmokeLayerShipIds = d.SmokeLayers.Select(s => s.Id).ToArray(),
            TakenGuardSlots = d.TakenGuardSlots.ToArray(),
            ShipIds = d.Ships.Select(s => s.Id).ToArray(),
        }).ToArray();
        var shells = _shells.Select(s => new BattleShellSave
        {
            FromShipId = s.From.Id, TargetShipId = s.Target.Id,
            GunIndex = s.From.Guns.ToList().FindIndex(g => ReferenceEquals(g.Spec, s.Gun) || ReferenceEquals(g.FiringSpec, s.Gun)),
            Type = (int)s.Type, WillHit = s.WillHit, FiredAt = s.FiredAt, StartX = s.StartX, StartZ = s.StartZ,
            EndX = s.EndX, EndZ = s.EndZ, Arc = s.Arc.Save(),
        }).ToArray();
        var torpedoes = _torpedoes.Select(t => new BattleTorpedoSave
        {
            FromShipId = t.From.Id,
            TubeIndex = t.From.Torpedoes.ToList().FindIndex(x => ReferenceEquals(x.Spec, t.Tube)),
            SpeedMps = t.SpeedMps, LaunchedAt = t.LaunchedAt, Heading = t.Heading, TargetHeading = t.TargetHeading,
            X = t.X, Z = t.Z, TimeLeft = t.TimeLeft,
        }).ToArray();
        return new BattleSaveState
        {
            Tick = _tick, LastShot = _lastShot, RandomState = _random.State, DivisionRandomState = _divisionRandom.State,
            GuardRandomState = _guardRandom.State, Conditions = Conditions, PlayerSide = PlayerSide,
            AutoOrders = AutoOrders, GeneralRetreatAllowed = GeneralRetreatAllowed,
            GeneralRetreat = _generalRetreat.ToArray(),
            PersonalityOffense = _personality.Select(p => p.Offense).ToArray(),
            PersonalityDefense = _personality.Select(p => p.Defense).ToArray(),
            Winner = Winner, Ships = ships, Divisions = divisions, Shells = shells, Torpedoes = torpedoes,
        };
    }

    internal static BattleSimulation Restore(BattleRules rules, BattleSaveState save) => new(rules, save);

    private BattleSimulation(BattleRules rules, BattleSaveState save)
    {
        _rules = rules;
        _random = new BattleRandom(save.RandomState);
        _divisionRandom = new BattleRandom(save.DivisionRandomState);
        _guardRandom = new BattleRandom(save.GuardRandomState);
        Conditions = save.Conditions;
        _environmentAccuracy = Conditions?.Accuracy ?? 1f;
        _detection = Conditions?.Detection ?? 1f;
        float rate = WaveRate(Conditions?.WavePower ?? 0f);
        AccelerationWave = (0.013f + 8f / rate) / 2f;
        DecelerationWave = (1.46f + 0.015f * rate) / 2f;
        _tick = save.Tick;
        _lastShot = save.LastShot;
        PlayerSide = save.PlayerSide;
        AutoOrders = save.AutoOrders;
        GeneralRetreatAllowed = save.GeneralRetreatAllowed;
        Winner = save.Winner;
        for (int i = 0; i < _generalRetreat.Length && i < save.GeneralRetreat.Length; i++)
            _generalRetreat[i] = save.GeneralRetreat[i];
        for (int i = 0; i < _personality.Length; i++)
            _personality[i] = (i < save.PersonalityOffense.Length ? save.PersonalityOffense[i] : 1f,
                i < save.PersonalityDefense.Length ? save.PersonalityDefense[i] : 1f);

        var shipsById = new Dictionary<int, BattleShip>();
        var divisionsById = new Dictionary<int, BattleDivision>();
        foreach (var savedDivision in save.Divisions)
        {
            var division = new BattleDivision(savedDivision.Id, savedDivision.Side, savedDivision.Type, savedDivision.Size)
            {
                Spread = (DivisionSpread)savedDivision.Spread, Formation = (DivisionFormation)savedDivision.Formation,
                Scouting = savedDivision.Scouting, GuardSlot = savedDivision.GuardSlot,
                GuardOffset = (savedDivision.GuardOffsetX, savedDivision.GuardOffsetZ),
                GuardTargetCheckAt = savedDivision.GuardTargetCheckAt,
                FollowAngle = savedDivision.FollowAngle, AvoidTorpedoes = savedDivision.AvoidTorpedoes,
                Retreating = savedDivision.Retreating,
                SmokeEndsAt = savedDivision.SmokeEndsAt ?? float.NaN,
                SmokeCooldownEndsAt = savedDivision.SmokeCooldownEndsAt ?? float.NaN,
                SmokeCooldownMod = savedDivision.SmokeCooldownMod,
            };
            division.TakenGuardSlots.AddRange(savedDivision.TakenGuardSlots);
            _divisions.Add(division);
            divisionsById[division.Id] = division;
        }
        foreach (var savedShip in save.Ships)
        {
            var ship = new BattleShip(_rules, savedShip.Ship.Spec, savedShip.State.X, savedShip.State.Z,
                savedShip.State.Heading, savedShip.State.SpeedKnots) { Id = savedShip.Id };
            ship.RestoreState(savedShip.State);
            _ships.Add(ship);
            shipsById[ship.Id] = ship;
        }
        foreach (var savedDivision in save.Divisions)
        {
            if (!divisionsById.TryGetValue(savedDivision.Id, out var division)) continue;
            foreach (int shipId in savedDivision.ShipIds)
            {
                if (!shipsById.TryGetValue(shipId, out var ship)) continue;
                division.Add(ship);
                ship.Division = division;
            }
        }
        foreach (var savedDivision in save.Divisions)
        {
            if (!divisionsById.TryGetValue(savedDivision.Id, out var division)) continue;
            if (savedDivision.GuardsId >= 0 && divisionsById.TryGetValue(savedDivision.GuardsId, out var guarded))
                division.Guards = guarded;
            if (savedDivision.GuardTargetId >= 0 && shipsById.TryGetValue(savedDivision.GuardTargetId, out var guardTarget))
                division.GuardTarget = guardTarget;
            if (savedDivision.FollowTargetId >= 0 && shipsById.TryGetValue(savedDivision.FollowTargetId, out var follow))
                division.FollowTarget = follow;
            foreach (int layerId in savedDivision.SmokeLayerShipIds)
                if (shipsById.TryGetValue(layerId, out var layer)) division.SmokeLayers.Add(layer);
        }
        foreach (var savedShip in save.Ships)
        {
            if (!shipsById.TryGetValue(savedShip.Id, out var ship)) continue;
            if (savedShip.State.TargetId >= 0 && shipsById.TryGetValue(savedShip.State.TargetId, out var target)) ship.Target = target;
            if (savedShip.State.OrderedTargetId >= 0 && shipsById.TryGetValue(savedShip.State.OrderedTargetId, out var ordered))
                ship.OrderedTarget = ordered;
        }
        foreach (var shell in save.Shells)
        {
            if (!shipsById.TryGetValue(shell.FromShipId, out var from) ||
                !shipsById.TryGetValue(shell.TargetShipId, out var target)) continue;
            if (shell.GunIndex < 0 || shell.GunIndex >= from.Guns.Count) continue;
            _shells.Add(new ShellInFlight
            {
                From = from, Target = target, Gun = from.Guns[shell.GunIndex].FiringSpec,
                Type = (ShellType)shell.Type, Arc = shell.Arc.Load(), WillHit = shell.WillHit, FiredAt = shell.FiredAt,
                StartX = shell.StartX, StartZ = shell.StartZ, EndX = shell.EndX, EndZ = shell.EndZ,
            });
        }
        foreach (var torpedo in save.Torpedoes)
        {
            if (!shipsById.TryGetValue(torpedo.FromShipId, out var from)) continue;
            if (torpedo.TubeIndex < 0 || torpedo.TubeIndex >= from.Torpedoes.Count) continue;
            _torpedoes.Add(new TorpedoInWater
            {
                From = from, Tube = from.Torpedoes[torpedo.TubeIndex].Spec, SpeedMps = torpedo.SpeedMps,
                LaunchedAt = torpedo.LaunchedAt, Heading = torpedo.Heading, TargetHeading = torpedo.TargetHeading,
                X = torpedo.X, Z = torpedo.Z, TimeLeft = torpedo.TimeLeft,
            });
        }
    }
}

public sealed partial class FleetEngagement
{
    public BattleSaveState ExportSave()
    {
        var state = Simulation.CaptureRuntime();
        state.MaxSeconds = _maxSeconds;
        state.Objectives = Objectives;
        state.Weather = Weather;
        state.BattleTypeId = BattleType?.Id;
        state.OfferFightOn = OfferFightOn;
        state.Ships = state.Ships.Select(s =>
        {
            int index = Simulation.Ships.ToList().IndexOf(Simulation.Ships.First(x => x.Id == s.Id));
            var original = index >= 0 && index < Fleet.Count ? Fleet[index] : s.Ship;
            // Strip the design blueprint: the battle save carries only what is needed to continue the fight.
            s.Ship = original with { Blueprint = null };
            return s;
        }).ToArray();
        return state;
    }

    /// <summary>Rebuilds an engagement from a saved middle-of-battle state, optionally with the live campaign fleet ships.</summary>
    public static FleetEngagement Restore(BattleRules rules, BattleSaveState state, IReadOnlyList<FleetShip>? fleetOverride = null)
    {
        var simulation = BattleSimulation.Restore(rules, state);
        var fleet = fleetOverride?.ToArray() ?? state.Ships.Select(s => s.Ship).ToArray();
        var engagement = new FleetEngagement(simulation, fleet, state.MaxSeconds, state.Objectives)
        {
            Weather = state.Weather,
            OfferFightOn = state.OfferFightOn,
        };
        return engagement;
    }
}
