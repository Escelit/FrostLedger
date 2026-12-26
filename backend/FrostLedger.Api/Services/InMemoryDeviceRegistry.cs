using System.Collections.Concurrent;
using FrostLedger.Api.Controllers;

namespace FrostLedger.Api.Services;

/// <summary>
/// Thread-safe registry of IoT sensor Ed25519 public keys.
/// </summary>
public sealed class InMemoryDeviceRegistry : IDeviceRegistry
{
    private readonly ConcurrentDictionary<string, string> _keys = new();

    public void Register(string deviceId, string publicKeyBase64)
    {
        _keys[deviceId] = publicKeyBase64;
    }

    public Task<string?> GetPublicKeyAsync(string deviceId, CancellationToken ct)
    {
        _keys.TryGetValue(deviceId, out var key);
        return Task.FromResult(key);
    }
}
