namespace SriCare.CustomerService;

public enum CustomerStatus { Active, Suspended, Closed }
public enum SubscriberType { Prepaid, Postpaid }

public sealed class Customer
{
    public Guid Id { get; set; }
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string Email { get; set; } = "";
    public CustomerStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<Subscriber> Subscribers { get; set; } = [];
}

public sealed class Subscriber
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public Customer Customer { get; set; } = null!;
    public string MobileNumber { get; set; } = "";
    public string AccountNumber { get; set; } = "";
    public SubscriberType SubscriberType { get; set; }
    public CustomerStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public static class MobileNumbers
{
    public static string? Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length > 32) return null;
        var compact = string.Concat(input.Where(c => c is not (' ' or '-' or '(' or ')')));
        if (compact.StartsWith("0094", StringComparison.Ordinal)) compact = "+" + compact[2..];
        if (compact.StartsWith('0')) compact = "+94" + compact[1..];
        if (compact.StartsWith("94", StringComparison.Ordinal)) compact = "+" + compact;
        return compact.Length == 12 && compact.StartsWith("+947", StringComparison.Ordinal)
            && compact[4..].All(char.IsAsciiDigit) ? compact : null;
    }
}

