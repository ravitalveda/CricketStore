using System.Globalization;
using System.Text;
using System.Text.Json;
using CricketStore.Api.Infrastructure;

namespace CricketStore.Api;

public sealed class StoreService
{
    private const int MaximumPageSize = 50;
    private readonly object _gate = new();
    private readonly Dictionary<string, ProductState> _products;
    private readonly Dictionary<string, Dictionary<string, CartLineState>> _carts = [];
    private readonly Dictionary<(string UserId, Guid RequestId), CartResponse> _cartRequests = [];
    private readonly Dictionary<Guid, Order> _orders = [];
    private readonly List<ProductChangeAudit> _audits = [];
    private readonly IStoreStateRepository? _repository;
    private static readonly JsonSerializerOptions SnapshotJsonOptions = new(JsonSerializerDefaults.Web);

    public StoreService(IStoreStateRepository? repository = null)
    {
        _repository = repository;
        _products = new(StringComparer.OrdinalIgnoreCase)
        {
            ["mi-jersey"] = new("mi-jersey", "Mumbai Indians Home Jersey", ProductType.Jersey, "Mumbai Indians", "Official blue match-day jersey.", 1999m, 50),
            ["csk-cap"] = new("csk-cap", "Chennai Super Kings Cap", ProductType.Cap, "Chennai Super Kings", "Classic yellow supporter cap.", 499m, 100),
            ["rcb-flag"] = new("rcb-flag", "Royal Challengers Bengaluru Flag", ProductType.Flag, "Royal Challengers Bengaluru", "Large stadium flag in team colours.", 799m, 200),
            ["kkr-signed-photo"] = new("kkr-signed-photo", "KKR Signed Team Photograph", ProductType.SignedPhotograph, "Kolkata Knight Riders", "Limited-edition, individually numbered signed photograph.", 4999m, 2)
        };

        var serializedSnapshot = _repository?.Load();
        if (serializedSnapshot is null)
        {
            Persist();
        }
        else
        {
            Restore(JsonSerializer.Deserialize<StoreSnapshot>(serializedSnapshot, SnapshotJsonOptions)
                ?? throw new InvalidDataException("The saved store database is empty."));
        }
    }

    public ProductPage GetProducts(ProductQuery query)
    {
        lock (_gate)
        {
            ValidatePageSize(query.PageSize);
            var search = query.Search?.Trim() ?? string.Empty;
            var franchise = query.Franchise?.Trim() ?? string.Empty;
            var signature = string.Join('|', search.ToUpperInvariant(), query.Type, franchise.ToUpperInvariant(), query.PageSize);
            var afterId = ReadProductCursor(query.ContinuationToken, signature);
            var matches = _products.Values
                .Where(product =>
                    (search.Length == 0 || product.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
                    && (query.Type is null || product.Type == query.Type)
                    && (franchise.Length == 0 || product.Franchise.Contains(franchise, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(product => product.Id, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var page = matches
                .Where(product => afterId is null || StringComparer.OrdinalIgnoreCase.Compare(product.Id, afterId) > 0)
                .Take(query.PageSize + 1)
                .ToArray();
            var hasNext = page.Length > query.PageSize;
            var items = page.Take(query.PageSize).Select(ToProduct).ToArray();
            return new ProductPage(
                items,
                matches.Length,
                hasNext ? WriteCursor(new ProductCursor(items[^1].Id, signature)) : null);
        }
    }

    public Product GetProduct(string id)
    {
        lock (_gate)
        {
            return ToProduct(FindProduct(id));
        }
    }

    public CartResponse GetCart(string userId)
    {
        lock (_gate)
        {
            return BuildCart(GetUserCart(userId));
        }
    }

    public CartResponse ChangeCart(string userId, CartChangeRequest request)
    {
        lock (_gate)
        {
            ValidateUser(userId);
            if (request.RequestId == Guid.Empty)
            {
                throw BadRequest(nameof(request.RequestId), "A non-empty request ID is required.");
            }

            var key = (userId, request.RequestId);
            if (_cartRequests.TryGetValue(key, out var previousResult))
            {
                return previousResult;
            }

            var before = CaptureSnapshot();
            var cart = GetUserCart(userId);
            if (request.Quantity is null)
            {
                cart.Remove(request.ProductId);
            }
            else
            {
                if (request.Quantity < 1 || request.Quantity > 10)
                {
                    throw BadRequest(nameof(request.Quantity), "Quantity must be between 1 and 10.");
                }

                var product = FindProduct(request.ProductId);
                if (request.Quantity > product.Stock)
                {
                    throw Conflict(
                        "Insufficient stock",
                        $"{product.Name} has only {product.Stock} available.",
                        new { productId = product.Id, requested = request.Quantity, available = product.Stock });
                }

                if (cart.TryGetValue(product.Id, out var existingLine))
                {
                    existingLine.Quantity = (int)request.Quantity;
                }
                else
                {
                    cart[product.Id] = new(product.Id, (int)request.Quantity, product.Price, product.Stock);
                }
            }

            var result = BuildCart(cart);
            _cartRequests.Add(key, result);
            Persist(before);
            return result;
        }
    }

    public CartResponse AcceptCartChanges(string userId, AcceptCartRequest request)
    {
        lock (_gate)
        {
            ValidateUser(userId);
            if (request.RequestId == Guid.Empty)
            {
                throw BadRequest(nameof(request.RequestId), "A non-empty request ID is required.");
            }

            var key = (userId, request.RequestId);
            if (_cartRequests.TryGetValue(key, out var previousResult))
            {
                return previousResult;
            }

            var before = CaptureSnapshot();
            var cart = GetUserCart(userId);
            foreach (var line in cart.Values)
            {
                var product = FindProduct(line.ProductId);
                line.ConfirmedPrice = product.Price;
                line.ConfirmedStock = product.Stock;
            }

            var result = BuildCart(cart);
            _cartRequests.Add(key, result);
            Persist(before);
            return result;
        }
    }

    public Order Checkout(string userId, CheckoutRequest request)
    {
        lock (_gate)
        {
            ValidateUser(userId);
            if (request.OrderId == Guid.Empty)
            {
                throw BadRequest(nameof(request.OrderId), "A non-empty order ID is required.");
            }

            if (_orders.TryGetValue(request.OrderId, out var existingOrder))
            {
                if (!string.Equals(existingOrder.UserId, userId, StringComparison.Ordinal))
                {
                    throw Conflict("Order ID already used", "This order ID belongs to another user.");
                }

                return existingOrder;
            }

            var cart = GetUserCart(userId);
            if (cart.Count == 0)
            {
                throw Conflict("Cart is empty", "Add at least one product before checkout.");
            }

            var changedLines = cart.Values
                .Where(line =>
                {
                    var product = FindProduct(line.ProductId);
                    return product.Price != line.ConfirmedPrice || product.Stock != line.ConfirmedStock;
                })
                .ToArray();
            if (changedLines.Length > 0)
            {
                throw Conflict(
                    "Cart needs confirmation",
                    "A product price or stock level changed. Accept the updated cart before checkout.",
                    new { productIds = changedLines.Select(line => line.ProductId).ToArray() });
            }

            var failures = cart.Values
                .Select(line => (Line: line, Product: FindProduct(line.ProductId)))
                .Where(pair => pair.Product.Stock < pair.Line.Quantity)
                .Select(pair => new CheckoutFailure(
                    pair.Product.Id,
                    pair.Product.Name,
                    pair.Line.Quantity,
                    pair.Product.Stock))
                .ToArray();
            if (failures.Length > 0)
            {
                throw Conflict(
                    "Unable to fulfill order",
                    "One or more products no longer have enough stock. No stock was deducted; your cart is unchanged.",
                    new { failures });
            }

            var lines = cart.Values.Select(line =>
            {
                var product = FindProduct(line.ProductId);
                return new OrderLine(
                    product.Id,
                    product.Name,
                    line.Quantity,
                    line.ConfirmedPrice,
                    line.Quantity * line.ConfirmedPrice);
            }).ToArray();

            var before = CaptureSnapshot();
            foreach (var line in cart.Values)
            {
                var product = FindProduct(line.ProductId);
                product.Stock -= line.Quantity;
                product.Version++;
                _audits.Add(new ProductChangeAudit(
                    product.Id,
                    userId,
                    DateTimeOffset.UtcNow,
                    "stock",
                    (product.Stock + line.Quantity).ToString(CultureInfo.InvariantCulture),
                    product.Stock.ToString(CultureInfo.InvariantCulture),
                    $"Order {request.OrderId:D}"));
            }

            var order = new Order(
                request.OrderId,
                userId,
                DateTimeOffset.UtcNow,
                lines,
                lines.Sum(line => line.LineTotal));
            _orders.Add(order.Id, order);
            cart.Clear();
            Persist(before);
            return order;
        }
    }

    public OrderPage GetOrders(string userId, DateTimeOffset? from, DateTimeOffset? to, int pageSize, string? continuationToken)
    {
        lock (_gate)
        {
            ValidateUser(userId);
            ValidatePageSize(pageSize);
            if (from is not null && to is not null && from > to)
            {
                throw BadRequest(nameof(from), "The start date must be earlier than or equal to the end date.");
            }

            var signature = string.Join('|', from?.UtcTicks, to?.UtcTicks, pageSize);
            var cursor = ReadOrderCursor(continuationToken, signature);
            var matching = _orders.Values
                .Where(order => order.UserId == userId
                    && (from is null || order.CreatedAtUtc >= from)
                    && (to is null || order.CreatedAtUtc <= to))
                .OrderByDescending(order => order.CreatedAtUtc)
                .ThenByDescending(order => order.Id)
                .ToArray();
            var page = matching
                .Where(order => cursor is null
                    || order.CreatedAtUtc < cursor.CreatedAtUtc
                    || (order.CreatedAtUtc == cursor.CreatedAtUtc && order.Id.CompareTo(cursor.Id) < 0))
                .Take(pageSize + 1)
                .ToArray();
            var hasNext = page.Length > pageSize;
            var items = page.Take(pageSize).ToArray();
            return new OrderPage(
                items,
                hasNext ? WriteCursor(new OrderCursor(items[^1].CreatedAtUtc, items[^1].Id, signature)) : null);
        }
    }

    public Product UpdateProduct(string id, UpdateProductRequest request, string changedBy)
    {
        lock (_gate)
        {
            var product = FindProduct(id);
            if (request.ExpectedVersion < 1)
            {
                throw BadRequest(nameof(request.ExpectedVersion), "An expected product version is required.");
            }

            if (request.ExpectedVersion != product.Version)
            {
                throw new StoreException(
                    StatusCodes.Status412PreconditionFailed,
                    "Product changed",
                    "The product was updated by another request. Reload it and retry with its latest version.",
                    new { currentVersion = product.Version });
            }

            if (request.Price is null && request.Stock is null)
            {
                throw BadRequest(nameof(request.Price), "Provide a price, stock quantity, or both.");
            }

            if (request.Price is < 0 or > 10000000 || (request.Price is not null && decimal.Round(request.Price.Value, 2) != request.Price))
            {
                throw BadRequest(nameof(request.Price), "Price must be non-negative and have at most two decimal places.");
            }

            if (request.Stock is < 0)
            {
                throw BadRequest(nameof(request.Stock), "Stock cannot be negative.");
            }

            var reason = request.Reason?.Trim() ?? string.Empty;
            if (reason.Length is < 3 or > 200)
            {
                throw BadRequest(nameof(request.Reason), "A reason between 3 and 200 characters is required.");
            }

            ValidateUser(changedBy);
            var before = CaptureSnapshot();
            var changed = false;
            if (request.Price is not null && product.Price != request.Price)
            {
                _audits.Add(new ProductChangeAudit(
                    product.Id, changedBy, DateTimeOffset.UtcNow, "price",
                    product.Price.ToString("0.00", CultureInfo.InvariantCulture),
                    request.Price.Value.ToString("0.00", CultureInfo.InvariantCulture), reason));
                product.Price = request.Price.Value;
                changed = true;
            }

            if (request.Stock is not null && product.Stock != request.Stock)
            {
                _audits.Add(new ProductChangeAudit(
                    product.Id, changedBy, DateTimeOffset.UtcNow, "stock",
                    product.Stock.ToString(CultureInfo.InvariantCulture),
                    request.Stock.Value.ToString(CultureInfo.InvariantCulture), reason));
                product.Stock = request.Stock.Value;
                changed = true;
            }

            if (changed)
            {
                product.Version++;
                Persist(before);
            }
            return ToProduct(product);
        }
    }

    public IReadOnlyList<ProductChangeAudit> GetAudits(string productId)
    {
        lock (_gate)
        {
            FindProduct(productId);
            return _audits.Where(audit => audit.ProductId == productId).ToArray();
        }
    }

    private ProductState FindProduct(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || !_products.TryGetValue(id.Trim(), out var product))
        {
            throw new StoreException(StatusCodes.Status404NotFound, "Product not found", "The requested product does not exist.");
        }

        return product;
    }

    private Dictionary<string, CartLineState> GetUserCart(string userId)
    {
        ValidateUser(userId);
        if (!_carts.TryGetValue(userId, out var cart))
        {
            cart = new Dictionary<string, CartLineState>(StringComparer.OrdinalIgnoreCase);
            _carts.Add(userId, cart);
        }

        return cart;
    }

    private CartResponse BuildCart(Dictionary<string, CartLineState> cart)
    {
        var lines = cart.Values.Select(line =>
        {
            var product = FindProduct(line.ProductId);
            return new CartLine(
                product.Id,
                product.Name,
                line.Quantity,
                line.ConfirmedPrice,
                product.Price,
                product.Stock,
                line.ConfirmedPrice != product.Price,
                line.ConfirmedStock != product.Stock,
                line.Quantity * line.ConfirmedPrice);
        }).OrderBy(line => line.ProductId, StringComparer.OrdinalIgnoreCase).ToArray();
        return new CartResponse(lines, lines.Sum(line => line.LineTotal), lines.Any(line => line.PriceChanged || line.StockChanged));
    }

    private static Product ToProduct(ProductState product) => new(
        product.Id,
        product.Name,
        product.Type,
        product.Franchise,
        product.Description,
        product.Price,
        product.Stock,
        product.Version,
        product.Stock == 0 ? "Out of stock" : "In stock");

    private static void ValidatePageSize(int pageSize)
    {
        if (pageSize is < 1 or > MaximumPageSize)
        {
            throw BadRequest(nameof(pageSize), $"Page size must be between 1 and {MaximumPageSize}.");
        }
    }

    private static void ValidateUser(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId) || userId.Length > 100)
        {
            throw BadRequest("userId", "A user ID between 1 and 100 characters is required.");
        }
    }

    private static StoreException BadRequest(string field, string detail) =>
        new(StatusCodes.Status400BadRequest, "Invalid request", detail, new Dictionary<string, string[]> { [field] = [detail] });

    private static StoreException Conflict(string title, string detail, object? extensions = null) =>
        new(StatusCodes.Status409Conflict, title, detail, extensions);

    private string CaptureSnapshot()
    {
        var snapshot = new StoreSnapshot(
            _products.Values.Select(product => new ProductSnapshot(
                product.Id, product.Name, product.Type, product.Franchise, product.Description,
                product.Price, product.Stock, product.Version)).ToArray(),
            _carts.Select(cart => new CartSnapshot(
                cart.Key,
                cart.Value.Values.Select(line => new CartLineSnapshot(
                    line.ProductId, line.Quantity, line.ConfirmedPrice, line.ConfirmedStock)).ToArray())).ToArray(),
            _cartRequests.Select(request => new CartRequestSnapshot(
                request.Key.UserId, request.Key.RequestId, request.Value)).ToArray(),
            _orders.Values.ToArray(),
            _audits.ToArray());
        return JsonSerializer.Serialize(snapshot, SnapshotJsonOptions);
    }

    private void Persist(string? previousState = null)
    {
        if (_repository is null)
        {
            return;
        }

        try
        {
            _repository.Save(CaptureSnapshot());
        }
        catch
        {
            if (previousState is not null)
            {
                Restore(JsonSerializer.Deserialize<StoreSnapshot>(previousState, SnapshotJsonOptions)
                    ?? throw new InvalidDataException("The pre-write store state could not be restored."));
            }

            throw;
        }
    }

    private void Restore(StoreSnapshot snapshot)
    {
        _products.Clear();
        foreach (var product in snapshot.Products)
        {
            var state = new ProductState(
                product.Id, product.Name, product.Type, product.Franchise, product.Description,
                product.Price, product.Stock) { Version = product.Version };
            _products.Add(state.Id, state);
        }

        _carts.Clear();
        foreach (var cart in snapshot.Carts)
        {
            _carts.Add(
                cart.UserId,
                cart.Lines.ToDictionary(
                    line => line.ProductId,
                    line => new CartLineState(
                        line.ProductId, line.Quantity, line.ConfirmedPrice, line.ConfirmedStock),
                    StringComparer.OrdinalIgnoreCase));
        }

        _cartRequests.Clear();
        foreach (var request in snapshot.CartRequests)
        {
            _cartRequests.Add((request.UserId, request.RequestId), request.Result);
        }

        _orders.Clear();
        foreach (var order in snapshot.Orders)
        {
            _orders.Add(order.Id, order);
        }

        _audits.Clear();
        _audits.AddRange(snapshot.Audits);
    }

    private static string WriteCursor<T>(T cursor) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(cursor)));

    private static string? ReadProductCursor(string? token, string signature)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        try
        {
            var cursor = JsonSerializer.Deserialize<ProductCursor>(Encoding.UTF8.GetString(Convert.FromBase64String(token)));
            if (cursor is null || cursor.Signature != signature || string.IsNullOrWhiteSpace(cursor.LastId))
            {
                throw new FormatException();
            }
            return cursor.LastId;
        }
        catch (FormatException)
        {
            throw BadRequest(nameof(token), "The continuation token is invalid or does not match these filters.");
        }
        catch (JsonException)
        {
            throw BadRequest(nameof(token), "The continuation token is invalid or does not match these filters.");
        }
    }

    private static OrderCursor? ReadOrderCursor(string? token, string signature)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        try
        {
            var cursor = JsonSerializer.Deserialize<OrderCursor>(Encoding.UTF8.GetString(Convert.FromBase64String(token)));
            if (cursor is null || cursor.Signature != signature || cursor.Id == Guid.Empty)
            {
                throw new FormatException();
            }
            return cursor;
        }
        catch (FormatException)
        {
            throw BadRequest(nameof(token), "The continuation token is invalid or does not match these filters.");
        }
        catch (JsonException)
        {
            throw BadRequest(nameof(token), "The continuation token is invalid or does not match these filters.");
        }
    }

    private sealed class ProductState(
        string id,
        string name,
        ProductType type,
        string franchise,
        string description,
        decimal price,
        int stock)
    {
        public string Id { get; } = id;
        public string Name { get; } = name;
        public ProductType Type { get; } = type;
        public string Franchise { get; } = franchise;
        public string Description { get; } = description;
        public decimal Price { get; set; } = price;
        public int Stock { get; set; } = stock;
        public long Version { get; set; } = 1;
    }

    private sealed class CartLineState(string productId, int quantity, decimal confirmedPrice, int confirmedStock)
    {
        public string ProductId { get; } = productId;
        public int Quantity { get; set; } = quantity;
        public decimal ConfirmedPrice { get; set; } = confirmedPrice;
        public int ConfirmedStock { get; set; } = confirmedStock;
    }

    private sealed record ProductCursor(string LastId, string Signature);
    private sealed record OrderCursor(DateTimeOffset CreatedAtUtc, Guid Id, string Signature);

    private sealed record StoreSnapshot(
        ProductSnapshot[] Products,
        CartSnapshot[] Carts,
        CartRequestSnapshot[] CartRequests,
        Order[] Orders,
        ProductChangeAudit[] Audits);

    private sealed record ProductSnapshot(
        string Id,
        string Name,
        ProductType Type,
        string Franchise,
        string Description,
        decimal Price,
        int Stock,
        long Version);

    private sealed record CartSnapshot(string UserId, CartLineSnapshot[] Lines);
    private sealed record CartLineSnapshot(string ProductId, int Quantity, decimal ConfirmedPrice, int ConfirmedStock);
    private sealed record CartRequestSnapshot(string UserId, Guid RequestId, CartResponse Result);
}
