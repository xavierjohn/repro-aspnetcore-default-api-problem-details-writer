namespace PdWriterMismatch.Controllers;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

// Plain MVC controller — NO [ApiController] attribute.
// IApiBehaviorMetadata is NOT on endpoint metadata, but ControllerAttribute IS
// (MVC auto-attaches it). This is what trips DefaultApiProblemDetailsWriter.
[Route("plain")]
public sealed class PlainController : ControllerBase
{
    [HttpGet("problem")]
    public Task Problem([FromServices] IProblemDetailsService problemDetailsService)
        => Repro.WriteProblemAsync(HttpContext, problemDetailsService);
}

// Same controller — but WITH [ApiController].
// This adds IApiBehaviorMetadata to endpoint metadata, so the same writer
// proceeds and a body is actually written.
[ApiController]
[Route("apicontroller")]
public sealed class ApiControllerVersion : ControllerBase
{
    [HttpGet("problem")]
    public Task Problem([FromServices] IProblemDetailsService problemDetailsService)
        => Repro.WriteProblemAsync(HttpContext, problemDetailsService);
}

public static class Repro
{
    // All three endpoints push the same ValidationProblemDetails through
    // IProblemDetailsService so the writer chain is exercised identically.
    public static async Task WriteProblemAsync(HttpContext httpContext, IProblemDetailsService service)
    {
        httpContext.Response.StatusCode = StatusCodes.Status404NotFound;

        var pd = new ValidationProblemDetails(new Dictionary<string, string[]>
        {
            ["field"] = new[] { "is required" },
        })
        {
            Type = "https://example.com/probs/repro",
            Title = "Not found",
            Status = StatusCodes.Status404NotFound,
            Detail = "Reproduction payload.",
            Instance = httpContext.Request.Path,
        };

        // Custom extension — preserved by DefaultProblemDetailsWriter, lost when
        // DefaultApiProblemDetailsWriter handles the request (it also discards the
        // ValidationProblemDetails subtype, dropping `errors` entirely).
        pd.Extensions["customField"] = "demonstrates extension preservation";

        await service.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = pd,
        });
    }
}
