namespace StoreBilling.Tests;

public class PurchaseSnapshotTests
{
    private static PurchaseSnapshot Snapshot(PurchaseState state) => new()
    {
        Store = Store.AppStore,
        Environment = StoreEnvironment.Sandbox,
        LineItems = [new LineItem { ProductId = "premium_lifetime" }],
        State = state,
    };

    [Theory]
    [InlineData(PurchaseState.Purchased, true)]
    [InlineData(PurchaseState.Unknown, false)]
    [InlineData(PurchaseState.Pending, false)]
    [InlineData(PurchaseState.Canceled, false)]
    [InlineData(PurchaseState.Refunded, false)]
    public void Only_a_purchased_state_grants_access(PurchaseState state, bool expected) =>
        Assert.Equal(expected, Snapshot(state).GrantsAccess());

    [Fact]
    public void Defaults_are_acknowledged_with_quantity_one()
    {
        var snapshot = Snapshot(PurchaseState.Purchased);

        Assert.True(snapshot.IsAcknowledged);
        Assert.Equal(1, snapshot.LineItems[0].Quantity);
        Assert.Equal(Ownership.Unknown, snapshot.Ownership);
    }
}
