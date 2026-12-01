using SentisOptimisations.Commands;
using Xunit;

namespace SentisOptimisations.Tests
{
    public class StationRepairTests
    {
        [Theory]
        [InlineData(0L, false, false)]
        [InlineData(101L, true, false)]
        [InlineData(101L, false, true)]
        public void Only_a_missing_nonzero_grid_id_needs_repair(long id, bool registered, bool repair)
        {
            Assert.Equal(repair, StationRepairCommands.HasLostGrid(id, registered));
        }

        [Theory]
        [InlineData(0L, 1, "NPC 42 Example", null, true)]
        [InlineData(0L, 1, null, "NPC 42 Example", true)]
        [InlineData(123L, 1, "NPC 42 Example", null, false)]
        [InlineData(0L, 2, "NPC 42 Example", null, false)]
        [InlineData(0L, 1, "NPC 142 Example", null, false)]
        [InlineData(0L, 1, "Admin Safe Zone", null, false)]
        public void Only_an_unshared_matching_station_zone_can_be_closed(long blockId, int references, string name, string displayName, bool close)
        {
            Assert.Equal(close, StationRepairCommands.CanCloseZone(blockId, references, "NPC 42 Example", name, displayName));
        }
    }
}
