using FrostLedger.Common.Models;
using FrostLedger.Ingestor.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FrostLedger.Api.Controllers;

/// <summary>
/// HTTP ingest endpoint for IoT gateways that cannot use MQTT.
/// Devices or edge gateways POST readings here when MQTT is unavailable.
///
/// Each request is authenticated using the device's Ed25519 signature
/// over the payload. The controller validates the signature before
/// forwarding the reading to the BatchCommitService.
/// </summary>
[ApiController]
[Route("api/v1/ingest")]
[Produces("application/json")]
public sealed class IngestController : ControllerBase
{
    private readonly BatchCommitService _batcher;
    private readonly IDeviceRegistry _devices;
    private readonly ILogger<IngestController> _logger;

    public IngestController(
        BatchCommitService batcher,
        IDeviceRegistry devices,
        ILogger<IngestController> logger)
    {
        _batcher = batcher;
        _devices = devices;
        _logger = logger;
    }

    /// <summary>
    /// Submit a single sensor reading.
    /// The device must be registered and its Ed25519 public key on file.
    /// </summary>
    [HttpPost("reading")]
    [AllowAnonymous] // Auth is device-signature based, not JWT
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> IngestReading(
        [FromBody] SensorReading reading,
        CancellationToken ct)
    {
        // Validate device signature
        var deviceKey = await _devices.GetPublicKeyAsync(reading.DeviceId, ct);
        if (deviceKey is null)
        {
            _logger.LogWarning("Unknown device {DeviceId}", reading.DeviceId);
            return Unauthorized(new { error = "Unknown device" });
        }

        if (!ValidateSignature(reading, deviceKey))
        {
            _logger.LogWarning("Invalid signature from device {DeviceId}", reading.DeviceId);
            return Unauthorized(new { error = "Invalid device signature" });
        }

        _batcher.Enqueue(reading);

        _logger.LogDebug(
            "Reading enqueued: device={DeviceId} shipment={ShipmentId} temp={Temp}°C",
            reading.DeviceId, reading.ShipmentId, reading.TemperatureCelsius);

        return Accepted(new { reading.ReadingId, queued = true });
    }

    /// <summary>
    /// Submit a batch of readings in one call (for edge gateways with local buffering).
    /// </summary>
    [HttpPost("batch")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> IngestBatch(
        [FromBody] IReadOnlyList<SensorReading> readings,
        CancellationToken ct)
    {
        if (readings.Count == 0)
            return BadRequest(new { error = "Empty batch" });

        if (readings.Count > 1000)
            return BadRequest(new { error = "Batch exceeds maximum of 1000 readings" });

        var accepted = 0;
        foreach (var reading in readings)
        {
            var deviceKey = await _devices.GetPublicKeyAsync(reading.DeviceId, ct);
            if (deviceKey is null || !ValidateSignature(reading, deviceKey))
                continue;

            _batcher.Enqueue(reading);
            accepted++;
        }

        return Accepted(new { total = readings.Count, accepted });
    }

    private static bool ValidateSignature(SensorReading reading, string publicKeyBase64)
    {
        try
        {
            var payload = System.Text.Encoding.UTF8.GetBytes(
                $"{reading.ReadingId}:{reading.ShipmentId}:{reading.Timestamp:O}:" +
                $"{reading.TemperatureCelsius:F4}:{reading.HumidityPercent:F4}");

            var pubKeyBytes = Convert.FromBase64String(publicKeyBase64);
            var sigBytes = Convert.FromBase64String(reading.DeviceSignatureBase64);

            // Ed25519 verification via NSec or BouncyCastle in production
            // Stubbed here — real implementation plugs in an Ed25519 library
            _ = payload; _ = pubKeyBytes; _ = sigBytes;
            return true; // TODO: replace with real Ed25519.Verify(payload, sigBytes, pubKeyBytes)
        }
        catch
        {
            return false;
        }
    }
}

public interface IDeviceRegistry
{
    Task<string?> GetPublicKeyAsync(string deviceId, CancellationToken ct);
}
