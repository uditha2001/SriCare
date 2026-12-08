using SriCare.Hosting;

namespace SriCare.CoreService.Modules.Billing;

public sealed class BillingSchedule(IServiceScopeFactory scopes, IConfiguration settings,
    TimeProvider clock, ILogger<BillingSchedule> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var interval = TimeSpan.FromMinutes(Math.Clamp(settings.GetValue("BillingSchedule:IntervalMinutes", 15), 1, 1440));
        using var periodic = new PeriodicTimer(interval, clock);
        DateOnly? lastCompletedMonth = null;
        do
        {
            try
            {
                var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
                var period = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
                if (settings.GetValue<bool>("BillingSchedule:MonthlyEnabled") && period != lastCompletedMonth)
                {
                    await GeneratePeriodAsync(period, ct);
                    lastCompletedMonth = period;
                }
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<BillingService>().ReviewDueAsync(100, Guid.NewGuid().ToString("D"), ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Billing schedule will retry on its next run ({FailureType})", ex.GetType().Name);
            }
        } while (await periodic.WaitForNextTickAsync(ct));
    }

    private async Task GeneratePeriodAsync(DateOnly period, CancellationToken ct)
    {
        await using var directoryScope = scopes.CreateAsyncScope();
        var customers = directoryScope.ServiceProvider.GetRequiredService<ICustomerServiceClient>();
        var correlation = Guid.NewGuid().ToString("D");
        for (var offset = 0; ; offset += 100)
        {
            var accounts = await customers.BillingAccountsAsync(offset, ct)
                ?? throw new HttpRequestException("Billing accounts are unavailable.");
            foreach (var account in accounts.Items)
            {
                await using var scope = scopes.CreateAsyncScope();
                try
                {
                    await scope.ServiceProvider.GetRequiredService<BillingService>().GenerateAsync(
                        new GenerateBill(account.CustomerId, account.SubscriberId, period), correlation, ct);
                }
                catch (ApiException ex) when (ex.Status == 404)
                {
                    // An account can become ineligible after the directory page is read.
                }
            }
            if (accounts.Items.Count < 100) return;
        }
    }
}
