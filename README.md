# Sri-Care

Sri-Care is Sri Tel Ltd's customer self-care prototype for CSC 4222 Assignment 4. Existing subscribers can register, manage their mobile services, view bills and complete a simulated payment. Administrators manage catalog products, bill generation and reminder processing.

```powershell
.\scripts\New-DevelopmentEnvironment.ps1
docker compose -f docker-compose.yml -f compose.debug.yml up --build -d
```

The portal is at [127.0.0.1:5080](http://127.0.0.1:5080) and the API Gateway is at [127.0.0.1:8080](http://127.0.0.1:8080). The optional debug file adds loopback access to the simulated OTP inbox and WSO2. The development administrator is `demo.admin`. Its password is configured in `.env`. Fictional customers can use `+94700000001`, `+94700000002` or `+94700000003`.

- [Architecture and alternatives](docs/ARCHITECTURE.md)
- [Database and migrations](docs/DATABASE_DESIGN.md)
- [Security and deployment controls](docs/SECURITY.md)
- [HTTP APIs and integration boundaries](docs/API_GUIDE.md)
- [Deployment and troubleshooting](docs/DEPLOYMENT.md)
- [Testing and verification coverage](docs/TESTING.md)
- [Narrated demonstration](docs/DEMONSTRATION_GUIDE.md)
- [Implementation progress and recorded results](docs/IMPLEMENTATION_PROGRESS.md)
