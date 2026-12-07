using Fintech.Notifications.Application.Notifications;
using Fintech.Notifications.Domain;

namespace Fintech.Notifications.Api.Endpoints;

public static class NotificationEndpoints
{
    public static IEndpointRouteBuilder MapNotificationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/notifications", async (RequestNotificationRequest request, HttpRequest http,
            NotificationService service, CancellationToken cancellationToken) =>
        {
            if (!http.Headers.TryGetValue("Idempotency-Key", out var keys) || keys.Count != 1)
            {
                throw new DomainValidationException("idempotencyKey", "Exactly one Idempotency-Key header is required.");
            }

            var accepted = await service.RequestAsync(request.CreditNumber, request.TemplateCode, keys[0], cancellationToken);
            var statusUrl = $"/api/notifications/{accepted.Id:D}";
            return Results.Accepted(statusUrl,
                new NotificationAcceptedResponse(accepted.Id, accepted.Status, accepted.ProviderMode, statusUrl));
        });

        endpoints.MapGet("/api/notifications/{id:guid}", async (Guid id, NotificationService service, CancellationToken cancellationToken) =>
        {
            var notification = await service.GetAsync(id, cancellationToken);
            return notification is null
                ? Results.Problem(statusCode: 404, title: "Notification not found.")
                : Results.Ok(new NotificationStatusResponse(notification.Id, notification.Status, notification.ProviderMode,
                    notification.CreatedAt, notification.UpdatedAt, notification.AttemptCount,
                    notification.ProviderMessageId, notification.ErrorCode));
        });

        endpoints.MapGet("/api/templates", async (NotificationService service, CancellationToken cancellationToken) =>
            Results.Ok((await service.ListTemplatesAsync(cancellationToken))
                .Select(template => new TemplateResponse(template.Code, template.Version))));

        endpoints.MapDelete("/api/clients/{systemId:guid}", async (Guid systemId, NotificationService service, CancellationToken cancellationToken) =>
            await service.DeleteClientAsync(systemId, cancellationToken)
                ? Results.NoContent()
                : Results.Problem(statusCode: 404, title: "Client not found."));

        return endpoints;
    }
}

public sealed record RequestNotificationRequest(string? CreditNumber, string? TemplateCode);
public sealed record NotificationAcceptedResponse(Guid Id, string Status, string ProviderMode, string StatusUrl);
public sealed record NotificationStatusResponse(Guid Id, string Status, string ProviderMode, DateTime CreatedAt,
    DateTime UpdatedAt, int AttemptCount, string? ProviderMessageId, string? ErrorCode);
public sealed record TemplateResponse(string Code, int Version);
