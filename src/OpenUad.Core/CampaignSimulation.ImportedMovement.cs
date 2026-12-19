namespace OpenUad.Core;

public sealed partial class CampaignSimulation
{
    private void AdvanceImportedTaskForcePaths()
    {
        if (ImportedTaskForces.Count == 0) return;
        var forces = new SavedTaskForce[ImportedTaskForces.Count];
        for (int i = 0; i < forces.Length; i++)
        {
            var force = ImportedTaskForces[i];
            // The saved route already contains the monthly movement points.
            // Battle handling, path recalculation and arrival are separate operations.
            forces[i] = !force.PathInvalid && force.PendingBattleTurn != CurrentTurn &&
                force.VesselIds.Count > 0 && force.PathIndex >= 0 && force.PathIndex < force.Path.Count - 1
                ? force with { PathIndex = force.PathIndex + 1, Position = force.Path[force.PathIndex + 1] }
                : force;
        }
        ImportedTaskForces = forces;
    }
}
