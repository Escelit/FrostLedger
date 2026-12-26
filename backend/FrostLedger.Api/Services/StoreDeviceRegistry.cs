using FrostLedger.Api.Controllers;
using FrostLedger.Ingestor.Services;

namespace FrostLedger.Api.Services;

/// <summary>
/// Delegates IoT sensor Ed25519 public-key lookup and registration to <see cref="IFrostLedgerStore"/>.
/// </summary>
public sealed class StoreDeviceRegistry : IDeviceRegistry
{
    private readonly IFrostLedgerStore _store;

    public StoreDeviceRegistry(IFrostLedgerStore store)
    {
        _store = store;
    }

    public void Register(string deviceId, string publicKeyBase64) =>
        _store.RegisterDevice(deviceId, publicKeyBase64);

    public Task<string?> GetPublicKeyAsync(string deviceId, CancellationToken ct) =>
        _store.GetDevicePublicKeyAsync(deviceId, ct);
}
