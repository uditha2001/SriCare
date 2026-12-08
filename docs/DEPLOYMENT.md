# Deployment

Use Docker Engine with Compose v2, .NET 10 for native checks and Node.js 24 for frontend development. Sri-Care uses one instance each of PostgreSQL, RabbitMQ, Consul and WSO2. The default WSO2 JVM heap is capped at approximately 512 MB. On an 8 GB machine, stop unrelated containers and build with `COMPOSE_PARALLEL_LIMIT=2` if needed. Native builds and frontend checks are available without Docker.

```powershell
.\scripts\New-DevelopmentEnvironment.ps1
docker compose config --quiet
docker compose up --build -d
docker compose ps
```

For the local demonstration, add `-f docker-compose.yml -f compose.debug.yml` before the Compose subcommand. That exposes Notification and WSO2 to loopback for operator-only checks. Store the generated secrets in `.env`. For a manual setup, use `.env.example` and replace every blank required secret. Use at least 16 alphanumeric characters for both broker application passwords. Avoid URL-reserved characters in broker passwords. See [security](SECURITY.md) for non-local deployments.

| URL | Purpose |
| --- | --- |
| http://127.0.0.1:5080 | Portal |
| http://127.0.0.1:8080 | YARP public API |
| http://127.0.0.1:15672 | RabbitMQ management, user `sricare-admin` |
| http://127.0.0.1:8500/ui | Consul UI |
| http://127.0.0.1:5105 | Notification development inbox with debug override |
| http://127.0.0.1:8290 | WSO2 with debug override |

```mermaid
flowchart LR
    Browser -->|5080| Nginx[Frontend container]
    Browser -->|8080| YARP[API gateway container]
    Operator -->|loopback| Dashboards[RabbitMQ and Consul management]
    subgraph Compose[Compose bridge]
      Nginx --> YARP
      YARP --> Services[Seven ASP.NET Core services]
      Services --> DB[(PostgreSQL named volume)]
      Services --> MQ[(RabbitMQ named volume)]
      Services --> MI[WSO2 MI]
      YARP --> Consul[(Consul data)]
      MI --> Consul
    end
```

Use `docker compose logs <service>` to investigate readiness. The RabbitMQ setup job creates the vhost, scoped accounts, exchanges, queues, and bindings before broker clients start. For a native broker, run `middleware/rabbitmq/init.sh` with the three broker passwords and `BROKER_HTTP_URL` before starting the application services. WSO2 deploys Synapse APIs from its default configuration directory and queries the Consul HTTP API for passing instances. Verify deployment logs if a mediated URL returns 404.

PostgreSQL's bootstrap runs on a new named volume. For an existing volume, run the documented bootstrap SQL reconciliation only when credentials or ownership need changing. Preserve volumes during routine stops and upgrades. Seed future customer data on purpose using the development flag. Disabling it does not remove previously seeded records.

The native PostgreSQL and individual service commands remain available in [implementation progress](IMPLEMENTATION_PROGRESS.md). In native mode broker workers and Consul registration enable only when configured. Vite's dev server forwards to port 8080; set `VITE_API_BASE_URL` at build time for a separately hosted gateway.
