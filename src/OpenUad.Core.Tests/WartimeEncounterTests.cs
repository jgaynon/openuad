using OpenUad.Core.Battle;
using OpenUad.Data;

namespace OpenUad.Core.Tests;

internal static class WartimeEncounterTests
{
    internal static IEnumerable<(string, Action)> All()
    {
        yield return ("A wartime turn validates deployment and resolves three encounters in one month", MultipleEncounters);
        yield return ("Reopening a wartime engagement preserves its seed and matches auto-resolve", TacticalAndAuto);
        yield return ("A wartime turn ends without a player decision when fleets cannot meet", NoEncounter);
        yield return ("A Godot campaign turn auto-resolves wars between AI fleets", AiOnlyEncounter);
    }

    private static CampaignSimulation Campaign()
    {
        var campaign = new CampaignSimulation(1900, CampaignDifficulty.Normal,
            new ParamStore(new Dictionary<string, string>()))
        {
            BattleRules = FleetBattleTests.Rules(),
            BattleRangeMeters = 3000f,
        };
        var player = new NationState("player", "Player", true, 1000, 1000);
        var rival = new NationState("rival", "Rival", false, 1000, 1000);
        player.Fleet.Add(FleetBattleTests.Ship("Flagship", 0, 14f, 2f, 8f));
        player.Fleet.Add(FleetBattleTests.Ship("Reserve", 0, 14f, 2f, 8f) with { Condition = 0.5f });
        player.Fleet.Add(FleetBattleTests.Ship("Docked", 0, 14f, 2f, 8f) with { Condition = 0f });
        rival.Fleet.Add(FleetBattleTests.Ship("Rival", 1, 2f, 0.05f, 0.2f));
        campaign.Nations.AddRange(new[] { player, rival });
        campaign.Relations.Add(new DiplomaticRelation(rival.Id, player.Id) { AtWar = true });
        return campaign;
    }

    private static void MultipleEncounters()
    {
        var campaign = Campaign();
        var player = campaign.Nations[0];
        var rival = campaign.Nations[1];
        var secondRival = AddOpponent(campaign, player, "Second Rival");
        var thirdRival = AddOpponent(campaign, player, "Third Rival");
        var flagship = player.Fleet[0];
        var reserve = player.Fleet[1];
        var docked = player.Fleet[2];
        var sunk = FleetBattleTests.Ship("Wreck", 0, 14f, 2f, 8f) with { IsSunk = true, Condition = 0.2f };
        player.Fleet.Add(sunk);
        Check(campaign.BeginInteractiveTurn() is null && campaign.CurrentTurn == 1 && !campaign.IsAtTurnBoundary);
        var offer = campaign.PendingWartimeEncounter!;
        Check(ReferenceEquals(offer.Player, player) && ReferenceEquals(offer.Opponent, rival) &&
            offer.AvailableShips.SequenceEqual(new[] { flagship, reserve }) && offer.OpposingShips.Count == 1);
        double cashAfterTick = player.Cash;
        Reject<InvalidOperationException>(() => campaign.NextTurn());
        Reject<InvalidOperationException>(() => campaign.BeginInteractiveTurn());
        Reject<InvalidOperationException>(() => campaign.ResumeInteractiveTurn());
        Check(campaign.BeginFleetBattle(player, rival, campaign.BattleRules!, 3000f, 1) is null);
        Reject<ArgumentException>(() => campaign.BeginWartimeBattle(Array.Empty<FleetShip>()));
        Reject<ArgumentException>(() => campaign.BeginWartimeBattle(new[] { flagship, flagship }));
        Reject<ArgumentException>(() => campaign.BeginWartimeBattle(new[] { flagship, flagship with { } }));
        Reject<ArgumentException>(() => campaign.BeginWartimeBattle(new[] { flagship, docked }));
        Reject<ArgumentException>(() => campaign.BeginWartimeBattle(new[] { sunk }));
        Reject<ArgumentException>(() => campaign.BeginWartimeBattle(offer.OpposingShips));
        Reject<InvalidOperationException>(() => OpenUadCampaignSave.Write("unused.openuad", campaign));
        Check(ReferenceEquals(offer, campaign.PendingWartimeEncounter) && !campaign.HasPendingFleetBattle);
        var engagement = campaign.BeginWartimeBattle(new[] { flagship });
        Reject<InvalidOperationException>(() => campaign.BeginWartimeBattle(new[] { flagship }));
        Check(engagement.Fleet.Count == 2 && engagement.Fleet.Contains(flagship) && !engagement.Fleet.Contains(reserve));
        Check(campaign.CompleteFleetBattle(engagement) is null && rival.Fleet.Count == 1);
        var outcome = engagement.Resolve();
        Check(outcome.Winner == 0 && rival.Fleet.Count == 1);
        Check(campaign.CompleteFleetBattle(engagement) == outcome && campaign.CompleteFleetBattle(engagement) is null);
        Check(campaign.Relations[0].VictoryPointsB == 10f && rival.Fleet.Count == 0);
        Reject<InvalidOperationException>(() => OpenUadCampaignSave.Write("unused.openuad", campaign));
        Check(campaign.ResumeInteractiveTurn() is null && ReferenceEquals(campaign.PendingWartimeEncounter?.Opponent, secondRival));
        Check(ReferenceEquals(player.Fleet[1], reserve) && player.Fleet[1].Condition == 0.5f);
        campaign.AutoResolveWartimeBattle(new[] { reserve });
        Check(campaign.ResumeInteractiveTurn() is null && ReferenceEquals(campaign.PendingWartimeEncounter?.Opponent, thirdRival));
        campaign.AutoResolveWartimeBattle(campaign.PendingWartimeEncounter!.AvailableShips);
        var summary = campaign.ResumeInteractiveTurn()!;
        Check(summary.Turn == 1 && campaign.CurrentDate == new DateTime(1900, 2, 1) && player.Cash == cashAfterTick);
        Check(summary.Battles.Select(b => b.Defender).SequenceEqual(new[] { rival.Id, secondRival.Id, thirdRival.Id }) &&
            campaign.Relations.All(r => r.WarMonths == 1));
        Check(campaign.PendingWartimeEncounter is null && campaign.IsAtTurnBoundary &&
            player.Fleet.Single(ship => ReferenceEquals(ship.Spec, docked.Spec)).Condition == 0.05f);
        Check(player.Fleet.Any(ship => ReferenceEquals(ship, sunk)));
    }

    private static NationState AddOpponent(CampaignSimulation campaign, NationState nation, string name)
    {
        var opponent = new NationState(name, name, false, 1000, 1000);
        opponent.Fleet.Add(FleetBattleTests.Ship(name, 1, 2f, 0.05f, 0.2f));
        campaign.Nations.Add(opponent);
        campaign.Relations.Add(new DiplomaticRelation(nation.Id, opponent.Id) { AtWar = true });
        return opponent;
    }

    private static void TacticalAndAuto()
    {
        var tactical = Campaign();
        var auto = Campaign();
        tactical.BeginInteractiveTurn();
        auto.BeginInteractiveTurn();
        var selection = tactical.PendingWartimeEncounter!.AvailableShips.Reverse().ToArray();
        var abandoned = tactical.BeginWartimeBattle(selection);
        Check(ReferenceEquals(abandoned.Fleet[0], selection[1]));
        tactical.CancelUnstartedFleetBattle(abandoned);
        Check(!tactical.HasPendingFleetBattle && tactical.PendingWartimeEncounter is not null);
        var retry = tactical.BeginWartimeBattle(selection);
        while (retry.Result is null) retry.Step();
        var viewed = tactical.CompleteFleetBattle(retry)!;
        var fast = auto.AutoResolveWartimeBattle(auto.PendingWartimeEncounter!.AvailableShips);
        Check(viewed.Winner == fast.Winner && viewed.Duration == fast.Duration && viewed.Ships.SequenceEqual(fast.Ships));
        Check(tactical.ResumeInteractiveTurn()!.Battles.Count == 1 && auto.ResumeInteractiveTurn()!.Battles.Count == 1);
        var folder = Directory.CreateTempSubdirectory("openuad-encounters-");
        string path = Path.Combine(folder.FullName, "after.openuad");
        try
        {
            OpenUadCampaignSave.Write(path, tactical);
            var reopened = OpenUadCampaignSave.Read(path, tactical.Params, tactical.BattleRules);
            Check(reopened.IsAtTurnBoundary && reopened.CurrentTurn == 1 &&
                reopened.Relations[0].VictoryPointsB == tactical.Relations[0].VictoryPointsB);
            Check(reopened.BeginInteractiveTurn()?.Turn == 2 && reopened.PendingWartimeEncounter is null);
        }
        finally
        {
            File.Delete(path);
            folder.Delete();
        }
    }

    private static void NoEncounter()
    {
        var campaign = Campaign();
        Reject<InvalidOperationException>(() => campaign.ResumeInteractiveTurn());
        Reject<InvalidOperationException>(() => campaign.BeginWartimeBattle(campaign.Nations[0].Fleet));
        campaign.Relations[0].AtWar = false;
        var peaceful = campaign.BeginInteractiveTurn();
        Check(peaceful is { Turn: 1 } && peaceful.Battles.Count == 0 && campaign.IsAtTurnBoundary);
        campaign.Relations[0].AtWar = true;
        campaign.Nations[1].Fleet.Clear();
        var withoutRival = campaign.BeginInteractiveTurn();
        Check(withoutRival is { Turn: 2 } && withoutRival.Battles.Count == 0 && campaign.IsAtTurnBoundary);
    }

    private static void AiOnlyEncounter()
    {
        var campaign = Campaign();
        campaign.Relations[0].AtWar = false;
        var rival = campaign.Nations[1];
        var opponent = AddOpponent(campaign, rival, "AI Opponent");
        var summary = campaign.BeginInteractiveTurn();
        Check(summary is { Turn: 1 } && campaign.IsAtTurnBoundary && campaign.PendingWartimeEncounter is null);
        var battle = summary!.Battles.Single();
        Check(battle.Attacker == rival.Id && battle.Defender == opponent.Id);
    }

    private static void Check(bool condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string expression = "")
    {
        if (!condition) throw new Exception(expression);
    }

    private static void Reject<T>(Action operation) where T : Exception
    {
        try { operation(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}.");
    }
}
