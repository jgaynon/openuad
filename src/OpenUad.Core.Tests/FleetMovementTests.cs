using System.Text.Json.Nodes;
using OpenUad.Data;

namespace OpenUad.Core.Tests;

internal static class FleetMovementTests
{
    internal static IEnumerable<(string, Action)> All()
    {
        yield return ("Patrol contact needs two fleets at sea and repair resumes on return to port", PatrolAndReturn);
        yield return ("Fleet orders can be canceled, and rivals return when war ends or their fleet is unready", OrderRules);
        yield return ("A patrol order lapses when the fleet is unready at departure", UnreadyDeparture);
        yield return ("Fleet saves preserve stations and queued orders and still read version one campaigns", SaveMovement);
        yield return ("Version two saves without a theatre preserve the existing wartime turn", SaveWithoutTheatre);
    }

    private static CampaignSimulation Campaign(bool atWar = true, bool configureTheatre = true)
    {
        var campaign = new CampaignSimulation(1900, CampaignDifficulty.Normal,
            new ParamStore(new Dictionary<string, string>()))
        {
            BattleRules = FleetBattleTests.Rules(),
            BattleRangeMeters = 3000f,
        };
        var player = new NationState("player", "Player", true, 1000, 1000);
        var rival = new NationState("rival", "Rival", false, 1000, 1000);
        player.Fleet.Add(FleetBattleTests.Ship("Player cruiser", 0, 14f, 2f, 8f) with { Condition = 0.5f });
        rival.Fleet.Add(FleetBattleTests.Ship("Rival cruiser", 1, 2f, 0.05f, 0.2f));
        campaign.Nations.AddRange(new[] { player, rival });
        campaign.Relations.Add(new DiplomaticRelation(rival.Id, player.Id) { AtWar = atWar });
        if (configureTheatre)
        {
            campaign.ConfigureFleetTheatre("Test sea", new[]
            {
                new FleetStation(player.Id, "West harbour"),
                new FleetStation(rival.Id, "East harbour"),
            });
        }
        return campaign;
    }

    private static void PatrolAndReturn()
    {
        var campaign = Campaign();
        Check(campaign.BeginInteractiveTurn() is { Turn: 1 } first && first.Battles.Count == 0);
        Check(Station(campaign).Position == FleetPosition.HomePort && Station(campaign, "rival").Position == FleetPosition.PatrolArea);
        var player = campaign.Nations[0];
        float repaired = player.Fleet.Single().Condition;
        Check(repaired == 0.55f);
        Check(campaign.TrySetFleetOrder(player.Id, FleetOrder.Patrol));
        Check(Station(campaign) is { Position: FleetPosition.HomePort, PendingOrder: FleetOrder.Patrol });
        Check(campaign.BeginInteractiveTurn() is null && campaign.PendingWartimeEncounter is { } &&
            Station(campaign) is { Position: FleetPosition.PatrolArea, PendingOrder: null });
        Check(!campaign.TrySetFleetOrder(player.Id, FleetOrder.ReturnToPort));
        FinishEncounter(campaign);
        Check(campaign.CurrentTurn == 2 && player.Fleet.Single().Condition == repaired);
        Check(!campaign.TrySetFleetOrder(player.Id, FleetOrder.Patrol) && !campaign.TrySetFleetOrder(player.Id, null));
        Check(campaign.TrySetFleetOrder(player.Id, FleetOrder.ReturnToPort));
        Check(Station(campaign) is { Position: FleetPosition.PatrolArea, PendingOrder: FleetOrder.ReturnToPort });
        Check(campaign.BeginInteractiveTurn() is { Turn: 3 } returned && returned.Battles.Count == 0 &&
            Station(campaign) is { Position: FleetPosition.HomePort, PendingOrder: null } &&
            Station(campaign, "rival").Position == FleetPosition.PatrolArea);
        Check(player.Fleet.Single().Condition == repaired + 0.05f);
    }

    private static void OrderRules()
    {
        var campaign = Campaign(atWar: false);
        Check(!campaign.TrySetFleetOrder("rival", FleetOrder.Patrol) &&
            !campaign.TrySetFleetOrder("player", FleetOrder.ReturnToPort));
        Check(campaign.TrySetFleetOrder("player", FleetOrder.Patrol) &&
            campaign.TrySetFleetOrder("player", null));
        Check(campaign.BeginInteractiveTurn() is { Turn: 1 } &&
            Station(campaign).Position == FleetPosition.HomePort && Station(campaign, "rival").Position == FleetPosition.HomePort);
        campaign.Relations[0].AtWar = true;
        Check(campaign.BeginInteractiveTurn() is { Turn: 2 } && Station(campaign, "rival").Position == FleetPosition.PatrolArea);
        campaign.Relations[0].AtWar = false;
        Check(campaign.BeginInteractiveTurn() is { Turn: 3 } && Station(campaign, "rival").Position == FleetPosition.HomePort);
        campaign.Relations[0].AtWar = true;
        campaign.BeginInteractiveTurn();
        campaign.Nations[1].Fleet.Clear();
        Check(campaign.BeginInteractiveTurn() is { Turn: 5 } && Station(campaign, "rival").Position == FleetPosition.HomePort);
    }

    private static void SaveMovement()
    {
        var campaign = Campaign();
        var folder = Directory.CreateTempSubdirectory("openuad-fleet-movement-");
        string path = Path.Combine(folder.FullName, "fleet.openuad");
        try
        {
            Check(campaign.TrySetFleetOrder("player", FleetOrder.Patrol));
            OpenUadCampaignSave.Write(path, campaign);
            var queued = OpenUadCampaignSave.Read(path, campaign.Params, campaign.BattleRules);
            Check(queued.FleetTheatre!.PatrolArea == "Test sea");
            Check(Station(queued) is { HomePort: "West harbour", Position: FleetPosition.HomePort, PendingOrder: FleetOrder.Patrol });
            Check(queued.BeginInteractiveTurn() is null && queued.PendingWartimeEncounter?.Opponent.Id == "rival");
            FinishEncounter(queued);
            Check(queued.TrySetFleetOrder("player", FleetOrder.ReturnToPort));
            OpenUadCampaignSave.Write(path, queued);
            var returning = OpenUadCampaignSave.Read(path, campaign.Params, campaign.BattleRules);
            Check(Station(returning) is { Position: FleetPosition.PatrolArea, PendingOrder: FleetOrder.ReturnToPort } &&
                Station(returning, "rival").Position == FleetPosition.PatrolArea);
            Check(returning.BeginInteractiveTurn() is { Turn: 2 } && Station(returning).Position == FleetPosition.HomePort);

            string valid = File.ReadAllText(path);
            var invalid = JsonNode.Parse(valid)!;
            invalid["fleetMovement"]!["stations"]![0]!["position"] = 100;
            File.WriteAllText(path, invalid.ToJsonString());
            Check(RejectsSave(path, campaign));

            var legacy = JsonNode.Parse(valid)!.AsObject();
            legacy.Remove("fleetMovement");
            File.WriteAllText(path, legacy.ToJsonString());
            Check(RejectsSave(path, campaign));
            legacy["version"] = 1;
            File.WriteAllText(path, legacy.ToJsonString());
            var old = OpenUadCampaignSave.Read(path, campaign.Params, campaign.BattleRules);
            Check(old.CurrentTurn == 1 && old.FleetTheatre is null && old.BeginInteractiveTurn() is null);
        }
        finally
        {
            File.Delete(path);
            folder.Delete();
        }
    }

    private static void UnreadyDeparture()
    {
        var campaign = Campaign();
        var fleet = campaign.Nations[0].Fleet;
        Check(campaign.TrySetFleetOrder("player", FleetOrder.Patrol));
        fleet[0] = fleet[0] with { Condition = 0f };
        Check(campaign.BeginInteractiveTurn() is { Turn: 1, Battles.Count: 0 } && campaign.PendingWartimeEncounter is null);
        Check(Station(campaign) is { Position: FleetPosition.HomePort, PendingOrder: null } && fleet[0].Condition == 0.05f);
        Check(campaign.BeginInteractiveTurn() is { Turn: 2, Battles.Count: 0 } && Station(campaign).Position == FleetPosition.HomePort);
    }

    private static void SaveWithoutTheatre()
    {
        var campaign = Campaign(configureTheatre: false);
        var folder = Directory.CreateTempSubdirectory("openuad-fleet-movement-");
        string path = Path.Combine(folder.FullName, "no-theatre.openuad");
        try
        {
            OpenUadCampaignSave.Write(path, campaign);
            var save = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            Check(save["version"]!.GetValue<int>() == 2 &&
                save.TryGetPropertyValue("fleetMovement", out var movement) && movement is null);
            var loaded = OpenUadCampaignSave.Read(path, campaign.Params, campaign.BattleRules);
            Check(loaded.FleetTheatre is null && !loaded.CanSetFleetOrder("player", FleetOrder.Patrol));
            Check(loaded.BeginInteractiveTurn() is null && loaded.PendingWartimeEncounter?.Opponent.Id == "rival");
        }
        finally
        {
            File.Delete(path);
            folder.Delete();
        }
    }

    private static bool RejectsSave(string path, CampaignSimulation campaign)
    {
        try
        {
            OpenUadCampaignSave.Read(path, campaign.Params, campaign.BattleRules);
            return false;
        }
        catch (InvalidDataException)
        {
            return true;
        }
    }

    private static FleetStation Station(CampaignSimulation campaign, string nationId = "player") =>
        campaign.FleetTheatre!.StationFor(nationId)!;

    private static void FinishEncounter(CampaignSimulation campaign)
    {
        var engagement = campaign.BeginWartimeBattle(campaign.PendingWartimeEncounter!.AvailableShips, maxSeconds: 0f);
        Check(campaign.CompleteFleetBattle(engagement) is not null);
        Check(campaign.ResumeInteractiveTurn() is not null && campaign.IsAtTurnBoundary);
    }

    private static void Check(bool condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string expression = "")
    {
        if (!condition) throw new Exception(expression);
    }
}
