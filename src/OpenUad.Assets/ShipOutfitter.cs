using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using OpenUad.Core;
using OpenUad.Core.ShipDesign;

namespace OpenUad.Assets;

public enum FittingRole { MainGun, SecondaryGun, Casemate, Barbette, MainTower, SecondaryTower, Funnel, Torpedo }

/// <summary>A part placed on a mount. <c>World</c> is rigid; the part's scale is already in <c>Model</c>.</summary>
public sealed record ShipFitting(
    FittingRole Role,
    PartSpec Part,
    ShipModel Model,
    string MountKey,
    Matrix4x4 World,
    GunModelGrade? GunModel = null)
{
    public Vector3 Position => World.Translation;
}

public sealed record OutfitOptions(
    string Country = "",
    int MainCaliber = 0,
    int MainBarrels = 0,
    bool Superfiring = true,
    int MaxFunnels = 2,
    int MaxSecondariesPerSide = 6,
    int MaxTorpedoMounts = 3)
{
    internal bool SmallerGuns { get; init; }
}

public sealed record OutfittedShip(PartSpec Hull, float Tonnage, ShipModel HullModel, IReadOnlyList<ShipFitting> Fittings);

/// <summary>
/// Places a plausible default armament and superstructure on a hull. Mount positions, limits, footprints and part
/// compatibility are the game's data; which compatible part to pick and where is OpenUAD's own rule, not the game's
/// auto-designer. Technology locks are not modelled, so parts that need an unlock are skipped.
/// </summary>
public sealed class ShipOutfitter
{
    private const float FootprintMargin = 0.2f;
    private const float SameLevel = 3f;

    private static readonly Dictionary<string, MountKinds> MountTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        ["center"] = MountKinds.Center, ["side"] = MountKinds.Side, ["barbette"] = MountKinds.Barbette,
        ["casemate"] = MountKinds.Casemate, ["tower_main"] = MountKinds.TowerMain, ["tower_sec"] = MountKinds.TowerSec,
        ["funnel"] = MountKinds.Funnel, ["si_barbette"] = MountKinds.SiBarbette, ["sub_torpedo"] = MountKinds.SubTorpedo,
        ["deck_torpedo"] = MountKinds.DeckTorpedo, ["special"] = MountKinds.Special,
    };

    private readonly ShipCatalog _catalog;
    private readonly ShipModelBuilder _builder;

    public ShipOutfitter(ShipCatalog catalog, ShipModelBuilder builder)
    {
        _catalog = catalog;
        _builder = builder;
    }

    public static MountKinds KindsOf(PartSpec part)
    {
        var kinds = MountKinds.None;
        foreach (string token in part.MountPoints)
        {
            if (MountTokens.TryGetValue(token, out var kind)) kinds |= kind;
        }
        return kinds;
    }

    public static bool IsCompatible(PartSpec part, PartSpec hull, string country) =>
        (part.Countries.Count == 0 || country.Length == 0 || part.Countries.Contains(country)) &&
        part.Params.AreNeedsMetBy(hull.Params);

    public OutfittedShip? Outfit(PartSpec hull, float tonnage, OutfitOptions? options = null)
    {
        options ??= new OutfitOptions();
        if (_builder.BuildHull(hull, tonnage) is not { } hullModel) return null;
        string country = options.Country.Length > 0 ? options.Country : hull.Countries.FirstOrDefault() ?? "";

        // Short or crowded hulls may not fit the preferred layout, so try simpler ones and keep the best.
        Job? best = null;
        foreach (var attempt in new[]
        {
            options,
            options with { MaxFunnels = 1 },
            options with { Superfiring = false },
            options with { Superfiring = false, SmallerGuns = true, MaxFunnels = 1 },
        })
        {
            var job = new Job(this, hull, hullModel, country, attempt);
            job.Run();
            if (best is null || job.Score > best.Score) best = job;
            if (best.IsComplete) break;
        }
        return new OutfittedShip(hull, tonnage, hullModel, best!.Fittings);
    }

    /// <summary>
    /// Rebuilds an outfit from a blueprint's placed parts: parts on mounts keep their prefab spots when unchanged, and
    /// new parts are placed at their mount's position and rotation. Used by the constructor's part layout editor.
    /// </summary>
    public OutfittedShip? ApplyBlueprint(OutfittedShip baseShip, ShipBlueprint design, string country = "")
    {
        string nation = country.Length > 0 ? country : baseShip.Hull.Countries.FirstOrDefault() ?? "";
        int grade = Math.Clamp(baseShip.Hull.Params.Generation, 1, 5);
        var existing = baseShip.Fittings.GroupBy(f => f.MountKey, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var fittings = new List<ShipFitting>();
        foreach (var placed in design.PlacedParts)
        {
            if (!_catalog.Parts.TryGetValue(placed.PartName, out var part)) continue;
            if (existing.TryGetValue(placed.MountKey, out var same) && same.Part.Name == placed.PartName &&
                placed is { OffsetX: 0f, OffsetY: 0f, OffsetZ: 0f, YawOffset: 0f })
            {
                fittings.Add(same);
                continue;
            }
            ShipModel? model = null;
            GunModelGrade? gunGrade = null;
            FittingRole role;
            if (part.Type == "gun")
            {
                var found = _catalog.FindGunModel(part.Name, nation, baseShip.Hull.Params.ShipType, grade);
                if (found is not null) { gunGrade = found; model = _builder.BuildPart(found.Model, found.Scale); }
                model ??= _builder.BuildPart(part.Model, part.Scale);
                role = part.MountPoints.Contains("casemate") ? FittingRole.Casemate : FittingRole.MainGun;
            }
            else
            {
                model = _builder.BuildPart(part.Model, part.Scale);
                role = part.Type switch
                {
                    "tower_main" => FittingRole.MainTower, "tower_sec" => FittingRole.SecondaryTower,
                    "funnel" => FittingRole.Funnel, "barbette" => FittingRole.Barbette,
                    "torpedo" => FittingRole.Torpedo, _ => FittingRole.MainTower,
                };
            }
            if (model is null) continue;
            System.Numerics.Matrix4x4 world;
            if (existing.TryGetValue(placed.MountKey, out var old))
            {
                world = System.Numerics.Matrix4x4.CreateRotationY(placed.YawOffset * MathF.PI / 180f) * old.World;
                world.Translation = old.World.Translation + new System.Numerics.Vector3(placed.OffsetX, placed.OffsetY, placed.OffsetZ);
            }
            else if (_catalog.Mounts.TryGetValue(placed.MountKey, out var mount))
                world = System.Numerics.Matrix4x4.CreateRotationY((mount.Rotation + placed.YawOffset) * MathF.PI / 180f) *
                        System.Numerics.Matrix4x4.CreateTranslation(mount.PosX + placed.OffsetX, mount.PosY + placed.OffsetY, mount.PosZ + placed.OffsetZ);
            else
                continue;
            fittings.Add(new ShipFitting(role, part, model, placed.MountKey, world, gunGrade));
        }
        return new OutfittedShip(baseShip.Hull, baseShip.Tonnage, baseShip.HullModel, fittings);
    }

    /// <summary>
    /// Reconstructs a real prefab-backed <see cref="OutfittedShip"/> directly from an imported vanilla save's
    /// hull and saved part placements <c>(Name, X, Y, Z, Yaw)</c>.
    /// </summary>
    public OutfittedShip? BuildFromSavedParts(PartSpec hull, float tonnage, IReadOnlyList<SavedShipPart> parts, string country = "")
    {
        if (_builder.BuildHull(hull, tonnage) is not { } hullModel) return null;
        string nation = country.Length > 0 ? country : hull.Countries.FirstOrDefault() ?? "";
        int grade = Math.Clamp(hull.Params.Generation, 1, 5);
        float maxGunInches = parts
            .Select(p => _catalog.Parts.TryGetValue(p.Name, out var spec) && spec.Type == "gun" ? spec.CaliberInches : 0f)
            .DefaultIfEmpty(0f)
            .Max();

        var fittings = new List<ShipFitting>(parts.Count);
        for (int i = 0; i < parts.Count; i++)
        {
            var saved = parts[i];
            if (!_catalog.Parts.TryGetValue(saved.Name, out var part)) continue;

            ShipModel? model = null;
            GunModelGrade? gunGrade = null;
            FittingRole role;
            if (part.Type == "gun")
            {
                var found = _catalog.FindGunModel(part.Name, nation, hull.Params.ShipType, grade);
                if (found is not null)
                {
                    gunGrade = found;
                    model = _builder.BuildPart(found.Model, found.Scale);
                }
                model ??= _builder.BuildPart(part.Model, part.Scale);
                role = part.MountPoints.Contains("casemate") ? FittingRole.Casemate
                    : part.CaliberInches >= maxGunInches - 0.05f ? FittingRole.MainGun
                    : FittingRole.SecondaryGun;
            }
            else
            {
                model = _builder.BuildPart(part.Model, part.Scale);
                role = part.Type switch
                {
                    "tower_main" => FittingRole.MainTower,
                    "tower_sec" => FittingRole.SecondaryTower,
                    "funnel" => FittingRole.Funnel,
                    "barbette" => FittingRole.Barbette,
                    "torpedo" => FittingRole.Torpedo,
                    _ => FittingRole.MainTower,
                };
            }
            if (model is null) continue;

            var world = Matrix4x4.CreateRotationY(saved.Yaw * MathF.PI / 180f) *
                        Matrix4x4.CreateTranslation(saved.X, saved.Y, saved.Z);
            fittings.Add(new ShipFitting(role, part, model, $"saved/{i}", world, gunGrade));
        }

        return new OutfittedShip(hull, tonnage, hullModel, fittings);
    }

    private sealed class Job
    {
        private readonly ShipOutfitter _owner;
        private readonly PartSpec _hull;
        private readonly ShipModel _model;
        private readonly string _country;
        private readonly OutfitOptions _options;
        private readonly int _grade;
        private readonly List<(DeckRect Rect, ShipFitting Owner, bool Overhang)> _taken = new();

        public List<ShipFitting> Fittings { get; } = new();

        private int Count(FittingRole role) => Fittings.Count(f => f.Role == role);
        public bool IsComplete => Count(FittingRole.MainTower) > 0 && Count(FittingRole.Funnel) > 0 && Count(FittingRole.MainGun) >= 2;
        public int Score => Count(FittingRole.MainTower) * 10 + Math.Min(1, Count(FittingRole.Funnel)) * 10 +
            Math.Min(4, Count(FittingRole.MainGun)) * 4 + Count(FittingRole.SecondaryTower);

        public Job(ShipOutfitter owner, PartSpec hull, ShipModel model, string country, OutfitOptions options)
        {
            (_owner, _hull, _model, _country, _options) = (owner, hull, model, country, options);
            _grade = Math.Clamp(hull.Params.Generation, 1, 5);
        }

        public void Run()
        {
            var mains = MainGunChoices().ToList();
            PartSpec? main = null;
            // Work inwards from the ends so the towers and funnels get what is left amidships.
            foreach (var gun in mains)
            {
                if (PlaceEnd(gun, forward: true))
                {
                    main = gun;
                    break;
                }
            }
            if (main is not null) PlaceEnd(main, forward: false);

            var mainTower = PlaceFirst(FittingRole.MainTower, Candidates("tower_main"), MountKinds.TowerMain, foreToAft: true);
            var rearTower = PlaceFirst(FittingRole.SecondaryTower, Candidates("tower_sec"), MountKinds.TowerSec, foreToAft: false,
                behind: mainTower?.Position.Z);
            PlaceFunnels(mainTower, rearTower);
            PlaceTorpedoes();
            PlaceCasemates();
            if (main is not null) PlaceSecondaries(main);
        }

        private IEnumerable<PartSpec> MainGunChoices()
        {
            int cap = _options.MainCaliber > 0 ? _options.MainCaliber : _hull.Params.ShipType switch
            {
                "bb" or "bc" => _grade switch { 1 => 12, 2 => 13, 3 => 15, _ => 16 },
                "ca" => _grade <= 2 ? 10 : 8,
                "cl" => 6,
                "dd" => 5,
                "tb" => 3,
                _ => 6,
            };
            if (_hull.MaxAllowedCaliber > 0f) cap = Math.Min(cap, (int)_hull.MaxAllowedCaliber);
            if (_options.SmallerGuns) cap = Math.Max(2, cap * 3 / 4);
            int barrels = _options.MainBarrels > 0 ? _options.MainBarrels : _hull.Params.ShipType is "dd" or "tb" ? 1 : 2;
            return _owner._catalog.Parts.Values
                .Where(p => p.Type == "gun" && p.CaliberInches <= cap && p.Barrels > 0 && !p.Params.Calls("need").Any() &&
                            (KindsOf(p) & MountKinds.Center) != 0 && IsCompatible(p, _hull, _country))
                .OrderByDescending(p => p.CaliberInches)
                .ThenBy(p => Math.Abs(p.Barrels - barrels))
                .ThenBy(p => p.Name, StringComparer.Ordinal);
        }

        /// <summary>One turret at the end of the ship, then a second one behind it, raised if the hull allows it.</summary>
        private bool PlaceEnd(PartSpec gun, bool forward)
        {
            var ends = HullMounts(MountKinds.Center, forward).Where(m => forward == m.Position.Z > 0f).ToList();
            var first = TryPlaceGun(FittingRole.MainGun, gun, ends, forward);
            if (first is null) return false;
            bool Inboard(ModelMount m) => forward ? m.Position.Z < first.Position.Z && m.Position.Z > 0f : m.Position.Z > first.Position.Z && m.Position.Z < 0f;

            if (_options.Superfiring)
            {
                var raised = HullMounts(MountKinds.SiBarbette, forward).Where(Inboard).ToList();
                foreach (var barbette in BarbetteChoices(gun))
                {
                    if (TryPlace(FittingRole.Barbette, barbette, Model(barbette), raised, _ => forward ? 0f : 180f) is not { } stand) continue;
                    var top = Nested(stand, MountKinds.Barbette);
                    if (TryPlaceGun(FittingRole.MainGun, gun, top, forward) is not null) return true;
                    Remove(stand);
                }
            }
            if (_hull.Params.ShipType is "dd" or "tb" or "cl")
                TryPlaceGun(FittingRole.MainGun, gun, ends.Where(Inboard).ToList(), forward);
            return true;
        }

        /// <summary>Barbettes whose footprint is closest to the gun's, so the turret neither overhangs nor floats on a wide drum.</summary>
        private IEnumerable<PartSpec> BarbetteChoices(PartSpec gun)
        {
            float gunWidth = GunModel(gun).Model is { } g ? Width(g) : 0f;
            return Candidates("barbette")
                .Where(p => p.CaliberInches <= 0f || p.CaliberInches >= gun.CaliberInches)
                .Select(p => (Part: p, Model: Model(p)))
                .Where(x => x.Model is not null && x.Model.Mounts.Any(m => (m.Mount.Kinds & MountKinds.Barbette) != 0 && m.Mount.AcceptsGun(gun.CaliberInches, gun.Barrels)))
                .OrderBy(x => Math.Abs(Width(x.Model!) - gunWidth))
                .Select(x => x.Part);
        }

        private static float Width(ShipModel m) => m.Footprints.Count > 0 ? m.Footprints.Max(f => f.MaxX - f.MinX) : m.Size.X;

        private ShipFitting? PlaceFirst(FittingRole role, IEnumerable<PartSpec> parts, MountKinds kind, bool foreToAft, float? behind = null)
        {
            var mounts = HullMounts(kind, foreToAft).Where(m => behind is null || m.Position.Z < behind).ToList();
            foreach (var part in parts)
            {
                if (TryPlace(role, part, Model(part), mounts, m => m.YawDegrees) is { } done) return done;
            }
            return null;
        }

        private void PlaceFunnels(ShipFitting? mainTower, ShipFitting? rearTower)
        {
            float front = mainTower?.Position.Z ?? _model.Max.Z, back = rearTower?.Position.Z ?? _model.Min.Z;
            var mounts = HullMounts(MountKinds.Funnel, foreToAft: true).Where(m => m.Position.Z < front && m.Position.Z > back).ToList();
            if (mainTower is not null) mounts.AddRange(Nested(mainTower, MountKinds.Funnel));
            if (rearTower is not null) mounts.AddRange(Nested(rearTower, MountKinds.Funnel));
            foreach (var part in Candidates("funnel"))
            {
                int placed = 0;
                while (placed < _options.MaxFunnels && TryPlace(FittingRole.Funnel, part, Model(part), mounts, m => m.YawDegrees) is not null) placed++;
                if (placed > 0) return;
            }
        }

        /// <summary>Launchers on the centreline of destroyers and torpedo boats, or in pairs on the sides of light cruisers.</summary>
        private void PlaceTorpedoes()
        {
            if (_hull.Params.ShipType is not ("dd" or "tb" or "cl")) return;
            int tubes = _hull.Params.ShipType == "tb" ? 1 : _grade switch { 1 => 1, 2 => 2, 3 => 3, _ => 4 };
            int diameter = _grade switch { 1 => 18, 2 => 19, _ => 21 };
            // Launchers are "free" parts in parts.csv: they need open deck, not a mount point.
            var mounts = _model.Mounts.Where(m => (m.Mount.Kinds & MountKinds.DeckTorpedo) != 0)
                .Concat(OpenDeck()).OrderBy(m => Math.Abs(m.Position.Z)).ToList();
            int left = _options.MaxTorpedoMounts;
            for (; tubes > 0 && left > 0; tubes--)
            {
                string name = $"torpedo_x{tubes}";
                if (!_owner._catalog.Parts.TryGetValue(name, out var part) || part.Type != "torpedo" ||
                    _owner._catalog.FindGunModel($"{name}_{diameter}", _country, _hull.Params.ShipType, _grade) is not { } grade ||
                    _owner._builder.BuildPart(grade.Model, grade.Scale) is not { } model) continue;
                while (left > 0 && TryPlace(FittingRole.Torpedo, part, model, mounts,
                    m => Math.Abs(m.Position.X) < 0.5f ? 0f : m.Position.X > 0f ? 90f : -90f, grade) is not null) left--;
            }
        }

        private IEnumerable<ModelMount> OpenDeck()
        {
            var free = new PrefabMount(MountKinds.DeckTorpedo, 0f, 0f, false, false, false, 0, 0, 0f, 0f);
            for (float z = MathF.Ceiling(_model.Min.Z); z < _model.Max.Z; z++)
            {
                var deck = _model.Decks.Where(d => d.MinZ <= z && d.MaxZ >= z && d.MinX < 0f && d.MaxX > 0f).OrderByDescending(d => d.Y).Take(1);
                foreach (var d in deck) yield return new ModelMount($"free@{z:F0}", free, Matrix4x4.CreateTranslation(0f, d.Y, z));
            }
        }

        private void PlaceCasemates()
        {
            var casemates = _owner._catalog.Parts.Values.Where(p => p.Type == "gun" && KindsOf(p) == MountKinds.Casemate)
                .Where(p => p.CaliberInches <= 6f).OrderByDescending(p => p.CaliberInches).ToList();
            foreach (var mount in AllMounts(MountKinds.Casemate))
            {
                foreach (var gun in casemates)
                {
                    if (!mount.Mount.AcceptsGun(gun.CaliberInches, gun.Barrels) || GunModel(gun) is not { Model: { } model } found) continue;
                    if (Fits(model, Place(mount, mount.YawDegrees), mount, checkDeck: false, parent: null) is { } rects)
                    {
                        Add(new ShipFitting(FittingRole.Casemate, gun, model, mount.Key, Place(mount, mount.YawDegrees), found.Grade), rects);
                        break;
                    }
                }
            }
        }

        private void PlaceSecondaries(PartSpec main)
        {
            float target = _hull.Params.ShipType switch { "bb" or "bc" => _grade >= 4 ? 5f : 6f, "ca" => 4f, "cl" => 3f, _ => 2f };
            if (target >= main.CaliberInches) return;
            int barrels = _grade >= 4 ? 2 : 1;
            var guns = _owner._catalog.Parts.Values
                .Where(p => p.Type == "gun" && p.CaliberInches <= target && p.Barrels > 0 && p.Barrels <= 2 && !p.Params.Calls("need").Any() &&
                            (KindsOf(p) & MountKinds.Side) != 0)
                .OrderByDescending(p => p.CaliberInches).ThenBy(p => Math.Abs(p.Barrels - barrels)).ToList();
            var starboard = AllMounts(MountKinds.Side).Where(m => m.Position.X > 0.5f).OrderByDescending(m => m.Position.Z).ToList();
            var port = AllMounts(MountKinds.Side).Where(m => m.Position.X < -0.5f).ToList();
            int placed = 0;
            foreach (var mount in starboard)
            {
                if (placed >= _options.MaxSecondariesPerSide) break;
                var mirror = port.FirstOrDefault(m => Math.Abs(m.Position.X + mount.Position.X) < 0.5f &&
                    Math.Abs(m.Position.Y - mount.Position.Y) < 0.5f && Math.Abs(m.Position.Z - mount.Position.Z) < 0.5f);
                if (mirror is null) continue;
                foreach (var gun in guns)
                {
                    if (TryPlaceGun(FittingRole.SecondaryGun, gun, new[] { mount }, true, sideways: true) is not { } one) continue;
                    if (TryPlaceGun(FittingRole.SecondaryGun, gun, new[] { mirror }, true, sideways: true) is not null)
                    {
                        placed++;
                        break;
                    }
                    Remove(one);
                }
            }
        }

        private ShipFitting? TryPlaceGun(FittingRole role, PartSpec gun, IReadOnlyList<ModelMount> mounts, bool forward, bool sideways = false)
        {
            if (GunModel(gun) is not { Model: { } model } found) return null;
            var allowed = mounts.Where(m => m.Mount.AcceptsGun(gun.CaliberInches, gun.Barrels)).ToList();
            float Yaw(ModelMount m) => !sideways ? (forward ? 0f : 180f)
                : Math.Abs(m.YawDegrees) > 45f ? m.YawDegrees : m.Position.X > 0f ? 90f : -90f;
            return TryPlace(role, gun, model, allowed, Yaw, found.Grade);
        }

        private ShipFitting? TryPlace(FittingRole role, PartSpec part, ShipModel? model, IReadOnlyList<ModelMount> mounts,
            Func<ModelMount, float> yaw, GunModelGrade? grade = null)
        {
            if (model is null) return null;
            foreach (var mount in mounts)
            {
                var parent = Fittings.FirstOrDefault(f => mount.Key.StartsWith(f.MountKey + ">", StringComparison.Ordinal));
                var world = Place(mount, yaw(mount));
                if (Fits(model, world, mount, checkDeck: parent is null, parent) is not { } rects) continue;
                var fitting = new ShipFitting(role, part, model, mount.Key, world, grade);
                Add(fitting, rects);
                return fitting;
            }
            return null;
        }

        private static Matrix4x4 Place(ModelMount mount, float yawDegrees) =>
            Matrix4x4.CreateRotationY(yawDegrees * MathF.PI / 180f) * Matrix4x4.CreateTranslation(mount.Position);

        /// <summary>The space the part would take, or null if it overlaps another part or hangs off the deck.</summary>
        private List<(DeckRect, bool)>? Fits(ShipModel model, Matrix4x4 world, ModelMount mount, bool checkDeck, ShipFitting? parent)
        {
            if (Fittings.Any(f => f.MountKey == mount.Key)) return null;
            var feet = model.Footprints.Select(r => Transform(r, world)).ToList();
            var hang = model.Overhangs.Select(r => Transform(r, world)).ToList();
            foreach (var (rect, owner, overhang) in _taken)
            {
                if (ReferenceEquals(owner, parent)) continue;
                if (feet.Any(f => Conflict(f, rect, overhang))) return null;
                if (!overhang && hang.Any(h => Conflict(h, rect, true))) return null;
            }
            if (checkDeck && _model.Decks.Count > 0 && feet.Any(f => !OnDeck(f))) return null;
            return feet.Select(f => (f, false)).Concat(hang.Select(h => (h, true))).ToList();
        }

        // Footprints conflict at any height, because towers and barbettes are solid. Overhangs, such as
        // barrels, only conflict at about the same level, so a raised turret can fire over a lower one.
        private static bool Conflict(DeckRect a, DeckRect b, bool overhang) =>
            a.Overlaps(b, FootprintMargin) && (!overhang || Math.Abs(a.Y - b.Y) < SameLevel);

        private bool OnDeck(DeckRect foot)
        {
            float center = (foot.MinZ + foot.MaxZ) * 0.5f;
            var under = _model.Decks.Where(d => d.MinZ <= foot.MaxZ && d.MaxZ >= foot.MinZ && Math.Abs(d.Y - foot.Y) < 1.5f).ToList();
            return under.Any(d => d.MinZ <= center && d.MaxZ >= center) &&
                under.Min(d => d.MinZ) <= foot.MinZ + 0.5f && under.Max(d => d.MaxZ) >= foot.MaxZ - 0.5f &&
                under.All(d => d.MinX <= foot.MinX + 0.5f && d.MaxX >= foot.MaxX - 0.5f);
        }

        private static DeckRect Transform(DeckRect r, Matrix4x4 world)
        {
            var a = Vector3.Transform(new Vector3(r.MinX, r.Y, r.MinZ), world);
            var b = Vector3.Transform(new Vector3(r.MaxX, r.Y, r.MaxZ), world);
            var c = Vector3.Transform(new Vector3(r.MinX, r.Y, r.MaxZ), world);
            var d = Vector3.Transform(new Vector3(r.MaxX, r.Y, r.MinZ), world);
            var min = Vector3.Min(Vector3.Min(a, b), Vector3.Min(c, d));
            var max = Vector3.Max(Vector3.Max(a, b), Vector3.Max(c, d));
            return new DeckRect(min.X, max.X, min.Z, max.Z, a.Y);
        }

        private void Add(ShipFitting fitting, List<(DeckRect Rect, bool Overhang)> rects)
        {
            Fittings.Add(fitting);
            foreach (var (rect, overhang) in rects) _taken.Add((rect, fitting, overhang));
        }

        private void Remove(ShipFitting fitting)
        {
            Fittings.Remove(fitting);
            _taken.RemoveAll(t => ReferenceEquals(t.Owner, fitting));
        }

        private List<ModelMount> HullMounts(MountKinds kind, bool foreToAft)
        {
            var mounts = _model.Mounts.Where(m => (m.Mount.Kinds & kind) != 0 && Math.Abs(m.Position.X) < 0.5f);
            return (foreToAft ? mounts.OrderByDescending(m => m.Position.Z) : mounts.OrderBy(m => m.Position.Z)).ToList();
        }

        private IEnumerable<ModelMount> AllMounts(MountKinds kind) =>
            _model.Mounts.Where(m => (m.Mount.Kinds & kind) != 0)
                .Concat(Fittings.ToList().SelectMany(f => Nested(f, kind)));

        private static List<ModelMount> Nested(ShipFitting fitting, MountKinds kind) =>
            fitting.Model.Mounts.Where(m => (m.Mount.Kinds & kind) != 0)
                .Select(m => new ModelMount($"{fitting.MountKey}>{m.Key}", m.Mount, m.World * fitting.World)).ToList();

        private ShipModel? Model(PartSpec part) => _owner._builder.BuildPart(part.Model, part.Scale);

        private (ShipModel? Model, GunModelGrade? Grade) GunModel(PartSpec gun)
        {
            var grade = _owner._catalog.FindGunModel(gun.Name, _country, _hull.Params.ShipType, _grade);
            return grade is null ? (null, null) : (_owner._builder.BuildPart(grade.Model, grade.Scale), grade);
        }

        /// <summary>Compatible parts, those made for this hull's family first, then the most specific ones.</summary>
        private IEnumerable<PartSpec> Candidates(string type)
        {
            string family = _hull.Model.Split('_')[0];
            return _owner._catalog.Parts.Values
                .Where(p => p.Type == type && !p.Params.Calls("needunlock").Any() && IsCompatible(p, _hull, _country))
                .OrderByDescending(p => p.Model.StartsWith(family, StringComparison.OrdinalIgnoreCase))
                .ThenBy(p => p.Params.Calls("need").Select(n => n.Length).DefaultIfEmpty(99).Min())
                .ThenByDescending(p => p.Weight)
                .ThenBy(p => p.Name, StringComparer.Ordinal);
        }
    }
}
