# Design notes

## Scope and assumptions

- This is a runnable single-store assessment demo, not a production commerce platform. It uses four seeded franchises and prices that include tax. Shipping is displayed as not charged; no shipping address or payment details are collected.
- Demo users are browser-generated IDs in `X-User-Id`; a missing header maps to `demo-user`. This isolates carts and order history for walkthroughs, but is not authentication.
- A cart captures its accepted price and stock level. A price or stock change makes the line stale; checkout is blocked until the shopper explicitly accepts the current cart. Stock is always checked again when checkout commits.
- Signed photographs are represented as a product type with a finite stock count. Checkout order lines copy product name, quantity, and unit price.
- All API timestamps are UTC. The client formats order timestamps in `Asia/Kolkata` (IST).

## Architecture and API

The API is a small ASP.NET Core application with minimal HTTP endpoints in `StoreEndpoints`, business rules in `StoreService`, transport/domain DTOs in `StoreModels`, and a document repository under `Infrastructure`. DI supplies the repository and singleton service. This keeps the assessment easy to run and test without adding a mediator, ORM, or message bus that does not solve a current requirement.

The client is a standalone Angular application. A dedicated `HttpClient` service owns API models, shopper identity, timeout, and bounded transient retry; the component uses Angular signals, forms, and accessible templates for catalogue, cart, checkout, and order-history views. A small Jest component suite exercises stock availability and checkout-conflict feedback.

All store routes are versioned under `/api/v1`. The product response includes an additive `availabilityLabel` property (for example, `In stock`). Existing JSON clients that ignore unknown response properties continue to work; no request fields or existing meanings are changed. API failures use `application/problem+json`; expected failures include invalid input (400), missing products (404), stale product versions (412), cart/stock conflicts (409), and rate limiting (429 with `Retry-After`). The development OpenAPI document is served at `/openapi/v1.json`.

| Method and route | Purpose |
| --- | --- |
| `GET /api/v1/products` | Search/filter and page by name, type, and franchise |
| `GET /api/v1/products/{id}` | Product detail |
| `GET /api/v1/cart` | Current shopper cart |
| `PUT /api/v1/cart/lines` | Add, set quantity, or remove (`quantity: null`) with a request ID |
| `POST /api/v1/cart/accept-changes` | Explicitly accept current cart price/stock |
| `POST /api/v1/checkout` | Idempotent checkout with client-generated order ID |
| `GET /api/v1/orders` | Current shopper order history, date filter, continuation token |
| `PATCH /api/v1/products/{id}` | Demo product price/stock adjustment with expected version and reason |
| `GET /api/v1/products/{id}/audit` | Price and stock audit history |

Page sizes are capped at 50. Product order is by stable product ID; order history sorts descending by UTC creation timestamp and then order ID. Tokens bind to the normalized filters and page size to reject accidental token reuse with different filters.

## Persistence, partitioning, and consistency

The local database is LiteDB, an embedded document database. Its `storeState` collection contains one document with a JSON payload holding catalogue, carts, idempotency records, orders, and audits. LiteDB atomically upserts that document; one process-wide lock serializes state transitions and protects the whole-document snapshot. Product updates additionally require an `expectedVersion`; stale writes return 412 rather than overwriting newer values. The persistence adapter restores its prior in-memory state if the database write fails. The integration boundary is `IStoreStateRepository`.

LiteDB has no distributed partition key, and the single document is an explicit assessment trade-off, not a scale-out design. Its write amplification and document growth make it unsuitable for large order histories. Current reads are cheap for the small demo dataset but do not have database-side search indexes or bounded server-side queries. Running multiple API processes against independent state is not safe: their in-memory locks and snapshots can diverge.

For a Cosmos DB migration, I would separate products/inventory, carts, orders, and audit records rather than carrying forward the aggregate document. `franchiseId` is the natural key for franchise-owned catalogue and inventory: it routes franchise management and sales reporting to a tenant partition, avoids cross-franchise catalogue scans for those workflows, and creates a known hot-partition risk for a very large franchise. I would measure franchise traffic and RU consumption before adding a synthetic partition key (for example, franchise plus SKU bucket); a bucket would make reports and stock lookup more expensive.

A shopper cart/order may contain products from multiple franchises, while Cosmos transactional batches are limited to one logical partition. The future model therefore cannot promise one cross-franchise atomic batch. I would use an idempotent order coordinator: conditionally reserve each line in its owning franchise partition using ETags, persist reservation progress, and commit payment/order confirmation only after every reservation succeeds. On any failure or timeout, release successful reservations through idempotent compensating commands. This preserves the no-oversell property and avoids confirming a partial order, while accepting temporary stock holds. Cosmos session consistency is sufficient for shopper reads; conditional writes/ETags and transactional batches within a franchise partition provide inventory correctness. I would not use eventual reads for stock availability as an authorization to sell.

## Concurrency, idempotency, and failure handling

- A singleton lock makes the current LiteDB process a serializable writer: validation of every line happens before deductions, deductions and order creation are persisted together, and rejected orders retain the cart and deduct nothing.
- A product version is incremented for each price/stock update and checkout stock deduction. Administrative writes must present that version and an audit reason; audit entries include actor, UTC timestamp, field, old value, and new value.
- Cart request IDs are scoped to shopper ID. Checkout order IDs are globally unique and return the original order when retried by the same shopper. A successful checkout clears the cart; retrying the same ID does not deduct stock again.
- The UI retains the same request/order ID for an explicit retry. The API also rate-limits search (60/minute/IP) and checkout (10/minute/IP), and sends `Retry-After`.
- The typed browser API client has a 10-second request timeout and retries network failures or 502/503/504 responses twice with bounded exponential backoff; write retries reuse the same idempotency ID. It does not automatically retry 409, 412, or 429 responses.
- The app has no remote service calls or payment side effects. LiteDB write errors are surfaced and checkout state is rolled back in memory. An API health endpoint, structured HTTP logs, trace/correlation ID response header, and Activity trace ID scope support local operation.

For production, replace the single-process lock with database conditional writes and multi-document transactions where supported, or reservation/saga coordination across partitions. Retry transient storage failures only with bounded exponential backoff and the same idempotency key; do not retry validation/conflict responses. Payment and fulfilment would need an outbox and reconciliation flow.

## Security and operations

The current shopper header is a demo identity, not trusted identity; anyone who can reach the API can impersonate users. The product adjustment and audit endpoints are likewise not admin-protected. Before deployment, use OIDC authentication, derive shopper identity from validated claims, require an admin role for catalogue changes, and scope data access to that identity/tenant. Configure CORS per environment, use HTTPS, keep database paths/credentials in environment or secret storage, and never log auth headers or payment data. The app does not collect card data.

ASP.NET Core emits structured request logs and an `X-Correlation-ID`. Rate limits are process-local and IP-based; they must move to a shared gateway/distributed limiter for multiple replicas. The health endpoint currently checks process readiness only; a production health check should also verify the configured database. The local database file should be backed up and protected with filesystem permissions.

## Multi-franchise evolution (design only)

Each franchise will have a tenant identity (`franchiseId`) on products, stock, price history, sales reports, and admin roles. Derive tenant scope from signed authorization claims, never from an untrusted request header. Use franchise-partition-scoped repository operations and policies that prevent cross-tenant reads/writes. Orders can retain immutable product/price snapshots and identify the owning franchise for each line.

Migration sequence: introduce and backfill the canonical franchise ID on every product and audit record; map carts/orders from their line items; verify counts and referential integrity; dual-read/compare for a short period; then switch reads/writes to tenant-scoped repositories. Keep old IDs stable for clients and preserve order snapshots. First, I would add a tenant-scoped repository contract and authorization tests before introducing database partitioning, then load-test RU hot spots and the cross-partition reservation flow.

## Assumptions, extra scenarios, and next steps

- Added limited-edition stock protection, competing checkout tests, failure atomicity tests, persistent idempotency across restart, stale cart acceptance, audit records, per-client rate limits, health checks, and structured correlation logging.
- Known gaps: no database-backed HTTP integration suite, no real authentication, no multiple-replica concurrency, no shipping/payment, and LiteDB's single growing state document.
- Next: split the aggregate document into bounded entity documents, add database integration/concurrency tests against a replica set or Cosmos emulator, implement authentication and admin authorization, test accessible UI behavior, then add reservation and payment outbox workflows.
