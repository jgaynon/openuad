using OpenUad.Core.Battle;

namespace OpenUad.Core;

public sealed record ShipyardOrder(FleetShip Ship, double PaidCost, int MonthsRemaining);

public sealed partial class CampaignSimulation
{
    /// <summary>OpenUAD's monthly construction estimate for one yard building one ship at a time.</summary>
    public static int ConstructionMonths(float tonnage) =>
        float.IsFinite(tonnage) && tonnage > 0f ? (int)Math.Clamp(Math.Ceiling(tonnage / 4_000d), 1d, 120d) : 0;

    public bool CanPlaceShipOrder(NationState nation, double cost) =>
        IsAtTurnBoundary && nation.IsHuman && Nations.Contains(nation) && double.IsFinite(nation.Cash) &&
        double.IsFinite(cost) && cost > 0d && cost <= nation.Cash && FleetCanReceiveShips(nation);

    public bool TryOrderShip(NationState nation, FleetShip ship, double cost)
    {
        int months = ConstructionMonths(ship.Spec.Tonnage);
        if (!CanPlaceShipOrder(nation, cost) || months <= 0 || string.IsNullOrWhiteSpace(ship.Name) ||
            ship.Spec.Name != ship.Name || ship.IsSunk || ship.Condition != 1f || ship.IsStartingShip ||
            nation.Fleet.Any(existing => existing.Name == ship.Name) ||
            nation.Shipyard.Any(order => order.Ship.Name == ship.Name))
            return false;

        nation.ShipyardQueue.Add(new ShipyardOrder(ship, cost, months));
        nation.Cash -= cost;
        return true;
    }

    private bool FleetCanReceiveShips(NationState nation) =>
        FleetTheatre?.StationFor(nation.Id) is null or { Position: FleetPosition.HomePort };

    private void AdvanceShipyard(NationState nation)
    {
        var queue = nation.ShipyardQueue;
        int building = queue.FindIndex(order => order.MonthsRemaining > 0);
        if (building >= 0) queue[building] = queue[building] with { MonthsRemaining = queue[building].MonthsRemaining - 1 };
        if (!FleetCanReceiveShips(nation)) return;
        while (queue.Count > 0 && queue[0].MonthsRemaining == 0)
        {
            nation.Fleet.Add(queue[0].Ship);
            queue.RemoveAt(0);
        }
    }
}
