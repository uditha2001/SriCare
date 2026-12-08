# API guide

Use the portal's same-origin proxy or YARP at `http://127.0.0.1:8080`. Business paths have prefix `/api/v1`. List resources use `offset` and `limit` (1–100). Non-success responses use ProblemDetails except provisioning operations that return an operation state.

| Public path | Responsibilities |
| --- | --- |
| `/auth` | Registration request/verify/complete, login, refresh, logout, forgot/reset/change password |
| `/dashboard` | WSO2 aggregation of current customer, subscribers, subscriptions and outstanding balance |
| `/customers/me` and `/customers/me/subscribers` | Customer profile GET and PUT, associated subscriber access |
| `/catalog/categories` and `/catalog/services` | Public read-only catalog and product details |
| `/subscriptions` and `/subscription-operations` | Operations, activation, deactivation, history, latest operation and reconciliation |
| `/bills` | Current and historical lists, bill item details, outstanding total |
| `/payments` | Initiation with Idempotency-Key, payment list, detail and status |
| `/notifications` | History with optional type prefix, details, unread count, mark read |
| `/admin/catalog` | Category and product list, creation and editing, product activation status |
| `/admin/bills` | Generate a subscriber's monthly bill and review due bills |
| `/admin/subscribers/billing-accounts` | List active subscriber accounts for billing |
| `/checkout/{paymentId}?key=…` | Development hosted payment simulation protected by its checkout capability |

The gateway has no public routes for `/internal/**`, the mock simulation API or the WSO2 alert API. The vendor's webhook URL is internal and validates its raw-body signature. The development inbox is directly reachable only with the optional debug override. Existing backend route details and individual Swagger locations are in [implementation progress](IMPLEMENTATION_PROGRESS.md).

Include the JWT in `Authorization: Bearer <token>`. The browser cookie mode sends `X-SriCare-Browser: 1` for auth calls. Other clients can use the refresh token returned by login and post it in JSON. Supply an `X-Correlation-Id` UUID to trace a workflow; an invalid or missing ID is replaced by YARP.
