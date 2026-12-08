using SriCare.Contracts;
using SriCare.Hosting;

namespace SriCare.CoreService.Modules.Subscription;

public interface IProvisioningClient
{
    Task<ProvisioningResult?> ActivateAsync(ProvisioningRequest request, CancellationToken ct);
    Task<ProvisioningResult?> DeactivateAsync(ProvisioningRequest request, CancellationToken ct);
    Task<ProvisioningResult?> GetOperationStatusAsync(Guid id, CancellationToken ct);
}

public sealed class ProvisioningClient(HttpClient http) : IProvisioningClient
{
    public Task<ProvisioningResult?> ActivateAsync(ProvisioningRequest request, CancellationToken ct) =>
        http.SendAsync<ProvisioningResult>(HttpMethod.Post, "/api/v1/provisioning/activate", request, ct);
    public Task<ProvisioningResult?> DeactivateAsync(ProvisioningRequest request, CancellationToken ct) =>
        http.SendAsync<ProvisioningResult>(HttpMethod.Post, "/api/v1/provisioning/deactivate", request, ct);
    public Task<ProvisioningResult?> GetOperationStatusAsync(Guid id, CancellationToken ct) =>
        http.SendAsync<ProvisioningResult>(HttpMethod.Get, $"/api/v1/provisioning/operations/{id}", null, ct);
}

