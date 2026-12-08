using SriCare.Hosting;
using SriCare.PaymentService;

var builder = WebApplication.CreateBuilder(args).AddService();
builder.AddDatabase<PaymentDbContext>();
builder.AddOutbox<PaymentDbContext>();
builder.AddRemote<IBillingServiceClient, BillingServiceClient>("Billing");
builder.AddRemote<IPaymentGateway, MockPaymentGatewayAdapter>("Gateway");
builder.Services.AddSingleton<WebhookSignatures>();
builder.Services.AddScoped<PaymentProcessor>();

var app = builder.BuildService();
app.MapPayments();
app.MapDevelopmentOutbox<PaymentDbContext>();
await app.InitializeAsync<PaymentDbContext>();
await app.RunAsync();
