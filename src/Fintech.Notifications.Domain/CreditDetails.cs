namespace Fintech.Notifications.Domain;

public sealed record CreditDetails
{
    public CreditDetails(string creditNumber, string name, string phoneNumber, decimal amount, DateOnly dueDate)
    {
        if (string.IsNullOrWhiteSpace(creditNumber))
        {
            throw new DomainValidationException(nameof(creditNumber), "Credit number is required.");
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new DomainValidationException(nameof(name), "Customer name is required.");
        }

        ValidatePhoneNumber(phoneNumber);

        if (amount is < 0 or > 9999999999999999.99m || decimal.Round(amount, 2) != amount)
        {
            throw new DomainValidationException(nameof(amount), "Amount must be nonnegative and fit numeric(18,2) without rounding.");
        }

        CreditNumber = creditNumber;
        Name = name;
        PhoneNumber = phoneNumber;
        Amount = amount;
        DueDate = dueDate;
    }

    internal static void ValidatePhoneNumber(string phoneNumber)
    {
        if (string.IsNullOrEmpty(phoneNumber) || phoneNumber.Length is < 3 or > 16
            || phoneNumber[0] != '+' || phoneNumber[1] is < '1' or > '9'
            || phoneNumber.Skip(2).Any(character => !char.IsAsciiDigit(character)))
        {
            throw new DomainValidationException(nameof(phoneNumber), "Phone number must use E.164 format.");
        }
    }

    public string CreditNumber { get; }
    public string Name { get; }
    public string PhoneNumber { get; }
    public decimal Amount { get; }
    public DateOnly DueDate { get; }
}
