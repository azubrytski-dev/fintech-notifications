using Fintech.Notifications.Api.Contracts;
using Fintech.Notifications.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Fintech.Notifications.Api.Controllers;

[ApiController]
[Route("api/sms")]
public sealed class SmsController(SmsService service) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<SmsResponse>> Send(SendSmsRequest request, CancellationToken cancellationToken)
    {
        var message = await service.SendAsync(request.CreditNumber, request.TemplateType!.Value, cancellationToken);
        return CreatedAtAction(nameof(Get), new { id = message.Id }, SmsResponse.From(message));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<SmsResponse>> Get(Guid id, CancellationToken cancellationToken)
    {
        var message = await service.GetAsync(id, cancellationToken);
        return message is null ? NotFound() : Ok(SmsResponse.From(message));
    }

    [HttpGet("/api/customers/{creditNumber}/sms")]
    public async Task<ActionResult<IReadOnlyList<SmsResponse>>> GetForCustomer(string creditNumber, CancellationToken cancellationToken) =>
        Ok((await service.GetForCustomerAsync(creditNumber, cancellationToken)).Select(SmsResponse.From));
}
