# Testing

## Build and automated checks

```powershell
dotnet restore backend/SriCare.slnx
dotnet build backend/SriCare.slnx
dotnet test backend/SriCare.slnx
Push-Location frontend
npm ci
npm run typecheck
npm run lint
npm test
npm run build
Pop-Location
```

The xUnit backend workflow fixture requires a fresh seeded PostgreSQL test cluster. Set its `SRICARE_TEST_*` configuration as described in [implementation progress](IMPLEMENTATION_PROGRESS.md). It exercises the service-native path with secured forwarding enabled and the broker disabled. The integrated path uses real asynchronous messages and the same application handlers.

```powershell
docker compose -f docker-compose.yml -f compose.debug.yml up --build -d
.\scripts\Test-IntegratedWorkflow.ps1
```

Use PowerShell 7 and a fresh test stack with the demo flags enabled and an unregistered fictional number. The script checks gateway readiness and access rules, broker-driven OTP, WSO2 dashboard and provisioning, hosted checkout, automatic balance settlement, and independent notification fan-out. It also submits a service issue through WSO2 and waits for the resulting RabbitMQ notification. Run it against a separate test deployment to preserve demonstration fixtures.

The latest native run reached registration and left an OTP outbox row in PostgreSQL while RabbitMQ quorum consumers were timing out. The tests above still need a complete run on a Docker-enabled host. The Vite preview smoke test covered static assets and deep-link HTML. Browser interaction and the Compose Nginx runtime remain separate checks.

## Resilience checks

1. Stop RabbitMQ on the test stack. Generate a bill and inspect the producer's pending outbox rows. Resume RabbitMQ and verify the notification arrives.
2. Stop Notification. Generate a bill and pay another outstanding bill. Core should settle payment and the Notification queues should accumulate messages. Resume it and check notifications once per message ID.
3. Stop Core. Confirm its Consul check becomes unhealthy and the gateway returns an unavailable response for Core routes after a snapshot refresh. Check that unrelated service destinations remain active where their readiness dependencies permit it.
4. Test an unsigned gateway webhook on the private Payment network and cross-customer reads through YARP. Expect signature rejection and resource ownership enforcement. Repeat the same gateway simulation event to check duplicate handling.
5. Inspect the five database migration histories and verify denied cross-role connections using [the database guide](DATABASE_DESIGN.md).

Actual execution results and environment limitations are recorded in [implementation progress](IMPLEMENTATION_PROGRESS.md). Availability checks on local single instances do not establish production high availability.
