using System.ComponentModel.DataAnnotations;
using Fintech.Notifications.Api.Models;

namespace Fintech.Notifications.Api.Contracts;

public sealed class SendSmsRequest
{
    [Required, StringLength(100)]
    public string CreditNumber { get; set; } = "";

    [Required, EnumDataType(typeof(TemplateType))]
    public TemplateType? TemplateType { get; set; }
}
