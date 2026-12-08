using Microsoft.EntityFrameworkCore;
using SriCare.Contracts;
using SriCare.CoreService.Modules.Billing;
using SriCare.CoreService.Modules.Catalog;
using SriCare.CoreService.Modules.Subscription;

namespace SriCare.CoreService;

public static class CoreSeed
{
    public static async Task SeedAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<CoreDbContext>();
        var now = DateTimeOffset.UtcNow;
        var products = new (string Category, string Name, string Code, decimal Price, BillingType Billing, int? Days, bool Repeatable)[]
        {
            ("Voice", "Any-Net 300 Minutes", "VOICE300", 390, BillingType.Recurring, null, false),
            ("Data", "Everyday 20 GB", "DATA20", 990, BillingType.Recurring, null, false),
            ("Roaming", "Asia Roaming 3-Day Pass", "ASIA3", 2490, BillingType.OneTime, 3, false),
            ("Ring-in tones", "Caller Melody", "MELODY", 120, BillingType.Recurring, null, false),
            ("Value-added services", "Missed Call Alerts", "MISSEDCALL", 70, BillingType.Recurring, null, false),
            ("Top-ups", "3 GB Data Top-up", "TOPUP3", 270, BillingType.OneTime, 7, true)
        };

        for (var i = 0; i < products.Length; i++)
        {
            var (category, name, code, price, billing, days, repeatable) = products[i];
            var categoryId = Id(3, i + 1);
            var productId = Id(4, i + 1);
            if (!await db.Categories.AnyAsync(x => x.Id == categoryId, ct))
                db.Categories.Add(new ServiceCategory { Id = categoryId, Name = category, Description = category });
            if (!await db.Products.AnyAsync(x => x.Id == productId, ct))
                db.Products.Add(new ServiceProduct
                {
                    Id = productId, CategoryId = categoryId, Name = name, Description = name, ProvisioningCode = code,
                    Price = price, BillingType = billing, ValidityDays = days, Repeatable = repeatable
                });
        }

        if (!await db.Subscriptions.AnyAsync(x => x.Id == Id(5, 1), ct))
        {
            db.Subscriptions.Add(new SubscriptionRecord
            {
                Id = Id(5, 1), CustomerId = DemoData.CustomerOne, SubscriberId = DemoData.SubscriberOne,
                ServiceProductId = Id(4, 1), ProductName = products[0].Name, ProvisioningCode = products[0].Code,
                Status = SubscriptionStatus.Active, BillingType = BillingType.Recurring, AgreedPrice = products[0].Price,
                ActivatedAt = now.AddMonths(-3)
            });
            db.History.Add(new SubscriptionHistory
            {
                Id = Id(5, 2), SubscriptionId = Id(5, 1), NewStatus = SubscriptionStatus.Active,
                Reason = "Fictional demonstration subscription", CreatedAt = now.AddMonths(-3)
            });
        }

        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var month = new DateOnly(today.Year, today.Month, 1);
        for (var i = 0; i < 3; i++)
        {
            var id = Id(6, i + 1);
            if (await db.Bills.AnyAsync(x => x.Id == id, ct)) continue;
            var bill = BillingService.NewBill(DemoData.CustomerOne, DemoData.SubscriberOne, month.AddMonths(-i), today.AddMonths(-i), now);
            bill.Id = id;
            bill.Items.Add(BillingService.Item("Any-Net 300 Minutes", 390m));
            bill.Items.Add(BillingService.Item("Monthly usage", 150m));
            bill.TotalAmount = 540m;
            bill.PaidAmount = i == 2 ? 540m : 0m;
            bill.OutstandingAmount = bill.TotalAmount - bill.PaidAmount;
            bill.Status = i switch { 0 => BillStatus.Unpaid, 1 => BillStatus.Overdue, _ => BillStatus.Paid };
            if (i == 2) db.AppliedPayments.Add(new AppliedPayment
            {
                BillId = id, PaymentId = Id(7, 1), MessageId = Id(7, 2), Amount = 540m, Currency = "LKR", AppliedAt = now.AddMonths(-2)
            });
            db.Bills.Add(bill);
        }
        await db.SaveChangesAsync(ct);
    }

    private static Guid Id(int category, int index) => Guid.Parse($"{category}0000000-0000-4000-8000-{index:D12}");
}

