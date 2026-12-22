using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using OpenUad.Assets;
using OpenUad.Core;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Client.Godot;

/// <summary>
/// OpenUAD Milestone 3 main shell: loads vanilla data directly from a local Steam
/// <c>resources.assets</c> (or synthetic fallback), drives <see cref="CampaignSimulation"/>
/// turn-by-turn, and hosts an interactive 3D Ship Constructor preview backed by
/// <see cref="ShipDesignEvaluator"/> and <see cref="UnityToGodot"/>.
/// </summary>
public partial class MainShell : Control
{
    private CampaignSimulation _sim = null!;
    private ShipCatalog _shipCatalog = null!;
    private LoadedGameData? _gameData;
    private IReadOnlyList<CrewTrainingLevel>? _trainingLevels;
    private ShipStatTable? _shipStats;
    private BattleView? _battle;
    private UnityAssetsReader? _assetsReader;
    private string? _installRoot;
    private ShipModelBuilder? _modelBuilder;
    private ShipOutfitter? _outfitter;
    private ShipRenderer? _shipRenderer;
    private List<PartSpec> _hulls = new();
    private OutfittedShip? _ship;
    private static readonly string[] ShipClassOrder = { "bb", "bc", "ca", "cl", "dd", "tb", "tr" };
    private string _dataSourceLabel = "Synthetic Demo";
    private PreparationSummary? _preparationSummary;

    // HUD widgets
    private Label _dateLabel = null!;
    private Label _cashLabel = null!;
    private PanelContainer _turnPanel = null!;
    private HBoxContainer _categoryBar = null!;
    private readonly List<(Button Button, string TabName)> _categories = new();
    private VBoxContainer _overviewList = null!;
    private VBoxContainer _financesList = null!;
    private VBoxContainer _researchList = null!;
    private VBoxContainer? _financeBreakdown;
    private VBoxContainer? _financeControls;
    private Label? _financeStatus;
    private OptionButton? _shipyardAmountPicker;
    private OptionButton? _shipyardMonthsPicker;
    private Button? _shipyardStartButton;
    private Button? _shipyardCancelButton;
    private Label? _shipyardPreview;
    private bool _showAllTechs;
    private string _hullSelectorSignature = "";
    private RichTextLabel _designerStats = null!;
    private VBoxContainer _fleetList = null!;
    private BattleResultPanel? _fleetResultPanel;
    private RichTextLabel _battleLog = null!;
    private Button _fightButton = null!;
    private Button _tacticalButton = null!;
    private Button _nextTurnButton = null!;
    private readonly Dictionary<BattleShipSpec, OutfittedShip> _fleetOutfits = new(ReferenceEqualityComparer.Instance);
    private BattleRules? _battleRules;
    private NationState? _enemyNation;
    private MainMenu? _menu;
    private LoadGameScreen? _loadScreen;

    // Designer controls + 3D preview
    private TabContainer _tabs = null!;
    private OptionButton _hullMeshSelector = null!;
    private Label _hullInfoLabel = null!;
    private CheckButton _fittingsToggle = null!;
    private Button _addToFleetButton = null!;
    private Label _fleetAdditionStatus = null!;
    private HSlider _displacementSlider = null!;
    private HSlider _speedSlider = null!;
    private HSlider _beltSlider = null!;
    private HSlider _rangeSlider = null!;
    private HSlider _bulkheadsSlider = null!;
    private HSlider _quartersSlider = null!;
    private Label _designHeader = null!;
    private SectionMap _designSections = null!;
    private GridContainer _componentsGrid = null!;
    private GridContainer? _componentChoicesGrid;
    private Label _componentStatus = null!;
    private readonly HashSet<string> _selectedComponents = new(StringComparer.Ordinal);
    private RichTextLabel _designCrewText = null!;
    private int _selectedComponentTypeIndex = -1;
    private Button _undoButton = null!, _redoButton = null!;
    private readonly List<DesignerState> _undoStack = new(), _redoStack = new();
    private DesignerState _lastDesignerState = new(0, 0f, 0f, 0f, 0, 0, 0, true, -1);
    private sealed record DesignerState(int HullIndex, float Displacement, float Speed, float Belt, int Range, int Bulkheads,
        int Quarters, bool Fittings, int ComponentType, string Components = "", string Parts = "", string Armor = "",
        float Beam = 0f, float Draught = 0f);
    private static readonly string[] LevelNames = { "Very Low", "Low", "Medium", "High", "Very High" };
    private static readonly string[] QuarterNames = { "Cramped", "Standard", "Spacious" };
    private Node3D _shipRoot = null!;
    private Camera3D _previewCamera = null!;
    // Side-on from starboard with the bow to the right, as the original's designer shows a ship.
    private float _cameraAngle = MathF.PI;
    private bool _orbiting;
    private bool _draggingPart;
    private float _cameraRadius = 26f;
    private float _cameraHeight = 9f;
    private Vector3 _cameraTarget = Vector3.Zero;
    private string? _screenshotPath;
    private int _screenshotFramesLeft;
    // Autosave only in interactive play (no command-line flags), so automated runs never write into user campaigns.
    private bool _autoSaveEnabled;

    public override void _ExitTree()
    {
        _assetsReader?.Dispose();
        _assetsReader = null;
    }

    public override void _Ready()
    {
        Theme = UiTheme.Build();
        RenderingServer.SetDefaultClearColor(UiTheme.Background);
        ParseCliArgs();
        ScreenFade.Enabled = string.IsNullOrEmpty(_screenshotPath);
        _autoSaveEnabled = OS.GetCmdlineUserArgs().Length == 0;
        BuildLoadingOverlay();
        CallDeferred(nameof(BeginStartup));
    }

    private Control? _loadingOverlay;
    private Label? _loadingStatus;

    private void BuildLoadingOverlay()
    {
        var overlay = new ColorRect { Color = UiTheme.Background, ZIndex = 100, MouseFilter = MouseFilterEnum.Stop };
        overlay.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(overlay);
        var center = new CenterContainer();
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        overlay.AddChild(center);
        var box = new VBoxContainer { CustomMinimumSize = new Vector2(460, 0) };
        box.AddThemeConstantOverride("separation", 10);
        center.AddChild(box);
        var title = Ui.Label("OpenUAD", 46, UiTheme.Accent);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        box.AddChild(title);
        var subtitle = Ui.Label(Loc.T("shell.subtitle", "Ultimate Admiral: Dreadnoughts, reimplemented"), 16, UiTheme.TextSecondary);
        subtitle.HorizontalAlignment = HorizontalAlignment.Center;
        box.AddChild(subtitle);
        var rule = new ColorRect { Color = UiTheme.Border, CustomMinimumSize = new Vector2(0, 1) };
        box.AddChild(rule);
        _loadingStatus = Ui.Label(Loc.T("shell.loadingIntro", "Loading game data and vanilla map."), 15, UiTheme.TextPrimary);
        _loadingStatus.HorizontalAlignment = HorizontalAlignment.Center;
        box.AddChild(_loadingStatus);
        var hint = Ui.Label(Loc.T("shell.loadingHint", "Reading your local install read-only. No game assets are copied."), 12, UiTheme.TextSecondary);
        hint.HorizontalAlignment = HorizontalAlignment.Center;
        box.AddChild(hint);
        _loadingOverlay = overlay;
    }

    private async void BeginStartup()
    {
        // Let the loading screen paint before the heavy table/asset/map work starts.
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (_loadingStatus is not null) _loadingStatus.Text = Loc.T("shell.loadingData", "Loading game data.");
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        GameSettings.Current = GameSettings.Load(GameSettings.DefaultPath);
        GameSettings.Current.Apply(this);
        BootstrapSimulation();
        if (_loadingStatus is not null) _loadingStatus.Text = Loc.T("shell.buildingInterface", "Building interface.");
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        BuildUi();
        if (_loadingStatus is not null) _loadingStatus.Text = Loc.T("shell.loadingMap", "Loading vanilla map.");
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        LoadVanillaWorldMap();
        if (_loadingStatus is not null) _loadingStatus.Text = Loc.T("shell.preparingShipyard", "Preparing shipyard.");
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        Rebuild3DShipPreview();
        SuggestDesign();
        RefreshAllViews();
        ResetMapLog($"{_sim.CurrentDate:MMMM yyyy} - Campaign: {_sim.Nations.FirstOrDefault(n => n.IsHuman)?.DisplayName ?? "-"}, turn {_sim.CurrentTurn}.");

        if (!string.IsNullOrEmpty(_screenshotPath))
        {
            SelectTab("3D Ship Constructor");
            // --screenshot-frames N waits longer, so effects such as smoke can build up first.
            _screenshotFramesLeft = int.TryParse(CliValue("--screenshot-frames"), out int frames) && frames > 0 ? frames : 20;
        }
        StartBattleFromCli();
        PrepareFleets();
        LoadVanillaSaveFromCli();
        StartCampaignBattleFromCli();
        if (!string.IsNullOrEmpty(_screenshotPath) && !_sim.HasPendingFleetBattle && CliValue("--tab") is { } tab)
        {
            for (int i = 0; i < _tabs.GetChildCount(); i++)
            {
                if (_tabs.GetChild(i).Name.ToString().Contains(tab, StringComparison.OrdinalIgnoreCase))
                {
                    _tabs.CurrentTab = i;
                    break;
                }
            }
        }

        if (ShowMainMenu())
        {
            ShowCampaignMap();
            if (OS.GetCmdlineUserArgs().Contains("--load-game", StringComparer.Ordinal))
                ShowLoadGameScreen();
            else
                BuildMainMenu();
        }
        if (_loadingOverlay is not null)
        {
            _loadingOverlay.QueueFree();
            _loadingOverlay = null;
        }
    }

    private bool ShowMainMenu()
    {
        string[] args = OS.GetCmdlineUserArgs();
        return args.Length == 0 || args.Contains("--menu", StringComparer.Ordinal) ||
            args.Contains("--load-game", StringComparer.Ordinal);
    }

    private void BuildMainMenu()
    {
        if (_menu is not null)
        {
            _menu.QueueFree();
            _menu = null;
        }
        _menu = new MainMenu(_dataSourceLabel);
        AddChild(_menu);
        ScreenFade.FadeIn(_menu);
        _menu.NewCampaignPressed += OpenNewCampaignDialog;
        _menu.ContinuePressed += ContinueMostRecent;
        _menu.LoadGamePressed += ShowLoadGameScreen;
        _menu.FeedbackPressed += OpenFeedbackDialog;
        _menu.MissionsPressed += ShowMissionsScreen;
        _menu.OptionsPressed += ShowSettingsScreen;
        _menu.QuitPressed += () => GetTree().Quit();
    }

    private SettingsScreen? _settingsScreen;

    private void ShowSettingsScreen()
    {
        if (_settingsScreen is not null) return;
        _settingsScreen = new SettingsScreen(GameSettings.Current);
        AddChild(_settingsScreen);
        ScreenFade.FadeIn(_settingsScreen);
        _settingsScreen.Closed += () =>
        {
            GameSettings.Current = GameSettings.Load(GameSettings.DefaultPath);
            GameSettings.Current.Apply(this);
            if (_settingsScreen is not null)
            {
                _settingsScreen.QueueFree();
                _settingsScreen = null;
            }
            if (_menu is not null) BuildMainMenu();
        };
    }

    private void HideMainMenu()
    {
        if (_menu is null) return;
        _menu.QueueFree();
        _menu = null;
    }

    private void ShowLoadGameScreen()
    {
        HideMainMenu();
        if (_loadScreen is not null) return;
        _loadScreen = new LoadGameScreen(CampaignDirectory);
        AddChild(_loadScreen);
        ScreenFade.FadeIn(_loadScreen);
        _loadScreen.SaveSelected += LoadCampaign;
        _loadScreen.BrowsePressed += () => OpenCampaignDialog(save: false);
        _loadScreen.BackPressed += () =>
        {
            HideLoadGameScreen();
            BuildMainMenu();
        };
    }

    private void HideLoadGameScreen()
    {
        if (_loadScreen is null) return;
        _loadScreen.QueueFree();
        _loadScreen = null;
    }

    private void ContinueMostRecent()
    {
        string? path = MostRecentSavePath(CampaignDirectory);
        if (path is null)
        {
            var dialog = new AcceptDialog { Title = Loc.T("shell.continue", "Continue"), DialogText = Loc.T("shell.noSaved", "No saved campaigns yet. Start a new campaign and save it.") };
            AddChild(dialog);
            dialog.Confirmed += dialog.QueueFree;
            dialog.PopupCentered();
            return;
        }
        LoadCampaign(path);
    }

    private static string? MostRecentSavePath(string campaignDir)
    {
        string dir = ProjectSettings.GlobalizePath(campaignDir);
        if (!Directory.Exists(dir)) return null;
        return Directory.EnumerateFiles(dir, "*" + OpenUadCampaignSave.Extension)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    /// <summary><c>--battle FIRST:SECOND</c> with optional range, seed, seconds to run first, and camera (0, 1 or 2 for both ships).</summary>
    private void StartBattleFromCli()
    {
        if (CliValue("--battle") is not { } ships) return;
        string[] names = ships.Split(':');
        if (_battle is null || names.Length != 2)
        {
            GD.PushWarning("--battle needs the game's files and two hull names separated by a colon.");
            return;
        }
        float Number(string name, float fallback) =>
            float.TryParse(CliValue(name), System.Globalization.CultureInfo.InvariantCulture, out float v) && float.IsFinite(v) ? v : fallback;
        _tabs.CurrentTab = _battle.GetIndex();
        _battle.Start(names[0], names[1], Number("--battle-range", 12000f), (ulong)Math.Max(1f, Number("--battle-seed", 1f)),
            Number("--battle-time", 0f), (int)Number("--battle-view", 0f));
    }

    private void ParseCliArgs()
    {
        string[] args = OS.GetCmdlineUserArgs();
        _demoCampaign = args.Contains("--demo-campaign", StringComparer.Ordinal);
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--screenshot")
            {
                _screenshotPath = args[i + 1];
            }
        }
    }

    public override void _Process(double delta)
    {
        if (_previewCamera is not null)
        {
            _previewCamera.Position = _cameraTarget + new Vector3(
                MathF.Cos(_cameraAngle) * _cameraRadius,
                _cameraHeight,
                MathF.Sin(_cameraAngle) * _cameraRadius);
            _previewCamera.LookAt(_cameraTarget, Vector3.Up);
        }

        if (_screenshotFramesLeft > 0)
        {
            _screenshotFramesLeft--;
            if (_screenshotFramesLeft == 0 && !string.IsNullOrEmpty(_screenshotPath))
            {
                string? dir = Path.GetDirectoryName(_screenshotPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var img = GetViewport().GetTexture().GetImage();
                img.SavePng(_screenshotPath);
                GD.Print($"[OpenUAD] Saved screenshot to {_screenshotPath}");
                GetTree().Quit(0);
            }
        }
    }

    private void BootstrapSimulation()
    {
        string installRoot = UadInstallLocator.DefaultSteamPath;
        _installRoot = installRoot;
        string resPath = Path.Combine(installRoot, "Ultimate Admiral Dreadnoughts_Data", "resources.assets");

        if (!_demoCampaign && File.Exists(resPath))
        {
            var gameData = VanillaAssetsDataLoader.LoadFromInstall(installRoot);
            var start = NewCampaignFromCli(gameData);
            _sim = CampaignFactory.CreateFromData(gameData, start.Year, start.Nation, start.Difficulty,
                NewCampaignRuleset(start.HistoricalAi, start.SharedDesigns, start.SavedDesigns));
            ImportStartupDesigns(_sim, start.SharedDesigns, start.SavedDesigns);
            _gameData = gameData;
            _shipStats = ShipStatTable.FromGameData(gameData);
            _shipCatalog = ShipCatalog.FromGameData(gameData);
            _assetsReader = UnityAssetsReader.Open(resPath);
            _modelBuilder = new ShipModelBuilder(_assetsReader);
            _outfitter = new ShipOutfitter(_shipCatalog, _modelBuilder);
            _shipRenderer = new ShipRenderer(_assetsReader, _modelBuilder);
            _hulls = _shipCatalog.Parts.Values
                .Where(p => p.Type == "hull" && p.Params.ShipType.Length > 0 && _assetsReader.Prefabs.Contains(p.Model))
                .OrderBy(p => Array.IndexOf(ShipClassOrder, p.Params.ShipType) is var i && i < 0 ? 99 : i)
                .ThenBy(p => p.DisplayName, StringComparer.Ordinal).ThenBy(p => p.Name, StringComparer.Ordinal)
                .ToList();
            _dataSourceLabel = $"Steam UAD ({gameData.Tables.Count} tables, {_hulls.Count} hulls)";
            if (_sim.Nations.Count > 0)
            {
                return;
            }
        }

        var ps = new ParamStore(new Dictionary<string, string>
        {
            ["research_progress_base"] = "5.0",
            ["crew_weight_max"] = "0.1",
        });
        _dataSourceLabel = _demoCampaign ? "Standalone demo campaign" : "Synthetic Demo Dataset";

        _sim = CreateSyntheticCampaign(ps, DemoScenarios[0]);

        _shipCatalog = new ShipCatalog(
            parts: new Dictionary<string, PartSpec>
            {
                ["bb_demo_hull"] = new("bb_demo_hull", "hull", "bb_demo_hull", 5200f, 1_200_000f, 650f, 0f, 0, 10000f, 28000f, 15f)
                {
                    HullWeightRatio = 0.25f,
                    Params = PartParams.Parse("type(bb)"),
                },
                ["turret_12in"] = new("turret_12in", "barbette", "turret_12in", 480f, 140_000f, 45f, 12f, 2, 0f, 0f, 0f),
                ["funnel_main"] = new("funnel_main", "funnel", "funnel_main", 130f, 30_000f, 12f, 0f, 0, 0f, 0f, 0f),
            },
            guns: new Dictionary<string, GunSpec>(),
            components: new Dictionary<string, ComponentSpec>
            {
                ["main_engine_1"] = new("main_engine_1", "engine", 180f),
            },
            hullData: new Dictionary<string, HullDataSpec>(),
            mounts: new Dictionary<string, MountSpec>
            {
                ["bb_demo_hull/1"] = new("bb_demo_hull/1", "bb_demo_hull", 1, true, 0f, 1.4f, 6.5f, 0f, "center",
                    new HashSet<string> { "barbette" }, 8f, 15f, 1, 3, new HashSet<string> { "check_all" }, 0f, 0f),
                ["bb_demo_hull/2"] = new("bb_demo_hull/2", "bb_demo_hull", 2, true, 0f, 1.4f, -6.5f, 180f, "center",
                    new HashSet<string> { "barbette" }, 8f, 15f, 1, 3, new HashSet<string> { "check_all" }, 0f, 0f),
                ["bb_demo_hull/3"] = new("bb_demo_hull/3", "bb_demo_hull", 3, true, 0f, 1.6f, 0f, 0f, "center",
                    new HashSet<string> { "funnel" }, 0f, 0f, 0, 0, new HashSet<string> { "check_all" }, 0f, 0f),
            })
        {
            ShipTypes = new Dictionary<string, ShipTypeSpec> { ["bb"] = new("bb", "Battleship", 1.1f, 2.6f, 0.00016f, 3.5f, 15f, 39f, 0f) },
        };
    }

    /// <summary>Vanilla-like category bar entries: label shown on the button and the tab it selects.</summary>
    private static readonly (string Key, string Label, string Tab)[] CategoryOrder =
    {
        ("tab.world", "WORLD", "Campaign Map"),
        ("tab.politics", "POLITICS", "Campaign Overview"),
        ("tab.finances", "FINANCES", "Finances"),
        ("tab.research", "RESEARCH", "Research"),
        ("tab.shipDesign", "SHIP DESIGN", "3D Ship Constructor"),
        ("tab.fleet", "FLEET", "Fleet & Battles"),
        ("tab.submarines", "SUBMARINES", "Submarines"),
    };

    private void BuildUi()
    {
        var root = new VBoxContainer();
        root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        root.AddThemeConstantOverride("separation", 0);
        AddChild(root);

        // Top strip: OpenUAD mark, the category bar (WORLD, POLITICS, ...), and file/feedback actions.
        var topPanel = new PanelContainer();
        topPanel.AddThemeStyleboxOverride("panel", UiTheme.TopBarBox());
        root.AddChild(topPanel);
        var topBar = new HBoxContainer();
        topBar.AddThemeConstantOverride("separation", 6);
        topPanel.AddChild(topBar);
        _categoryBar = new HBoxContainer();
        _categoryBar.AddThemeConstantOverride("separation", 4);
        topBar.AddChild(_categoryBar);
        topBar.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        BuildCampaignFileControls(topBar);

        // Main tabs: the built-in tab strip is hidden because the category bar drives them.
        _tabs = new TabContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        _tabs.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
        _tabs.GetTabBar().Visible = false;
        root.AddChild(_tabs);

        var (overviewScroll, overviewList) = Ui.Scroll();
        overviewScroll.Name = "Campaign Overview";
        _overviewList = overviewList;
        _tabs.AddChild(overviewScroll);

        var (financesScroll, financesList) = Ui.Scroll();
        financesScroll.Name = "Finances";
        _financesList = financesList;
        _tabs.AddChild(financesScroll);

        var (researchScroll, researchList) = Ui.Scroll();
        researchScroll.Name = "Research";
        _researchList = researchList;
        _tabs.AddChild(researchScroll);

        var designerTab = BuildDesignerTab();
        designerTab.Name = "3D Ship Constructor";
        _tabs.AddChild(designerTab);

        var submarinesTab = BuildSubmarinesTab();
        submarinesTab.Name = "Submarines";
        _tabs.AddChild(submarinesTab);

        if (_gameData is not null && _outfitter is not null && _shipRenderer is not null && _hulls.Count > 0)
        {
            _battle = new BattleView(_gameData, _shipCatalog, _outfitter, _shipRenderer, _hulls,
            MissionFlags.DefaultDirectories(_installRoot)) { Name = "Battle" };
            _battle.FleetBattleFinished += OnTacticalBattleFinished;
            _tabs.AddChild(_battle);
        }

        var fleetTab = BuildFleetTab();
        fleetTab.Name = "Fleet & Battles";
        _tabs.AddChild(fleetTab);
        _tabs.AddChild(BuildCampaignMap());

        foreach (var (key, label, tab) in CategoryOrder)
        {
            if (FindTab(tab) < 0) continue;
            var button = new Button
            {
                Text = Loc.T(key, label),
                TooltipText = Loc.Format("tab.open", $"Open {tab}", Loc.T(key, label)),
                FocusMode = FocusModeEnum.None,
                CustomMinimumSize = new Vector2(0, 34),
            };
            button.Pressed += () => SelectTab(tab);
            _categoryBar.AddChild(button);
            _categories.Add((button, tab));
        }

        // Bottom-right date card with the gold Next Turn button, as in the original.
        _turnPanel = new PanelContainer { Name = "TurnPanel" };
        _turnPanel.SetAnchorsPreset(LayoutPreset.BottomRight);
        _turnPanel.OffsetLeft = -268;
        _turnPanel.OffsetRight = -14;
        _turnPanel.OffsetTop = -150;
        _turnPanel.OffsetBottom = -14;
        _turnPanel.GrowHorizontal = GrowDirection.Begin;
        _turnPanel.GrowVertical = GrowDirection.Begin;
        AddChild(_turnPanel);
        var turnBox = new VBoxContainer();
        turnBox.AddThemeConstantOverride("separation", 6);
        _turnPanel.AddChild(turnBox);
        _cashLabel = Ui.Label(Loc.T("shell.cashUnknown", "Cash: --"), UiTheme.FontSizeSmall, UiTheme.TextSecondary);
        _cashLabel.HorizontalAlignment = HorizontalAlignment.Center;
        _cashLabel.ClipText = true;
        turnBox.AddChild(_cashLabel);
        _dateLabel = Ui.Label("--", 22, UiTheme.TextPrimary);
        _dateLabel.HorizontalAlignment = HorizontalAlignment.Center;
        turnBox.AddChild(_dateLabel);
        _nextTurnButton = new Button { Text = Loc.T("shell.nextTurn", "Next Turn"), TooltipText = Loc.T("shell.advanceMonth", "Advance one month.") };
        UiTheme.MakePrimary(_nextTurnButton);
        _nextTurnButton.Pressed += OnNextTurnPressed;
        turnBox.AddChild(_nextTurnButton);
        _campaignFileStatus = Ui.Label("", UiTheme.FontSizeSmall, UiTheme.TextSecondary);
        _campaignFileStatus.HorizontalAlignment = HorizontalAlignment.Center;
        _campaignFileStatus.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        turnBox.AddChild(_campaignFileStatus);

        _tabs.TabChanged += _ =>
        {
            RefreshChrome();
            // Recompute the constructor's Order message after switching tabs so it never shows stale text.
            if (_sim is not null && _shipCatalog is not null && _designerStats is not null &&
                CurrentTab() == "3D Ship Constructor")
                RefreshDesignerStats();
        };
        RefreshChrome();
    }

    /// <summary>Index of the tab whose internal name matches, or -1.</summary>
    private int FindTab(string name)
    {
        for (int i = 0; i < _tabs.GetTabCount(); i++)
            if (_tabs.GetChild(i).Name == name) return i;
        return -1;
    }

    private void SelectTab(string name)
    {
        int index = FindTab(name);
        if (index < 0 || _tabs.IsTabDisabled(index) || _tabs.CurrentTab == index) return;
        _tabs.CurrentTab = index;
    }

    /// <summary>Name of the tab currently shown, or an empty string.</summary>
    private string CurrentTab()
    {
        if (_tabs is null) return "";
        int current = _tabs.CurrentTab;
        return current >= 0 && current < _tabs.GetTabCount() ? _tabs.GetChild(current).Name : "";
    }

    /// <summary>Handles the rebindable UI/navigation keys (tabs, campaign map and next turn).</summary>
    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false } key) return;
        if (key.CtrlPressed || key.AltPressed || key.MetaPressed) return;
        if (_menu is not null || _loadScreen is not null || _settingsScreen is not null ||
            _missionsScreen is not null || _fleetCreationScreen is not null) return;
        var focus = GetViewport()?.GuiGetFocusOwner();
        if (focus is LineEdit or TextEdit) return;
        string action = GameSettings.Current.ActionFor(key.Keycode);
        bool handled = action switch
        {
            "TabNext" => TryCycleTab(1),
            "TabPrevious" => TryCycleTab(-1),
            "WorldMap" => TrySelectTab("Campaign Map"),
            "NextTurn" => TryNextTurnHotkey(),
            _ => false,
        };
        if (handled) GetViewport()?.SetInputAsHandled();
    }

    private bool TryCycleTab(int delta)
    {
        if (_tabs is null) return false;
        int count = _tabs.GetTabCount();
        if (count <= 1) return false;
        int current = _tabs.CurrentTab;
        for (int step = 1; step <= count; step++)
        {
            int candidate = ((current + delta * step) % count + count) % count;
            if (_tabs.IsTabDisabled(candidate)) continue;
            if (candidate == current) return false;
            _tabs.CurrentTab = candidate;
            return true;
        }
        return false;
    }

    private bool TrySelectTab(string name)
    {
        if (_tabs is null) return false;
        int index = FindTab(name);
        if (index < 0 || _tabs.IsTabDisabled(index)) return false;
        SelectTab(name);
        return true;
    }

    private bool TryNextTurnHotkey()
    {
        if (_sim is null || _sim.Outcome is not null || !_sim.IsAtTurnBoundary || _nextTurnButton is null ||
            _nextTurnButton.Disabled) return false;
        OnNextTurnPressed();
        return true;
    }

    /// <summary>Updates the category bar (active/disabled gold states) and hides the date card on the battle view.</summary>
    private void RefreshChrome()
    {
        if (_tabs is null || _categoryBar is null) return;
        int currentIndex = _tabs.GetCurrentTab();
        string current = currentIndex >= 0 && currentIndex < _tabs.GetTabCount() ? _tabs.GetChild(currentIndex).Name : "";
        foreach (var (button, tab) in _categories)
        {
            int index = FindTab(tab);
            bool active = tab == current || (tab == "Fleet & Battles" && current == "Battle");
            button.Disabled = index < 0 || _tabs.IsTabDisabled(index);
            button.AddThemeStyleboxOverride("normal", UiTheme.CategoryBox(active));
            button.AddThemeStyleboxOverride("hover", UiTheme.CategoryBox(active, hover: true));
            button.AddThemeStyleboxOverride("pressed", UiTheme.CategoryBox(true));
            button.AddThemeStyleboxOverride("focus", UiTheme.CategoryBox(active));
            button.AddThemeStyleboxOverride("disabled", UiTheme.CategoryBox(false));
            button.AddThemeColorOverride("font_color", active ? UiTheme.AccentText : UiTheme.TextPrimary);
            button.AddThemeColorOverride("font_hover_color", active ? UiTheme.AccentText : UiTheme.AccentHover);
            button.AddThemeColorOverride("font_pressed_color", UiTheme.AccentText);
            button.AddThemeColorOverride("font_focus_color", active ? UiTheme.AccentText : UiTheme.TextPrimary);
            button.AddThemeColorOverride("font_disabled_color", new Color(0.45f, 0.42f, 0.36f));
        }
        if (_turnPanel is not null) _turnPanel.Visible = current != "Battle" && current != "3D Ship Constructor";
    }

    private Control BuildFleetTab()
    {
        var split = new HSplitContainer { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var left = new VBoxContainer { CustomMinimumSize = new Vector2(720, 0) };
        BuildFleetOrders(left);
        BuildEncounterControls(left);
        BuildFleetManagement(left);
        if (_demoCampaign) BuildDemoShipOrder(left);

        _tacticalButton = new Button { Text = Loc.T("shell.tacticalBattle", "Fight tactical battle"), Disabled = true };
        _tacticalButton.Pressed += OnTacticalBattlePressed;
        left.AddChild(_tacticalButton);

        _fightButton = new Button { Text = Loc.T("shell.autoResolve", "Auto-resolve battle"), Disabled = true };
        _fightButton.Pressed += OnFightPressed;
        left.AddChild(_fightButton);

        var (fleetScroll, fleetList) = Ui.Scroll();
        _fleetList = fleetList;
        left.AddChild(fleetScroll);
        split.AddChild(Pad(left, 12));

        var right = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        _fleetResultPanel = new BattleResultPanel { Name = "FleetBattleResult", Visible = false, CustomMinimumSize = new Vector2(0, 280) };
        _fleetResultPanel.Dismissed += () => _fleetResultPanel?.Hide();
        right.AddChild(_fleetResultPanel);
        _battleLog = new RichTextLabel { SizeFlagsVertical = SizeFlags.ExpandFill };
        right.AddChild(_battleLog);
        split.AddChild(Pad(right, 12));
        return split;
    }

    private static MarginContainer Pad(Control child, int margin)
    {
        var wrapper = new MarginContainer();
        foreach (string edge in new[] { "left", "right", "top", "bottom" })
            wrapper.AddThemeConstantOverride($"margin_{edge}", margin);
        wrapper.AddChild(child);
        return wrapper;
    }

    /// <summary>
    /// Gives the player and one rival a small fleet of real outfitted hulls so campaigns can fight battles.
    /// </summary>
    /// <summary>Real campaigns roll each battle's conditions from the accuracy table; the demo stays calm and clear.</summary>
    private void ConfigureBattleWeather(CampaignSimulation sim)
    {
        sim.BattleConditionTable = _demoCampaign || _gameData is null ? null : BattleConditionOptions.FromGameData(_gameData);
        sim.BattleTypes = _demoCampaign || _gameData is null ? null : CampaignBattleType.FromGameData(_gameData);
        sim.TechnologyEffects = _demoCampaign || _gameData is null ? null : CampaignSimulation.TechnologyEffectsFromGameData(_gameData);
        sim.TransportFactory = _demoCampaign ? null : BuildTransport;
        // Personalities come from the game data, so a loaded campaign takes them again.
        if (!_demoCampaign && _gameData is not null)
        {
            sim.ConfigureDesignUnlocks(_gameData);
            sim.ConfigureGameData(_gameData);
            sim.ConfigureEvents(_gameData);
            sim.AssignPersonalities(_gameData);
        }
        // BattleView now renders ships without prefab outfits via procedural stand-in hulls, so every AI major can build.
        sim.ConfigureAiShipbuilding(_demoCampaign ? null : _gameData, _demoCampaign ? null : _shipCatalog);
    }

    // Transports exist only for the battle they sail in; their outfits are kept apart from the fleets' and dropped
    // once the battle view has them.
    private readonly Dictionary<BattleShipSpec, OutfittedShip> _transportOutfits = new(ReferenceEqualityComparer.Instance);

    /// <summary>A transport for a convoy battle: the transport hull at a seeded draw within its tonnage range, outfitted like any hull.</summary>
    private FleetShip? BuildTransport(NationState nation, int index, BattleRandom random)
    {
        if (_gameData is null || _outfitter is null || _shipCatalog is null || _sim is null) return null;
        var hull = _hulls.FirstOrDefault(h => h.Params.ShipType == CampaignBattleType.TransportClass);
        if (hull is null) return null;
        try
        {
            // The vanilla hull lottery: each transport draws its own tonnage inside the hull's range,
            // plus speed and operational range when the ship type carries random_speed / random_range.
            float tonnage = random.Range(hull.TonnageMin, hull.TonnageMax);
            if (_outfitter.Outfit(hull, tonnage) is not { } outfit) return null;
            int year = OutfittedDesign.YearOf(hull);
            float speed = _shipCatalog.ShipTypes.TryGetValue(CampaignBattleType.TransportClass, out var trType) &&
                trType.RandomSpeed && trType.SpeedMax > trType.SpeedMin
                ? random.Range(trType.SpeedMin, trType.SpeedMax)
                : OutfittedDesign.DefaultSpeed(hull, _shipCatalog);
            int? rangeKm = trType?.RandomRange == true && trType.MaxRangeKm is > 0f
                ? Math.Max(100, (int)MathF.Round(trType.MaxRangeKm.Value * random.Range(0.75f, 1.25f)))
                : (int?)null;
            var design = OutfittedDesign.Fit(outfit, tonnage, speed,
                DesignTech.ForYear(_gameData, year), _shipCatalog, _sim.Params);
            string name = $"{nation.DisplayName} transport {index + 1}";
            var spec = OutfittedDesign.ToBattleSpec(outfit, design, _shipCatalog, TorpedoTech.ForYear(_gameData, year), 0, name, _shipStats)
                with { TotalCrew = ShipDesignEvaluator.Evaluate(design, _shipCatalog, _sim.Params).TotalCrew };
            _transportOutfits[spec] = outfit;
            return new FleetShip(name, CampaignBattleType.TransportClass, spec)
            {
                RangeKm = rangeKm,
                CargoTons = MathF.Round(tonnage * 0.6f),
            };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or KeyNotFoundException)
        {
            GD.PushWarning($"Cannot build a transport: {ex.Message}");
            return null;
        }
    }

    private void PrepareFleets(bool skipHumanFleet = false, int? preparationYears = null)
    {
        _preparationSummary = null;
        if (_demoCampaign)
        {
            PrepareDemoCampaign();
            return;
        }
        if (_gameData is null || _outfitter is null || _hulls.Count == 0) return;
        _battleRules = new BattleRules(_gameData.Params, PenetrationTable.FromGameData(_gameData)) { CrewLevels = CrewTrainingLevel.FromGameData(_gameData) };
        _sim.BattleRules = _battleRules;
        ConfigureBattleWeather(_sim);

        var human = _sim.Nations.FirstOrDefault(n => n.IsHuman);
        if (human is null) return;
        _enemyNation = FindFleetRival(_sim);
        if (_enemyNation is null) return;

        var humanHulls = StartingSquadron(human.Id, offset: 0);
        var enemyHulls = StartingSquadron(_enemyNation.Id, offset: 1);
        if (enemyHulls.Count == 0) return;
        if (!skipHumanFleet && humanHulls.Count > 0) AddFleetShips(human, humanHulls, 0, humanHulls.Count, side: 0);
        AddFleetShips(_enemyNation, enemyHulls, 0, enemyHulls.Count, side: 1);
        // Simulate the selected preparation period month by month (economy, research, shipyard/AI building, minors and
        // events) before turn 0. The player and primary rival keep their 3D-outfitted squadrons on top of that.
        float prepYears = preparationYears ?? _sim.Params.GetFloat("fleet_generation_years", 5f);
        int prepMonths = Math.Max(0, (int)(prepYears * 12f));
        var skipPrepFleet = new HashSet<string>(StringComparer.Ordinal) { _enemyNation.Id };
        _preparationSummary = _sim.SimulatePreparationMonths(_gameData, _shipCatalog, prepMonths,
            maxShipsPerNation: 12, maxConcurrentBuilds: 3, skipFleetNations: skipPrepFleet, skipNations: skipPrepFleet);
        _sim.ConfigureAiShipbuilding(_gameData, _shipCatalog);
        ConfigureDefaultFleetTheatre(_sim);
        ApplyTheatrePortCapacities(_sim);
        RefreshFleetView();
    }

    /// <summary>
    /// A mixed starting squadron: two capital ships, two cruisers and two destroyers, each the earliest hull of that
    /// type the nation may build, or the earliest of any nation when it has none.
    /// </summary>
    private List<PartSpec> StartingSquadron(string nationId, int offset)
    {
        var squadron = new List<PartSpec>();
        foreach (var types in new[] { new[] { "bb", "bc" }, new[] { "bb", "bc" }, new[] { "ca" }, new[] { "cl" }, new[] { "dd" }, new[] { "dd" } })
        {
            var candidates = _hulls.Where(h => types.Contains(h.Params.ShipType)).ToList();
            var own = candidates.Where(h => h.Countries.Count == 0 || h.Countries.Contains(nationId)).ToList();
            if (own.Count > 0) candidates = own;
            if (candidates.Count == 0) continue;
            int earliest = candidates.Min(h => h.Params.Generation);
            var pool = candidates.Where(h => h.Params.Generation == earliest).OrderBy(h => h.Name, StringComparer.Ordinal).ToList();
            squadron.Add(pool[(offset + squadron.Count) % pool.Count]);
        }
        return squadron;
    }

    private void AddFleetShips(NationState nation, List<PartSpec> hulls, int offset, int count, int side)
    {
        for (int i = 0; i < count; i++)
        {
            var hull = hulls[(offset + i) % hulls.Count];
            try
            {
                float tonnage = (hull.TonnageMin + hull.TonnageMax) * 0.5f;
                var outfit = _outfitter!.Outfit(hull, tonnage);
                if (outfit is null) continue;
                int year = OutfittedDesign.YearOf(hull);
                var design = OutfittedDesign.Fit(outfit, tonnage, OutfittedDesign.DefaultSpeed(hull, _shipCatalog),
                    DesignTech.ForYear(_gameData!, year), _shipCatalog, _sim.Params);
                string name = NextShipName(nation, $"{nation.DisplayName} {hull.DisplayName}");
                var evaluation = ShipDesignEvaluator.Evaluate(design, _shipCatalog, _sim.Params);
                // Starting ships carry their design's complement, as ordered ships do, so they lose crew by station.
                var spec = OutfittedDesign.ToBattleSpec(outfit, design, _shipCatalog,
                    TorpedoTech.ForYear(_gameData!, year), side, name, _shipStats) with { TotalCrew = evaluation.TotalCrew };
                nation.Fleet.Add(new FleetShip(name, hull.Params.ShipType, spec)
                {
                    Blueprint = design with { Name = name },
                    IsStartingShip = true,
                    RangeKm = CampaignFleet.DesignRangeKm(design, _shipCatalog),
                    DesignCost = evaluation.TotalCost is > 0f and var price ? price : null,
                });
                _fleetOutfits.Add(spec, outfit);
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IOException)
            {
                GD.PushWarning($"Cannot build a fleet ship from {hull.Name}: {ex.Message}");
            }
        }
    }

    private void OnFightPressed()
    {
        if (_sim.HasPendingFleetBattle) return;
        if (_sim.PendingWartimeEncounter is { } offer)
        {
            var selected = SelectedDeployment();
            if (selected.Length == 0) return;
            var result = _sim.AutoResolveWartimeBattle(selected);
            FinishWartimeEncounter(offer, result);
            return;
        }
        if (_sim.FleetTheatre is not null || _battleRules is null || _enemyNation is null) return;
        var human = _sim.Nations.FirstOrDefault(n => n.IsHuman);
        if (human is null) return;
        ShowFleetResult(_sim.ResolveFleetBattle(human, _enemyNation, _battleRules,
            _sim.BattleRangeMeters, (ulong)(_sim.CurrentTurn + 1)), human, _enemyNation);
    }

    private void OnTacticalBattlePressed()
    {
        if (_battle is not { } view || _sim.HasPendingFleetBattle) return;
        FleetEngagement? encounter;
        if (_sim.PendingWartimeEncounter is not null)
        {
            var selected = SelectedDeployment();
            if (selected.Length == 0) return;
            encounter = _sim.BeginWartimeBattle(selected);
        }
        else
        {
            if (_sim.FleetTheatre is not null) return;
            var player = _sim.Nations.FirstOrDefault(n => n.IsHuman);
            if (player is null || _battleRules is not { } rules || _enemyNation is not { } enemy) return;
            encounter = _sim.BeginFleetBattle(player, enemy, rules, _sim.BattleRangeMeters, (ulong)(_sim.CurrentTurn + 1));
        }
        if (encounter is null) return;
        try
        {
            var outfits = new Dictionary<BattleShipSpec, OutfittedShip>(_fleetOutfits, ReferenceEqualityComparer.Instance);
            foreach (var (spec, outfit) in _transportOutfits) outfits.TryAdd(spec, outfit);
            _transportOutfits.Clear();
            view.BattleKind = "campaign";
            view.BattleTitle = "";
            view.BattleMissionId = null;
            view.StandaloneEngagement = false;
            view.CanSaveBattle = true;
            view.CampaignSaveCallback = SaveCampaignBattle;
            view.StartFleetBattle(encounter, outfits);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or KeyNotFoundException)
        {
            _sim.CancelUnstartedFleetBattle(encounter);
            _battleLog.Text = $"Cannot open the tactical battle: {ex.Message}";
            return;
        }

        int tacticalTab = view.GetIndex();
        _tabs.CurrentTab = tacticalTab;
        for (int i = 0; i < _tabs.GetTabCount(); i++)
            if (i != tacticalTab) _tabs.SetTabDisabled(i, true);
        RefreshChrome();
        RefreshAllViews();
    }

    private void OnTacticalBattleFinished(FleetEngagement engagement)
    {
        if (_activeMission is not null)
        {
            FinishMissionBattle(engagement);
            return;
        }
        var offer = _sim.PendingWartimeEncounter;
        if (_sim.CompleteFleetBattle(engagement) is not { } result) return;

        for (int i = 0; i < _tabs.GetTabCount(); i++)
        {
            _tabs.SetTabDisabled(i, false);
            if (_tabs.GetChild(i).Name == "Fleet & Battles") _tabs.CurrentTab = i;
        }
        RefreshChrome();
        _battle!.LeaveFleetBattle();
        if (offer is not null) FinishWartimeEncounter(offer, result);
        else
        {
            var player = _sim.Nations.First(n => n.IsHuman);
            ShowFleetResult(result, player, _enemyNation!);
            RefreshAllViews();
        }
    }

    private void ShowFleetResult(FleetBattleResult? result, NationState human, NationState enemy)
    {
        if (result is null)
        {
            _battleLog.Text = Loc.T("shell.noShipsLeft", "No ships left on both sides.");
            _fleetResultPanel?.Hide();
        }
        else
        {
            string winner = result.Winner < 0 ? "a draw" : result.Winner == 0 ? human.DisplayName : enemy.DisplayName;
            _battleLog.Text = $"Battle after {result.Duration / 60f:F0} minutes: {winner}.";
            if (result.ConvoyCargoTotal > 0f)
                _battleLog.Text += $"\nConvoy cargo: {result.ConvoyCargoTotal - result.ConvoyCargoLost:N0} of {result.ConvoyCargoTotal:N0} t saved ({result.ConvoyCargoLost:N0} t lost).";
            foreach (var loss in result.TransportLosses)
            {
                var affected = loss.NationId == human.Id ? human : _sim.Nations.FirstOrDefault(n => n.Id == loss.NationId);
                _battleLog.Text += $"\n{loss.NationName} lost {loss.TransportsLost} transport(s): " +
                    $"transport capacity now {affected?.TransportCapacity ?? 0f:F0}%, income penalty {((affected?.TransportIncomeLoss ?? 0f) * 100f):F1}%.";
            }
            string battleLine = $"{_sim.CurrentDate:MMMM yyyy} — Battle vs {enemy.DisplayName}: {winner}.";
            if (result.ConvoyCargoTotal > 0f)
                battleLine += $" Convoy cargo {result.ConvoyCargoTotal - result.ConvoyCargoLost:N0}/{result.ConvoyCargoTotal:N0} t saved.";
            foreach (var loss in result.TransportLosses)
                battleLine += $" {loss.NationName} lost {loss.TransportsLost} transport(s), capacity {loss.CapacityLost:F1}%.";
            AppendMapLog(battleLine);
            if (_fleetResultPanel is not null)
            {
                string title = result.Winner < 0 ? "Draw" : result.Winner == 0 ? "Victory" : "Defeat";
                string subtitle = $"{human.DisplayName} vs {enemy.DisplayName} · {TimeSpan.FromSeconds(result.Duration).ToString(@"h\:mm\:ss")}";
                string? cargo = result.ConvoyCargoTotal > 0f
                    ? $"Convoy cargo: {result.ConvoyCargoTotal - result.ConvoyCargoLost:N0} of {result.ConvoyCargoTotal:N0} t saved ({result.ConvoyCargoLost:N0} t lost)."
                    : null;
                if (result.TransportLosses.Count > 0)
                {
                    string transportLine = string.Join(" ", result.TransportLosses.Select(loss =>
                        $"{loss.NationName} lost {loss.TransportsLost} transport(s): capacity -{loss.CapacityLost:F1}%, " +
                        $"income penalty {(loss.IncomePenalty * 100f):F1}%."));
                    cargo = cargo is null ? transportLine : cargo + " " + transportLine;
                }
                var ships = result.Ships
                    .Select(s => new BattleReportShip(s.Name, s.Side == 0, s.Sunk, s.SinkReason,
                        DamageDealt: s.DamageDealt, DamageShare: s.DamageShare))
                    .ToList();
                _fleetResultPanel.Show(new BattleReport(title, subtitle, result.Winner == 0, cargo, ships), "Dismiss");
                ScreenFade.FadeIn(_fleetResultPanel, 0.15f);
                UiSfx.Result(this, result.Winner == 0);
            }
        }
        RefreshFleetView();
    }

    private void OrderConstructorDesign()
    {
        if (!_sim.IsAtTurnBoundary) return;
        var player = _sim.Nations.FirstOrDefault(n => n.IsHuman);
        if (_ship is not { } ship || _gameData is not { } data || player is null ||
            _sim.FleetTheatre?.StationFor(player.Id) is { Position: not FleetPosition.HomePort }) return;

        var design = ConstructorBlueprint(ship);
        if (_sim.IsDesignObsolete(player, design.Name + " (Custom)"))
        {
            _fleetAdditionStatus.Text = "This design is marked obsolete; restore it before ordering new ships.";
            return;
        }
        var evaluation = ShipDesignEvaluator.Evaluate(design, _shipCatalog, _sim.Params);
        if (!evaluation.IsValid)
        {
            _fleetAdditionStatus.Text = evaluation.Issues[0].Message;
            return;
        }

        string name = NextShipName(player, design.Name);
        design = design with { Name = name };
        var torpedoTech = TorpedoTech.ForYear(data, OutfittedDesign.YearOf(ship.Hull));
        var spec = OutfittedDesign.ToBattleSpec(ship, design, _shipCatalog, torpedoTech, side: 0, name: name, stats: _shipStats)
            with { TotalCrew = evaluation.TotalCrew };
        if (!_sim.TryOrderShip(player, new FleetShip(name, ship.Hull.Params.ShipType, spec)
            { Blueprint = design, RangeKm = CampaignFleet.DesignRangeKm(design, _shipCatalog), DesignCost = evaluation.TotalCost }, evaluation.TotalCost))
        {
            _fleetAdditionStatus.Text = "This ship cannot be ordered with the current budget or fleet position.";
            return;
        }
        _fleetOutfits.Add(spec, ship);
        RefreshAllViews();
        _fleetAdditionStatus.Text = $"Ordered {name}. Construction takes {TravelTime(CampaignSimulation.ConstructionMonths(spec.Tonnage))}.";
    }

    private static string NextShipName(NationState nation, string stem)
    {
        string name = stem;
        for (int suffix = 2; nation.Fleet.Any(ship => ship.Name == name) ||
            nation.Shipyard.Any(order => order.Ship.Name == name); suffix++)
            name = $"{stem} {suffix}";
        return name;
    }

    private void RefreshFleetView()
    {
        if (_fleetList is null) return;
        RefreshDesignList();
        RefreshEncounterControls();
        RefreshFleetOrders();
        RefreshFleetManagement();
        RefreshCampaignMap();
        RefreshDemoShipOrder();
        _nextTurnButton.Disabled = !_sim.IsAtTurnBoundary || _sim.Outcome is not null;
        _nextTurnButton.TooltipText = _sim.Outcome is not null ? Loc.T("shell.campaignEnded", "The campaign has ended.") : Loc.T("shell.advanceMonth", "Advance one month.");
        _saveCampaignButton.Disabled = !_sim.IsAtTurnBoundary;
        if (_newDemoButton is not null) _newDemoButton.Disabled = !_sim.IsAtTurnBoundary;
        if (_newCampaignButton is not null) _newCampaignButton.Disabled = !_sim.IsAtTurnBoundary;
        _loadCampaignButton.Disabled = !_sim.IsAtTurnBoundary;
        var activeSpecs = _sim.Nations.SelectMany(n => n.Fleet.Concat(n.Shipyard.Select(order => order.Ship))).Select(s => s.Spec)
            .ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var spec in _fleetOutfits.Keys.Where(spec => !activeSpecs.Contains(spec)).ToArray())
            _fleetOutfits.Remove(spec);
        RebuildFleetList();
    }

    private Control BuildDesignerTab()
    {
        var frame = new Control { ClipContents = true };
        // Full-bleed 3D dockyard view with floating translucent cards, as in the original's constructor.
        var vpContainer = new SubViewportContainer { Stretch = true };
        vpContainer.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var vp = new SubViewport { Size = new Vector2I(960, 720), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        vpContainer.AddChild(vp);
        // Left-drag looks round the ship, right-drag moves the selected mounted part on the deck plane,
        // and the wheel zooms in or out.
        vpContainer.GuiInput += input =>
        {
            switch (input)
            {
                case InputEventMouseButton { ButtonIndex: MouseButton.Left } button:
                    _orbiting = button.Pressed;
                    break;
                case InputEventMouseButton { ButtonIndex: MouseButton.Right } right:
                    if (right.Pressed)
                        _draggingPart = SelectedMountedPartKey() is not null;
                    else if (_draggingPart)
                    {
                        _draggingPart = false;
                        CommitDesignerState();
                    }
                    break;
                case InputEventMouseMotion motion when _draggingPart:
                    DragSelectedPart(motion.Relative);
                    break;
                case InputEventMouseButton { ButtonIndex: MouseButton.WheelUp, Pressed: true }:
                    _cameraRadius *= 0.9f; _cameraHeight *= 0.9f;
                    break;
                case InputEventMouseButton { ButtonIndex: MouseButton.WheelDown, Pressed: true }:
                    _cameraRadius *= 1.1f; _cameraHeight *= 1.1f;
                    break;
                case InputEventMouseMotion motion when _orbiting:
                    _cameraAngle += motion.Relative.X * 0.005f;
                    _cameraHeight = Math.Clamp(_cameraHeight + motion.Relative.Y * 0.2f, 2f, _cameraRadius * 1.5f);
                    break;
            }
        };
        frame.AddChild(vpContainer);

        var overlay = new Control { MouseFilter = MouseFilterEnum.Ignore };
        overlay.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        frame.AddChild(overlay);

        // Left column: Designs, Characteristics, Crew and Components in a scroll, as in the original's stack.
        var leftScroll = new ScrollContainer
        {
            MouseFilter = MouseFilterEnum.Stop,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        leftScroll.AnchorLeft = 0f;
        leftScroll.AnchorRight = 0f;
        leftScroll.AnchorTop = 0f;
        leftScroll.AnchorBottom = 1f;
        leftScroll.OffsetLeft = 12f;
        leftScroll.OffsetRight = 376f;
        leftScroll.OffsetTop = 10f;
        leftScroll.OffsetBottom = -14f;
        overlay.AddChild(leftScroll);
        var left = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        left.AddThemeConstantOverride("separation", 8);
        leftScroll.AddChild(left);
        left.AddChild(BuildDesignsPanel());

        var (characteristics, controls) = Ui.Panel(Loc.T("constructor.characteristics", "Characteristics"));
        characteristics.MouseFilter = MouseFilterEnum.Stop;
        left.AddChild(characteristics);
        controls.AddThemeConstantOverride("separation", 3);

        controls.AddChild(new Label { Text = Loc.T("constructor.hull", "Hull") });
        _hullMeshSelector = new OptionButton { FitToLongestItem = false, ClipText = true, TooltipText = Loc.T("constructor.hullTip", "Choose the hull to build from.") };
        controls.AddChild(_hullMeshSelector);
        _hullMeshSelector.ItemSelected += _ => OnHullSelected();
        RebuildHullSelector(CliValue("--hull") ?? "bc_5_britain", OS.GetCmdlineUserArgs().Contains("--demo-hull"));

        _hullInfoLabel = new Label { Text = "", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        controls.AddChild(_hullInfoLabel);
        _fittingsToggle = new CheckButton { Text = Loc.T("constructor.superstructure", "Superstructure and guns"), ButtonPressed = !OS.GetCmdlineUserArgs().Contains("--bare-hull"), TooltipText = Loc.T("constructor.superstructureTip", "Show or hide superstructure and gun preview.") };
        _fittingsToggle.Toggled += _ => { Rebuild3DShipPreview(); CommitDesignerState(); };
        controls.AddChild(_fittingsToggle);

        controls.AddChild(new Label { Text = Loc.T("constructor.displacement", "Target Displacement (tons)") });
        _displacementSlider = new HSlider { MinValue = 10000, MaxValue = 28000, Step = 250, Value = 18000, TooltipText = Loc.T("constructor.displacementTip", "Target displacement in tons; midsections are added or removed to fit.") };
        _displacementSlider.ValueChanged += _ =>
        {
            // The game adds or removes midsections as tonnage changes, so only rebuild when that count changes.
            if (SelectedHull is { } h && (_ship is null || ShipModelBuilder.MiddleSectionCount(h, (float)_displacementSlider.Value)
                    != ShipModelBuilder.MiddleSectionCount(h, _ship.Tonnage)))
                Rebuild3DShipPreview();
            RefreshDesignerStats();
            CommitDesignerState();
        };
        controls.AddChild(_displacementSlider);

        controls.AddChild(new Label { Text = Loc.T("constructor.speed", "Design Speed (knots)") });
        _speedSlider = new HSlider { MinValue = 10, MaxValue = 45, Step = 0.5, Value = 21, TooltipText = Loc.T("constructor.speedTip", "Design speed in knots; sets required engine power and weight.") };
        _speedSlider.ValueChanged += _ => { RefreshDesignerStats(); CommitDesignerState(); };
        controls.AddChild(_speedSlider);

        controls.AddChild(new Label { Text = Loc.T("constructor.belt", "Main Belt Armor (inches)") });
        _beltSlider = new HSlider { MinValue = 0, MaxValue = 18, Step = 0.25, Value = 11, TooltipText = Loc.T("constructor.beltTip", "Main belt thickness in inches; drives armour weight and cost.") };
        _beltSlider.ValueChanged += v =>
        {
            _armorScheme = _armorScheme with { BeltInches = (float)v };
            SyncArmourSlidersFromScheme();
            RefreshDesignerStats();
            CommitDesignerState();
        };
        controls.AddChild(_beltSlider);

        // The game's characteristics: operating range, bulkheads and crew quarters, each a named step.
        HSlider Step(VBoxContainer parent, string title, string[] names, int start)
        {
            var label = new Label();
            var slider = new HSlider { MinValue = 0, MaxValue = names.Length - 1, Step = 1, Value = start, TickCount = names.Length, TicksOnBorders = true,
                TooltipText = $"Choose {title.ToLowerInvariant()}: {string.Join(", ", names)}." };
            void Show() => label.Text = $"{title}: {names[(int)slider.Value]}";
            slider.ValueChanged += _ => { Show(); RefreshDesignerStats(); CommitDesignerState(); };
            Show();
            parent.AddChild(label);
            parent.AddChild(slider);
            return slider;
        }
        _rangeSlider = Step(controls, "Range", LevelNames, 2);
        _bulkheadsSlider = Step(controls, "Bulkheads", LevelNames, 2);

        var (crewCard, crewBox) = Ui.Panel(Loc.T("constructor.crew", "Crew"));
        crewCard.MouseFilter = MouseFilterEnum.Stop;
        left.AddChild(crewCard);
        _quartersSlider = Step(crewBox, "Quarters", QuarterNames, 1);

        // Components tile panel: game component types grouped as tiles; equipment types toggle into the design.
        var (componentsCard, componentsBox) = Ui.Panel(Loc.T("constructor.components", "Components"));
        componentsCard.MouseFilter = MouseFilterEnum.Stop;
        left.AddChild(componentsCard);
        var componentScroll = new ScrollContainer
        {
            CustomMinimumSize = new Vector2(0, 100),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        componentsBox.AddChild(componentScroll);
        _componentsGrid = new GridContainer { Columns = 4, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _componentsGrid.AddThemeConstantOverride("h_separation", 4);
        _componentsGrid.AddThemeConstantOverride("v_separation", 4);
        componentScroll.AddChild(_componentsGrid);
        _componentStatus = Ui.Label("", 11, UiTheme.TextSecondary);
        _componentStatus.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        componentsBox.AddChild(_componentStatus);
        _componentChoicesGrid = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _componentChoicesGrid.AddThemeConstantOverride("h_separation", 4);
        _componentChoicesGrid.AddThemeConstantOverride("v_separation", 4);
        componentsBox.AddChild(_componentChoicesGrid);
        left.AddChild(BuildArmourAndPartsPanel());

        // Right column: the design's figures, section silhouettes, Crew Info and Order, as in the original.
        var right = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        right.AnchorLeft = 1f;
        right.AnchorRight = 1f;
        right.AnchorTop = 0f;
        right.AnchorBottom = 1f;
        right.OffsetLeft = -352f;
        right.OffsetRight = -12f;
        right.OffsetTop = 10f;
        right.OffsetBottom = -14f;
        right.AddThemeConstantOverride("separation", 6);
        overlay.AddChild(right);

        var (overview, overviewBox) = Ui.Panel(Loc.T("constructor.overview", "Overview"));
        overview.MouseFilter = MouseFilterEnum.Stop;
        overview.SizeFlagsVertical = SizeFlags.ExpandFill;
        right.AddChild(overview);
        _designerStats = new RichTextLabel { BbcodeEnabled = true, FitContent = true, ScrollActive = false, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _designerStats.AddThemeFontSizeOverride("normal_font_size", 13);
        _designerStats.AddThemeFontSizeOverride("bold_font_size", 13);
        overviewBox.AddChild(_designerStats);

        var (sectionsCard, sectionsBox) = Ui.Panel(Loc.T("constructor.sections", "Sections"));
        sectionsCard.MouseFilter = MouseFilterEnum.Stop;
        right.AddChild(sectionsCard);
        _designSections = new SectionMap { CustomMinimumSize = new Vector2(0, 118), MouseFilter = Control.MouseFilterEnum.Ignore };
        sectionsBox.AddChild(_designSections);

        // Crew Info as its own card, as in the original's lower-right panel.
        var (designCrewCard, designCrewBox) = Ui.Panel(Loc.T("constructor.crewInfo", "Crew Info"));
        designCrewCard.MouseFilter = MouseFilterEnum.Stop;
        right.AddChild(designCrewCard);
        _designCrewText = new RichTextLabel { BbcodeEnabled = true, FitContent = true, ScrollActive = false, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _designCrewText.AddThemeFontSizeOverride("normal_font_size", 13);
        _designCrewText.AddThemeFontSizeOverride("bold_font_size", 13);
        designCrewBox.AddChild(_designCrewText);

        var (orderCard, orderBox) = Ui.Panel(Loc.T("constructor.order", "Order"));
        orderCard.MouseFilter = MouseFilterEnum.Stop;
        right.AddChild(orderCard);
        _addToFleetButton = new Button { Text = Loc.T("constructor.orderShip", "Order ship"), Disabled = true, TooltipText = Loc.T("constructor.orderShipTip", "Order the current design from a shipyard.") };
        _addToFleetButton.Pressed += OrderConstructorDesign;
        orderBox.AddChild(_addToFleetButton);
        _fleetAdditionStatus = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        orderBox.AddChild(_fleetAdditionStatus);

        // Top toolbar: Exit and Save Design, floating over the dockyard as in the original's designer toolbar.
        var (toolbar, toolbarBox) = Ui.Panel();
        toolbar.AnchorLeft = 0.5f;
        toolbar.AnchorRight = 0.5f;
        toolbar.OffsetLeft = -280f;
        toolbar.OffsetRight = 280f;
        toolbar.OffsetTop = 8f;
        toolbar.OffsetBottom = 48f;
        toolbar.MouseFilter = MouseFilterEnum.Stop;
        overlay.AddChild(toolbar);
        var toolbarRow = new HBoxContainer();
        toolbarRow.AddThemeConstantOverride("separation", 8);
        toolbarBox.AddChild(toolbarRow);
        var exitButton = new Button { Text = Loc.T("constructor.exit", "Exit"), TooltipText = Loc.T("constructor.exitTip", "Return to the campaign map.") };
        exitButton.Pressed += () => SelectTab("Campaign Map");
        toolbarRow.AddChild(exitButton);
        _undoButton = new Button { Text = Loc.T("constructor.undo", "Undo"), TooltipText = Loc.T("constructor.undoTip", "Undo the last constructor change (Ctrl+Z).") };
        _undoButton.Pressed += UndoDesignerChange;
        toolbarRow.AddChild(_undoButton);
        _redoButton = new Button { Text = Loc.T("constructor.redo", "Redo"), TooltipText = Loc.T("constructor.redoTip", "Redo the last undone change (Ctrl+Y or Ctrl+Shift+Z).") };
        _redoButton.Pressed += RedoDesignerChange;
        toolbarRow.AddChild(_redoButton);
        var saveButton = new Button { Text = Loc.T("constructor.saveDesign", "Save Design"), TooltipText = Loc.T("constructor.saveDesignTip", "Save the current design to the Designs list (Ctrl+S).") };
        saveButton.Pressed += SaveCurrentDesign;
        toolbarRow.AddChild(saveButton);
        var deleteButton = new Button { Text = Loc.T("constructor.deleteDesign", "Delete Design"), TooltipText = Loc.T("constructor.deleteDesignTip", "Delete the saved design with this name.") };
        deleteButton.Pressed += DeleteCurrentDesign;
        toolbarRow.AddChild(deleteButton);
        var toolbarTitle = Ui.Label(Loc.T("constructor.title", "Ship Constructor"), 15, UiTheme.Accent);
        toolbarTitle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        toolbarTitle.HorizontalAlignment = HorizontalAlignment.Center;
        toolbarRow.AddChild(toolbarTitle);

        // Weight and cost over the view, as the game's designer shows them.
        _designHeader = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            AnchorLeft = 0f, AnchorRight = 1f, OffsetTop = 48f,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        _designHeader.AddThemeFontSizeOverride("font_size", 24);
        _designHeader.AddThemeColorOverride("font_color", Colors.White);
        _designHeader.AddThemeColorOverride("font_outline_color", new Color(0f, 0f, 0f, 0.85f));
        _designHeader.AddThemeConstantOverride("outline_size", 6);
        overlay.AddChild(_designHeader);

        // The shipyard basin is sheltered: low ripples and no whitecaps, as in the original's dock.
        SeaScene.AddTo(vp, 20000f, 900f).SetLook(new SeaScene.Look(Waves: 0.3f));
        _previewCamera = new Camera3D { Position = new Vector3(22, 9, 14), Far = 8000f };
        vp.AddChild(_previewCamera);

        _shipRoot = new Node3D();
        vp.AddChild(_shipRoot);

        // One continuous slider drag is a single undo step: intermediate frames update the design but only DragEnded commits.
        foreach (HSlider slider in new[] { _displacementSlider, _speedSlider, _beltSlider, _rangeSlider, _bulkheadsSlider, _quartersSlider })
        {
            slider.DragStarted += () => _designerDragging = true;
            slider.DragEnded += _ =>
            {
                _designerDragging = false;
                CommitDesignerState();
            };
        }
        ApplyHullLimits();
        if (CliValue("--tonnage") is { } raw && double.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, out double tons))
            _displacementSlider.SetValueNoSignal(tons);
        if (CliValue("--camera") is { } angle && float.TryParse(angle, System.Globalization.CultureInfo.InvariantCulture, out float degrees))
            _cameraAngle = Mathf.DegToRad(degrees);
        _lastDesignerState = CaptureDesignerState();
        UpdateHistoryButtons();
        return frame;
    }

    private int SelectedHullPartIndex
    {
        get
        {
            if (_hullMeshSelector is null || _hullMeshSelector.Selected < 0) return -1;
            return _hullMeshSelector.GetItemMetadata(_hullMeshSelector.Selected).AsInt32();
        }
    }

    private PartSpec? SelectedHull
    {
        get
        {
            int index = SelectedHullPartIndex;
            return index >= 0 && index < _hulls.Count ? _hulls[index] : null;
        }
    }

    private bool IsHullUnlockedNow(PartSpec hull)
    {
        if (_sim is null || _sim.DesignUnlocks is not { HasHullUnlocks: true }) return true;
        var player = _sim.Nations.FirstOrDefault(n => n.IsHuman);
        return player is null || _sim.IsHullUnlocked(player, hull.Name);
    }

    /// <summary>Rebuilds the hull picker with the player's unlocked hulls, preserving the chosen hull by name.</summary>
    private void RebuildHullSelector(string? wanted = null, bool demo = false)
    {
        if (_hullMeshSelector is null) return;
        string target = wanted ?? SelectedHull?.Name ?? "bc_5_britain";
        _hullMeshSelector.Clear();
        _hullMeshSelector.AddItem("(Demo hull without game assets)");
        _hullMeshSelector.SetItemMetadata(0, -1);
        int chosen = 0, fallback = 0;
        bool any = false;
        for (int i = 0; i < _hulls.Count; i++)
        {
            var hull = _hulls[i];
            if (_hulls.Count > 0 && !demo && !IsHullUnlockedNow(hull)) continue;
            _hullMeshSelector.AddItem($"{hull.Params.ShipType.ToUpperInvariant()}  {hull.DisplayName}  [{hull.Name}]");
            int item = _hullMeshSelector.ItemCount - 1;
            _hullMeshSelector.SetItemMetadata(item, i);
            if (!any) { fallback = item; any = true; }
            if (hull.Name.Equals(target, StringComparison.OrdinalIgnoreCase)) chosen = item;
        }
        bool wantedCli = wanted is not null && !wanted.Equals("bc_5_britain", StringComparison.OrdinalIgnoreCase);
        if (chosen == 0 && any && !demo) chosen = fallback;
        if (wantedCli && !any) GD.PushWarning($"Hull '{target}' is locked or not in the catalog.");
        _hullMeshSelector.Selected = demo || !any ? 0 : chosen;
    }

    private void SelectHullPartIndex(int hullIndex)
    {
        if (_hullMeshSelector is null) return;
        for (int i = 0; i < _hullMeshSelector.ItemCount; i++)
        {
            if (_hullMeshSelector.GetItemMetadata(i).AsInt32() == hullIndex)
            {
                _hullMeshSelector.Selected = i;
                return;
            }
        }
        _hullMeshSelector.Selected = 0;
    }

    private static string? CliValue(string name)
    {
        string[] args = OS.GetCmdlineUserArgs();
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private void OnHullSelected()
    {
        _customParts.Clear();
        _beamPercent = 0f;
        _draughtPercent = 0f;
        ApplyHullLimits();
        Rebuild3DShipPreview();
        SuggestDesign();
        RefreshArmourAndPartsPanel();
        RefreshDesignerStats();
        CommitDesignerState();
    }

    private DesignerState CaptureDesignerState() => new(
        SelectedHullPartIndex,
        (float)_displacementSlider.Value,
        (float)_speedSlider.Value,
        (float)_beltSlider.Value,
        (int)_rangeSlider.Value,
        (int)_bulkheadsSlider.Value,
        (int)_quartersSlider.Value,
        _fittingsToggle.ButtonPressed,
        _selectedComponentTypeIndex,
        ComponentsStateString(), PartsStateString(), ArmorStateString(), _beamPercent, _draughtPercent);

    private bool _designerDragging;

    private void CommitDesignerState()
    {
        if (_displacementSlider is null || _designerDragging) return;
        var state = CaptureDesignerState();
        if (state == _lastDesignerState) return;
        _undoStack.Add(_lastDesignerState);
        if (_undoStack.Count > 40) _undoStack.RemoveAt(0);
        _redoStack.Clear();
        _lastDesignerState = state;
        UpdateHistoryButtons();
    }

    private void ApplyDesignerState(DesignerState state)
    {
        bool hullChanged = SelectedHullPartIndex != state.HullIndex;
        if (hullChanged)
        {
            SelectHullPartIndex(state.HullIndex);
            ApplyHullLimits();
        }
        _displacementSlider.SetValueNoSignal(state.Displacement);
        _speedSlider.SetValueNoSignal(state.Speed);
        _beltSlider.SetValueNoSignal(state.Belt);
        _rangeSlider.SetValueNoSignal(state.Range);
        _bulkheadsSlider.SetValueNoSignal(state.Bulkheads);
        _quartersSlider.SetValueNoSignal(state.Quarters);
        _fittingsToggle.SetPressedNoSignal(state.Fittings);
        _selectedComponentTypeIndex = state.ComponentType;
        _selectedComponents.Clear();
        foreach (string component in state.Components.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            _selectedComponents.Add(component);
        RestorePartsStateString(state.Parts);
        RestoreArmorStateString(state.Armor);
        _beamPercent = state.Beam;
        _draughtPercent = state.Draught;
        _beamSlider?.SetValueNoSignal(Math.Clamp(_beamPercent, (float)(_beamSlider?.MinValue ?? -20), (float)(_beamSlider?.MaxValue ?? 20)));
        _draughtSlider?.SetValueNoSignal(Math.Clamp(_draughtPercent, (float)(_draughtSlider?.MinValue ?? -20), (float)(_draughtSlider?.MaxValue ?? 20)));
        RefreshArmourAndPartsPanel();
        Rebuild3DShipPreview();
        RefreshComponentsPanel();
        RefreshDesignerStats();
        _lastDesignerState = CaptureDesignerState();
        UpdateHistoryButtons();
    }

    private void UndoDesignerChange()
    {
        if (_undoStack.Count == 0) return;
        _redoStack.Add(CaptureDesignerState());
        var state = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        ApplyDesignerState(state);
    }

    private void RedoDesignerChange()
    {
        if (_redoStack.Count == 0) return;
        _undoStack.Add(CaptureDesignerState());
        var state = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        ApplyDesignerState(state);
    }

    private void UpdateHistoryButtons()
    {
        if (_undoButton is not null) _undoButton.Disabled = _undoStack.Count == 0;
        if (_redoButton is not null) _redoButton.Disabled = _redoStack.Count == 0;
    }

    public override void _UnhandledKeyInput(InputEvent input)
    {
        if (_tabs is null || input is not InputEventKey { Pressed: true, Echo: false } key) return;
        int current = _tabs.GetCurrentTab();
        if (current < 0 || _tabs.GetChild(current).Name != "3D Ship Constructor") return;
        if (!(key.CtrlPressed || key.MetaPressed)) return;
        bool handled = true;
        if (key.Keycode == GameSettings.Current.KeyFor("ConstructorUndo") && key.ShiftPressed) RedoDesignerChange();
        else if (key.Keycode == GameSettings.Current.KeyFor("ConstructorUndo")) UndoDesignerChange();
        else if (key.Keycode == GameSettings.Current.KeyFor("ConstructorRedo")) RedoDesignerChange();
        else if (key.Keycode == GameSettings.Current.KeyFor("ConstructorSave")) SaveCurrentDesign();
        else handled = false;
        if (handled) GetViewport().SetInputAsHandled();
    }

    private DesignTech TechFor(PartSpec hull)
    {
        if (_gameData is null) return new DesignTech();
        var player = _sim?.Nations.FirstOrDefault(n => n.IsHuman);
        if (player is not null && _selectedComponents.Count > 0 && player.Technologies.Count > 0)
        {
            var tech = DesignUnlocks.TechForNation(_gameData, player, _selectedComponents);
            if (tech.Effects.Count > 0 || tech.Maxima.Count > 0) return tech;
        }
        return DesignTech.ForYear(_gameData, OutfittedDesign.YearOf(hull));
    }

    /// <summary>Sets the sliders to a speed and armour that the new hull can carry.</summary>
    private void SuggestDesign()
    {
        if (_ship is null) return;
        var design = OutfittedDesign.Fit(_ship, (float)_displacementSlider.Value, OutfittedDesign.DefaultSpeed(_ship.Hull, _shipCatalog),
            TechFor(_ship.Hull), _shipCatalog, _sim.Params, WithCharacteristics);
        _speedSlider.SetValueNoSignal(design.DesignSpeedKnots);
        _beltSlider.SetValueNoSignal(design.Armor.BeltInches);
        _armorScheme = design.Armor;
        SyncArmourSlidersFromScheme();
    }

    private void ApplyHullLimits()
    {
        if (SelectedHull is not { } hull || hull.TonnageMax <= hull.TonnageMin) return;
        // Widen first: setting a minimum above the current maximum would be clamped.
        _displacementSlider.MinValue = 0;
        _displacementSlider.MaxValue = hull.TonnageMax;
        _displacementSlider.MinValue = hull.TonnageMin;
        _displacementSlider.Step = hull.TonnageMax > 5000f ? 50 : 5;
        _displacementSlider.SetValueNoSignal((hull.TonnageMin + hull.TonnageMax) * 0.5);
    }

    private void Rebuild3DShipPreview()
    {
        foreach (Node child in _shipRoot.GetChildren())
        {
            child.QueueFree();
        }
        _ship = null;

        if (SelectedHull is { } hull && _outfitter is not null && _shipRenderer is not null)
        {
            try
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                _ship = _outfitter.Outfit(hull, (float)_displacementSlider.Value);
                if (_ship is null) throw new InvalidDataException($"Prefab '{hull.Model}' has no hull sections.");
                _ship = ApplyCustomPartsToOutfit(_ship);
                var shown = _fittingsToggle.ButtonPressed ? _ship : _ship with { Fittings = Array.Empty<ShipFitting>() };
                var built = _shipRenderer.Build(shown, out _);
                _shipRoot.AddChild(built);
                _designSections.ShowDesign(ShipProfile.Measure(built));
                var size = _ship.HullModel.Size;
                int guns = _ship.Fittings.Count(f => f.Role == FittingRole.MainGun);
                _hullInfoLabel.Text = $"{size.Z:F0} m x {size.X:F0} m, {ShipModelBuilder.MiddleSectionCount(hull, _ship.Tonnage)} midsections, " +
                    $"{guns} main turrets, {_ship.Fittings.Count - guns} other parts";
                GD.Print($"[OpenUAD] {hull.Name}: {_hullInfoLabel.Text} ({watch.ElapsedMilliseconds} ms)");
                _shipRoot.AddChild(Dockyard.Build(size.Z, size.X));
                _cameraRadius = size.Z * 0.5f;
                _cameraHeight = size.Z * 0.3f;
                _cameraTarget = new Vector3(0f, _ship.HullModel.Max.Y * 0.35f, (_ship.HullModel.Min.Z + _ship.HullModel.Max.Z) * 0.5f);
                return;
            }
            catch (Exception ex)
            {
                _ship = null;
                GD.PushError($"Cannot build hull '{hull.Name}': {ex.Message}");
            }
        }

        // Without game assets: a procedural hull and fittings.
        _hullInfoLabel.Text = "Procedural stand-in (no game assets loaded)";
        _shipRoot.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(3.4f, 1.8f, 18.0f) },
            Position = new Vector3(0, 0.6f, 0),
            MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.45f, 0.48f, 0.52f) },
        });
        if (_fittingsToggle.ButtonPressed)
            DeckPreview.Add(_shipRoot, 18, 3.4f, _ => 1.5f, new Dictionary<DeckComponentKind, DeckMesh>(), allowNaturalScale: false);
        _cameraRadius = 14;
        _cameraHeight = 5;
        _cameraTarget = new Vector3(0, 1.6f, 0);
    }

    private void OnNextTurnPressed()
    {
        if (!_sim.IsAtTurnBoundary) return;
        RefreshTurnProgress(_sim.BeginInteractiveTurn());
    }

    private void RefreshAllViews(TurnSummary? lastSnap = null)
    {
        var dt = _sim.CurrentDate;
        _dateLabel.Text = $"{dt:MMMM yyyy}";
        _dateLabel.TooltipText = $"Turn {_sim.CurrentTurn} · {_sim.FormatDuration()}";

        var human = _sim.Nations.FirstOrDefault(n => n.IsHuman);
        _cashLabel.Text = Loc.T("shell.cashUnknown", "Cash: --");
        _cashLabel.TooltipText = "";
        if (human is not null)
        {
            var bd = EconomyEngine.ComputeMonthlyBreakdown(human, _sim.Params);
            _cashLabel.Text = $"{human.DisplayName} · ${human.Cash:N0}";
            _cashLabel.TooltipText = $"{human.DisplayName} Cash: ${human.Cash:N0} (Net: {bd.NetMonthlyIncome:+#,##0;-#,##0;0}/mo)";
        }

        RebuildOverview(lastSnap);
        RebuildFinances();
        RebuildResearch();
        RefreshHullSelectorIfUnlockedChanged();
        RefreshArmourAndPartsPanel();

        RefreshDesignerStats();
        RefreshComponentsPanel();
        RefreshFleetView();
        RefreshSubmarinesView();
        RefreshTaskForceView();
        RefreshBlockadeView();
        AnnouncePendingEvent();
    }

    private Guid? _announcedEventId;

    private void AnnouncePendingEvent()
    {
        var pending = _sim.PendingPlayerEvent;
        if (pending is null) { _announcedEventId = null; return; }
        if (_announcedEventId == pending.Id) return;
        _announcedEventId = pending.Id;
        AppendMapLog($"{_sim.CurrentDate:MMMM yyyy} - Event: {pending.Title}. Open Campaign Overview to answer.");
    }

    private void RefreshHullSelectorIfUnlockedChanged()
    {
        if (_hullMeshSelector is null) return;
        var human = _sim.Nations.FirstOrDefault(n => n.IsHuman);
        string signature = human is null ? "" : $"{human.Id}:{human.Technologies.Count(t => t.IsResearched)}";
        if (signature.Length == 0 || signature == _hullSelectorSignature) return;
        bool first = _hullSelectorSignature.Length == 0;
        _hullSelectorSignature = signature;
        if (first) return;
        string? previous = SelectedHull?.Name;
        RebuildHullSelector(previous);
        if (SelectedHull is not null) OnHullSelected();
    }

    private string NationName(string id) => _sim.Nation(id)?.DisplayName ?? _sim.MinorNationById(id)?.DisplayName ?? id;

    private static string OverviewRoleName(int role) => role switch
    {
        1 => Loc.T("overview.role.seaControl", "Sea Control"),
        2 => Loc.T("overview.role.limited", "Limited"),
        3 => Loc.T("overview.role.invade", "Invade"),
        4 => Loc.T("overview.role.protect", "Protect"),
        5 => Loc.T("overview.role.defend", "Defend"),
        _ => Loc.T("overview.role.inBeing", "In Being"),
    };

    private void RebuildOverview(TurnSummary? lastSnap)
    {
        if (_rebuildingOverview) return;
        _rebuildingOverview = true;
        try
        {
            Ui.ClearChildren(_overviewList);
            var list = _overviewList;
            var human = _sim.Nations.FirstOrDefault(n => n.IsHuman);

            if (human is not null)
            {
                var bd = EconomyEngine.ComputeMonthlyBreakdown(human, _sim.Params);
                var (panel, content) = Ui.Panel(Loc.T("overview.yourNation", "Your Nation"));
                content.AddChild(Ui.KeyValueRow(Loc.T("overview.cash", "Cash"), $"${Ui.Money(human.Cash)}"));
                content.AddChild(Ui.KeyValueRow(Loc.T("overview.netIncome", "Net income"), $"{Ui.Signed(bd.NetMonthlyIncome)}/mo"));
                content.AddChild(Ui.KeyValueRow(Loc.T("overview.reputation", "Reputation"), $"{human.Reputation:F1}"));
                content.AddChild(Ui.KeyValueRow(Loc.T("overview.government", "Government"), GovernmentName(human.Government)));
                content.AddChild(Ui.KeyValueRow(Loc.T("overview.governingParty", "Governing party"), PartyName(human.MainParty)));
                content.AddChild(Ui.KeyValueRow(Loc.T("overview.unrest", "Unrest"), $"{human.Unrest:F1}"));
                content.AddChild(Ui.KeyValueRow(Loc.T("overview.techBudget", "Tech budget"), $"{human.TechBudgetPercent:F0}%"));
                content.AddChild(Ui.KeyValueRow(Loc.T("overview.intelBudget", "Intel budget"), $"{human.IntelBudgetPercent:F0}%"));
                content.AddChild(Ui.KeyValueRow(Loc.T("overview.trainingBudget", "Training budget"), $"{human.TrainingBudgetPercent:F0}%"));
                content.AddChild(Ui.KeyValueRow(Loc.T("overview.transportCapacity", "Transport capacity"), $"{human.TransportCapacity:F0}%"));
                content.AddChild(Ui.KeyValueRow(Loc.T("overview.transportsLost", "Transports lost"),
                    Loc.Format("overview.transportsLostValue", "{0} ({1} convoy loss event{2})",
                        human.TransportsLost, human.ConvoyLossEvents, human.ConvoyLossEvents == 1 ? "" : "s")));
                content.AddChild(Ui.KeyValueRow(Loc.T("overview.shipyard", "Shipyard"), $"{_sim.ShipyardSize(human):N0} t"));
                if (human.PartyShares.Length == PartyNames.Length)
                    content.AddChild(Ui.Label(Loc.Format("overview.parties", "Parties: {0}",
                        string.Join(", ", PartyNames.Select((name, i) => $"{name} {human.PartyShares[i]:P0}"))),
                        12, UiTheme.TextSecondary));
                list.AddChild(panel);
            }

            BuildPoliticsSection(list);

            if (lastSnap is not null && lastSnap.PeaceTriggers.Count > 0)
                list.AddChild(Ui.Label(Loc.Format("overview.peaceEligible", "Peace eligibility triggered: {0}",
                    string.Join(", ", lastSnap.PeaceTriggers)), 0, UiTheme.Danger));

            list.AddChild(Ui.SectionHeader(Loc.T("overview.nations", "Nations")));
            var nations = new SimpleTable(Loc.T("overview.col.nation", "Nation"),
                Loc.T("overview.col.admiral", "Admiral"), Loc.T("overview.col.cash", "Cash"),
                Loc.T("overview.col.budgetMo", "Budget/mo"), Loc.T("overview.col.expensesMo", "Expenses/mo"),
                Loc.T("overview.col.unrest", "Unrest"), Loc.T("overview.col.reputation", "Reputation"));
            foreach (var n in _sim.Nations.OrderBy(n => n.IsHuman ? 0 : 1).ThenBy(n => n.DisplayName, StringComparer.Ordinal))
            {
                var bd = EconomyEngine.ComputeMonthlyBreakdown(n, _sim.Params);
                nations.AddRow(n.DisplayName + (n.IsDisabled ? Loc.T("overview.dissolvedSuffix", " (dissolved)") : ""),
                    n.IsHuman ? "-" : n.AdmiralName,
                    $"${Ui.Money(n.Cash)}", $"${Ui.Money(bd.MonthlyBudget)}",
                    $"${Ui.Money(bd.TotalExpenses)}", $"{n.Unrest:F1}", $"{n.Reputation:F1}");
            }
            list.AddChild(nations);

            var minorPowers = _sim.MinorNations.Where(m => !m.IsDissolved).OrderByDescending(m => m.ProvinceIncome)
                .ThenBy(m => m.DisplayName, StringComparer.Ordinal).Take(18).ToList();
            if (minorPowers.Count > 0)
            {
                list.AddChild(Ui.SectionHeader(Loc.T("overview.minorPowers", "Minor powers")));
                var minors = new SimpleTable(Loc.T("overview.col.nation", "Nation"),
                    Loc.T("overview.col.incomeYr", "Income/yr"), Loc.T("overview.col.provinces", "Provinces"),
                    Loc.T("overview.col.research", "Research"), Loc.T("overview.col.ships", "Ships"),
                    Loc.T("overview.col.fleet", "Fleet"), Loc.T("overview.col.ally", "Ally"),
                    Loc.T("overview.col.diplomacy", "Diplomacy"));
                foreach (var minor in minorPowers)
                {
                    var alliance = _sim.MinorAlliances.FirstOrDefault(a => a.Minor == minor.Id);
                    string ally = alliance is null ? "-" : NationName(alliance.Major) +
                        (alliance.Major == human?.Id ? Loc.T("overview.you", " (you)") : "");
                    string diplomacy = minor.WarTargetId is { Length: > 0 } war
                        ? Loc.Format("overview.minorWar", "War vs {0} ({1} mo)", NationName(war),
                            Math.Max(0, _sim.CurrentTurn - minor.WarStartTurn))
                        : minor.RivalId is { Length: > 0 } rival
                            ? Loc.Format("overview.minorRival", "Rival {0} ({1})", NationName(rival), $"{minor.Tension:F0}")
                            : "-";
                    var pactPartners = _sim.MinorPactPartners(minor.Id);
                    if (pactPartners.Count > 0)
                        diplomacy += "; " + Loc.Format("overview.minorPacts", "Pacts: {0}",
                            string.Join(", ", pactPartners.Select(NationName)));
                    var napPartners = _sim.MinorNonAggressionPartners(minor.Id);
                    if (napPartners.Count > 0)
                        diplomacy += "; " + Loc.Format("overview.minorNap", "NAP: {0}",
                            string.Join(", ", napPartners.Select(NationName)));
                    var tradePartners = _sim.MinorTradePartners(minor.Id);
                    if (tradePartners.Count > 0)
                        diplomacy += "; " + Loc.Format("overview.minorTrade", "Trade: {0}",
                            string.Join(", ", tradePartners.Select(NationName)));
                    if (minor.BattlesFought > 0)
                        diplomacy += "; " + Loc.Format("overview.minorBattles", "{0} battle(s), {1} ship(s) lost",
                            minor.BattlesFought, minor.ShipsLost);
                    minors.AddRow(minor.DisplayName, $"${Ui.Money(minor.ProvinceIncome)}", minor.ProvinceCount.ToString(),
                        Loc.Format("overview.researchLevel", "Lv {0} ({1})", minor.ResearchLevel,
                            $"{minor.ResearchProgress:P0}"), minor.Ships.ToString(),
                        $"{minor.FleetPower:N0}", ally, diplomacy);
                }
                list.AddChild(minors);
                int dissolved = _sim.MinorNations.Count(m => m.IsDissolved);
                if (dissolved > 0)
                    list.AddChild(Ui.Label(Loc.Format("overview.dissolved", "{0} medium/minor nation(s) dissolved.",
                        dissolved), 12, UiTheme.TextSecondary));
            }

            list.AddChild(Ui.SectionHeader(Loc.T("overview.diplomacy", "Diplomacy")));
            var relations = new SimpleTable(Loc.T("overview.col.nationA", "Nation A"),
                Loc.T("overview.col.nationB", "Nation B"), Loc.T("overview.col.tension", "Tension"),
                Loc.T("overview.col.status", "Status"));
            foreach (var r in _sim.Relations.Where(r => r.AtWar)
                .OrderBy(r => r.NationA, StringComparer.Ordinal).ThenBy(r => r.NationB, StringComparer.Ordinal))
                relations.AddRow(UiTheme.Danger, NationName(r.NationA), NationName(r.NationB), $"{r.Tension:F1}",
                    Loc.Format("overview.warStatus", "War - {0} mo", r.WarMonths));
            if (human is not null)
            {
                foreach (var r in _sim.Relations
                    .Where(r => !r.AtWar && (r.NationA == human.Id || r.NationB == human.Id))
                    .OrderByDescending(r => r.IsAlliance).ThenByDescending(r => r.Tension))
                    relations.AddRow(NationName(r.NationA), NationName(r.NationB), $"{r.Tension:F1}",
                        r.IsAlliance ? Loc.T("overview.alliance", "Alliance") : Loc.T("overview.peace", "Peace"));
            }
            list.AddChild(relations);

            // Active invasions, revolts and land battles.
            if (_sim.ConquestEvents.Any(c => c.Active) || _sim.ProvinceBattles.Any(b => b.Active))
            {
                list.AddChild(Ui.SectionHeader(Loc.T("overview.activeOperations", "Active operations")));
                foreach (var c in _sim.ConquestEvents.Where(c => c.Active))
                    list.AddChild(Ui.Label(Loc.Format("overview.operationLine",
                        "{0}: {1} vs {2} over {3} - {4}/{5} months",
                        c.IsRebellion ? Loc.T("overview.rebellion", "Rebellion")
                            : Loc.T("overview.navalInvasion", "Naval invasion"),
                        NationName(c.AttackerId), NationName(c.DefenderId), c.ProvinceId,
                        c.DurationCurrent, c.DurationTotal), 13, UiTheme.TextPrimary));
                foreach (var b in _sim.ProvinceBattles.Where(b => b.Active))
                    list.AddChild(Ui.Label(Loc.Format("overview.landBattleLine",
                        "{0}: {1} vs {2} over {3} - advance {4}%, supply {5}, entrenchment {6}, losses {7}/{8}",
                        b.IsRebellion ? Loc.T("overview.rebellion", "Rebellion")
                            : Loc.T("overview.landBattle", "Land battle"),
                        NationName(b.AttackerId), NationName(b.DefenderId), b.ProvinceId,
                        $"{b.AttackerAdvance:F0}", $"{b.AttackerSupply:P0}", $"{b.DefenderEntrenchment:P0}",
                        b.AttackerLosses, b.DefenderLosses), 13, UiTheme.Danger));
            }
            var minorBattles = _sim.MinorBattles.OrderByDescending(b => b.StartedTurn).Take(6).ToList();
            if (minorBattles.Count > 0)
            {
                list.AddChild(Ui.SectionHeader(Loc.T("overview.minorBattles", "Minor battles")));
                var latestBattle = minorBattles[0];
                string latestLocation = _sim.FleetTheatre?.Map.FindPlace(latestBattle.LocationId)?.Name ?? latestBattle.LocationId;
                list.AddChild(new MinorBattlePlot(latestBattle, NationName(latestBattle.AttackerId),
                    NationName(latestBattle.DefenderId), latestLocation) { SizeFlagsHorizontal = SizeFlags.ExpandFill });
                foreach (var battle in minorBattles.Skip(1))
                    list.AddChild(Ui.Label(Loc.Format("minorBattle.recentRow",
                        "Turn {0}: {1} vs {2} at {3} - {4}, losses {5}/{6}", battle.StartedTurn,
                        NationName(battle.AttackerId), NationName(battle.DefenderId), battle.LocationId,
                        MinorBattlePlotGeometry.LocalizedOutcome(battle.Result), battle.AttackerLosses,
                        battle.DefenderLosses), 11, UiTheme.TextSecondary));
            }
            var aiFronts = _sim.Nations.Where(n => !n.IsHuman && n.IsMajorPower && !n.IsDisabled)
                .SelectMany(n => _sim.AiFrontPlans(n).Select(p => (Nation: n, Plan: p)))
                .OrderByDescending(x => x.Plan.IsInvasion).ThenByDescending(x => x.Plan.Deficit)
                .ThenBy(x => x.Nation.DisplayName, StringComparer.Ordinal).Take(12).ToList();
            if (aiFronts.Count > 0)
            {
                list.AddChild(Ui.SectionHeader(Loc.T("overview.aiFronts", "AI sea-control fronts")));
                var fronts = new SimpleTable(Loc.T("overview.col.nation", "Nation"),
                    Loc.T("overview.col.area", "Area"), Loc.T("overview.col.enemy", "Enemy"),
                    Loc.T("overview.col.neededT", "Needed t"), Loc.T("overview.col.assignedT", "Assigned t"),
                    Loc.T("overview.col.role", "Role"), Loc.T("overview.col.deployment", "Deployment"));
                foreach (var (n, plan) in aiFronts)
                    fronts.AddRow(n.DisplayName, plan.AreaName,
                        plan.EnemyId is null ? "-" : NationName(plan.EnemyId),
                        $"{plan.NeededTonnage:N0}", $"{plan.AssignedTonnage:N0}",
                        OverviewRoleName(plan.RoleIndex),
                        plan.IsHomePatrol ? Loc.T("overview.deploy.homePatrol", "Home patrol")
                            : plan.IsSecondary ? Loc.Format("overview.deploy.secondary", "Secondary - {0} mo route",
                                $"{plan.DistanceMonths:0.0}")
                            : Loc.Format("overview.deploy.route", "{0} mo route", $"{plan.DistanceMonths:0.0}"));
                list.AddChild(fronts);
            }
        }
        finally
        {
            _rebuildingOverview = false;
        }
    }

    private void RebuildFinances()
    {
        Ui.ClearChildren(_financesList);
        var list = _financesList;
        var human = _sim.Nations.FirstOrDefault(n => n.IsHuman);
        if (human is null)
        {
            list.AddChild(Ui.Label(Loc.T("overview.noPlayer", "No player nation.")));
            return;
        }
        bool canChange = _sim.IsAtTurnBoundary;

        list.AddChild(Ui.SectionHeader(Loc.T("overview.finances", "Finances")));
        var (controls, controlBox) = Ui.Panel(Loc.T("overview.budgetsShipyard", "Budgets and shipyard"));
        _financeControls = controlBox;

        float techMax = Math.Max(1f, _sim.Params.GetFloat("tech_budget_max", 100f));
        controlBox.AddChild(Ui.Label(Loc.T("overview.techBudget", "Technology budget"), 13, UiTheme.TextSecondary));
        controlBox.AddChild(MakeBudgetSlider(0f, techMax, 1f, human.TechBudgetPercent, v =>
        {
            _sim.SetTechBudget(human, v);
        }, () => $"{human.TechBudgetPercent:F0}% of the monthly budget to research"));

        controlBox.AddChild(Ui.Label(Loc.T("overview.crewBudget", "Crew training budget"), 13, UiTheme.TextSecondary));
        controlBox.AddChild(MakeBudgetSlider(0f, 100f, 5f, human.TrainingBudgetPercent, v =>
        {
            _sim.SetTrainingBudget(human, v / 100f);
        }, () => $"{human.TrainingBudgetPercent:F0}% - trains crews in service faster"));

        controlBox.AddChild(Ui.Label(Loc.T("overview.transportInvestment", "Transport capacity investment"), 13, UiTheme.TextSecondary));
        controlBox.AddChild(MakeBudgetSlider(-100f, 100f, 10f, human.TransportCapacityBudget * 100f, v =>
        {
            _sim.SetTransportBudget(human, v / 100f);
        }, () => $"{human.TransportCapacityBudget * 100f:+0;-0;0}% - capacity {human.TransportCapacity:F0}% " +
                $"(${Ui.Money(EconomyEngine.ComputeMonthlyBreakdown(human, _sim.Params).TransportExpense)}/mo)"));

        foreach (var slider in controlBox.FindChildren("*", "HSlider", true, false).OfType<HSlider>())
            slider.Editable = canChange;

        // Shipyard development, as in the original's finances window.
        controlBox.AddChild(new HSeparator());
        controlBox.AddChild(Ui.Label(Loc.T("overview.shipyard", "Shipyard"), 14, UiTheme.TextPrimary));
        float yearFraction = Math.Clamp((_sim.StartYear + _sim.CurrentTurn / 12f - 1890f) / 50f, 0f, 1f);
        float yearMultiplier = 1f + (_sim.Params.GetFloat("shipyard_build_amount_max_modifier", 8f) - 1f) * yearFraction;
        var (minAmount, maxAmount, minMonths, maxMonths) = _sim.ShipyardDevelopmentLimits(yearMultiplier);
        int monthsLeft = _sim.ShipyardExpansionMonthsLeft(human);
        int totalMonths = _sim.ShipyardExpansionTotalMonths(human);
        float expansionAmount = _sim.ShipyardExpansionAmount(human);
        controlBox.AddChild(Ui.Label($"Size {_sim.ShipyardSize(human):N0} t", 13, UiTheme.TextSecondary));
        _shipyardAmountPicker = null;
        _shipyardMonthsPicker = null;
        _shipyardStartButton = null;
        _shipyardCancelButton = null;
        _shipyardPreview = null;
        if (monthsLeft > 0 && totalMonths > 0)
        {
            controlBox.AddChild(Ui.Label($"Developing +{expansionAmount:N0} t - {monthsLeft} of {totalMonths} months left " +
                $"(${Ui.Money(_sim.ShipyardDevelopmentCostPerMonth(human, expansionAmount, totalMonths))}/mo)", 13, UiTheme.TextPrimary));
            _shipyardCancelButton = new Button { Text = Loc.T("overview.cancelDevelopment", "Cancel development"), Disabled = !canChange };
            _shipyardCancelButton.Pressed += () =>
            {
                if (_sim.CancelShipyardDevelopment(human, out float retained))
                {
                    AppendMapLog($"{_sim.CurrentDate:MMMM yyyy} - Shipyard development cancelled; {retained:N0} t retained.");
                    RefreshAllViews();
                }
            };
            controlBox.AddChild(_shipyardCancelButton);
        }
        else
        {
            var grid = new GridContainer { Columns = 2 };
            grid.AddThemeConstantOverride("h_separation", 8);
            grid.AddThemeConstantOverride("v_separation", 4);
            _shipyardAmountPicker = new OptionButton { FitToLongestItem = false, ClipText = true, Disabled = !canChange };
            for (int i = 0; i < 5; i++)
            {
                float amount = MathF.Round((minAmount + (maxAmount - minAmount) * i / 4f) / 50f) * 50f;
                if (amount <= 0f) amount = minAmount;
                _shipyardAmountPicker.AddItem($"{amount:N0} t");
                _shipyardAmountPicker.SetItemMetadata(i, amount);
            }
            grid.AddChild(new Label { Text = Loc.T("overview.amount", "Amount") });
            grid.AddChild(_shipyardAmountPicker);
            _shipyardMonthsPicker = new OptionButton { FitToLongestItem = false, ClipText = true, Disabled = !canChange };
            int lo = (int)MathF.Ceiling(minMonths), hi = (int)MathF.Floor(maxMonths);
            for (int m = lo; m <= hi; m += Math.Max(1, (hi - lo) / 3))
            {
                _shipyardMonthsPicker.AddItem($"{m} months");
                _shipyardMonthsPicker.SetItemMetadata(_shipyardMonthsPicker.ItemCount - 1, m);
            }
            if (hi >= lo && _shipyardMonthsPicker.ItemCount == 0)
            {
                _shipyardMonthsPicker.AddItem($"{lo} months");
                _shipyardMonthsPicker.SetItemMetadata(0, lo);
            }
            grid.AddChild(new Label { Text = Loc.T("overview.time", "Time") });
            grid.AddChild(_shipyardMonthsPicker);
            controlBox.AddChild(grid);
            _shipyardPreview = Ui.Label("", 12, UiTheme.TextSecondary);
            controlBox.AddChild(_shipyardPreview);
            void UpdateShipyardPreview()
            {
                if (_shipyardPreview is null || _shipyardAmountPicker is null || _shipyardMonthsPicker is null) return;
                float amount = (float)_shipyardAmountPicker.GetItemMetadata(_shipyardAmountPicker.Selected).AsDouble();
                int months = _shipyardMonthsPicker.GetItemMetadata(_shipyardMonthsPicker.Selected).AsInt32();
                float monthly = _sim.ShipyardDevelopmentCostPerMonth(human, amount, months);
                _shipyardPreview.Text = $"+{amount:N0} t over {months} months - ${Ui.Money(monthly)}/mo (${Ui.Money(monthly * months)} total)";
            }
            _shipyardAmountPicker.ItemSelected += _ => UpdateShipyardPreview();
            _shipyardMonthsPicker.ItemSelected += _ => UpdateShipyardPreview();
            UpdateShipyardPreview();
            _shipyardStartButton = new Button { Text = Loc.T("overview.buildShipyard", "Build shipyard"), Disabled = !canChange };
            _shipyardStartButton.Pressed += () =>
            {
                if (_shipyardAmountPicker is null || _shipyardMonthsPicker is null) return;
                float amount = (float)_shipyardAmountPicker.GetItemMetadata(_shipyardAmountPicker.Selected).AsDouble();
                int months = _shipyardMonthsPicker.GetItemMetadata(_shipyardMonthsPicker.Selected).AsInt32();
                if (_sim.TryStartShipyardDevelopment(human, amount, months, out string? problem))
                {
                    AppendMapLog($"{_sim.CurrentDate:MMMM yyyy} - Shipyard development started: +{amount:N0} t in {months} months.");
                    RefreshAllViews();
                }
                else if (_financeStatus is not null) _financeStatus.Text = problem ?? "Cannot start shipyard development.";
            };
            controlBox.AddChild(_shipyardStartButton);
        }
        _financeStatus = Ui.Label(_sim.CanStartShipyardDevelopment(human, out string? problemText) ? "" : problemText ?? "", 12, UiTheme.Danger);
        controlBox.AddChild(_financeStatus);
        list.AddChild(controls);

        var (panel, content) = Ui.Panel(Loc.T("overview.monthlyBreakdown", "Monthly breakdown"));
        _financeBreakdown = content;
        list.AddChild(panel);
        FillFinanceBreakdown(human);
    }

    private VBoxContainer MakeBudgetSlider(float min, float max, float step, float value, Action<float> apply, Func<string> display)
    {
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 2);
        var label = Ui.Label(display(), 12, UiTheme.TextSecondary);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        var slider = new HSlider { MinValue = min, MaxValue = max, Step = step, Value = value, FocusMode = FocusModeEnum.None };
        slider.SetValueNoSignal(value);
        slider.ValueChanged += v =>
        {
            apply((float)v);
            label.Text = display();
            if (_sim.Nations.FirstOrDefault(n => n.IsHuman) is { } human)
            {
                FillFinanceBreakdown(human);
                _cashLabel.Text = $"{human.DisplayName} - ${human.Cash:N0}";
            }
        };
        box.AddChild(label);
        box.AddChild(slider);
        return box;
    }

    private void FillFinanceBreakdown(NationState human)
    {
        if (_financeBreakdown is null) return;
        var content = _financeBreakdown;
        Ui.ClearChildren(content);
        var bd = EconomyEngine.ComputeMonthlyBreakdown(human, _sim.Params);
        content.AddChild(Ui.KeyValueRow("Monthly budget", $"${Ui.Money(bd.MonthlyBudget)}"));
        content.AddChild(Ui.KeyValueRow("Net income", $"{Ui.Signed(bd.NetMonthlyIncome)}/mo"));
        content.AddChild(new HSeparator());
        content.AddChild(Ui.KeyValueRow("Technology", $"${Ui.Money(bd.TechExpense)}"));
        content.AddChild(Ui.KeyValueRow("Intelligence", $"${Ui.Money(bd.IntelExpense)}"));
        content.AddChild(Ui.KeyValueRow("Crew training", $"${Ui.Money(bd.TrainingExpense)}"));
        content.AddChild(Ui.KeyValueRow("Shipyard", $"${Ui.Money(bd.ShipyardExpense)}"));
        content.AddChild(Ui.KeyValueRow("Transport", $"${Ui.Money(bd.TransportExpense)}"));
        content.AddChild(Ui.KeyValueRow("Ship maintenance", $"${Ui.Money(bd.ShipMaintenanceExpense)}"));
        content.AddChild(Ui.KeyValueRow("Ship building", $"${Ui.Money(bd.ShipBuildingExpense)}"));
        content.AddChild(Ui.KeyValueRow("Ship repair", $"${Ui.Money(bd.ShipRepairExpense)}"));
        content.AddChild(Ui.KeyValueRow("Commissioning", $"${Ui.Money(bd.ShipCommissioningExpense)}"));
        content.AddChild(Ui.KeyValueRow("Refitting", $"${Ui.Money(bd.ShipRefitExpense)}"));
        content.AddChild(Ui.KeyValueRow("Ammunition", $"${Ui.Money(bd.AmmunitionExpense)}"));
        content.AddChild(Ui.KeyValueRow("Fuel", $"${Ui.Money(bd.FuelExpense)}"));
        content.AddChild(new HSeparator());
        content.AddChild(Ui.KeyValueRow("Total expenses", $"${Ui.Money(bd.TotalExpenses)}"));
    }

    private static string Prettify(string id) =>
        string.Join(' ', id.Replace('_', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.Length <= 1 ? w.ToUpperInvariant() : char.ToUpperInvariant(w[0]) + w[1..]));

    private string TechDisplayName(string id)
    {
        if (_gameData?.GetTable("technologies") is { } table && table.Rows.TryGetValue(id, out var row))
        {
            string name = row.GetValueOrDefault("nameUi", "").Trim();
            if (name.Length > 0 && !name.StartsWith('$')) return name;
        }
        return Prettify(id);
    }

    private string TechTypeDisplayName(string type)
    {
        if (_gameData?.GetTable("techTypes") is { } table && table.Rows.TryGetValue(type, out var row))
        {
            string name = row.GetValueOrDefault("nameUi", "").Trim();
            if (name.Length > 0 && !name.StartsWith('$')) return name;
        }
        return Prettify(type);
    }

    private void RebuildResearch()
    {
        Ui.ClearChildren(_researchList);
        var list = _researchList;
        var human = _sim.Nations.FirstOrDefault(n => n.IsHuman);
        if (human is null)
        {
            list.AddChild(Ui.Label("No player nation."));
            return;
        }

        list.AddChild(Ui.SectionHeader(Loc.T("overview.research", "Research")));
        var inProgress = human.Technologies.Where(t => !t.IsResearched && t.Progress > 0f)
            .OrderByDescending(t => t.Progress).ToList();
        int complete = human.Technologies.Count(t => t.IsResearched);
        list.AddChild(Ui.Label($"{complete} technologies complete - {inProgress.Count} in progress", 0, UiTheme.TextSecondary));

        // Three priority slots shared between all technology types.
        var priorities = _sim.ResearchPriorities(human);
        var slots = Enumerable.Range(0, 3).Select(i => i < priorities.Count ? TechTypeDisplayName(priorities[i]) : "(empty)");
        list.AddChild(Ui.Label($"Research priorities: {string.Join(" | ", slots)}", 13, UiTheme.Accent));
        list.AddChild(Ui.Label(Loc.T("overview.priorityHint", "Assign up to three priorities: the chosen types advance faster, the others slower."),
            12, UiTheme.TextSecondary));
        var showAll = new CheckBox { Text = Loc.T("overview.showAllTechs", "Show all technologies"), ButtonPressed = _showAllTechs };
        showAll.Toggled += pressed => { _showAllTechs = pressed; RebuildResearch(); };
        list.AddChild(showAll);

        double maxBudget = _sim.Nations.Where(n => n.IsMajorPower).Select(n => n.StateBudget).DefaultIfEmpty(1).Max();
        foreach (var group in human.Technologies.GroupBy(t => t.TechType)
            .OrderBy(g => g.Min(t => t.Year)).ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            var techs = group.OrderBy(t => t.Year).ThenBy(t => t.Level).ToList();
            bool prioritized = human.PriorityTechTypes.Contains(group.Key);
            var (card, content) = Ui.Panel($"{TechTypeDisplayName(group.Key)} - {(prioritized ? "prioritized" : "normal")}");
            var head = new HBoxContainer();
            head.AddThemeConstantOverride("separation", 8);
            var toggle = new Button { Text = prioritized ? "Priority: on" : "Set priority", Disabled = !_sim.IsAtTurnBoundary };
            toggle.Pressed += () =>
            {
                _sim.ToggleResearchPriority(human, group.Key);
                RebuildResearch();
            };
            head.AddChild(toggle);
            var active = techs.LastOrDefault(t => t.Progress > 0f && !t.IsResearched) ?? techs.FirstOrDefault(t => !t.IsResearched);
            int done = techs.Count(t => t.IsResearched);
            head.AddChild(Ui.Label($"{done}/{techs.Count} done" + (active is null ? "" : $" - {TechDisplayName(active.Id)}"), 13, UiTheme.TextSecondary));
            content.AddChild(head);
            var nextYear = active is null ? int.MaxValue : active.Year;
            var shown = _showAllTechs ? techs
                : techs.Where(t => !t.IsResearched && (t == active || t.Year >= nextYear)).Take(3).ToList();
            foreach (var t in shown)
            {
                var row = new HBoxContainer();
                row.AddThemeConstantOverride("separation", 6);
                var name = Ui.Label(TechDisplayName(t.Id) + $" ({t.Year})", 12,
                    t.IsResearched ? UiTheme.TextSecondary : UiTheme.TextPrimary);
                name.CustomMinimumSize = new Vector2(250, 0);
                name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                name.TooltipText = $"{t.Id} - {group.Key}, year {t.Year}, level {t.Level}";
                row.AddChild(name);
                if (t.IsResearched)
                {
                    row.AddChild(Ui.Label(Loc.T("overview.researched", "researched"), 12, UiTheme.TextSecondary));
                }
                else
                {
                    row.AddChild(Ui.ProgressBar(t.Progress));
                    row.AddChild(Ui.Label($"{t.Progress:F0}%", 12, UiTheme.TextSecondary));
                    bool prereq = ResearchEngine.IsPrerequisiteMet(human, t, _sim.Ruleset.FixTechPrereqNumericMax);
                    if (!prereq)
                    {
                        row.AddChild(Ui.Label($"needs {TechTypeDisplayName(t.PrerequisiteType ?? "?")} {t.PrerequisiteLevel}", 11, UiTheme.Danger));
                    }
                    else
                    {
                        float speed = ResearchEngine.ComputeMonthlySpeed(human, t, _sim.StartYear, _sim.CurrentTurn,
                            maxBudget, _sim.Params);
                        float remaining = Math.Max(0f, 100f - t.Progress);
                        int months = speed > 0f && remaining > 0f ? (int)MathF.Ceiling(remaining / speed) : 0;
                        row.AddChild(Ui.Label(months > 0 ? $"{months} mo" : "ready", 11, UiTheme.TextSecondary));
                    }
                }
                content.AddChild(row);
            }
            list.AddChild(card);
        }
    }

    private void RebuildFleetList()
    {
        Ui.ClearChildren(_fleetList);
        var list = _fleetList;

        list.AddChild(Ui.SectionHeader(Loc.T("overview.fleets", "Fleets")));
        var fleets = new SimpleTable("Nation", "Ship", "Class", "Status");
        foreach (var nation in _sim.Nations.Where(n => n.Fleet.Count > 0 || n.IsHuman)
            .OrderByDescending(n => _vanillaTrial && n.IsHuman))
        {
            if (nation.Fleet.Count == 0)
            {
                fleets.AddRow(nation.DisplayName, "—", "—", "no ships");
                continue;
            }
            foreach (var ship in nation.Fleet)
            {
                string status = ship.ImportedState is { } imported
                    ? $"{imported.Status} · {(string.IsNullOrEmpty(imported.Port) ? imported.Location ?? "—" : imported.Port)}"
                    : $"condition {ship.Condition:P0}{(ship.RangeKm is > 0 ? $" · fuel {ship.Fuel:F0}%" : "")}";
                fleets.AddRow(nation.DisplayName, ship.Name, ship.ShipClass, status);
            }
        }
        list.AddChild(fleets);

        list.AddChild(Ui.SectionHeader(Loc.T("overview.shipyards", "Shipyards")));
        var yards = new SimpleTable("Nation", "Ship", "State");
        bool anyOrder = false;
        foreach (var nation in _sim.Nations.Where(n => n.IsHuman && n.Shipyard.Count > 0))
        {
            bool building = false;
            foreach (var order in nation.Shipyard)
            {
                anyOrder = true;
                string state = order.MonthsRemaining == 0 ? "ready · waiting for fleet at port" :
                    $"{(building ? "queued" : "building")} · {TravelTime(order.MonthsRemaining)}";
                building |= order.MonthsRemaining > 0;
                yards.AddRow(nation.DisplayName, order.Ship.Name, state);
            }
        }
        if (!anyOrder) yards.AddRow("—", "—", "no orders");
        list.AddChild(yards);
    }

    private ShipBlueprint ConstructorBlueprint(OutfittedShip ship)
    {
        var armor = _armorScheme with { BeltInches = (float)_beltSlider.Value };
        var design = WithCharacteristics(OutfittedDesign.ToBlueprint(ship, (float)_displacementSlider.Value, (float)_speedSlider.Value,
            armor, TechFor(ship.Hull)));
        if (_customParts.Count > 0)
            design = design with { PlacedParts = _customParts.Values.OrderBy(p => p.MountKey, StringComparer.Ordinal).ToArray() };
        design = design with { BeamPercent = _beamPercent, DraughtPercent = _draughtPercent };
        var components = _selectedComponents.OrderBy(c => c, StringComparer.Ordinal).ToArray();
        if (components.Length == 0) return design;
        return design with
        {
            ComponentNames = components,
            Tech = _gameData is null ? design.Tech : design.Tech.WithComponents(_gameData, components),
        };
    }

    /// <summary>The constructor's range, bulkheads and quarters choices applied to a design.</summary>
    private ShipBlueprint WithCharacteristics(ShipBlueprint design) => design with
    {
        OperatingRange = (int)_rangeSlider.Value,
        Survivability = (int)_bulkheadsSlider.Value,
        Quarters = (int)_quartersSlider.Value,
        // Designs ordered in a player campaign are campaign ships, which pay no crew training cost.
        InCampaign = _sim.Nations.Any(n => n.IsHuman),
    };

    private static string ComponentTypeLabel(string type)
    {
        string label = type.Replace('_', ' ');
        label = char.ToUpperInvariant(label[0]) + label[1..];
        return label switch
        {
            "Engine" => "Engines",
            "Boilers" => "Boilers",
            "Minesweep" => "Minesweep",
            "Depthcharge" => "Depth Chg",
            "Torpedo size" => "Torpedoes",
            "Torpedo prop" => "Torp Prop",
            "Torpedo belt" => "Torp Belt",
            "Turret traverse" => "Turret Trav",
            "Gun reload" => "Gun Reload",
            "Shell ap" => "Shell AP",
            "Shell he" => "Shell HE",
            "Ammo torp" => "Ammo Torp",
            "Ammo shell" => "Ammo Shell",
            "Shell ratio main" => "Ratio Main",
            "Shell ratio sec" => "Ratio Sec",
            "Aux eng" => "Aux Engine",
            "Multi bottom" => "Multi Bot",
            _ => label.Length > 11 ? label[..11] : label,
        };
    }

    /// <summary>Builds the Components tile panel from the game's components catalog; clicking a tile selects that type.</summary>
    private void RefreshComponentsPanel()
    {
        if (_componentsGrid is null) return;
        foreach (var child in _componentsGrid.GetChildren()) child.QueueFree();
        var types = _shipCatalog.Components.Values
            .GroupBy(c => c.Type, StringComparer.Ordinal)
            .Where(g => g.Key.Length > 0)
            .Select(g => (Type: g.Key, Ids: g.Select(c => c.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray()))
            .OrderBy(g => g.Type switch
            {
                "engine" => 0,
                "boilers" => 1,
                "propellant" => 2,
                "mines" => 3,
                "minesweep" => 4,
                "depthcharge" => 5,
                _ => 10,
            })
            .ThenBy(g => g.Type, StringComparer.Ordinal)
            .ToList();
        if (types.Count == 0)
        {
            _componentsGrid.AddChild(new Label { Text = Loc.T("constructor.noComponents", "No components loaded") });
            _componentStatus.Text = "";
            return;
        }
        if (_selectedComponentTypeIndex < 0 || _selectedComponentTypeIndex >= types.Count) _selectedComponentTypeIndex = 0;
        for (int i = 0; i < types.Count; i++)
        {
            var (type, ids) = types[i];
            bool active = i == _selectedComponentTypeIndex;
            var tile = new Button
            {
                Text = $"{ComponentTypeLabel(type)}\n{ids.Length}",
                CustomMinimumSize = new Vector2(80, 44),
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                ClipText = true,
                TooltipText = $"{ComponentTypeLabel(type)}: {string.Join(", ", ids.Take(12))}",
                FocusMode = FocusModeEnum.None,
            };
            tile.AddThemeFontSizeOverride("font_size", 11);
            if (active)
            {
                tile.AddThemeStyleboxOverride("normal", UiTheme.CategoryBox(true));
                tile.AddThemeColorOverride("font_color", UiTheme.AccentText);
                tile.AddThemeColorOverride("font_hover_color", UiTheme.AccentText);
            }
            int index = i;
            tile.Pressed += () =>
            {
                _selectedComponentTypeIndex = index;
                RefreshComponentsPanel();
                CommitDesignerState();
            };
            _componentsGrid.AddChild(tile);
        }
        var selected = types[_selectedComponentTypeIndex];
        string names = string.Join(", ", selected.Ids.Take(5));
        if (selected.Ids.Length > 5) names += $" +{selected.Ids.Length - 5} more";
        _componentStatus.Text = $"{ComponentTypeLabel(selected.Type)}: {names}";
        RefreshComponentChoices(selected);
    }

    /// <summary>Individual component choices for the selected type; clicking one installs it in the design.</summary>
    private void RefreshComponentChoices((string Type, string[] Ids) selected)
    {
        if (_componentChoicesGrid is null) return;
        foreach (var child in _componentChoicesGrid.GetChildren()) child.QueueFree();
        var player = _sim?.Nations.FirstOrDefault(n => n.IsHuman);
        foreach (string id in selected.Ids)
        {
            if (_shipCatalog.Components.TryGetValue(id, out var spec) && _gameData is not null && player is not null &&
                _sim!.DesignUnlocks is { HasPartUnlocks: true } && !_sim.IsPartUnlocked(player, id)) continue;
            var choice = new Button
            {
                Text = id,
                CustomMinimumSize = new Vector2(0, 28),
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                ClipText = true,
                TooltipText = $"Install {id} ({selected.Type})",
                FocusMode = FocusModeEnum.None,
            };
            choice.AddThemeFontSizeOverride("font_size", 11);
            if (_selectedComponents.Contains(id))
            {
                choice.AddThemeStyleboxOverride("normal", UiTheme.CategoryBox(true));
                choice.AddThemeColorOverride("font_color", UiTheme.AccentText);
            }
            string partId = id;
            string type = selected.Type;
            choice.Pressed += () =>
            {
                // One component of each kind: choosing another of the same type replaces it.
                foreach (string existing in _selectedComponents.ToArray())
                    if (_shipCatalog.Components.TryGetValue(existing, out var existingSpec) &&
                        string.Equals(existingSpec.Type, type, StringComparison.OrdinalIgnoreCase))
                        _selectedComponents.Remove(existing);
                if (!_selectedComponents.Contains(partId)) _selectedComponents.Add(partId);
                RefreshComponentsPanel();
                RefreshDesignerStats();
                CommitDesignerState();
            };
            _componentChoicesGrid.AddChild(choice);
        }
    }

    private void RefreshDesignerStats()
    {
        _addToFleetButton.Disabled = true;
        _fleetAdditionStatus.Text = _ship is null ? "Select a game hull to order a ship." : "";
        ShipBlueprint bp;
        if (_ship is { } ship)
        {
            bp = ConstructorBlueprint(ship);
        }
        else if (_shipCatalog.Parts.ContainsKey("bb_demo_hull"))
        {
            bp = WithCharacteristics(new ShipBlueprint("Demo ship", "bb_demo_hull", (float)_displacementSlider.Value,
                (float)_speedSlider.Value, OutfittedDesign.ArmorFor((float)_beltSlider.Value), new[] { "main_engine_1" }, new[]
            {
                new PlacedPart("bb_demo_hull/1", "turret_12in"),
                new PlacedPart("bb_demo_hull/2", "turret_12in"),
                new PlacedPart("bb_demo_hull/3", "funnel_main"),
            }));
        }
        else
        {
            _designerStats.Text = Loc.T("constructor.selectHull", "Select a hull to see its weights and cost.");
            _designHeader.Text = "";
            return;
        }

        var res = ShipDesignEvaluator.Evaluate(bp, _shipCatalog, _sim.Params);
        var unlockIssues = _ship is not null && _sim.Nations.FirstOrDefault(n => n.IsHuman) is { } designPlayer
            ? DesignRules.UnlockedIssues(designPlayer, bp, _sim.DesignUnlocks)
            : Array.Empty<ShipValidationIssue>();
        var allIssues = res.Issues.Concat(unlockIssues).ToList();
        bool designValid = res.IsValid && allIssues.Count == 0;
        if (_ship is not null)
        {
            var player = _sim.Nations.FirstOrDefault(n => n.IsHuman);
            bool canAdd = _gameData is not null && player is not null;
            bool atSea = player is not null && _sim.FleetTheatre?.StationFor(player.Id) is { Position: not FleetPosition.HomePort };
            bool obsolete = player is not null && _sim.IsDesignObsolete(player, bp.Name + " (Custom)");
            _addToFleetButton.Disabled = !canAdd || !designValid || obsolete || !_sim.CanPlaceShipOrder(player!, res.TotalCost);
            _addToFleetButton.Text = designValid ? $"Order ship - ${res.TotalCost:N0}" : "Order ship";
            if (!canAdd) _fleetAdditionStatus.Text = "A player campaign is required.";
            else if (atSea) _fleetAdditionStatus.Text = "Return to port to order ships.";
            else if (obsolete) _fleetAdditionStatus.Text = "This design is marked obsolete; restore it before ordering new ships.";
            else if (!designValid) _fleetAdditionStatus.Text = "Resolve the design issues to add this ship.";
            else if (res.TotalCost > player!.Cash) _fleetAdditionStatus.Text = "Insufficient cash for construction.";
            else _fleetAdditionStatus.Text = $"Construction takes {TravelTime(CampaignSimulation.ConstructionMonths(bp.TargetDisplacementTons))} once the yard is available.";
        }
        // Names in white, values in the original's light blue; an overweight design shows its weight in red.
        static string Value(string text) => $"[color=#8fc4ff]{text}[/color]";
        string weight = $"{res.TotalWeightTons:N0} / {bp.TargetDisplacementTons:N0} t";
        var lines = new List<string>
        {
            $"[color=#8fc4ff]{bp.Name}[/color]" + (designValid ? "" : " [color=#ff6a5a](invalid)[/color]"),
            "Displacement: " + (res.RemainingTonnage < 0f ? $"[color=#ff6a5a]{weight}[/color]" : Value(weight)),
            "Cost: " + Value($"${res.TotalCost:N0}"),
            "Build time: " + Value(TravelTime(CampaignSimulation.ConstructionMonths(bp.TargetDisplacementTons))),
            "Top speed: " + Value($"{bp.DesignSpeedKnots:F1} kn"),
            "Engine: " + Value($"{res.RequiredHorsepower:N0} hp"),
            "Armor: " + Value($"belt {bp.Armor.BeltInches:F1}\", deck {bp.Armor.DeckInches:F1}\", turrets {bp.Armor.TurretInches:F1}\", barbettes {bp.Armor.BarbetteInches:F1}\""),
            "",
            "[b]Weights[/b]",
            $"Hull {Value($"{res.HullWeightTons:N0} t")} · Armor {Value($"{res.ArmorWeightTons:N0} t")}",
            $"Engines {Value($"{res.PropulsionWeightTons:N0} t")} · Parts {Value($"{res.PartsWeightTons:N0} t")}",
            $"Mines and charges {Value($"{res.ComponentsWeightTons:N0} t")} · Crew {Value($"{res.CrewWeightTons:N0} t")}",
            "Remaining: " + Value($"{res.RemainingTonnage:+#,##0;-#,##0;0} t"),
        };
        if (allIssues.Count > 0)
        {
            lines.Add("");
            lines.Add("[color=#ff6a5a]Design issues:[/color]");
            foreach (var issue in allIssues)
                lines.Add($"[color=#ff6a5a] {issue.Message}[/color]");
        }
        _designerStats.Text = string.Join("\n", lines);

        // Crew Info is its own lower-right card, as in the original.
        _trainingLevels ??= _gameData is null ? Array.Empty<CrewTrainingLevel>() : CrewTrainingLevel.FromGameData(_gameData);
        var crewLines = new List<string>
        {
            "Complement: " + Value($"{res.TotalCrew:N0}"),
        };
        if (_trainingLevels.Count > 0)
        {
            var level = _trainingLevels[0];
            crewLines.Add("Training Level: " + Value(level.Name));
            crewLines.Add($"Accuracy {Value(CrewTrainingLevel.Percent(level.Accuracy))} · Aiming {Value(CrewTrainingLevel.Percent(level.Aiming))}");
            crewLines.Add($"Reload Time {Value(CrewTrainingLevel.Percent(level.Reload))} · Damage Control {Value(CrewTrainingLevel.Percent(level.DamageControl))}");
        }
        if (_ship is not null)
        {
            float[] rawStations = new float[4];
            rawStations[(int)CrewStation.Control] = _ship.Hull.Crew;
            foreach (var part in OutfittedDesign.CrewStationParts(_ship))
                rawStations[(int)part.Station] += part.Crew;
            // Station requirements are the raw part crews; the complement is scaled by tonnage and quarters.
            // Apportion the complement across the same station shares the battle model uses so they add up.
            int[] stations = ApportionCrew(rawStations, res.TotalCrew);
            crewLines.Add("[b]Battle Stations Crew[/b]");
            crewLines.Add($"Control: {Value($"{stations[0]:N0}")} · Main Guns: {Value($"{stations[1]:N0}")}");
            crewLines.Add($"Sec Guns: {Value($"{stations[2]:N0}")} · Torpedoes: {Value($"{stations[3]:N0}")}");
        }
        _designCrewText.Text = string.Join("\n", crewLines);
        float used = bp.TargetDisplacementTons > 0f ? res.TotalWeightTons / bp.TargetDisplacementTons : 0f;
        _designHeader.Text = $"Weight: {res.TotalWeightTons:N0} / {bp.TargetDisplacementTons:N0} t ({used:P0})\nCost: ${res.TotalCost:N0}";
        _designHeader.AddThemeColorOverride("font_color", res.RemainingTonnage < 0f ? new Color(1f, 0.35f, 0.3f) : Colors.White);
    }

    /// <summary>Splits a ship's complement across the four stations by their raw requirement, summing exactly to it.</summary>
    private static int[] ApportionCrew(float[] rawStations, int complement)
    {
        int[] allocated = new int[rawStations.Length];
        if (complement <= 0) return allocated;
        float rawTotal = rawStations.Where(v => float.IsFinite(v) && v > 0f).Sum();
        if (rawTotal <= 0f) return allocated;
        double[] exact = rawStations.Select(v => float.IsFinite(v) && v > 0f ? v / (double)rawTotal * complement : 0d).ToArray();
        int assigned = 0;
        for (int i = 0; i < allocated.Length; i++)
        {
            allocated[i] = (int)Math.Floor(exact[i]);
            assigned += allocated[i];
        }
        int remaining = complement - assigned;
        foreach (int i in Enumerable.Range(0, allocated.Length).OrderByDescending(i => exact[i] - allocated[i]))
        {
            if (remaining <= 0) break;
            allocated[i]++;
            remaining--;
        }
        return allocated;
    }
}
