using SriCare.Hosting;
using SriCare.NotificationService;

var builder = WebApplication.CreateBuilder(args).AddService();
builder.AddDatabase<NotificationDbContext>();
builder.AddBrokerConsumer<NotificationHandler>("sricare.notification.", (service, message, ct) => service.HandleAsync(message, ct));
builder.AddRemote<ICustomerServiceClient, CustomerServiceClient>("Customer");
builder.Services.Configure<DeliveryOptions>(builder.Configuration.GetSection("Delivery"));
builder.Services.AddSingleton<NoticeProtection>();
builder.Services.AddSingleton<SimulationSender>();
builder.Services.AddSingleton<IEmailSender>(services => services.GetRequiredService<SimulationSender>());
builder.Services.AddSingleton<ISmsSender>(services => services.GetRequiredService<SimulationSender>());
builder.Services.AddSingleton<IPushNotificationSender>(services => services.GetRequiredService<SimulationSender>());
builder.Services.AddScoped<NotificationHandler>();
builder.Services.AddScoped<DeliveryProcessor>();
builder.Services.AddHostedService<DeliveryWorker>();

var app = builder.BuildService();
app.MapNotifications();
await app.InitializeAsync<NotificationDbContext>();
await app.RunAsync();
