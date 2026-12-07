using System.Data.Common;
using Fintech.Notifications.Application.Notifications;
using Fintech.Notifications.Application.Persistence;
using Fintech.Notifications.Domain;
using Microsoft.AspNetCore.Diagnostics;

namespace Fintech.Notifications.Api.Errors;

public sealed class ApiExceptionHandler(ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        var (status, title, detail) = exception switch
        {
            DomainValidationException validation => (400, "Invalid request.", validation.Message),
            BadHttpRequestException badRequest => (badRequest.StatusCode, "Invalid request.", "The request is malformed or has unsupported content."),
            ActiveClientNotFoundException => (404, "Client not found.", "An active client for this credit was not found."),
            ActiveTemplateNotFoundException => (404, "Template not found.", "An active stored template was not found."),
            IdempotencyConflictException => (409, "Idempotency conflict.", "This key has already been used for a different request."),
            DbException or TimeoutException => (503, "Database unavailable.", "The operation could not be completed. Retry using the same idempotency key."),
            _ => (500, "Unexpected error.", "The operation could not be completed.")
        };

        if (status >= 500)
        {
            logger.LogError("Request failed with {ErrorType}, status {StatusCode}, trace {TraceId}",
                exception.GetType().Name, status, context.TraceIdentifier);
        }

        var extensions = new Dictionary<string, object?> { ["traceId"] = context.TraceIdentifier };
        if (exception is DomainValidationException domain)
        {
            extensions["errors"] = new Dictionary<string, string[]> { [domain.Field] = [domain.Message] };
        }

        await Results.Problem(statusCode: status, title: title, detail: detail, extensions: extensions).ExecuteAsync(context);
        return true;
    }
}
