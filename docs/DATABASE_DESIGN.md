# Database design

One PostgreSQL 18 cluster hosts five logical databases. Each application connects as its own database owner to apply EF migrations and run queries. The bootstrap SQL revokes public and cross-service grants, with distinct credentials for each role. Cross-service IDs refer to HTTP and event contracts. Core has local foreign keys between its modules.

```mermaid
flowchart LR
    I[Identity service] --> ID[(sricare_identity_db)]
    C[Customer service] --> CD[(sricare_customer_db)]
    B[Core service] --> BD[(sricare_core_db)]
    P[Payment service] --> PD[(sricare_payment_db)]
    N[Notification service] --> ND[(sricare_notification_db)]
    BD --- S1[catalog]
    BD --- S2[subscription]
    BD --- S3[billing]
    BD --- S4[integration]
```

| Owner role | Data and key invariants |
| --- | --- |
| sricare_identity | Identity users and roles, unique CustomerId, protected OTP challenges, hashed refresh tokens, transactional outbox |
| sricare_customer | Customers and subscribers, unique mobile and account numbers, contact information and subscriber status |
| sricare_core | Catalog categories and products, subscriptions with captured prices, operation and history records, bill and item tables, unique bill per subscriber and period, unique applied payment and envelope IDs |
| sricare_payment | Payments, transaction audit, webhook event IDs and body hashes, active settlement guard for each bill and outbox |
| sricare_notification | Templates, notifications, leased delivery attempts, processed message identifiers and retry tracking |

Core uses numeric monetary amounts with explicit two-decimal precision. Monthly bills use UTC calendar months and LKR. They add a fictional LKR 150 usage charge to captured recurring and one-time subscription prices. The prototype uses a 21-day due date, recurring overlap and no prorating or tax. Due review issues reminders, overdue notices and disconnection warnings. It does not disconnect services as a side effect of bill review.

Initial schema IDs and per-service `dotnet ef` commands are in [implementation progress](IMPLEMENTATION_PROGRESS.md). Notification has a forward migration for the bill payment-applied template. Compose applies migrations using each service owner on startup. EF coordinates concurrent migration runs through the PostgreSQL migration lock. The setup uses named persistent volumes.

For a privileges check from the PostgreSQL bootstrap account, run:

```sql
SELECT role.rolname, db.datname, has_database_privilege(role.rolname, db.datname, 'CONNECT') AS can_connect
FROM pg_roles role CROSS JOIN pg_database db
WHERE role.rolname IN ('sricare_identity','sricare_customer','sricare_core','sricare_payment','sricare_notification')
  AND db.datname LIKE 'sricare%db'
ORDER BY role.rolname, db.datname;
```

There should be five allowed pairs among the 25 entries. The native harness also checks access to maintenance databases. See [deployment](DEPLOYMENT.md) before reconciling an existing volume.
