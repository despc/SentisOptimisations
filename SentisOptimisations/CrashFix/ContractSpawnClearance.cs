using System;
using System.Reflection;
using Sandbox.Game.Contracts;
using Torch.Managers.PatchManager;

namespace SentisOptimisationsPlugin.CrashFix
{
    /// <summary>
    /// A space salvage contract's grid is not spawned onto a ship that is already at the contract's point.
    ///
    /// <c>MyContractWithSpawnableGrid</c> does not spawn the grid when the contract is accepted. Its update (every 1.67 s)
    /// spawns it when an owner comes within the view distance, at the contract's stored point. The game checks the place
    /// for its other contracts (<c>RevalidateNonPlanetarySpawnPosition</c> true: <c>FindGravityFreePosition</c>), but a
    /// salvage contract answers false and its grid goes right onto the point, with no look at what is already there. A
    /// player who jumped onto the contract's GPS (the jump drive keeps a jump off grids that exist, and the contract's grid
    /// does not yet) got the prefab spawned through his ship: on prod 03.12.2026 the ship flew apart and its pieces were
    /// cleaned up.
    ///
    /// Here a salvage contract answers true, as the game's other contracts do (the idea of Xenus' SalvageSpawnPositionPatch).
    /// The game then looks for a free sphere of 100 m (<c>FindFreePlaceCustom</c>: at the point or up to 400 m from it)
    /// and spawns there; with none found it spawns at the point, as before. The largest vanilla salvage prefab reaches
    /// about 56 m from its point. <c>FindGravityFreePosition</c> also moves a point out of natural gravity, but the game
    /// picks space salvage points only where there is none (<c>MyContractTypeSalvageStrategy</c>), so it does not move
    /// them. Planetary salvage does not read the property (its own branch of <c>Spawn</c>).
    ///
    /// A Torch prefix is fine here: the getter returns a bool, not a struct through a hidden buffer.
    /// </summary>
    [PatchShim]
    public static class ContractSpawnClearance
    {
        public static void Patch(PatchContext ctx) => global::SentisOptimisations.PatchGuard.Run("ContractSpawnClearance", ctx, c =>
        {
            var getter = typeof(MyContractSalvage)
                             .GetProperty("RevalidateNonPlanetarySpawnPosition", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                             ?.GetGetMethod(true)
                         ?? throw new MissingMethodException("MyContractSalvage.get_RevalidateNonPlanetarySpawnPosition");
            c.GetPattern(getter).Prefixes.Add(typeof(ContractSpawnClearance).GetMethod(nameof(RevalidatePrefix), BindingFlags.Static | BindingFlags.NonPublic));
        });

        // false = the game's getter is skipped and the answer is true: look for a free place before spawning
        private static bool RevalidatePrefix(ref bool __result)
        {
            __result = true;
            return false;
        }
    }
}
