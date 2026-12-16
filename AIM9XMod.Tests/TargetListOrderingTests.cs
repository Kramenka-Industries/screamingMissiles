using AIM9XMod.Logic;

namespace AIM9XMod.Tests;

public class TargetListOrderingTests
{
    [Fact]
    public void SelectPrimaryIndex_PicksIndexZeroWhenValid()
    {
        // CombatHUD.targetList[0] is the diamond-marked target.
        int index = TargetListOrdering.SelectPrimaryIndex(4, _ => true);
        Assert.Equal(0, index);
    }

    [Fact]
    public void SelectPrimaryIndex_SkipsRejectedEntriesFromTheFront()
    {
        // Entries 0 and 1 invalid (e.g. friendly / no IR signature).
        int index = TargetListOrdering.SelectPrimaryIndex(4, i => i >= 2);
        Assert.Equal(2, index);
    }

    [Fact]
    public void SelectPrimaryIndex_ReturnsMinusOneWhenNothingIsValid()
    {
        Assert.Equal(-1, TargetListOrdering.SelectPrimaryIndex(3, _ => false));
        Assert.Equal(-1, TargetListOrdering.SelectPrimaryIndex(0, _ => true));
    }

    [Theory]
    [InlineData(0, 3, 0)]
    [InlineData(2, 3, 2)]
    [InlineData(3, 3, 0)]
    [InlineData(7, 3, 1)]
    [InlineData(-1, 3, 2)]
    [InlineData(5, 0, 0)]
    public void NextRoundRobinIndex_WrapsCursorIntoCandidateRange(int cursor, int count, int expected)
    {
        Assert.Equal(expected, TargetListOrdering.NextRoundRobinIndex(cursor, count));
    }

    [Fact]
    public void AdvanceRoundRobinCursor_CyclesAcrossTargets()
    {
        int cursor = 0;
        var picks = new List<int>();
        for (int shot = 0; shot < 5; shot++)
        {
            picks.Add(TargetListOrdering.NextRoundRobinIndex(cursor, 3));
            cursor = TargetListOrdering.AdvanceRoundRobinCursor(cursor, 3);
        }

        Assert.Equal(new[] { 0, 1, 2, 0, 1 }, picks);
    }

    [Fact]
    public void IndicesPrimaryFirst_WalksForwardFromZero()
    {
        Assert.Equal(new[] { 0, 1, 2, 3 }, TargetListOrdering.IndicesPrimaryFirst(4));
        Assert.Empty(TargetListOrdering.IndicesPrimaryFirst(0));
    }
}
