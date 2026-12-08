# Sri-Care demonstration

Prepare an unregistered fictional subscriber and start the Compose stack with its debug override before recording. Keep the operator terminal separate from the customer screen so development secrets and codes stay outside the recording.

| Time | Narration and action |
| --- | --- |
| 0:00–1:00 | Explain Sri Tel's self-care scenario and show the landing page. |
| 1:00–3:00 | Explain the service boundaries, PostgreSQL ownership, YARP, WSO2 and the broker on the architecture diagram. |
| 3:00–4:00 | Show Consul passing instances and RabbitMQ command/event exchanges. Describe the outbox and the two independent payment subscribers. |
| 4:00–8:30 | Register a fictional subscriber, sign in, open the dashboard, activate a data package, generate a bill as admin, and pay via hosted checkout. Return to the bill and open notifications. |
| 8:30–9:30 | Show database role isolation, discuss the two alternatives, and explain the proposed chat extension. |

## Operator steps

1. Create development configuration and start the stack with the override shown in [deployment](DEPLOYMENT.md). Wait for gateway readiness.
2. Register `+94700000001`. Use the browser network response from `request-otp` to obtain its `challengeId`. In the operator terminal, use the matching notification key from the local configuration. For password recovery use `/internal/v1/development/inbox/recovery/take` with a JSON `mobileNumber` body and the same key.
3. Capture the one-time simulated OTP after RabbitMQ delivers the command. Enter it in the browser, choose a compliant password and sign in.
4. Select an eligible mobile number in Packages and activate Everyday 20 GB. Verify status in My services and the resulting notification.
5. Sign in as `demo.admin` in a separate browser profile. In Administration select one of the fictional numbers and the current month. Generate the bill. For the first fictional customer, `+94700000002` has no seeded current bill and is convenient for this step.
6. As the customer, open the bill, choose **Pay now** and select **Simulate success**. Confirm the transaction and then the updated billing balance. Show the payment confirmation and billing balance update as separate events.
7. Inspect passing services in Consul and bindings or ready message counts in RabbitMQ. WSO2's artifacts mediate the provisioning and payment routes while the dashboard reads customer and core data. Use response correlation IDs and service logs to trace a request.
8. Open the PostgreSQL query from the database guide and verify one owning service per database. Review the optional chat diagram as a proposed extension.

```powershell
Invoke-RestMethod -Method Post `
  -Uri "http://127.0.0.1:5105/internal/v1/development/inbox/$challengeId/take" `
  -Headers @{ 'X-Internal-Key' = $notificationKey }
```

### Registration

```mermaid
sequenceDiagram
    participant Portal
    participant Identity
    participant Broker
    participant Notification
    Portal->>Identity: Request OTP through YARP
    Identity->>Identity: Check subscriber through Customer and commit challenge
    Identity->>Broker: Publish protected SendOtp
    Broker->>Notification: Deliver urgent command
    Notification->>Notification: Deliver simulated SMS
    Portal->>Identity: Verify OTP and create password
```

### Activation

```mermaid
sequenceDiagram
    participant Portal
    participant Core
    participant WSO2
    participant Vendor
    Portal->>Core: Activate service through YARP
    Core->>WSO2: Send operation ID after persisting pending state
    WSO2->>Vendor: Resolve and mediate provisioning
    Vendor-->>WSO2: Confirm activation
    WSO2-->>Core: Normalize outcome
    Core-->>Portal: Operation status
```

### Payment

```mermaid
sequenceDiagram
    participant Portal
    participant Payment
    participant WSO2
    participant Gateway
    participant RabbitMQ
    participant Core
    Portal->>Payment: Initiate with idempotency key
    Payment->>WSO2: Create mock payment session
    WSO2->>Gateway: Transformed request
    Gateway-->>Portal: Hosted checkout
    Gateway->>Payment: Direct signed callback
    Payment->>RabbitMQ: PaymentCompleted after commit
    RabbitMQ->>Core: Apply payment once
    Core->>RabbitMQ: BillPaymentApplied after commit
    Portal->>Core: Read authoritative balance
```

### Notifications

```mermaid
sequenceDiagram
    participant Producer
    participant RabbitMQ
    participant Notification
    participant DB
    participant Sender
    Producer->>RabbitMQ: Event or urgent command
    RabbitMQ->>Notification: Deliver through independent queue
    Notification->>DB: Commit deduplication key and delivery request
    Notification-->>RabbitMQ: ACK
    Notification->>Sender: Lease and deliver simulated notification
    Notification->>DB: Record result or schedule retry
```
