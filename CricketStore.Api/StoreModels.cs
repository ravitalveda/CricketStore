namespace CricketStore.Api;

public enum ProductType
{
    Jersey,
    Cap,
    Flag,
    SignedPhotograph,
    Other
}

public sealed record Product(
    string Id,
    string Name,
    ProductType Type,
    string Franchise,
    string Description,
    decimal Price,
    int Stock,
    long Version,
    string AvailabilityLabel);

public sealed record ProductPage(
    IReadOnlyList<Product> Items,
    int TotalCount,
    string? NextToken);

public sealed record ProductQuery(
    string? Search,
    ProductType? Type,
    string? Franchise,
    int PageSize = 12,
    string? ContinuationToken = null);

public sealed record CartChangeRequest(Guid RequestId, string ProductId, int? Quantity);

public sealed record CartLine(
    string ProductId,
    string ProductName,
    int Quantity,
    decimal UnitPrice,
    decimal CurrentUnitPrice,
    int AvailableStock,
    bool PriceChanged,
    bool StockChanged,
    decimal LineTotal);

public sealed record CartResponse(
    IReadOnlyList<CartLine> Lines,
    decimal Total,
    bool RequiresAcceptance);

public sealed record AcceptCartRequest(Guid RequestId);

public sealed record CheckoutRequest(Guid OrderId);

public sealed record CheckoutFailure(
    string ProductId,
    string ProductName,
    int Requested,
    int Available);

public sealed record OrderLine(
    string ProductId,
    string ProductName,
    int Quantity,
    decimal UnitPrice,
    decimal LineTotal);

public sealed record Order(
    Guid Id,
    string UserId,
    DateTimeOffset CreatedAtUtc,
    IReadOnlyList<OrderLine> Lines,
    decimal Total);

public sealed record OrderPage(IReadOnlyList<Order> Items, string? NextToken);

public sealed record UpdateProductRequest(
    long ExpectedVersion,
    decimal? Price,
    int? Stock,
    string Reason);

public sealed record ProductChangeAudit(
    string ProductId,
    string ChangedBy,
    DateTimeOffset ChangedAtUtc,
    string Field,
    string OldValue,
    string NewValue,
    string Reason);

public sealed class StoreException(
    int statusCode,
    string title,
    string detail,
    object? extensions = null) : Exception(detail)
{
    public int StatusCode { get; } = statusCode;
    public string Title { get; } = title;
    public object? Extensions { get; } = extensions;
}
