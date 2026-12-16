# order-events-aws

[![CI](https://github.com/Gribok4E/order-events-aws/actions/workflows/ci.yml/badge.svg)](https://github.com/Gribok4E/order-events-aws/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

A small event-driven order flow on AWS with .NET 10. An HTTP API saves an order, an outbox publishes an `OrderPlaced` event, and a Lambda function handles the event exactly once in effect. Everything runs on your machine with [LocalStack](https://github.com/localstack/localstack); you need no AWS account.

- **API:** ASP.NET Core minimal API. The order and its outbox record are written in one DynamoDB transaction.
- **Messaging:** SNS topic, fanned out to an SQS queue with a dead-letter queue.
- **Worker:** AWS Lambda function in C# with an SQS trigger, partial batch responses and an idempotent handler.
- **Infrastructure:** Terraform for DynamoDB, SNS, SQS, Lambda and IAM with least privilege.
- **Tracing:** JSON logs with one correlation id from the HTTP request to the worker.

## How it works

```mermaid
flowchart LR
    C[Client] -->|POST /orders| A[Orders.Api]
    A -->|1. order + outbox record, one transaction| D[(DynamoDB)]
    A -->|2. outbox publisher| T[SNS topic]
    T --> Q[SQS queue]
    Q -->|3. batch| W[Orders.Worker Lambda]
    W -->|4. processed marker + status, one transaction| D
    Q -.->|after too many failed deliveries| L[SQS dead-letter queue]
```

1. `POST /orders` writes the order (`Pending`) and an outbox record in one transaction. Both are saved, or none.
2. A background service in the API reads the outbox, publishes each event to SNS and then deletes the record.
3. SNS delivers the event to SQS. Lambda reads the queue in batches and calls the worker.
4. The worker writes a processed-event marker and sets the order to `Confirmed` in one transaction. A second delivery of the same event changes nothing.

A message that fails on every delivery moves to the dead-letter queue: after 3 deliveries on LocalStack, after 5 by default on AWS.

## Quick start

You need Docker.

```bash
git clone https://github.com/Gribok4E/order-events-aws.git
cd order-events-aws
docker compose up --build --wait
```

This starts LocalStack, applies the Terraform code to it and starts the API on <http://localhost:8081>. The first start takes a few minutes: it downloads the images and the Terraform AWS provider.

Place an order:

```bash
curl -si http://localhost:8081/orders \
  -H 'Content-Type: application/json' \
  -H 'X-Correlation-Id: demo-123' \
  -d '{"customerId":"c-1","items":[{"sku":"A-1","quantity":2,"unitPrice":9.99}]}'
```

```
HTTP/1.1 201 Created
Content-Type: application/json; charset=utf-8
Location: /orders/01a28003-b352-7a26-9af9-8ba69e1ec062
X-Correlation-Id: demo-123

{"id":"01a28003-b352-7a26-9af9-8ba69e1ec062","customerId":"c-1","items":[{"sku":"A-1","quantity":2,"unitPrice":9.99}],"total":19.98,"status":"Pending","createdAt":"2026-12-16T18:00:55.8901148+00:00","confirmedAt":null}
```

The response also has the `Date`, `Server` and `Transfer-Encoding` headers.

Read it again with the id from the response. After a few seconds the status is `Confirmed` and `confirmedAt` is set. The first order takes longer (about 15 seconds), because LocalStack downloads the Lambda runtime image.

```bash
curl -s http://localhost:8081/orders/01a28003-b352-7a26-9af9-8ba69e1ec062
```

See the same correlation id in the worker log. The output also has the `START`, `END` and `REPORT` lines of the Lambda runtime.

```bash
docker compose exec localstack awslocal logs filter-log-events --log-group-name /aws/lambda/order-events-worker --query 'events[].message' --output text
```

```
{"timestamp":"2026-12-16T18:01:09.389Z","level":"Information","requestId":"47369a67-9c5e-47d9-9d45-f688b923ad08","traceId":"Root=1-6b22d1e5-58b9882742a8b492e1856f0e;Parent=069c0459236ef792;Sampled=1","message":"Confirmed order 01a28003-b352-7a26-9af9-8ba69e1ec062 for event 01a28003-b352-772d-8366-74908397d426. demo-123 b8cddf9b-65a5-4253-9510-1dcfe7ee9671","OrderId":"01a28003-b352-7a26-9af9-8ba69e1ec062","EventId":"01a28003-b352-772d-8366-74908397d426","CorrelationId":"demo-123","MessageId":"b8cddf9b-65a5-4253-9510-1dcfe7ee9671"}
```

Send a poison message straight to the queue:

```bash
docker compose exec localstack awslocal sqs send-message --queue-url http://sqs.eu-central-1.localhost.localstack.cloud:4566/000000000000/order-events-worker --message-body 'not an event'
```

After about one minute (three deliveries, 15 seconds apart) it is in the dead-letter queue:

```bash
docker compose exec localstack awslocal sqs receive-message --queue-url http://sqs.eu-central-1.localhost.localstack.cloud:4566/000000000000/order-events-worker-dlq
```

Stop and delete all data:

```bash
docker compose down --volumes
```

LocalStack keeps its data in memory. If the LocalStack container restarts, run `docker compose up --wait` again; it applies the Terraform code again. Do not place orders until the command has finished: an order placed while Terraform is still creating the queue subscription is saved, but its event is lost and the order stays `Pending`.

## API

| Method | Path | What it does |
|---|---|---|
| `POST` | `/orders` | Place an order. Returns `201` with the order and a `Location` header |
| `GET` | `/orders/{id}` | Get one order |
| `GET` | `/health/live` | The process is up |
| `GET` | `/health/ready` | The DynamoDB table is reachable |
| `GET` | `/openapi/v1.json` | OpenAPI document |

Limits:

| Field | Limit |
|---|---|
| `customerId` | 1 to 64 characters: letters, digits, `_` and `-` |
| `items` | 1 to 50 items |
| `items[].sku` | 1 to 64 characters: letters, digits, `_` and `-` |
| `items[].quantity` | 1 to 1000 |
| `items[].unitPrice` | 0.01 to 1000000, at most 2 decimal places |
| Request body | 64 KB |
| `X-Correlation-Id` header | Optional. 1 to 64 characters: letters, digits, `.`, `_` and `-`. Any other value is replaced with a new id |

Every response of the API has the `X-Correlation-Id` header. Only a request that is not valid HTTP gets an empty `400` from the web server without it. Money values in a response always have two decimal places, for example `10.50`.

Errors use a problem details body:

| Status | When |
|---|---|
| `400` | Invalid input. When a field breaks a limit, the body names the field. For malformed JSON or a value of the wrong type (for example a number sent as a string) the body has no details |
| `404` | The order does not exist, or the id is not a GUID |
| `405` | The method is not supported for this path |
| `413` | The request body is larger than 64 KB |
| `415` | The body is not `application/json` |
| `503` | DynamoDB is not reachable. The body has a fixed text; the details are in the log |

Example of a `400` body:

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1",
  "title": "One or more validation errors occurred.",
  "status": 400,
  "errors": {
    "CustomerId": ["The field CustomerId must match the regular expression '^[A-Za-z0-9_-]+$'."],
    "Items[0].Quantity": ["The field Quantity must be between 1 and 1000."]
  },
  "traceId": "00-5b36c3a7980b2996e4b99d9fe012d639-f7deb6cbb4d15d77-00"
}
```

## Configuration

API settings can be set in `appsettings.json` or as environment variables (`Section__Key`).

| Setting | Default | Meaning |
|---|---|---|
| `Orders:TableName` | none, required | DynamoDB table |
| `Orders:TopicArn` | none, required | SNS topic for order events |
| `Outbox:PollInterval` | `00:00:01` | Pause between two outbox runs. 100 ms to 1 minute |
| `Outbox:BatchSize` | `25` | Outbox records read in one run. 1 to 100 |
| `AWS_REGION` | none, required | AWS region, read by the AWS SDK |
| `AWS_ENDPOINT_URL` | none | Address of LocalStack. Do not set it for real AWS |
| `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY` | none | Any value for LocalStack. On real AWS use a role, not keys |

The API does not start when an `Orders` or `Outbox` setting is missing or out of range. The error in the log says which one, and the process exits with code 1.

The worker reads one environment variable, `ORDERS_TABLE_NAME`. Terraform sets it.

Terraform variables (`infra/variables.tf`):

| Variable | Default | Meaning |
|---|---|---|
| `name` | `order-events` | Prefix for the name of every resource |
| `region` | `eu-central-1` | AWS region |
| `localstack_endpoint` | `null` | LocalStack address. `null` means real AWS |
| `worker_publish_dir` | `../artifacts/worker` | Output folder of `dotnet publish` for the worker |
| `lambda_architecture` | `arm64` | `arm64` or `x86_64` |
| `lambda_timeout_seconds` | `10` | Timeout of one worker invocation |
| `lambda_memory_mb` | `512` | Memory of the worker |
| `batch_size` | `10` | Largest number of messages in one invocation |
| `queue_visibility_timeout_seconds` | `60` (`15` on LocalStack) | Time before a failed message is delivered again |
| `max_receive_count` | `5` (`3` on LocalStack) | Deliveries before a message moves to the dead-letter queue |
| `log_retention_days` | `14` | Days the worker logs are kept |
| `deletion_protection` | `true` (`false` on LocalStack) | Protect the table from deletion |

## Development

You need the .NET 10 SDK and Docker.

Start LocalStack and apply the infrastructure, without the API container. The command returns when Terraform has finished.

```bash
docker compose run --rm --build infra
```

Run the API. The `http` launch profile points the AWS SDK to LocalStack.

```bash
dotnet run --project src/Orders.Api
```

The API listens on <http://localhost:8081>.

### Tests

```bash
dotnet test --project tests/Orders.UnitTests
```

```bash
dotnet test --project tests/Orders.IntegrationTests
```

The integration tests start LocalStack in Docker (Testcontainers). Each test creates its own table, topic, queue and dead-letter queue, runs the real API against them and calls the worker function for the messages in the queue. They cover the happy path, an event delivered twice, a poison message that lands in the dead-letter queue, an event that waits in the outbox while the topic is missing, and the error responses of the API.

In these tests a small pump takes the place of the Lambda SQS trigger: it reads a batch, calls the function and deletes the messages the function did not report as failed. The real trigger is tested by the smoke job in CI, on the Docker Compose stack.

### Terraform

```bash
terraform -chdir=infra fmt -check
```

```bash
terraform -chdir=infra init -backend=false
```

```bash
terraform -chdir=infra validate
```

If Terraform is not installed, the same commands work in the Terraform image, for example `docker run --rm -v "$PWD/infra":/infra -w /infra hashicorp/terraform:1.17.3 validate`.

## CI/CD

- **CI** (`.github/workflows/ci.yml`) runs on each push to `main` and on each pull request. Three jobs: format check, build with warnings as errors, unit and integration tests; `terraform fmt -check` and `terraform validate`; a smoke test that starts the Docker Compose stack, places an order and waits until the Lambda function confirms it.
- **Release** (`.github/workflows/release.yml`) runs on a version tag. It runs the tests, pushes a `linux/amd64` and `linux/arm64` image of the API to `ghcr.io/gribok4e/order-events-aws` and creates a GitHub release with the worker package (`orders-worker.zip`).
- **Dependabot** opens weekly pull requests for NuGet packages, GitHub Actions, the Dockerfile images and the Terraform providers. The LocalStack image in Docker Compose is pinned on purpose (see Known limits).

Make a release:

```bash
git tag v1.0.0 && git push origin v1.0.0
```

## Project layout

```
src/Orders.Core      event contract, table keys, message attribute names
src/Orders.Api
  Orders/            endpoints, order service, DynamoDB order store
  Outbox/            outbox store, SNS publisher, background publisher
  Infrastructure/    correlation id, error handling, health checks, settings
src/Orders.Worker    Lambda function, batch handler, idempotent DynamoDB store
infra/               Terraform: DynamoDB, SNS, SQS, Lambda, IAM
tests/Orders.UnitTests         order service, validation, outbox publisher, correlation id, worker handler
tests/Orders.IntegrationTests  the whole flow and the HTTP API on LocalStack
```

## Design notes

### Outbox

- **Problem.** Saving an order and publishing an event are two calls. If the process stops between them, the order exists but nobody hears about it.
- **Solution.** The API writes the order and an outbox record in one DynamoDB transaction (`TransactWriteItems`). A background service publishes outbox records to SNS and deletes each one after SNS accepted it.
- **Guarantee.** At least once. A crash between publish and delete publishes the event again. Two API instances can also publish the same record. The worker is idempotent, so this is safe.
- **Order.** The publisher stops a run at the first record that fails, so a later event of the same run never overtakes it. SNS and SQS standard queues do not keep the order, so the worker must not depend on it.
- **Table design.** All outbox records share one partition key (`OUTBOX`) and the sort key is the event id. The id is a version 7 GUID, which starts with the creation time in milliseconds, so one query returns older records first. The order of two records of the same millisecond is random.
- **Delay.** An event waits for the next run, at most `Outbox:PollInterval`.
- **Health.** `/health/ready` does not check SNS. When SNS is down the API still accepts orders, and the outbox publishes them later.

### Idempotency

- Every event has an `eventId`. It is created with the order and never changes, however many times the event is published or delivered.
- The worker writes a marker item `PROCESSED#<eventId>` with the condition "does not exist", in the same transaction as the status update. When the marker exists, DynamoDB cancels the transaction and the worker skips the message.
- The marker and the business change are one transaction. There is no moment where the marker is saved and the order is not, or the other way round.
- The status changes only from `Pending`. An event for an order that is already confirmed is skipped too, also after its marker expired.
- Markers expire after 7 days (DynamoDB TTL on `expiresAt`). This is longer than the 4 days the queue keeps a message.
- The SQS message id is not used as the key. A republished event has a new message id but the same `eventId`.

### Dead-letter queue and partial batch failures

- The worker returns the ids of the failed messages (`ReportBatchItemFailures`). Lambda deletes the other messages of the batch; only the failed ones are delivered again. One bad message does not repeat a whole batch.
- A message that is not a valid event, or that names an order that does not exist, can never succeed. It fails on every delivery and moves to the dead-letter queue after `max_receive_count` deliveries.
- A temporary failure (DynamoDB throttling, a timeout) takes the same path and usually succeeds on a later delivery.
- The dead-letter queue keeps messages for 14 days and accepts redrive only from the worker queue.
- The subscription has a filter policy on the `eventType` attribute, so only `OrderPlaced` events reach this queue. The worker checks the attribute again.
- When the Lambda time runs out in the middle of a batch, the worker reports the messages it did not finish. The finished ones are not delivered again.
- A failed AWS call is one log line without a stack trace: a warning when a retry can help (timeout, throttling, server error), an error when it needs a fix (missing permission, missing table). A bug is an error with the stack trace.

### Correlation id

- The API takes the id from the `X-Correlation-Id` header or creates one. It returns the id in the response, saves it with the order and the outbox record, and sends it as an SNS message attribute.
- The subscription uses raw message delivery, so SQS receives the event body and the attributes unchanged.
- The worker reads the attribute and adds it to every log line of that message. When the attribute is missing, it uses the SQS message id.
- A header value with other characters is not used. A client cannot write free text into the logs.

### What changes for real AWS

The Terraform code is applied only to LocalStack in this repository. It passes `terraform validate`, but it was never applied to a real account.

- **Provider.** Leave `localstack_endpoint` unset. The provider then uses the normal AWS endpoints and the standard credential chain. Do not use `localstack.tfvars`.
- **State.** Add a remote backend (for example S3 with locking). The local state file is fine only for LocalStack.
- **Worker package.** Run `dotnet publish src/Orders.Worker -c Release -o artifacts/worker` before `terraform plan`. Terraform zips this folder.
- **API hosting.** Terraform creates the IAM policy for the API (`api_policy_arn`) but not the compute for it. Run the image on ECS, App Runner or similar, attach the policy to the task role, set `Orders__TableName`, `Orders__TopicArn` and `AWS_REGION`, and do not set `AWS_ENDPOINT_URL` or access keys.
- **Timeouts.** The queue visibility timeout is 60 seconds, six times the Lambda timeout, as AWS recommends. On LocalStack it is 15 seconds to make the dead-letter demo fast.
- **Safety.** Table deletion protection is on. Point-in-time recovery, SQS encryption and SNS encryption (`alias/aws/sns`) are on in both setups; LocalStack accepts these settings but does not enforce them.
- **IAM.** LocalStack does not enforce IAM policies in this setup. The least-privilege policies are checked only by review, not by a test.

### Known limits

- **LocalStack version.** The stack uses `localstack/localstack:4.14.0`. It is the last version that starts without a LocalStack account. Newer images need an auth token, so Dependabot ignores this image.
- **LocalStack needs the Docker socket.** It starts the Lambda function in its own container. The socket gives a container control over Docker on the host, so use this stack only on a development machine.
- **One outbox partition.** All outbox records share one partition key. DynamoDB limits one partition to about 1000 writes each second. For more, split the key into several shards, or replace the poller with DynamoDB Streams.
- **A blocked outbox record blocks the records behind it.** There is no dead-letter path for the outbox. The publisher logs the event id of the failed record on each run.
- **An event published while the topic has no subscription is lost.** SNS does not keep it. On LocalStack this can happen while Terraform is still applying; on AWS the infrastructure exists before the API starts.
- **`POST /orders` is not idempotent.** A client that repeats a request creates a second order. An `Idempotency-Key` header would solve it.
- **Not included:** authentication, alarms (for example on the dead-letter queue size), dashboards, and hosting for the API on AWS.

## License

[MIT](LICENSE)
