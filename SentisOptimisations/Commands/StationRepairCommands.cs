using System;
using System.Linq;
using System.Reflection;
using NLog;
using Sandbox;
using Sandbox.Game.Entities;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;
using Torch.Commands;
using Torch.Commands.Permissions;
using VRage.Game.Entity;
using VRage.Game.ModAPI;

namespace SentisOptimisations.Commands
{
    public class StationRepairCommands : CommandModule
    {
        private const string Usage = "!stations repair [apply] - найти NPC-станции с потерянным гридом; apply сбрасывает битые привязки";
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly PropertyInfo Resources = typeof(MyFactionStation).GetProperty("ResourcesGenerator", Instance);
        private static readonly MethodInfo ClearCache = Resources?.PropertyType.GetMethod("ClearBlocksCache", Instance, null, Type.EmptyTypes, null);

        [Command("stations repair", Usage)]
        [Permission(MyPromoteLevel.Admin)]
        public void Repair()
        {
            var context = Context;
            var args = context.Args;
            if (args.Count > 1 || (args.Count == 1 && !string.Equals(args[0], "apply", StringComparison.OrdinalIgnoreCase)))
            {
                context.Respond(Usage);
                return;
            }
            var apply = args.Count == 1;
            var session = MySession.Static;
            var game = MySandboxGame.Static;
            if (game == null || session == null)
            {
                context.Respond("Мир ещё не загружен.");
                return;
            }
            void RunInSession() => context.Respond(ReferenceEquals(session, MySession.Static) ? Run(apply) : "Мир сменился. Ничего не изменено.");
            if (game.UpdateThread == System.Threading.Thread.CurrentThread) RunInSession();
            else game.Invoke(RunInSession, "SO station repair");
        }

        public static bool HasLostGrid(long stationEntityId, bool entityRegistered) => stationEntityId != 0 && !entityRegistered;

        public static bool CanCloseZone(long blockId, int references, string expectedName, string name, string displayName) =>
            blockId == 0 && references == 1 &&
            (string.Equals(name, expectedName, StringComparison.Ordinal) || string.Equals(displayName, expectedName, StringComparison.Ordinal));

        internal static string Run(bool apply)
        {
            var session = MySession.Static;
            var economy = session?.GetComponent<MySessionComponentEconomy>();
            if (session?.Ready != true || session.Settings?.EnableEconomy != true || economy == null)
                return "Мир ещё не загружен или экономика отключена.";
            if (apply && ClearCache == null)
                return "Не найден кэш ресурсов NPC-станций. Ничего не изменено.";

            var stations = session.Factions.SelectMany(pair => pair.Value.Stations.OfType<MyFactionStation>()
                .Select(station => (Faction: pair.Value, Station: station))).ToList();
            var zoneRefs = stations.Where(s => s.Station.SafeZoneEntityId != 0).ToLookup(s => s.Station.SafeZoneEntityId);
            int candidates = 0, repaired = 0, zones = 0, kept = 0, errors = 0;
            var names = new System.Collections.Generic.List<string>();
            foreach (var (faction, station) in stations)
            {
                var gridId = station.StationEntityId;
                if (gridId == 0 || !HasLostGrid(gridId, MyEntities.TryGetEntityById(gridId, out MyEntity _, allowClosed: true))) continue;
                var zoneId = station.SafeZoneEntityId;
                MyEntity oldZone = null;
                if (zoneId != 0) MyEntities.TryGetEntityById(zoneId, out oldZone, allowClosed: true);
                var expectedName = $"{faction.Tag} {station.Id} {station.Name}";
                var close = oldZone is MySafeZone zone && !zone.MarkedForClose && !zone.Closed &&
                    CanCloseZone(zone.SafeZoneBlockId, zoneRefs[zoneId].Count(), expectedName, zone.Name, zone.DisplayName);
                candidates++;
                if (names.Count < 10) names.Add($"{faction.Tag} {station.Name} ({station.Id})");
                if (oldZone != null && !close) kept++;
                if (!apply)
                {
                    if (close) zones++;
                    continue;
                }
                try
                {
                    ClearCache.Invoke(Resources.GetValue(station), null);
                    economy.RemoveStationGrid(gridId);
                    // A nonzero grid ID makes the cell generator skip spawning even if the grid is gone.
                    station.StationEntityId = 0;
                    station.SafeZoneEntityId = 0;
                    repaired++;
                    if (close)
                    {
                        oldZone.Close();
                        zones++;
                    }
                    if (DiagLog.On) Log.Info($"stations repair: {expectedName}, detached grid {gridId} and zone {zoneId}, closed zone: {close}");
                }
                catch (Exception e)
                {
                    errors++;
                    Log.Error(e, $"stations repair: {expectedName}, grid {gridId}, zone {zoneId}");
                }
            }

            var text = $"NPC-станций проверено: {stations.Count}, с потерянным гридом: {candidates}";
            if (names.Count != 0) text += ": " + string.Join(", ", names) + (candidates > names.Count ? ", …" : "");
            if (apply)
                return text + $". Привязки сброшены: {repaired}, зон закрыто: {zones}, не тронуто зон: {kept}, ошибок: {errors}. " +
                    "Гриды и зоны создаст игра при подлёте.";
            return text + $". Осиротевших зон к закрытию: {zones}, не тронем зон: {kept}. Без изменений; для ремонта добавьте apply.";
        }
    }
}
