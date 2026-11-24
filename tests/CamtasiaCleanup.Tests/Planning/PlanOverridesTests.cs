using CamtasiaCleanup.Engine.Planning;

namespace CamtasiaCleanup.Tests.Planning;

/// <summary>The app asks before throwing away ticks and unticks, so it needs to know whether there are any.</summary>
public class PlanOverridesTests
{
    [Fact]
    public void A_fresh_set_of_ticks_has_no_changes()
    {
        Assert.False(new PlanOverrides().HasChanges);
    }

    [Fact]
    public void Unticking_or_ticking_a_row_counts_as_a_change()
    {
        var ticks = new PlanOverrides();
        ticks.Set("cut:12", false);

        Assert.True(ticks.HasChanges);
    }

    [Fact]
    public void Clearing_the_ticks_removes_the_changes_and_a_clone_keeps_them()
    {
        var ticks = new PlanOverrides();
        ticks.Set("tap:441000", true);
        var copy = ticks.Clone();

        ticks.Clear();

        Assert.False(ticks.HasChanges);
        Assert.True(copy.HasChanges);
    }
}
