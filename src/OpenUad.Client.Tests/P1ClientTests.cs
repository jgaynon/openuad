using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Chickensoft.GoDotTest;
using Godot;
using OpenUad.Client.Godot;
using OpenUad.Core;

namespace OpenUad.Client.Tests;

public class P1ClientTests : TestClass
{
    public P1ClientTests(Node testScene) : base(testScene) { }

    [Test]
    public void MenuOffersMissionsAndBattles()
    {
        var menu = new MainMenu("test source");
        bool fired = false;
        menu.MissionsPressed += () => fired = true;
        var button = Buttons(menu).FirstOrDefault(b => b.Text == "Missions & Battles");
        Check.That(button is not null, "menu has Missions & Battles");
        button!.EmitSignal(BaseButton.SignalName.Pressed);
        Check.That(fired, "pressing Missions & Battles fires MissionsPressed");
    }

    [Test]
    public void MissionsScreenListsMissionsAndStartsThem()
    {
        var mission = new MissionSpec("m1", "Test Mission", true, true, "Sink the enemy", "", 30f, 0f, "sink",
            "hull_a", 1, "", 1900, "hull_b", 1900, 4000f, 500f, "", Array.Empty<string>());
        var screen = new MissionsScreen(new[] { mission }, new[] { "m1" }, 3);
        var buttons = Buttons(screen).ToList();
        Check.That(buttons.Any(b => b.Text.Contains("Test Mission")), "mission appears in the list");
        Check.That(buttons.Any(b => b.Text.Contains("[Won]")), "completed mission is marked");
        MissionSpec? chosen = null;
        int choice = -1;
        screen.MissionChosen += (spec, branch) => { chosen = spec; choice = branch; };
        var start = buttons.FirstOrDefault(b => b.Text == "Start mission");
        Check.That(start is not null, "start button exists");
        start!.EmitSignal(BaseButton.SignalName.Pressed);
        Check.That(chosen?.Id == "m1" && choice == 0, "Start raises MissionChosen with the selected mission");
        bool back = false;
        screen.BackPressed += () => back = true;
        buttons.First(b => b.Text == "Back").EmitSignal(BaseButton.SignalName.Pressed);
        Check.That(back, "Back raises BackPressed");
    }

    [Test]
    public void GameSettingsRoundTripsOptionsAndKeyBindings()
    {
        string folder = Directory.CreateTempSubdirectory("openuad-settings-").FullName;
        string path = Path.Combine(folder, "settings.json");
        var settings = new GameSettings { MasterVolume = 40, MusicVolume = 30, SfxVolume = 0, Fullscreen = true, VSync = false,
            FpsLimit = 0, Language = "de", ResolutionWidth = 1600, ResolutionHeight = 900, RenderScale = 125 };
        settings.SetKey("Pause", Key.P);
        settings.SetKey("ConstructorUndo", Key.U);
        Check.That(settings.Save(path, out string? error), $"settings save: {error}");
        var loaded = GameSettings.Load(path);
        Check.That(loaded.MasterVolume == 40 && loaded.MusicVolume == 30 && loaded.SfxVolume == 0 &&
            loaded.Fullscreen && !loaded.VSync && loaded.FpsLimit == 0 && loaded.Language == "de" &&
            loaded.ResolutionWidth == 1600 && loaded.ResolutionHeight == 900 && loaded.RenderScale == 125,
            "settings values round-trip");
        Check.That(loaded.KeyFor("Pause") == Key.P && loaded.ActionFor(Key.P) == "Pause" &&
            loaded.KeyFor("Fire") == Key.F && loaded.KeyFor("ConstructorUndo") == Key.U,
            "key bindings round-trip and keep defaults");
        Check.That(loaded.KeyFor("TabNext") == Key.E && loaded.KeyFor("TabPrevious") == Key.Q &&
            loaded.KeyFor("WorldMap") == Key.M && loaded.KeyFor("NextTurn") == Key.N &&
            loaded.ActionFor(Key.E) == "TabNext" && loaded.ActionFor(Key.Q) == "TabPrevious",
            "UI and navigation bindings have defaults and reverse lookup");
        loaded.SetKey("TabNext", Key.K);
        Check.That(loaded.Save(path, out _), "navigation rebinding saves");
        var rebound = GameSettings.Load(path);
        Check.That(rebound.KeyFor("TabNext") == Key.K && rebound.ActionFor(Key.K) == "TabNext" &&
            rebound.ActionFor(Key.E) == "", "UI navigation rebinding round-trips");
        loaded.ResetDefaults();
        Check.That(loaded.KeyFor("Pause") == Key.Space && loaded.KeyFor("ConstructorUndo") == Key.Z &&
            loaded.KeyFor("TabNext") == Key.E && loaded.KeyFor("TabPrevious") == Key.Q &&
            loaded.KeyFor("WorldMap") == Key.M && loaded.KeyFor("NextTurn") == Key.N &&
            loaded.MasterVolume == 100 && loaded.FpsLimit == 60 && loaded.Language == "en" &&
            loaded.ResolutionWidth == 1920 && loaded.RenderScale == 100,
            "reset restores default options and bindings");
    }

    [Test]
    public void SettingsScreenListsAudioGraphicsAndBindings()
    {
        var screen = new SettingsScreen(new GameSettings());
        var buttons = Buttons(screen).ToList();
        Check.That(buttons.Any(b => b.Text == "Back") && buttons.Any(b => b.Text == "Save & Close") &&
            buttons.Any(b => b.Text == "Reset defaults"), "settings screen has back, save and reset buttons");
        Check.That(Descendants(screen).OfType<HSlider>().Count() >= 3, "settings screen has audio sliders");
        Check.That(Descendants(screen).OfType<CheckBox>().Count() >= 2, "settings screen has graphics checkboxes");
        Check.That(Descendants(screen).OfType<OptionButton>().Count() >= 4,
            "settings screen has language, frame-limit, resolution and render-scale pickers");
        Check.That(buttons.Any(b => b.Text == "Q") && buttons.Any(b => b.Text == "E") &&
            buttons.Any(b => b.Text == "M") && buttons.Any(b => b.Text == "N"),
            "settings screen lists the UI and navigation key bindings");
        buttons.First(b => b.Text == "Reset defaults").EmitSignal(BaseButton.SignalName.Pressed);
    }

    [Test]
    public void LocalizationTranslatesAndFallsBack()
    {
        Loc.Language = "en";
        Check.That(Loc.T("menu.options", "Options") == "Options", "English uses the fallback label");
        Loc.Language = "de";
        Check.That(Loc.T("tab.world", "WORLD") == "WELT" && Loc.T("shell.nextTurn", "Next Turn") == "Nächste Runde" &&
            Loc.T("constructor.orderShip", "Order ship") == "Schiff bestellen",
            "German translates primary gameplay UI strings");
        Loc.Language = "fr";
        Check.That(Loc.T("tab.research", "RESEARCH") == "RECHERCHE" &&
            Loc.T("missions.start", "Start mission") == "Démarrer la mission" &&
            Loc.Format("missions.difficulty", "Difficulty: {0}", "Normal") == "Difficulté : Normal",
            "French translates primary UI strings and formats placeholders");
        Loc.Language = "es";
        Check.That(Loc.T("menu.options", "Options") == "Opciones" && Loc.T("missing.key", "Fallback") == "Fallback" &&
            Loc.T("battle.leave", "Leave battle") == "Salir de la batalla" &&
            Loc.T("taskforces.panel", "Task forces, areas and canals") == "Fuerzas, \u00e1reas y canales" &&
            Loc.T("politics.declareWar", "Declare war") == "Declarar guerra",
            "Spanish translates known primary and secondary keys and falls back for unknown ones");
        Loc.Language = "de";
        Check.That(Loc.T("map.orderTaskForce", "Order task force movement") == "Verbandsbewegung befehlen" &&
            Loc.T("feedback.title", "Send feedback") == "Feedback senden" &&
            Loc.T("battle.battleStations", "Battle Stations") == "Gefechtsstationen" &&
            Loc.T("newcampaign.historical", "Historical AI") == "Historische KI",
            "German translates imported-panel, dialog and battle secondary keys");
        Loc.Language = "fr";
        Check.That(Loc.T("politics.proposeAlliance", "Propose alliance") == "Proposer une alliance" &&
            Loc.T("load.browse", "Browse for a save.") == "Parcourir les sauvegardes." &&
            Loc.T("fleet.default", "Use default fleet") == "Utiliser la flotte par d\u00e9faut",
            "French translates secondary UI keys");
        Loc.Language = "en";
    }

    [Test]
    public void MenuOffersOptions()
    {
        var menu = new MainMenu("test source");
        bool fired = false;
        menu.OptionsPressed += () => fired = true;
        var button = Buttons(menu).FirstOrDefault(b => b.Text == "Options");
        Check.That(button is not null, "menu has Options");
        button!.EmitSignal(BaseButton.SignalName.Pressed);
        Check.That(fired, "pressing Options fires OptionsPressed");
    }

    [Test]
    public void FleetCreationScreenOffersDefaultAndEmptyBuildIsDisabled()
    {
        var screen = new FleetCreationScreen(null!, null!, Array.Empty<OpenUad.Core.ShipDesign.PartSpec>(), "britain", "Britain", 1900);
        bool defaultChosen = false;
        screen.DefaultChosen += () => defaultChosen = true;
        var buttons = Buttons(screen).ToList();
        var useDefault = buttons.FirstOrDefault(b => b.Text == "Use default fleet");
        var build = buttons.FirstOrDefault(b => b.Text == "Build my fleet");
        Check.That(useDefault is not null && build is not null, "fleet creation has default and build buttons");
        Check.That(build!.Disabled, "build is disabled with no hulls selected");
        useDefault!.EmitSignal(BaseButton.SignalName.Pressed);
        Check.That(defaultChosen, "Use default fleet raises DefaultChosen");
    }

    [Test]
    public void MissionsScreenCyclesDifficultyAndShowsEasyLimits()
    {
        var mission = new MissionSpec("m1", "Limited Mission", true, true, "Sink the enemy", "", 30f, 1000f, "sink",
            "hull_a", 1, "", 1900, "hull_b", 1900, 4000f, 500f,
            "flag_player(confederacy), flag_enemy(union)", Array.Empty<string>())
        {
            EasyCaliberInches = 10f, EasyArmorMm = 100f, EasySpeedKnots = 15f, EasyMoney = 1000000f,
            HardCaliberInches = 8f, HardArmorMm = 80f, HardSpeedKnots = 12f, HardMoney = 250f,
            LegendaryCaliberInches = 6f, LegendaryArmorMm = 60f, LegendarySpeedKnots = 10f,
        };
        var screen = new MissionsScreen(new[] { mission }, Array.Empty<string>(), 3);
        Check.That(screen.SelectedDifficulty == CampaignDifficulty.Normal, "missions default to Normal difficulty");
        Check.That(Descendants(screen).OfType<Label>().Any(l => l.Text.Contains("Easy/Normal limits") &&
            l.Text.Contains("calibre <= 10 in") && l.Text.Contains("+$1,000,000 shipbuilding")),
            "mission detail shows easy/normal limits and money bonus");
        Check.That(Descendants(screen).OfType<Label>().Any(l => l.Text.Contains("Hard/Legendary limits") &&
            l.Text.Contains("calibre <= 8 in") && l.Text.Contains("Legendary calibre <= 6 in")),
            "mission detail shows Hard/Legendary limits");
        Check.That(Descendants(screen).OfType<Label>().Any(l => l.Text.Contains("Flags: player confederacy, enemy union")),
            "mission detail shows parsed player/enemy flags");
        var difficulty = Buttons(screen).FirstOrDefault(b => b.Text == "Difficulty: Normal");
        Check.That(difficulty is not null, "difficulty cycle button exists");
        difficulty!.EmitSignal(BaseButton.SignalName.Pressed);
        Check.That(screen.SelectedDifficulty == CampaignDifficulty.Hard &&
            Buttons(screen).Any(b => b.Text == "Difficulty: Hard"), "difficulty cycles to Hard and updates its label");
    }

    [Test]
    public void SecondaryUiScreensUseLocalizedLabels()
    {
        string previous = Loc.Language;
        Loc.Language = "de";
        try
        {
            var fleet = new FleetCreationScreen(null!, null!, Array.Empty<OpenUad.Core.ShipDesign.PartSpec>(), "britain", "Britain", 1900);
            var buttons = Buttons(fleet).ToList();
            Check.That(buttons.Any(b => b.Text == "Standardflotte verwenden") &&
                buttons.Any(b => b.Text == "Meine Flotte bauen") &&
                Descendants(fleet).OfType<Label>().Any(l => l.Text == "Startflotte"),
                "own-fleet screen uses localized title and action buttons");
            var feedback = new FeedbackDialog("test campaign");
            Check.That(feedback.Title == "Feedback senden" && feedback.OkButtonText == "Feedback speichern",
                "feedback dialog uses localized title and OK button");
        }
        finally
        {
            Loc.Language = previous;
        }
    }

    [Test]
    public void SubmarinePlotGeometryModelsDepthContactsAndPosture()
    {
        var attack = new SubmarineBattleState
        {
            Round = 2, LastAction = "Attack", Active = true, Transports = 7, TransportsSunk = 2,
            EscortNames = { "E1", "E2" },
        };
        var evade = new SubmarineBattleState { Round = 2, LastAction = "Evade", Active = true, Transports = 7 };
        Check.That(SubmarinePlotGeometry.DepthFraction(evade) > SubmarinePlotGeometry.DepthFraction(attack),
            "evading drives the boat deeper than an attack run");
        Check.That(SubmarinePlotGeometry.DepthMeters(evade) > SubmarinePlotGeometry.DepthMeters(attack) &&
            SubmarinePlotGeometry.DepthMeters(attack) > 0f, "depth meter conversion tracks depth fraction");
        var t0 = SubmarinePlotGeometry.TransportPoint(0, 100f, 1);
        var t1 = SubmarinePlotGeometry.TransportPoint(1, 100f, 1);
        Check.That(t1.X > t0.X && SubmarinePlotGeometry.VisibleTransports(attack, 12) == 7 &&
            SubmarinePlotGeometry.VisibleTransports(attack, 4) == 4, "convoy transport slots and visibility cap are deterministic");
        var e0 = SubmarinePlotGeometry.EscortPoint(0, 2, 800f, 100f, 1);
        var e1 = SubmarinePlotGeometry.EscortPoint(1, 2, 800f, 100f, 1);
        Check.That(e1.X > e0.X && e0.X >= 800f * 0.56f - 5f, "escort slots spread along the surface line");
        Check.That(SubmarinePlotGeometry.TacticalPosture(attack) == "Torpedo attack run" &&
            SubmarinePlotGeometry.TacticalPosture(evade) == "Evading depth charges" &&
            SubmarinePlotGeometry.TacticalPosture(new SubmarineBattleState { Active = false, Result = "Victory" }) == "Victory" &&
            SubmarinePlotGeometry.TacticalPosture(null) == "No action",
            "tactical posture labels cover active, evading, resolved and empty states");
        Check.That(Math.Abs(SubmarinePlotGeometry.BarFraction(25f, 100f) - 0.25f) < 0.001f &&
            SubmarinePlotGeometry.BarFraction(25f, 0f) == 0f, "hull bar fractions clamp safely");
    }

    [Test]
    public void SubmarineUiStringsAndPostureLocalize()
    {
        string previous = Loc.Language;
        try
        {
            Loc.Language = "en";
            var battle = new SubmarineBattleState { Active = true, LastAction = "Evade", Round = 2 };
            Check.That(SubmarinePlotGeometry.LocalizedPosture(battle) == "Evading depth charges" &&
                Loc.T("submarines.title", "Submarines") == "Submarines",
                "English submarine labels use canonical fallback text");
            foreach (string lang in new[] { "de", "fr", "es" })
            {
                Loc.Language = lang;
                Check.That(Loc.T("submarines.title", "Submarines") != "Submarines" &&
                    Loc.T("submarines.opsTitle", "Submarine operations") != "Submarine operations" &&
                    Loc.T("submarines.plot.periscope", "PERISCOPE DEPTH") != "PERISCOPE DEPTH" &&
                    Loc.T("submarines.footnote", "Submarines raid enemy shipping each month (cutting transport capacity and scoring war score); Defend boats guard home waters, Restricted/Unrestricted boats raid, and minelaying boats lay fields at sea.") !=
                        "Submarines raid enemy shipping each month (cutting transport capacity and scoring war score); Defend boats guard home waters, Restricted/Unrestricted boats raid, and minelaying boats lay fields at sea." &&
                    Loc.Format("submarines.postureLine",
                        "Tactical posture: {0} - depth {1} m - war score {2} - transport damage {3}",
                        "x", 1, 2, "3%").Contains("x"),
                    $"{lang} submarine panel, footer and plot labels are translated");
                Check.That(SubmarinePlotGeometry.LocalizedPosture(battle) != "Evading depth charges",
                    $"{lang} tactical posture uses the localized label");
            }
            Loc.Language = "de";
            var finished = new SubmarineBattleState { Active = false, Result = "Victory" };
            Check.That(SubmarinePlotGeometry.LocalizedPosture(finished) != "Victory" &&
                SubmarinePlotGeometry.TacticalPosture(finished) == "Victory",
                "resolved outcome keeps a canonical label and a localized presentation label");
        }
        finally
        {
            Loc.Language = previous;
        }
    }

    [Test]
    public void MinorBattlePlotGeometryBalancesForcesAndOutcomes()
    {
        Check.That(Math.Abs(MinorBattlePlotGeometry.PowerShare(1600f, 1600f) - 0.5f) < 0.001f &&
            Math.Abs(MinorBattlePlotGeometry.PowerShare(1200f, 400f) - 0.75f) < 0.001f &&
            Math.Abs(MinorBattlePlotGeometry.PowerShare(0f, 0f) - 0.5f) < 0.001f,
            "minor battle power share balances forces and handles zero totals");
        var slots = MinorBattlePlotGeometry.ShipSlots(5, 10f, 20f, 20f);
        Check.That(slots.Count == 5 && slots[0] == new Vector2(10f, 20f) && slots[4] == new Vector2(90f, 20f) &&
            MinorBattlePlotGeometry.ShipSlots(9, 0f, 0f, 10f, max: 3).Count == 3,
            "minor battle ship slots lay out deterministically with a visibility cap");
        Check.That(Math.Abs(MinorBattlePlotGeometry.LossRatio(4, 1) - 0.25f) < 0.001f &&
            MinorBattlePlotGeometry.LossRatio(0, 2) == 0f && MinorBattlePlotGeometry.LossRatio(2, 5) == 1f,
            "loss ratio clamps to 0..1 and handles empty squadrons");
        string previous = Loc.Language;
        try
        {
            Loc.Language = "en";
            Check.That(MinorBattlePlotGeometry.LocalizedOutcome("Raid repelled") == "Raid repelled" &&
                MinorBattlePlotGeometry.OutcomeColor("Attacker victory") != MinorBattlePlotGeometry.OutcomeColor("Defender victory"),
                "English outcomes and distinct outcome colours are defined");
            Loc.Language = "de";
            Check.That(MinorBattlePlotGeometry.LocalizedOutcome("Attacker victory") != "Attacker victory" &&
                MinorBattlePlotGeometry.LocalizedOutcome("Defender victory") != "Defender victory" &&
                MinorBattlePlotGeometry.LocalizedOutcome("Stalemate") != "Stalemate" &&
                MinorBattlePlotGeometry.LocalizedOutcome("Raid repelled") != "Raid repelled",
                "minor battle outcomes localize through the Loc catalog");
        }
        finally
        {
            Loc.Language = previous;
        }
    }

    [Test]
    public void OverviewDynamicLabelsAndTablesLocalize()
    {
        string previous = Loc.Language;
        try
        {
            Loc.Language = "en";
            Check.That(MainShell.GovernmentName(0) == "Absolute Monarchy" && MainShell.PartyName(2) == "Centre" &&
                Loc.T("overview.col.deployment", "Deployment") == "Deployment",
                "English overview labels use canonical fallback text");
            foreach (string lang in new[] { "de", "fr", "es" })
            {
                Loc.Language = lang;
                Check.That(MainShell.GovernmentName(0) != "Absolute Monarchy" &&
                    MainShell.PartyName(0) != "Nationalists" &&
                    Loc.T("overview.governingParty", "Governing party") != "Governing party" &&
                    Loc.T("overview.col.deployment", "Deployment") != "Deployment" &&
                    Loc.T("overview.role.seaControl", "Sea Control") != "Sea Control" &&
                    Loc.Format("overview.minorWar", "War vs {0} ({1} mo)", "X", 3).Contains("X") &&
                    Loc.Format("overview.landBattleLine",
                        "{0}: {1} vs {2} over {3} - advance {4}%, supply {5}, entrenchment {6}, losses {7}/{8}",
                        "Land battle", "A", "B", "p", "50", "80%", "20%", 1, 2).Contains("A") &&
                    Loc.Format("overview.operationLine", "{0}: {1} vs {2} over {3} - {4}/{5} months",
                        "Naval invasion", "A", "B", "p", 1, 6).Contains("B"),
                    $"{lang} overview dynamic status and table labels are translated");
            }
        }
        finally
        {
            Loc.Language = previous;
        }
    }

    [Test]
    public void CampaignMapAndFleetOrderStringsLocalize()
    {
        string previous = Loc.Language;
        try
        {
            Loc.Language = "en";
            Check.That(Loc.T("map.holdingPosition", "Fleet holding position") == "Fleet holding position" &&
                Loc.Format("fleetOrders.months", "{0} months", 3) == "3 months",
                "English map and fleet-order strings use canonical fallback text");
            foreach (string lang in new[] { "de", "fr", "es" })
            {
                Loc.Language = lang;
                Check.That(Loc.T("map.holdingPosition", "Fleet holding position") != "Fleet holding position" &&
                    Loc.T("map.fastestRoute", "Fastest route") != "Fastest route" &&
                    Loc.Format("map.travelTime", "Travel time - {0}", "3 months").Contains("3") &&
                    Loc.Format("map.taskForcesValue", "{0} ({1} power)", 2, "500").Contains("500") &&
                    Loc.Format("map.landBattleShort",
                        "{0}: advance {1}%, supply {2}, entrenchment {3}, losses {4}/{5}",
                        "Land battle", "50", "80%", "20%", 1, 2).Contains("50") &&
                    Loc.Format("map.provinceCard",
                        "Province - {0} ({1})\nController - {2}\nPopulation - {3}\nDevelopment - {4}\nRevolt risk - {5}",
                        "X", "coastal port", "A", "1", "2", "3").Contains("A") &&
                    Loc.Format("fleetOrders.route", "{0}{1} - {2} remaining", "Sea", " via Port", "3 months").Contains("Sea") &&
                    Loc.Format("fleetOrders.patrolArea", "Patrol {0}", "Sea") != "Patrol Sea",
                    $"{lang} campaign map and fleet-order dynamic strings are translated");
            }
        }
        finally
        {
            Loc.Language = previous;
        }
    }

    [Test]
    public void MinefieldMapGeometryApproximatesCircularAreasAndLabels()
    {
        var circle = MinefieldMapGeometry.Circle(5.0, 50.0, 111.0, 24);
        Check.That(circle.Count == 24, "circular minefield approximation returns the requested number of vertices");
        double minLat = circle.Min(p => p.Latitude), maxLat = circle.Max(p => p.Latitude);
        double minLon = circle.Min(p => p.Longitude), maxLon = circle.Max(p => p.Longitude);
        Check.That(Math.Abs((maxLat - minLat) - 2.0) < 0.02 &&
            maxLon - minLon > 3.0 && maxLon - minLon < 3.25,
            "circular minefield vertices span the expected latitude and longitude radius");
        var again = MinefieldMapGeometry.Circle(5.0, 50.0, 111.0, 24);
        Check.That(circle.Zip(again).All(pair => Math.Abs(pair.First.Longitude - pair.Second.Longitude) < 1e-9 &&
            Math.Abs(pair.First.Latitude - pair.Second.Latitude) < 1e-9), "minefield circle geometry is deterministic");
        Check.That(MinefieldMapGeometry.Circle(0.0, 0.0, 10.0, 2).Count == 8,
            "minefield circle geometry clamps segment counts to a sensible minimum");
        string previous = Loc.Language;
        try
        {
            Loc.Language = "de";
            Check.That(Loc.T("map.legendMinefields", "Minefields") != "Minefields" &&
                Loc.Format("map.minefieldLabel", "{0} mines", "500").Contains("500"),
                "minefield map legend and strength labels localize");
        }
        finally
        {
            Loc.Language = previous;
        }
    }

    [Test]
    public void ImportedMapDynamicStringsLocalize()
    {
        string previous = Loc.Language;
        try
        {
            Loc.Language = "en";
            Check.That(Loc.T("map.markFavourite", "Mark port as favourite") == "Mark port as favourite" &&
                Loc.Format("map.importedSummary", "Imported map - {0} ports - {1} sea areas", 12, 7) ==
                    "Imported map - 12 ports - 7 sea areas",
                "English imported-map strings use canonical fallback text");
            foreach (string lang in new[] { "de", "fr", "es" })
            {
                Loc.Language = lang;
                Check.That(Loc.T("map.markFavourite", "Mark port as favourite") != "Mark port as favourite" &&
                    Loc.T("map.operationRefused", "Operation refused.") != "Operation refused." &&
                    Loc.T("map.shipsPerSide3", "3 ships per side") != "3 ships per side" &&
                    Loc.Format("map.importedSummary", "Imported map - {0} ports - {1} sea areas", 12, 7).Contains("12") &&
                    Loc.Format("map.importedTfHeader", "{0} task force - {1} ships", "A", 3).Contains("A") &&
                    Loc.Format("map.importedOrdered", "Ordered to {0} - about {1} month{2}.", "Port", 3, "s").Contains("Port") &&
                    Loc.Format("map.roleSet", "Task force role set to {0}.", "Sea Control").Contains("Sea Control") &&
                    Loc.Format("map.favouriteMarked", "Marked {0} as favourite.", "p").Contains("p"),
                    $"{lang} imported-map dynamic status and control strings are translated");
            }
        }
        finally
        {
            Loc.Language = previous;
        }
    }

    [Test]
    public void ConstructorPlacementToolsResetAndCloneGunFittings()
    {
        var source = new OpenUad.Core.ShipDesign.PlacedPart("m1", "gun_a", 12f, 3)
        {
            Grade = 2, OffsetX = 5f, OffsetY = 1f, OffsetZ = -10f, YawOffset = 45f,
            BoreInches = 0.5f, Length = 5f,
        };
        var reset = ConstructorPlacementTools.ResetPlacement(source);
        Check.That(reset.OffsetX == 0f && reset.OffsetY == 0f && reset.OffsetZ == 0f && reset.YawOffset == 0f &&
            reset.CaliberOverride == 12f && reset.BarrelsOverride == 3 && reset.BoreInches == 0.5f &&
            reset.Length == 5f && reset.Grade == 2,
            "reset placement clears only offsets/yaw and keeps gun fitting and grade");
        var resetGun = ConstructorPlacementTools.ResetGunFitting(source);
        Check.That(resetGun.CaliberOverride is null && resetGun.BarrelsOverride is null &&
            resetGun.BoreInches == 0f && resetGun.Length is null &&
            resetGun.OffsetX == 5f && resetGun.YawOffset == 45f && resetGun.Grade == 2,
            "reset gun fitting clears only gun overrides and keeps placement and grade");
        var parts = new Dictionary<string, OpenUad.Core.ShipDesign.PlacedPart>
        {
            ["m1"] = source,
            ["m2"] = new("m2", "gun_a", 1f, 1) { BoreInches = 0.1f, Length = 2f, OffsetX = 3f },
            ["m3"] = new("m3", "gun_b"),
        };
        int changed = ConstructorPlacementTools.ApplyGunFittingToSameType(parts, "m1");
        Check.That(changed == 1 && parts["m2"].CaliberOverride == 12f && parts["m2"].BarrelsOverride == 3 &&
            parts["m2"].BoreInches == 0.5f && parts["m2"].Length == 5f && parts["m2"].OffsetX == 3f &&
            parts["m3"].CaliberOverride is null && ConstructorPlacementTools.ApplyGunFittingToSameType(parts, "missing") == 0,
            "apply gun fitting clones overrides to same-part mounts only and ignores missing sources");
        var sideDrag = ConstructorPlacementTools.ScreenDragToPlacementDelta(10f, 0f, MathF.PI, 26f);
        var depthDrag = ConstructorPlacementTools.ScreenDragToPlacementDelta(0f, -10f, MathF.PI, 26f);
        Check.That(MathF.Abs(sideDrag.X) < 0.001f && sideDrag.Y > 0.6f &&
            depthDrag.X > 0.6f && MathF.Abs(depthDrag.Y) < 0.001f,
            "screen drag projects onto deck X/Z axes from the current orbit camera");
        var clamped = ConstructorPlacementTools.OffsetPart(
            new OpenUad.Core.ShipDesign.PlacedPart("m4", "gun_a") { OffsetX = 59.9f, OffsetZ = 179.9f, OffsetY = 2f, YawOffset = 15f },
            new Vector2(5f, 5f));
        var clampedLow = ConstructorPlacementTools.OffsetPart(
            new OpenUad.Core.ShipDesign.PlacedPart("m5", "gun_a") { OffsetX = -59.9f, OffsetZ = -179.9f },
            new Vector2(-5f, -5f));
        Check.That(clamped.OffsetX == 60f && clamped.OffsetZ == 180f && clamped.OffsetY == 2f && clamped.YawOffset == 15f &&
            clampedLow.OffsetX == -60f && clampedLow.OffsetZ == -180f,
            "drag placement clamps offsets to constructor ranges while preserving other transform fields");
        var lifted = ConstructorPlacementTools.AdjustPart(source,
            Vector2.Zero, ConstructorPlacementTools.ScreenDragToHeightDelta(-10f, 26f),
            ConstructorPlacementTools.ScreenDragToYawDelta(20f));
        var settled = ConstructorPlacementTools.AdjustPart(lifted, Vector2.Zero, -100f, 500f);
        Check.That(lifted.OffsetY > 1f && lifted.YawOffset > 45f && lifted.OffsetX == 5f &&
            settled.OffsetY == -30f && settled.YawOffset == 180f,
            "shift-drag height and ctrl-drag yaw deltas clamp vertical/rotation placement");
        string previous = Loc.Language;
        try
        {
            foreach (string lang in new[] { "de", "fr", "es" })
            {
                Loc.Language = lang;
                Check.That(Loc.T("constructor.resetPlacement", "Reset placement") != "Reset placement" &&
                    Loc.T("constructor.resetGun", "Reset gun") != "Reset gun" &&
                    Loc.T("constructor.applyGun", "Apply gun to same type") != "Apply gun to same type",
                    $"{lang} constructor placement/fitting tool labels are translated");
            }
        }
        finally
        {
            Loc.Language = previous;
        }
    }

    [Test]
    public void GunFittingDialogEditsValuesAndLocalizes()
    {
        var gun = new OpenUad.Core.ShipDesign.PlacedPart("m1", "gun_a", 8f, 2)
        {
            BoreInches = 0.2f, Length = -3f,
        };
        var dialog = new GunFittingDialog(gun, null);
        Check.That(MathF.Abs(dialog.Caliber - 8f) < 0.001f && dialog.Barrels == 2 &&
            MathF.Abs(dialog.Bore - 0.2f) < 0.001f && MathF.Abs(dialog.Length + 3f) < 0.001f,
            "gun fitting dialog initializes from mounted gun overrides");
        dialog.Caliber = 12.5f;
        dialog.Barrels = 3;
        dialog.Bore = 0.5f;
        dialog.Length = 4f;
        Check.That(MathF.Abs(dialog.Caliber - 12.5f) < 0.001f && dialog.Barrels == 3 &&
            MathF.Abs(dialog.Bore - 0.5f) < 0.001f && MathF.Abs(dialog.Length - 4f) < 0.001f,
            "gun fitting dialog exposes edited values");
        string previous = Loc.Language;
        try
        {
            Loc.Language = "de";
            var localized = new GunFittingDialog(gun, null);
            Check.That(localized.Title.Contains("Waffenabstimmung") && localized.OkButtonText != "Apply fitting",
                "gun fitting dialog title and apply button localize");
        }
        finally
        {
            Loc.Language = previous;
        }
    }

    [Test]
    public void MissionFlagsDefineDistinctDeterministic3DTokens()
    {
        var union = MissionFlags.StripesFor("union");
        var confederacy = MissionFlags.StripesFor("confederacy");
        Check.That(union.Count == 3 && confederacy.Count == 3 && !union.SequenceEqual(confederacy),
            "union and confederacy get distinct three-stripe flag tokens");
        Check.That(MissionFlags.DisplayName("confederacy") == "Confederacy" &&
            MissionFlags.DisplayName("custom_flag") == "Custom Flag", "flag tokens get readable labels");
        Check.That(MissionFlags.VerticalStripes("france") && !MissionFlags.VerticalStripes("germany"),
            "known flags choose vertical or horizontal stripe orientation");
        var first = MissionFlags.StripesFor("custom_flag");
        var second = MissionFlags.StripesFor("custom_flag");
        Check.That(first.Count == 3 && first.SequenceEqual(second) && !first.SequenceEqual(MissionFlags.StripesFor("other_flag")),
            "unknown flag tokens get a stable deterministic palette distinct by token");
        string folder = Directory.CreateTempSubdirectory("openuad-flag-textures-").FullName;
        try
        {
            var image = Image.CreateEmpty(2, 1, false, Image.Format.Rgba8);
            image.Fill(Colors.Red);
            image.SavePng(Path.Combine(folder, "BritainJack.png"));
            var exact = Image.CreateEmpty(3, 1, false, Image.Format.Rgba8);
            exact.Fill(Colors.Blue);
            exact.SavePng(Path.Combine(folder, "spain.png"));
            var directories = new[] { folder };
            string? jackPath = MissionFlags.ResolveTexturePath("britain", directories);
            string? exactPath = MissionFlags.ResolveTexturePath("spain", directories);
            Check.That(jackPath is not null && jackPath.EndsWith("BritainJack.png", StringComparison.OrdinalIgnoreCase) &&
                exactPath is not null && exactPath.EndsWith("spain.png", StringComparison.OrdinalIgnoreCase) &&
                MissionFlags.ResolveTexturePath("unknown", directories) is null,
                "flag texture lookup resolves naval jack/exact vanilla files case-insensitively and leaves unknown tokens for fallback");
            var texture = MissionFlags.TryLoadTexture("britain", directories);
            Check.That(texture is not null && texture.GetWidth() == 2 && texture.GetHeight() == 1,
                "vanilla flag texture loads through Godot image decoding");
            string emptyDir = Path.Combine(folder, "empty");
            Directory.CreateDirectory(emptyDir);
            Check.That(MissionFlags.ResolveTexturePath("britain", new[] { emptyDir }) is null &&
                MissionFlags.TryLoadTexture("britain", new[] { emptyDir }) is null &&
                MissionFlags.DefaultDirectories(folder).Contains(Path.Combine(folder, "Flags")),
                "missing vanilla flag folders safely fall back to codrawn tokens and expose install flag paths");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public void MissionFlagsResolveTableAliasesAndGovernmentVariants()
    {
        Check.That(MissionFlags.GovernmentTag(0, 0) == "Monarchy" &&
            MissionFlags.GovernmentTag(1, 2) == "Monarchy" &&
            MissionFlags.GovernmentTag(2, 4) == "Communists" &&
            MissionFlags.GovernmentTag(2, 1) == "Fascists" &&
            MissionFlags.GovernmentTag(2, 2) == "Democracy",
            "government kind and party map to vanilla flag table government keys");
        string folder = Directory.CreateTempSubdirectory("openuad-flag-table-").FullName;
        try
        {
            string flagsDir = Path.Combine(folder, "Flags");
            Directory.CreateDirectory(flagsDir);
            File.WriteAllText(Path.Combine(folder, "flags.csv"),
                "# comment row\n" +
                "@name,civilFlag,navalFlag,civilGovFlags,navalGovFlags\n" +
                "netherlands,dutch.png,dutchNaval.png,\"Monarchy(dutch.png), Fascists(dutchFascist.png), Communists(dutchCommunist.png), Democracy(dutch.png)\"," +
                "\"Monarchy(dutchNaval.png), Fascists(dutchFascistNaval.png), Communists(dutchNaval.png), Democracy(dutchNaval.png)\"\n");
            foreach (string name in new[] { "dutch.png", "dutchNaval.png", "dutchFascistNaval.png" })
                File.WriteAllBytes(Path.Combine(flagsDir, name), Array.Empty<byte>());
            var directories = MissionFlags.DefaultDirectories(folder);
            string? alias = MissionFlags.ResolveTexturePath("netherlands", directories);
            string? fascist = MissionFlags.ResolveTexturePath("netherlands", directories, "Fascists");
            string? fallbackGov = MissionFlags.ResolveTexturePath("netherlands", directories, "Communists");
            Check.That(alias is not null && alias.EndsWith("dutchNaval.png", StringComparison.OrdinalIgnoreCase),
                "flags.csv maps an alias token to its default naval jack file");
            Check.That(fascist is not null && fascist.EndsWith("dutchFascistNaval.png", StringComparison.OrdinalIgnoreCase),
                "flags.csv selects the government-specific naval variant");
            Check.That(fallbackGov is not null && fallbackGov.EndsWith("dutchNaval.png", StringComparison.OrdinalIgnoreCase),
                "missing government variant falls back to the default naval file");
            var table = MissionFlags.ParseFlagTable(File.ReadLines(Path.Combine(folder, "flags.csv")));
            Check.That(table.TryGetValue("netherlands", out var entry) &&
                entry.CivilGovernment.TryGetValue("Democracy", out var democracy) && democracy == "dutch.png" &&
                entry.NavalGovernment.TryGetValue("Fascists", out var fascists) && fascists == "dutchFascistNaval.png",
                "flag table parser keeps quoted government override maps");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public void TaskForceAndBlockadeDynamicLabelsLocalize()
    {
        string previous = Loc.Language;
        try
        {
            Loc.Language = "en";
            Check.That(Loc.Format("taskforces.sailMessage", "{0} sails for {1}.", "TF 1", "North Sea") ==
                "TF 1 sails for North Sea." && Loc.T("taskforces.cannotReturn", "Cannot return.") == "Cannot return.",
                "English task-force dynamic strings use their fallback text");
            Loc.Language = "de";
            Check.That(Loc.Format("taskforces.sailMessage", "{0} sails for {1}.", "TF 1", "Nordsee") ==
                "TF 1 segelt nach Nordsee." &&
                Loc.Format("taskforces.underway", "under way to {0} ({1} legs, next {2} mo)", "Nordsee", 2, 1) ==
                "unterwegs nach Nordsee (2 Etappen, nächste 1 Mon.)" &&
                Loc.Format("taskforces.minePolygonSuffix", " (polygon {0} pts)", 4) == " (Polygon 4 Punkte)" &&
                Loc.Format("taskforces.powerVs", "{0} vs {1}", "10", "5") == "10 gegen 5",
                "German task-force summary, route and minefield labels localize");
            Loc.Language = "fr";
            Check.That(Loc.T("taskforces.cannotReturn", "Cannot return.") == "Impossible de rentrer." &&
                Loc.Format("taskforces.formed", "Formed {0}.", "TF 1") == "TF 1 formé." &&
                Loc.Format("taskforces.canalOpens", "opens {0}", 1905) == "ouvre en 1905",
                "French task-force action and canal labels localize");
            Loc.Language = "es";
            Check.That(Loc.T("taskforces.blockadeEnded", "ended") == "finalizado" &&
                Loc.Format("taskforces.moved", "{0} moved to {1}.", "A", "B") == "A trasladado a B." &&
                Loc.Format("taskforces.allianceBloc", " (alliance bloc: {0})", "A, B").Contains("bloque de alianza"),
                "Spanish task-force and blockade labels localize");
        }
        finally
        {
            Loc.Language = previous;
        }
    }

    private static IEnumerable<Button> Buttons(Node root) =>
        root.GetChildren().SelectMany(Descendants).OfType<Button>();

    private static IEnumerable<Node> Descendants(Node node)
    {
        foreach (Node child in node.GetChildren())
        {
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }
}
