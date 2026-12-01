using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using TaskFlow.API.Extensions;
using TaskFlow.Domain.Exceptions;

namespace TaskFlow.API.Middleware;

/// <summary>
/// Converts exceptions thrown by API endpoints into RFC 7807 problem responses.
/// </summary>
public sealed class ExceptionHandlingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;
    private readonly IHostEnvironment _environment;

    public ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger, IHostEnvironment environment)
    {
        _next = next;
        _logger = logger;
        _environment = environment;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex) when (!context.Response.HasStarted && context.Request.Path.StartsWithSegments("/api"))
        {
            var problem = Map(context, ex);
            Log(ex, problem);
            await ProblemResponses.WriteAsync(context, problem);
        }
    }

    private ProblemDetails Map(HttpContext context, Exception exception)
    {
        switch (exception)
        {
            case ValidationException validation:
                var errors = validation.Errors
                    .GroupBy(e => e.PropertyName)
                    .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray());
                return ProblemResponses.CreateValidation(context, errors);

            case NotFoundException notFound:
                return ProblemResponses.Create(context, StatusCodes.Status404NotFound, notFound.Message, notFound.Code);

            case AuthenticationFailedException auth:
                return ProblemResponses.Create(context, StatusCodes.Status401Unauthorized, auth.Message, auth.Code);

            case ForbiddenException forbidden:
                return ProblemResponses.Create(context, StatusCodes.Status403Forbidden, forbidden.Message, forbidden.Code);

            case ConflictException conflict:
                return ProblemResponses.Create(context, StatusCodes.Status409Conflict, conflict.Message, conflict.Code);

            case DomainException domain:
                return ProblemResponses.Create(context, StatusCodes.Status422UnprocessableEntity, domain.Message, domain.Code);

            case Microsoft.EntityFrameworkCore.DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } }:
                return ProblemResponses.Create(context, StatusCodes.Status409Conflict,
                    "A resource with the same unique value already exists.", "duplicate_key");

            // Only database failures: a Redis timeout never reaches this point because the cache falls back.
            case NpgsqlException:
                return ProblemResponses.Create(context, StatusCodes.Status503ServiceUnavailable,
                    "The database is temporarily unavailable. Please retry shortly.", "database_unavailable");

            case BadHttpRequestException badRequest:
                return ProblemResponses.Create(context, badRequest.StatusCode, badRequest.Message, "bad_request");

            case OperationCanceledException when context.RequestAborted.IsCancellationRequested:
                return ProblemResponses.Create(context, 499, "The client closed the request.", "request_cancelled", "Client Closed Request");

            default:
                return ProblemResponses.Create(context, StatusCodes.Status500InternalServerError,
                    _environment.IsDevelopment() ? exception.Message : "An unexpected error occurred.", "internal_error");
        }
    }

    private void Log(Exception exception, ProblemDetails problem)
    {
        if (problem.Status >= StatusCodes.Status500InternalServerError)
            _logger.LogError(exception, "Unhandled exception while processing the request");
        else
            _logger.LogInformation("Request rejected with {Status} {Code}: {Detail}", problem.Status, problem.Extensions["code"], problem.Detail ?? problem.Title);
    }
}
