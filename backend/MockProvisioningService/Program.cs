using System.Collections.Concurrent;
using SriCare.Contracts;
using SriCare.Hosting;

var builder = WebApplication.CreateBuilder(args).AddService(jwt: false);
var app = builder.BuildService();
var operations = new ConcurrentDictionary<Guid, (ProvisioningRequest Request, string Action, ProvisioningResult Result)>();
var api = app.MapGroup("/api/v1/provisioning").RequireAuthorization(ServiceHosting.Internal);
api.MapPost("/activate", (ProvisioningRequest request, CancellationToken ct) => ExecuteAsync(request, "activate", ct));
api.MapPost("/deactivate", (ProvisioningRequest request, CancellationToken ct) => ExecuteAsync(request, "deactivate", ct));
api.MapGet("/operations/{id:guid}", (Guid id) =>
    operations.TryGetValue(id, out var entry) ? Results.Ok(entry.Result) : Results.NotFound());
app.Run();

async Task<ProvisioningResult> ExecuteAsync(ProvisioningRequest request, string action, CancellationToken ct)
{
    if (request.OperationId == Guid.Empty || request.MobileNumber is not { Length: 12 } ||
        string.IsNullOrWhiteSpace(request.ProvisioningCode) || request.ProvisioningCode.Length > 64 ||
        string.IsNullOrWhiteSpace(request.CorrelationId) || request.CorrelationId.Length > 64)
        throw ApiException.Invalid("The provisioning request is invalid.");

    var fail = app.Environment.IsDevelopment() && string.Equals(request.ProvisioningCode,
        builder.Configuration["Simulation:FailureCode"], StringComparison.Ordinal);
    var result = new ProvisioningResult(request.OperationId, fail ? "Failed" : "Succeeded",
        fail ? "Simulated provisioning rejection." : "Provisioning completed.");
    var entry = operations.GetOrAdd(request.OperationId, (request, action, result));
    if (entry.Action != action || entry.Request != request) throw ApiException.Conflict("Operation identifier already used.");
    if (app.Environment.IsDevelopment())
        await Task.Delay(Math.Clamp(builder.Configuration.GetValue<int>("Simulation:DelayMilliseconds"), 0, 120_000), ct);
    return entry.Result;
}

