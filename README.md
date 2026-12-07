# Run the application

Install the .NET 10 SDK selected by `global.json` and Docker with Compose. Start Docker before running these commands.

## Local configuration

```sh
cp .env.example .env
```

Set `POSTGRES_PASSWORD` in the ignored `.env` file to a private random hexadecimal value. Keep it unchanged while reusing the database volume. For MessageBird, set `MESSAGEBIRD_API_KEY` to your free test key and `MESSAGEBIRD_ORIGINATOR` to your sender ID. To work offline, explicitly set `SMS_PROVIDER=Fake`. Load the local variables into your shell:

```sh
set -a
. ./.env
set +a
export ConnectionStrings__Notifications="Host=localhost;Database=notifications;Username=notifications;Password=${POSTGRES_PASSWORD}"
export Sms__Provider="${SMS_PROVIDER:-MessageBird}"
```

The first API build creates `src/Fintech.Notifications.Api/appsettings.Development.json` from `appsettings.example.json`. Later builds preserve local edits. The development file is ignored by Git and excluded from publish output and the Docker build context.

Use the development file for local API settings. Supply secrets through .NET user secrets or environment variables: `ConnectionStrings__Notifications`, `Sms__ApiKey`, and `Sms__Originator`. User secrets load automatically in Development. Never put secrets in the example. MessageBird supports Test mode only. Selecting it requires a private test API key and originator at startup, including when dispatch is paused. Fake mode needs no provider credentials.

`MESSAGEBIRD_API_KEY` and `MESSAGEBIRD_ORIGINATOR` are read directly from server-side configuration. Existing `Sms:ApiKey` / `Sms:Originator` user-secret and environment settings remain supported; nonempty `MESSAGEBIRD_*` values take precedence.

The standalone Migrations command reads `ConnectionStrings__Notifications` from the environment and does not load API configuration files or API user secrets.

## Database migrations

Start PostgreSQL, then run the separate migration project:

```sh
docker compose up -d --wait postgres
dotnet run --project src/Fintech.Notifications.Migrations
```

For local synthetic data, run:

```sh
DOTNET_ENVIRONMENT=Development dotnet run --project src/Fintech.Notifications.Migrations -- --seed
```

The command applies pending versioned SQL migrations and exits. `--seed` also inserts synthetic credit `CR-10001` and Reminder, PaymentNotice, and Termination templates; it is allowed only in Development. Repeated seeding preserves existing records and does not restore deleted clients.

Run migrations once before deploying the API, for example as a deployment job. Concurrent migration commands serialize through a PostgreSQL advisory lock and validate migration checksums. API pods never run or wait for that migration lock during startup. The API image contains no migration runner or SQL resources.

## MessageBird test mode

For CLI development, save the private values loaded from `.env` into .NET user secrets:

```sh
dotnet user-secrets set 'Sms:ApiKey' "$MESSAGEBIRD_API_KEY" --project src/Fintech.Notifications.Api
dotnet user-secrets set 'Sms:Originator' "$MESSAGEBIRD_ORIGINATOR" --project src/Fintech.Notifications.Api
```

Alternatively, export `Sms__ApiKey` and `Sms__Originator` directly. User secrets are available in Development; published deployments use runtime environment variables. Compose maps `MESSAGEBIRD_API_KEY` and `MESSAGEBIRD_ORIGINATOR` from the ignored `.env` file. Never put usable keys into the example, source code, sample requests, or shell history.

Start the API with MessageBird selected and the dispatcher enabled:

```sh
Sms__Provider=MessageBird Sms__Mode=Test Dispatcher__Enabled=true \
  dotnet run --project src/Fintech.Notifications.Api --launch-profile http
```

The adapter posts JSON to `https://rest.messagebird.com/messages` with `Authorization: AccessKey ...`, `Content-Type: application/json`, and `Accept: application/json`. Its JSON contains `recipients`, `originator`, and `body`. A single international recipient is serialized as a numeric MSISDN with its country code and without the leading `+`, following the [official JSON request example](https://developers.messagebird.com/api/#requests). `MessageBird` is the example originator. The assignment plan identifies this legacy SMS API; no different Bird endpoint is specified there. The original assignment PDF is not checked in.

### Opt-in real API smoke test

The smoke test uses the real typed HTTP client and requires no database, application host, payment, or account top-up. It makes one request and never retries it automatically. Set your private variables in the terminal, or export them from the ignored `.env` file. Use a free Connectivity Platform `test_` key:

```sh
read -rs MESSAGEBIRD_API_KEY
export MESSAGEBIRD_API_KEY
export MESSAGEBIRD_ORIGINATOR=MessageBird
export MESSAGEBIRD_TEST_RECIPIENT='<international-number-with-country-code>'
```

The recipient accepts `+` followed by a country code and number, or country-code digits without `+` (2–15 digits, no spaces). Replace the recipient placeholder locally. The key is entered silently and is not stored in shell history. Do not substitute a live key or a public documentation key.

Run this exact command from the repository root:

```sh
RUN_MESSAGEBIRD_SMOKE=1 dotnet test tests/Fintech.Notifications.UnitTests \
  --filter 'Category=MessageBirdSmoke' --logger 'console;verbosity=detailed'
```

Normal test runs skip this smoke test. Even when explicitly opted in, it stops before creating the HTTP client if `MESSAGEBIRD_API_KEY` is missing or does not start with `test_`. A missing/invalid originator or recipient also stops it before the request. `MESSAGEBIRD_TEST_RECIPIENT` is used only by the smoke test and is never hardcoded or exposed by the API.

On success, the test reports the HTTP status and provider message ID as API acceptance only. Provider errors and timeouts fail the check with a normalized error, without printing raw responses, the key, the recipient, or message body. [Test keys send no SMS and consume no credits](https://messagebird.com/support-center/omnichannel-and-connectivity/developers-and-more/what-is-the-difference-between-a-live-key-and-a-test-key). Handset delivery is never asserted in test mode.

To check persistence separately, start the application with private test credentials, submit a notification using a fresh idempotency key, then poll its status URL. API acceptance is `Submitted` with provider mode `MessageBirdTest`; the attempt and credit projection store only allowlisted fields, including the HTTP status and provider message ID. A failed or ambiguous request keeps its status on replay; a deliberately new provider check needs a new key.

## Docker Compose

After applying migrations:

```sh
docker compose up --build -d api
curl --fail http://localhost:5000/health/live
curl --fail http://localhost:5000/health/ready
```

Compose runs PostgreSQL and the API; it does not run migrations. The database binds to `127.0.0.1:5432`; the API binds to `127.0.0.1:5000`. The Dockerfile only builds and runs the API.

```sh
docker compose logs api
docker compose down
```

The database volume is preserved on shutdown. Accepted requests are durably queued and dispatched in the configured mode. Dispatch is enabled by default; `Dispatcher__Enabled=false` pauses it. Existing ignored development settings and `.env` files are preserved, so update older local settings if they still disable dispatch.

## Run the API with the .NET CLI

With the database running, environment configured, and migrations applied:

```sh
dotnet build
dotnet run --project src/Fintech.Notifications.Api --launch-profile http
```

The API requires a PostgreSQL connection string. Liveness checks only the host; readiness verifies PostgreSQL connectivity and the initial migration. An unmigrated database leaves readiness unhealthy without making schema changes.

## Use the API

List the available templates, then request a notification:

```sh
curl --fail http://localhost:5000/api/templates
curl --fail-with-body -i http://localhost:5000/api/notifications \
  -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: reminder-cr-10001-1' \
  -d '{"creditNumber":"CR-10001","templateCode":"Reminder"}'
```

A successful request returns 202, a notification ID, and its status URL in the response body and Location header. Retrieve that URL:

```sh
curl --fail http://localhost:5000/api/notifications/NOTIFICATION_ID
```

Reuse the same key and request to retrieve the original notification without queuing another send. Credit numbers and template codes have surrounding whitespace trimmed; template codes are case-sensitive. A different credit/template with the same key returns 409. Use a new key for an intentionally separate notification. Provider mode defaults to MessageBirdTest; Fake requires explicit `Sms__Provider=Fake` with `Sms__Mode=Test` at startup.

Soft-delete the seeded client using its system UUID:

```sh
curl --fail-with-body -i -X DELETE http://localhost:5000/api/clients/a0000000-0000-4000-8000-000000000001
```

Deletion returns 204, clears the client UUID, and cancels pending work. Subsequent deletion or new sends for that client return 404. Existing notification history remains queryable, and idempotent replays return its current status. A dispatch that has already started cannot be recalled.

Errors use Problem Details: 400 for invalid requests, 404 for missing resources, 409 for key conflicts, and 503 when database operations cannot complete. Retry an uncertain acceptance using the original idempotency key. Status responses exclude recipients, rendered messages, credit numbers, and raw provider responses.

## Background dispatch

To process simulated messages for an active client with the .NET CLI:

```sh
Sms__Provider=Fake Sms__Mode=Test Sms__FakeScenario=RetryOnce Dispatcher__Enabled=true \
  dotnet run --project src/Fintech.Notifications.Api --launch-profile http
```

Or with Compose:

```sh
SMS_PROVIDER=Fake SMS_FAKE_SCENARIO=RetryOnce DISPATCHER_ENABLED=true \
  docker compose up --build -d api
```

Submit a notification with a new idempotency key and poll its status URL. `RetryOnce` simulates a definite rejection on attempt 1 and success on attempt 2. Other fake scenarios are `Success`, `PermanentFailure`, and `Unknown`. They make no network calls. Notification mode and stored response data identify these results as simulated. Fake workers only claim Fake notifications; existing MessageBirdTest requests remain queued.

Each pod processes one item at a time using PostgreSQL claims and per-attempt leases. The send starts only after a transaction checks the current lease, records the attempt, and commits. No database transaction remains open during the gateway call. Safe failures use bounded exponential backoff with jitter and honor Retry-After; uncertain sends stop as OutcomeUnknown. Expired unstarted work can be reclaimed; expired started work is finalized as unknown without resending. Known responses are persisted again after transient database failures without repeating the gateway call.

Configure polling, lease duration, send timeout, retry delay, and maximum attempts through the `Dispatcher` section of the development settings or matching environment variables, for example `Dispatcher__MaxAttempts=3`. The lease must exceed the send timeout by at least ten seconds. Stop with Ctrl+C; an interrupted send is treated conservatively as unknown. Multiple pods must share the database. Migrations remain a separate command.

MessageBird uses a typed HTTP adapter for the fixed SMS endpoint, with one numeric international recipient and the three required JSON fields. Redirects and HTTP retry handlers are disabled. Documented 429 rejections are safe to retry and honor Retry-After. Definitive authentication/validation failures stop permanently; timeouts, ambiguous responses, and 5xx failures stop as OutcomeUnknown. Only normalized allowlisted fields are retained. [Provider API semantics](https://developers.messagebird.com/api/sms-messaging/). External exactly-once SMS delivery cannot be guaranteed.

## Tests

Run rendering, lifecycle, and stubbed MessageBird HTTP contract checks without PostgreSQL or provider network access (the opt-in real smoke test is skipped):

```sh
dotnet test tests/Fintech.Notifications.UnitTests
```

To run the full suite, integration tests need a local PostgreSQL account with CREATE DATABASE permission, such as the development Compose account. They create and drop isolated databases.

```sh
export TEST_DATABASE_CONNECTION_STRING="$ConnectionStrings__Notifications"
dotnet test
```

The focused suite checks migration serialization and checksums, concurrent request deduplication, atomic notification/outbox rollback, and soft deletion with pending or started work. HTTP integration tests also check concurrent acceptance, conflicting requests, and replay after client/template changes. Dispatcher tests use independent connection pools to exercise two workers, initial/retry ownership, expired leases, stale writes, crash recovery, persistence failures, cancellation, and projection ordering. The real MessageBird adapter is also exercised through a stubbed HTTP handler and the dispatcher, including a 429 retry and sanitized persisted acceptance.

## Publish

Publish and run migrations separately from the API:

```sh
dotnet publish src/Fintech.Notifications.Migrations -c Release -o artifacts/migrations
dotnet artifacts/migrations/Fintech.Notifications.Migrations.dll
dotnet publish src/Fintech.Notifications.Api -c Release -o artifacts/api
dotnet artifacts/api/Fintech.Notifications.Api.dll --contentRoot artifacts/api --urls http://localhost:5000
```

The migration command needs the .NET runtime; only the API needs the ASP.NET Core runtime. Published API `appsettings.json` comes from the safe example. Supply connection strings and deployment secrets through environment variables. Stop the application with Ctrl+C.
