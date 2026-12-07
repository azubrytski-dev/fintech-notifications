using Microsoft.AspNetCore.Diagnostics;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;

namespace Fintech.Notifications.Api.Errors;

public sealed class ApiExceptionHandler(ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        var (status, title) = exception switch
        {
            KeyNotFoundException => (404, exception.Message),
            ArgumentException => (400, "Invalid request or customer phone number."),
            FormatException => (422, "The SMS template could not be rendered."),
            DbUpdateException or DbException => (503, "Database operation failed. Check existing SMS results before resubmitting."),
            _ => (500, "The operation could not be completed. Check existing SMS results before resubmitting.")
        };
        // Exception messages may contain connection details or customer data.
        logger.LogWarning("Request failed with HTTP {Status}; exception type {ExceptionType}.", status, exception.GetType().Name);
        await Results.Problem(statusCode: status, title: title).ExecuteAsync(context);
        return true;
    }
}
