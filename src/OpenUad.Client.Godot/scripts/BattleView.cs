using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenUad.Assets;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Client.Godot;

/// <summary>
/// The tactical sandbox: two default-outfitted ships fight in <see cref="BattleSimulation"/> and this view draws the result.
/// Nothing here feeds back into the simulation. Simulation X points to starboard of a ship heading along +Z, so it is
/// mirrored for Godot, as the ship meshes are.
/// </summary>
public sealed partial class BattleView : HSplitContainer
{
    private const int MaxEffects = 300, MaxShells = 512, MaxTicksPerFrame = 64;
    private const float SinkSeconds = 60f, ShipDistance = 420f, MaxSkipSeconds = 4 * 3600f;
    private bool _skipEffects;
    private static readonly float[] Speeds = { 1f, 4f, 16f };

    private readonly LoadedGameData _data;
    private readonly ParamStore _params;
    private readonly ShipCatalog _catalog;
    private readonly ShipOutfitter _outfitter;
    private readonly ShipRenderer _renderer;
    private readonly IReadOnlyList<PartSpec> _hulls;
    private readonly BattleRules _rules;

    private OptionButton _first = null!, _second = null!, _speed = null!, _follow = null!;
    private SpinBox _range = null!, _seed = null!;
    private Control _skirmishSetup = null!;
    private Button _start = null!, _pause = null!, _resolve = null!, _returnToFleet = null!;
    private RichTextLabel _status = null!, _log = null!;
    private Node3D _world = null!;
    private Camera3D _camera = null!;
    private MultiMesh _shells = null!, _torpedoes = null!;

    private BattleSimulation? _sim;
    private FleetEngagement? _fleetBattle;
    private bool _resolving;
    public event Action<FleetEngagement>? FleetBattleFinished;
    private readonly List<ShipVisual> _ships = new();
    private readonly List<Effect> _effects = new();
    private readonly List<string> _lines = new();
    private float _pending, _orbit = -2.2f, _pitch = 0.22f, _distance = ShipDistance;
    private bool _dragging;
    private double _statusAge;

    private sealed class ShipVisual
    {
        public required BattleShip Ship { get; init; }
        public required Node3D Node { get; init; }
        public required IReadOnlyList<Node3D> Guns { get; init; }
        public required MeshInstance3D[] Fires { get; init; }
        public required Label3D Label { get; init; }
        public Vector3 FromPosition, ToPosition;
        public float FromHeading, ToHeading;
        public int ShotsFired, HitsTaken;
    }

    private sealed class Effect
    {
        public required MeshInstance3D Node { get; init; }
        public required float Start { get; init; }
        public required float Life { get; init; }
        public required float Width { get; init; }
        public required float Height { get; init; }
    }

    public BattleView(LoadedGameData data, ShipCatalog catalog, ShipOutfitter outfitter, ShipRenderer renderer, IReadOnlyList<PartSpec> hulls)
    {
        (_data, _catalog, _outfitter, _renderer) = (data, catalog, outfitter, renderer);
        _hulls = hulls.Where(h => h.Params.ShipType != "tr").ToList();
        _params = data.Params;
        _rules = new BattleRules(_params, PenetrationTable.FromGameData(data));
        BuildUi();
    }

    public float Time => _sim?.Time ?? 0f;

    private void BuildUi()
    {
        var left = new VBoxContainer { CustomMinimumSize = new Vector2(380, 0) };
        AddChild(left);
        var skirmish = new VBoxContainer();
        _skirmishSetup = skirmish;
        left.AddChild(skirmish);
        _first = HullPicker(skirmish, "Your ship", "bc_5_britain");
        _second = HullPicker(skirmish, "Opponent", "bb_7_bismarck");

        var setup = new HBoxContainer();
        skirmish.AddChild(setup);
        setup.AddChild(new Label { Text = "Range (m)" });
        _range = new SpinBox { MinValue = 1000, MaxValue = 30000, Step = 500, Value = 12000 };
        setup.AddChild(_range);
        setup.AddChild(new Label { Text = "Seed" });
        _seed = new SpinBox { MinValue = 1, MaxValue = 999999, Value = 1 };
        setup.AddChild(_seed);

        var run = new HBoxContainer();
        left.AddChild(run);
        _start = new Button { Text = "Start battle" };
        _start.Pressed += Restart;
        run.AddChild(_start);
        _pause = new Button { Text = "Pause", ToggleMode = true };
        run.AddChild(_pause);
        _speed = new OptionButton();
        foreach (float s in Speeds) _speed.AddItem($"{s:F0}x");
        run.AddChild(_speed);
        _follow = new OptionButton { FitToLongestItem = false, ClipText = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        SetSkirmishFollowChoices();
        _follow.ItemSelected += _ => _distance = ShipDistance;
        run.AddChild(_follow);

        _resolve = new Button { Text = "Resolve remaining battle", Visible = false };
        _resolve.Pressed += () => _resolving = _fleetBattle is { Result: null };
        left.AddChild(_resolve);
        _returnToFleet = new Button { Text = "Return to fleet", Visible = false, Disabled = true };
        _returnToFleet.Pressed += () =>
        {
            if (_fleetBattle is { Result: not null } encounter) FleetBattleFinished?.Invoke(encounter);
        };
        left.AddChild(_returnToFleet);

        _status = new RichTextLabel { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsStretchRatio = 2f };
        left.AddChild(_status);
        _log = new RichTextLabel { SizeFlagsVertical = SizeFlags.ExpandFill, ScrollFollowing = true };
        left.AddChild(_log);
        left.AddChild(new Label { Text = "Drag to orbit, scroll to zoom" });

        var container = new SubViewportContainer { Stretch = true, SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        container.GuiInput += OnViewInput;
        AddChild(container);
        var viewport = new SubViewport { Size = new Vector2I(960, 720), RenderTargetUpdateMode = SubViewport.UpdateMode.WhenParentVisible, OwnWorld3D = true };
        container.AddChild(viewport);
        SeaScene.AddTo(viewport, 400000f, 1500f);
        _camera = new Camera3D { Near = 2f, Far = 250000f, Position = new Vector3(0, 60, -400) };
        viewport.AddChild(_camera);
        _world = new Node3D();
        viewport.AddChild(_world);
        _shells = AddSwarm(viewport, new SphereMesh { Radius = 1f, Height = 2f, RadialSegments = 8, Rings = 4 }, new Color(1f, 0.75f, 0.35f), MaxShells);
        _torpedoes = AddSwarm(viewport, new BoxMesh { Size = new Vector3(1.6f, 0.2f, 60f) }, new Color(0.75f, 0.85f, 0.9f), 64);
    }

    private OptionButton HullPicker(Container parent, string label, string wanted)
    {
        parent.AddChild(new Label { Text = label });
        var picker = new OptionButton { FitToLongestItem = false, ClipText = true };
        foreach (var hull in _hulls) picker.AddItem($"{hull.Params.ShipType.ToUpperInvariant()}  {hull.DisplayName}  [{hull.Name}]");
        Pick(picker, wanted);
        parent.AddChild(picker);
        return picker;
    }

    private void Pick(OptionButton picker, string name)
    {
        for (int i = 0; i < _hulls.Count; i++)
        {
            if (!_hulls[i].Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            picker.Selected = i;
            return;
        }
        GD.PushWarning($"Hull '{name}' is not in the catalog.");
    }

    private static MultiMesh AddSwarm(Node parent, Mesh mesh, Color color, int capacity)
    {
        var swarm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = mesh, InstanceCount = capacity, VisibleInstanceCount = 0 };
        parent.AddChild(new MultiMeshInstance3D
        {
            Multimesh = swarm,
            MaterialOverride = new StandardMaterial3D { AlbedoColor = color, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            // Instances move all over the battle, so never cull the group by its resting bounds.
            CustomAabb = new Aabb(new Vector3(-60000, -100, -60000), new Vector3(120000, 30000, 120000)),
        });
        return swarm;
    }

    /// <summary>Starts a battle from the command line and runs it up to <paramref name="seconds"/>.</summary>
    public void Start(string first, string second, float rangeMeters, ulong seed, float seconds, int follow)
    {
        Pick(_first, first);
        Pick(_second, second);
        _range.Value = rangeMeters;
        _seed.Value = seed;
        _follow.Selected = Math.Clamp(follow, 0, 2);
        Restart();
        _skipEffects = true;
        while (_sim is not null && _sim.Time < Math.Min(seconds, MaxSkipSeconds)) Step();
        _skipEffects = false;
        UpdateStatus();
    }

    private void Restart()
    {
        if (_fleetBattle is not null) return;
        ResetBattle();
        if (_first.Selected < 0 || _second.Selected < 0) return;

        try
        {
            var sim = new BattleSimulation(_rules, (ulong)_seed.Value);
            float range = (float)_range.Value;
            AddShip(sim, _hulls[_first.Selected], 0, 0f, 0f);
            AddShip(sim, _hulls[_second.Selected], 1, range, 0f);
            _sim = sim;
            Log("The ships open the battle " + range.ToString("N0") + " m apart.");
        }
        catch (Exception ex) when (ex is System.IO.IOException or System.IO.InvalidDataException or ArgumentException)
        {
            foreach (Node child in _world.GetChildren()) child.QueueFree();
            _ships.Clear();
            Log($"Cannot start the battle: {ex.Message}");
            GD.PushError($"Cannot start the battle: {ex.Message}");
        }
        UpdateStatus();
    }

    public void StartFleetBattle(FleetEngagement encounter, IReadOnlyDictionary<BattleShipSpec, OutfittedShip> outfits)
    {
        ResetBattle();
        var sim = encounter.Simulation;
        try
        {
            for (int i = 0; i < encounter.Fleet.Count; i++)
                AddVisual(sim.Ships[i], outfits[encounter.Fleet[i].Spec]);
        }
        catch
        {
            ResetBattle();
            throw;
        }
        _sim = sim;
        _fleetBattle = encounter;
        _skirmishSetup.Hide();
        _start.Hide();
        _resolve.Show();
        _resolve.Disabled = false;
        _returnToFleet.Show();
        _returnToFleet.Disabled = true;
        _pause.SetPressedNoSignal(false);
        _follow.Clear();
        foreach (var visual in _ships) _follow.AddItem(visual.Ship.Spec.Name);
        _follow.AddItem("Overview");
        int commissioned = _ships.FindLastIndex(v => v.Ship.Spec.Side == 0 &&
            encounter.Fleet[v.Ship.Id] is { Blueprint: not null, IsStartingShip: false });
        _follow.Select(Math.Max(0, commissioned));
        _distance = ShipDistance;
        UpdateStatus();
    }

    public void LeaveFleetBattle()
    {
        ResetBattle();
        _fleetBattle = null;
        _skirmishSetup.Show();
        _start.Show();
        _resolve.Hide();
        _returnToFleet.Hide();
        SetSkirmishFollowChoices();
        UpdateStatus();
    }

    private void SetSkirmishFollowChoices()
    {
        _follow.Clear();
        _follow.AddItem("Follow your ship");
        _follow.AddItem("Follow opponent");
        _follow.AddItem("Overview");
        _follow.Select(0);
    }

    private void ResetBattle()
    {
        foreach (Node child in _world.GetChildren()) child.QueueFree();
        _ships.Clear();
        _effects.Clear();
        _lines.Clear();
        _sim = null;
        _pending = 0f;
        _resolving = false;
        _shells.VisibleInstanceCount = 0;
        _torpedoes.VisibleInstanceCount = 0;
        _log.Text = "";
    }

    private void AddShip(BattleSimulation sim, PartSpec hull, int side, float x, float z)
    {
        float tonnage = (hull.TonnageMin + hull.TonnageMax) * 0.5f;
        var outfit = _outfitter.Outfit(hull, tonnage) ?? throw new System.IO.InvalidDataException($"Prefab '{hull.Model}' has no hull sections.");
        int year = OutfittedDesign.YearOf(hull);
        var design = OutfittedDesign.Fit(outfit, tonnage, OutfittedDesign.DefaultSpeed(hull, _catalog), DesignTech.ForYear(_data, year), _catalog, _params);
        var spec = OutfittedDesign.ToBattleSpec(outfit, design, _catalog, TorpedoTech.ForYear(_data, year), side);
        var ship = sim.AddShip(spec, x, z, 0f, design.DesignSpeedKnots * 0.6f);
        AddVisual(ship, outfit);
    }

    private void AddVisual(BattleShip ship, OutfittedShip outfit)
    {
        var node = _renderer.Build(outfit, out var fittings);
        _world.AddChild(node);
        var nodes = fittings.ToDictionary(f => f.Fitting, f => f.Node, ReferenceEqualityComparer.Instance as IEqualityComparer<ShipFitting>);
        var fires = Enumerable.Range(0, 10).Select(i =>
        {
            var fire = new MeshInstance3D
            {
                Mesh = new SphereMesh { Radius = 1f, Height = 2f, RadialSegments = 12, Rings = 6 },
                MaterialOverride = Glow(new Color(1f, 0.42f, 0.08f, 0.75f)),
                Position = new Vector3(0f, outfit.HullModel.Max.Y * 0.45f, ship.Sections[i].CenterZ),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Visible = false,
            };
            node.AddChild(fire);
            return fire;
        }).ToArray();
        // Ships fight many kilometres apart, so mark them at a constant size on screen.
        var label = new Label3D
        {
            Text = ship.Spec.Name,
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            FixedSize = true,
            NoDepthTest = true,
            PixelSize = 0.0007f,
            FontSize = 28,
            OutlineSize = 8,
            Modulate = ship.Spec.Side == 0 ? new Color(0.7f, 0.9f, 1f) : new Color(1f, 0.75f, 0.65f),
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        _world.AddChild(label);
        var visual = new ShipVisual { Ship = ship, Node = node, Guns = OutfittedDesign.Guns(outfit, _catalog).Select(g => nodes[g.Fitting]).ToArray(), Fires = fires, Label = label };
        visual.FromPosition = visual.ToPosition = Place(ship.X, 0f, ship.Z);
        visual.FromHeading = visual.ToHeading = ship.Heading;
        _ships.Add(visual);
    }

    private static Vector3 Place(float x, float y, float z) => new(-x, y, z);

    private static StandardMaterial3D Glow(Color color) => new()
    {
        AlbedoColor = color,
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
    };

    public override void _Process(double delta)
    {
        if (_sim is null || !IsVisibleInTree()) return;
        if (_resolving)
        {
            _skipEffects = true;
            for (int i = 0; i < 512 && _fleetBattle is { Result: null }; i++) Step();
            _skipEffects = false;
            _pending = 0f;
        }
        else if (!_pause.ButtonPressed && _fleetBattle?.Result is null)
        {
            _pending += (float)delta * Speeds[Math.Max(0, _speed.Selected)];
            for (int i = 0; _pending >= BattleSimulation.TickSeconds && i < MaxTicksPerFrame; i++)
            {
                _pending -= BattleSimulation.TickSeconds;
                Step();
                if (_fleetBattle?.Result is not null) break;
            }
            _pending = MathF.Min(_pending, BattleSimulation.TickSeconds);
        }
        DrawBattle(_resolving || _fleetBattle?.Result is not null ? 1f : _pending / BattleSimulation.TickSeconds);
        _statusAge += delta;
        if (_statusAge > 0.25)
        {
            _statusAge = 0;
            UpdateStatus();
        }
    }

    private void Step()
    {
        bool over = _sim!.Winner is not null;
        var events = _fleetBattle is { } encounter ? encounter.Step() : _sim.NextTick();
        foreach (var v in _ships)
        {
            (v.FromPosition, v.FromHeading) = (v.ToPosition, v.ToHeading);
            (v.ToPosition, v.ToHeading) = (Place(v.Ship.X, 0f, v.Ship.Z), v.Ship.Heading);
        }
        foreach (var e in events) Show(e);
        if (_fleetBattle?.Result is not null)
        {
            _resolving = false;
            _resolve.Disabled = true;
            _returnToFleet.Disabled = false;
            UpdateStatus();
        }
        else if (!over && _sim.Winner is { } winner)
            Log(winner < 0 ? "The battle is a draw." : $"{_ships[winner].Ship.Spec.Name} wins.");
    }

    private void Show(BattleEvent e)
    {
        var at = Place(e.X, e.Y, e.Z);
        var visual = _ships.FirstOrDefault(v => v.Ship == e.Ship);
        string name = e.Ship?.Spec.Name ?? "";
        switch (e.Kind)
        {
            case BattleEventKind.GunFired:
                visual!.ShotsFired += e.Shots;
                var gun = visual.Guns[e.Index];
                var bow = new Basis(Vector3.Up, -Mathf.DegToRad(e.Ship!.Heading + e.Ship.Guns[e.Index].Bearing));
                AddEffect(at + bow * new Vector3(0f, gun.Position.Y - e.Y + 1.5f, 4f + e.CaliberInch), new Color(1f, 0.8f, 0.4f, 0.9f), e.CaliberInch * 0.5f, e.CaliberInch * 0.5f, 0.35f);
                break;
            case BattleEventKind.Splash:
                AddEffect(at, new Color(0.88f, 0.94f, 1f, 0.6f), 1.5f + e.CaliberInch * 0.4f, 8f + e.CaliberInch * 3.5f, 4f, column: true);
                break;
            case BattleEventKind.Hit:
                visual!.HitsTaken++;
                AddEffect(at, new Color(1f, 0.5f, 0.15f, 0.9f), 3f + e.CaliberInch * 0.6f, 3f + e.CaliberInch * 0.6f, 1f);
                if (e.Result is HitResult.Penetration or HitResult.OverPenetration && e.CaliberInch >= 8f)
                    Log($"{e.CaliberInch:F0}-inch shell {(e.Result == HitResult.Penetration ? "penetrates" : "passes through")} {name} ({e.Damage:N0} damage).");
                break;
            case BattleEventKind.TorpedoLaunched:
                Log($"{name} launches torpedoes.");
                break;
            case BattleEventKind.TorpedoHit:
                visual!.HitsTaken++;
                AddEffect(at, new Color(0.9f, 0.95f, 1f, 0.9f), 14f, 70f, 6f, column: true);
                Log($"Torpedo hits {name} ({e.Damage:N0} damage).");
                break;
            case BattleEventKind.TorpedoDud:
                Log($"A torpedo fails to explode against {name}.");
                break;
            case BattleEventKind.TorpedoPremature:
                AddEffect(at, new Color(0.9f, 0.95f, 1f, 0.7f), 10f, 35f, 5f, column: true);
                break;
            case BattleEventKind.Detonation:
                AddEffect(at, new Color(1f, 0.6f, 0.2f, 0.95f), 35f, 60f, 4f);
                Log($"Magazine explosion aboard {name} ({e.Damage:N0} damage).");
                break;
            case BattleEventKind.GunDestroyed when e.Ship!.Guns[e.Index].Spec.IsMain:
                Log($"{name} loses a main turret.");
                break;
            case BattleEventKind.Sunk:
                Log($"{name} sinks ({e.Ship!.SinkReason}).");
                break;
        }
    }

    private void Log(string text)
    {
        _lines.Add($"{TimeSpan.FromSeconds(Time):h\\:mm\\:ss}  {text}");
        if (_lines.Count > 200) _lines.RemoveAt(0);
        _log.Text = string.Join("\n", _lines);
    }

    private void AddEffect(Vector3 at, Color color, float width, float height, float life, bool column = false)
    {
        if (_skipEffects) return;
        if (_effects.Count >= MaxEffects) Drop(0);
        var node = new MeshInstance3D
        {
            Mesh = column ? new CylinderMesh { TopRadius = 0.15f, BottomRadius = 1f, Height = 1f, RadialSegments = 10 } : new SphereMesh { Radius = 1f, Height = 1f, RadialSegments = 12, Rings = 6 },
            MaterialOverride = Glow(color),
            Position = at,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        _world.AddChild(node);
        _effects.Add(new Effect { Node = node, Start = Time, Life = life, Width = width, Height = height });
    }

    private void Drop(int index)
    {
        _effects[index].Node.QueueFree();
        _effects.RemoveAt(index);
    }

    private void DrawBattle(float fraction)
    {
        float now = Time + (fraction - 1f) * BattleSimulation.TickSeconds;
        foreach (var v in _ships)
        {
            float turn = Mathf.Wrap(v.ToHeading - v.FromHeading, -180f, 180f);
            float heading = v.FromHeading + turn * fraction;
            float sinking = v.Ship.IsSunk ? Math.Clamp((now - v.Ship.SunkAt) / SinkSeconds, 0f, 1f) : 0f;
            var position = v.FromPosition.Lerp(v.ToPosition, fraction) + Vector3.Down * (sinking * 45f + v.Ship.FloodingRatio * 2f);
            v.Node.Transform = new Transform3D(new Basis(Vector3.Up, -Mathf.DegToRad(heading)) * new Basis(Vector3.Back, sinking * 0.6f), position);
            v.Node.Visible = sinking < 1f;
            v.Label.Visible = sinking < 1f;
            v.Label.Position = position + Vector3.Up * (45f + position.DistanceTo(_camera.Position) * 0.015f);
            for (int i = 0; i < v.Guns.Count; i++)
                v.Guns[i].Basis = new Basis(Vector3.Up, -Mathf.DegToRad(v.Ship.Guns[i].Bearing));
            for (int i = 0; i < v.Fires.Length; i++)
            {
                v.Fires[i].Visible = v.Ship.Sections[i].OnFire || v.Ship.Sections[i + 10].OnFire || v.Ship.Sections[i + 20].OnFire;
                float flicker = 1f + 0.25f * MathF.Sin(now * 9f + i * 2.1f);
                v.Fires[i].Scale = new Vector3(v.Ship.Spec.Beam * 0.16f, v.Ship.Spec.Beam * 0.3f * flicker, v.Ship.Spec.Beam * 0.16f);
            }
        }

        for (int i = _effects.Count - 1; i >= 0; i--)
        {
            var e = _effects[i];
            float t = (now - e.Start) / e.Life;
            if (t >= 1f)
            {
                Drop(i);
                continue;
            }
            t = MathF.Max(0f, t);
            float grow = MathF.Sin(MathF.PI * (0.15f + 0.85f * t));
            e.Node.Scale = new Vector3(e.Width * (0.6f + 0.6f * t), MathF.Max(0.05f, e.Height * grow), e.Width * (0.6f + 0.6f * t));
            e.Node.Transparency = t * t;
        }

        int count = Math.Min(MaxShells, _sim!.Shells.Count);
        _shells.VisibleInstanceCount = count;
        for (int i = 0; i < count; i++)
        {
            var (x, y, z) = _sim.Shells[i].PositionAt(now);
            var at = Place(x, y, z);
            // Real shells would be invisible, so keep them a few pixels wide at any distance.
            float size = MathF.Max(0.5f, at.DistanceTo(_camera.Position) * 0.0016f);
            _shells.SetInstanceTransform(i, new Transform3D(Basis.FromScale(Vector3.One * size), at));
        }
        count = Math.Min(_torpedoes.InstanceCount, _sim.TorpedoesInWater.Count);
        _torpedoes.VisibleInstanceCount = count;
        for (int i = 0; i < count; i++)
        {
            var t = _sim.TorpedoesInWater[i];
            _torpedoes.SetInstanceTransform(i, new Transform3D(new Basis(Vector3.Up, -Mathf.DegToRad(t.Heading)), Place(t.X, 0.4f, t.Z)));
        }
        MoveCamera(fraction);
    }

    private void MoveCamera(float fraction)
    {
        if (_ships.Count < 2) return;
        Vector3 At(int i) => _ships[i].FromPosition.Lerp(_ships[i].ToPosition, fraction);
        int opponent = _ships.FindIndex(s => s.Ship.Spec.Side == 1);
        bool overview = _follow.Selected == _ships.Count;
        int followed = overview ? 0 : Math.Clamp(_follow.Selected, 0, _ships.Count - 1);
        var focus = overview ? (At(0) + At(opponent)) * 0.5f : At(followed) + Vector3.Up * 12f;
        float pitch = overview ? MathF.Max(0.6f, _pitch) : _pitch;
        // Orbit relative to the line between the ships, so the enemy stays in the background.
        var line = _ships[followed].Ship.Spec.Side == 1 ? At(0) - At(followed) : At(opponent) - At(followed);
        float angle = MathF.Atan2(line.X, line.Z) + MathF.PI + 2.2f + _orbit + 0.35f;
        // The overview keeps both ships in sight, however far apart they are.
        float distance = overview ? line.Length() * 1.3f * _distance / ShipDistance : _distance;
        var offset = new Vector3(MathF.Sin(angle) * MathF.Cos(pitch), MathF.Sin(pitch), MathF.Cos(angle) * MathF.Cos(pitch)) * distance;
        _camera.Position = focus + offset;
        _camera.LookAt(focus, Vector3.Up);
    }

    private void OnViewInput(InputEvent input)
    {
        switch (input)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } button:
                _dragging = button.Pressed;
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp }:
                _distance = MathF.Max(80f, _distance * 0.88f);
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelDown }:
                _distance = MathF.Min(30000f, _distance / 0.88f);
                break;
            case InputEventMouseMotion motion when _dragging:
                _orbit -= motion.Relative.X * 0.006f;
                _pitch = Math.Clamp(_pitch + motion.Relative.Y * 0.004f, 0.03f, 1.5f);
                break;
        }
    }

    private void UpdateStatus()
    {
        if (_sim is null || _ships.Count < 2)
        {
            _status.Text = "Pick two ships and start the battle.";
            return;
        }
        var opponent = _ships.First(v => v.Ship.Spec.Side == 1);
        var lines = new List<string> { $"Time {TimeSpan.FromSeconds(Time):h\\:mm\\:ss}, distance {BattleSimulation.Distance(_ships[0].Ship, opponent.Ship):N0} m" };
        if (_fleetBattle?.Result is { } result)
            lines.Add(result.Winner < 0 ? "Battle ended in a draw." : result.Winner == 0 ? "Your fleet won." : "The opposing fleet won.");
        foreach (var v in _ships)
        {
            var s = v.Ship;
            int main = s.Guns.Count(g => g.Spec.IsMain), working = s.Guns.Count(g => g.Spec.IsMain && !g.IsDestroyed);
            lines.Add("");
            lines.Add($"{s.Spec.Name} ({s.Spec.Tonnage:N0} t, belt {s.Spec.Armor.BeltInches:F1} in){(s.IsSunk ? $": sunk by {s.SinkReason}" : "")}");
            lines.Add($"  Damage {s.StructureRatio:P0}, flooding {s.FloodingRatio:P0}, sections on fire {s.Sections.Count(x => x.OnFire)} of {s.Sections.Count}");
            lines.Add($"  {s.SpeedKnots:F0} kn, main turrets {working} of {main}, aim {s.AimProgress:P0}");
            lines.Add($"  {v.ShotsFired} shells fired, {v.HitsTaken} hits taken");
        }
        var scroll = _status.GetVScrollBar();
        double position = scroll.Value;
        _status.Text = string.Join("\n", lines);
        scroll.Value = position;
    }
}
