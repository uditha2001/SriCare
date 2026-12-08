using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using SriCare.Hosting;
using SriCare.IdentityService;

var builder = WebApplication.CreateBuilder(args).AddService();
builder.AddDatabase<IdentityDbContext>();
builder.AddOutbox<IdentityDbContext>();
builder.AddRemote<ICustomerServiceClient, CustomerServiceClient>("Customer");
builder.Services.Configure<AuthOptions>(builder.Configuration.GetSection("Authentication"));
builder.Services.AddSingleton<NoticeProtection>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddHostedService<AuthenticationRetention>();

var protection = builder.Services.AddDataProtection().SetApplicationName("SriCare.IdentityService");
if (builder.Configuration["Security:KeyDirectory"] is { Length: > 0 } keyDirectory)
    protection.PersistKeysToFileSystem(new DirectoryInfo(keyDirectory));

builder.Services.AddIdentityCore<ApplicationUser>(options =>
{
    options.Password.RequiredLength = 12;
    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
}).AddRoles<IdentityRole<Guid>>().AddEntityFrameworkStores<IdentityDbContext>().AddDefaultTokenProviders();
builder.Services.Configure<DataProtectionTokenProviderOptions>(options =>
    options.TokenLifespan = AuthOptions.PasswordResetLifetime);

var app = builder.BuildService();
app.MapAuthentication();
app.MapDevelopmentOutbox<IdentityDbContext>();
await app.InitializeAsync<IdentityDbContext>(IdentitySeed.SeedAsync);
await app.RunAsync();
