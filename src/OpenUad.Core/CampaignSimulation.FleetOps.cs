using System;
using System.Collections.Generic;
using System.Linq;
using OpenUad.Core.Battle;
using OpenUad.Core.ShipDesign;
using OpenUad.Data;

namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    internal const int LimitedRole = 2;

    /// <summary>The ship's campaign role: the saved value for imported ships, else the ship's own.</summary>
    public static int RoleOf(FleetShip ship) => ship.ImportedState?.Role ?? ship.Role;

    private bool ShipInPort(NationState nation, FleetShip ship)
    {
        if (ship.ImportedState is { } state)
            return state.Status is SavedVesselStatus.InPort or SavedVesselStatus.Repairing or SavedVesselStatus.Mothballed
                or SavedVesselStatus.LowCrew or SavedVesselStatus.Commissioning;
        if (ship.Mothballed || ship.Refitting) return FleetTheatre?.StationFor(nation.Id) is null or { Position: FleetPosition.HomePort };
        return FleetTheatre?.StationFor(nation.Id) is null or { Position: FleetPosition.HomePort };
    }

    private int ShipIndex(NationState nation, FleetShip ship)
    {
        int index = nation.Fleet.FindIndex(s => ReferenceEquals(s, ship));
        if (index < 0) index = nation.Fleet.FindIndex(s => string.Equals(s.Name, ship.Name, StringComparison.Ordinal));
        return index;
    }

    private bool CanActOnShip(NationState nation, FleetShip ship, out int index)
    {
        index = -1;
        if (!IsAtTurnBoundary || HasPendingFleetBattle || PendingWartimeEncounter is not null || !Nations.Contains(nation) ||
            !nation.IsHuman || nation.IsDisabled) return false;
        index = ShipIndex(nation, ship);
        return index >= 0 && !nation.Fleet[index].IsSunk;
    }

    public bool SetShipRole(NationState nation, FleetShip ship, int role, out string? problem)
    {
        problem = null;
        if (role is < 0 or > 5) { problem = "Unknown role."; return false; }
        if (!CanActOnShip(nation, ship, out int index)) { problem = "Wait for the turn to end."; return false; }
        var current = nation.Fleet[index];
        if (current.ImportedState is { } state)
            nation.Fleet[index] = current with { Role = role, ImportedState = state with { Role = role } };
        else
            nation.Fleet[index] = current with { Role = role };
        return true;
    }

    public bool SetShipRepairPriority(NationState nation, FleetShip ship, int priority, out string? problem)
    {
        problem = null;
        if (priority is < 0 or > 3) { problem = "Unknown repair priority."; return false; }
        if (!CanActOnShip(nation, ship, out int index)) { problem = "Wait for the turn to end."; return false; }
        nation.Fleet[index] = nation.Fleet[index] with { RepairPriority = priority };
        return true;
    }

    public static string RoleName(int role) => role switch
    {
        1 => "Sea Control", 2 => "Limited", 3 => "Invade", 4 => "Protect", 5 => "Defend", _ => "In Being",
    };

    public static string RepairPriorityName(int priority) => priority switch
    {
        0 => "Low", 2 => "High", 3 => "Very High", _ => "Medium",
    };

    /// <summary>Lays a ship up in reserve (or brings it back). A ship at sea or under refit cannot be laid up.</summary>
    public bool ToggleMothball(NationState nation, FleetShip ship, out string? problem)
    {
        problem = null;
        if (!CanActOnShip(nation, ship, out int index)) { problem = "Wait for the turn to end."; return false; }
        var current = nation.Fleet[index];
        if (!ShipInPort(nation, current)) { problem = "The ship must be in port."; return false; }
        if (current.ImportedState is { } state)
        {
            if (state.Status == SavedVesselStatus.Refitting) { problem = "The ship is being refitted."; return false; }
            if (state.Status == SavedVesselStatus.Mothballed)
            {
                var restored = CheckLowCrew(state with { Status = SavedVesselStatus.InPort }, Params);
                nation.Fleet[index] = current with { ImportedState = restored };
            }
            else
            {
                nation.Fleet[index] = current with { ImportedState = state with { Status = SavedVesselStatus.Mothballed } };
            }
            return true;
        }
        if (current.Refitting) { problem = "The ship is being refitted."; return false; }
        nation.Fleet[index] = current with { Mothballed = !current.Mothballed };
        return true;
    }

    /// <summary>Scrap income: a share of the design's price.</summary>
    public float ScrapIncome(FleetShip ship)
    {
        float price = ship.DesignCost ?? ship.Spec.Price;
        if (!(price > 0f)) price = ship.Spec.Tonnage * 200f;
        return price * Params.GetFloat("scrap_income_rate", 0.05f);
    }

    public bool ScrapShip(NationState nation, FleetShip ship, out string? problem)
    {
        problem = null;
        if (!CanActOnShip(nation, ship, out int index)) { problem = "Wait for the turn to end."; return false; }
        var current = nation.Fleet[index];
        if (!ShipInPort(nation, current)) { problem = "The ship must be in port to be scrapped."; return false; }
        if (current.ImportedState is { Status: SavedVesselStatus.Building or SavedVesselStatus.Commissioning })
        {
            problem = "A ship under construction cannot be scrapped.";
            return false;
        }
        float refund = ScrapIncome(current);
        nation.Cash += refund;
        if (current.ImportedState is { } state && nation.ImportedEconomy is { } economy && current.Spec.TotalCrew > 0f)
        {
            int crew = (int)MathF.Round(current.Spec.TotalCrew * Math.Clamp(state.CrewPercent ?? 1f, 0f, 1f));
            nation.ImportedEconomy = economy with { CrewPool = (economy.CrewPool ?? 0) + crew };
        }
        nation.Fleet.RemoveAt(index);
        Report("Fleet", $"{nation.DisplayName} scrapped {current.Name} for ${refund:N0}.");
        return true;
    }

    /// <summary>Moves an imported ship between the nation's own ports.</summary>
    public bool TryChangeShipPort(NationState nation, FleetShip ship, string portId, out string? problem)
    {
        problem = null;
        if (!CanActOnShip(nation, ship, out int index)) { problem = "Wait for the turn to end."; return false; }
        var current = nation.Fleet[index];
        if (current.ImportedState is not { } state) { problem = "Only saved ships have individual ports; your fleet lies at its home port."; return false; }
        if (state.Status is SavedVesselStatus.AtSea or SavedVesselStatus.Building or SavedVesselStatus.Refitting)
        {
            problem = "The ship must be in port.";
            return false;
        }
        var port = ImportedPorts.FirstOrDefault(p => string.Equals(p.Id, portId, StringComparison.Ordinal));
        if (port is null) { problem = "Unknown port."; return false; }
        var owned = Provinces.Where(p => p.ControllerId == nation.Id).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        if (port.ProvinceId is null || !owned.Contains(port.ProvinceId)) { problem = "The port is not yours."; return false; }
        nation.Fleet[index] = current with
        {
            ImportedState = state with
            {
                Port = port.Id, Location = port.SeaAreaId,
                Status = state.Status == SavedVesselStatus.Repairing ? SavedVesselStatus.InPort : state.Status,
            },
        };
        Report("Fleet", $"{current.Name} moved to port {port.Id}.");
        return true;
    }

    /// <summary>Places a damaged ship in port under repair.</summary>
    public bool OrderRepair(NationState nation, FleetShip ship, out string? problem)
    {
        problem = null;
        if (!CanActOnShip(nation, ship, out int index)) { problem = "Wait for the turn to end."; return false; }
        var current = nation.Fleet[index];
        if (current.Condition >= 1f && current.ImportedState?.RepairProgress is not < 100f) { problem = "The ship needs no repair."; return false; }
        if (!ShipInPort(nation, current)) { problem = "The ship must be in port."; return false; }
        if (current.ImportedState is { } state)
        {
            if (state.Status is SavedVesselStatus.Building or SavedVesselStatus.Refitting or SavedVesselStatus.Mothballed)
            {
                problem = "The ship cannot be repaired in its current state.";
                return false;
            }
            nation.Fleet[index] = current with { ImportedState = state with { Status = SavedVesselStatus.Repairing, RepairProgress = 0f, RepairPaused = false } };
        }
        else if (current.Mothballed || current.Refitting)
        {
            problem = "The ship is laid up or refitting.";
            return false;
        }
        return true;
    }

    private static int RepairMonths(FleetShip ship) => Math.Max(1, ConstructionMonths(ship.Spec.Tonnage) / 2);

    /// <summary>Starts refitting a ship in port to another ship's design; the cost is paid up front.</summary>
    public bool BeginRefit(NationState nation, FleetShip ship, FleetShip target, out float cost, out string? problem)
    {
        cost = 0f;
        problem = null;
        if (!CanActOnShip(nation, ship, out int index)) { problem = "Wait for the turn to end."; return false; }
        var current = nation.Fleet[index];
        if (!ShipInPort(nation, current)) { problem = "The ship must be in port."; return false; }
        if (current.ImportedState is { Status: SavedVesselStatus.Building or SavedVesselStatus.Refitting } ||
            current.Refitting || current.Mothballed)
        {
            problem = "The ship is already building, refitting or laid up.";
            return false;
        }
        bool sameDesign = current.Blueprint is { } old && target.Blueprint is { } next &&
            old.HullPartName == next.HullPartName && MathF.Abs(old.TargetDisplacementTons - next.TargetDisplacementTons) < 1f &&
            MathF.Abs(old.DesignSpeedKnots - next.DesignSpeedKnots) < 0.01f &&
            old.Armor == next.Armor && old.PlacedParts.Count == next.PlacedParts.Count &&
            old.PlacedParts.Zip(next.PlacedParts).All(p => p.First.MountKey == p.Second.MountKey && p.First.PartName == p.Second.PartName);
        if (sameDesign)
        {
            problem = "The ship already has that design.";
            return false;
        }
        float designCost = target.DesignCost ?? target.Spec.Price;
        if (!(designCost > 0f)) designCost = target.Spec.Tonnage * 200f;
        cost = designCost * Params.GetFloat("refit_cost_fraction", 0.4f);
        if (!double.IsFinite(nation.Cash) || nation.Cash < cost) { problem = "Not enough cash for the refit."; return false; }
        int months = Math.Max(1, ConstructionMonths(target.Spec.Tonnage) / 2);
        nation.Cash -= cost;
        var updated = current with
        {
            RefitSpec = target.Spec, RefitBlueprint = target.Blueprint, RefitHullPartName = target.HullPartName,
            RefitDesignCost = target.DesignCost ?? designCost, RefitMonths = months, RefitProgress = 0f, RefitPaused = false,
            Refitting = current.ImportedState is null,
        };
        if (current.ImportedState is { } state)
            updated = updated with { ImportedState = state with { Status = SavedVesselStatus.Refitting, RefitProgress = 0f, RefitPaused = false } };
        nation.Fleet[index] = updated;
        Report("Fleet", $"{current.Name} begins refit ({months} months, ${cost:N0}).");
        return true;
    }

    public bool SetRefitPaused(NationState nation, FleetShip ship, bool paused, out string? problem)
    {
        problem = null;
        if (!CanActOnShip(nation, ship, out int index)) { problem = "Wait for the turn to end."; return false; }
        var current = nation.Fleet[index];
        if (current.ImportedState is { Status: SavedVesselStatus.Refitting } state)
            nation.Fleet[index] = current with { ImportedState = state with { RefitPaused = paused } };
        else if (current.Refitting)
            nation.Fleet[index] = current with { RefitPaused = paused };
        else { problem = "The ship is not being refitted."; return false; }
        return true;
    }

    public bool CancelRefit(NationState nation, FleetShip ship, out string? problem)
    {
        problem = null;
        if (!CanActOnShip(nation, ship, out int index)) { problem = "Wait for the turn to end."; return false; }
        var current = nation.Fleet[index];
        bool was = current.Refitting || current.ImportedState?.Status == SavedVesselStatus.Refitting;
        if (!was) { problem = "The ship is not being refitted."; return false; }
        var cleared = current with
        {
            Refitting = false, RefitProgress = 0f, RefitPaused = false, RefitMonths = 0, RefitSpec = null,
            RefitBlueprint = null, RefitHullPartName = null, RefitDesignCost = null,
        };
        if (current.ImportedState is { } state)
            cleared = cleared with { ImportedState = state with { Status = SavedVesselStatus.InPort, RefitProgress = 0f, RefitPaused = false } };
        nation.Fleet[index] = cleared;
        return true;
    }

    /// <summary>Applies an own-built ship's refit design once its refit completes, with a chance to correct a flaw.</summary>
    private FleetShip ApplyRefit(FleetShip ship, NationState nation)
    {
        var spec = ship.RefitSpec ?? ship.Spec;
        var blueprint = ship.RefitBlueprint ?? ship.Blueprint;
        float? cost = ship.RefitDesignCost ?? ship.DesignCost;
        string? flaw = ship.ConstructionFlaw;
        if (flaw is not null)
        {
            float chance = Math.Clamp(Params.GetFloat("refit_flaws_repair_base", 0.25f), 0f, 1f);
            var random = new BattleRandom(AiPersonality.Mix($"refit-flaw/{nation.Id}/{ship.Name}/{CurrentTurn}", RandomSeed));
            if (chance > 0f && random.NextFloat() < chance)
            {
                flaw = null;
                Report("Fleet", $"{ship.Name} had its {ship.ConstructionFlaw} flaw corrected during refit.");
            }
        }
        var updated = ship with
        {
            Spec = spec, Blueprint = blueprint, HullPartName = ship.RefitHullPartName ?? ship.HullPartName,
            DesignCost = cost, Refitting = false, RefitProgress = 0f, RefitPaused = false, RefitMonths = 0,
            RefitSpec = null, RefitBlueprint = null, RefitHullPartName = null, RefitDesignCost = null,
            Condition = 1f, ConstructionFlaw = flaw,
        };
        if (updated.ImportedState is { } state)
            updated = updated with
            {
                ImportedState = state with { Status = SavedVesselStatus.InPort, RefitProgress = 0f, RefitPaused = false },
            };
        return updated;
    }

    /// <summary>
    /// End-of-month ship upkeep: repairs, refits (imported and table-built ships), and routine dockyard repair of
    /// own ships in port. Repair priority scales how quickly repairs and refits finish.
    /// </summary>
    private void AdvanceShipsInService(NationState nation)
    {
        bool homePort = FleetTheatre?.StationFor(nation.Id) is null or { Position: FleetPosition.HomePort };
        float blockadeFactor = nation.IsBlockaded
            ? Math.Clamp(1f - Params.GetFloat("blockade_repair_penalty", 0.25f), 0f, 1f) : 1f;
        for (int i = 0; i < nation.Fleet.Count; i++)
        {
            var ship = nation.Fleet[i];
            if (ship.IsSunk) continue;
            float priority = RepairPriorityFactor(ship.RepairPriority);
            if (ship.ImportedState is { } state)
            {
                if (state.Status == SavedVesselStatus.Repairing && state.RepairPaused != true)
                {
                    float progress = state.RepairProgress ?? 0f;
                    progress = MathF.Min(100f, progress + 100f / RepairMonths(ship) * priority * blockadeFactor);
                    var next = state with { RepairProgress = progress };
                    if (progress >= 100f - 0.0001f)
                    {
                        next = CheckLowCrew(next with { Status = SavedVesselStatus.InPort, RepairProgress = 100f }, Params);
                        Report("Fleet", $"{ship.Name} finished repairs.");
                    }
                    nation.Fleet[i] = ship with { ImportedState = next };
                }
                else if (state.Status == SavedVesselStatus.Refitting && state.RefitPaused != true)
                {
                    int months = ship.RefitMonths > 0 ? ship.RefitMonths : Math.Max(1, ConstructionMonths(ship.Spec.Tonnage) / 2);
                    float progress = MathF.Min(100f, (state.RefitProgress ?? ship.RefitProgress) + 100f / months * priority * blockadeFactor);
                    if (progress >= 100f - 0.0001f)
                    {
                        nation.Fleet[i] = ApplyRefit(ship with { RefitProgress = progress }, nation);
                        Report("Fleet", $"{ship.Name} finished its refit.");
                    }
                    else
                    {
                        nation.Fleet[i] = ship with { RefitProgress = progress, ImportedState = state with { RefitProgress = progress } };
                    }
                }
                continue;
            }
            if (ship.Refitting && !ship.RefitPaused)
            {
                int months = Math.Max(1, ship.RefitMonths);
                float progress = MathF.Min(100f, ship.RefitProgress + 100f / months * priority * blockadeFactor);
                if (progress >= 100f - 0.0001f)
                {
                    nation.Fleet[i] = ApplyRefit(ship with { RefitProgress = progress }, nation);
                    Report("Fleet", $"{ship.Name} finished its refit.");
                }
                else nation.Fleet[i] = ship with { RefitProgress = progress };
                continue;
            }
            if (ship.Mothballed || ship.Refitting) continue;
            if (!homePort || ship.Condition >= 1f) continue;
            float rate = RepairPerTurn * priority * blockadeFactor;
            nation.Fleet[i] = ship with { Condition = MathF.Min(1f, ship.Condition + rate) };
        }
    }

    internal static float RepairPriorityFactor(int priority) => priority switch
    {
        0 => 0.5f,
        2 => 1.5f,
        3 => 2f,
        _ => 1f,
    };

    /// <summary>Cancels a shipyard order and refunds part of what was paid.</summary>
    public bool CancelShipyardOrder(NationState nation, int index, out double refund)
    {
        refund = 0d;
        if (!IsAtTurnBoundary || !Nations.Contains(nation) || !nation.IsHuman || index < 0 || index >= nation.ShipyardQueue.Count)
            return false;
        var order = nation.ShipyardQueue[index];
        refund = order.PaidCost * Params.GetFloat("shipyard_cancel_refund", 0.5f);
        nation.Cash += refund;
        nation.ShipyardQueue.RemoveAt(index);
        Report("Shipyard", $"{nation.DisplayName} cancelled {order.Ship.Name}; ${refund:N0} refunded.");
        return true;
    }
}
