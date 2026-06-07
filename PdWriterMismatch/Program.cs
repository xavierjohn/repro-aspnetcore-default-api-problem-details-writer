// Minimal repro: DefaultApiProblemDetailsWriter has a CanWrite / WriteAsync
// metadata-check mismatch that causes empty response bodies for controllers
// that don't have [ApiController] directly on the class.
//
// Source: https://github.com/dotnet/aspnetcore/blob/main/src/Mvc/Mvc.Core/src/Infrastructure/DefaultApiProblemDetailsWriter.cs
//
//   CanWrite  -> returns true if the endpoint has ControllerAttribute
//                (which MVC auto-applies to every controller).
//   WriteAsync -> returns ValueTask.CompletedTask without writing a byte
//                if the endpoint does NOT have IApiBehaviorMetadata
//                (which only [ApiController] supplies as endpoint metadata).
//
// Because IProblemDetailsService.WriteAsync picks the first writer whose
// CanWrite returns true and never tries another, this writer "claims" every
// controller endpoint and then silently drops the body for controllers that
// happen to lack endpoint-level IApiBehaviorMetadata. The body is gone with
// no exception, no log line, and no way for the user-registered next writer
// (DefaultProblemDetailsWriter) to take over.
//
// To run:
//   dotnet run
//
// Probes (see expected/actual below):
//   curl -s -i http://localhost:5000/_diag/writers
//   curl -s -i http://localhost:5000/plain/problem
//   curl -s -i http://localhost:5000/apicontroller/problem
//
// Expected for /plain/problem (404 with a ProblemDetails body):
//   HTTP/1.1 404 Not Found
//   Content-Type: application/problem+json
//   {"type":"...","title":"Not found","status":404, ... ,"errors":{"field":["is required"]}}
//
// Actual for /plain/problem on .NET 10.0.x:
//   HTTP/1.1 404 Not Found
//   Content-Length: 0
//
// /apicontroller/problem (identical controller, only difference is [ApiController]
// on the class) returns the body correctly.

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddProblemDetails();

var app = builder.Build();

// Diagnostic endpoint: lists IProblemDetailsWriter implementations
// in the order IProblemDetailsService will consult them.
app.MapGet("/_diag/writers", (HttpContext ctx) =>
{
    var writers = ctx.RequestServices
        .GetServices<IProblemDetailsWriter>()
        .Select((w, i) => $"{i}: {w.GetType().FullName}")
        .ToArray();
    return Results.Text(string.Join("\n", writers), "text/plain");
});

app.MapControllers();

// Control: same payload, but via a Minimal API endpoint (no ControllerAttribute).
// DefaultApiProblemDetailsWriter.CanWrite returns false here, so the request
// falls through to DefaultProblemDetailsWriter — which serializes the actual
// ValidationProblemDetails object, preserving both `errors` and extensions.
app.MapGet("/minimal/problem", (HttpContext ctx, IProblemDetailsService service)
    => PdWriterMismatch.Controllers.Repro.WriteProblemAsync(ctx, service));

app.Run();
