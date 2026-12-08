using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using SriCare.Contracts;
using SriCare.Hosting;

namespace SriCare.CustomerService;

public sealed record Profile(Guid Id, string FirstName, string LastName, string Email, CustomerStatus Status);
public sealed record UpdateProfile(string FirstName, string LastName, string Email);
public sealed record ChangeStatus(CustomerStatus Status);

public sealed class CustomerDirectory(CustomerDbContext db)
{
    public async Task<Profile> ProfileAsync(Guid id, CancellationToken ct)
    {
        var customer = await FindAsync(id, ct);
        return ToProfile(customer);
    }

    public async Task<Profile> UpdateAsync(Guid id, UpdateProfile update, CancellationToken ct)
    {
        var customer = await FindAsync(id, ct);
        if (customer.Status != CustomerStatus.Active) throw new ApiException(403, "Customer is not active.");
        if (string.IsNullOrWhiteSpace(update.FirstName) || update.FirstName.Length > 80 ||
            string.IsNullOrWhiteSpace(update.LastName) || update.LastName.Length > 80 ||
            string.IsNullOrWhiteSpace(update.Email) || update.Email.Length > 254 ||
            !new EmailAddressAttribute().IsValid(update.Email))
            throw ApiException.Invalid("Supply valid first name, last name and email fields.");
        (customer.FirstName, customer.LastName, customer.Email) = (update.FirstName.Trim(), update.LastName.Trim(), update.Email.Trim());
        customer.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return ToProfile(customer);
    }

    public async Task<Page<SubscriberDetails>> SubscribersAsync(Guid id, int? offset, int? limit, CancellationToken ct)
    {
        var page = ServiceHosting.Pagination(offset, limit);
        var rows = await db.Subscribers.Where(x => x.CustomerId == id).OrderBy(x => x.Id)
            .Skip(page.Offset).Take(page.Limit).Select(x => new SubscriberDetails(x.Id, x.CustomerId,
                x.MobileNumber, x.AccountNumber, x.Status == CustomerStatus.Active && x.Customer.Status == CustomerStatus.Active)).ToListAsync(ct);
        return new(rows, page.Offset, page.Limit);
    }

    public async Task<SubscriberDetails> VerifyAsync(string? number, CancellationToken ct)
    {
        var mobile = MobileNumbers.Normalize(number);
        if (mobile is null) throw ApiException.Missing();
        return await DetailsAsync(db.Subscribers.Where(x => x.MobileNumber == mobile), ct);
    }

    public Task<SubscriberDetails> SubscriberAsync(Guid id, Guid? owner, CancellationToken ct) =>
        DetailsAsync(db.Subscribers.Where(x => x.Id == id && (owner == null || x.CustomerId == owner)), ct);

    public async Task<Page<BillingAccount>> BillingAccountsAsync(int? offset, int? limit, CancellationToken ct)
    {
        var page = ServiceHosting.Pagination(offset, limit);
        var rows = await db.Subscribers.AsNoTracking()
            .Where(x => x.Status == CustomerStatus.Active && x.Customer.Status == CustomerStatus.Active)
            .OrderBy(x => x.Id).Skip(page.Offset).Take(page.Limit)
            .Select(x => new BillingAccount(x.CustomerId, x.Id, x.MobileNumber)).ToListAsync(ct);
        return new(rows, page.Offset, page.Limit);
    }

    public async Task<CustomerContact> ContactAsync(Guid id, CancellationToken ct) =>
        await db.Customers.Where(x => x.Id == id && x.Status == CustomerStatus.Active)
            .Select(x => new CustomerContact(x.Id, x.FirstName, x.LastName, x.Email,
                x.Subscribers.Where(y => y.Status == CustomerStatus.Active).OrderBy(y => y.Id)
                    .Select(y => y.MobileNumber).FirstOrDefault()))
            .SingleOrDefaultAsync(ct) ?? throw ApiException.Missing();

    public async Task SetStatusAsync(Guid id, CustomerStatus status, bool subscriber, CancellationToken ct)
    {
        if (!Enum.IsDefined(status)) throw ApiException.Invalid("Unknown status.");
        if (subscriber)
        {
            var row = await db.Subscribers.FindAsync([id], ct) ?? throw ApiException.Missing();
            row.Status = status;
            row.UpdatedAt = DateTimeOffset.UtcNow;
        }
        else
        {
            var row = await FindAsync(id, ct);
            row.Status = status;
            row.UpdatedAt = DateTimeOffset.UtcNow;
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task<Customer> FindAsync(Guid id, CancellationToken ct) =>
        await db.Customers.FindAsync([id], ct) ?? throw ApiException.Missing();

    private static Profile ToProfile(Customer x) => new(x.Id, x.FirstName, x.LastName, x.Email, x.Status);

    private static async Task<SubscriberDetails> DetailsAsync(IQueryable<Subscriber> query, CancellationToken ct) =>
        await query.Select(x => new SubscriberDetails(x.Id, x.CustomerId, x.MobileNumber, x.AccountNumber,
            x.Status == CustomerStatus.Active && x.Customer.Status == CustomerStatus.Active))
            .SingleOrDefaultAsync(ct) ?? throw ApiException.Missing();

    public static async Task SeedAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<CustomerDbContext>();
        foreach (var customer in new[]
        {
            new Customer { Id = DemoData.CustomerOne, FirstName = "Dilani", LastName = "Perera", Email = "dilani@example.test" },
            new Customer { Id = DemoData.CustomerTwo, FirstName = "Naveen", LastName = "Jayasinghe", Email = "naveen@example.test" },
            new Customer { Id = DemoData.CustomerThree, FirstName = "Demo", LastName = "Customer 3", Email = "customer3@example.test" },
            new Customer { Id = DemoData.CustomerFour, FirstName = "Demo", LastName = "Customer 4", Email = "customer4@example.test" }
        })
        {
            if (!await db.Customers.AnyAsync(x => x.Id == customer.Id, ct)) db.Customers.Add(customer);
        }
        foreach (var subscriber in new[]
        {
            new Subscriber { Id = DemoData.SubscriberOne, CustomerId = DemoData.CustomerOne, MobileNumber = "+94700000001", AccountNumber = "DEMO-1001", SubscriberType = SubscriberType.Postpaid },
            new Subscriber { Id = DemoData.SubscriberTwo, CustomerId = DemoData.CustomerOne, MobileNumber = "+94700000002", AccountNumber = "DEMO-1002" },
            new Subscriber { Id = DemoData.SubscriberThree, CustomerId = DemoData.CustomerTwo, MobileNumber = "+94700000003", AccountNumber = "DEMO-1003", SubscriberType = SubscriberType.Postpaid },
            new Subscriber { Id = DemoData.SubscriberFour, CustomerId = DemoData.CustomerThree, MobileNumber = "+94764359403", AccountNumber = "DEMO-1004" },
            new Subscriber { Id = DemoData.SubscriberFive, CustomerId = DemoData.CustomerFour, MobileNumber = "+94761615108", AccountNumber = "DEMO-1005" }
        })
        {
            if (!await db.Subscribers.AnyAsync(x => x.Id == subscriber.Id || x.MobileNumber == subscriber.MobileNumber, ct))
                db.Subscribers.Add(subscriber);
        }
        await db.SaveChangesAsync(ct);
    }
}

