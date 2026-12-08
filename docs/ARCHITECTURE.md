# Sri-Care architecture

Sri Tel delegates account, network and billing workflows to independently deployable services. YARP provides the public API. WSO2 mediates vendor REST protocols and aggregates customer data. RabbitMQ distributes business facts and urgent authentication commands after local commits.

## Conceptual architecture

```mermaid
flowchart LR
    Customer[Customer] --> Portal[Self-care portal]
    Administrator[Administrator] --> Portal
    Portal --> Entry[Public API gateway]
    Entry --> Domain[Account and telecom business services]
    Domain --> ESB[Enterprise service bus]
    ESB --> Vendors[Provisioning and payment systems]
    Domain --> Broker[Asynchronous messages]
    Broker --> Domain
```

## Implementation

```mermaid
flowchart LR
    React[React / Tailwind] --> YARP[YARP API Gateway]
    YARP --> Identity[Identity]
    YARP --> Customer[Customer]
    YARP --> Core[Core / Catalog / Subscription / Billing]
    YARP --> Payment[Payment]
    YARP --> Notification[Notification]
    YARP --> MI[WSO2 MI]
    MI --> Customer
    MI --> Core
    Core --> MI
    Payment --> MI
    MI --> Provisioning[Mock provisioning]
    MI --> Gateway[Mock payment gateway]
    YARP --> Gateway
    Gateway -->|raw signed webhook| Payment
    Identity --> MQ[RabbitMQ]
    Core --> MQ
    Payment --> MQ
    MI --> MQ
    MQ --> Core
    MQ --> Notification
    YARP -.-> Consul[Consul]
    MI -.-> Consul
```

### Responsibilities and patterns

| Pattern | Usage |
| --- | --- |
| SOA and microservices | Stable versioned HTTP resources and message contracts expose independent business capabilities. Core keeps three related modules and their local relationships together. |
| API Gateway | YARP validates JWTs and roles, rate-limits requests and proxies allowlisted routes to healthy Consul destinations. |
| ESB and orchestration | Synapse resolves vendors via Consul, transforms JSON requests and responses, retains operation identifiers and normalizes transport faults. The dashboard sequence composes Customer and Core reads with the caller's bearer token. |
| Content-based routing | RabbitMQ topic exchanges route each versioned message type. WSO2's alert API validates external incident content and publishes a normalized service-issue event. |
| Event-driven architecture and publish–subscribe | Payment completion independently reaches Core and Notification. Core publishes a separate balance-applied fact after the bill commit. |
| Database per service and adapter | Each business host owns one database. Typed HTTP adapters isolate external protocols and carry authentication and correlation IDs. |
| Transactional outbox, inbox and idempotent consumer | The publishing workers claim existing outbox rows with PostgreSQL row locks. They purge confirmed and discarded records after 30 days and retain unresolved records. Core records payment and envelope IDs atomically with the balance update. Notification records message IDs atomically with queue entries. |
| Retry and dead-letter channel | Reads can retry transient HTTP failures, provisioning and checkout use stable IDs for reconciliation, and RabbitMQ uses bounded quorum-queue redelivery and dead-letter queues. |
| Circuit breaker | No custom application circuit breaker is configured. Consul excludes unhealthy instances and typed clients apply timeouts with bounded read retries. |
| Correlation identifier | YARP generates or normalizes a correlation GUID and propagates it across HTTP, through WSO2 and in message envelopes. |

## Discovery

```mermaid
sequenceDiagram
    participant Service
    participant Consul
    participant YARP
    participant WSO2
    Service->>Consul: Register address, port and readiness URL
    Consul->>Service: Poll /health/ready
    YARP->>Consul: Query passing instances
    YARP->>YARP: Publish destination snapshot
    WSO2->>Consul: Resolve selected service before calling it
    Service->>Consul: Deregister on graceful shutdown
```

Docker supplies bootstrap DNS for Consul, PostgreSQL, RabbitMQ and the WSO2 health registration. Service instances advertise their hostnames. In native mode, typed adapters and the gateway accept explicit configured destinations if Consul is disabled.

## Outbox and inbox

```mermaid
sequenceDiagram
    participant Producer
    participant Database
    participant Worker
    participant Broker
    participant Consumer
    participant Inbox
    Producer->>Database: Commit state and outbox record together
    Worker->>Database: Claim one pending row using SKIP LOCKED
    Worker->>Broker: Publish persistent message with mandatory routing
    Broker-->>Worker: Confirmation
    Worker->>Database: Record publication
    Broker->>Consumer: At-least-once delivery
    Consumer->>Inbox: Commit deduplication key and business change
    Consumer-->>Broker: ACK after commit
    Broker->>Broker: Dead-letter permanently failed or exhausted deliveries
```

## Architecture alternatives

| Dimension | Sri-Care hybrid | Centralized ESB and shared database | Modular monolith |
| --- | --- | --- | --- |
| Coupling | Contracts across domains, local joins inside Core | Shared schema couples consumers to tables and release coordination | Clear module APIs are possible, with one process and release |
| Deployment | Service and adapter changes deploy independently | ESB rules and schema changes can affect several capabilities | One deployment is easy to coordinate |
| Scale | Scale portal, APIs and notification work by workload | Shared database and central integration layer can bottleneck | Scale the application as a unit |
| Consistency | Strong locally, eventual across services | Shared transactions simplify consistency but increase coordination | Straightforward local consistency |
| Operations | Broker, discovery and ESB add operational work | Centralized routing is simpler to observe, with a larger failure domain | Smallest operational footprint |
| Failure isolation | Payment, billing and notification can progress independently | Shared database or ESB failure affects more flows | One process fault can affect all modules |
| Sri Tel fit | Demonstrates network mediation, independent data ownership and asynchronous customer communications | Useful when many integrations already depend on one ESB and common schema | Suitable for a small team and simpler operating environment |

The hybrid explicitly demonstrates SOA integration patterns while keeping payment and billing decisions within their owning services. Core acts as one deployable unit because billing relies on local catalog and subscription snapshots. PostgreSQL logical databases avoid the resource cost of several physical instances.

## Proposed chat extension

```mermaid
flowchart LR
    Customer --> Gateway[YARP authenticated WebSocket route]
    Agent --> Gateway
    Gateway --> Hub[SignalR hub]
    Hub --> UseCases[Conversation application service]
    UseCases --> ChatDB[(Independent chat database)]
    UseCases --> Hub
```

A conversation has participants and an optional assigned support agent. Authorize membership on connect and on every message. Store each message with a monotonic sequence before notifying its SignalR group. On reconnect, request messages newer than the last sequence and persist read receipts. The repository keeps chat as an optional design.
