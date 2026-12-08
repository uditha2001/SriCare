# Sri-Care backend

## Current verification pass

- [x] Inspect the clean checkout, previous progress, service boundaries, Compose, migrations, and integration entry points. The assignment PDF is absent from this checkout.
- [x] Remove the duplicate billing scheduler registration. Preserve exponential reconnect backoff when a broker accepts connections but publish confirmations time out. Identity's existing retention worker scrubs expired authentication payloads during broker outages.
- [x] Strengthen RabbitMQ startup readiness and extend the integrated smoke test with gateway authorization and WSO2 service-issue delivery checks.
- [x] Restore and build the .NET 10 solution with zero warnings and errors. Pass all 11 xUnit tests, including the two PostgreSQL-backed workflows, using a separate Compose PostgreSQL fixture and native service processes. The concurrent first attempt timed out opening database connections. The retry passed with a 60-second connection timeout, now reflected in Compose.
- [x] Pass the frontend clean install, type check, lint, test command, and Vite production build with Node.js 24.
- [ ] Finish the isolated Compose startup and verify registration, provisioning, billing, hosted checkout, settlement, and notifications.
- [ ] Verify outage recovery, unhealthy destination exclusion, and the isolated PostgreSQL test fixture.

The current checkout already includes all mandatory application projects and integration artifacts. Its main outstanding milestone is integrated runtime verification. The local Docker Engine is reachable, and the merged Compose configuration parses. Verification uses the separate `sricare-verification` Compose project and development-only credentials outside the checkout. The broker initialization job created seven running quorum queues and seven classic dead-letter queues. The PostgreSQL fixture confirmed the five expected database owners and migration histories. The customer role was denied access to the other four service databases. The inspection also found public access to the extra database created by the PostgreSQL image for the bootstrap user. Compose now uses `POSTGRES_DB=postgres`, and the bootstrap SQL revokes access to the legacy bootstrap database if present.

## Full-stack continuation

- Preserved the five business databases, seven deployable services, and existing workflow tests.
- Added RabbitMQ confirmed outbox dispatch, quorum-queue consumers, Consul registration, and a YARP gateway that refreshes destination snapshots from passing Consul instances.
- Added WSO2 Synapse artifacts for provisioning, payment sessions, a read-only dashboard and service-issue ingestion.
- Added a React portal in `frontend/`, including customer authentication, services, billing, payment and notification pages, and catalog and billing administration.
- Checklist: repository and assignment brief inspection, backend and PostgreSQL verification, RabbitMQ and Consul integration, WSO2 mediation, YARP, React portal, Compose verification, and documentation. The assignment PDF was absent from the workspace, so the supplied requirements serve as the assignment brief.
- This pass moved exchange, queue and binding provisioning into the RabbitMQ setup job, restricted application broker permissions, and added cleanup of confirmed and discarded outbox rows after 30 days. YARP exposes explicit customer payment routes and keeps the signed callback on the internal network. Compose now provides WSO2 with its Consul and RabbitMQ HTTP URLs.
- Verified in this pass: .NET restore and Debug and Release builds succeeded with zero build warnings or errors. The default xUnit runs passed nine tests and skipped the two isolated PostgreSQL workflow tests. The frontend passed a clean install, type checking, lint, two unit tests, and its production build. Vite preview served the built HTML and JavaScript, including direct requests for registration, billing, and admin pages.
- Native checks: all eight mandatory .NET hosts and WSO2 returned readiness responses after a targeted Payment startup retry. Consul returned passing Core and WSO2 instances. YARP returned catalog data, rejected anonymous bill and admin requests, and returned 404 for the private development and webhook paths. Native PostgreSQL showed the expected owner and migration history in all five databases, including `20261208035259_BillPaymentAppliedTemplate` in Notification. A customer-role connection to Core was denied. Both Compose configurations parsed, all seven Synapse XML artifacts parsed, and the broker setup script passed Bash syntax checking.
- Open verification: a complete end-to-end walkthrough, vendor mediation, outage recovery and the isolated PostgreSQL xUnit fixtures on the updated code. The native RabbitMQ setup completed, but its quorum queues reported `cluster_not_formed` during the earlier concurrent provisioning and then timed out at `basic.consume`. The latest integrated run accepted an OTP request through YARP and left its outbox row pending in PostgreSQL. OTP delivery timed out. Standalone requests to the native WSO2 activation endpoint also timed out. The Compose CLI can parse configuration here and cannot connect to a Docker Engine daemon. The next verification step is the default Compose startup and the integrated script against a clean, isolated broker and database fixture on a Docker-enabled host.
- The service notes and native mode below describe backend-only operation. Use the deployment and demonstration guides for the integrated topology.

## Implementation progress

The .NET 10 solution contains five business services, two mock vendor APIs, a transport-independent contracts library, shared ASP.NET Core hosting and integration helpers, and an xUnit test project. The business hosts use versioned minimal APIs and keep business rules in their application services. Core owns the Catalog, Subscription, and Billing modules. The existing ChatService remains a placeholder.

| Project | Functionality |
| --- | --- |
| IdentityService | Subscriber registration with expiring OTPs, ASP.NET Core Identity, JWTs, refresh rotation and revocation, password recovery and change, and role authorization. Password changes and token issuance serialize per account to revoke refresh tokens during concurrent requests. |
| CustomerService | Profiles, subscriber lists, Sri Lankan mobile normalization, internal subscriber and ownership checks, and administrative status changes |
| CoreService | Catalog administration, provisioning and reconciliation, subscription history, bill generation and outstanding balances, and idempotent payment application |
| paymentService | Full-outstanding-balance checkout, signed webhooks, payment history, reconciliation of uncertain sessions and missed callbacks via the same idempotency key, and duplicate collection protection |
| NotificationService | Template-backed simulated SMS, email, and push delivery, prioritized leased processing, bounded retries, message deduplication, and customer notification history |
| MockProvisioningService | Idempotent activation, deactivation, operation queries, and configurable development failure and delay simulation |
| MockPaymentGateway | Hosted checkout simulation, signed webhook delivery, success, failure, cancellation, and replay of the same event |
| SriCare.Contracts, SriCare.Hosting | Versioned messages, integration DTOs, health checks, JWT and internal authentication, ProblemDetails, correlation, REST adapters, and outbox support |
| SriCare.Tests | Contract tests and HTTP workflow tests using the real PostgreSQL constraints and both vendor mocks |

## Start with Docker Compose

Use the .NET 10 SDK for local builds and tests. Copy `.env.example` to `.env` and fill in the required secrets. Use unique random values for database passwords and internal keys. For Compose database passwords, hexadecimal strings of at least 16 characters avoid connection-string quoting issues. Set `JWT_KEY` and `OTP_KEY` to at least 32 bytes of random text each, and `NOTICE_KEY` to a Base64-encoded 32-byte key. Catch startup and configuration errors with `docker compose logs <service>`.

```powershell
Copy-Item .env.example .env
# Fill in .env before running Compose.
docker compose up -d postgres
docker compose up -d --build
docker compose ps
```

PostgreSQL is bound to loopback port 5432. Compose persists data in `postgres-data` and Identity's ASP.NET Core Data Protection keys in `identity-keys`. The PostgreSQL image runs the bootstrap SQL only on a fresh volume. To reconcile roles, passwords, ownership, and privileges on an existing Sri-Care volume, rerun the SQL against the bootstrap database. It checks for existing roles and databases before creating them and applies the current environment passwords. Run during a maintenance window and restart affected services with the matching credentials.

```powershell
docker compose exec -T postgres sh -c 'psql -X -U "$POSTGRES_USER" -d postgres -f /docker-entrypoint-initdb.d/01-databases.sql'
```

On a native PostgreSQL instance dedicated to Sri-Care, export the five service password variables from `.env.example` and run `psql -X -h 127.0.0.1 -U <bootstrap-user> -d postgres -f postgres/init/01-databases.sql` using the cluster administrator. If local PostgreSQL already owns port 5432, use that native instance or change the Compose host port.

## Databases and migrations

| Service | Database | Owner | Initial migration |
| --- | --- | --- | --- |
| Identity | `sricare_identity_db` | `sricare_identity` | `20261207130111_InitialCreate` |
| Customer | `sricare_customer_db` | `sricare_customer` | `20261207130101_InitialCreate` |
| Core | `sricare_core_db` | `sricare_core` | `20261207130121_InitialCreate` |
| Payment | `sricare_payment_db` | `sricare_payment` | `20261207130131_InitialCreate` |
| Notification | `sricare_notification_db` | `sricare_notification` | `20261207130140_InitialCreate` |

Core stores its tables in `catalog`, `subscription`, `billing`, and `integration`. The other services use their own database's default schema. Each service uses a separate connection string and DbContext. PostgreSQL revokes public database access and explicitly revokes cross-service grants. Business IDs cross service boundaries through contracts and do not impose cross-database foreign keys.

Compose applies migrations on startup. To migrate one database manually from the repository root, select its project using the table below and set `ConnectionStrings__Database` to the matching service credentials. Use the .NET 10 EF CLI, ideally matching EF Core 10.0.11. Identity and the other JWT-protected hosts require `Security__JwtKey` at design time. The Event Log setting below avoids a Windows permissions error during initial history detection.

```powershell
$project = 'backend/CoreService'
$env:ConnectionStrings__Database = 'Host=127.0.0.1;Port=5432;Database=sricare_core_db;Username=sricare_core;Password=<core-password>'
$env:Security__JwtKey = '<configured-jwt-key>'
$env:Logging__EventLog__LogLevel__Default = 'None'
dotnet ef database update --project $project
# Only when changing the model
dotnet ef migrations add <name> --project $project --output-dir Infrastructure/Persistence/Migrations
dotnet ef migrations has-pending-model-changes --project $project
```

## Run individual services

Pass the path and port from this table to `dotnet run --no-launch-profile --project backend/<project> -- --urls http://127.0.0.1:<port>`. With Compose, use `docker compose up -d --build <container>` for an individual service. Start its dependencies as listed before using its business endpoints.

| Project | Container | Local port | Service dependencies |
| --- | --- | --- | --- |
| IdentityService | identity | 5101 | PostgreSQL, Customer |
| CustomerService | customer | 5102 | PostgreSQL |
| CoreService | core | 5103 | PostgreSQL, Customer, Provisioning |
| paymentService | payment | 5104 | PostgreSQL, Core, Gateway |
| NotificationService | notification | 5105 | PostgreSQL, Customer |
| MockProvisioningService | provisioning | 5106 | None |
| MockPaymentGateway | gateway | 5107 | Payment callback for simulation |

For native runs, set `ASPNETCORE_ENVIRONMENT=Development`, `Security__InternalKey` per host, and the database connection and JWT key for each business host. Match each client key to its destination's internal key. The client settings are `Integrations__<Customer|Provisioning|Billing|Gateway>__BaseUrl`, `__Key`, `__TimeoutSeconds`, and `__ReadRetries`. Read-only GETs can retry transient failures within the total HTTP timeout. External writes use durable operation or payment identifiers and explicit reconciliation. Identity also needs `Security__OtpKey`, and Identity and Notification share `Security__NoticeKey`. Use `Security__KeyDirectory` to persist Identity's token protection keys. Set `Gateway__PublicUrl=http://127.0.0.1:5107` and `Gateway__WebhookUrl=http://127.0.0.1:5104/api/v1/payments/webhooks/mock-gateway`. The corresponding Docker settings are in `docker-compose.yml`.

All seven services expose `GET /health/live` and `GET /health/ready`. Business readiness checks database connectivity and migration status, plus configured upstream readiness. The mock gateway can accept sessions independently of the callback target. OpenAPI is served at `/openapi/v1.json` and the development Swagger UI is at `/swagger`. Public endpoints use bearer JWTs where required. Internal endpoints require the recipient service's `X-Internal-Key`. List endpoints accept `offset` and `limit` with a maximum page size of 100.

## REST endpoints

Routes below use `/api/v1` unless they begin with `/internal/v1` or `/checkout`. Administrative API paths require the Administrator role.

| Service | Routes |
| --- | --- |
| Identity | POST `/auth/register/request-otp`, `/auth/register/verify-otp`, `/auth/register/complete`, `/auth/login`, `/auth/refresh`, `/auth/logout`, `/auth/forgot-password`, `/auth/reset-password`, `/auth/change-password` |
| Customer | GET/PUT `/customers/me`, GET `/customers/me/subscribers`, PATCH `/admin/customers/{id}/status` and `/admin/subscribers/{id}/status`, GET `/internal/v1/customers/{id}` and `/internal/v1/subscribers/{id}`, POST `/internal/v1/subscribers/verify` and `/internal/v1/subscribers/verify-ownership` |
| Catalog | GET `/catalog/categories`, `/catalog/services`, and `/catalog/services/{id}`, POST `/admin/catalog/categories` and `/admin/catalog/services`, PUT their `/{id}` routes, PATCH `/admin/catalog/services/{id}/status` |
| Subscription | GET `/subscriptions`, `/subscriptions/{id}`, `/subscriptions/{id}/history`, and `/subscription-operations/{id}`, POST `/subscriptions/activate`, `/subscriptions/{id}/deactivate`, and `/subscription-operations/{id}/reconcile` |
| Billing | GET `/bills`, `/bills/current`, `/bills/history`, `/bills/{id}`, `/bills/outstanding`, and `/internal/v1/bills/{id}/payment-details`, POST `/admin/bills/generate` and `/admin/bills/review-due` |
| Payment | POST `/payments` with `Idempotency-Key`, GET `/payments`, `/payments/{id}`, and `/payments/{id}/status`, POST `/payments/webhooks/mock-gateway` with a raw-body HMAC signature |
| Notification | GET `/notifications` and `/notifications/{id}`, PATCH `/notifications/{id}/read` |
| Mock Provisioning | POST `/provisioning/activate` and `/provisioning/deactivate`, GET `/provisioning/operations/{id}` |
| Mock Gateway | POST `/gateway/payments`, GET `/gateway/payments/{id}`, development POST `/gateway/payments/{id}/simulate` and GET `/checkout/{id}` |

## Demonstration and development message delivery

Set `DEMO_ENABLED=true` and `DEMO_INTEGRATIONS=true` in the development Compose configuration. Set `DEMO_ADMIN_PASSWORD` to a password satisfying the Identity policy. The administrator username is `demo.admin`. The seeded customers have fictional registered numbers and create their own passwords through registration.

| Customer | Subscriber numbers |
| --- | --- |
| Dilani Perera | `+94700000001`, `+94700000002` |
| Naveen Jayasinghe | `+94700000003` |

The seed includes six catalog products, an active voice subscription, a current unpaid bill, and historical paid and overdue bills. Current and historical seed periods are relative to the first time the fixtures are inserted. Identity uses the normalized number that completed registration as the login username.

The temporary endpoints below require Development, the integration flag, and each recipient's internal key. They let a test or operator forward an existing JSON envelope without consuming or marking its outbox record published.

1. Request an OTP from Identity with `{"mobileNumber":"+94700000001"}` and retain the `challengeId`. Read Identity's `GET /internal/v1/development/outbox` and post the corresponding `SendOtp` envelope to Notification's `POST /internal/v1/development/messages`.
2. After the worker delivers the simulated SMS, use Notification's `POST /internal/v1/development/inbox/{messageId}/take` once. Pass the code and challenge ID to Identity's verify endpoint, then pass the returned registration token with the chosen password to complete registration. Password recovery uses the same forwarding path with `SendPasswordResetNotification`.
3. Initiate payment for an outstanding bill and use the gateway's `simulate` endpoint with `{"outcome":"Succeeded","duplicate":true}` to test a signed callback and replay. Read Payment's development outbox and forward the `PaymentCompleted` envelope to Core's `POST /internal/v1/development/apply-payment`. Core applies a payment once and remains the source of the bill balance.
4. Post eligible envelopes from the Identity, Core, or Payment outbox to Notification's messages endpoint to test template rendering and simulated delivery.

## Billing and deployment assumptions

Bills use UTC calendar months and LKR. The prototype charges LKR 150 in fictional usage per monthly bill, adds contracted recurring charges for subscriptions that overlap the month, and adds one-time charges activated during that month. It uses captured prices, no prorating or tax, and a 21-day due date. Administrators generate a bill for one eligible subscriber and month per request. The due review produces reminders within five days of due date, overdue notices, and disconnection warnings after 30 days of delinquency.

Vendor mocks keep operation or payment sessions in memory. Run each as a single instance for this phase. Restarting a mock discards its state, including its ability to re-send an old webhook. Core provisioning uses operation-status lookup and replays an uncertain request with the original operation ID when the vendor returns no record. Repeat the original `POST /api/v1/payments` with the same `Idempotency-Key` and bill ID to reconcile an uncertain checkout or a missed callback. Payment queries the authenticated gateway and preserves its existing transaction ID. A successful Payment record holds the settlement guard while the Core event is pending. In development, pass `"deliverWebhook": false` to the mock simulation endpoint to exercise this recovery path. The mock hosted page accepts no card details. Delivery retries can recover after a worker restart, and a future provider should deduplicate by notification ID when a delivery lease expires after a successful external send.

## Automated verification

Verified on December 8, 2026 with .NET SDK 10.0.400 and a fresh native PostgreSQL 18.1 cluster.

| Check | Result |
| --- | --- |
| Solution build | All 11 projects built with 0 warnings and 0 errors |
| Database bootstrap | Created all five databases and owners. All 35 checked service-role `CONNECT` expectations matched. A customer-role connection to Core was denied. |
| EF Core | All five initial migrations applied under their respective service accounts. Core's four module schemas were present. |
| HTTP startup | Liveness, readiness, OpenAPI and the development Swagger UI responded in all seven mandatory hosts. |
| xUnit | 11 passed, including both PostgreSQL-backed HTTP workflow tests. |

The lifecycle test covers registration and OTP expiry, password reset during refresh rotation, customer profile ownership, provisioning failure and deactivation, bill generation, payment recovery after a missed webhook, signed callback replay, and duplicate payment application. The retry test confirms that a failed delivery records attempts and stops at the configured limit. Docker was unavailable on the verification host. The Dockerfiles and Compose deployment still need a container smoke test on a host with Docker.

```powershell
dotnet build backend/SriCare.slnx
dotnet test backend/SriCare.slnx
```

The workflow tests require a fresh, disposable seeded stack. They register the two fictional customers, update an OTP timestamp for the expiry test, create bill and payment records, and test notification retries. For a Compose test run, use an unused project and database volume, enable the demo flags, and set `AUTH_REQUESTS_PER_MINUTE=120`, `PROVISIONING_FAILURE_CODE=MELODY`, `NOTIFICATION_FAIL_RECIPIENT=naveen@example.test`, `NOTIFICATION_RETRY_SECONDS=1`, and `NOTIFICATION_MAX_ATTEMPTS=2`. Ensure loopback ports 5101–5107 and 5432 are available.

Set `SRICARE_TEST_BASE=http://127.0.0.1:510` as the URL prefix before the final service port digit. Set `SRICARE_TEST_ADMIN` to the configured demo password, the `SRICARE_TEST_<SERVICE>_KEY` variables to the matching internal keys, and `SRICARE_TEST_IDENTITY_DB` and `SRICARE_TEST_NOTIFICATION_DB` to their loopback PostgreSQL connection strings. A native isolated test stack with a common internal key can set `SRICARE_TEST_INTERNAL` as a fallback. Run `dotnet test backend/SriCare.Tests` with those variables set. The contract tests also run without the stack.

## Integrated messaging and optional chat

In the integrated configuration, the WSO2 and Consul-enabled clients, YARP, and RabbitMQ run together. Outbox workers publish pending versioned envelopes with confirms. The Core and Notification consumers call the existing idempotent application handlers. The manual forwarding endpoints remain available for the separate native, broker-disabled test fixture. Authentication secrets are encrypted in transit through the broker payload and removed from storage on expiration.

For ChatService, create an independently owned `sricare_chat_db` and add `Conversation`, `ConversationParticipant`, and `ChatMessage` tables. Enforce unique conversation membership and index messages by conversation and a monotonic sequence for history and reconnect cursors. Gate customer access by customer identity and agent access by the SupportAgent role plus conversation assignment. Use authorized SignalR groups at `/hubs/chat`, save messages before broadcasting, and return missed messages through paginated history. Keep conversation management in the application layer and use the hub for delivery.
