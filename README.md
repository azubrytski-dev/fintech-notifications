# Credit SMS notifications

ASP.NET Core API that retrieves a customer by credit number, renders a Reminder, PaymentNotice (dunning), or Termination template, sends it through MessageBird, and stores the provider response and processing status.

## Run locally

Install the .NET 10 SDK selected by `global.json` (`brew install --cask dotnet-sdk@10` on macOS) and start a local PostgreSQL server.

Edit [`src/Fintech.Notifications.Api/appsettings.Development.json`](src/Fintech.Notifications.Api/appsettings.Development.json):

- Set `ConnectionStrings:Notifications` to your local PostgreSQL connection string.
- Set `Sms:ApiKey` to your free MessageBird Test API Key (`test_...`).
- Set `Sms:Originator` to your sender ID, for example `MessageBird`.

Development settings are in JSON. Test keys do not deliver real SMS or consume credits; no purchase is required.

Create the `notifications_simple` database using your PostgreSQL user (adjust the user to match your settings):

```sh
createdb -U postgres notifications_simple
dotnet run --project src/Fintech.Notifications.Api
```

The launch profile selects Development and `http://localhost:5000`. On startup, EF Core applies migrations and seeds fictional customers `CR-001` and `CR-002` and the three SMS templates. Repeated startup preserves existing records. Swagger is available at `http://localhost:5000/swagger`.

## View the database in DataGrip

Create a **PostgreSQL** data source with host `127.0.0.1`, port `5432`, database `notifications_simple`, and user `postgres`. Use the database password from `ConnectionStrings:Notifications` in `appsettings.Development.json`.

Download the driver if prompted, click **Test Connection**, then **OK**. Select the `public` schema and expand **Tables**. Double-click `Customers`, `SmsTemplates`, or `SmsMessages` to view their rows. `SmsMessages` stays empty until you submit an SMS.

## API

```sh
curl --fail-with-body -i http://localhost:5000/api/sms \
  -H 'Content-Type: application/json' \
  -d '{"creditNumber":"CR-001","templateType":"Reminder"}'

curl --fail-with-body http://localhost:5000/api/sms/SMS_ID
curl --fail-with-body http://localhost:5000/api/customers/CR-001/sms
```

Replace `SMS_ID` with the returned UUID. Template types are `Reminder`, `PaymentNotice`, and `Termination`. POST returns 201 with the stored result and its Location; inspect `status` for the provider outcome. GET returns a stored result or the customer's history. Invalid requests return 400, missing customers/templates return 404, and template rendering failures return 422.

Supported placeholders are `{CreditNumber}`, `{Name}`, `{Amount}`, and `{DueDate}`. Amounts use two decimal places and dates use `yyyy-MM-dd`. Unsupported or unresolved placeholders are rejected before sending.

## Tests

```sh
dotnet test
```

Tests use SQLite in memory and stub HTTP responses. After package restore, they need no database server, API key, SMS credits, or external network access. A real MessageBird check is optional: configure a private free Test API Key and submit the example request. Automated tests do not demonstrate real API acceptance or handset delivery.

## Design and limitations

One API project and one test project. Controllers handle HTTP, `SmsService` orchestrates EF Core and the typed `MessageBirdClient`, and `TemplateRenderer` performs substitution. The database has `Customers`, `SmsTemplates`, and `SmsMessages`, plus EF's migration history. Recipient and rendered body are saved as historical snapshots.

Processing completes within the HTTP request using asynchronous I/O. It saves `Pending`, calls MessageBird without an open database transaction, then saves `Accepted`, `Failed`, or `Unknown` with the provider response. `Accepted` means API acceptance, not delivery. Timeouts and ambiguous network outcomes are `Unknown` and are never automatically retried.

There is no background processing, guaranteed delivery, idempotency, recovery, or reconciliation. Repeating a POST can send a duplicate SMS. A crash or final database-write failure can leave a record `Pending` even after provider acceptance; investigate it before resubmitting. The API is intended for local use and has no authentication. Stored responses may contain customer data; logs exclude credentials, phone numbers, financial information, and message bodies.
