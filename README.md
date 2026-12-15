# IPL Franchise Store

A runnable IPL merchandise storefront with an ASP.NET Core Web API, an Angular + TypeScript frontend, a LiteDB document store, and xUnit/component tests.

## Requirements

- .NET 11 SDK
- Node.js 22.22+ or 24.15+ and npm

## Run locally

1. Start the API from the repository root:

   ```powershell
   dotnet run --project CricketStore.Api
   ```

   The API listens at `http://localhost:5277`. On first run LiteDB creates `CricketStore.Api\App_Data\franchise-store.db` and seeds four products across four franchises. Override the database file with `Store__DatabasePath`.

2. In another terminal, start Angular:

   ```powershell
   Set-Location frontend
   npm install
   npm start
   ```

   Open `http://localhost:4200`. Change the API URL in `frontend\src\environments\environment.ts` if the API runs elsewhere.

3. Run checks:

   ```powershell
   dotnet test CricketStore.slnx
   Set-Location frontend
   npm run build
   npm test
   ```

The demo identifies a shopper by a browser-generated `X-User-Id` header. Product price/stock adjustment and audit endpoints are also available under `/api/v1`; see [DESIGN.md](DESIGN.md) for the endpoints and important local-demo security limitations.

## Demo data and workflows

- Seed catalogue: Mumbai Indians jersey (₹1,999.00, stock 50), Chennai Super Kings cap (₹499.00, stock 100), Royal Challengers Bengaluru flag (₹799.00, stock 200), and a limited-edition Kolkata Knight Riders signed photograph (₹4,999.00, stock 2).
- Add products from the catalogue, change quantities in the cart, accept changed prices/stock, place an idempotent order, and browse order history.
- Product and order lists use capped continuation-token pagination. Search, type, and franchise filters can be combined.
- Stock and price edits require the current product version. For example, `PATCH /api/v1/products/csk-cap` with `{"expectedVersion":1,"price":549,"reason":"Seasonal adjustment"}` updates the price and records an audit. Send `X-User-Id: store-admin` as the audit actor.
- `GET /health` reports API health; OpenAPI is available at `/openapi/v1.json` in Development.

## Scope and known limitations

The persisted LiteDB demo uses one serialized store-state document so a single process can atomically replace the full state under a lock. This keeps local setup simple and makes restart/idempotency behavior demonstrable. It is not a horizontally scalable production data model: the state document grows with orders and carts, and the in-process lock does not coordinate multiple API replicas. Read [DESIGN.md](DESIGN.md) before treating this as production-ready. Authentication/authorization, payment processing, shipping calculation, inventory reservations across replicas, and real franchise tenancy are intentionally not implemented.

## Decisions and AI disclosure

Architecture, persistence/concurrency, tenancy evolution, assumptions, and limitations are in [DESIGN.md](DESIGN.md). Tool usage is listed in [AI-USAGE.md](AI-USAGE.md).
