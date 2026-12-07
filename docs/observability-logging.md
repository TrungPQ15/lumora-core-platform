# Observability and logging

Log only meaningful events. Prefer warnings and errors for abnormal conditions;
use Information only for important lifecycle transitions. Debug and Trace are
for opt-in local diagnostics and must still exclude secrets and large payloads.

## Environment configuration

Development must remain verbose enough for local debugging. In
`src/Lumora.Language.Api/appsettings.Development.json`, keep `Logging:LogLevel:Default`
at `Information` and `Lumora` at `Debug`. Set `Microsoft.AspNetCore`,
`Microsoft.AspNetCore.Hosting`, `Microsoft.AspNetCore.Routing`,
`Microsoft.EntityFrameworkCore.Database.Command`, and
`Microsoft.EntityFrameworkCore.Infrastructure` to `Information`. These settings
allow existing application service, request pipeline, validation, authentication,
exception, and EF SQL command logs through the default logging providers.
SQL command logging does not require logging SQL parameter values.

Staging and Production retain `Warning` for the default, ASP.NET Core, and EF
SQL command categories. Do not lower these deployed-environment thresholds to
debug a local issue. The API registers Application Insights only outside
Development; local diagnostics use the default host logging providers.

EF detailed errors are enabled only in Development. Sensitive-data logging
defaults to disabled; `EfCore:EnableSensitiveDataLogging` is an explicit local
Development-only opt-in and is ignored outside Development. It can expose
parameter values, so do not enable it with real credentials or private user
data. Never enable sensitive-data logging in Staging or Production.

## Levels

| Level | Use |
| --- | --- |
| Error | Unhandled exceptions, provider/database failures, message-processing failures, and impossible states. |
| Warning | Expected but abnormal conditions, authorization/validation anomalies, provider fallback, and retryable failures. |
| Information | Important milestones only: provisioning, ingestion status changes, message publication, function completion, and deployment registration. |
| Debug/Trace | Detailed local diagnostics only, behind existing level controls. Never log secrets or large payloads. |

## Structured error context

Use structured message templates, never string interpolation. Error and provider,
function, queue, and database logs should include:

- `Operation` and `Component`
- `TraceId` or `CorrelationId` when available
- `ErrorType` and a short, safe `ErrorMessage`
- Safe relevant identifiers: `TenantId`/`ScopeId`, `UserId`/`ActorId`,
  `AgentId`, `IngestionJobId`, `KnowledgeFileId`, `ChatSessionId`,
  `ProviderAgentId`, `ProviderThreadId`, `QueueName`, and `MessageId`
- `DurationMs` for measured provider operations and other slow/long-running work

Pass the exception to the logger for actionable stack context, but keep the
message template's summary safe. Never copy exception/provider payloads into
custom fields. Exception middleware logs the request path (not its query),
method, status, error type, safe summary, and trace ID; it never reads or logs
the request body.

Example:

```csharp
logger.LogError(
    exception,
    "Operation {Operation} failed in {Component}. TraceId={TraceId}, AgentId={AgentId}, ErrorType={ErrorType}, ErrorMessage={ErrorMessage}",
    operation,
    component,
    traceId,
    agentId,
    exception.GetType().Name,
    "Agent provisioning failed.");
```

## Data and volume limits

- Never log API keys, tokens, passwords, connection strings, private URLs,
  SAS URLs, JWTs, authorization headers, raw file content, full chat content,
  or full request/response bodies.
- Do not log method entry/exit or each item in a loop. Use warning/error for an
  individual abnormal item; summarize large batches using counts and sizes.
- For streaming, never log individual tokens. For ingestion, log major stage
  transitions and aggregate file size/chunk count/duration only; never chunk
  content.
- Queue publication logs only operation, queue, available message/trace IDs,
  and a safe entity ID. Function processing logs start/status transition,
  completion, and failure; do not duplicate noisy trigger/processor receive logs.
- Foundry logs identify the operation/provider, safe deployment/provider IDs,
  measured duration, and outcome. Do not log endpoint URLs or raw provider
  request/response data.
- Ingestion summaries may include file name, content type, size, and chunk
  count when available and safe. Do not log file contents.

## Correlation

Use the existing ASP.NET trace identifier / `Activity` TraceId. No separate
correlation middleware or header system is currently implemented. Add an
`X-Correlation-ID` response contract only as a separately scoped change.
**TODO:** surface the existing trace ID in error responses if the product needs
end-to-end UI correlation. Until then, clients display a correlation/trace ID
only when the response already supplies one.
