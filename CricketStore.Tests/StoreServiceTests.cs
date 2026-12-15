using CricketStore.Api;
using CricketStore.Api.Infrastructure;

namespace CricketStore.Tests;

public sealed class StoreServiceTests
{
    [Fact]
    public void CartRejectsQuantityAboveTen()
    {
        var store = new StoreService();

        var error = Assert.Throws<StoreException>(() =>
            store.ChangeCart("asha", new CartChangeRequest(Guid.NewGuid(), "mi-jersey", 11)));

        Assert.Equal(400, error.StatusCode);
    }

    [Fact]
    public void DuplicateCartRequestReturnsOriginalResultWithoutApplyingAgain()
    {
        var store = new StoreService();
        var requestId = Guid.NewGuid();

        var original = store.ChangeCart("asha", new CartChangeRequest(requestId, "mi-jersey", 2));
        var duplicate = store.ChangeCart("asha", new CartChangeRequest(requestId, "mi-jersey", 8));

        Assert.Equal(original, duplicate);
        Assert.Equal(2, store.GetCart("asha").Lines.Single().Quantity);
    }

    [Fact]
    public void CartAcceptsQuantityTenAndRetainsPriceConfirmationAfterQuantityEdit()
    {
        var store = new StoreService();
        store.ChangeCart("asha", new CartChangeRequest(Guid.NewGuid(), "csk-cap", 10));
        store.UpdateProduct("csk-cap", new UpdateProductRequest(1, 549m, null, "Seasonal update"), "admin");

        var changed = store.ChangeCart("asha", new CartChangeRequest(Guid.NewGuid(), "csk-cap", 9));

        Assert.True(changed.RequiresAcceptance);
        Assert.Equal(499m, changed.Lines.Single().UnitPrice);
        Assert.Equal(549m, changed.Lines.Single().CurrentUnitPrice);
    }

    [Fact]
    public void CheckoutRequiresExplicitAcceptanceOfChangedPrice()
    {
        var store = new StoreService();
        store.ChangeCart("asha", new CartChangeRequest(Guid.NewGuid(), "csk-cap", 1));
        store.UpdateProduct("csk-cap", new UpdateProductRequest(1, 549m, null, "Seasonal update"), "admin");

        var conflict = Assert.Throws<StoreException>(() =>
            store.Checkout("asha", new CheckoutRequest(Guid.NewGuid())));

        Assert.Equal(409, conflict.StatusCode);
        store.AcceptCartChanges("asha", new AcceptCartRequest(Guid.NewGuid()));
        var order = store.Checkout("asha", new CheckoutRequest(Guid.NewGuid()));
        Assert.Equal(549m, Assert.Single(order.Lines).UnitPrice);
    }

    [Fact]
    public async Task ConcurrentCheckoutsDoNotOversellLimitedEditionProduct()
    {
        var store = new StoreService();
        store.UpdateProduct(
            "kkr-signed-photo",
            new UpdateProductRequest(1, null, 1, "Set demo stock"),
            "admin");
        store.ChangeCart("asha", new CartChangeRequest(Guid.NewGuid(), "kkr-signed-photo", 1));
        store.ChangeCart("ravi", new CartChangeRequest(Guid.NewGuid(), "kkr-signed-photo", 1));
        var orderA = Guid.NewGuid();
        var orderB = Guid.NewGuid();

        var outcomes = await Task.WhenAll(
            Task.Run(() => TryCheckout(store, "asha", orderA)),
            Task.Run(() => TryCheckout(store, "ravi", orderB)));

        Assert.Single(outcomes, outcome => outcome);
        Assert.Equal(0, store.GetProduct("kkr-signed-photo").Stock);
        Assert.Single(store.GetOrders("asha", null, null, 10, null).Items
            .Concat(store.GetOrders("ravi", null, null, 10, null).Items));
    }

    [Fact]
    public void FailedMultiLineCheckoutDeductsNoStockAndKeepsCart()
    {
        var store = new StoreService();
        store.ChangeCart("asha", new CartChangeRequest(Guid.NewGuid(), "mi-jersey", 2));
        store.ChangeCart("asha", new CartChangeRequest(Guid.NewGuid(), "kkr-signed-photo", 2));
        store.UpdateProduct(
            "kkr-signed-photo",
            new UpdateProductRequest(1, null, 1, "Only one signed photo remains"),
            "admin");
        store.AcceptCartChanges("asha", new AcceptCartRequest(Guid.NewGuid()));

        var error = Assert.Throws<StoreException>(() =>
            store.Checkout("asha", new CheckoutRequest(Guid.NewGuid())));

        Assert.Equal(409, error.StatusCode);
        Assert.Equal(50, store.GetProduct("mi-jersey").Stock);
        Assert.Equal(1, store.GetProduct("kkr-signed-photo").Stock);
        Assert.Equal(2, store.GetCart("asha").Lines.Single(line => line.ProductId == "mi-jersey").Quantity);
        Assert.Empty(store.GetOrders("asha", null, null, 10, null).Items);
    }

    [Fact]
    public void CheckoutRetryReturnsSameOrderAndDoesNotDeductStockTwice()
    {
        var store = new StoreService();
        store.ChangeCart("asha", new CartChangeRequest(Guid.NewGuid(), "mi-jersey", 1));
        var request = new CheckoutRequest(Guid.NewGuid());

        var first = store.Checkout("asha", request);
        var retry = store.Checkout("asha", request);

        Assert.Equal(first, retry);
        Assert.Equal(49, store.GetProduct("mi-jersey").Stock);
    }

    [Fact]
    public void ProductUpdateRequiresMatchingVersionAndCreatesAudit()
    {
        var store = new StoreService();

        var updated = store.UpdateProduct(
            "csk-cap",
            new UpdateProductRequest(1, 549m, null, "Seasonal price update"),
            "admin");
        var error = Assert.Throws<StoreException>(() =>
            store.UpdateProduct("csk-cap", new UpdateProductRequest(1, 599m, null, "Retry stale update"), "admin"));

        Assert.Equal(2, updated.Version);
        Assert.Equal(549m, updated.Price);
        Assert.Equal(412, error.StatusCode);
        Assert.Equal("price", Assert.Single(store.GetAudits("csk-cap")).Field);
    }

    [Fact]
    public void ProductPaginationUsesStableContinuationAndRejectsMismatchedFilter()
    {
        var store = new StoreService();
        var first = store.GetProducts(new ProductQuery(null, null, null, 2));
        var second = store.GetProducts(new ProductQuery(null, null, null, 2, first.NextToken));

        Assert.Equal(4, first.TotalCount);
        Assert.Equal(2, first.Items.Count);
        Assert.Equal(2, second.Items.Count);
        Assert.Empty(first.Items.Select(item => item.Id).Intersect(second.Items.Select(item => item.Id)));
        Assert.Throws<StoreException>(() =>
            store.GetProducts(new ProductQuery("jersey", null, null, 2, first.NextToken)));
    }

    [Fact]
    public void OrderHistoryUsesStableDescendingContinuationAndDateFilter()
    {
        var store = new StoreService();
        var orderIds = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        foreach (var orderId in orderIds)
        {
            store.ChangeCart("asha", new CartChangeRequest(Guid.NewGuid(), "mi-jersey", 1));
            store.Checkout("asha", new CheckoutRequest(orderId));
        }

        var firstPage = store.GetOrders("asha", null, null, 2, null);
        var secondPage = store.GetOrders("asha", null, null, 2, firstPage.NextToken);

        Assert.Equal(2, firstPage.Items.Count);
        Assert.Single(secondPage.Items);
        Assert.True(firstPage.Items[0].CreatedAtUtc >= firstPage.Items[1].CreatedAtUtc);
        Assert.Empty(store.GetOrders("asha", DateTimeOffset.UtcNow.AddDays(1), null, 2, null).Items);
    }

    [Fact]
    public void CartAndOrderSurviveStoreRestart()
    {
        var repository = new MemoryStoreStateRepository();
        var store = new StoreService(repository);
        store.ChangeCart("asha", new CartChangeRequest(Guid.NewGuid(), "mi-jersey", 1));
        var order = store.Checkout("asha", new CheckoutRequest(Guid.NewGuid()));

        var restartedStore = new StoreService(repository);

        Assert.Equal(49, restartedStore.GetProduct("mi-jersey").Stock);
        var savedOrder = Assert.Single(restartedStore.GetOrders("asha", null, null, 10, null).Items);
        Assert.Equal(order.Id, savedOrder.Id);
        Assert.Equal(order.Total, savedOrder.Total);
        Assert.Equal(order.Id, restartedStore.Checkout("asha", new CheckoutRequest(order.Id)).Id);
        Assert.Equal(49, restartedStore.GetProduct("mi-jersey").Stock);
        Assert.Empty(restartedStore.GetCart("asha").Lines);
    }

    [Fact]
    public void FailedPersistenceRollsBackCheckoutMutations()
    {
        var repository = new MemoryStoreStateRepository();
        var store = new StoreService(repository);
        store.ChangeCart("asha", new CartChangeRequest(Guid.NewGuid(), "mi-jersey", 1));
        repository.FailWrites = true;

        Assert.Throws<IOException>(() => store.Checkout("asha", new CheckoutRequest(Guid.NewGuid())));

        Assert.Equal(50, store.GetProduct("mi-jersey").Stock);
        Assert.Single(store.GetCart("asha").Lines);
        Assert.Empty(store.GetOrders("asha", null, null, 10, null).Items);
    }

    private static bool TryCheckout(StoreService store, string userId, Guid orderId)
    {
        try
        {
            store.Checkout(userId, new CheckoutRequest(orderId));
            return true;
        }
        catch (StoreException exception) when (exception.StatusCode == 409)
        {
            return false;
        }
    }

    private sealed class MemoryStoreStateRepository : IStoreStateRepository
    {
        public string? State { get; private set; }
        public bool FailWrites { get; set; }

        public string? Load() => State;

        public void Save(string serializedState)
        {
            if (FailWrites)
            {
                throw new IOException("Simulated storage failure.");
            }

            State = serializedState;
        }
    }
}
