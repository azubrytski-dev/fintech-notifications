using Fintech.Notifications.Api.Data;
using Fintech.Notifications.Api.Integrations.MessageBird;
using Fintech.Notifications.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Fintech.Notifications.Api.Services;

public sealed class SmsService(AppDbContext db, TemplateRenderer renderer, MessageBirdClient messageBird, ILogger<SmsService> logger)
{
    public async Task<SmsMessage> SendAsync(string creditNumber, TemplateType templateType, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(creditNumber) || creditNumber.Trim().Length > 100 || !Enum.IsDefined(templateType))
        {
            throw new ArgumentException("A credit number and supported template type are required.");
        }

        var customer = await db.Customers.AsNoTracking()
            .SingleOrDefaultAsync(x => x.CreditNumber == creditNumber.Trim(), cancellationToken)
            ?? throw new KeyNotFoundException("Customer not found.");
        var template = await db.SmsTemplates.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Type == templateType, cancellationToken)
            ?? throw new KeyNotFoundException("SMS template not found.");
        var body = renderer.Render(template.Body, customer);

        MessageBirdRecipient.Parse(customer.PhoneNumber);
        var message = new SmsMessage
        {
            Id = Guid.NewGuid(), CustomerId = customer.Id, TemplateId = template.Id,
            Recipient = customer.PhoneNumber, Body = body, Status = SmsStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };
        db.SmsMessages.Add(message);
        await db.SaveChangesAsync(cancellationToken);

        MessageBirdResponse response;
        try
        {
            response = await messageBird.SendAsync(message.Recipient, message.Body, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            response = new MessageBirdResponse(SmsStatus.Unknown, null, "{\"error\":\"RequestCancelled\"}");
        }
        message.Status = response.Status;
        message.ProviderMessageId = response.MessageId;
        message.ProviderResponse = response.ProviderResponse;
        message.ProcessedAt = DateTime.UtcNow;

        using var persistenceTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await db.SaveChangesAsync(persistenceTimeout.Token);
        logger.LogInformation("SMS {SmsId} processed with status {Status}.", message.Id, message.Status);
        return message;
    }

    public Task<SmsMessage?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        db.SmsMessages.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);

    public async Task<List<SmsMessage>> GetForCustomerAsync(string creditNumber, CancellationToken cancellationToken)
    {
        var customer = await db.Customers.AsNoTracking().SingleOrDefaultAsync(x => x.CreditNumber == creditNumber, cancellationToken)
            ?? throw new KeyNotFoundException("Customer not found.");
        return await db.SmsMessages.AsNoTracking().Where(x => x.CustomerId == customer.Id)
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).ToListAsync(cancellationToken);
    }
}
