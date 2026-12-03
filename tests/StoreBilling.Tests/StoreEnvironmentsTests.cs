namespace StoreBilling.Tests;

public class StoreEnvironmentsTests
{
    [Theory]
    [InlineData(StoreEnvironments.Production, StoreEnvironment.Production, true)]
    [InlineData(StoreEnvironments.Production, StoreEnvironment.Sandbox, false)]
    [InlineData(StoreEnvironments.Sandbox, StoreEnvironment.Sandbox, true)]
    [InlineData(StoreEnvironments.Sandbox, StoreEnvironment.Production, false)]
    [InlineData(StoreEnvironments.Production | StoreEnvironments.Sandbox, StoreEnvironment.Production, true)]
    [InlineData(StoreEnvironments.Production | StoreEnvironments.Sandbox, StoreEnvironment.Sandbox, true)]
    [InlineData(StoreEnvironments.None, StoreEnvironment.Production, false)]
    [InlineData(StoreEnvironments.None, StoreEnvironment.Sandbox, false)]
    public void Includes_checks_the_flag(StoreEnvironments set, StoreEnvironment environment, bool expected) =>
        Assert.Equal(expected, set.Includes(environment));

    [Fact]
    public void Includes_is_false_for_an_undefined_environment() =>
        Assert.False((StoreEnvironments.Production | StoreEnvironments.Sandbox).Includes((StoreEnvironment)99));
}
