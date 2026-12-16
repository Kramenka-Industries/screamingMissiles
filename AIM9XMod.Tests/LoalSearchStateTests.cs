using AIM9XMod.Logic;

namespace AIM9XMod.Tests;

public class LoalSearchStateTests
{
    [Fact]
    public void NewState_IsInactive()
    {
        var state = new LoalSearchState();
        Assert.Equal(LoalPhase.Inactive, state.Phase);
        Assert.False(state.IsActive);
        Assert.False(state.OnLockLost(1f, 8f));
    }

    [Fact]
    public void Begin_EntersSearchingWithZeroElapsed()
    {
        var state = new LoalSearchState();
        state.Begin(100f);

        Assert.Equal(LoalPhase.Searching, state.Phase);
        Assert.True(state.IsSearching);
        Assert.Equal(0f, state.SearchElapsed(100f));
        Assert.Equal(0f, state.SearchElapsed(90f)); // clock restarted (scene reload) -> clamped
    }

    [Fact]
    public void OnLockAcquired_FromSearching_EntersLocked()
    {
        var state = new LoalSearchState();
        state.Begin(0f);
        state.OnLockAcquired();

        Assert.Equal(LoalPhase.Locked, state.Phase);
        Assert.True(state.IsLocked);
    }

    [Fact]
    public void OnLockLost_WithinBudget_RearmsSearch()
    {
        var state = new LoalSearchState();
        state.Begin(0f);
        state.OnLockAcquired();

        Assert.True(state.OnLockLost(3f, 8f));
        Assert.Equal(LoalPhase.Searching, state.Phase);
        Assert.True(state.IsWithinSearchBudget(3f, 8f));
    }

    [Fact]
    public void OnLockLost_AfterBudget_GoesInactive()
    {
        var state = new LoalSearchState();
        state.Begin(0f);
        state.OnLockAcquired();

        Assert.False(state.OnLockLost(9f, 8f));
        Assert.Equal(LoalPhase.Inactive, state.Phase);
    }

    [Fact]
    public void ReacquireDoesNotExtendTheSearchBudget()
    {
        var state = new LoalSearchState();
        state.Begin(0f);
        state.OnLockAcquired();
        Assert.True(state.OnLockLost(6f, 8f));
        state.OnLockAcquired();

        // Total LOAL window is still measured from Begin(0).
        Assert.False(state.OnLockLost(8.5f, 8f));
    }

    [Fact]
    public void SearchBudget_ExpiresTwiceOver()
    {
        var state = new LoalSearchState();
        state.Begin(0f);

        Assert.True(state.IsWithinSearchBudget(8f, 8f));
        Assert.False(state.IsWithinSearchBudget(8.001f, 8f));
    }

    [Fact]
    public void TryBeginScan_ThrottlesToInterval()
    {
        var state = new LoalSearchState();
        state.Begin(0f);

        Assert.True(state.TryBeginScan(0.3f));
        Assert.False(state.TryBeginScan(0.4f));
        Assert.True(state.TryBeginScan(0.55f));
    }

    [Fact]
    public void TryBeginScan_IsBlockedWhileLocked()
    {
        var state = new LoalSearchState();
        state.Begin(0f);
        state.OnLockAcquired();

        Assert.False(state.TryBeginScan(5f));
    }

    [Fact]
    public void OnLockLost_WhileAlreadySearching_DoesNotResetScanThrottle()
    {
        var state = new LoalSearchState();
        state.Begin(0f);
        Assert.True(state.TryBeginScan(1f));

        Assert.True(state.OnLockLost(1.1f, 8f));
        Assert.False(state.TryBeginScan(1.1f));
    }

    [Theory]
    [InlineData(true, true, true, 10f, 200f, false)]   // engine on -> never self destruct
    [InlineData(false, true, false, 500f, 200f, true)] // losing ground
    [InlineData(false, false, true, 500f, 200f, true)] // missed target
    [InlineData(false, false, false, 150f, 200f, true)] // too slow
    [InlineData(false, false, false, 500f, 200f, false)] // still viable
    public void SelfDestructAllowed_MatchesVanillaSlowChecks(
        bool engineOn, bool losingGround, bool missedTarget, float speed, float selfDestructSpeed, bool expected)
    {
        Assert.Equal(expected, LoalSearchState.SelfDestructAllowed(engineOn, losingGround, missedTarget, speed, selfDestructSpeed));
    }
}
