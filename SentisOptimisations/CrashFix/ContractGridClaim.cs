using System;
using System.Collections.Generic;
using System.Reflection;
using Sandbox.Game.Contracts;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;
using Torch.Managers.PatchManager;
using VRage.Game.ObjectBuilders.Components.Contracts;
using VRage.Library.Utils;

namespace SentisOptimisationsPlugin.CrashFix
{
    /// <summary>
    /// A contract's grid that a player has started on (salvage, hauling, PvE bounty) is not taken away and spawned
    /// whole again when the player flies off and comes back.
    ///
    /// <c>MyContractWithSpawnableGrid</c> spawns the grid when an owner comes within the view distance. It closes the
    /// grid when every owner is farther than 1.1 view distances, unless <c>m_claimTimerStarted</c> is set, and the next
    /// approach spawns a fresh prefab with full cargo. The flag is set only by <c>OnClaimTimerStarted</c>, a handler of
    /// the NPC claim system's <c>ClaimTimerStarted</c>. That event fires on damage, a block cut or added, a split, an
    /// ownership change, the grid's inventories changing, or the grid joined to a player's. The game subscribes the
    /// handler when the contract is accepted, and at a world load only when the grid was already spawned
    /// (<c>BeforeStart</c>). A contract accepted before a restart whose grid spawned after it never hears the event:
    /// the grid could be looted, left and found whole again, without end.
    ///
    /// Here every active contract's handler is subscribed after the load. As a safety net, a contract whose grid has a
    /// running claim timer but no flag gets the flag the game's own way (its handler) before its update can close the grid.
    /// </summary>
    [PatchShim]
    public static class ContractGridClaim
    {
        private const BindingFlags Own = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly Type Contract = typeof(MyContractWithSpawnableGrid);
        private static readonly FieldInfo ClaimStarted = Contract.GetField("m_claimTimerStarted", Own);
        private static readonly FieldInfo Spawned = Contract.GetField("m_spawned", Own);
        private static readonly FieldInfo SpawnInProgress = Contract.GetField("m_spawnInProgress", Own);
        private static readonly FieldInfo GridIds = Contract.GetField("m_gridEntityIds", Own);
        private static readonly MethodInfo Handler = Contract.GetMethod("OnClaimTimerStarted", Own, null, new[] { typeof(long) }, null);

        /// <summary>Contracts subscribed after a load that the game had left without the handler, since the start.</summary>
        public static long Resubscribed;

        /// <summary>Contracts the safety net gave the flag (a claim timer running, the handler not told), since the start.</summary>
        public static long Caught;

        // this load's counts, written to the log once the contract system's BeforeStart is through
        private static int _loadSubscribed;
        private static int _loadLeftWithout;

        public static void Patch(PatchContext ctx) => global::SentisOptimisations.PatchGuard.Run("ContractGridClaim", ctx, c =>
        {
            if (ClaimStarted == null || Spawned == null || SpawnInProgress == null || GridIds == null)
                throw new MissingFieldException("MyContractWithSpawnableGrid: a field of the grid's claim is not in this game");
            if (Handler == null) throw new MissingMethodException("MyContractWithSpawnableGrid.OnClaimTimerStarted");
            const BindingFlags declared = BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly;
            var beforeStart = Contract.GetMethod("BeforeStart", declared, null, Type.EmptyTypes, null)
                              ?? throw new MissingMethodException("MyContractWithSpawnableGrid.BeforeStart");
            var update = Contract.GetMethod("Update", declared, null, new[] { typeof(MyTimeSpan) }, null)
                         ?? throw new MissingMethodException("MyContractWithSpawnableGrid.Update");
            var systemStart = typeof(MySessionComponentContractSystem).GetMethod("BeforeStart", declared, null, Type.EmptyTypes, null)
                              ?? throw new MissingMethodException("MySessionComponentContractSystem.BeforeStart");
            c.GetPattern(beforeStart).Suffixes.Add(typeof(ContractGridClaim).GetMethod(nameof(BeforeStartSuffix), BindingFlags.Static | BindingFlags.NonPublic));
            c.GetPattern(update).Prefixes.Add(typeof(ContractGridClaim).GetMethod(nameof(UpdatePrefix), BindingFlags.Static | BindingFlags.NonPublic));
            c.GetPattern(systemStart).Suffixes.Add(typeof(ContractGridClaim).GetMethod(nameof(SystemStartSuffix), BindingFlags.Static | BindingFlags.NonPublic));
        });

        // after every contract's BeforeStart at a load: one line of what was subscribed
        private static void SystemStartSuffix()
        {
            if (!Sync.IsServer) return;
            SentisOptimisationsPlugin.Log.Info($"ContractGridClaim: {_loadSubscribed} active contracts with a grid subscribed to the claim timer after load, " +
                                               $"{_loadLeftWithout} of them the game had left without");
            _loadSubscribed = 0;
            _loadLeftWithout = 0;
        }

        private static Action<long> HandlerOf(MyContractWithSpawnableGrid contract) =>
            (Action<long>)Delegate.CreateDelegate(typeof(Action<long>), contract, Handler);

        // after the game's BeforeStart: one subscription for every active contract, whatever the game did
        private static void BeforeStartSuffix(MyContractWithSpawnableGrid __instance)
        {
            try
            {
                if (!Sync.IsServer || __instance.State != MyContractStateEnum.Active) return;
                var claims = MySession.Static?.NPCGridClaimSystem;
                if (claims == null) return;
                var handler = HandlerOf(__instance);
                // a delegate of the same method on the same contract is equal: this drops the game's own, if it made one
                claims.ClaimTimerStarted -= handler;
                claims.ClaimTimerStarted += handler;
                _loadSubscribed++;
                if (!(bool)Spawned.GetValue(__instance) || ((List<long>)GridIds.GetValue(__instance)).Count == 0)
                {
                    Resubscribed++;
                    _loadLeftWithout++;
                }
            }
            catch (Exception e)
            {
                SentisOptimisationsPlugin.Log.Error(e, "ContractGridClaim: could not subscribe a contract to the claim timer");
            }
        }

        // before the game's update decides to close the grid: a running claim timer means the grid is the player's work
        private static void UpdatePrefix(MyContractWithSpawnableGrid __instance)
        {
            try
            {
                if (!Sync.IsServer || __instance.State != MyContractStateEnum.Active) return;
                if ((bool)ClaimStarted.GetValue(__instance) || !(bool)Spawned.GetValue(__instance) || (bool)SpawnInProgress.GetValue(__instance)) return;
                var claims = MySession.Static?.NPCGridClaimSystem;
                if (claims == null) return;
                foreach (var gridId in (List<long>)GridIds.GetValue(__instance))
                {
                    if (!claims.GetFramesElapsed(gridId).HasValue) continue;
                    HandlerOf(__instance)(gridId);
                    Caught++;
                    SentisOptimisationsPlugin.Log.Warn($"ContractGridClaim: contract {__instance.Id} ({__instance.GetType().Name}) " +
                                                       $"missed its grid {gridId}'s claim timer; the grid is kept");
                    return;
                }
            }
            catch (Exception e)
            {
                SentisOptimisationsPlugin.Log.Error(e, "ContractGridClaim: could not check a contract's claim timer");
            }
        }
    }
}
