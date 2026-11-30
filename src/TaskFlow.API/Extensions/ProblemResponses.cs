using Microsoft.AspNetCore.Mvc;

namespace TaskFlow.API.Extensions;

/// <summary>
/// Builds RFC 7807 problem responses with a consistent shape: status, title, detail, a machine-readable
/// <c>code</c> and the request's <c>traceId</c>.
/// </summary>
public static class ProblemResponses
{
    private static readonly Dictionary<int, (string Type, string Title)> Known = new()
    {
        [StatusCodes.Status400BadRequest] = ("https://datatracker.ietf.org/doc/html/rfc9110#section-15.5.1", "Bad Request"),
        [StatusCodes.Status401Unauthorized] = ("https://datatracker.ietf.org/doc/html/rfc9110#section-15.5.2", "Unauthorized"),
        [StatusCodes.Status403Forbidden] = ("https://datatracker.ietf.org/doc/html/rfc9110#section-15.5.4", "Forbidden"),
        [StatusCodes.Status404NotFound] = ("https://datatracker.ietf.org/doc/html/rfc9110#section-15.5.5", "Not Found"),
        [StatusCodes.Status409Conflict] = ("https://datatracker.ietf.org/doc/html/rfc9110#section-15.5.10", "Conflict"),
        [StatusCodes.Status422UnprocessableEntity] = ("https://datatracker.ietf.org/doc/html/rfc9110#section-15.5.21", "Unprocessable Content"),
        [StatusCodes.Status429TooManyRequests] = ("https://datatracker.ietf.org/doc/html/rfc6585#section-4", "Too Many Requests"),
        [StatusCodes.Status500InternalServerError] = ("https://datatracker.ietf.org/doc/html/rfc9110#section-15.6.1", "Internal Server Error"),
        [StatusCodes.Status503ServiceUnavailable] = ("https://datatracker.ietf.org/doc/html/rfc9110#section-15.6.4", "Service Unavailable")
    };

    public static ProblemDetails Create(HttpContext context, int status, string? detail, string code, string? title = null)
    {
        var (type, defaultTitle) = Known.TryGetValue(status, out var known) ? known : ("about:blank", "Error");
        var problem = new ProblemDetails
        {
            Status = status,
            Type = type,
            Title = title ?? defaultTitle,
            Detail = detail,
            Instance = context.Request.Path
        };

        Decorate(problem, context, code);
        return problem;
    }

    public static ValidationProblemDetails CreateValidation(HttpContext context, IDictionary<string, string[]> errors)
    {
        var problem = new ValidationProblemDetails(errors)
        {
            Status = StatusCodes.Status400BadRequest,
            Type = Known[StatusCodes.Status400BadRequest].Type,
            Title = "One or more validation errors occurred.",
            Instance = context.Request.Path
        };

        Decorate(problem, context, "validation_failed");
        return problem;
    }

    public static Task WriteAsync(HttpContext context, ProblemDetails problem)
    {
        context.Response.StatusCode = problem.Status ?? StatusCodes.Status500InternalServerError;
        return context.Response.WriteAsJsonAsync(problem, problem.GetType(), options: null, contentType: "application/problem+json");
    }

    private static void Decorate(ProblemDetails problem, HttpContext context, string code)
    {
        problem.Extensions["code"] = code;
        problem.Extensions["traceId"] = context.TraceIdentifier;
    }
}
