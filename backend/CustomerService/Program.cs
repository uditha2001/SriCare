using SriCare.CustomerService;
using SriCare.Hosting;

var builder = WebApplication.CreateBuilder(args).AddService();
builder.AddDatabase<CustomerDbContext>();
builder.Services.AddScoped<CustomerDirectory>();

var app = builder.BuildService();
app.MapCustomers();
await app.InitializeAsync<CustomerDbContext>(CustomerDirectory.SeedAsync);
await app.RunAsync();
