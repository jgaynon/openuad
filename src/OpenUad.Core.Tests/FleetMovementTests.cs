using System.Text.Json.Nodes;
using OpenUad.Core.ShipDesign;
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
        yield return ("Version eight saves without a theatre preserve the existing wartime turn", SaveWithoutTheatre);
        yield return ("Sea routing minimizes travel months and avoids ports as waypoints", FastestRoute);
        yield return ("Hostile fleets fight after reaching the same sea area", RegionalContacts);
        yield return ("Rival fleets pursue nearby hostile patrols using pre-movement positions", RivalPursuit);
        yield return ("An underway rival keeps its course across reload and returning peace", RivalCrossing);
        yield return ("A blockade scores only while a ready fleet holds the enemy port approach", BlockadeControl);
        yield return ("Construction reserves cash once, builds in order and waits for the fleet to return", ShipyardOrders);
        yield return ("Control of a contested port approach is resolved after the battle", BlockadeAfterBattle);
        yield return ("A saved crossing keeps its destination and remaining months", TravelAndReload);
        yield return ("Version two North Sea saves gain the regional map and keep fleet orders", MigrateNorthSea);
        yield return ("Version three starter maps expand while custom maps and fleet orders survive", MigrateRegionalMap);
        yield return ("Port ownership controls docking and the voyage to Gibraltar survives a reload", MediterraneanDocking);
        yield return ("A stock version four campaign can sail to Bombay and resume its voyage", IntercontinentalVoyage);
        yield return ("An optional waypoint survives save and reload and is cleared upon passing the Cape", WaypointVoyage);
        yield return ("Own fleets burn fuel by the great-circle length of each month's leg and refill in their home port", StationFuel);
        yield return ("Own fleets at sea draw fuel from their nearest dockable port", SeaRefuel);
        yield return ("Sea refuelling picks the nearest port the fleet may dock at", SeaRefuelPortChoice);
        yield return ("Theatre ports take the game's capacities; a crowded port limits refuelling and raises upkeep", TheatrePortCrowding);
        yield return ("Sea refuelling runs each month at sea and not on the month a fleet reaches port", SeaRefuelVoyage);
        yield return ("Own ships with a price pay upkeep, more at sea and when low on fuel there", OwnShipUpkeep);
        yield return ("Pacific and Atlantic routes connect the stock map and preserve a date-line crossing across saves", OceanCrossing);
    }

    private static CampaignSimulation Campaign(bool atWar = true, bool configureTheatre = true, bool fleetBlockades = false,
        Dictionary<string, string>? parameters = null)
    {
        var campaign = new CampaignSimulation(1900, CampaignDifficulty.Normal,
            new ParamStore(parameters ?? new Dictionary<string, string>()), new OpenUadRuleset(FleetPositionBlockades: fleetBlockades))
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
            Check(save["version"]!.GetValue<int>() == 8 &&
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

    private static void FastestRoute()
    {
        var map = new CampaignMap(new[]
        {
            new CampaignPlace("home", "Home", CampaignPlaceKind.Port, 0, 0),
            new CampaignPlace("port", "Another port", CampaignPlaceKind.Port, 0, 1),
            new CampaignPlace("a", "A", CampaignPlaceKind.SeaArea, 1, 0),
            new CampaignPlace("b", "B", CampaignPlaceKind.SeaArea, 2, 0),
            new CampaignPlace("c", "C", CampaignPlaceKind.SeaArea, 3, 0),
            new CampaignPlace("isolated", "Isolated", CampaignPlaceKind.SeaArea, 4, 0),
        }, new[]
        {
            new SeaPassage("home", "c", 8), new SeaPassage("home", "a", 1),
            new SeaPassage("a", "b", 1), new SeaPassage("b", "c", 1),
            new SeaPassage("home", "port", 1), new SeaPassage("port", "c", 1),
        });
        var route = map.FindRoute("home", "c")!;
        Check(route.Months == 3 && route.Legs.Select(leg => leg.ToId).SequenceEqual(new[] { "a", "b", "c" }));
        Check(map.FindRoute("c", "home")?.Months == 3 && map.FindRoute("home", "isolated") is null);
    }

    private static CampaignSimulation Regional(bool atWar = true, Dictionary<string, string>? parameters = null)
    {
        var campaign = Campaign(atWar, configureTheatre: false, parameters: parameters);
        campaign.ConfigureFleetTheatre("North Sea", new[]
        {
            new FleetStation("player", "Western port"),
            new FleetStation("rival", "Eastern port"),
        });
        return campaign;
    }

    private static void RegionalContacts()
    {
        var campaign = Regional();
        Check(!campaign.TrySetPatrolOrder("player", NorthSeaCampaignMap.EasternPort));
        Check(campaign.TrySetPatrolOrder("player", NorthSeaCampaignMap.EnglishChannel));
        Check(campaign.BeginInteractiveTurn() is { Turn: 1, Battles.Count: 0 });
        Check(Station(campaign).LocationId == NorthSeaCampaignMap.EnglishChannel &&
            Station(campaign, "rival").LocationId == NorthSeaCampaignMap.NorthSea);
        Check(campaign.BeginInteractiveTurn() is null && campaign.PendingWartimeEncounter?.Opponent.Id == "rival");
        FinishEncounter(campaign);
        Check(Station(campaign).LocationId == NorthSeaCampaignMap.EnglishChannel);
    }

    private static void RivalPursuit()
    {
        foreach (bool playerFirst in new[] { true, false })
        {
            var campaign = Campaign(atWar: true, configureTheatre: false);
            var player = new FleetStation("player", "Western port", FleetPosition.PatrolArea)
            {
                HomePortId = NorthSeaCampaignMap.WesternPort, PatrolAreaId = NorthSeaCampaignMap.NorthSea,
                LocationId = NorthSeaCampaignMap.EnglishChannel,
            };
            var rival = new FleetStation("rival", "Eastern port", FleetPosition.PatrolArea)
            {
                HomePortId = NorthSeaCampaignMap.EasternPort, PatrolAreaId = NorthSeaCampaignMap.NorthSea,
                LocationId = NorthSeaCampaignMap.NorthSea,
            };
            campaign.ConfigureFleetTheatre(NorthSeaCampaignMap.Create(), playerFirst ? new[] { player, rival } : new[] { rival, player });
            Check(campaign.TrySetPatrolOrder("player", NorthSeaCampaignMap.NorthSea));
            Check(campaign.BeginInteractiveTurn() is { Turn: 1, Battles.Count: 0 });
            Check(Station(campaign).LocationId == NorthSeaCampaignMap.NorthSea &&
                Station(campaign, "rival").LocationId == NorthSeaCampaignMap.EnglishChannel);
        }

        foreach (var (area, ready) in new[] { ("biscay", true), (NorthSeaCampaignMap.EnglishChannel, false) })
        {
            var campaign = Campaign(atWar: true, configureTheatre: false);
            if (!ready) campaign.Nations[0].Fleet.Clear();
            campaign.ConfigureFleetTheatre(NorthSeaCampaignMap.Create(), new[]
            {
                new FleetStation("player", "Western port", FleetPosition.PatrolArea)
                    { HomePortId = NorthSeaCampaignMap.WesternPort, PatrolAreaId = NorthSeaCampaignMap.NorthSea, LocationId = area },
                new FleetStation("rival", "Eastern port", FleetPosition.PatrolArea)
                    { HomePortId = NorthSeaCampaignMap.EasternPort, PatrolAreaId = NorthSeaCampaignMap.NorthSea, LocationId = NorthSeaCampaignMap.NorthSea },
            });
            Check(campaign.BeginInteractiveTurn() is { Turn: 1, Battles.Count: 0 });
            Check(Station(campaign, "rival") is { LocationId: NorthSeaCampaignMap.NorthSea, Route: null });
        }
    }

    private static void RivalCrossing()
    {
        var campaign = Regional();
        Check(campaign.TrySetPatrolOrder("player", NorthSeaCampaignMap.WesternApproaches));
        for (int month = 1; month <= 4; month++)
            Check(campaign.BeginInteractiveTurn() is { Battles.Count: 0 });
        // The three-month pursuit began in month four, after the player reached the patrol on month three.
        Check(Station(campaign, "rival") is { LocationId: NorthSeaCampaignMap.EnglishChannel, Route: { NextLocationId: null } });
        Check(campaign.BeginInteractiveTurn() is { Turn: 5, Battles.Count: 0 });
        Check(Station(campaign, "rival").Route is { NextLocationId: NorthSeaCampaignMap.WesternApproaches, RemainingLegMonths: 1 });
        var folder = Directory.CreateTempSubdirectory("openuad-pursuit-");
        string path = Path.Combine(folder.FullName, "pursuit.openuad");
        try
        {
            OpenUadCampaignSave.Write(path, campaign);
            var resumed = OpenUadCampaignSave.Read(path, campaign.Params, campaign.BattleRules);
            Check(Station(resumed, "rival") == Station(campaign, "rival"));
            resumed.Relations.Single().AtWar = false;
            Check(resumed.BeginInteractiveTurn() is { Turn: 6, Battles.Count: 0 });
            Check(Station(resumed, "rival") is { Position: FleetPosition.PatrolArea,
                LocationId: NorthSeaCampaignMap.WesternApproaches, Route: null });
            Check(resumed.BeginInteractiveTurn() is { Turn: 7, Battles.Count: 0 });
            Check(Station(resumed, "rival").Route is { DestinationId: NorthSeaCampaignMap.EasternPort });
        }
        finally
        {
            File.Delete(path);
            folder.Delete();
        }
    }

    private static void ShipyardOrders()
    {
        var campaign = Campaign(atWar: false);
        var player = campaign.Nations[0];
        var hull = FleetBattleTests.Ship("First", 0, 8f, 1f, 4f);
        hull = hull with { Spec = hull.Spec with { Tonnage = 8_000f } };
        var second = hull with { Name = "Second", Spec = hull.Spec with { Name = "Second" } };
        double cash = player.Cash;
        Check(!campaign.TryOrderShip(player, hull, double.NaN) && !campaign.TryOrderShip(player, hull, cash + 1d));
        Check(campaign.TryOrderShip(player, hull, 100d) && campaign.TryOrderShip(player, second, 200d));
        Check(!campaign.TryOrderShip(player, hull, 100d) && player.Cash == cash - 300d && player.Fleet.Count == 1);
        Check(campaign.TrySetFleetOrder(player.Id, FleetOrder.Patrol));
        campaign.NextTurn();
        Check(player.Shipyard.Select(order => order.MonthsRemaining).SequenceEqual(new[] { 1, 2 }));
        Check(!campaign.CanPlaceShipOrder(player, 1d));
        var folder = Directory.CreateTempSubdirectory("openuad-shipyard-");
        string path = Path.Combine(folder.FullName, "queue.openuad");
        try
        {
            OpenUadCampaignSave.Write(path, campaign);
            var resumed = OpenUadCampaignSave.Read(path, campaign.Params, campaign.BattleRules);
            player = resumed.Nations[0];
            Check(player.Cash == campaign.Nations[0].Cash && player.Shipyard[0].PaidCost == 100d);
            resumed.NextTurn();
            Check(player.Fleet.Count == 1 && player.Shipyard.Select(order => order.MonthsRemaining).SequenceEqual(new[] { 0, 2 }));
            Check(resumed.TrySetFleetOrder(player.Id, FleetOrder.ReturnToPort));
            resumed.NextTurn();
            Check(player.Fleet.Any(ship => ship.Name == "First") && player.Shipyard.Single().MonthsRemaining == 1);
            resumed.NextTurn();
            Check(player.Fleet.Any(ship => ship.Name == "Second") && player.Shipyard.Count == 0);

            var legacy = JsonNode.Parse(File.ReadAllText(path))!;
            var corrupt = legacy.DeepClone();
            corrupt["nations"]![0]!["shipyard"]![1]!["monthsRemaining"] = 1;
            File.WriteAllText(path, corrupt.ToJsonString());
            Check(RejectsSave(path, campaign));
            legacy["version"] = 7;
            foreach (var nation in legacy["nations"]!.AsArray()) nation!.AsObject().Remove("shipyard");
            File.WriteAllText(path, legacy.ToJsonString());
            Check(OpenUadCampaignSave.Read(path, campaign.Params, campaign.BattleRules).Nations[0].Shipyard.Count == 0);
        }
        finally
        {
            File.Delete(path);
            folder.Delete();
        }
    }

    private static void BlockadeControl()
    {
        var campaign = Campaign(fleetBlockades: true);
        var rival = campaign.Nations[1];
        rival.Fleet.Clear();
        var war = campaign.Relations.Single();
        Check(campaign.TrySetFleetOrder("player", FleetOrder.Patrol));
        campaign.NextTurn();
        Check(!war.ABlockadesB && war.BBlockadesA && war.VictoryPointsB == 100f && rival.Unrest == 1f);
        var folder = Directory.CreateTempSubdirectory("openuad-blockade-");
        string path = Path.Combine(folder.FullName, "blockade.openuad");
        try
        {
            OpenUadCampaignSave.Write(path, campaign);
            var resumed = OpenUadCampaignSave.Read(path, campaign.Params, campaign.BattleRules);
            var restored = resumed.Relations.Single();
            Check(restored.BBlockadesA && resumed.Ruleset.FleetPositionBlockades);
            Check(resumed.TrySetFleetOrder("player", FleetOrder.ReturnToPort));
            resumed.NextTurn();
            Check(!restored.BBlockadesA && restored.VictoryPointsB == 100f && resumed.Nations[1].Unrest == 1f);
            Check(resumed.TrySetFleetOrder("player", FleetOrder.Patrol));
            resumed.NextTurn();
            Check(restored.BBlockadesA && restored.VictoryPointsB == 200f);
            restored.VictoryPointsB = 20_000f;
            Check(resumed.TryResolvePeaceOffer(restored, accept: true, out _) && !restored.BBlockadesA);
            resumed.NextTurn();
            Check(restored.VictoryPointsB == 20_000f && resumed.Nations[1].Unrest == 2f);
        }
        finally
        {
            File.Delete(path);
            folder.Delete();
        }
    }

    private static void BlockadeAfterBattle()
    {
        var campaign = Campaign(fleetBlockades: true);
        var war = campaign.Relations.Single();
        Check(campaign.TrySetFleetOrder("player", FleetOrder.Patrol));
        Check(campaign.BeginInteractiveTurn() is null);
        Check(!war.ABlockadesB && !war.BBlockadesA && war.VictoryPointsB == 0f);
        FinishEncounter(campaign);
        Check(!war.ABlockadesB && !war.BBlockadesA && war.WarMonths == 1 && campaign.Nations[1].Unrest == 0f);
        Check(campaign.BeginInteractiveTurn() is null);
        campaign.AutoResolveWartimeBattle(campaign.PendingWartimeEncounter!.AvailableShips);
        Check(campaign.ResumeInteractiveTurn() is not null);
        Check(campaign.Nations[1].Fleet.Count == 0 && war.BBlockadesA &&
            war.VictoryPointsB == 110f && war.WarMonths == 2 && campaign.Nations[1].Unrest == 1f);
    }

    private static void TravelAndReload()
    {
        var campaign = Regional();
        Check(campaign.TrySetPatrolOrder("player", NorthSeaCampaignMap.WesternApproaches));
        Check(campaign.FleetTheatre!.RemainingRoute(Station(campaign))?.Months == 3);
        Check(campaign.BeginInteractiveTurn() is { Turn: 1, Battles.Count: 0 } &&
            Station(campaign) is { Position: FleetPosition.InTransit, LocationId: NorthSeaCampaignMap.EnglishChannel });
        Check(!campaign.TrySetFleetOrder("player", null));
        Check(campaign.BeginInteractiveTurn() is { Turn: 2, Battles.Count: 0 } &&
            Station(campaign).Route is { NextLocationId: NorthSeaCampaignMap.WesternApproaches, RemainingLegMonths: 1 });
        var folder = Directory.CreateTempSubdirectory("openuad-route-");
        string path = Path.Combine(folder.FullName, "crossing.openuad");
        try
        {
            OpenUadCampaignSave.Write(path, campaign);
            var loaded = OpenUadCampaignSave.Read(path, campaign.Params, campaign.BattleRules);
            Check(Station(loaded) == Station(campaign) && loaded.FleetTheatre!.RemainingRoute(Station(loaded))?.Months == 1);
            Check(loaded.BeginInteractiveTurn() is { Turn: 3, Battles.Count: 0 });
            Check(Station(loaded) is { Position: FleetPosition.PatrolArea, LocationId: NorthSeaCampaignMap.WesternApproaches, Route: null });
            Check(loaded.Nations[0].Fleet.Single().Condition == 0.5f);

            var invalid = JsonNode.Parse(File.ReadAllText(path))!;
            invalid["fleetMovement"]!["stations"]![0]!["route"]!["remainingLegMonths"] = 3;
            File.WriteAllText(path, invalid.ToJsonString());
            Check(RejectsSave(path, campaign));
        }
        finally
        {
            File.Delete(path);
            folder.Delete();
        }
    }

    private static void MigrateNorthSea()
    {
        var campaign = Regional();
        var folder = Directory.CreateTempSubdirectory("openuad-route-");
        string path = Path.Combine(folder.FullName, "legacy-route.openuad");
        try
        {
            OpenUadCampaignSave.Write(path, campaign);
            var legacy = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            legacy["version"] = 2;
            legacy["fleetMovement"] = JsonNode.Parse("""
                {
                  "patrolArea":"North Sea",
                  "stations":[
                    {"nationId":"player","homePort":"Western port","position":1,"pendingOrder":1},
                    {"nationId":"rival","homePort":"Eastern port","position":0,"pendingOrder":null}
                  ]
                }
                """);
            File.WriteAllText(path, legacy.ToJsonString());
            var loaded = OpenUadCampaignSave.Read(path, campaign.Params, campaign.BattleRules);
            Check(loaded.FleetTheatre!.Map.FindPlace(NorthSeaCampaignMap.EnglishChannel) is not null &&
                Station(loaded) is { LocationId: NorthSeaCampaignMap.NorthSea, Route.DestinationId: NorthSeaCampaignMap.WesternPort });
            Check(loaded.BeginInteractiveTurn() is { Turn: 1, Battles.Count: 0 } &&
                Station(loaded).LocationId == NorthSeaCampaignMap.WesternPort &&
                Station(loaded, "rival").LocationId == NorthSeaCampaignMap.NorthSea);
        }
        finally
        {
            File.Delete(path);
            folder.Delete();
        }
    }

    private static void StationFuel()
    {
        Check(Math.Abs(CampaignSimulation.GreatCircleKm(0, 0, 1, 0) - 111.195) < 0.01);
        Check(Math.Abs(CampaignSimulation.GreatCircleKm(10, 60, 10, 61) - 111.195) < 0.01);

        var campaign = Regional(atWar: false, NoSeaRefuel());
        var fleet = campaign.Nations[0].Fleet;
        fleet[0] = fleet[0] with { RangeKm = 2000 };
        fleet.Add(fleet[0] with { Name = "Unranged", RangeKm = null });
        var map = campaign.FleetTheatre!.Map;
        Check(campaign.TrySetPatrolOrder("player", NorthSeaCampaignMap.EnglishChannel));
        double km = CampaignSimulation.StationLegKm(map, Station(campaign))!.Value;
        var passage = map.FindPassage(NorthSeaCampaignMap.WesternPort, NorthSeaCampaignMap.EnglishChannel)!;
        var from = map.FindPlace(NorthSeaCampaignMap.WesternPort)!;
        var to = map.FindPlace(NorthSeaCampaignMap.EnglishChannel)!;
        double expectedKm = passage.Bend is { } bend
            ? CampaignSimulation.GreatCircleKm(from.Longitude, from.Latitude, bend.Longitude, bend.Latitude) +
              CampaignSimulation.GreatCircleKm(bend.Longitude, bend.Latitude, to.Longitude, to.Latitude)
            : CampaignSimulation.GreatCircleKm(from.Longitude, from.Latitude, to.Longitude, to.Latitude);
        Check(km > 0 && Math.Abs(km - expectedKm / passage.Months) < 1e-9);

        Check(campaign.BeginInteractiveTurn() is { Turn: 1 } && Station(campaign).LocationId == NorthSeaCampaignMap.EnglishChannel);
        // 100 * (distance + 0.2..1 of (0.3 + 100 km zone)) / 2000 km.
        float burnt = fleet[0].Fuel;
        Check(burnt <= 100 - 100 * (km + 0.2 * 100.3) / 2000 + 1e-3 && burnt >= 100 - 100 * (km + 100.3) / 2000 - 1e-3);
        Check(fleet[1].Fuel == 100f);
        // Only the ranged ship draws: the same voyage without ranges draws the same numbers less that one.
        Check(campaign.RandomDraws.Count(d => d == 1_000_001) == 1);
        var unranged = Regional(atWar: false, NoSeaRefuel());
        Check(unranged.TrySetPatrolOrder("player", NorthSeaCampaignMap.EnglishChannel) && unranged.BeginInteractiveTurn() is { Turn: 1 });
        Check(unranged.RandomDraws.SequenceEqual(campaign.RandomDraws.Where(d => d != 1_000_001)));

        // Holding a patrol area burns nothing.
        Check(campaign.BeginInteractiveTurn() is { Turn: 2 } && fleet[0].Fuel == burnt);

        var folder = Directory.CreateTempSubdirectory("openuad-station-fuel-");
        string path = Path.Combine(folder.FullName, "fuel.openuad");
        try
        {
            OpenUadCampaignSave.Write(path, campaign);
            var reloaded = OpenUadCampaignSave.Read(path, campaign.Params, campaign.BattleRules);
            Check(reloaded.Nations[0].Fleet[0] is { RangeKm: 2000 } ship && ship.Fuel == burnt && reloaded.Nations[0].Fleet[1].RangeKm is null);
            var invalid = JsonNode.Parse(File.ReadAllText(path))!;
            var shipNode = FindShip(invalid, "Unranged");
            shipNode["fuel"] = 150;
            File.WriteAllText(path, invalid.ToJsonString());
            Check(RejectsSave(path, campaign));
            shipNode["fuel"] = 50;
            shipNode["rangeKm"] = -1;
            File.WriteAllText(path, invalid.ToJsonString());
            Check(RejectsSave(path, campaign));

            // A save from before fuel: ships load full and without a range.
            var legacy = JsonNode.Parse(File.ReadAllText(path))!;
            StripFuel(legacy);
            File.WriteAllText(path, legacy.ToJsonString());
            var old = OpenUadCampaignSave.Read(path, campaign.Params, campaign.BattleRules);
            Check(old.Nations[0].Fleet.All(s => s.Fuel == 100f && s.RangeKm is null));

            // A three-month crossing burns each month, across a reload.
            var voyage = Regional(atWar: false, NoSeaRefuel());
            voyage.Nations[0].Fleet[0] = voyage.Nations[0].Fleet[0] with { RangeKm = 5000 };
            Check(voyage.TrySetPatrolOrder("player", NorthSeaCampaignMap.WesternApproaches));
            Check(voyage.BeginInteractiveTurn() is { Turn: 1 });
            float first = voyage.Nations[0].Fleet[0].Fuel;
            OpenUadCampaignSave.Write(path, voyage);
            var resumed = OpenUadCampaignSave.Read(path, campaign.Params, campaign.BattleRules);
            Check(first < 100f && resumed.Nations[0].Fleet[0].Fuel == first);
            Check(resumed.BeginInteractiveTurn() is { Turn: 2 } && resumed.Nations[0].Fleet[0].Fuel < first);
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        // Back in port, the ship is full again at the start of the next month.
        Check(campaign.TrySetFleetOrder("player", FleetOrder.ReturnToPort));
        Check(campaign.BeginInteractiveTurn() is { Turn: 3 } && Station(campaign).Position == FleetPosition.HomePort && fleet[0].Fuel < burnt);
        Check(campaign.BeginInteractiveTurn() is { Turn: 4 } && fleet[0].Fuel == 100f);
    }

    private static void OwnShipUpkeep()
    {
        var p = new ParamStore(new Dictionary<string, string>());
        var nation = new NationState("n", "N", false, 0, 1e9) { ShipMaintenanceExpense = 7 };
        var basic = FleetBattleTests.Ship("A", 0, 8f, 1f, 4f);
        nation.Fleet.Add(basic with { DesignCost = 1000f, RangeKm = 3000, Fuel = 5f });
        nation.Fleet.Add(basic with { Name = "B", DesignCost = 1000f, RangeKm = 3000, Fuel = 50f });
        nation.Fleet.Add(basic with { Name = "Free" });
        nation.Fleet.Add(basic with { Name = "Sunk", DesignCost = 1000f, IsSunk = true });
        // In port: 5% of each price.
        Check(Math.Abs(EconomyEngine.ComputeMonthlyBreakdown(nation, p).ShipMaintenanceExpense - (7 + 50 + 50)) < 1e-9);
        // At sea: a quarter more for the ship at 5% fuel, plus 0.25% of each price as running cost.
        nation.OwnFleetAtSea = true;
        Check(Math.Abs(EconomyEngine.ComputeMonthlyBreakdown(nation, p).ShipMaintenanceExpense - (7 + 50 * 1.25 + 2.5 + 50 + 2.5)) < 1e-9);
        // Maintenance technology lowers the base upkeep (not the running cost): 20% off the second ship.
        nation.Fleet[1] = nation.Fleet[1] with { Blueprint = new ShipBlueprint("B", "hull", 1000f, 10f, new ArmorScheme(), Array.Empty<string>(), Array.Empty<PlacedPart>())
            { Tech = new DesignTech { Effects = new Dictionary<string, float> { ["maintenance_tech"] = 20f } } } };
        Check(Math.Abs(EconomyEngine.ComputeMonthlyBreakdown(nation, p).ShipMaintenanceExpense - (7 + 50 * 1.25 + 2.5 + 40 + 2.5)) < 1e-9);

        // The simulation keeps the flag from the fleet's station.
        var campaign = Regional(atWar: false, NoSeaRefuel());
        var player = campaign.Nations[0];
        Check(!player.OwnFleetAtSea);
        Check(campaign.TrySetPatrolOrder("player", NorthSeaCampaignMap.EnglishChannel) && campaign.BeginInteractiveTurn() is { Turn: 1 });
        Check(player.OwnFleetAtSea);
        Check(campaign.TrySetFleetOrder("player", FleetOrder.ReturnToPort) && campaign.BeginInteractiveTurn() is { Turn: 2 });
        Check(!player.OwnFleetAtSea);

        // End to end: the month a fleet leaves is charged at port rates, the months at sea at sea rates, also after a
        // reload, and the preview matches what is paid.
        var voyage = Regional(atWar: false, NoSeaRefuel());
        var own = voyage.Nations[0];
        own.Fleet[0] = own.Fleet[0] with { DesignCost = 1000f, RangeKm = 50000 };
        double Maintenance(CampaignSimulation c) => EconomyEngine.ComputeMonthlyBreakdown(c.Nations[0], c.Params).ShipMaintenanceExpense;
        double Paid(CampaignSimulation c)
        {
            double preview = EconomyEngine.ComputeMonthlyBreakdown(c.Nations[0], c.Params).NetMonthlyIncome, before = c.Nations[0].Cash;
            Check(c.BeginInteractiveTurn() is not null);
            Check(Math.Abs(c.Nations[0].Cash - before - preview) < 1e-6);
            return preview;
        }
        Check(voyage.TrySetPatrolOrder("player", NorthSeaCampaignMap.WesternApproaches));
        Check(Maintenance(voyage) == 50);
        Paid(voyage);
        Check(own.OwnFleetAtSea && Maintenance(voyage) == 52.5);
        var folder = Directory.CreateTempSubdirectory("openuad-own-upkeep-");
        string path = Path.Combine(folder.FullName, "upkeep.openuad");
        try
        {
            OpenUadCampaignSave.Write(path, voyage);
            var reloaded = OpenUadCampaignSave.Read(path, voyage.Params, voyage.BattleRules);
            Check(reloaded.Nations[0].OwnFleetAtSea && Maintenance(reloaded) == 52.5 && reloaded.Nations[0].Fleet[0].DesignCost == 1000f);
            Paid(reloaded);

            var invalid = JsonNode.Parse(File.ReadAllText(path))!;
            FindShip(invalid, own.Fleet[0].Name)["designCost"] = 1e50;
            File.WriteAllText(path, invalid.ToJsonString());
            Check(RejectsSave(path, voyage));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static Dictionary<string, string> NoSeaRefuel() => new() { ["fuel_replenishment_sea_mod"] = "0" };

    private static void SeaRefuel()
    {
        // A fleet holding a patrol area burns nothing and draws from its nearest dockable port.
        var campaign = Regional(atWar: false);
        var player = campaign.Nations[0];
        player.Fleet[0] = player.Fleet[0] with { RangeKm = 3000 };
        player.TransportCapacity = 60f;
        Check(campaign.TrySetPatrolOrder("player", NorthSeaCampaignMap.EnglishChannel) && campaign.BeginInteractiveTurn() is { Turn: 1 });
        player.Fleet[0] = player.Fleet[0] with { Fuel = 50f };
        var theatre = campaign.FleetTheatre!;
        var here = theatre.Map.FindPlace(Station(campaign).LocationId!)!;
        var nearest = theatre.Map.Places.Where(p => campaign.CanDockAt("player", p.Id))
            .Select(p => (Port: p, Km: CampaignSimulation.GreatCircleKm(here.Longitude, here.Latitude, p.Longitude, p.Latitude)))
            .OrderBy(p => p.Km).ThenBy(p => p.Port.Id, StringComparer.Ordinal).First();
        float modifier = CampaignFuel.SeaModifier(nearest.Km / 200.375, 0.6f, false, campaign.Params);
        float expected = CampaignFuel.PortRefuel(50f, player.Fleet[0].Spec.Tonnage, 1f, float.MaxValue, 0.6f, false, campaign.Params, out _, modifier);
        int draws = campaign.RandomDraws.Count;
        Check(campaign.BeginInteractiveTurn() is { Turn: 2 } && Station(campaign).LocationId == here.Id);
        Check(player.Fleet[0].Fuel == expected && expected > 50f && expected <= 100f);
        Check(!campaign.RandomDraws.Skip(draws).Contains(1_000_001));
    }

    private static void SeaRefuelPortChoice()
    {
        // An own port nearer than home supplies the fleet; a foreign port nearer still does not.
        var campaign = Campaign(atWar: false, configureTheatre: false);
        var map = new CampaignMap(new[]
        {
            new CampaignPlace("home", "Home", CampaignPlaceKind.Port, 0, 50, "player"),
            new CampaignPlace("near", "Near", CampaignPlaceKind.Port, 9, 50, "player"),
            new CampaignPlace("foreign", "Foreign", CampaignPlaceKind.Port, 9.8, 50, "rival"),
            new CampaignPlace("sea", "Sea", CampaignPlaceKind.SeaArea, 10, 50),
        }, new[] { new SeaPassage("home", "sea", 1), new SeaPassage("near", "sea", 1), new SeaPassage("foreign", "sea", 1) });
        campaign.ConfigureFleetTheatre(map, new[]
        {
            new FleetStation("player", "Home", FleetPosition.PatrolArea) { HomePortId = "home", PatrolAreaId = "sea", LocationId = "sea" },
            new FleetStation("rival", "Foreign") { HomePortId = "foreign", PatrolAreaId = "sea", LocationId = "foreign" },
        });
        var player = campaign.Nations[0];
        player.Fleet[0] = player.Fleet[0] with { RangeKm = 3000, Fuel = 50f };
        double km = CampaignSimulation.GreatCircleKm(10, 50, 9, 50);
        float modifier = CampaignFuel.SeaModifier(km / 200.375, 1f, false, campaign.Params);
        float expected = CampaignFuel.PortRefuel(50f, player.Fleet[0].Spec.Tonnage, 1f, float.MaxValue, 1f, false, campaign.Params, out _, modifier);
        float fromHome = CampaignFuel.PortRefuel(50f, player.Fleet[0].Spec.Tonnage, 1f, float.MaxValue, 1f, false, campaign.Params, out _,
            CampaignFuel.SeaModifier(CampaignSimulation.GreatCircleKm(10, 50, 0, 50) / 200.375, 1f, false, campaign.Params));
        float fromForeign = CampaignFuel.PortRefuel(50f, player.Fleet[0].Spec.Tonnage, 1f, float.MaxValue, 1f, false, campaign.Params, out _,
            CampaignFuel.SeaModifier(CampaignSimulation.GreatCircleKm(10, 50, 9.8, 50) / 200.375, 1f, false, campaign.Params));
        Check(expected != fromHome && expected != fromForeign);
        Check(campaign.BeginInteractiveTurn() is { Turn: 1 } && Station(campaign).LocationId == "sea");
        Check(player.Fleet[0].Fuel == expected);
    }

    private static void TheatrePortCrowding()
    {
        // Capacities come from the game's ports table by display name, either spelling of the column, raised by start year.
        CsvTable Ports(string column) => UadCsvParser.ParseVanilla("ports",
            System.Text.Encoding.UTF8.GetBytes($"@name,nameUi,province,{column}\nhome_row,Home,x,40000\nnear_row,near ,y,\"1,000\"\n" +
                "isle_port,Isle Town,isle,500\nbig_a,A,big_land,1\nbig_b,B,big_land,2\n" +
                "far_port,,far_coast,700\nbad_a,Bad A,bad_land,900\nbad_b,Bad B,bad_land,x\n" +
                "clash_row,Clash,y,300\nclash_prov,Other,clash,400\nbroken_row,Broken,z,x\nbroken_prov,Else,broken,800\n"), "ports");
        var map = new CampaignMap(new[]
        {
            new CampaignPlace("home", "Home", CampaignPlaceKind.Port, 0, 50, "player"),
            new CampaignPlace("near", "Near", CampaignPlaceKind.Port, 9, 50, "player"),
            new CampaignPlace("foreign", "Foreign", CampaignPlaceKind.Port, 9.8, 50, "rival"),
            new CampaignPlace("sea", "Sea", CampaignPlaceKind.SeaArea, 10, 50),
        }, new[] { new SeaPassage("home", "sea", 1), new SeaPassage("near", "sea", 1), new SeaPassage("foreign", "sea", 1) });
        // A place named for a province with one port takes it; a province with two is ambiguous.
        var provinceMap = new CampaignMap(new[]
        {
            new CampaignPlace("isle", "Isle", CampaignPlaceKind.Port, 0, 0),
            new CampaignPlace("big", "Big land", CampaignPlaceKind.Port, 1, 0),
            new CampaignPlace("far", "Far coast", CampaignPlaceKind.Port, 1.5, 0),
            new CampaignPlace("bad", "Bad land", CampaignPlaceKind.Port, 1.6, 0),
            new CampaignPlace("clash", "Clash", CampaignPlaceKind.Port, 1.7, 0),
            new CampaignPlace("broken", "Broken", CampaignPlaceKind.Port, 1.8, 0),
            new CampaignPlace("sea", "Sea", CampaignPlaceKind.SeaArea, 2, 0),
        }, new[] { new SeaPassage("isle", "sea", 1), new SeaPassage("big", "sea", 1), new SeaPassage("far", "sea", 1),
            new SeaPassage("bad", "sea", 1), new SeaPassage("clash", "sea", 1), new SeaPassage("broken", "sea", 1) });
        foreach (string column in new[] { "portCapacity", "port\u0421apacity" })
        {
            var data = new LoadedGameData(new Dictionary<string, CsvTable> { ["ports"] = Ports(column) },
                new ParamStore(new Dictionary<string, string>()), Array.Empty<string>(), Array.Empty<DataDiagnostic>());
            var early = CampaignFactory.TheatrePortCapacities(map, data, UadCalendar.CampaignLifecycle.MinStartYear);
            Check(early.Count == 2 && early["home"] == 40000 && early["near"] == 1000);
            Check(CampaignFactory.TheatrePortCapacities(map, data, UadCalendar.CampaignLifecycle.FormulasMaxYear)["home"] == 120000);
            var byProvince = CampaignFactory.TheatrePortCapacities(provinceMap, data, UadCalendar.CampaignLifecycle.MinStartYear);
            // One-port provinces match (spaces become underscores, a blank display name is fine); a province with an
            // unreadable second port is still ambiguous; a display name wins over a province; a display name whose
            // capacity does not read gives none rather than falling back.
            Check(byProvince.Count == 3 && byProvince["isle"] == 500 && byProvince["far"] == 700 && byProvince["clash"] == 300);
            Check(!byProvince.ContainsKey("big") && !byProvince.ContainsKey("bad") && !byProvince.ContainsKey("broken"));
        }

        CampaignSimulation Docked(int homeCapacity, float fuel)
        {
            var campaign = Campaign(atWar: false, configureTheatre: false);
            campaign.ConfigureFleetTheatre(map, new[]
            {
                new FleetStation("player", "Home") { HomePortId = "home", PatrolAreaId = "sea", LocationId = "home" },
                new FleetStation("rival", "Foreign") { HomePortId = "foreign", PatrolAreaId = "sea", LocationId = "foreign" },
            });
            var player = campaign.Nations[0];
            player.Fleet[0] = player.Fleet[0] with { RangeKm = 3000, Fuel = fuel, DesignCost = 1000f };
            campaign.TheatrePortCapacities = new Dictionary<string, int> { ["home"] = homeCapacity, ["near"] = 0 };
            return campaign;
        }

        // A full port gives 25 points a month; a roomy one fills the ship.
        var crowded = Docked(0, 50f);
        Check(crowded.BeginInteractiveTurn() is { Turn: 1 } && crowded.Nations[0].Fleet[0].Fuel == 75f);
        var roomy = Docked(1_000_000, 50f);
        Check(roomy.BeginInteractiveTurn() is { Turn: 1 } && roomy.Nations[0].Fleet[0].Fuel == 100f);

        // An over-full port raises in-port upkeep by port_capacity_penalty times its fullness.
        float tonnage = crowded.Nations[0].Fleet[0].Spec.Tonnage;
        int capacity = (int)(tonnage / 1.5f);
        var full = Docked(capacity, 100f);
        float fullness = CampaignFuel.PortFullness(tonnage, capacity, full.Params);
        Check(fullness > 0f && fullness < 1f && full.Nations[0].OwnPortFullness == fullness);
        Check(Math.Abs(EconomyEngine.ComputeMonthlyBreakdown(full.Nations[0], full.Params).ShipMaintenanceExpense - 50 * (1 + 0.25 * fullness)) < 1e-4);
        Check(roomy.Nations[0].OwnPortFullness == 0f);

        // At sea, the nearest dockable port's free room limits the supply: a full one gives a quarter step of its rate.
        var atSea = Docked(1_000_000, 40f);
        Check(atSea.TrySetPatrolOrder("player", "sea") && atSea.BeginInteractiveTurn() is { Turn: 1 });
        atSea.Nations[0].Fleet[0] = atSea.Nations[0].Fleet[0] with { Fuel = 40f };
        float modifier = CampaignFuel.SeaModifier(CampaignSimulation.GreatCircleKm(10, 50, 9, 50) / 200.375, 1f, false, atSea.Params);
        Check(atSea.BeginInteractiveTurn() is { Turn: 2 } && Math.Abs(atSea.Nations[0].Fleet[0].Fuel - (40f + 25f * modifier)) < 1e-4f);

        // A delivered ship crowds the port at once, and the preview matches the month that follows.
        var yard = Docked(capacity * 2, 100f);
        var extra = FleetBattleTests.Ship("Extra", 0, 8f, 1f, 4f);
        extra = extra with { Spec = extra.Spec with { Tonnage = tonnage * 2f }, DesignCost = 1000f };
        Check(yard.TryOrderShip(yard.Nations[0], extra, 10d));
        while (yard.Nations[0].Fleet.Count < 2) Check(yard.BeginInteractiveTurn() is not null);
        Check(yard.Nations[0].OwnPortFullness > 0f);
        var previewYard = EconomyEngine.ComputeMonthlyBreakdown(yard.Nations[0], yard.Params);
        double cashBefore = yard.Nations[0].Cash;
        Check(yard.BeginInteractiveTurn() is not null);
        Check(Math.Abs(yard.Nations[0].Cash - cashBefore - previewYard.NetMonthlyIncome) < 1e-6);

        // Two fleets sharing an ownerless port: the one that stays refuels against the port as it stood at the start
        // of the month, whichever fleet is listed first.
        foreach (bool playerFirst in new[] { true, false })
        {
            var sharedMap = new CampaignMap(new[]
            {
                new CampaignPlace("shared", "Shared", CampaignPlaceKind.Port, 0, 50),
                new CampaignPlace("sea", "Sea", CampaignPlaceKind.SeaArea, 10, 50),
            }, new[] { new SeaPassage("shared", "sea", 1) });
            var campaign = Campaign(atWar: false, configureTheatre: false);
            var playerStation = new FleetStation("player", "Shared") { HomePortId = "shared", PatrolAreaId = "sea", LocationId = "shared" };
            var rivalStation = new FleetStation("rival", "Shared") { HomePortId = "shared", PatrolAreaId = "sea", LocationId = "shared" };
            campaign.ConfigureFleetTheatre(sharedMap, playerFirst ? new[] { playerStation, rivalStation } : new[] { rivalStation, playerStation });
            var rival = campaign.Nations[1];
            rival.Fleet[0] = rival.Fleet[0] with { RangeKm = 3000, Fuel = 50f };
            float both = campaign.Nations[0].Fleet[0].Spec.Tonnage + rival.Fleet[0].Spec.Tonnage;
            campaign.TheatrePortCapacities = new Dictionary<string, int> { ["shared"] = (int)both - 1 };
            Check(campaign.TrySetPatrolOrder("player", "sea") && campaign.BeginInteractiveTurn() is { Turn: 1 });
            Check(Station(campaign).LocationId == "sea" && Station(campaign, "rival").LocationId == "shared");
            Check(rival.Fleet[0].Fuel == 75f);
        }

        // A port with no capacity always fills the ship, whatever the refuelling parameters.
        var unlimited = Regional(atWar: false, new Dictionary<string, string> { ["fuel_replenish_modifier"] = "0" });
        unlimited.Nations[0].Fleet[0] = unlimited.Nations[0].Fleet[0] with { RangeKm = 3000, Fuel = 50f };
        Check(unlimited.BeginInteractiveTurn() is { Turn: 1 } && unlimited.Nations[0].Fleet[0].Fuel == 100f);
    }

    private static void SeaRefuelVoyage()
    {
        // The same voyage with and without refuelling at sea burns alike; the gap grows each month at sea and holds on
        // the month the fleet reaches port, and both fill up the month after.
        var with = Regional(atWar: false);
        var without = Regional(atWar: false, NoSeaRefuel());
        foreach (var c in new[] { with, without })
        {
            c.Nations[0].Fleet[0] = c.Nations[0].Fleet[0] with { RangeKm = 50000, Fuel = 40f };
            Check(c.TrySetPatrolOrder("player", NorthSeaCampaignMap.WesternApproaches));
        }
        float Gap() => with.Nations[0].Fleet[0].Fuel - without.Nations[0].Fleet[0].Fuel;
        float gap = 0f;
        while (true)
        {
            Check(with.BeginInteractiveTurn() is not null && without.BeginInteractiveTurn() is not null);
            Check(Gap() > gap);
            gap = Gap();
            if (Station(with).LocationId == NorthSeaCampaignMap.WesternApproaches) break;
            Check(Station(with).Position == FleetPosition.InTransit);
        }
        foreach (var c in new[] { with, without }) Check(c.TrySetFleetOrder("player", FleetOrder.ReturnToPort));
        while (Station(with).Position != FleetPosition.HomePort)
        {
            float before = Gap();
            Check(with.BeginInteractiveTurn() is not null && without.BeginInteractiveTurn() is not null);
            if (Station(with).Position == FleetPosition.HomePort) Check(Math.Abs(Gap() - before) < 1e-4f);
            else Check(Gap() >= before);
        }
        Check(with.BeginInteractiveTurn() is not null && without.BeginInteractiveTurn() is not null);
        Check(with.Nations[0].Fleet[0].Fuel == 100f && without.Nations[0].Fleet[0].Fuel == 100f);
    }

    private static void StripFuel(JsonNode node)
    {
        if (node is JsonObject obj)
        {
            if (obj.ContainsKey("fuel") && obj.ContainsKey("shipClass"))
            {
                obj.Remove("fuel");
                obj.Remove("rangeKm");
            }
            foreach (var (_, child) in obj.ToArray())
                if (child is not null) StripFuel(child);
        }
        else if (node is JsonArray array)
            foreach (var child in array)
                if (child is not null) StripFuel(child);
    }

    private static JsonNode FindShip(JsonNode node, string name)
    {
        if (node is JsonObject obj)
        {
            if (obj["name"]?.GetValueKind() == System.Text.Json.JsonValueKind.String && (string?)obj["name"] == name && obj.ContainsKey("fuel"))
                return obj;
            foreach (var (_, child) in obj)
                if (child is not null && FindShipOrNull(child, name) is { } found) return found;
        }
        else if (node is JsonArray array)
            foreach (var child in array)
                if (child is not null && FindShipOrNull(child, name) is { } found) return found;
        throw new Exception($"ship {name} not in save");
    }

    private static JsonNode? FindShipOrNull(JsonNode node, string name)
    {
        try { return FindShip(node, name); } catch (Exception) { return null; }
    }

    private static FleetStation Station(CampaignSimulation campaign, string nationId = "player") =>
        campaign.FleetTheatre!.StationFor(nationId)!;

    private static void MigrateRegionalMap()
    {
        var campaign = Regional();
        Check(campaign.TrySetPatrolOrder("player", NorthSeaCampaignMap.NorthSea));
        var folder = Directory.CreateTempSubdirectory("openuad-legacy-map-");
        string path = Path.Combine(folder.FullName, "legacy.openuad");
        try
        {
            OpenUadCampaignSave.Write(path, campaign);
            var root = JsonNode.Parse(File.ReadAllText(path))!;
            root["version"] = 3;
            var map = root["fleetMovement"]!["map"]!;
            var starterIds = new HashSet<string>
            {
                NorthSeaCampaignMap.WesternPort, NorthSeaCampaignMap.EasternPort, NorthSeaCampaignMap.NorthSea,
                NorthSeaCampaignMap.EnglishChannel, NorthSeaCampaignMap.WesternApproaches,
            };
            map["places"] = new JsonArray(map["places"]!.AsArray()
                .Where(place => starterIds.Contains(place!["id"]!.GetValue<string>()))
                .Select(place => place!.DeepClone()).ToArray());
            map["passages"] = new JsonArray(map["passages"]!.AsArray()
                .Where(leg => starterIds.Contains(leg!["fromId"]!.GetValue<string>()) &&
                    starterIds.Contains(leg["toId"]!.GetValue<string>()))
                .Select(leg => leg!.DeepClone()).ToArray());
            File.WriteAllText(path, root.ToJsonString());
            var loaded = OpenUadCampaignSave.Read(path, campaign.Params, campaign.BattleRules);
            Check(loaded.FleetTheatre!.Map.FindPlace(NorthSeaCampaignMap.Gibraltar)?.OwnerId == "britain");
            Check(Station(loaded) == Station(campaign));

            var westernApproaches = map["places"]!.AsArray()
                .Single(place => place!["id"]!.GetValue<string>() == NorthSeaCampaignMap.WesternApproaches)!;
            westernApproaches["name"] = "Custom approaches";
            File.WriteAllText(path, root.ToJsonString());
            loaded = OpenUadCampaignSave.Read(path, campaign.Params, campaign.BattleRules);
            Check(loaded.FleetTheatre!.Map.FindPlace(NorthSeaCampaignMap.Gibraltar) is null);
            Check(loaded.FleetTheatre.Map.FindPlace(NorthSeaCampaignMap.WesternApproaches)?.Name == "Custom approaches");
        }
        finally
        {
            File.Delete(path);
            folder.Delete();
        }
    }

    private static void MediterraneanDocking()
    {
        var campaign = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string>()));
        var player = new NationState("britain", "Britain", true, 1000, 1000);
        player.Fleet.Add(FleetBattleTests.Ship("Cruiser", 0, 8f, 1f, 4f) with { Condition = 0.5f });
        campaign.Nations.Add(player);
        campaign.Nations.Add(new NationState("germany", "Germany", false, 1000, 1000));
        campaign.ConfigureFleetTheatre("North Sea", new[] { new FleetStation("britain", "Western port"), new FleetStation("germany", "Eastern port") });
        string gibraltar = NorthSeaCampaignMap.Gibraltar;
        var beforeOrder = Station(campaign, "britain");
        Check(campaign.CanDockAt("germany", NorthSeaCampaignMap.EasternPort) &&
            !campaign.CanDockAt("britain", NorthSeaCampaignMap.EasternPort));
        Check(!campaign.TrySetDockOrder("britain", NorthSeaCampaignMap.Toulon) &&
            !campaign.TrySetDockOrder("britain", NorthSeaCampaignMap.EasternPort));
        Check(Station(campaign, "britain") == beforeOrder);
        Check(campaign.TrySetDockOrder("britain", gibraltar));
        long eta = campaign.FleetTheatre!.RemainingRoute(Station(campaign, "britain"))!.Months;
        Check(eta == 8);
        campaign.NextTurn();
        campaign.NextTurn();
        var folder = Directory.CreateTempSubdirectory("openuad-gibraltar-");
        string path = Path.Combine(folder.FullName, "voyage.openuad");
        try
        {
            OpenUadCampaignSave.Write(path, campaign);
            var loaded = OpenUadCampaignSave.Read(path, campaign.Params, null);
            Check(Station(loaded, "britain") == Station(campaign, "britain"));
            Check(loaded.FleetTheatre!.Map.FindPlace(gibraltar)?.OwnerId == "britain");
            for (int month = 2; month < eta; month++) loaded.NextTurn();
            Check(loaded.CurrentTurn == eta && Station(loaded, "britain") is { LocationId: NorthSeaCampaignMap.Gibraltar, Route: null });
            Check(loaded.Nations[0].Fleet.Single().Condition == 0.55f);
            Check(loaded.TrySetPatrolOrder("britain", "western-med"));

            Check(loaded.TrySetFleetOrder("britain", null));
            OpenUadCampaignSave.Write(path, loaded);
            var forbidden = JsonNode.Parse(File.ReadAllText(path))!;
            forbidden["fleetMovement"]!["stations"]![0]!["locationId"] = NorthSeaCampaignMap.Toulon;
            File.WriteAllText(path, forbidden.ToJsonString());
            Check(RejectsSave(path, loaded));
        }
        finally
        {
            File.Delete(path);
            folder.Delete();
        }
    }

    private static void IntercontinentalVoyage()
    {
        var campaign = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string>()));
        campaign.Nations.Add(new NationState("britain", "Britain", true, 1000, 1000));
        campaign.Nations.Add(new NationState("germany", "Germany", false, 1000, 1000));
        var current = NorthSeaCampaignMap.Create();
        var legacy = new CampaignMap(current.Places.Take(11), current.Passages.Take(11));
        campaign.ConfigureFleetTheatre(legacy, new[]
        {
            new FleetStation("britain", "Western port") { HomePortId = "west-port", LocationId = "west-port", PatrolAreaId = "north-sea" },
            new FleetStation("germany", "Eastern port") { HomePortId = "east-port", LocationId = "east-port", PatrolAreaId = "north-sea" }
        });
        Check(campaign.TrySetDockOrder("britain", NorthSeaCampaignMap.Gibraltar));
        campaign.NextTurn();
        campaign.NextTurn();
        var folder = Directory.CreateTempSubdirectory("openuad-bombay-");
        string path = Path.Combine(folder.FullName, "voyage.openuad");
        try
        {
            OpenUadCampaignSave.Write(path, campaign);
            var root = JsonNode.Parse(File.ReadAllText(path))!;
            root["version"] = 4;
            File.WriteAllText(path, root.ToJsonString());
            var loaded = OpenUadCampaignSave.Read(path, campaign.Params, null);
            Check(Station(loaded, "britain") == Station(campaign, "britain"));
            Check(loaded.FleetTheatre!.Map.FindPlace("bombay")?.OwnerId == "britain");
            while (loaded.CurrentTurn < 8) loaded.NextTurn();
            Check(Station(loaded, "britain") is { LocationId: NorthSeaCampaignMap.Gibraltar, Route: null });

            var map = loaded.FleetTheatre.Map;
            var viaSuez = map.FindRoute(NorthSeaCampaignMap.Gibraltar, "bombay")!;
            Check(viaSuez.Legs.Any(leg => leg.ToId == "suez"));
            var withoutSuez = new CampaignMap(map.Places, map.Passages.Where(leg => leg.FromId != "suez" && leg.ToId != "suez"));
            var viaCape = withoutSuez.FindRoute(NorthSeaCampaignMap.Gibraltar, "bombay")!;
            Check(viaCape.Months > viaSuez.Months && viaCape.Legs.Any(leg => leg.ToId == "cape"));
            Check(loaded.TrySetDockOrder("britain", "bombay"));
            int arrival = loaded.CurrentTurn + (int)viaSuez.Months;
            loaded.NextTurn();
            loaded.NextTurn();
            OpenUadCampaignSave.Write(path, loaded);
            var resumed = OpenUadCampaignSave.Read(path, campaign.Params, null);
            Check(Station(resumed, "britain") == Station(loaded, "britain"));
            while (resumed.CurrentTurn < arrival) resumed.NextTurn();
            Check(Station(resumed, "britain") is { LocationId: "bombay", Route: null });

            root["fleetMovement"]!["map"]!["places"]![0]!["longitude"] = 1.5;
            File.WriteAllText(path, root.ToJsonString());
            var custom = OpenUadCampaignSave.Read(path, campaign.Params, null);
            Check(custom.FleetTheatre!.Map.FindPlace("bombay") is null);
            Check(Station(custom, "britain") == Station(campaign, "britain"));
        }
        finally
        {
            File.Delete(path);
            folder.Delete();
        }
    }

    private static void WaypointVoyage()
    {
        var campaign = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string>()));
        campaign.Nations.Add(new NationState("britain", "Britain", true, 1000, 1000));
        campaign.Nations.Add(new NationState("germany", "Germany", false, 1000, 1000));
        campaign.ConfigureFleetTheatre("North Sea", new[]
        {
            new FleetStation("britain", "Western port"), new FleetStation("germany", "Eastern port"),
        });
        var theatre = campaign.FleetTheatre!;
        var map = theatre.Map;
        var direct = map.FindRoute("west-port", "bombay")!;
        var viaCape = map.FindRoute("west-port", "bombay", "cape")!;
        Check(direct.Months < viaCape.Months && !viaCape.Legs.Any(leg => leg.ToId == "suez"));
        Check(!campaign.TrySetDockOrder("britain", "bombay", "west-port"));
        Check(!campaign.TrySetDockOrder("britain", "bombay", "toulon"));
        Check(!campaign.TrySetPatrolOrder("britain", "north-sea", "north-sea"));
        Check(!campaign.TrySetDockOrder("britain", "bombay", "unknown"));
        // Gibraltar's sea approach is a dead end once Gibraltar itself is excluded.
        Check(map.FindRoute("gibraltar", "gibraltar-strait", "biscay") is null);
        Check(campaign.TrySetDockOrder("britain", "bombay"));
        Check(campaign.TrySetDockOrder("britain", "bombay", "cape"));
        Check(!campaign.TrySetDockOrder("britain", "bombay", "cape"));
        Check(theatre.RemainingRoute(Station(campaign, "britain"))?.Months == viaCape.Months);
        var folder = Directory.CreateTempSubdirectory("openuad-waypoint-");
        string path = Path.Combine(folder.FullName, "voyage.openuad");
        try
        {
            OpenUadCampaignSave.Write(path, campaign);
            var queued = OpenUadCampaignSave.Read(path, campaign.Params, null);
            Check(Station(queued, "britain") == Station(campaign, "britain"));
            Check(queued.TrySetFleetOrder("britain", null) && Station(queued, "britain").Route is null);

            var legacy = JsonNode.Parse(File.ReadAllText(path))!;
            var savedRoute = legacy["fleetMovement"]!["stations"]![0]!["route"]!.AsObject();
            savedRoute["waypointId"] = "cape-town";
            File.WriteAllText(path, legacy.ToJsonString());
            Check(RejectsSave(path, campaign));
            legacy["version"] = 5;
            savedRoute.Remove("waypointId");
            TrimToIntercontinentalMap(legacy);
            File.WriteAllText(path, legacy.ToJsonString());
            var directLegacy = OpenUadCampaignSave.Read(path, campaign.Params, null);
            Check(directLegacy.FleetTheatre!.RemainingRoute(Station(directLegacy, "britain"))?.Months == direct.Months);
            Check(directLegacy.FleetTheatre.Map.FindPlace("halifax") is not null);

            int capeMonth = (int)map.FindRoute("west-port", "cape")!.Months;
            while (campaign.CurrentTurn < capeMonth - 1) campaign.NextTurn();
            Check(Station(campaign, "britain").Route is { WaypointId: "cape", NextLocationId: "cape", RemainingLegMonths: 1 });
            OpenUadCampaignSave.Write(path, campaign);
            var versionSix = JsonNode.Parse(File.ReadAllText(path))!;
            versionSix["version"] = 6;
            var oldMap = TrimToIntercontinentalMap(versionSix);
            File.WriteAllText(path, versionSix.ToJsonString());
            var loaded = OpenUadCampaignSave.Read(path, campaign.Params, null);
            Check(Station(loaded, "britain") == Station(campaign, "britain"));
            Check(loaded.FleetTheatre!.Map.FindPlace("vancouver")?.OwnerId == "britain");

            oldMap["places"]![0]!["longitude"] = 1.5;
            File.WriteAllText(path, versionSix.ToJsonString());
            var custom = OpenUadCampaignSave.Read(path, campaign.Params, null);
            Check(custom.FleetTheatre!.Map.FindPlace("vancouver") is null);
            Check(Station(custom, "britain") == Station(campaign, "britain"));

            Check(!loaded.TrySetDockOrder("britain", "bombay"));
            loaded.NextTurn();
            Check(Station(loaded, "britain") is { LocationId: "cape", Route: { WaypointId: null, DestinationId: "bombay" } });
            OpenUadCampaignSave.Write(path, loaded);
            loaded = OpenUadCampaignSave.Read(path, campaign.Params, null);
            while (loaded.CurrentTurn < viaCape.Months) loaded.NextTurn();
            Check(Station(loaded, "britain") is { LocationId: "bombay", Route: null });
        }
        finally
        {
            File.Delete(path);
            folder.Delete();
        }
    }

    private static JsonNode TrimToIntercontinentalMap(JsonNode snapshot)
    {
        var map = snapshot["fleetMovement"]!["map"]!;
        foreach (var (key, count) in new[] { ("places", 26), ("passages", 27) })
            map[key] = new JsonArray(map[key]!.AsArray().Take(count).Select(row => row!.DeepClone()).ToArray());
        return map;
    }

    private static void OceanCrossing()
    {
        var map = NorthSeaCampaignMap.Create();
        var previous = new CampaignMap(map.Places.Take(26), map.Passages.Take(27));
        foreach (var origin in previous.Places)
        foreach (var destination in previous.Places)
        {
            var oldRoute = previous.FindRoute(origin.Id, destination.Id)!;
            var expandedRoute = map.FindRoute(origin.Id, destination.Id)!;
            Check(oldRoute.Months == expandedRoute.Months && oldRoute.Legs.SequenceEqual(expandedRoute.Legs));
        }

        foreach (var place in map.Places.Where(place => place.Id != "west-port"))
        {
            var route = map.FindRoute("west-port", place.Id);
            Check(route is not null && route.Legs.SkipLast(1).All(leg => map.FindPlace(leg.ToId)?.Kind == CampaignPlaceKind.SeaArea));
        }
        Check(map.FindRoute("west-port", "halifax")!.Legs.Any(leg => leg.ToId == "grand-banks"));
        Check(map.FindRoute("east-of-japan", "vancouver")!.Legs.Any(leg =>
            leg is { FromId: "western-pacific", ToId: "central-pacific" }));

        var campaign = new CampaignSimulation(1900, CampaignDifficulty.Normal, new ParamStore(new Dictionary<string, string>()));
        campaign.Nations.Add(new NationState("britain", "Britain", true, 1000, 1000));
        campaign.Nations.Add(new NationState("germany", "Germany", false, 1000, 1000));
        campaign.ConfigureFleetTheatre(map, new[]
        {
            new FleetStation("britain", "Western port", FleetPosition.PatrolArea)
                { HomePortId = "west-port", PatrolAreaId = "north-sea", LocationId = "western-pacific" },
            new FleetStation("germany", "Eastern port")
                { HomePortId = "east-port", PatrolAreaId = "north-sea", LocationId = "east-port" },
        });
        Check(!campaign.TrySetDockOrder("britain", "yokosuka"));
        Check(campaign.TrySetDockOrder("britain", "vancouver"));
        int duration = (int)map.FindRoute("western-pacific", "vancouver")!.Months;
        campaign.NextTurn();
        Check(Station(campaign, "britain").Route is { NextLocationId: "central-pacific", RemainingLegMonths: 3 });
        var folder = Directory.CreateTempSubdirectory("openuad-pacific-");
        string path = Path.Combine(folder.FullName, "crossing.openuad");
        try
        {
            OpenUadCampaignSave.Write(path, campaign);
            var loaded = OpenUadCampaignSave.Read(path, campaign.Params, null);
            Check(Station(loaded, "britain") == Station(campaign, "britain"));
            while (loaded.CurrentTurn < duration) loaded.NextTurn();
            Check(Station(loaded, "britain") is { LocationId: "vancouver", Route: null });
        }
        finally
        {
            File.Delete(path);
            folder.Delete();
        }
    }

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
