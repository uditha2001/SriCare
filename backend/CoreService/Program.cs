using SriCare.CoreService;
using SriCare.CoreService.Modules.Billing;
using SriCare.CoreService.Modules.Catalog;
using SriCare.CoreService.Modules.Subscription;
using SriCare.Hosting;

var builder = WebApplication.CreateBuilder(args).AddService();
builder.AddDatabase<CoreDbContext>();
builder.AddOutbox<CoreDbContext>();
builder.AddBrokerConsumer<BillingService>("sricare.core.", (service, message, ct) => service.ApplyPaymentAsync(message, ct));
builder.AddRemote<ICustomerServiceClient, CustomerServiceClient>("Customer");
builder.AddRemote<IProvisioningClient, ProvisioningClient>("Provisioning");
builder.Services.AddScoped<CatalogService>();
builder.Services.AddScoped<SubscriptionService>();
builder.Services.AddScoped<BillingService>();
if (builder.Configuration.GetValue<bool>("BillingSchedule:Enabled"))
    builder.Services.AddHostedService<BillingSchedule>();
if (builder.Configuration.GetValue<bool>("BillingSchedule:Enabled"))
    builder.Services.AddHostedService<BillingSchedule>();

var app = builder.BuildService();
app.MapCatalog();
app.MapSubscriptions();
app.MapBilling();
app.MapDevelopmentOutbox<CoreDbContext>();
await app.InitializeAsync<CoreDbContext>(CoreSeed.SeedAsync);
await app.RunAsync();
