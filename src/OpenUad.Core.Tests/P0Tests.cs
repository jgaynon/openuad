using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenUad.Core;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core.Tests;

internal static class P0Tests
{
    public static IEnumerable<(string Name, Action Body)> All()
    {
        yield return ("Budget sliders and shipyard development change the economy and finish over time", BudgetsAndShipyard);
        yield return ("Research priorities cap at three and researched technologies unlock hulls and parts", ResearchPrioritiesAndUnlocks);
        yield return ("Fleet management: roles, priority, mothball, scrap, repair, refit, ports and order cancel", FleetManagement);
        yield return ("Diplomacy: actions, alliances, calls to arms, reparations and AI relations", Diplomacy);
        yield return ("Politics: elections, revolution, unbounded unrest ends or changes government, campaign end", Politics);
        yield return ("Events: interactive choices apply effects, persist and fire once", Events);
        yield return ("Provinces: transfer, naval invasion, land battle and revolt change ownership", Provinces);
        yield return ("Battle types parse delay, withdraw, escalation, reinforcement and TaskForce rows", BattleTypes);
        yield return ("Encounter delay and withdraw end the offer with the expected consequences", EncounterChoices);
        yield return ("Saving and loading keeps budgets, designs, diplomacy, events, provinces and outcome", SaveRoundTrip);
    }

    private static ParamStore Params(params (string Key, string Value)[] values)
    {
        var d = new Dictionary<string, string>();
        foreach (var (k, v) in values) d[k] = v;
        return new ParamStore(d);
    }

    private static CampaignSimulation Sim(ParamStore? p = null, bool humanProvince = true, bool aiProvince = true)
    {
        var sim = new CampaignSimulation(1900, CampaignDifficulty.Normal, p ?? new ParamStore(new Dictionary<string, string>()))
        {
            BattleRules = FleetBattleTests.Rules(),
            BattleRangeMeters = 3000f,
        };
        var player = new NationState("a", "Nation A", true, 10_000_000, 1_200_000);
        var rival = new NationState("b", "Nation B", false, 10_000_000, 1_200_000);
        sim.Nations.AddRange(new[] { player, rival });
        if (humanProvince) sim.Provinces.Add(new ProvinceState("pa", "a", 1_000_000, 2f) { AnnualIncome = 250_000, HasPort = true });
        if (aiProvince) sim.Provinces.Add(new ProvinceState("pb", "b", 1_000_000, 2f) { AnnualIncome = 250_000, HasPort = true });
        sim.Relations.Add(new DiplomaticRelation("a", "b") { Tension = 10f });
        return sim;
    }

    private static FleetShip Ship(string name, float tonnage = 30_000f) =>
        FleetBattleTests.Ship(name, 0, 14f, 2f, 8f) with
        {
            Spec = FleetBattleTests.Ship(name, 0, 14f, 2f, 8f).Spec with { Tonnage = tonnage },
            DesignCost = 1_000_000f,
            Blueprint = new ShipBlueprint(name, "hull_a", tonnage, 20f, new ArmorScheme(BeltInches: 8f), Array.Empty<string>(),
                new[] { new PlacedPart("m1", "gun_a") }),
        };

    private static void BudgetsAndShipyard()
    {
        var sim = Sim(Params(("tech_budget_max", "50"), ("shipyard_dev_min_amount_tons", "500"),
            ("shipyard_dev_max_amount_tons", "4000"), ("shipyard_dev_min_time_months", "6"), ("shipyard_dev_max_time_months", "24"),
            ("shipyard_dev_cost", "10"), ("shipyard_cancel_built_penalty", "0.5")));
        var player = sim.Nations[0];
        double beforeTech = EconomyEngine.ComputeMonthlyBreakdown(player, sim.Params).TechExpense;
        Assert(sim.SetTechBudget(player, 30f) && player.TechBudgetPercent == 30f, "tech budget set");
        double afterTech = EconomyEngine.ComputeMonthlyBreakdown(player, sim.Params).TechExpense;
        Assert(afterTech > beforeTech, "higher tech budget costs more");
        Assert(sim.SetTrainingBudget(player, 0.5f) && player.TrainingBudgetPercent == 50f, "training budget set");
        double beforeTr = EconomyEngine.ComputeMonthlyBreakdown(player, sim.Params).TransportExpense;
        Assert(sim.SetTransportBudget(player, 0.8f) && Math.Abs(player.TransportCapacityBudget - 0.8f) < 1e-5, "transport budget set");
        double afterTr = EconomyEngine.ComputeMonthlyBreakdown(player, sim.Params).TransportExpense;
        Assert(afterTr > beforeTr, "transport investment raises its monthly cost");
        Assert(!sim.TryStartShipyardDevelopment(player, 100f, 6, out _), "below minimum amount rejected");
        Assert(sim.TryStartShipyardDevelopment(player, 2000f, 10, out string? problem), $"shipyard starts: {problem}");
        Assert(!sim.TryStartShipyardDevelopment(player, 2000f, 10, out _), "no second scheme while running");
        Assert(sim.ShipyardExpansionMonthsLeft(player) == 10, "ten months scheduled");
        double expense = EconomyEngine.ComputeMonthlyBreakdown(player, sim.Params).ShipyardExpense;
        Assert(expense > 0, "shipyard development costs monthly");
        float sizeBefore = sim.ShipyardSize(player);
        for (int i = 0; i < 10; i++) { sim.NextTurn(); player = sim.Nations[0]; }
        Assert(sim.ShipyardExpansionMonthsLeft(player) == 0 && sim.ShipyardSize(player) > sizeBefore, "shipyard expands on completion");
        Assert(sim.TryStartShipyardDevelopment(player, 1000f, 6, out _), "a second scheme starts");
        sim.NextTurn();
        Assert(sim.CancelShipyardDevelopment(player, out float retained) && retained > 0, "cancel retains built tons");
        Assert(sim.ShipyardExpansionMonthsLeft(player) == 0, "cancelled scheme clears");
    }

    private static void ResearchPrioritiesAndUnlocks()
    {
        var data = new LoadedGameData(new Dictionary<string, CsvTable>
        {
            ["technologies"] = UadCsvParser.ParseVanilla("technologies",
                System.Text.Encoding.UTF8.GetBytes("@name,type,year,effect,component\n" +
                "hull_t,hulls,1890,\"unlock(hull_a)\",\n" +
                "part_t,parts,1890,\"unlockpart(part_x)\",\n" +
                "engine_t,engines,1890,\"hp(30), unlock(hull_b)\",main_engine_1\n"), "technologies"),
        }, new ParamStore(new Dictionary<string, string>()), Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        var unlocks = DesignUnlocks.FromGameData(data);
        var nation = new NationState("a", "A", true, 0, 0);
        nation.Technologies.Add(new TechState("hull_t", "hulls", 1890, 1, progress: 100f));
        nation.Technologies.Add(new TechState("part_t", "parts", 1890, 1, progress: 0f));
        nation.Technologies.Add(new TechState("engine_t", "engines", 1890, 1, progress: 100f));
        Assert(unlocks.IsHullUnlocked(nation, "hull_a") && unlocks.IsHullUnlocked(nation, "hull_b") && !unlocks.IsHullUnlocked(nation, "hull_c"),
            "hull unlocks follow researched technologies");
        Assert(!unlocks.IsPartUnlocked(nation, "part_x"), "unresearched unlockpart stays locked");
        Assert(unlocks.IsPartUnlocked(nation, "main_engine_1"), "component technology unlocks its component");
        nation.Technologies[1].Progress = 100f;
        Assert(unlocks.IsPartUnlocked(nation, "part_x"), "research unlocks the part");
        var tech = DesignUnlocks.TechForNation(data, nation, new[] { "main_engine_1" });
        Assert(tech.HpPerTon == 30f && tech.Effects.Count >= 0, "design tech comes from researched technologies");

        var sim = Sim();
        var player = sim.Nations[0];
        Assert(sim.ToggleResearchPriority(player, "hulls") && sim.ToggleResearchPriority(player, "guns") &&
            sim.ToggleResearchPriority(player, "engines"), "three priorities set");
        Assert(sim.ToggleResearchPriority(player, "armor") && player.PriorityTechTypes.Count == 3 &&
            !player.PriorityTechTypes.Contains("hulls") && player.PriorityTechTypes.Contains("armor"),
            "a fourth priority evicts the oldest");
        Assert(sim.ToggleResearchPriority(player, "guns") && !player.PriorityTechTypes.Contains("guns"), "priority toggles off");
        Assert(sim.SavePlayerDesign(player, Ship("Design 1").Blueprint!), "design saved");
        Assert(player.Designs.Count == 1 && sim.DeletePlayerDesign(player, "Design 1") && player.Designs.Count == 0, "design deleted");
    }

    private static void FleetManagement()
    {
        var sim = Sim(Params(("scrap_income_rate", "0.1"), ("refit_cost_fraction", "0.2"), ("refit_months", "1")));
        var player = sim.Nations[0];
        var own = Ship("Own") with { Condition = 0.5f };
        var imported = Ship("Imported") with
        {
            ImportedState = new SavedVesselState(SavedVesselStatus.InPort, null, "pa", null, "port1", null, 0f)
            { DesignCost = 1_000_000f, CrewPercent = 1f, CrewTraining = 0f },
        };
        player.Fleet.AddRange(new[] { own, imported });
        Assert(sim.SetShipRole(player, own, 2, out _) && CampaignSimulation.RoleOf(player.Fleet[0]) == 2, "role set");
        Assert(sim.SetShipRepairPriority(player, own, 3, out _) && player.Fleet[0].RepairPriority == 3, "priority set");
        Assert(sim.ToggleMothball(player, own, out _) && player.Fleet[0].Mothballed && !sim.IsDeployable(player.Fleet[0]),
            "own ship mothballed and not deployable");
        Assert(sim.ToggleMothball(player, own, out _) && !player.Fleet[0].Mothballed, "own ship reactivated");
        double cashBeforeScrap = player.Cash;
        Assert(sim.ScrapShip(player, player.Fleet[0], out _) && player.Fleet.Count == 1 &&
            Math.Abs(player.Cash - (cashBeforeScrap + 100_000)) < 1, "scrap refunds a share of the price");

        // Repair an imported ship.
        Assert(sim.OrderRepair(player, player.Fleet[0], out _), "repair ordered");
        Assert(player.Fleet[0].ImportedState!.Status == SavedVesselStatus.Repairing, "status repairing");
        for (int i = 0; i < 40 && player.Fleet[0].ImportedState!.Status == SavedVesselStatus.Repairing; i++) sim.NextTurn();
        Assert(player.Fleet[0].ImportedState!.Status == SavedVesselStatus.InPort, "repair completes");

        // Refit an own ship to a new design.
        var target = Ship("Target") with
        {
            Spec = Ship("Target").Spec with { MaxSpeedKnots = 25f },
            Blueprint = Ship("Target").Blueprint! with { DesignSpeedKnots = 25f },
        };
        player.Fleet.Add(Ship("ToRefit") with { Blueprint = Ship("ToRefit").Blueprint! with { DesignSpeedKnots = 18f } });
        var refit = player.Fleet[^1];
        double beforeRefit = player.Cash;
        Assert(sim.BeginRefit(player, refit, target, out float refitCost, out string? why) && refitCost > 0 &&
            player.Cash < beforeRefit && player.Fleet[^1].Refitting, $"refit starts: {why}");
        Assert(sim.SetRefitPaused(player, player.Fleet[^1], true, out _) && sim.SetRefitPaused(player, player.Fleet[^1], false, out _), "pause toggles");
        for (int i = 0; i < 40 && player.Fleet[^1].Refitting; i++) sim.NextTurn();
        Assert(!player.Fleet[^1].Refitting && player.Fleet[^1].Spec.MaxSpeedKnots == 25f, "refit applies target spec");

        // Imported ship change port.
        sim.ImportedPorts = new[] { new SavedPort("port1", "pa", 0, 0, 0, 0, false, 0) { SeaAreaId = "sea" } };
        Assert(sim.TryChangeShipPort(player, player.Fleet[0], "port1", out string? portProblem), $"port change: {portProblem}");

        // Shipyard order cancel.
        Assert(sim.TryOrderShip(player, Ship("Order"), 1000), "order placed");
        double cashOrder = player.Cash;
        Assert(sim.CancelShipyardOrder(player, 0, out double refund) && refund == 500 && Math.Abs(player.Cash - (cashOrder + 500)) < 1 && player.Shipyard.Count == 0,
            "order cancellation refunds half");
    }

    private static void Diplomacy()
    {
        var sim = Sim(Params(("improve_relations_chance", "1"), ("increase_tension_chance", "1"),
            ("cancel_alliance_chance", "1"), ("peace_treaty_chance", "1"), ("peace_min_vp_difference", "1000")));
        var player = sim.Nations[0]; var rival = sim.Nations[1];
        var rel = sim.Relations[0];
        rel.Tension = 20f;
        Assert(sim.TakeDiplomaticAction(rel, DiplomacyAction.ImproveRelations) is { Success: true }, "improve relations succeeds");
        Assert(rel.Tension > 20f && player.Reputation > 0 && rel.ActionCooldowns[(int)DiplomacyAction.ImproveRelations] > 0, "tension and reputation rose, cooldown set");
        Assert(!sim.TakeDiplomaticAction(rel, DiplomacyAction.ImproveRelations).Success, "second action in the month refused");
        sim.NextTurn();
        rel.Tension = 60f;
        Assert(sim.TakeDiplomaticAction(rel, DiplomacyAction.ProposeAlliance) is { Success: true } && rel.IsAlliance, "alliance formed");
        sim.NextTurn();
        Assert(sim.TakeDiplomaticAction(rel, DiplomacyAction.CancelAlliance) is { Success: true } && !rel.IsAlliance, "alliance cancelled");
        sim.NextTurn();
        rel.Tension = -96f;
        Assert(sim.TakeDiplomaticAction(rel, DiplomacyAction.IncreaseTension) is { Success: true } && rel.AtWar, "tension reaches breaking point and declares war");
        Assert(!sim.TakeDiplomaticAction(rel, DiplomacyAction.CancelAlliance).Success, "cannot cancel alliance at war");
        // Peace with reparations.
        rel.WarMonths = 2;
        rel.VictoryPointsA = 20_000f; rel.VictoryPointsB = 0f;
        double playerCash = player.Cash, rivalCash = rival.Cash;
        Assert(sim.TryResolvePeaceOffer(rel, accept: false, out _), "declining is possible");
        rel.PeaceOfferCooldownTurns = 0;
        Assert(sim.TryResolvePeaceOffer(rel, accept: true, out _, demandReparations: true) && !rel.AtWar &&
            player.Cash > playerCash && rival.Cash < rivalCash && sim.Provinces.Single(p => p.Id == "pb").ControllerId == "a",
            "peace with reparations transfers cash and a province");

        // Call to arms: human's ally enters a war and asks the player.
        var callSim = Sim();
        var human = callSim.Nations[0]; var b = callSim.Nations[1];
        var ally = new NationState("c", "Nation C", false, 1000, 1000);
        callSim.Nations.Add(ally);
        callSim.Relations.Add(new DiplomaticRelation("a", "c") { IsAlliance = true, Tension = 60f });
        callSim.Relations.Add(new DiplomaticRelation("b", "c") { AtWar = true, Tension = -100f });
        // An AI ally's war with the player's enemy triggers a call when war is declared with the player's ally.
        var enemyRel = callSim.FindRelation("a", "c")!;
        callSim.Relations.Add(new DiplomaticRelation("a", "b") { Tension = 10f });
        var warRel = new DiplomaticRelation("c", "a") { Tension = -100f };
        // Use ResolveCallToArms directly through a formed call.
        callSim.CallToArms.Add(new AllianceCallToArms("c", "b", 5));
        Assert(callSim.ResolveCallToArms(callSim.CallToArms[0], accept: true, out string message) &&
            callSim.FindRelation("a", "b") is { AtWar: true }, $"call to arms joins: {message}");

        // AI diplomacy: a hostile AI with an active personality declares war.
        var aiSim = Sim(Params(("event_chance_happen_one", "0")));
        aiSim.Nations[1].Personality = new AiPersonality("test", 3f, 0.5f) { Action = 5f };
        aiSim.Relations[0].Tension = -90f;
        for (int t = 0; t < 100 && !aiSim.Relations[0].AtWar; t++) aiSim.NextTurn();
        Assert(aiSim.Relations[0].AtWar, "AI diplomacy pushed tension to war");
    }

    private static void Politics()
    {
        // Elections change the governing party when a democracy's share shifts.
        var sim = Sim(Params(("election_period_months", "12")));
        var player = sim.Nations[0];
        player.Government = 2; player.MainParty = 0; player.LastElectionsTurn = 0;
        player.PartyShares = new[] { 0.1f, 0.1f, 0.1f, 0.1f, 0.6f };
        for (int t = 0; t < 12; t++) sim.NextTurn();
        Assert(player.LastElectionsTurn == 12 && player.MainParty == 4, $"elections moved the main party: {player.MainParty}");

        // Revolution with high reputation keeps the admiral and penalises funds.
        var rev = Sim(Params(("naval_prestige_vs_unrest_threshold", "25"), ("goverment_changed_naval_funds_penalty", "0.5")));
        var p2 = rev.Nations[0];
        p2.Unrest = 100f; p2.Reputation = 50f;
        rev.NextTurn();
        Assert(rev.Outcome is null && p2.Unrest == 0f && p2.GovernmentChangePenalty > 0f, "high reputation survives a revolution with a penalty");
        // Low reputation ends the campaign.
        var rev2 = Sim(Params(("naval_prestige_vs_unrest_threshold", "25")));
        rev2.Nations[0].Unrest = 100f; rev2.Nations[0].Reputation = 0f;
        rev2.NextTurn();
        Assert(rev2.Outcome is { Reason: CampaignEndReason.HighUnrest, PlayerWon: false }, "low reputation revolution ends the campaign");

        // Campaign end: bankruptcy, defeat, retirement, sole survivor.
        var bankrupt = Sim(); bankrupt.Nations[0].Cash = -1e15; bankrupt.NextTurn();
        Assert(bankrupt.Outcome is { Reason: CampaignEndReason.TotalBankrupt }, "bankruptcy ends the campaign");
        var defeated = Sim(humanProvince: false);
        defeated.Provinces.Add(new ProvinceState("lost", "b", 1000) { PreviousOwner = "a", AnnualIncome = 1000 });
        defeated.NextTurn();
        Assert(defeated.Outcome is { Reason: CampaignEndReason.TotalDefeat }, "losing every province ends the campaign");
        var retire = new CampaignSimulation(1964, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string>()));
        retire.Nations.Add(new NationState("a", "A", true, 1000, 1000));
        retire.RestoreTurn(11);
        retire.NextTurn();
        Assert(retire.Outcome is { Reason: CampaignEndReason.Retirement }, "retirement year ends the campaign");
        var win = Sim(aiProvince: true);
        win.Nations[1].IsDisabled = true;
        win.NextTurn();
        Assert(win.Outcome is { Reason: CampaignEndReason.Victory, PlayerWon: true }, "the last standing major wins");
    }

    private static void Events()
    {
        var data = new LoadedGameData(new Dictionary<string, CsvTable>
        {
            ["events"] = UadCsvParser.ParseVanilla("events",
                System.Text.Encoding.UTF8.GetBytes("@name,enabled,type,chance,param,money,budget,wealth,relation,reputation,respect,text\n" +
                "ev1,,event,100,peace,10,0,0,5,2,1,\"Event one\"\n" +
                "ev1_a,,answer,1,,,0,0,10,3,2,\"Brave choice\"\n" +
                "ev1_b,,answer,1,,,0,0,-5,-2,-1,\"Cautious choice\"\n"), "events"),
        }, Params(("event_chance_happen_one", "100")), Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        var sim = Sim(Params(("event_chance_happen_one", "100")));
        sim.ConfigureEvents(data);
        var player = sim.Nations[0];
        double cashBefore = player.Cash;
        Assert(sim.BeginInteractiveTurn() is { } first, "turn completes without blocking on the event");
        var pending = sim.PendingPlayerEvent;
        Assert(pending is not null && pending.EventId == "ev1" && pending.Answers.Count == 2, "interactive event is pending with answers");
        Assert(sim.AnswerEvent(pending!.Id, "ev1_a", out string message) && sim.PendingPlayerEvent is null, $"answer applied: {message}");
        Assert(player.Cash > cashBefore && player.Reputation > 0, "money and reputation effects applied");
        Assert(player.UsedEvents.Contains("ev1"), "event marked used");
        sim.NextTurn();
        Assert(sim.PendingPlayerEvent is null, "non-interactive turns auto-resolve events");

        var folder = Directory.CreateTempSubdirectory("openuad-event-").FullName;
        try
        {
            var path = Path.Combine(folder, "event.openuad");
            var sim2 = Sim(Params(("event_chance_happen_one", "100")));
            sim2.ConfigureEvents(data);
            sim2.BeginInteractiveTurn();
            OpenUadCampaignSave.Write(path, sim2);
            var loaded = OpenUadCampaignSave.Read(path, sim2.Params, sim2.BattleRules);
            Assert(loaded.PendingPlayerEvent is { EventId: "ev1" } loadedEvent && loadedEvent.Answers.Count == 2, "pending event survives a save");
            Assert(loaded.AnswerEvent(loaded.PendingPlayerEvent!.Id, "ev1_b", out _) && loaded.PendingPlayerEvent is null, "loaded event can be answered");
        }
        finally { Directory.Delete(folder, true); }
    }

    private static void Provinces()
    {
        var sim = Sim(Params(("invasion_tonnage_per_development", "1000")));
        var player = sim.Nations[0]; var rival = sim.Nations[1];
        var loc = sim.Provinces.First(p => p.Id == "pb");
        // Transfer moves income.
        double beforeA = player.StateBudget, beforeB = rival.StateBudget;
        Assert(sim.TransferProvince(loc, player, rival, "test"), "province transferred");
        Assert(loc.ControllerId == "a" && player.StateBudget > beforeA && rival.StateBudget < beforeB, "income follows ownership");
        loc.ControllerId = "b"; // reset for invasion
        player.StateBudget = beforeA; rival.StateBudget = beforeB;
        sim.Relations[0].AtWar = true; sim.Relations[0].Tension = -100f;
        player.Fleet.Add(Ship("Invader", 30_000f));
        Assert(!sim.TryStartNavalInvasion(player, rival, "pb", out _) == false, "invasion starts");
        var conquest = sim.ConquestEvents.Single(c => c.Active);
        int duration = conquest.DurationTotal;
        for (int i = 0; i < duration; i++) sim.NextTurn();
        Assert(loc.ControllerId == "a" && !conquest.Active, "naval invasion captures the province");

        // Land battle resolves.
        loc.ControllerId = "b"; loc.PreviousOwner = "b";
        sim.Relations[0].AtWar = true;
        sim.Relations[0].Tension = -100f;
        Assert(sim.TryStartProvinceBattle(player, rival, "pb", out string? why), $"land battle starts: {why}");
        var battle = sim.ProvinceBattles.Single(b => b.Active);
        for (int i = 0; i < 12 && loc.ControllerId == "b"; i++) sim.NextTurn();
        Assert(loc.ControllerId == "a", "land battle captured the province");

        // Revolt after conquest: set chance 1 and cooldown 0.
        var prov = sim.Provinces.First(p => p.Id == "pb");
        prov.ControllerId = "b"; prov.Claimant = "b"; prov.PreviousOwner = "b";
        // Prepare rebellion in a fresh sim where the province belongs to player and claimant is rival.
        var revolt = Sim(humanProvince: true, aiProvince: false);
        var rProv = revolt.Provinces[0];
        rProv.ControllerId = "a"; rProv.PreviousOwner = "a"; rProv.Claimant = "b"; rProv.HasPort = true;
        rProv.AnnualIncome = 1000; rProv.RevoltChance = 1f; rProv.RevoltCooldown = 0;
        revolt.Nations[1].StateBudget = 1_000_000;
        for (int i = 0; i < 20 && !revolt.ProvinceBattles.Any(b => b.Active && b.ProvinceId == rProv.Id); i++) revolt.NextTurn();
        Assert(revolt.ProvinceBattles.Any(b => b.Active && b.ProvinceId == rProv.Id), "revolt starts a land battle");
    }

    private static void BattleTypes()
    {
        var data = new LoadedGameData(new Dictionary<string, CsvTable>
        {
            ["battleTypeEx"] = UadCsvParser.ParseVanilla("battleTypeEx",
                System.Text.Encoding.UTF8.GetBytes("@name,BattleType,ProbabilityWeight,ShipTypesAttacker,ShipTypesDefender,MinShipsAttacker,MaxShipsAttacker,MinShipsDefender,MaxShipsDefender,EngageDistanceMin,EngageDistanceMax,NeedSwap,ObjectivesAttacker,ObjectivesDefender,Disabled,BattleDuration,MinTRAttacker,MaxTRAttacker,MinTRDefender,MaxTRDefender,MaxDuration,CanDelayAttacker,CanDelayDefender,CanWithdrawAttacker,CanWithdrawDefender,EscalationChanceAttacker,EscalationChanceDefender,WithdrawChanceAttacker,WithdrawChanceDefender,ReinforcementGroupAttacker,ReinforcementGroupDefender,AttackerTitle,AttackerText,DefenderTitle,DefenderText\n" +
                "task,TaskForce,10,\"bb, dd(1;2)\",\"bb, dd(1;2)\",1,2,1,2,7000,9000,1,sink,sink,,3600,0,0,0,0,3,TRUE,,TRUE,,25,35,0,0,\"dd(1;2)\",\"ca(0;1)\",t1,t2,t3,t4\n"), "battleTypeEx"),
        }, Params(), Array.Empty<string>(), Array.Empty<DataDiagnostic>());
        var types = CampaignBattleType.FromGameData(data);
        Assert(types.Count == 1 && types[0].Id == "task" && types[0].Kind == CampaignBattleKind.TaskForce, "TaskForce rows are staged");
        var t = types[0];
        Assert(t.CanDelayAttacker && !t.CanDelayDefender && t.CanWithdrawAttacker && !t.CanWithdrawDefender, "delay/withdraw flags parsed");
        Assert(MathF.Abs(t.EscalationChanceAttacker - 0.25f) < 1e-5f && MathF.Abs(t.EscalationChanceDefender - 0.35f) < 1e-5f, "escalation chance parsed");
        Assert(t.AttackerCounts.Any(c => c.ShipClass == "dd" && c.Min == 1 && c.Max == 2), "per-class counts parsed");
        Assert(t.AttackerReinforcements.Any(c => c.ShipClass == "dd" && c.Min == 1 && c.Max == 2) &&
            t.DefenderReinforcements.Any(c => c.ShipClass == "ca" && c.Min == 0 && c.Max == 1), "reinforcement groups parsed");
        Assert(t.MaxDuration == 3f && t.AttackerTitle == "t1" && t.DefenderText == "t4", "max duration and titles parsed");
    }

    private static void EncounterChoices()
    {
        var type = new CampaignBattleType("meet", CampaignBattleKind.Battle, 10, new[] { "bb" }, new[] { "bb" },
            1, 1, 1, 1, 6000, 6000, NeedSwap: false)
        {
            CanDelayAttacker = true, CanDelayDefender = true, CanWithdrawAttacker = true, CanWithdrawDefender = true,
            DurationSeconds = 3600, AttackerTitle = "$BattleType_AttackerTitle_test",
        };
        CampaignSimulation Make()
        {
            var sim = Sim(Params(("skip_battle_vp_penalty", "40")));
            sim.BattleTypes = new[] { type };
            sim.Relations[0].AtWar = true; sim.Relations[0].Tension = -100f;
            sim.Nations[0].Fleet.Add(Ship("P"));
            sim.Nations[1].Fleet.Add(Ship("R"));
            return sim;
        }
        var delay = Make();
        var firstTurn = delay.BeginInteractiveTurn();
        var offer = delay.PendingWartimeEncounter;
        Assert(firstTurn is null && offer is not null, "encounter offered");
        Assert(offer!.MissionTitle.Length > 0 && offer.MissionText.Length > 0 && offer.CanDelay && offer.CanWithdraw, "mission text and flags shown");
        string delayed = delay.DelayPendingEncounter();
        Assert(delay.PendingWartimeEncounter is null, $"delay clears the offer: {delayed}");
        Assert(delay.ResumeInteractiveTurn() is { } summary && delay.IsAtTurnBoundary, "turn continues after delay");

        var withdraw = Make();
        withdraw.BeginInteractiveTurn();
        string withdrawn = withdraw.WithdrawPendingEncounter();
        Assert(withdraw.PendingWartimeEncounter is null && withdraw.Relations[0].VictoryPointsB > 0, $"withdraw awards the enemy VP: {withdrawn}");
        withdraw.ResumeInteractiveTurn();
    }

    private static void SaveRoundTrip()
    {
        var folder = Directory.CreateTempSubdirectory("openuad-p0-").FullName;
        try
        {
            string path = Path.Combine(folder, "p0.openuad");
            var sim = Sim(Params(("event_chance_happen_one", "0")));
            var player = sim.Nations[0];
            player.Reputation = 12.5f; player.Government = 2; player.MainParty = 3;
            player.PartyShares = new[] { 0.1f, 0.2f, 0.2f, 0.3f, 0.2f };
            player.ShipyardTons = 12_345f;
            player.ShipyardExpansionMonthsLeft = 4; player.ShipyardExpansionTotalMonths = 6; player.ShipyardExpansionAmount = 500f;
            player.TransportCapacityBudget = 0.4f;
            player.Fleet.Add(Ship("Keeper"));
            sim.Relations[0].IsAlliance = true; sim.Relations[0].ActionCooldowns[0] = 3;
            sim.Provinces[0].RevoltChance = 0.1f; sim.Provinces[0].Claimant = "b"; sim.Provinces[0].AnnualIncome = 77;
            sim.CallToArms.Add(new AllianceCallToArms("b", "a", 2));
            sim.ConquestEvents.Add(new ConquestEvent { AttackerId = "a", DefenderId = "b", ProvinceId = "pb", RequiredTonnage = 5000, DurationTotal = 3 });
            sim.ProvinceBattles.Add(new ProvinceBattle { AttackerId = "a", DefenderId = "b", ProvinceId = "pb", AttackerAdvance = 20 });
            sim.ResolveCallToArms(sim.CallToArms[0], false, out _); // exercises the decline path
            sim.Relations[0].IsAlliance = true;
            player.Reputation = 12.5f;
            Assert(sim.SavePlayerDesign(player, Ship("Persisted").Blueprint!), "design saved");
            OpenUadCampaignSave.Write(path, sim);
            var loaded = OpenUadCampaignSave.Read(path, sim.Params, sim.BattleRules);
            var lp = loaded.Nations[0];
            Assert(lp.Reputation == 12.5f && lp.Government == 2 && lp.MainParty == 3 && Math.Abs(lp.PartyShares[3] - 0.3f) < 1e-6f &&
                lp.ShipyardTons == 12_345f && lp.ShipyardExpansionMonthsLeft == 4 && lp.ShipyardExpansionAmount == 500f &&
                Math.Abs(lp.TransportCapacityBudget - 0.4f) < 1e-6f && lp.Designs.Count == 1,
                $"new nation state survives: rep={lp.Reputation} gov={lp.Government} party={lp.MainParty} share3={lp.PartyShares[3]} ship={lp.ShipyardTons} exp={lp.ShipyardExpansionMonthsLeft}/{lp.ShipyardExpansionAmount} tr={lp.TransportCapacityBudget} designs={lp.Designs.Count}");
            Assert(loaded.Relations[0].IsAlliance && loaded.Relations[0].ActionCooldowns[0] == 3, "relation state survives");
            Assert(loaded.Provinces[0].RevoltChance == 0.1f && loaded.Provinces[0].Claimant == "b", "province state survives");
            Assert(loaded.ConquestEvents.Count == 1 && loaded.ProvinceBattles.Count == 1, "operations survive");
        }
        finally { Directory.Delete(folder, true); }
    }

    private static void Assert(bool cond, string message)
    {
        if (!cond) throw new Exception(message);
    }
}
