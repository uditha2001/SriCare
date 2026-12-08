# Security

## Browser and API

Identity uses ASP.NET Core password hashing, rate-limited OTP and login endpoints, keyed OTP verification, refresh rotation and account lockout. Login and refresh issue a short-lived JWT with roles and customer identity. The browser receives refresh credentials in a SameSite Strict, HttpOnly cookie scoped to the auth routes and keeps the access token in memory. The browser sends a dedicated header for cookie operations, and YARP permits that header with credentials only for configured CORS origins. Use HTTPS for production so refresh cookies are always Secure. Each business API validates bearer tokens independently and applies ownership checks. The gateway filters internal routes and strips any supplied internal key.

The Compose file is for the local demonstration. Use an HTTPS deployment with TLS for public entry points and enable authenticated TLS for internal traffic before deployment beyond local development. Configure Consul ACLs and distribute per-service Consul tokens using a secret manager. The single-node demonstration uses its isolated Docker network with loopback-only management exposure. The shared JWT signing key is distributed to the trusted validating services. Production can use an asymmetric issuer and public verification keys instead.

## Internal traffic and messaging

- Backend HTTP internal routes require a service key. WSO2 forwards the vendor key only after discovery and retains the customer's own signed JWT for dashboard reads.
- The broker uses a dedicated vhost with scoped application credentials. WSO2 has a separate password restricted to publishing service-issue events. Use an `amqps://` URL and valid certificates in non-local deployments.
- OTP and recovery secrets are encrypted in command payloads, expire in the broker and handler, and are removed from the source outbox after broker confirmation or expiry. The simulated inbox is development-only, internal-key protected and removes a secret when retrieved. Ordinary notification APIs exclude sensitive records.
- Gateway callbacks are delivered directly to Payment over the internal network. The backend binds the HMAC to the original raw bytes and checks the payment, transaction, amount and currency. A browser return triggers authoritative status reads.
- The simulated checkout uses an unguessable capability, a restrictive CSP, a no-referrer policy and no-store responses. Default logging omits capability query strings. No real card details are collected.
- PostgreSQL role isolation is enforced at connection time. Database passwords, broker credentials, protection keys and demo passwords come from environment configuration. Keep `.env` untracked.

Provider calls can be retried after an interrupted lease. A production provider should use the notification identifier as its side-effect idempotency key. The prototype makes no production compliance or payment certification claim.
