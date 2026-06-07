# Repro: `DefaultApiProblemDetailsWriter` silently drops bodies for controllers without `[ApiController]`

Two bugs in `Microsoft.AspNetCore.Mvc.Infrastructure.DefaultApiProblemDetailsWriter`,
reproduced in **~50 lines of code** with no dependencies beyond `Microsoft.AspNetCore`.

## TL;DR

`DefaultApiProblemDetailsWriter` uses a **different metadata check in `CanWrite` than in `WriteAsync`**:

```csharp
public bool CanWrite(ProblemDetailsContext context)
{
    var controllerAttribute = ... GetMetadata<ControllerAttribute>();
    return controllerAttribute != null;          // ← uses ControllerAttribute (auto-attached to every controller)
}

public ValueTask WriteAsync(ProblemDetailsContext context)
{
    var apiControllerAttribute = ... GetMetadata<IApiBehaviorMetadata>();
    if (apiControllerAttribute is null || _apiBehaviorOptions.SuppressMapClientErrors)
    {
        return ValueTask.CompletedTask;          // ← uses IApiBehaviorMetadata (only supplied by [ApiController])
    }
    ...
}
```

[`ProblemDetailsService.WriteAsync`](https://github.com/dotnet/aspnetcore/blob/main/src/Http/Http.Extensions/src/ProblemDetailsService.cs)
picks the first writer whose `CanWrite` returns true and never tries another. So
this writer **claims every controller endpoint** then **silently drops the body** for
controllers that happen to lack endpoint-level `IApiBehaviorMetadata` — no exception,
no log, no way for the next-registered writer (`DefaultProblemDetailsWriter`) to take
over.

A secondary bug surfaces even on the "happy" path: `WriteAsync` rebuilds the response
via `_problemDetailsFactory.CreateProblemDetails(...)`, which creates a fresh
`ProblemDetails` (not a `ValidationProblemDetails`) and only copies `Extensions`.
Anything carried in the `ValidationProblemDetails.Errors` structural member is
**silently discarded**.

## Run

```
dotnet run
```

Probes:

```
curl -s http://localhost:5000/_diag/writers
curl -s -i http://localhost:5000/plain/problem            # bug 1: empty body
curl -s -i http://localhost:5000/apicontroller/problem    # bug 2: errors discarded
curl -s -i http://localhost:5000/minimal/problem          # control: works correctly
```

## Observed

`/_diag/writers` shows the chain in resolution order:

```
0: Microsoft.AspNetCore.Mvc.Infrastructure.DefaultApiProblemDetailsWriter
1: Microsoft.AspNetCore.Http.DefaultProblemDetailsWriter
```

| Endpoint | Handler chosen | Body | `errors` | `customField` |
| --- | --- | :-: | :-: | :-: |
| `/minimal/problem` (Minimal API — control) | `DefaultProblemDetailsWriter` | ✅ | ✅ | ✅ |
| `/plain/problem` (controller, no `[ApiController]`) | `DefaultApiProblemDetailsWriter` | ❌ empty | ❌ | ❌ |
| `/apicontroller/problem` (controller, with `[ApiController]`) | `DefaultApiProblemDetailsWriter` | ✅ | ❌ lost | ✅ |

Identical `ValidationProblemDetails` payload pushed through `IProblemDetailsService`
from each endpoint.

## Why this matters

Real-world surface: I hit this in a production-style service (`xavierjohn/BuberDinner`)
where the project used `<AssemblyAttribute Include="Microsoft.AspNetCore.Mvc.ApiController" />`
to apply `[ApiController]` across all controllers in one place. The MSBuild item emits
`[assembly: ApiController]`, which **enables the `[ApiController]` behavior conventions
but does not propagate `IApiBehaviorMetadata` to endpoint metadata**. So every
controller is in the "claims and silently drops" zone of this writer.

The shape of this bug is also the exact same anti-pattern as Asp.Versioning's
[`Rfc7231ProblemDetailsWriter`](https://github.com/dotnet/aspnet-api-versioning/blob/release/8.1/src/AspNetCore/WebApi/src/Asp.Versioning.Http/Rfc7231ProblemDetailsWriter.cs)
which we found and filed at
[dotnet/aspnet-api-versioning#1191](https://github.com/dotnet/aspnet-api-versioning/issues/1191)
(closed as fixed) — `CanWrite` permissive, `WriteAsync` conditional, no fallback path.

## Suggested fix

The minimal fix that resolves bug #1 with no behaviour change for users who already
have `[ApiController]`:

```diff
 public bool CanWrite(ProblemDetailsContext context)
 {
-    var controllerAttribute = context.AdditionalMetadata?.GetMetadata<ControllerAttribute>() ??
-        context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<ControllerAttribute>();
-    return controllerAttribute != null;
+    var apiControllerAttribute = context.AdditionalMetadata?.GetMetadata<IApiBehaviorMetadata>() ??
+        context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<IApiBehaviorMetadata>();
+    return apiControllerAttribute != null && !_apiBehaviorOptions.SuppressMapClientErrors;
 }
```

Once `CanWrite` is honest about when the writer will actually produce output,
`DefaultProblemDetailsWriter` correctly handles every other controller path.

For bug #2 (`ValidationProblemDetails` shape loss), `WriteAsync` should either
preserve the subtype or copy `Errors` alongside `Extensions`.

## Environment

* SDK: .NET 10.0.300
* ASP.NET Core: 10.0.8
* OS: Windows 11 (also reproduces on Linux)
* No third-party packages; everything reproduces against the in-box
  `Microsoft.AspNetCore.App` shared framework.
