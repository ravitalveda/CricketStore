using Microsoft.AspNetCore.Mvc;

namespace CricketStore.Api;

public static class StoreEndpoints
{
    public static IEndpointRouteBuilder MapStoreEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1").WithTags("IPL Franchise Store");

        api.MapGet("/products", (
            [FromQuery] string? search,
            [FromQuery] ProductType? type,
            [FromQuery] string? franchise,
            [FromQuery] int pageSize,
            [FromQuery] string? continuationToken,
            StoreService store) =>
                store.GetProducts(new ProductQuery(search, type, franchise, pageSize == 0 ? 12 : pageSize, continuationToken)))
            .RequireRateLimiting("search")
            .WithName("ListProducts");

        api.MapGet("/products/{id}", (string id, StoreService store) => store.GetProduct(id))
            .WithName("GetProduct");

        api.MapGet("/cart", (HttpContext context, StoreService store) => store.GetCart(GetUserId(context)))
            .WithName("GetCart");

        api.MapPut("/cart/lines", (HttpContext context, CartChangeRequest request, StoreService store) =>
                store.ChangeCart(GetUserId(context), request))
            .WithName("ChangeCartLine");

        api.MapPost("/cart/accept-changes", (HttpContext context, AcceptCartRequest request, StoreService store) =>
                store.AcceptCartChanges(GetUserId(context), request))
            .WithName("AcceptCartChanges");

        api.MapPost("/checkout", (HttpContext context, CheckoutRequest request, StoreService store) =>
                store.Checkout(GetUserId(context), request))
            .RequireRateLimiting("checkout")
            .WithName("Checkout");

        api.MapGet("/orders", (
            HttpContext context,
            [FromQuery] DateTimeOffset? from,
            [FromQuery] DateTimeOffset? to,
            [FromQuery] int pageSize,
            [FromQuery] string? continuationToken,
            StoreService store) =>
                store.GetOrders(GetUserId(context), from, to, pageSize == 0 ? 12 : pageSize, continuationToken))
            .WithName("ListOrders");

        api.MapPatch("/products/{id}", (
            HttpContext context,
            string id,
            UpdateProductRequest request,
            StoreService store) =>
                store.UpdateProduct(id, request, GetUserId(context)))
            .WithName("UpdateProduct");

        api.MapGet("/products/{id}/audit", (string id, StoreService store) => store.GetAudits(id))
            .WithName("GetProductAudit");

        return app;
    }

    private static string GetUserId(HttpContext context) =>
        context.Request.Headers.TryGetValue("X-User-Id", out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.ToString()
            : "demo-user";
}
