using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenUad.Assets;
using OpenUad.Core;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Client.Godot;

/// <summary>
/// The tactical sandbox: two default-outfitted ships fight in <see cref="BattleSimulation"/> and this view draws the result.
/// Nothing here feeds back into the simulation. Simulation X points to starboard of a ship heading along +Z, so it is
/// mirrored for Godot, as the ship meshes are.
/// </summary>
public sealed partial class BattleView : Control
{
    private const int MaxEffects = 300, MaxShells = 512, MaxTicksPerFrame = 64;
    private const float SinkSeconds = 60f, ShipDistance = 340f, MaxSkipSeconds = 4 * 3600f;
    private bool _skipEffects;
    // The original offers the same steps of time compression.
    private static readonly float[] Speeds = { 1f, 2f, 3f, 5f, 10f, 30f };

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
    private Button _start = null!, _pause = null!, _resolve = null!, _leave = null!, _returnToFleet = null!, _saveBattle = null!;
    private CheckBox _fleetSkirmishToggle = null!, _sharedDesignsToggle = null!;
    private OptionButton _playerNationPicker = null!, _enemyNationPicker = null!;
    private SpinBox _playerYearBox = null!, _enemyYearBox = null!, _playerSpread = null!, _enemySpread = null!;
    private readonly Dictionary<string, SpinBox> _playerClassBoxes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SpinBox> _enemyClassBoxes = new(StringComparer.OrdinalIgnoreCase);
    private RichTextLabel _status = null!, _log = null!;
    private SectionMap _sectionMap = null!;
    private GunCards _gunCards = null!;
    private Label _crewComplement = null!, _crewLevel = null!;
    private Label[] _crewSkills = Array.Empty<Label>(), _crewStations = Array.Empty<Label>();
    private PanelContainer _divisionCard = null!;
    private PanelContainer _ordersPanel = null!;
    private Label _divisionTitle = null!, _divisionFormation = null!, _divisionStats = null!, _objectiveLabel = null!;
    private BattleResultPanel _resultPanel = null!;
    private bool _resultShown;
    private Label _timeLabel = null!, _shipCardTitle = null!;
    private Button _setupToggle = null!;
    private Node3D _world = null!;
    private SeaScene.Sea _sea = null!;
    private BattleConditionOptions _conditionOptions = null!;
    private ShipStatTable _stats = null!;
    private OptionButton _daytime = null!, _weather = null!, _wind = null!, _waves = null!;
    private Camera3D _camera = null!;
    private MultiMesh _shells = null!, _torpedoes = null!;

    private BattleSimulation? _sim;
    private FleetEngagement? _fleetBattle;
    private string? _playerFlagToken;
    private string? _enemyFlagToken;
    private string? _playerFlagGovernment;
    private string? _enemyFlagGovernment;
    private readonly IReadOnlyList<string> _flagDirectories;
    private bool _resolving;
    public event Action<FleetEngagement>? FleetBattleFinished;
    private readonly List<ShipVisual> _ships = new();
    private const int MaxBursts = 160;
    // Bursts expire on battle time, like the other effects, so pausing holds them and fast play shortens them.
    private readonly List<(GpuParticles3D Node, float End)> _bursts = new();
    private static readonly StringName ShipInverse = "ship_inverse";
    private float _effectSpeed = 1f;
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
        public required Node3D[] Fires { get; init; }
        public required bool[] Burning { get; init; }
        public required ShaderMaterial Scorch { get; init; }
        public required float[] ScorchLevels { get; init; }
        public Transform3D ShipInverse { get; set; }
        public required float SternZ { get; init; }
        public required bool[] GunWrecked { get; init; }
        public required Node3D[] Smoke { get; init; }
        public required GpuParticles3D ScreenSmoke { get; init; }
        public required MeshInstance3D Wake { get; init; }
        public ShipProfile? Profile { get; init; }
        public required GpuParticles3D BowWave { get; init; }
        public required float BowZ { get; init; }
        public float Travelled { get; set; }
        public Vector3? Drawn { get; set; }
        public required Label3D Label { get; init; }
        public required MeshInstance3D GunRing { get; init; }
        /// <summary>Each gun's barrels with their resting transforms, raised to the range of the target.</summary>
        public required (Node3D Node, Transform3D Resting)[][] Barrels { get; init; }
        public required float[] Elevation { get; init; }
        public required float[] WantedElevation { get; init; }
        public float AimedAt = float.NegativeInfinity, LastDrawn;
        /// <summary>Battle time each gun last fired and how far its barrels run back, in metres.</summary>
        public required float[] FiredAt { get; init; }
        public required float[] RecoilMeters { get; init; }
        public required bool[] Recoiling { get; init; }
        public required MeshInstance3D TorpedoRing { get; init; }
        public Vector3 FromPosition, ToPosition;
        public float FromHeading, ToHeading;
        public int ShotsFired, HitsTaken, HitsScored, TorpedoHitsScored;
        public float DamageDealt;
    }

    private sealed class Effect
    {
        public required MeshInstance3D Node { get; init; }
        public required float Start { get; init; }
        public required float Life { get; init; }
        public required float Width { get; init; }
        public required float Height { get; init; }
    }

    public BattleView(LoadedGameData data, ShipCatalog catalog, ShipOutfitter outfitter, ShipRenderer renderer,
        IReadOnlyList<PartSpec> hulls, IReadOnlyList<string>? flagDirectories = null)
    {
        (_data, _catalog, _outfitter, _renderer) = (data, catalog, outfitter, renderer);
        _flagDirectories = flagDirectories ?? Array.Empty<string>();
        _hulls = hulls.Where(h => h.Params.ShipType != "tr").ToList();
        _params = data.Params;
        _rules = new BattleRules(_params, PenetrationTable.FromGameData(data)) { CrewLevels = CrewTrainingLevel.FromGameData(data) };
        BuildUi();
    }

    public float Time => _sim?.Time ?? 0f;

    /// <summary>Saved-battle metadata: kind, title and mission id, set by the shell before a battle starts.</summary>
    public string BattleKind { get; set; } = "skirmish";
    public string BattleTitle { get; set; } = "";
    public string? BattleMissionId { get; set; }
    /// <summary>True for a skirmish started from the battle tab: the result card closes back to the setup, not the fleet tab.</summary>
    public bool StandaloneEngagement { get; set; }
    /// <summary>Campaign battles are saved with the campaign's pending encounter through this callback.</summary>
    public bool CanSaveBattle { get; set; } = true;
    public Func<string?>? CampaignSaveCallback { get; set; }

    private void BuildUi()
    {
        // Full-bleed 3D scene with translucent HUD cards floating over it, as in the original's battles.
        var container = new SubViewportContainer { Stretch = true };
        container.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        container.GuiInput += OnViewInput;
        AddChild(container);
        var viewport = new SubViewport { Size = new Vector2I(960, 720), RenderTargetUpdateMode = SubViewport.UpdateMode.WhenParentVisible, OwnWorld3D = true };
        container.AddChild(viewport);
        _sea = SeaScene.AddTo(viewport, 3000000f, 1500f);
        _camera = new Camera3D { Near = 2f, Far = 2000000f, Position = new Vector3(0, 60, -400) };
        viewport.AddChild(_camera);
        _world = new Node3D();
        viewport.AddChild(_world);
        _shells = AddSwarm(viewport, new SphereMesh { Radius = 1f, Height = 2f, RadialSegments = 8, Rings = 4 }, new Color(1f, 0.75f, 0.35f), MaxShells);
        _torpedoes = AddSwarm(viewport, new BoxMesh { Size = new Vector3(1.6f, 0.2f, 60f) }, new Color(0.75f, 0.85f, 0.9f), 64);

        // The after-action card sits over the 3D view once the battle is decided.
        _resultPanel = new BattleResultPanel { Visible = false };
        _resultPanel.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _resultPanel.Dismissed += OnResultDismissed;
        container.AddChild(_resultPanel);

        var overlay = new Control { MouseFilter = MouseFilterEnum.Ignore };
        overlay.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(overlay);

        // Left column: clock/tempo card, skirmish setup (toggleable), Shoot Info and Report.
        var left = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        left.AnchorLeft = 0f;
        left.AnchorRight = 0f;
        left.AnchorTop = 0f;
        left.AnchorBottom = 1f;
        left.OffsetLeft = 12f;
        left.OffsetRight = 372f;
        left.OffsetTop = 10f;
        left.OffsetBottom = -14f;
        left.AddThemeConstantOverride("separation", 8);
        overlay.AddChild(left);

        var (clockCard, clockBox) = Ui.Panel();
        clockCard.MouseFilter = MouseFilterEnum.Stop;
        left.AddChild(clockCard);
        var clockRow = new HBoxContainer();
        clockRow.AddThemeConstantOverride("separation", 6);
        clockBox.AddChild(clockRow);
        _timeLabel = Ui.Label("0:00:00", 20, UiTheme.TextPrimary);
        _timeLabel.CustomMinimumSize = new Vector2(94, 0);
        clockRow.AddChild(_timeLabel);
        _pause = new Button { Text = Loc.T("battle.pause", "Pause"), ToggleMode = true, TooltipText = "Pause or resume the battle (Space)." };
        _pause.Toggled += _ => UpdateStatus();
        clockRow.AddChild(_pause);
        _speed = new OptionButton { TooltipText = Loc.T("battle.speedTip", "Simulation speed.") };
        foreach (float s in Speeds) _speed.AddItem($"{s:F0}x");
        _speed.ItemSelected += _ => UpdateStatus();
        clockRow.AddChild(_speed);
        _setupToggle = new Button { Text = Loc.T("battle.setup", "Setup"), ToggleMode = true, ButtonPressed = true, TooltipText = "Show or hide the skirmish setup." };
        _setupToggle.Toggled += _ => ApplySetupVisibility();
        clockRow.AddChild(_setupToggle);
        _follow = new OptionButton
        {
            FitToLongestItem = false, ClipText = true, SizeFlagsHorizontal = SizeFlags.ExpandFill,
            TooltipText = Loc.T("battle.cameraTip", "Ship or overview the camera follows."),
        };
        SetSkirmishFollowChoices();
        _follow.ItemSelected += _ =>
        {
            _distance = ShipDistance;
            // Orders go to the newly followed ship at once, so the controls must show its orders now.
            if (_helm is not null) SyncOrders();
        };
        clockBox.AddChild(_follow);

        _resolve = new Button { Text = Loc.T("battle.resolve", "Resolve remaining"), Visible = false,
            TooltipText = Loc.T("battle.resolveTip", "Hand the rest of the battle to your captains and jump to its end.") };
        _resolve.Pressed += () =>
        {
            _resolving = _fleetBattle is { Result: null };
            // Resolving hands the player's ships back to their captains, who fight on their own judgement.
            if (_resolving && _sim is not null)
                foreach (var ship in _sim.Ships.Where(s => s.Spec.Side == 0))
                    (ship.ManualHelm, ship.HoldFire, ship.HoldTorpedoes, ship.OrderedTarget) = (false, false, false, null);
        };
        // As in the original, the player may leave once no enemy in sight is within reach of their guns, after half an hour.
        _leave = new Button { Text = Loc.T("battle.leave", "Leave battle"), Visible = false, Disabled = true,
            TooltipText = Loc.T("battle.leaveTip", "Available after 30 minutes when no enemy in sight is within gun range") };
        _leave.Pressed += () =>
        {
            if (_fleetBattle is not { } encounter || !encounter.Leave(0))
            {
                UpdateStatus();
                return;
            }
            _resolving = false;
            _resolve.Disabled = true;
            _leave.Disabled = true;
            _returnToFleet.Disabled = false;
            UpdateStatus();
        };
        _returnToFleet = new Button { Text = Loc.T("battle.return", "Return to fleet"), Visible = false, Disabled = true,
            TooltipText = Loc.T("battle.returnTip", "Apply the battle result to your campaign fleet.") };
        _returnToFleet.Pressed += () =>
        {
            if (_fleetBattle is { Result: not null } encounter && !StandaloneEngagement) FleetBattleFinished?.Invoke(encounter);
        };
        var fleetRow = new HBoxContainer();
        fleetRow.AddThemeConstantOverride("separation", 6);
        _saveBattle = new Button { Text = Loc.T("battle.save", "Save battle"), Visible = false,
            TooltipText = Loc.T("battle.saveTip", "Save this battle's ships, divisions, orders, timer, weather, shells and torpedoes to resume later.") };
        _saveBattle.Pressed += SaveCurrentBattle;
        fleetRow.AddChild(_resolve);
        fleetRow.AddChild(_leave);
        fleetRow.AddChild(_returnToFleet);
        fleetRow.AddChild(_saveBattle);
        clockBox.AddChild(fleetRow);

        var (skirmishPanel, skirmish) = Ui.Panel(Loc.T("battle.skirmishSetup", "Skirmish setup"));
        _skirmishSetup = skirmishPanel;
        skirmishPanel.MouseFilter = MouseFilterEnum.Stop;
        left.AddChild(skirmishPanel);
        _first = HullPicker(skirmish, "Your ship", "bc_5_britain");
        _second = HullPicker(skirmish, "Opponent", "bb_7_bismarck");
        // Full skirmish setup: nations, years and ship counts per class (checked to use instead of the single-ship duel).
        _fleetSkirmishToggle = new CheckBox { Text = Loc.T("battle.nationFleets", "Nation fleets (multi-ship skirmish)"),
            TooltipText = Loc.T("battle.fleetSkirmishTip", "When checked, Start battle builds the chosen nations, years and class counts instead of the two single hulls.") };
        skirmish.AddChild(_fleetSkirmishToggle);
        var nationRow = new HBoxContainer();
        skirmish.AddChild(nationRow);
        nationRow.AddChild(new Label { Text = Loc.T("battle.you", "You") });
        _playerNationPicker = NationPicker(nationRow, "britain");
        _playerYearBox = new SpinBox { MinValue = 1890, MaxValue = 1945, Step = 1, Value = 1900, TooltipText = Loc.T("battle.playerYearTip", "Your fleet's build year.") };
        nationRow.AddChild(_playerYearBox);
        nationRow.AddChild(new Label { Text = Loc.T("battle.enemy", "Enemy") });
        _enemyNationPicker = NationPicker(nationRow, "germany");
        _enemyYearBox = new SpinBox { MinValue = 1890, MaxValue = 1945, Step = 1, Value = 1900, TooltipText = Loc.T("battle.enemyYearTip", "Enemy fleet's build year.") };
        nationRow.AddChild(_enemyYearBox);
        var counts = new GridContainer { Columns = 7 };
        skirmish.AddChild(counts);
        counts.AddChild(new Label { Text = "" });
        foreach (string cls in new[] { "bb", "bc", "ca", "cl", "dd", "tb" }) counts.AddChild(new Label { Text = cls.ToUpperInvariant() });
        counts.AddChild(new Label { Text = Loc.T("battle.you", "You") });
        foreach (string cls in new[] { "bb", "bc", "ca", "cl", "dd", "tb" })
        {
            var spin = new SpinBox { MinValue = 0, MaxValue = 12, Step = 1, Value = cls == "bb" ? 1 : 0 };
            _playerClassBoxes[cls] = spin;
            counts.AddChild(spin);
        }
        counts.AddChild(new Label { Text = Loc.T("battle.enemy", "Enemy") });
        foreach (string cls in new[] { "bb", "bc", "ca", "cl", "dd", "tb" })
        {
            var spin = new SpinBox { MinValue = 0, MaxValue = 12, Step = 1, Value = cls == "bb" ? 1 : 0 };
            _enemyClassBoxes[cls] = spin;
            counts.AddChild(spin);
        }

        var spreadRow = new HBoxContainer();
        skirmish.AddChild(spreadRow);
        spreadRow.AddChild(new Label { Text = Loc.T("battle.yourSpread", "Your spread") });
        _playerSpread = new SpinBox { MinValue = 0.5, MaxValue = 2, Step = 0.1, Value = 1, TooltipText = Loc.T("battle.yourSpreadTip", "Spacing multiplier between your divisions (1 = normal).") };
        spreadRow.AddChild(_playerSpread);
        spreadRow.AddChild(new Label { Text = Loc.T("battle.enemySpread", "Enemy spread") });
        _enemySpread = new SpinBox { MinValue = 0.5, MaxValue = 2, Step = 0.1, Value = 1, TooltipText = Loc.T("battle.enemySpreadTip", "Spacing multiplier between enemy divisions.") };
        spreadRow.AddChild(_enemySpread);

        var setup = new HBoxContainer();
        skirmish.AddChild(setup);
        setup.AddChild(new Label { Text = Loc.T("battle.range", "Range (m)") });
        _range = new SpinBox { MinValue = 1000, MaxValue = 30000, Step = 500, Value = 12000, TooltipText = Loc.T("battle.rangeTip", "Starting distance between the two ships.") };
        setup.AddChild(_range);
        setup.AddChild(new Label { Text = Loc.T("battle.seed", "Seed") });
        _seed = new SpinBox { MinValue = 1, MaxValue = 999999, Value = 1, TooltipText = Loc.T("battle.seedTip", "Seed for the battle's random draws.") };
        setup.AddChild(_seed);

        // Time of day, weather, wind and sea, as the game offers for a custom battle.
        _conditionOptions = BattleConditionOptions.FromGameData(_data);
        _stats = ShipStatTable.FromGameData(_data);
        var light = new HBoxContainer();
        skirmish.AddChild(light);
        _daytime = ConditionPicker(light, "Time", BattleConditionOptions.Daytime, "day");
        _weather = ConditionPicker(light, "Weather", BattleConditionOptions.Weather, "clear");
        var seaRow = new HBoxContainer();
        skirmish.AddChild(seaRow);
        _wind = ConditionPicker(seaRow, "Wind", BattleConditionOptions.Wind, null);
        _waves = ConditionPicker(seaRow, "Sea", BattleConditionOptions.Waves, null);
        _start = new Button { Text = Loc.T("battle.start", "Start battle"), TooltipText = Loc.T("battle.startTip", "Start a new skirmish with the chosen ships and conditions.") };
        _start.Pressed += () => { UiSfx.Click(this); Restart(); };
        _sharedDesignsToggle = new CheckBox { Text = Loc.T("battle.sharedDesigns", "Use shared designs"), TooltipText = Loc.T("battle.sharedTip", "Build matching classes from the shared design pool (user://shared-designs.json) before generating ships.") };
        skirmish.AddChild(_sharedDesignsToggle);
        skirmish.AddChild(_start);

        var (infoCard, infoBox) = Ui.Panel(Loc.T("battle.shootInfo", "Shoot Info"));
        infoCard.MouseFilter = MouseFilterEnum.Stop;
        infoCard.SizeFlagsVertical = SizeFlags.ExpandFill;
        left.AddChild(infoCard);
        _status = new RichTextLabel { SizeFlagsVertical = SizeFlags.ExpandFill, ScrollActive = true };
        _status.AddThemeFontSizeOverride("normal_font_size", 13);
        infoBox.AddChild(_status);

        var (reportCard, reportBox) = Ui.Panel(Loc.T("battle.report", "Report"));
        reportCard.MouseFilter = MouseFilterEnum.Stop;
        reportCard.CustomMinimumSize = new Vector2(0, 138);
        left.AddChild(reportCard);
        _log = new RichTextLabel { SizeFlagsVertical = SizeFlags.ExpandFill, ScrollFollowing = true, ScrollActive = true };
        _log.AddThemeFontSizeOverride("normal_font_size", 13);
        reportBox.AddChild(_log);
        var hint = Ui.Label(Loc.T("battle.hint", "Drag orbit - scroll zoom - Space pause - A/D turn - W/S speed - F fire - T torps - G smoke - L line - X split - J join - V evade - R retreat"), 11, UiTheme.TextSecondary);
        hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        left.AddChild(hint);

        // Right column: the commanded ship's name, damage silhouettes and gun cards, as in the original's panel.
        var right = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        right.AnchorLeft = 1f;
        right.AnchorRight = 1f;
        right.AnchorTop = 0f;
        right.AnchorBottom = 1f;
        right.OffsetLeft = -332f;
        right.OffsetRight = -12f;
        right.OffsetTop = 10f;
        right.OffsetBottom = -14f;
        right.AddThemeConstantOverride("separation", 8);
        overlay.AddChild(right);
        var (shipCard, shipBox) = Ui.Panel();
        shipCard.MouseFilter = MouseFilterEnum.Stop;
        right.AddChild(shipCard);
        _shipCardTitle = Ui.Label(Loc.T("battle.noShip", "No ship"), 18, UiTheme.Accent);
        _shipCardTitle.ClipText = true;
        shipBox.AddChild(_shipCardTitle);
        shipBox.AddChild(new HSeparator());
        // The commanded ship's damage, section by section.
        _sectionMap = new SectionMap { CustomMinimumSize = new Vector2(0, 132) };
        shipBox.AddChild(_sectionMap);
        shipBox.AddChild(new HSeparator());
        // Its guns and torpedo tubes, a card for each group.
        _gunCards = new GunCards();
        shipBox.AddChild(_gunCards);
        // Crew card: complement, training level, skills and station readiness, as in the original.
        var (crewCard, crewBox) = Ui.Panel(Loc.T("battle.crew", "Crew"));
        crewCard.MouseFilter = MouseFilterEnum.Stop;
        right.AddChild(crewCard);
        _crewComplement = Ui.Label(Loc.T("battle.complement", "Complement --"), 14, UiTheme.TextPrimary);
        _crewLevel = Ui.Label(Loc.T("battle.trainingLevel", "Training Level: --"), 14, UiTheme.TextSecondary);
        crewBox.AddChild(_crewComplement);
        crewBox.AddChild(_crewLevel);
        crewBox.AddChild(new HSeparator());
        var crewGrid = new GridContainer { Columns = 2 };
        crewGrid.AddThemeConstantOverride("h_separation", 26);
        crewGrid.AddThemeConstantOverride("v_separation", 2);
        crewBox.AddChild(crewGrid);
        crewGrid.AddChild(Ui.Label(Loc.T("battle.skills", "Skills"), 13, UiTheme.TextSecondary));
        crewGrid.AddChild(Ui.Label(Loc.T("battle.battleStations", "Battle Stations"), 13, UiTheme.TextSecondary));
        _crewSkills = new Label[4];
        _crewStations = new Label[4];
        for (int i = 0; i < 4; i++)
        {
            _crewSkills[i] = Ui.Label("--", 13, UiTheme.TextPrimary);
            _crewStations[i] = Ui.Label("--", 13, UiTheme.TextPrimary);
            crewGrid.AddChild(_crewSkills[i]);
            crewGrid.AddChild(_crewStations[i]);
        }

        BuildOrders(overlay);
    }

    /// <summary>Shows the skirmish setup card only outside a fleet battle and while its toggle is on.</summary>
    private void ApplySetupVisibility()
    {
        if (_skirmishSetup is null || _setupToggle is null) return;
        _skirmishSetup.Visible = (_fleetBattle is null || (StandaloneEngagement && _fleetBattle.Result is not null)) &&
            _setupToggle.ButtonPressed;
    }

    private int? Outcome => _fleetBattle is null ? _sim?.Winner : _fleetBattle.Result?.Winner;

    private void OnResultDismissed()
    {
        if (_fleetBattle is { Result: not null } encounter && !StandaloneEngagement) FleetBattleFinished?.Invoke(encounter);
        else if (_fleetBattle is not null) LeaveFleetBattle();
        else
        {
            _resultPanel.Hide();
            ApplyResultHudVisibility();
            _setupToggle.SetPressedNoSignal(true);
            ApplySetupVisibility();
        }
    }

    private void TryShowResult()
    {
        if (_resultShown || _resultPanel is null || Outcome is not { } outcome) return;
        _resultShown = true;
        if (_fleetBattle is { Result: not null })
        {
            _resolve.Disabled = true;
            _leave.Disabled = true;
            _returnToFleet.Disabled = false;
            _saveBattle.Disabled = true;
        }
        _resultPanel.Show(BuildReport(outcome), _fleetBattle is not null && !StandaloneEngagement ? "Return to fleet" : "Close");
        ApplyResultHudVisibility();
        ScreenFade.FadeIn(_resultPanel, 0.15f);
        UiSfx.Result(this, outcome == 0);
    }

    /// <summary>Hides the bottom Orders/Division HUD cards while the after-action card is open so they cannot cover it.</summary>
    private void ApplyResultHudVisibility()
    {
        bool showingResult = _resultPanel is not null && _resultPanel.Visible;
        if (_ordersPanel is not null) _ordersPanel.Visible = !showingResult;
        if (_divisionCard is not null) _divisionCard.Visible = !showingResult;
    }

    private BattleReport BuildReport(int outcome)
    {
        string title = outcome < 0 ? "Draw" : outcome == 0 ? "Victory" : "Defeat";
        string clock = TimeSpan.FromSeconds(Time).ToString(@"h\:mm\:ss");
        string subtitle = _fleetBattle is { } engagement
            ? $"Fleet battle · {clock}" + (engagement.BattleType is { } type ? $" · {type.Kind}: {type.Id.Replace('_', ' ')}" : "")
            : $"Skirmish · {clock}";
        string? cargo = _fleetBattle?.Result is { ConvoyCargoTotal: > 0f } result
            ? $"Convoy cargo: {result.ConvoyCargoTotal - result.ConvoyCargoLost:N0} of {result.ConvoyCargoTotal:N0} t saved ({result.ConvoyCargoLost:N0} t lost)."
            : null;
        var ships = _ships.Select(v =>
        {
            var ship = v.Ship;
            return new BattleReportShip(ship.Spec.Name, ship.Spec.Side == 0, ship.IsSunk, ship.SinkReason,
                v.HitsScored, v.ShotsFired, v.TorpedoHitsScored, v.DamageDealt, ship.StructureRatio);
        }).ToList();
        return new BattleReport(title, subtitle, outcome == 0, cargo, ships);
    }

    private OptionButton ConditionPicker(Container parent, string label, string group, string? preferred)
    {
        parent.AddChild(new Label { Text = label });
        var picker = new OptionButton { FitToLongestItem = false, ClipText = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var options = _conditionOptions.In(group);
        foreach (var option in options) picker.AddItem(option.Label);
        int chosen = preferred is null ? -1 : options.ToList().FindIndex(o => string.Equals(o.SubName, preferred, StringComparison.OrdinalIgnoreCase));
        if (options.Count > 0) picker.Select(Math.Max(0, chosen));
        picker.Disabled = options.Count == 0;
        parent.AddChild(picker);
        return picker;
    }

    private BattleConditionOption? Chosen(OptionButton picker, string group) =>
        _conditionOptions.In(group) is { Count: > 0 } options && picker.Selected >= 0 && picker.Selected < options.Count ? options[picker.Selected] : null;

    private int[]? _skirmishConditions;

    private OptionButton[] ConditionPickers() => new[] { _daytime, _weather, _wind, _waves };

    /// <summary>Shows a campaign battle's rolled conditions in the pickers and the scene; none rolled is a clear day.</summary>
    private void ShowWeather(BattleWeather? weather)
    {
        if (weather is null)
        {
            ApplyLook(chosen: false);
            return;
        }
        // Keep the skirmish's own choices so leaving the campaign battle gives them back.
        _skirmishConditions ??= ConditionPickers().Select(p => p.Selected).ToArray();
        foreach (var (picker, group, option) in new[]
        {
            (_daytime, BattleConditionOptions.Daytime, weather.Daytime), (_weather, BattleConditionOptions.Weather, weather.Weather),
            (_wind, BattleConditionOptions.Wind, weather.Wind), (_waves, BattleConditionOptions.Waves, weather.Waves),
        })
            picker.Select(option is null ? -1 : _conditionOptions.In(group).ToList().IndexOf(option));
        ApplyLook(chosen: true);
    }

    private const int HealthBarWidth = 150, HealthBarHeight = 12;

    // The bar is redrawn only when a whole percent changes, so a quiet battle redraws nothing.
    private static void UpdateHealthBar(ShipVisual v)
    {
        if (v.Label.GetChildCount() == 0 || v.Label.GetChild(0) is not Sprite3D bar) return;
        float structure = v.Ship.IsSunk ? 0f : 1f - v.Ship.StructureRatio, floating = v.Ship.IsSunk ? 0f : 1f - v.Ship.FloodingRatio;
        int key = (int)MathF.Round(Math.Clamp(structure, 0f, 1f) * 100f) * 1000 + (int)MathF.Round(Math.Clamp(floating, 0f, 1f) * 100f);
        if (bar.HasMeta("health") && bar.GetMeta("health").AsInt32() == key) return;
        bar.SetMeta("health", key);
        bar.Texture = HealthTexture(structure, floating);
    }

    private const int StatusIconSize = 26;

    // The icons are redrawn only when the set of troubles changes.
    private static void UpdateStatusIcons(ShipVisual v)
    {
        if (v.Label.GetChildCount() < 2 || v.Label.GetChild(1) is not Sprite3D icons) return;
        var ship = v.Ship;
        int key = ship.IsSunk ? 0 : (ship.RudderDamaged ? 1 : 0) | (ship.OnFire ? 2 : 0) | (ship.Flooding ? 4 : 0);
        if (icons.HasMeta("status") && icons.GetMeta("status").AsInt32() == key) return;
        icons.SetMeta("status", key);
        icons.Visible = key != 0;
        if (key == 0) return;
        icons.Texture = StatusTexture(key);
        // Left-aligned with the bars, as in the original.
        icons.Offset = new Vector2((icons.Texture.GetWidth() - HealthBarWidth) / 2f, icons.Offset.Y);
    }

    /// <summary>The troubles in <paramref name="key"/> side by side: rudder wheel (1), flame (2), waves (4).</summary>
    private static ImageTexture StatusTexture(int key)
    {
        int count = (key & 1) + (key >> 1 & 1) + (key >> 2 & 1), n = StatusIconSize;
        var image = Image.CreateEmpty(count * n, n, false, Image.Format.Rgba8);
        int x0 = 0;
        if ((key & 1) != 0) { DrawWheel(image, x0); x0 += n; }
        if ((key & 2) != 0) { DrawFlame(image, x0); x0 += n; }
        if ((key & 4) != 0) DrawWaves(image, x0);
        return ImageTexture.CreateFromImage(image);
    }

    private static void DrawWheel(Image image, int x0)
    {
        var red = new Color(0.9f, 0.12f, 0.1f);
        float c = (StatusIconSize - 1) / 2f;
        for (int y = 0; y < StatusIconSize; y++)
        for (int x = 0; x < StatusIconSize; x++)
        {
            float dx = x - c, dy = y - c, r = MathF.Sqrt(dx * dx + dy * dy);
            float angle = MathF.Atan2(dy, dx) * 4f / MathF.PI; // eight spokes at whole numbers
            bool spoke = MathF.Abs(angle - MathF.Round(angle)) * r < 0.9f && r <= 12.5f;
            if (r is >= 6.5f and <= 9f || r <= 3f || spoke) image.SetPixel(x0 + x, y, red);
        }
    }

    private static void DrawFlame(Image image, int x0)
    {
        float c = (StatusIconSize - 1) / 2f;
        for (int y = 2; y < StatusIconSize - 1; y++)
        {
            float t = (y - 2f) / (StatusIconSize - 4f); // 0 at the tip, 1 at the base
            float half = 9f * MathF.Sqrt(t) * (t > 0.75f ? MathF.Sqrt((1f - t) / 0.25f) : 1f);
            for (int x = 0; x < StatusIconSize; x++)
            {
                float d = MathF.Abs(x - c);
                if (d > half) continue;
                bool core = d < half * 0.45f && t > 0.45f;
                image.SetPixel(x0 + x, y, core ? new Color(1f, 0.9f, 0.35f) : new Color(1f, 0.45f, 0.08f));
            }
        }
    }

    private static void DrawWaves(Image image, int x0)
    {
        var blue = new Color(0.35f, 0.75f, 1f);
        foreach (int baseline in new[] { 7, 13, 19 })
            for (int x = 1; x < StatusIconSize - 1; x++)
            {
                int y = baseline + (int)MathF.Round(2f * MathF.Sin(x * 0.55f));
                image.SetPixel(x0 + x, y, blue);
                image.SetPixel(x0 + x, y + 1, blue);
            }
    }

    /// <summary>A dark bar with the structure share filled in green above the float share in blue.</summary>
    private static ImageTexture HealthTexture(float structure, float floating)
    {
        var image = Image.CreateEmpty(HealthBarWidth, HealthBarHeight, false, Image.Format.Rgba8);
        image.Fill(new Color(0f, 0f, 0f, 0.75f));
        int half = HealthBarHeight / 2;
        int s = (int)MathF.Round(Math.Clamp(structure, 0f, 1f) * (HealthBarWidth - 2)), f = (int)MathF.Round(Math.Clamp(floating, 0f, 1f) * (HealthBarWidth - 2));
        if (s > 0) image.FillRect(new Rect2I(1, 1, s, half - 1), new Color(0.3f, 0.85f, 0.3f));
        if (f > 0) image.FillRect(new Rect2I(1, half, f, half - 1), new Color(0.3f, 0.6f, 1f));
        return ImageTexture.CreateFromImage(image);
    }

    /// <summary>Lighting, cloud and sea for the chosen conditions; with none chosen, a clear day.</summary>
    private void ApplyLook(bool chosen)
    {
        if (!chosen)
        {
            _sea.SetLook(new SeaScene.Look());
            return;
        }
        // Known entries map by name; entries a mod adds fall back to their place in the list, or to a middle value
        // when the list has only one entry.
        float Scale(OptionButton picker, string group, string[] known, float single)
        {
            string name = Chosen(picker, group)?.SubName.ToLowerInvariant() ?? "";
            int index = Array.IndexOf(known, name);
            if (index >= 0) return index / (float)(known.Length - 1);
            return picker.ItemCount > 1 ? Math.Max(0, picker.Selected) / (float)(picker.ItemCount - 1) : single;
        }
        string time = Chosen(_daytime, BattleConditionOptions.Daytime)?.SubName.ToLowerInvariant() ?? "day";
        // Named times of day get their own light; any other entry is lit as day.
        var look = time switch
        {
            "morning" => new SeaScene.Look(SunElevation: 12f, SunEnergy: 1.9f, SunColor: new Color(1f, 0.85f, 0.7f)),
            "evening" => new SeaScene.Look(SunElevation: 7f, SunEnergy: 1.7f, SunColor: new Color(1f, 0.7f, 0.5f), Night: 0.25f),
            "night" => new SeaScene.Look(SunElevation: 35f, SunEnergy: 0.25f, SunColor: new Color(0.6f, 0.7f, 1f), Night: 1f),
            _ => new SeaScene.Look(),
        };
        string weather = Chosen(_weather, BattleConditionOptions.Weather)?.SubName.ToLowerInvariant() ?? "";
        float rain = weather switch { "rain" => 0.5f, "storm" => 1f, _ => 0f };
        float overcast = Scale(_weather, BattleConditionOptions.Weather, new[] { "clear", "cloud", "overcast", "rain", "storm" }, 0f);
        float waves = Scale(_waves, BattleConditionOptions.Waves, new[] { "none", "very_light", "light", "average", "heavy", "very_heavy" }, 0.4f);
        _sea.SetLook(look with { Overcast = overcast, Waves = 0.5f + 1.5f * waves, Rain = rain });
    }

    private BattleConditions Conditions() => BattleConditionOptions.Conditions(
        Chosen(_daytime, BattleConditionOptions.Daytime), Chosen(_weather, BattleConditionOptions.Weather),
        Chosen(_wind, BattleConditionOptions.Wind), Chosen(_waves, BattleConditionOptions.Waves));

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
        // --battle-conditions night,storm picks options by their sub-names in any condition group.
        string[] cli = OS.GetCmdlineUserArgs();
        int conditionsAt = Array.IndexOf(cli, "--battle-conditions");
        if (conditionsAt >= 0 && conditionsAt + 1 < cli.Length)
            foreach (string name in cli[conditionsAt + 1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                foreach (var (picker, group) in new[] { (_daytime, BattleConditionOptions.Daytime), (_weather, BattleConditionOptions.Weather), (_wind, BattleConditionOptions.Wind), (_waves, BattleConditionOptions.Waves) })
                    if (_conditionOptions.Find(group, name) is { } option) picker.Select(_conditionOptions.In(group).ToList().IndexOf(option));
        Restart();
        // --battle-keys D,D,S sends those keys through the normal input path once the battle is shown, to check the helm.
        string[] args = OS.GetCmdlineUserArgs();
        int keysAt = Array.IndexOf(args, "--battle-keys");
        if (keysAt >= 0 && keysAt + 1 < args.Length)
            foreach (string name in args[keysAt + 1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (name.Length == 1 && char.IsLetter(name[0]) && Enum.TryParse<Key>(name, ignoreCase: true, out var key))
                {
                    Input.ParseInputEvent(new InputEventKey { Keycode = key, Pressed = true });
                    Input.ParseInputEvent(new InputEventKey { Keycode = key, Pressed = false });
                }
        // --battle-zoom 150 sets the camera's distance in metres, within the mouse wheel's range, for close screenshots.
        int zoomAt = Array.IndexOf(args, "--battle-zoom");
        if (zoomAt >= 0 && zoomAt + 1 < args.Length &&
            float.TryParse(args[zoomAt + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float zoom) && float.IsFinite(zoom))
            _distance = Math.Clamp(zoom, 80f, 30000f);
        _skipEffects = true;
        while (_sim is { Winner: null } && _sim.Time < Math.Min(seconds, MaxSkipSeconds)) Step();
        _skipEffects = false;
        UpdateStatus();
    }

    private void SaveCurrentBattle()
    {
        if (_fleetBattle is not { Result: null } encounter)
        {
            Log("Only an unfinished fleet battle can be saved mid-fight.");
            return;
        }
        if (BattleKind == "campaign" && CampaignSaveCallback is not null)
        {
            if (CampaignSaveCallback() is { } campaignPath)
            {
                Log($"Campaign battle saved: {System.IO.Path.GetFileName(campaignPath)}.");
                GD.Print($"[OpenUAD] Saved campaign battle to {campaignPath}");
            }
            else Log("Cannot save the campaign battle.");
            return;
        }
        var state = encounter.ExportSave();
        state.Kind = BattleKind;
        state.Title = string.IsNullOrWhiteSpace(BattleTitle) ? $"{_ships.Count}-ship battle" : BattleTitle;
        state.MissionId = BattleMissionId;
        state.InitialRange = (float)_range.Value;
        if (BattleSaveStore.Save(state, out string? error) is { } path)
        {
            Log($"Battle saved: {System.IO.Path.GetFileName(path)}.");
            GD.Print($"[OpenUAD] Saved battle to {path}");
        }
        else Log($"Cannot save battle: {error}");
    }

    private OptionButton NationPicker(Container parent, string wanted)
    {
        var picker = new OptionButton { FitToLongestItem = false, ClipText = true };
        var table = _data.GetTable("players");
        var added = new HashSet<string>(StringComparer.Ordinal);
        if (table is not null)
        {
            foreach (string id in table.Order)
            {
                if (id is "default" or "start" || !table.Rows.TryGetValue(id, out var row)) continue;
                string enabled = row.GetValueOrDefault("enabled", "").Trim();
                if (enabled is "0" or "-1") continue;
                string type = row.GetValueOrDefault("type", "major").Trim();
                if (!type.Equals("major", StringComparison.OrdinalIgnoreCase)) continue;
                string label = row.GetValueOrDefault("nameUi", id);
                if (string.IsNullOrWhiteSpace(label) || label == "1") label = id;
                picker.AddItem(label);
                picker.SetItemMetadata(picker.ItemCount - 1, id);
                if (id.Equals(wanted, StringComparison.OrdinalIgnoreCase)) picker.Selected = picker.ItemCount - 1;
                added.Add(id);
            }
        }
        if (!added.Contains(wanted))
        {
            picker.AddItem(wanted);
            picker.SetItemMetadata(picker.ItemCount - 1, wanted);
            if (picker.Selected < 0) picker.Selected = picker.ItemCount - 1;
        }
        parent.AddChild(picker);
        return picker;
    }

    private void StartFleetSkirmish()
    {
        try
        {
            if (_fleetSkirmishToggle is null || _playerNationPicker is null || _enemyNationPicker is null) return;
            var setup = new SkirmishSetup
            {
                PlayerNation = _playerNationPicker.GetItemMetadata(_playerNationPicker.Selected).AsString(),
                EnemyNation = _enemyNationPicker.GetItemMetadata(_enemyNationPicker.Selected).AsString(),
                PlayerYear = (int)_playerYearBox.Value,
                EnemyYear = (int)_enemyYearBox.Value,
                DistanceMeters = (float)_range.Value,
                PlayerSpread = (float)_playerSpread.Value,
                EnemySpread = (float)_enemySpread.Value,
                Seed = (ulong)Math.Max(1, _seed.Value),
            };
            foreach (var (cls, spin) in _playerClassBoxes) setup.PlayerShips[cls] = (int)spin.Value;
            foreach (var (cls, spin) in _enemyClassBoxes) setup.EnemyShips[cls] = (int)spin.Value;
            setup.UseSharedDesigns = _sharedDesignsToggle?.ButtonPressed == true;
            IReadOnlyList<ShipBlueprint>? sharedDesigns = setup.UseSharedDesigns
                ? DesignPoolStore.Load(ProjectSettings.GlobalizePath("user://shared-designs.json"))
                : null;
            if (SkirmishBuilder.Build(_data, _catalog, setup, out string? error, sharedDesigns) is not { } fleets)
            {
                Log($"Cannot start skirmish: {error}");
                return;
            }
            var engagement = BattleResolver.Start(_rules, fleets.Player, fleets.Enemy, setup.DistanceMeters, setup.Seed,
                BattleResolver.DefaultMaxSeconds, Conditions(), objectives: null,
                firstSpacing: 400f * setup.PlayerSpread, secondSpacing: 400f * setup.EnemySpread);
            BattleKind = "skirmish";
            BattleTitle = $"{setup.PlayerNation} vs {setup.EnemyNation}";
            BattleMissionId = null;
            StandaloneEngagement = true;
            CanSaveBattle = true;
            CampaignSaveCallback = null;
            StartFleetBattle(engagement, new Dictionary<BattleShipSpec, OutfittedShip>());
            Log($"Skirmish: {fleets.Player.Count} ships vs {fleets.Enemy.Count} ships at {setup.DistanceMeters:N0} m.");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or KeyNotFoundException or InvalidOperationException)
        {
            Log($"Cannot start skirmish: {ex.Message}");
        }
    }

    private void Restart()
    {
        if (_fleetBattle is not null) return;
        ResetBattle();
        _pause.SetPressedNoSignal(false);
        if (_fleetSkirmishToggle is not null && _fleetSkirmishToggle.ButtonPressed)
        {
            StartFleetSkirmish();
            return;
        }
        if (_first.Selected < 0 || _second.Selected < 0) return;

        try
        {
            var sim = new BattleSimulation(_rules, (ulong)_seed.Value, Conditions());
            ApplyLook(chosen: true);
            float range = (float)_range.Value;
            AddShip(sim, _hulls[_first.Selected], 0, 0f, 0f);
            AddShip(sim, _hulls[_second.Selected], 1, range, 0f);
            sim.PlayerSide = 0;
            _sim = sim;
            Log("The ships open the battle " + range.ToString("N0") + " m apart.");
            _setupToggle.SetPressedNoSignal(false);
            ApplySetupVisibility();
        }
        catch (Exception ex) when (ex is System.IO.IOException or System.IO.InvalidDataException or ArgumentException)
        {
            foreach (Node child in _world.GetChildren()) child.QueueFree(); _bursts.Clear();
            _ships.Clear();
            Log($"Cannot start the battle: {ex.Message}");
            GD.PushError($"Cannot start the battle: {ex.Message}");
        }
        UpdateStatus();
    }

    public void StartFleetBattle(FleetEngagement encounter, IReadOnlyDictionary<BattleShipSpec, OutfittedShip> outfits,
        string? playerFlag = null, string? enemyFlag = null,
        string? playerFlagGovernment = null, string? enemyFlagGovernment = null)
    {
        ResetBattle();
        _playerFlagToken = string.IsNullOrWhiteSpace(playerFlag) ? null : playerFlag.Trim().ToLowerInvariant();
        _enemyFlagToken = string.IsNullOrWhiteSpace(enemyFlag) ? null : enemyFlag.Trim().ToLowerInvariant();
        _playerFlagGovernment = string.IsNullOrWhiteSpace(playerFlagGovernment) ? null : playerFlagGovernment.Trim();
        _enemyFlagGovernment = string.IsNullOrWhiteSpace(enemyFlagGovernment) ? null : enemyFlagGovernment.Trim();
        encounter.OfferFightOn = true;
        var sim = encounter.Simulation;
        try
        {
            bool forceFallback = OS.GetCmdlineUserArgs().Contains("--fallback-hulls");
            for (int i = 0; i < encounter.Fleet.Count; i++)
            {
                var (outfit, exactGunMap) = ResolveOutfit(encounter.Fleet[i], outfits, forceFallback);
                AddVisual(sim.Ships[i], outfit, exactGunMap);
            }
        }
        catch
        {
            ResetBattle();
            throw;
        }
        sim.PlayerSide = 0;
        _sim = sim;
        _fleetBattle = encounter;
        ApplySetupVisibility();
        ShowWeather(encounter.Weather);
        _start.Hide();
        // An engagement can be decided before its first tick (an objective already met), so the controls follow its result.
        bool decided = encounter.Result is not null;
        _resolve.Show();
        _resolve.Disabled = decided;
        _leave.Show();
        _leave.Disabled = true;
        _returnToFleet.Show();
        _returnToFleet.Disabled = !decided;
        _returnToFleet.Visible = !StandaloneEngagement;
        _saveBattle.Visible = CanSaveBattle;
        _saveBattle.Disabled = decided;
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

    /// <summary>Runs the open campaign battle to <paramref name="seconds"/> of battle time, or to its end, without effects.</summary>
    public void AdvanceFleetBattle(float seconds)
    {
        if (_sim is null || _fleetBattle is null) return;
        float target = float.IsFinite(seconds) ? Math.Min(seconds, MaxSkipSeconds) : MaxSkipSeconds;
        int maxSteps = Math.Max(1, (int)MathF.Ceiling(Math.Max(0f, target - _sim.Time) / BattleSimulation.TickSeconds)) + 16;
        _skipEffects = true;
        for (int i = 0; _fleetBattle.Result is null && _sim.Time < target && i < maxSteps; i++) Step();
        _skipEffects = false;
        UpdateStatus();
    }

    /// <summary>Resolves the open campaign battle and returns to the fleet, as Resolve then Return would.</summary>
    public void FinishFleetBattle()
    {
        if (_fleetBattle is not { } encounter) return;
        int maxSteps = Math.Max(1, (int)MathF.Ceiling(MaxSkipSeconds / BattleSimulation.TickSeconds)) + 16;
        _skipEffects = true;
        for (int i = 0; encounter.Result is null && i < maxSteps; i++) Step();
        if (encounter.Result is null) encounter.Resolve();
        _skipEffects = false;
        FleetBattleFinished?.Invoke(encounter);
    }

    public void LeaveFleetBattle()
    {
        ResetBattle();
        _fleetBattle = null;
        if (_skirmishConditions is { } kept)
        {
            var pickers = ConditionPickers();
            for (int i = 0; i < pickers.Length; i++) pickers[i].Select(kept[i]);
            _skirmishConditions = null;
        }
        _setupToggle.SetPressedNoSignal(true);
        ApplySetupVisibility();
        _start.Show();
        _resolve.Hide();
        _leave.Hide();
        _returnToFleet.Hide();
        _saveBattle.Hide();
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
        foreach (Node child in _world.GetChildren()) child.QueueFree(); _bursts.Clear();
        _ships.Clear();
        _effects.Clear();
        _lines.Clear();
        _sim = null;
        _pending = 0f;
        _resolving = false;
        _resultShown = false;
        _resultPanel?.Hide();
        ApplyResultHudVisibility();
        _shells.VisibleInstanceCount = 0;
        _torpedoes.VisibleInstanceCount = 0;
        _saveBattle?.Hide();
        _log.Text = "";
        _playerFlagToken = null;
        _enemyFlagToken = null;
        _playerFlagGovernment = null;
        _enemyFlagGovernment = null;
    }

    private void AddShip(BattleSimulation sim, PartSpec hull, int side, float x, float z)
    {
        float tonnage = (hull.TonnageMin + hull.TonnageMax) * 0.5f;
        var outfit = _outfitter.Outfit(hull, tonnage) ?? throw new System.IO.InvalidDataException($"Prefab '{hull.Model}' has no hull sections.");
        int year = OutfittedDesign.YearOf(hull);
        var design = OutfittedDesign.Fit(outfit, tonnage, OutfittedDesign.DefaultSpeed(hull, _catalog), DesignTech.ForYear(_data, year), _catalog, _params);
        var spec = OutfittedDesign.ToBattleSpec(outfit, design, _catalog, TorpedoTech.ForYear(_data, year), side, stats: _stats)
            with { TotalCrew = ShipDesignEvaluator.Evaluate(design, _catalog, _params).TotalCrew };
        var ship = sim.AddShip(spec, x, z, 0f, design.DesignSpeedKnots * 0.6f);
        AddVisual(ship, outfit);
    }

    private (OutfittedShip? Outfit, bool ExactGunMap) ResolveOutfit(
        FleetShip fleetShip,
        IReadOnlyDictionary<BattleShipSpec, OutfittedShip> outfits,
        bool forceFallback)
    {
        if (forceFallback) return (null, false);
        if (outfits.TryGetValue(fleetShip.Spec, out var existing)) return (existing, true);
        if (fleetShip.HullPartName is { Length: > 0 } hullName &&
            _catalog.Parts.TryGetValue(hullName, out var hull))
        {
            if (fleetShip.SavedParts is { Count: > 0 } savedParts &&
                _outfitter.BuildFromSavedParts(hull, fleetShip.Spec.Tonnage, savedParts) is { } imported)
            {
                GD.Print($"[OpenUAD] Prefab from save for {fleetShip.Name}: {hullName} ({imported.Fittings.Count} parts)");
                return (imported, false);
            }
            if (_outfitter.Outfit(hull, fleetShip.Spec.Tonnage) is { } aiBuilt)
            {
                GD.Print($"[OpenUAD] Prefab for AI ship {fleetShip.Name}: {hullName} ({aiBuilt.Fittings.Count} parts)");
                return (aiBuilt, false);
            }
        }
        return (null, false);
    }

    private void AddVisual(BattleShip ship, OutfittedShip? outfit, bool exactGunMap = true)
    {
        float beam = ship.Spec.Beam;
        Node3D node;
        Node3D[] smoke;
        Node3D[] gunNodes;
        (Node3D, Transform3D)[][] barrels;
        float hullMinZ, hullMaxZ, deckY;

        if (outfit is not null)
        {
            node = _renderer.Build(outfit, out var fittings);
            _world.AddChild(node);
            var nodes = fittings.ToDictionary(f => f.Fitting, f => f.Node, ReferenceEqualityComparer.Instance as IEqualityComparer<ShipFitting>);
            hullMinZ = outfit.HullModel.Min.Z;
            hullMaxZ = outfit.HullModel.Max.Z;
            deckY = outfit.HullModel.Max.Y;
            smoke = fittings.Where(f => f.Fitting.Role == FittingRole.Funnel).Select(f =>
            {
                var (min, max) = (f.Fitting.Model.Min, f.Fitting.Model.Max);
                var puff = ShipEffects.FunnelSmoke(MathF.Max(2f, MathF.Min(max.X - min.X, max.Z - min.Z) * 0.8f));
                puff.Position = new Vector3(-(min.X + max.X) * 0.5f, max.Y, (min.Z + max.Z) * 0.5f);
                f.Node.AddChild(puff);
                return (Node3D)puff;
            }).ToArray();
            if (exactGunMap)
            {
                gunNodes = OutfittedDesign.Guns(outfit, _catalog).Select(g => nodes[g.Fitting]).ToArray();
            }
            else
            {
                // On-demand prefab outfits (imported vanilla / AI-built) may not match OutfittedDesign gun order 1:1.
                var candidates = fittings
                    .Where(f => f.Fitting.Role is FittingRole.MainGun or FittingRole.SecondaryGun or FittingRole.Casemate)
                    .ToList();
                var used = new HashSet<int>();
                gunNodes = new Node3D[ship.Guns.Count];
                for (int i = 0; i < ship.Guns.Count; i++)
                {
                    var g = ship.Guns[i].Spec;
                    int bestIdx = -1;
                    float bestDist = float.MaxValue;
                    for (int c = 0; c < candidates.Count; c++)
                    {
                        if (used.Contains(c)) continue;
                        var pos = candidates[c].Fitting.Position;
                        float dx = pos.X - g.X, dz = pos.Z - g.Z;
                        float d2 = dx * dx + dz * dz;
                        if (d2 < bestDist) { bestDist = d2; bestIdx = c; }
                    }
                    if (bestIdx >= 0)
                    {
                        used.Add(bestIdx);
                        gunNodes[i] = candidates[bestIdx].Node;
                    }
                    else
                    {
                        var marker = new Node3D { Position = Place(g.X, deckY, g.Z) };
                        node.AddChild(marker);
                        gunNodes[i] = marker;
                    }
                }
            }
            barrels = gunNodes.Select(g => g.FindChildren("*", nameof(MeshInstance3D), true, false).OfType<MeshInstance3D>()
                .Where(m => m.HasMeta(ShipRenderer.PieceMeta) && m.GetMeta(ShipRenderer.PieceMeta).AsString().Contains("barrel", StringComparison.OrdinalIgnoreCase))
                .Select(m => ((Node3D)m, m.Transform)).ToArray()).ToArray();
        }
        else
        {
            (node, smoke, gunNodes, hullMinZ, hullMaxZ, deckY) = BuildFallbackShip(ship);
            _world.AddChild(node);
            barrels = gunNodes.Select(_ => Array.Empty<(Node3D, Transform3D)>()).ToArray();
        }

        // Measured before the effects are added, so only the ship's own meshes shape the damage panel's outline.
        var profile = ShipProfile.Measure(node);
        // Applied before the effects are added, so only the ship's own meshes carry soot.
        var scorch = ShipEffects.Scorch(Enumerable.Range(0, 10).Select(i => ship.Sections[i].CenterZ).ToArray());
        ShipEffects.Overlay(node, scorch);
        var fires = Enumerable.Range(0, 10).Select(i =>
        {
            var fire = ShipEffects.Fire(beam * 0.5f);
            fire.Position = new Vector3(0f, deckY, ship.Sections[i].CenterZ);
            node.AddChild(fire);
            ShipEffects.SetEmitting(fire, false);
            return fire;
        }).ToArray();
        // A smoke screen pours from the stern while the ship lays it.
        var screenSmoke = ShipEffects.SmokeScreen(beam);
        screenSmoke.Position = new Vector3(0f, 4f, hullMinZ + 5f);
        node.AddChild(screenSmoke);
        ShipEffects.SetEmitting(screenSmoke, false);
        // The wake lies on the sea rather than following the hull's trim and list, so it is placed in the world each frame.
        var wake = ShipEffects.Wake(beam, 0f);
        _world.AddChild(wake);
        // Like the wake, the bow wave stays on the sea while the hull trims and lists.
        var bowWave = ShipEffects.BowWave(beam);
        _world.AddChild(bowWave);
        ShipEffects.SetSpeed(node, _effectSpeed);
        bowWave.SpeedScale = _effectSpeed;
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
            // As in the original: the player's ships are named in green, the enemy's in red.
            Modulate = ship.Spec.Side == 0 ? new Color(0.45f, 1f, 0.45f) : new Color(1f, 0.45f, 0.4f),
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        _world.AddChild(label);
        // Over the name, the ship's structure (green) and float (blue) bars.
        var health = new Sprite3D
        {
            Texture = HealthTexture(1f, 1f),
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            FixedSize = true,
            NoDepthTest = true,
            PixelSize = 0.0007f,
            Offset = new Vector2(0f, 52f),
            RenderPriority = 1,
        };
        label.AddChild(health);
        // Over the bars, icons for a jammed rudder, fire and flooding, as in the original.
        var status = new Sprite3D
        {
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            FixedSize = true,
            NoDepthTest = true,
            PixelSize = 0.0007f,
            Offset = new Vector2(0f, 52f + HealthBarHeight / 2f + StatusIconSize / 2f + 4f),
            RenderPriority = 1,
            Visible = false,
        };
        label.AddChild(status);
        // The tactical overview rings each ship with the reach of its guns and torpedoes.
        var flagToken = ship.Spec.Side == 0 ? _playerFlagToken : _enemyFlagToken;
        if (flagToken is { Length: > 0 })
            AddMissionFlag(node, flagToken, ship, hullMinZ, deckY,
                ship.Spec.Side == 0 ? _playerFlagGovernment : _enemyFlagGovernment);
        // The tactical overview rings each ship with the reach of its guns and torpedoes.
        var gunRing = ShipEffects.RangeRing(ship.Spec.Side == 0 ? new Color(0.7f, 0.9f, 1f, 0.7f) : new Color(1f, 0.55f, 0.45f, 0.7f));
        var torpedoRing = ShipEffects.RangeRing(ship.Spec.Side == 0 ? new Color(0.5f, 1f, 0.75f, 0.5f) : new Color(1f, 0.8f, 0.4f, 0.5f));
        _world.AddChild(gunRing);
        _world.AddChild(torpedoRing);
        var visual = new ShipVisual { Barrels = barrels, Elevation = new float[gunNodes.Length], WantedElevation = new float[gunNodes.Length], FiredAt = Enumerable.Repeat(float.NegativeInfinity, gunNodes.Length).ToArray(), RecoilMeters = new float[gunNodes.Length], Recoiling = new bool[gunNodes.Length], GunRing = gunRing, TorpedoRing = torpedoRing, Ship = ship, Node = node, Guns = gunNodes, Fires = fires, Burning = new bool[fires.Length], Scorch = scorch, ScorchLevels = new float[10], GunWrecked = new bool[ship.Guns.Count], Smoke = smoke, ScreenSmoke = screenSmoke, Wake = wake, Profile = profile, SternZ = hullMinZ + 2f, BowWave = bowWave, BowZ = hullMaxZ - beam * 0.4f, Label = label };
        visual.FromPosition = visual.ToPosition = Place(ship.X, 0f, ship.Z);
        visual.FromHeading = visual.ToHeading = ship.Heading;
        _ships.Add(visual);
    }

    /// <summary>Flies a small 3D flag token at the stern from the mission's flag_player/flag_enemy token.</summary>
    private void AddMissionFlag(Node3D shipNode, string token, BattleShip ship, float hullMinZ, float deckY,
        string? government = null)
    {
        var stripes = MissionFlags.StripesFor(token);
        if (stripes.Count == 0) return;
        bool vertical = MissionFlags.VerticalStripes(token);
        float length = MathF.Max(20f, ship.Spec.Length);
        float poleZ = hullMinZ + MathF.Max(4f, length * 0.18f);
        const float poleHeight = 4.4f;
        var pole = new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = 0.05f, BottomRadius = 0.07f, Height = poleHeight, RadialSegments = 6 },
            MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.24f, 0.20f, 0.16f), Roughness = 0.65f },
            Position = new Vector3(0f, deckY + poleHeight * 0.5f, poleZ),
        };
        shipNode.AddChild(pole);
        const float flagHeight = 1.65f, flagWidth = 2.5f;
        float top = deckY + poleHeight - 0.25f;
        if (MissionFlags.TryLoadTexture(token, _flagDirectories, government) is { } texture)
        {
            shipNode.AddChild(new MeshInstance3D
            {
                Mesh = new QuadMesh { Size = new Vector2(flagWidth, flagHeight) },
                MaterialOverride = new StandardMaterial3D
                {
                    AlbedoTexture = texture, Roughness = 0.8f,
                    CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmaps,
                },
                RotationDegrees = new Vector3(0f, 90f, 0f),
                Position = new Vector3(0.06f, top - flagHeight * 0.5f, poleZ - flagWidth * 0.5f),
            });
            return;
        }
        for (int i = 0; i < stripes.Count; i++)
        {
            Vector3 size, position;
            if (vertical)
            {
                float stripeWidth = flagWidth / stripes.Count;
                size = new Vector3(0.045f, flagHeight, stripeWidth);
                position = new Vector3(0.06f, top - flagHeight * 0.5f, poleZ - flagWidth + stripeWidth * (i + 0.5f));
            }
            else
            {
                float stripeHeight = flagHeight / stripes.Count;
                size = new Vector3(0.045f, stripeHeight, flagWidth);
                position = new Vector3(0.06f, top - stripeHeight * (i + 0.5f), poleZ - flagWidth * 0.5f);
            }
            shipNode.AddChild(new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = size },
                MaterialOverride = new StandardMaterial3D
                {
                    AlbedoColor = stripes[i], Roughness = 0.8f,
                    CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                },
                Position = position,
            });
        }
    }

    /// <summary>Procedural stand-in hull for imported vanilla or headless AI-built ships that carry no prefab outfit.</summary>
    private static (Node3D Root, Node3D[] Smoke, Node3D[] Guns, float MinZ, float MaxZ, float DeckY) BuildFallbackShip(BattleShip ship)
    {
        float length = MathF.Max(30f, ship.Spec.Length);
        float beam = MathF.Max(6f, ship.Spec.Beam);
        float freeboard = MathF.Max(3.5f, beam * 0.25f);
        float draft = MathF.Max(2.5f, beam * 0.2f);
        var root = new Node3D { Name = ship.Spec.Name };
        var hullMat = new StandardMaterial3D { AlbedoColor = ship.Spec.Side == 0 ? new Color(0.46f, 0.50f, 0.54f) : new Color(0.38f, 0.40f, 0.44f), Roughness = 0.7f };
        var upperMat = new StandardMaterial3D { AlbedoColor = ship.Spec.Side == 0 ? new Color(0.55f, 0.58f, 0.61f) : new Color(0.46f, 0.48f, 0.51f), Roughness = 0.75f };

        // Main hull block plus tapered bow/stern wedges.
        float midLen = length * 0.65f;
        float endLen = (length - midLen) * 0.5f;
        root.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(beam, freeboard + draft, midLen) },
            Position = new Vector3(0f, (freeboard - draft) * 0.5f, 0f),
            MaterialOverride = hullMat,
        });
        root.AddChild(new MeshInstance3D
        {
            Mesh = new PrismMesh { Size = new Vector3(beam, endLen, freeboard + draft) },
            Position = new Vector3(0f, (freeboard - draft) * 0.5f, midLen * 0.5f + endLen * 0.5f),
            Rotation = new Vector3(MathF.PI * 0.5f, 0f, 0f),
            MaterialOverride = hullMat,
        });
        root.AddChild(new MeshInstance3D
        {
            Mesh = new PrismMesh { Size = new Vector3(beam, endLen, freeboard + draft) },
            Position = new Vector3(0f, (freeboard - draft) * 0.5f, -(midLen * 0.5f + endLen * 0.5f)),
            Rotation = new Vector3(-MathF.PI * 0.5f, 0f, 0f),
            MaterialOverride = hullMat,
        });
        // Superstructure / bridge block.
        float towerH = MathF.Max(4f, beam * 0.45f);
        root.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(beam * 0.55f, towerH, length * 0.14f) },
            Position = new Vector3(0f, freeboard + towerH * 0.5f, length * 0.12f),
            MaterialOverride = upperMat,
        });
        // Funnel with smoke emitter.
        float funnelR = MathF.Max(1.0f, beam * 0.14f);
        float funnelH = MathF.Max(5f, towerH * 1.15f);
        var funnel = new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = funnelR, BottomRadius = funnelR * 1.05f, Height = funnelH },
            Position = new Vector3(0f, freeboard + funnelH * 0.5f, -length * 0.02f),
            MaterialOverride = upperMat,
        };
        root.AddChild(funnel);
        var puff = ShipEffects.FunnelSmoke(MathF.Max(2f, funnelR * 1.8f));
        puff.Position = new Vector3(0f, funnelH * 0.5f, 0f);
        funnel.AddChild(puff);

        var gunNodes = new Node3D[ship.Guns.Count];
        for (int i = 0; i < ship.Guns.Count; i++)
        {
            var g = ship.Guns[i].Spec;
            float turretSize = MathF.Max(1.2f, MathF.Min(beam * 0.4f, g.Gun.CaliberInch * 0.45f));
            var gunRoot = new Node3D { Position = Place(g.X, freeboard + turretSize * 0.35f, g.Z) };
            gunRoot.AddChild(new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(turretSize, turretSize * 0.65f, turretSize * 1.2f) },
                MaterialOverride = upperMat,
            });
            root.AddChild(gunRoot);
            gunNodes[i] = gunRoot;
        }
        return (root, new Node3D[] { puff }, gunNodes, -length * 0.5f, length * 0.5f, freeboard);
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
        // A decided skirmish stays frozen on its last moment, even if unpaused, rather than let the survivor sail off.
        else if (!_pause.ButtonPressed && _fleetBattle?.Result is null && (_fleetBattle is not null || _sim.Winner is null))
        {
            _pending += (float)delta * Speeds[Math.Max(0, _speed.Selected)];
            for (int i = 0; _pending >= BattleSimulation.TickSeconds && i < MaxTicksPerFrame; i++)
            {
                _pending -= BattleSimulation.TickSeconds;
                Step();
                // A decided skirmish pauses itself; stop here so no later tick moves the survivors.
                if (_fleetBattle?.Result is not null || _pause.ButtonPressed) break;
            }
            _pending = MathF.Min(_pending, BattleSimulation.TickSeconds);
        }
        bool settled = _resolving || _fleetBattle?.Result is not null || (_fleetBattle is null && _sim.Winner is not null);
        DrawBattle(settled ? 1f : _pending / BattleSimulation.TickSeconds);
        // Resolve can run minutes of battle a frame, so the leave rule is checked every frame, not with the status text.
        RefreshLeave();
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
        {
            Log(winner < 0 ? "The battle is a draw." : $"{_ships[winner].Ship.Spec.Name} wins.");
            // The battle is decided: hold the scene for the report rather than let the survivor sail off.
            _pause.SetPressedNoSignal(true);
            UpdateStatus();
        }
    }

    private void Show(BattleEvent e)
    {
        var at = Place(e.X, e.Y, e.Z);
        var visual = _ships.FirstOrDefault(v => v.Ship == e.Ship);
        string name = e.Ship?.Spec.Name ?? "";
        // What happens aboard a ship out of sight is not shown or logged; hits on it still count for the report.
        if (visual is not null && Unsighted(visual) && e.Kind is BattleEventKind.TorpedoLaunched or BattleEventKind.TorpedoDud
                or BattleEventKind.TorpedoPremature or BattleEventKind.Detonation or BattleEventKind.GunDestroyed or BattleEventKind.Sunk)
            return;
        switch (e.Kind)
        {
            case BattleEventKind.GunFired:
                visual!.ShotsFired += e.Shots;
                // An unseen ship's guns are not drawn, so its flashes do not give it away.
                if (Unsighted(visual)) break;
                var gun = visual.Guns[e.Index];
                visual.FiredAt[e.Index] = Time;
                visual.RecoilMeters[e.Index] = 0.08f * e.CaliberInch;
                var bow = new Basis(Vector3.Up, -Mathf.DegToRad(e.Ship!.Heading + e.Ship.Guns[e.Index].Bearing));
                var muzzle = at + bow * new Vector3(0f, gun.Position.Y - e.Y + 1.5f, 4f + e.CaliberInch);
                AddEffect(muzzle, new Color(1f, 0.8f, 0.4f, 0.9f), e.CaliberInch * 0.5f, e.CaliberInch * 0.5f, 0.35f);
                AddBurst(ShipEffects.Burst.GunSmoke, muzzle, 1f + e.CaliberInch * 0.6f);
                break;
            case BattleEventKind.Splash:
                AddBurst(ShipEffects.Burst.Spray, at, 1.5f + e.CaliberInch * 0.5f);
                break;
            case BattleEventKind.Hit:
                visual!.HitsTaken++;
                if (_ships.FirstOrDefault(v => v.Ship == e.Source) is { } gunner)
                {
                    gunner.HitsScored++;
                    gunner.DamageDealt += e.Damage;
                }
                if (Unsighted(visual)) break;
                AddEffect(at, new Color(1f, 0.5f, 0.15f, 0.9f), 3f + e.CaliberInch * 0.6f, 3f + e.CaliberInch * 0.6f, 1f);
                AddBurst(ShipEffects.Burst.HitSmoke, at, 2f + e.CaliberInch * 0.5f);
                if (e.Result is HitResult.Penetration or HitResult.OverPenetration && e.CaliberInch >= 8f)
                    Log($"{e.CaliberInch:F0}-inch shell {(e.Result == HitResult.Penetration ? "penetrates" : "passes through")} {name} ({e.Damage:N0} damage).");
                break;
            case BattleEventKind.TorpedoLaunched:
                Log($"{name} launches torpedoes.");
                break;
            case BattleEventKind.TorpedoHit:
                visual!.HitsTaken++;
                if (_ships.FirstOrDefault(v => v.Ship == e.Source) is { } launcher)
                {
                    launcher.TorpedoHitsScored++;
                    launcher.DamageDealt += e.Damage;
                }
                if (Unsighted(visual)) break;
                AddEffect(at, new Color(0.9f, 0.95f, 1f, 0.9f), 14f, 70f, 6f, column: true);
                AddBurst(ShipEffects.Burst.Spray, at, 14f);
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

    /// <summary>Soot follows each section column's worst damage, and wrecked guns blacken.</summary>
    private static void UpdateDamage(ShipVisual v)
    {
        bool changed = false;
        for (int i = 0; i < v.ScorchLevels.Length; i++)
        {
            float worst = 0f;
            for (int section = i; section < v.Ship.Sections.Count; section += v.ScorchLevels.Length)
                worst = MathF.Max(worst, v.Ship.Sections[section].DamageRatio);
            // Light damage leaves a few marks; heavy damage blackens most of the column.
            float level = Math.Clamp(worst * 0.65f, 0f, 0.65f);
            if (MathF.Abs(level - v.ScorchLevels[i]) < 0.01f) continue;
            v.ScorchLevels[i] = level;
            changed = true;
        }
        if (changed) v.Scorch.SetShaderParameter("scorch", v.ScorchLevels);
        var inverse = v.Node.GlobalTransform.AffineInverse();
        if (inverse != v.ShipInverse)
        {
            v.ShipInverse = inverse;
            v.Scorch.SetShaderParameter(ShipInverse, inverse);
        }
        for (int i = 0; i < v.GunWrecked.Length; i++)
        {
            if (v.GunWrecked[i] || !v.Ship.Guns[i].IsDestroyed) continue;
            v.GunWrecked[i] = true;
            ShipEffects.Overlay(v.Guns[i], Wreck);
        }
    }

    private static readonly StandardMaterial3D Wreck = new()
    {
        AlbedoColor = new Color(0.03f, 0.028f, 0.025f, 0.85f),
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        Roughness = 1f,
    };

    private void AddBurst(ShipEffects.Burst kind, Vector3 at, float size)
    {
        if (_skipEffects) return;
        if (_bursts.Count >= MaxBursts) DropBurst(0);
        var burst = ShipEffects.MakeBurst(kind, size);
        burst.Position = at;
        burst.SpeedScale = _effectSpeed;
        _world.AddChild(burst);
        _bursts.Add((burst, Time + (float)ShipEffects.BurstLife(burst)));
    }

    private void DropBurst(int index)
    {
        _bursts[index].Node.QueueFree();
        _bursts.RemoveAt(index);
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
        // Particles run at the battle's speed and stand still while it is paused.
        float effectSpeed = _pause.ButtonPressed || _fleetBattle?.Result is not null ? 0f : Speeds[Math.Max(0, _speed.Selected)];
        bool speedChanged = effectSpeed != _effectSpeed;
        _effectSpeed = effectSpeed;
        for (int i = _bursts.Count - 1; i >= 0; i--)
        {
            if (now >= _bursts[i].End) DropBurst(i);
            else if (speedChanged) _bursts[i].Node.SpeedScale = effectSpeed;
        }
        if (speedChanged)
            foreach (var v in _ships)
            {
                foreach (var fire in v.Fires) ShipEffects.SetSpeed(fire, effectSpeed);
                foreach (var funnel in v.Smoke) ShipEffects.SetSpeed(funnel, effectSpeed);
                v.BowWave.SpeedScale = effectSpeed;
            }
        bool overview = _follow.Selected == _ships.Count;
        foreach (var v in _ships)
        {
            float turn = Mathf.Wrap(v.ToHeading - v.FromHeading, -180f, 180f);
            float heading = v.FromHeading + turn * fraction;
            float flooded = v.Ship.FloodingRatio;
            float sinking = v.Ship.IsSunk ? Math.Clamp((now - v.Ship.SunkAt) / SinkSeconds, 0f, 1f) : 0f;
            var position = v.FromPosition.Lerp(v.ToPosition, fraction) + Vector3.Down * (sinking * 45f + flooded * v.Ship.Spec.Beam * 0.1f);
            // Flooding settles the ship, trims it towards the wettest sections and lists it, slightly at first and
            // markedly once it is badly holed.
            float water = 0f, moment = 0f;
            foreach (var section in v.Ship.Sections)
            {
                water += section.Water;
                moment += section.Water * section.CenterZ;
            }
            float halfLength = MathF.Max(10f, MathF.Abs(v.Ship.Sections[9].CenterZ - v.Ship.Sections[0].CenterZ) * 0.5f);
            float trim = water > 0f ? Math.Clamp(moment / water / halfLength, -1f, 1f) * v.Ship.FloodingRatio * Mathf.DegToRad(4f) : 0f;
            float list = flooded * MathF.Sqrt(flooded) * Mathf.DegToRad(9f) * (v.Ship.Id % 2 == 0 ? 1f : -1f);
            v.Node.Transform = new Transform3D(new Basis(Vector3.Up, -Mathf.DegToRad(heading)) * new Basis(Vector3.Right, trim)
                * new Basis(Vector3.Back, sinking * 0.6f + list), position);
            UpdateDamage(v);
            // Enemy ships out of sight are not drawn, until the battle is over.
            bool hidden = Unsighted(v);
            bool ringed = overview && !v.Ship.IsSunk && !hidden;
            Ring(v.GunRing, ringed ? v.Ship.GunRangeMeters : 0f);
            Ring(v.TorpedoRing, ringed ? v.Ship.TorpedoRangeMeters : 0f);
            void Ring(MeshInstance3D ring, float reach)
            {
                ring.Visible = reach > 0f;
                if (ring.Visible) ring.Transform = new Transform3D(Basis.Identity.Scaled(new Vector3(reach, 1f, reach)), new Vector3(position.X, 1f, position.Z));
            }
            v.Node.Visible = sinking < 1f && !hidden;
            v.Label.Visible = sinking < 1f && !hidden;
            v.Wake.Visible = v.BowWave.Visible = !hidden;
            v.Label.Position = position + Vector3.Up * (45f + position.DistanceTo(_camera.Position) * 0.015f);
            UpdateHealthBar(v);
            UpdateStatusIcons(v);
            for (int i = 0; i < v.Guns.Count; i++)
                v.Guns[i].Basis = new Basis(Vector3.Up, -Mathf.DegToRad(v.Ship.Guns[i].Bearing));
            ElevateBarrels(v, now);
            bool afloat = !v.Ship.IsSunk;
            for (int i = 0; i < v.Fires.Length; i++)
            {
                bool burning = false;
                for (int section = i; afloat && !burning && section < v.Ship.Sections.Count; section += v.Fires.Length)
                    burning = v.Ship.Sections[section].OnFire;
                if (burning == v.Burning[i]) continue;
                v.Burning[i] = burning;
                ShipEffects.SetEmitting(v.Fires[i], burning);
            }
            float speed = v.Ship.SpeedKnots / MathF.Max(1f, v.Ship.Spec.MaxSpeedKnots);
            if (v.Drawn is null)
                foreach (var funnel in v.Smoke) ShipEffects.Prime((GpuParticles3D)funnel);
            else
                v.Travelled += (v.Node.Position - v.Drawn.Value).Length();
            v.Drawn = v.Node.Position;
            foreach (var funnel in v.Smoke) ShipEffects.SetEmitting(funnel, afloat, 0.35f + 0.65f * speed);
            bool laying = _sim is not null && _sim.IsLayingSmoke(v.Ship);
            if (laying != v.ScreenSmoke.Emitting) ShipEffects.SetEmitting(v.ScreenSmoke, laying);
            ShipEffects.UpdateWake(v.Wake, v.Travelled, afloat ? speed : 0f);
            var level = new Basis(Vector3.Up, -Mathf.DegToRad(heading));
            v.Wake.Transform = new Transform3D(level, new Vector3(position.X, 0.4f, position.Z) + level * new Vector3(0f, 0f, v.SternZ));
            v.BowWave.Transform = new Transform3D(level, new Vector3(position.X, 0.5f, position.Z) + level * new Vector3(0f, 0f, v.BowZ));
            ShipEffects.SetEmitting(v.BowWave, afloat && v.Ship.SpeedKnots > 3f, speed);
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

        // Shells from a ship out of sight are not drawn, so their path does not lead back to it; only the splashes show.
        _unsighted.Clear();
        foreach (var v in _ships)
            if (Unsighted(v)) _unsighted.Add(v.Ship);
        int count = 0;
        for (int i = 0; i < _sim!.Shells.Count && count < MaxShells; i++)
        {
            if (_unsighted.Contains(_sim.Shells[i].From)) continue;
            var (x, y, z) = _sim.Shells[i].PositionAt(now);
            var at = Place(x, y, z);
            // Real shells would be invisible, so keep them a few pixels wide at any distance.
            float size = MathF.Max(0.5f, at.DistanceTo(_camera.Position) * 0.0016f);
            _shells.SetInstanceTransform(count++, new Transform3D(Basis.FromScale(Vector3.One * size), at));
        }
        _shells.VisibleInstanceCount = count;
        // An unseen ship's torpedoes show only once their wakes come near one of the player's ships.
        count = 0;
        for (int i = 0; i < _sim.TorpedoesInWater.Count && count < _torpedoes.InstanceCount; i++)
        {
            var t = _sim.TorpedoesInWater[i];
            if (_unsighted.Contains(t.From) && !NearPlayer(t.X, t.Z, TorpedoSightingMeters)) continue;
            _torpedoes.SetInstanceTransform(count++, new Transform3D(new Basis(Vector3.Up, -Mathf.DegToRad(t.Heading)), Place(t.X, 0.4f, t.Z)));
        }
        _torpedoes.VisibleInstanceCount = count;
        MoveCamera(fraction);
    }

    private readonly HashSet<BattleShip> _unsighted = new();
    /// <summary>How close an unseen ship's torpedo must come to one of the player's ships to be seen. OpenUAD's own figure.</summary>
    private const float TorpedoSightingMeters = 1000f;

    private bool NearPlayer(float x, float z, float meters)
    {
        foreach (var v in _ships)
        {
            var s = v.Ship;
            if (s.Spec.Side == 0 && !s.IsSunk && (s.X - x) * (s.X - x) + (s.Z - z) * (s.Z - z) < meters * meters) return true;
        }
        return false;
    }

    /// <summary>
    /// Raises each working gun's barrels to the elevation its shell needs for the target's range, and lowers them to
    /// rest with no target. The wanted angles are refreshed once a second of battle time; barrels move at a gun-laying rate.
    /// </summary>
    private void ElevateBarrels(ShipVisual v, float now)
    {
        const float DegreesPerSecond = 5f, RecoilSeconds = 1f;
        if (now - v.AimedAt >= 1f || now < v.AimedAt)
        {
            v.AimedAt = now;
            var target = v.Ship.Target;
            float range = target is null ? 0f : BattleSimulation.Distance(v.Ship, target);
            for (int i = 0; i < v.WantedElevation.Length; i++)
            {
                var gun = v.Ship.Guns[i];
                v.WantedElevation[i] = target is null || gun.IsDestroyed || v.Ship.IsSunk ? 0f
                    : _rules.Arc(gun.Spec.Gun, gun.Spec.Mark, ShellType.AP, range)?.LaunchDegrees ?? 0f;
            }
        }
        // After a jump in battle time (a skip or fast resolve) the barrels are simply where they would have got to.
        float elapsed = now - v.LastDrawn;
        float step = elapsed > 1f ? 90f : Math.Max(0f, elapsed) * DegreesPerSecond;
        v.LastDrawn = now;
        for (int i = 0; i < v.Barrels.Length; i++)
        {
            float from = v.Elevation[i];
            v.Elevation[i] = from + Math.Clamp(v.WantedElevation[i] - from, -step, step);
            // Barrels run back sharply on firing and ease out to battery over a second.
            float age = Math.Max(0f, now - v.FiredAt[i]);
            float recoil = age < RecoilSeconds ? v.RecoilMeters[i] * (1f - age / RecoilSeconds) * (1f - age / RecoilSeconds) : 0f;
            if (v.Elevation[i] == from && recoil == 0f && !v.Recoiling[i]) continue;
            v.Recoiling[i] = recoil > 0f;
            var lift = new Basis(Vector3.Right, -Mathf.DegToRad(v.Elevation[i]));
            foreach (var (node, rest) in v.Barrels[i])
            {
                var basis = rest.Basis * lift;
                node.Transform = new Transform3D(basis, rest.Origin - basis.Z.Normalized() * recoil);
            }
        }
    }

    /// <summary>An enemy ship the player's side has not sighted, while the battle goes on.</summary>
    private bool Unsighted(ShipVisual v) =>
        v.Ship.Spec.Side != 0 && !v.Ship.Spotted && _sim is { Winner: null } && _fleetBattle?.Result is null;

    private void MoveCamera(float fraction)
    {
        if (_ships.Count < 2) return;
        Vector3 At(int i) => _ships[i].FromPosition.Lerp(_ships[i].ToPosition, fraction);
        int opponent = _ships.FindIndex(s => s.Ship.Spec.Side == 1);
        bool overview = _follow.Selected == _ships.Count;
        int followed = overview ? 0 : Math.Clamp(_follow.Selected, 0, _ships.Count - 1);
        // An unsighted enemy gives nothing away: the camera neither follows it nor lines up on it.
        bool sighted = !Unsighted(_ships[opponent]);
        if (Unsighted(_ships[followed])) followed = 0;
        var focus = overview ? (sighted ? (At(0) + At(opponent)) * 0.5f : At(0)) : At(followed) + Vector3.Up * 12f;
        float pitch = overview ? MathF.Max(0.6f, _pitch) : _pitch;
        // Orbit relative to the line between the ships, so the enemy stays in the background; with the enemy out of
        // sight (or the ships on top of each other), along the player's own heading instead.
        float heading = Mathf.DegToRad(_ships[0].Ship.Heading);
        var ahead = Place(MathF.Sin(heading), 0f, MathF.Cos(heading)) * 6000f;
        var line = !sighted ? ahead : _ships[followed].Ship.Spec.Side == 1 ? At(0) - At(followed) : At(opponent) - At(followed);
        if (line.LengthSquared() < 1f) line = ahead;
        float angle = MathF.Atan2(line.X, line.Z) + MathF.PI + 2.2f + _orbit + 0.35f;
        // The overview keeps both ships in sight, however far apart they are.
        float distance = overview ? line.Length() * 1.3f * _distance / ShipDistance : _distance;
        var offset = new Vector3(MathF.Sin(angle) * MathF.Cos(pitch), MathF.Sin(pitch), MathF.Cos(angle) * MathF.Cos(pitch)) * distance;
        _camera.Position = focus + offset;
        // A far zoom-out must still reach both ships.
        _camera.Far = MathF.Max(2000000f, distance + line.Length() + 50000f);
        _camera.LookAt(focus, Vector3.Up);
        // The sea follows the camera so its edge never shows; the shader samples world space, so waves stay put.
        _sea.Follow(_camera.Position);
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

    private static readonly (string Name, float Fraction)[] SpeedOrders =
        { ("Stop", 0f), ("Slow", 0.25f), ("Half", 0.5f), ("3/4", 0.75f), ("Full", 1f) };

    private CheckButton _helm = null!;
    private CheckBox _holdFire = null!, _holdTorpedoes = null!;
    private Button _laySmoke = null!;
    private Button _lineFormation = null!;
    private OptionButton _speedOrder = null!, _targetOrder = null!;
    private readonly List<BattleShip> _targetChoices = new();

    /// <summary>Course, speed and target orders for the player's ship, as in the game's battle controls.</summary>
    private void BuildOrders(Control parent)
    {
        var (panel, body) = Ui.Panel(Loc.T("battle.orders", "Orders"));
        _ordersPanel = panel;
        panel.AnchorLeft = 0.5f;
        panel.AnchorRight = 0.5f;
        panel.AnchorTop = 1f;
        panel.AnchorBottom = 1f;
        panel.OffsetLeft = -302f;
        panel.OffsetRight = 302f;
        panel.OffsetTop = -206f;
        panel.OffsetBottom = -12f;
        panel.GrowHorizontal = GrowDirection.Both;
        panel.GrowVertical = GrowDirection.Begin;
        panel.MouseFilter = MouseFilterEnum.Stop;
        parent.AddChild(panel);
        var orders = new HBoxContainer();
        body.AddChild(orders);
        _helm = new CheckButton { Text = Loc.T("battle.manualHelm", "Manual helm"), TooltipText = "Steer this ship yourself (A/D to turn, W/S for speed)." };
        _helm.Toggled += on => Order(ship =>
        {
            if (on) TakeHelm(ship);
            else ship.ManualHelm = false;
        });
        orders.AddChild(_helm);
        AddHotkeyBadge(_helm, "1");
        var port = new Button { Text = "◀", TooltipText = "Turn 15° to port (A or 2)" };
        port.Pressed += () => Turn(-15f);
        orders.AddChild(port);
        AddHotkeyBadge(port, "2");
        _speedOrder = new OptionButton { TooltipText = "Ordered speed (also W/S)." };
        foreach (var (name, _) in SpeedOrders) _speedOrder.AddItem(name);
        _speedOrder.Select(SpeedOrders.Length - 1);
        _speedOrder.ItemSelected += index => SetSpeedOrder((int)index);
        orders.AddChild(_speedOrder);
        var starboard = new Button { Text = "▶", TooltipText = "Turn 15° to starboard (D or 3)" };
        starboard.Pressed += () => Turn(15f);
        orders.AddChild(starboard);
        AddHotkeyBadge(starboard, "3");
        // The target gets its own row so ship names fit.
        var targeting = new HBoxContainer();
        body.AddChild(targeting);
        targeting.AddChild(new Label { Text = Loc.T("battle.target", "Target") });
        _targetOrder = new OptionButton { FitToLongestItem = false, ClipText = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _targetOrder.ItemSelected += index => Order(ship => ship.OrderedTarget = index <= 0 || index > _targetChoices.Count ? null : _targetChoices[(int)index - 1]);
        targeting.AddChild(_targetOrder);
        var shellRow = new HBoxContainer();
        body.AddChild(shellRow);
        shellRow.AddChild(new Label { Text = Loc.T("battle.shells", "Shells") });
        _shellOrder = new OptionButton { TooltipText = "Shell type for this ship: automatic chooses AP or HE; AP and HE force one type." };
        _shellOrder.AddItem("Auto"); _shellOrder.AddItem("AP"); _shellOrder.AddItem("HE");
        _shellOrder.ItemSelected += index => Order(ship => _sim?.SetShellOrder(ship, (BattleShellOrder)Math.Clamp((int)index, 0, 2)));
        shellRow.AddChild(_shellOrder);
        shellRow.AddChild(new Label { Text = Loc.T("battle.fire", "Fire") });
        _shootMode = new OptionButton { TooltipText = "Fire discipline: Off holds fire, Save fires inside three quarters range, Normal fires normally, Aggressive fires with a wider bearing tolerance." };
        foreach (string mode in new[] { "Off", "Save", "Normal", "Aggressive" }) _shootMode.AddItem(mode);
        _shootMode.ItemSelected += index => Order(ship => _sim?.SetShootMode(ship, (BattleShootMode)Math.Clamp((int)index, 0, 3)));
        shellRow.AddChild(_shootMode);
        var fire = new HBoxContainer();
        body.AddChild(fire);
        _holdFire = new CheckBox { Text = Loc.T("battle.holdFire", "Hold fire (F)"), TooltipText = "Stop the guns firing (F or 4). They keep tracking the target." };
        _holdFire.Toggled += on => Order(ship => ship.HoldFire = on);
        fire.AddChild(_holdFire);
        AddHotkeyBadge(_holdFire, "4");
        _holdTorpedoes = new CheckBox { Text = Loc.T("battle.holdTorpedoes", "Hold torps (T)"), TooltipText = "Keep the torpedo tubes from launching (T or 5)." };
        _holdTorpedoes.Toggled += on => Order(ship => ship.HoldTorpedoes = on);
        fire.AddChild(_holdTorpedoes);
        AddHotkeyBadge(_holdTorpedoes, "5");
        _laySmoke = new Button { Text = Loc.T("battle.laySmoke", "Lay smoke (G)"), TooltipText = "Every ship of yours that can make smoke lays a screen (G or 6). It lasts a while, then must recover." };
        _laySmoke.Pressed += LaySmoke;
        fire.AddChild(_laySmoke);
        AddHotkeyBadge(_laySmoke, "6");
        _lineFormation = new Button { Text = Loc.T("battle.lineAbreast", "Line abreast (L)"), ToggleMode = true, TooltipText = "Your divisions sail in line abreast instead of in column (L or 7)." };
        _lineFormation.Toggled += pressed => _sim?.SetFormation(0, pressed ? DivisionFormation.Line : DivisionFormation.Column);
        fire.AddChild(_lineFormation);
        AddHotkeyBadge(_lineFormation, "7");
        var divisionRow = new HBoxContainer();
        body.AddChild(divisionRow);
        _splitOff = new Button { Text = Loc.T("battle.splitOff", "Split off (X)"), TooltipText = "The selected ship leaves its division and sails as one of its own (X or 8)." };
        _splitOff.Pressed += SplitOff;
        divisionRow.AddChild(_splitOff);
        AddHotkeyBadge(_splitOff, "8");
        _joinNearest = new Button { Text = Loc.T("battle.joinDivision", "Join division (J)"), TooltipText = "The selected ship joins the end of your nearest other division (J or 9)." };
        _joinNearest.Pressed += JoinNearest;
        divisionRow.AddChild(_joinNearest);
        AddHotkeyBadge(_joinNearest, "9");
        _avoidTorpedoes = new Button { Text = Loc.T("battle.avoidTorpedoes", "Avoid torps (V)"), ToggleMode = true,
            TooltipText = "The ships following in the selected ship's division turn away from torpedoes heading their way (V)." };
        _avoidTorpedoes.Toggled += on =>
        {
            if (_sim is not null && _fleetBattle?.Result is null && Commanded() is { } ship && _sim.SetAvoidTorpedoes(ship.Division, on))
                Log($"{ship.Spec.Name}'s division {(on ? "avoids" : "holds on through")} torpedoes.");
            SyncOrders();
        };
        divisionRow.AddChild(_avoidTorpedoes);
        _retreat = new Button { Text = Loc.T("battle.retreat", "Retreat (R)"), ToggleMode = true,
            TooltipText = "The selected ship's division sails directly away from the enemy (R or 0)." };
        _retreat.Toggled += on =>
        {
            if (_sim is { Winner: null } && _fleetBattle?.Result is null && Commanded() is { } ship && _sim.Retreat(ship.Division, on))
                Log($"{ship.Spec.Name}'s division {(on ? "retreats" : "stops retreating")}.");
            SyncOrders();
        };
        divisionRow.AddChild(_retreat);
        AddHotkeyBadge(_retreat, "0");
        AddHotkeyBadge(_avoidTorpedoes, "V");
        var guardRow = new HBoxContainer();
        body.AddChild(guardRow);
        guardRow.AddChild(new Label { Text = Loc.T("battle.division", "Division") });
        _divisionOrder = new OptionButton { TooltipText = "Division guard order: Screen or Scout the flagship, Follow astern of it, or None." };
        foreach (string order in new[] { "None", "Screen", "Follow", "Scout" }) _divisionOrder.AddItem(order);
        _divisionOrder.ItemSelected += index =>
        {
            if (_sim is { } sim && Commanded() is { } ship && sim.SetDivisionGuard(ship.Division, (DivisionGuardOrder)Math.Clamp((int)index, 0, 3)))
                Log($"{ship.Division.Type.ToUpperInvariant()} division: {_divisionOrder.GetItemText((int)index).ToLowerInvariant()} order.");
            SyncOrders();
        };
        guardRow.AddChild(_divisionOrder);
        guardRow.AddChild(new Label { Text = Loc.T("battle.spread", "Spread") });
        _spreadOrder = new OptionButton { TooltipText = "Division spacing: Close, Normal or Far." };
        foreach (string spread in new[] { "Normal", "Close", "Far" }) _spreadOrder.AddItem(spread);
        _spreadOrder.ItemSelected += index => Order(ship => _sim?.SetDivisionSpread(ship.Division, (DivisionSpread)Math.Clamp((int)index, 0, 2)));
        guardRow.AddChild(_spreadOrder);
        _meetObjectives = new Button { Text = Loc.T("battle.meetObjectives", "Meet objectives now"), Visible = false,
            TooltipText = "Claim the mission objectives as met and end the battle in your favour, rather than fighting on." };
        _meetObjectives.Pressed += () =>
        {
            if (_fleetBattle is { } engagement && engagement.MeetObjectivesNow())
            {
                Log("Objectives met: the battle is decided.");
                UpdateStatus();
            }
        };
        guardRow.AddChild(_meetObjectives);

        // Bottom-centre division card, above the orders card, as in the original's battle HUD.
        var (divCard, divBox) = Ui.Panel();
        _divisionCard = divCard;
        divCard.AnchorLeft = 0.5f;
        divCard.AnchorRight = 0.5f;
        divCard.AnchorTop = 1f;
        divCard.AnchorBottom = 1f;
        divCard.OffsetLeft = -132f;
        divCard.OffsetRight = 132f;
        divCard.OffsetTop = -496f;
        divCard.OffsetBottom = -364f;
        divCard.GrowHorizontal = GrowDirection.Both;
        divCard.GrowVertical = GrowDirection.Begin;
        divCard.MouseFilter = MouseFilterEnum.Stop;
        parent.AddChild(divCard);
        _divisionTitle = Ui.Label("Div --", 16, UiTheme.Accent);
        _divisionTitle.HorizontalAlignment = HorizontalAlignment.Center;
        divBox.AddChild(_divisionTitle);
        _divisionFormation = Ui.Label(Loc.T("battle.battleLine", "Battle Line"), 13, UiTheme.TextPrimary);
        _divisionFormation.HorizontalAlignment = HorizontalAlignment.Center;
        divBox.AddChild(_divisionFormation);
        _divisionStats = Ui.Label("--", 12, UiTheme.TextSecondary);
        _divisionStats.HorizontalAlignment = HorizontalAlignment.Center;
        divBox.AddChild(_divisionStats);
        _objectiveLabel = Ui.Label("", 11, UiTheme.TextSecondary);
        _objectiveLabel.HorizontalAlignment = HorizontalAlignment.Center;
        _objectiveLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        divBox.AddChild(_objectiveLabel);
    }

    private static void AddHotkeyBadge(Control control, string badge)
    {
        var label = Ui.Label(badge, 11, UiTheme.Accent);
        label.AddThemeStyleboxOverride("normal", UiTheme.BadgeBox());
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.CustomMinimumSize = new Vector2(20, 18);
        label.MouseFilter = MouseFilterEnum.Ignore;
        label.ZIndex = 3;
        control.AddChild(label);
        label.Position = new Vector2(4, -8);
    }

    private Button _splitOff = null!, _joinNearest = null!, _avoidTorpedoes = null!, _retreat = null!;
    private OptionButton _shellOrder = null!, _shootMode = null!, _divisionOrder = null!, _spreadOrder = null!;
    private Button _meetObjectives = null!;

    /// <summary>Orders the commanded ship's division to retreat, as the Retreat button does.</summary>
    public void OrderRetreat() => _retreat.ButtonPressed = true;

    /// <summary>Splits the commanded ship off into a division of its own, as the Split off button does.</summary>
    public void OrderSplitOff() => SplitOff();

    private void SplitOff()
    {
        if (_sim is null || _fleetBattle?.Result is not null || Commanded() is not { } ship || _sim.SplitOff(ship) is null) return;
        Log($"{ship.Spec.Name} leaves its division.");
        SyncOrders();
    }

    private BattleDivision? NearestOtherDivision(BattleShip ship) => _sim?.Divisions
        .Where(d => d.Side == ship.Spec.Side && d != ship.Division && d.Leader is not null)
        .OrderBy(d => MathF.Pow(d.Leader!.X - ship.X, 2) + MathF.Pow(d.Leader!.Z - ship.Z, 2))
        .FirstOrDefault();

    private void JoinNearest()
    {
        if (_sim is null || _fleetBattle?.Result is not null || Commanded() is not { } ship ||
            NearestOtherDivision(ship) is not { } division || !_sim.Join(ship, division)) return;
        Log($"{ship.Spec.Name} joins {division.Leader!.Spec.Name}'s division.");
        SyncOrders();
    }

    /// <summary>Orders the player's ships to lay smoke, as the Lay smoke button does.</summary>
    public void OrderSmoke() => LaySmoke();
    public void OrderLineFormation() => _lineFormation.ButtonPressed = true;

    private void LaySmoke()
    {
        if (_sim is null || _fleetBattle?.Result is not null || !_sim.LaySmoke(0)) return;
        Log("Your ships lay a smoke screen.");
        SyncOrders();
    }

    /// <summary>The ship orders go to: the followed ship if it is the player's, otherwise the player's first ship afloat.</summary>
    private BattleShip? Commanded()
    {
        if (_sim is null) return null;
        if (_follow.Selected >= 0 && _follow.Selected < _ships.Count && _ships[_follow.Selected].Ship is { IsSunk: false, Spec.Side: 0 } followed)
            return followed;
        return _ships.Select(v => v.Ship).FirstOrDefault(s => s is { IsSunk: false, Spec.Side: 0 });
    }

    private void Order(Action<BattleShip> order)
    {
        if (Commanded() is { } ship) order(ship);
        SyncOrders();
    }

    private void TakeHelm(BattleShip ship)
    {
        // Taking the wheel starts from where the ship is going now.
        if (ship.ManualHelm) return;
        ship.ManualHelm = true;
        ship.OrderedHeading = ship.Heading;
        ship.OrderedSpeedKnots = ship.SpeedKnots;
    }

    private void Turn(float degrees) => Order(ship =>
    {
        TakeHelm(ship);
        ship.OrderedHeading = (ship.OrderedHeading + degrees + 360f) % 360f;
    });

    private void StepSpeed(int step)
    {
        if (Commanded() is { } ship) SetSpeedOrder(NearestSpeedOrder(ship) + step);
    }

    private static int NearestSpeedOrder(BattleShip ship)
    {
        float fraction = ship.OrderedSpeedKnots / MathF.Max(1f, ship.Spec.MaxSpeedKnots);
        int nearest = 0;
        for (int i = 1; i < SpeedOrders.Length; i++)
            if (MathF.Abs(SpeedOrders[i].Fraction - fraction) < MathF.Abs(SpeedOrders[nearest].Fraction - fraction)) nearest = i;
        return nearest;
    }

    private void SetSpeedOrder(int index) => Order(ship =>
    {
        TakeHelm(ship);
        ship.OrderedSpeedKnots = ship.Spec.MaxSpeedKnots * SpeedOrders[Math.Clamp(index, 0, SpeedOrders.Length - 1)].Fraction;
    });

    public override void _ExitTree() => ShipEffects.ReleaseBurstTemplates();

    public override void _UnhandledKeyInput(InputEvent input)
    {
        if (!IsVisibleInTree() || _sim is null || input is not InputEventKey { Pressed: true, Echo: false } key) return;
        string action = GameSettings.Current.ActionFor(key.Keycode);
        if (action.Length > 0)
        {
            switch (action)
            {
                case "Pause": _pause.ButtonPressed = !_pause.ButtonPressed; break;
                case "TurnLeft": Turn(-15f); break;
                case "TurnRight": Turn(15f); break;
                case "SpeedUp": StepSpeed(1); break;
                case "SpeedDown": StepSpeed(-1); break;
                case "Fire": _holdFire.ButtonPressed = !_holdFire.ButtonPressed; break;
                case "Torpedoes": _holdTorpedoes.ButtonPressed = !_holdTorpedoes.ButtonPressed; break;
                case "Smoke": LaySmoke(); break;
                case "Line": _lineFormation.ButtonPressed = !_lineFormation.ButtonPressed; break;
                case "Split": SplitOff(); break;
                case "Join": JoinNearest(); break;
                case "AvoidTorpedoes": if (!_avoidTorpedoes.Disabled) _avoidTorpedoes.ButtonPressed = !_avoidTorpedoes.ButtonPressed; break;
                case "Retreat": if (!_retreat.Disabled) _retreat.ButtonPressed = !_retreat.ButtonPressed; break;
                case "ManualHelm": _helm.ButtonPressed = !_helm.ButtonPressed; break;
                default: return;
            }
            GetViewport().SetInputAsHandled();
            return;
        }
        switch (key.Keycode)
        {
            case Key.Key1: _helm.ButtonPressed = !_helm.ButtonPressed; break;
            case Key.Key2: Turn(-15f); break;
            case Key.Key3: Turn(15f); break;
            case Key.Key4: _holdFire.ButtonPressed = !_holdFire.ButtonPressed; break;
            case Key.Key5: _holdTorpedoes.ButtonPressed = !_holdTorpedoes.ButtonPressed; break;
            case Key.Key6: LaySmoke(); break;
            case Key.Key7: _lineFormation.ButtonPressed = !_lineFormation.ButtonPressed; break;
            case Key.Key8: SplitOff(); break;
            case Key.Key9: JoinNearest(); break;
            case Key.Key0: if (!_retreat.Disabled) _retreat.ButtonPressed = !_retreat.ButtonPressed; break;
            default: return;
        }
        GetViewport().SetInputAsHandled();
    }

    /// <summary>Shows the commanded ship's present orders without firing the controls' signals.</summary>
    private void SyncOrders()
    {
        var ship = Commanded();
        _helm.SetPressedNoSignal(ship?.ManualHelm ?? false);
        _holdFire.SetPressedNoSignal(ship?.HoldFire ?? false);
        _holdTorpedoes.SetPressedNoSignal(ship?.HoldTorpedoes ?? false);
        _laySmoke.Disabled = _sim is null || _fleetBattle?.Result is not null || !_sim.CanLaySmoke(0);
        bool commandable = _sim is not null && _fleetBattle?.Result is null && ship is not null;
        _splitOff.Disabled = !commandable || ship!.Division.Ships.Count(s => !s.IsSunk) < 2;
        _joinNearest.Disabled = !commandable || NearestOtherDivision(ship!) is null;
        _avoidTorpedoes.Disabled = !commandable || ship!.Division.Ships.Count(s => !s.IsSunk) < 2;
        _avoidTorpedoes.SetPressedNoSignal(ship?.Division.AvoidTorpedoes ?? false);
        _retreat.Disabled = !commandable || _sim!.Winner is not null;
        _retreat.SetPressedNoSignal(ship?.Division.Retreating ?? false);
        _lineFormation.SetPressedNoSignal(_sim?.Divisions.Any(d => d.Side == 0 && d.Formation == DivisionFormation.Line) ?? false);
        if (ship is not null) _speedOrder.Select(NearestSpeedOrder(ship));
        if (ship is not null)
        {
            _shellOrder.Select(Math.Clamp((int)ship.ShellOrder, 0, 2));
            _shootMode.Select(Math.Clamp((int)ship.ShootMode, 0, 3));
            _spreadOrder.Select(Math.Clamp((int)ship.Division.Spread, 0, 2));
            int guard = ship.Division.FollowTarget is not null ? 2 : ship.Division.Guards is null ? 0 : ship.Division.Scouting ? 3 : 1;
            _divisionOrder.Select(guard);
        }
        bool canCommand = _sim is not null && _fleetBattle?.Result is null && ship is not null;
        _shellOrder.Disabled = !canCommand;
        _shootMode.Disabled = !canCommand;
        _divisionOrder.Disabled = !canCommand || _sim!.Winner is not null;
        _spreadOrder.Disabled = !canCommand;
        _meetObjectives.Visible = _fleetBattle?.CanMeetObjectivesNow() == true;
        _meetObjectives.Disabled = _fleetBattle?.Result is not null;
        // Only ships in sight can be named as targets; an existing order stands until it is changed.
        var enemies = _ships.Where(v => !v.Ship.IsSunk && v.Ship.Spec.Side != 0 && !Unsighted(v)).Select(v => v.Ship).ToList();
        if (_targetOrder.ItemCount == 0 || !enemies.SequenceEqual(_targetChoices))
        {
            _targetChoices.Clear();
            _targetChoices.AddRange(enemies);
            _targetOrder.Clear();
            _targetOrder.AddItem("Nearest enemy (automatic)");
            foreach (var enemy in enemies) _targetOrder.AddItem(enemy.Spec.Name);
        }
        int chosen = ship?.OrderedTarget is { } target ? _targetChoices.IndexOf(target) + 1 : 0;
        _targetOrder.Select(Math.Max(0, chosen));
    }

    private void RefreshLeave() =>
        _leave.Disabled = _fleetBattle is not { Result: null } open || !open.Simulation.CanLeave(0);

    private void UpdateCrewCard(BattleShip? ship)
    {
        if (ship is null)
        {
            _crewComplement.Text = "Complement --";
            _crewLevel.Text = "Training Level: --";
            foreach (var skill in _crewSkills) skill.Text = "--";
            foreach (var station in _crewStations) station.Text = "--";
            return;
        }
        float total = ship.Spec.TotalCrew;
        float aboard = ship.Crew;
        float losses = total > 0f ? Math.Clamp(1f - aboard / total, 0f, 1f) : 0f;
        _crewComplement.Text = total > 0f
            ? $"Complement {aboard:N0}/{total:N0} ({losses:P1} losses)"
            : "Complement --";
        var training = CrewTrainingLevel.At(_rules.CrewLevels, ship.Spec.CrewTrainingAmount);
        _crewLevel.Text = $"Training Level: {CrewTrainingLevel.Names[CrewTrainingLevel.Index(ship.Spec.CrewTrainingAmount)]}";
        _crewSkills[0].Text = $"Accuracy {CrewTrainingLevel.Percent(training.Accuracy)}";
        _crewSkills[1].Text = $"Aiming {CrewTrainingLevel.Percent(training.Aiming)}";
        _crewSkills[2].Text = $"Reload Time {CrewTrainingLevel.Percent(training.Reload)}";
        _crewSkills[3].Text = $"Damage Control {CrewTrainingLevel.Percent(training.DamageControl)}";
        CrewStation[] stations = { CrewStation.MainGuns, CrewStation.SecondaryGuns, CrewStation.Torpedoes, CrewStation.Control };
        string[] names = { "Main Guns", "Sec Guns", "Torpedoes", "Control" };
        for (int i = 0; i < stations.Length; i++)
        {
            float needed = ship.StationCrewNeeded(stations[i]);
            float ready = ship.IsSunk ? 0f : needed > 0f ? Math.Clamp(ship.StationCrewAboard(stations[i]) / needed, 0f, 1f) : 1f;
            _crewStations[i].Text = $"{names[i]} {ready:P0}";
        }
    }

    private void UpdateDivisionCard(BattleShip? ship)
    {
        if (_sim is null || ship is null || (_resultPanel is not null && _resultPanel.Visible))
        {
            _divisionCard.Visible = false;
            return;
        }
        _divisionCard.Visible = true;
        var sameSide = _sim.Divisions.Where(d => d.Side == ship.Spec.Side).ToList();
        int index = sameSide.IndexOf(ship.Division) + 1;
        if (index <= 0) index = ship.Division.Id + 1;
        _divisionTitle.Text = $"Div {index} · {ship.Division.Type.ToUpperInvariant()}";
        string guardText = ship.Division.FollowTarget is not null ? "following" : ship.Division.Guards is null ? "" :
            ship.Division.Scouting ? "scouting" : "screening";
        _divisionFormation.Text = (ship.Division.Formation == DivisionFormation.Line ? "Line Abreast" : "Battle Line") +
            $" - {ship.Division.Spread.ToString().ToLowerInvariant()}" + (guardText.Length > 0 ? $" - {guardText}" : "");
        int afloat = ship.Division.Ships.Count(s => !s.IsSunk);
        _divisionStats.Text = $"{afloat}/{ship.Division.Ships.Count} ships · {ship.Division.Leader?.Spec.Name ?? "—"}";
        int enemySunk = _ships.Count(v => v.Ship.Spec.Side != 0 && v.Ship.IsSunk);
        float enemyTons = _ships.Where(v => v.Ship.Spec.Side != 0 && v.Ship.IsSunk).Sum(v => v.Ship.Spec.Tonnage);
        int ownSunk = _ships.Count(v => v.Ship.Spec.Side == 0 && v.Ship.IsSunk);
        float ownTons = _ships.Where(v => v.Ship.Spec.Side == 0 && v.Ship.IsSunk).Sum(v => v.Ship.Spec.Tonnage);
        _divisionStats.Text += $"\nVanquished {enemySunk} ({enemyTons:N0} t) · Lost {ownSunk} ({ownTons:N0} t)";
        if (_fleetBattle?.Objectives is { } objectives)
        {
            var list = objectives.MainSide == objectives.AttackerSide ? objectives.Attacker : objectives.Defender;
            _objectiveLabel.Text = list.Count == 0 ? "" : "Objective: " + string.Join(", ", list.Select(DescribeObjective));
        }
        else
        {
            _objectiveLabel.Text = Loc.T("battle.objectiveDefault", "Objective: destroy or rout the enemy fleet");
        }
    }

    private static string DescribeObjective(BattleObjective objective)
    {
        string target = objective.ShipClass is { Length: > 0 } shipClass ? shipClass : "fleet";
        return objective.Kind switch
        {
            BattleObjectiveKind.SinkTonnage => $"sink {objective.Percent:0.#}% {target} tonnage",
            BattleObjectiveKind.Protect => $"protect {objective.Percent:0.#}% {target}",
            BattleObjectiveKind.Kill => $"kill {objective.Percent:0.#}% {target}",
            BattleObjectiveKind.Close => "close with the enemy flagship",
            _ => $"sink {objective.Percent:0.#}% {target}",
        };
    }

    private void UpdateStatus()
    {
        _pause.Text = _pause.ButtonPressed ? "Resume" : "Pause";
        SyncOrders();
        RefreshLeave();
        var mapped = Commanded() ?? _sim?.Ships.FirstOrDefault(s => s.Spec.Side == 0);
        _sectionMap.Show(mapped, _ships.FirstOrDefault(v => v.Ship == mapped)?.Profile);
        _gunCards.Ship = Commanded();
        _timeLabel.Text = TimeSpan.FromSeconds(Time).ToString(@"h\:mm\:ss");
        _shipCardTitle.Text = mapped is null ? "No ship" : mapped.Spec.Name;
        UpdateCrewCard(mapped);
        UpdateDivisionCard(mapped);
        if (_sim is null || _ships.Count < 2)
        {
            _status.Text = Loc.T("battle.pickShips", "Pick two ships and start the battle.");
            return;
        }
        var opponent = _ships.First(v => v.Ship.Spec.Side == 1);
        string range = Unsighted(_ships.First(v => v.Ship == opponent.Ship)) ? "enemy not in sight" : $"distance {BattleSimulation.Distance(_ships[0].Ship, opponent.Ship):N0} m";
        bool decided = Outcome is not null;
        string tempo = decided ? "" : _pause.ButtonPressed ? " · paused" : $" · {Speeds[Math.Max(0, _speed.Selected)]:F0}× speed";
        var lines = new List<string> { $"Time {TimeSpan.FromSeconds(Time):h\\:mm\\:ss}, {range}{tempo}" };
        if (_playerFlagToken is not null || _enemyFlagToken is not null)
            lines.Add($"Mission flags: {MissionFlags.DisplayName(_playerFlagToken)} vs {MissionFlags.DisplayName(_enemyFlagToken)}");
        if (_fleetBattle?.BattleType is { } type)
            lines.Add($"{type.Kind}: {type.Id.Replace('_', ' ')}");
        if (_fleetBattle?.Weather is { } weather)
            lines.Add(string.Join(", ", new[] { ("", weather.Daytime), ("", weather.Weather), ("wind ", weather.Wind), ("sea ", weather.Waves) }
                .Where(p => p.Item2 is not null).Select(p => p.Item1 + p.Item2!.Label)));
        foreach (int side in new[] { 0, 1 })
        {
            float ends = _sim.SmokeEndsAt(side);
            if (!float.IsNaN(ends)) lines.Add($"{(side == 0 ? "Your" : "Enemy")} smoke screen: {MathF.Max(0f, ends - _sim.Time):F0} s left");
            if (_sim.GeneralRetreat(side)) lines.Add(side == 0 ? "Your fleet is retreating" : "The enemy fleet is retreating");
        }
        // Shoot info, as in the original: why the commanded ship's main guns hit as often as they do.
        if (Commanded() is { Target: { IsSunk: false, Spotted: true } target } shooter &&
            shooter.Guns.Where(g => !g.IsDestroyed).OrderByDescending(g => g.Spec.IsMain).ThenByDescending(g => g.Spec.Gun.CaliberInch)
                .FirstOrDefault() is { } shown)
        {
            float distance = BattleSimulation.Distance(shooter, target);
            lines.Add("");
            lines.Add($"Shoot info: {_sim.HitChance(shooter, shown.Spec, target, distance):P1} hit chance, " +
                $"{shown.Spec.Gun.CaliberInch:0.#}\" at {distance / 1000f:F1} km");
            foreach (var factor in _sim.HitChanceBreakdown(shooter, shown.Spec, target, distance))
                lines.Add(factor.IsBase
                    ? $"  Base {factor.Multiplier:P1}"
                    : $"  {(factor.Multiplier >= 1f ? "+" : "")}{(factor.Multiplier - 1f) * 100f:F1}% {factor.Label}");
        }
        foreach (var v in _ships)
        {
            var s = v.Ship;
            if (Unsighted(v))
            {
                lines.Add("");
                lines.Add($"{s.Spec.Name}: not in sight");
                continue;
            }
            int main = s.Guns.Count(g => g.Spec.IsMain), working = s.Guns.Count(g => g.Spec.IsMain && !g.IsDestroyed);
            lines.Add("");
            lines.Add($"{s.Spec.Name} ({s.Spec.Tonnage:N0} t, belt {s.Spec.Armor.BeltInches:F1} in){(s.IsSunk ? $": sunk by {s.SinkReason}" : "")}");
            lines.Add($"  Damage {s.StructureRatio:P0}, flooding {s.FloodingRatio:P0}, sections on fire {s.Sections.Count(x => x.OnFire)} of {s.Sections.Count}");
            lines.Add($"  {s.SpeedKnots:F0} kn heading {s.Heading:F0}°, main turrets {working} of {main}, aim {s.AimProgress:P0}");
            var knockedOut = new List<string>();
            if (s.RudderDamaged) knockedOut.Add("rudder jammed");
            if (s.EngineDamaged.Count(d => d) is var engines and > 0) knockedOut.Add($"engines {engines} of {s.EngineDamaged.Count} out");
            if (s.ConningTowerDamaged) knockedOut.Add("conning tower hit");
            if (s.FireControlDamaged) knockedOut.Add("fire control hit");
            if (knockedOut.Count > 0 && !s.IsSunk) lines.Add("  Damaged: " + string.Join(", ", knockedOut));
            if ((s.HoldFire || s.HoldTorpedoes) && !s.IsSunk)
                lines.Add("  Holding " + (s.HoldFire && s.HoldTorpedoes ? "guns and torpedoes" : s.HoldFire ? "gunfire" : "torpedoes"));
            if (s.ManualHelm && !s.IsSunk) lines.Add($"  Helm: steer {s.OrderedHeading:F0}° at {s.OrderedSpeedKnots:F0} kn{(s.OrderedTarget is { } t ? $", engage {t.Spec.Name}" : "")}");
            lines.Add($"  {v.ShotsFired} shells fired, {v.HitsTaken} hits taken");
        }
        var scroll = _status.GetVScrollBar();
        double position = scroll.Value;
        _status.Text = string.Join("\n", lines);
        scroll.Value = position;
        TryShowResult();
    }
}
