# extractor

Scaffolds a run-to-completion .NET extractor integration: one run sweeps a
local inbound folder binding once, runs each swept file through the Intropy
extractor pipeline (`Intropy.Framework.Blocks.Extractor`), publishes the
result as a CloudEvent to a pub/sub topic, deletes the source file, and
exits. Scheduling lives outside the block — activation cadence is deployment
configuration (a Kubernetes CronJob in production); locally the system host
runs the block once at startup. The extractor publishes the system's message:
scaffold the consuming loader with the same message value (`publishes` here,
`subscribes` there).

The rendered project is a one-shot console job (same shape as `transactional`)
with a Taskfile (`task build`, `task test`, `task coverage` — the
component-level loop), two test projects, a Dockerfile on the chiseled
runtime, and an `AGENTS.md` describing the component to coding agents. The
component is hosted by the framework's `JobRunner` (in
`Intropy.Framework.Hosting`) — sidecar lifecycle, tracing, and the 0/1/2
exit-code contract — running the framework's extractor job
(`AddExtractor` with sources and routes: list each source port, run each
file through its port's pipeline, delete on success), which the integration
suite builds from the real DI graph. The sender is a
DI-registered `SendStep<Context>` (a `DaprTopicPublisher` in production),
swapped in tests like any other external.

Tests split into `<name>.Test.Unit` (pipeline step contracts, pure xUnit) and
`<name>.Test.Integration` (sweep, publish-wiring, composition) built on the
`Intropy.Framework.Testing` fakes: `InMemoryFileAdapter` at the keyed
source-adapter seam, `FakeTopic` swapped in via `RemoveAll<SendStep<Context>>()`
+ `AddSingleton<SendStep<Context>>(topic)` exactly like the other externals,
the two platform-service clients swapped the same way, and
`PublishedMessageCapture` for the single NSubstitute `DaprClient` seam (the
test re-registers the production `DaprTopicPublisher` against the substituted
client). The pipeline is always built exactly as production composition does —
for the source port, in a DI scope, configured by `Composition.ConfigurePipeline` — with
every edge resolved from DI. No sidecar, no Testcontainers.

Components do not run standalone: the extractor runs via its system host,
which runs it once at startup and provides every Dapr component (source
binding, pub/sub, platform services — including the Intropy Idempotency
Service and Business Incident Service the pipeline wires in).

The template declares a `spec.dependencies` entry on `shared-contracts`: the
render also scaffolds a sibling `Contracts` class library holding the published
payload type derived from the message name (plus `OrderLine`)
— unless that sibling already exists (scaffolded by an earlier component), in
which case it is left untouched. The extractor's csproj references it as
`../../Contracts/Contracts.csproj`; only the inbound file shape
(`Source<Contract>`) stays local to the component. The name is plain
`Contracts` because the project is scoped by the system directory it lives in.
The derived payload type is threaded through to `shared-contracts`, which
renames its canonical record to match.

## Container image

The Dockerfile builds with the system folder as its context
(`docker build -f <app-id>/Dockerfile .`), so it copies the `Contracts`
sibling and any `Directory.Build.props` the system keeps next to its
components. `Dockerfile.dockerignore` limits the context to those files and
the components' `src/` folders. The component folder defaults to the app id;
pass `--build-arg COMPONENT=<folder>` when it differs.

## SQL source

With `source=sql` the port is external: the component reads it through
`Intropy.Framework.Adapters.Sql` (`AddSqlSource`, a `PolledSourcePort`), with
no Dapr binding and no folder. The scaffold record carries
`portKind: external`, so `intropy sys create` declares the port with
`PortRef.DefineExternal` and the topology mints the cursor store the watermark
is kept in (`<app-id>-cursors`), which the host passes as
`Ports__<port>__CursorStore`. `src/appsettings.Development.json` reads a
SQLite file and names that store, so the composition and integration tests run
without a host or a database server. The source always renders empty step bodies
(`empty` applies to the file source only); its sample is the query, `SELECT … FROM ChangeLog
WHERE ChangeId > @watermark`.

## Parameters

| Name           | Required | Description                                                                                          |
| -------------- | -------- | ---------------------------------------------------------------------------------------------------- |
| `name`         | yes      | PascalCase project/namespace/assembly name (dots allowed, e.g. `Int1055.OrderExtractor`).            |
| `organization` | yes      | PascalCase organization name; telemetry ServiceNamespace and incident source URN.                     |
| `publishes`   | yes      | The message this extractor publishes. The topic, CloudEvents `type`, and payload type derive from this value. |
| `source`       | no       | What the extractor reads: `file` (default) sweeps a folder through a Dapr binding; `sql` queries a database for the rows after a watermark (`src/Sql/Query.sql`, external port, always empty step bodies). See [SQL source](#sql-source). |
| `idempotency`  | no       | Check each read against the Idempotency Service and cancel duplicates (default `true`). `false` renders no check, client, config key, package or test fake; a redelivered read is published again. See `examples/no-idempotency.yaml`. |
| `idempotencyAppId` | no  | Dapr app-id of the Idempotency Service (default `idempotency-service.services`). Rendered into `src/appsettings.json`, read via `IConfiguration` in Composition. Ignored when `idempotency` is `false`. |
| `businessIncidentsAppId` | no | Dapr app-id of the Business Incident Service (default `business-incident-service.services`). Same wiring as `idempotencyAppId`. |
| `eventSource`  | no       | CloudEvent `source` for published events. Unset, derives as `urn:<organization>:<app-id>`; set it to preserve an existing event identity during a migration. |
| `empty`        | no       | Strip sample step bodies for a migration agent to fill in (wiring stays; extractor lambdas throw).    |

## Render

```bash
intropy int create extractor -o /tmp/extractor-out \
  -f extractor/examples/minimal.yaml --template-version main --no-input
```

See `examples/empty.yaml` for the empty-bodies fixture and
`examples/migration.yaml` for preserving an existing CloudEvent identity and
platform-service app-ids.
