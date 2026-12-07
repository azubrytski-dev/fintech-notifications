namespace Fintech.Notifications.Api.Models;

public sealed class Customer
{
    public int Id { get; set; }
    public string CreditNumber { get; set; } = "";
    public string PhoneNumber { get; set; } = "";
    public string Name { get; set; } = "";
    public decimal Amount { get; set; }
    public DateOnly DueDate { get; set; }
}
