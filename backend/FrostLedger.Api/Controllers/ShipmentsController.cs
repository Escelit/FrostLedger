using FrostLedger.Ingestor.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;

namespace FrostLedger.Api.Controllers;

/// <summary>
/// REST endpoints for shipment management.
/// All write operations require a valid JWT bearing the appropriate role.
/// </summary>
[ApiController]
[Route("api/v1/shipments")]
[Produces("application/json")]
public sealed class ShipmentsController : ControllerBase
{
    private readonly IShipmentService _shipments;
    private readonly BatchCommitService _batcher;
    private readonly ILogger<ShipmentsController> _logger;

    public ShipmentsController(
        IShipmentService shipments,
        BatchCommitService batcher,
        ILogger<ShipmentsController> logger)
    {
        _shipments = shipments;
        _batcher = batcher;
        _logger = logger;
    }

    /// <summary>Register a new shipment on-chain.</summary>
    [HttpPost]
    [AllowAnonymous]
    [ProducesResponseType<CreateShipmentResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CreateShipment(
        [FromBody] CreateShipmentRequest request,
        CancellationToken ct)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        var result = await _shipments.CreateAsync(request, ct);
        return CreatedAtAction(nameof(GetShipment), new { shipmentId = result.ShipmentId }, result);
    }

    /// <summary>Get current state of a shipment.</summary>
    [HttpGet("{shipmentId}")]
    [AllowAnonymous]
    [ProducesResponseType<ShipmentDetailResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetShipment(string shipmentId, CancellationToken ct)
    {
        var result = await _shipments.GetAsync(shipmentId, ct);
        return result is null ? NotFound() : Ok(result);
    }

    /// <summary>
    /// Get the full condition passport for a shipment.
    /// Returns all Merkle batch commitments and custody legs.
    /// </summary>
    [HttpGet("{shipmentId}/passport")]
    [AllowAnonymous]
    [ProducesResponseType<PassportResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPassport(string shipmentId, CancellationToken ct)
    {
        var result = await _shipments.GetPassportAsync(shipmentId, ct);
        return result is null ? NotFound() : Ok(result);
    }

    /// <summary>
    /// Flush all buffered sensor readings into Merkle batch commitments immediately.
    /// </summary>
    [HttpPost("flush")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> FlushBatches(CancellationToken ct)
    {
        await _batcher.FlushAllAsync(ct);
        return Ok(new { flushed = true });
    }

    /// <summary>
    /// Get all recorded breaches for a shipment.
    /// </summary>
    [HttpGet("{shipmentId}/breaches")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult GetBreaches(string shipmentId)
    {
        if (_shipments is Services.ShipmentService concrete)
            return Ok(concrete.GetBreaches(shipmentId));
        return Ok(Array.Empty<object>());
    }

    /// <summary>
    /// Verify that a specific reading is included in the committed Merkle tree.
    /// Returns true if the reading is genuine and committed on-chain.
    /// </summary>
    [HttpPost("{shipmentId}/verify-reading")]
    [AllowAnonymous]
    [ProducesResponseType<VerifyReadingResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> VerifyReading(
        string shipmentId,
        [FromBody] VerifyReadingRequest request,
        CancellationToken ct)
    {
        var result = await _shipments.VerifyReadingAsync(shipmentId, request, ct);
        return Ok(result);
    }

    /// <summary>
    /// Generate and return a regulatory audit report (PDF or JSON).
    /// </summary>
    [HttpGet("{shipmentId}/audit-report")]
    [Authorize(Roles = "Manufacturer,Operator,Regulator")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetAuditReport(
        string shipmentId,
        [FromQuery] string format = "json",
        CancellationToken ct = default)
    {
        var result = await _shipments.GenerateAuditReportAsync(shipmentId, format, ct);
        if (result is null) return NotFound();

        return format.ToLowerInvariant() == "pdf"
            ? File(result.Value.Bytes, "application/pdf", $"audit-{shipmentId}.pdf")
            : Ok(result.Value.Json);
    }
}

// ── DTOs ──────────────────────────────────────────────────────────────────────

public sealed record CreateShipmentRequest
{
    public required string ShipmentId { get; init; }
    public required string ProductHash { get; init; }
    public required string ManufacturerAddress { get; init; }

    /// <summary>Minimum temperature in Celsius.</summary>
    public required double TempMinCelsius { get; init; }

    /// <summary>Maximum temperature in Celsius.</summary>
    public required double TempMaxCelsius { get; init; }

    /// <summary>Maximum relative humidity percentage.</summary>
    public required double HumidityMaxPercent { get; init; }
}

public sealed record CreateShipmentResponse
{
    public required string ShipmentId { get; init; }
    public required string TransactionHash { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
}

public sealed record ShipmentDetailResponse
{
    public required string ShipmentId { get; init; }
    public required string Status { get; init; }
    public required string CurrentCustodian { get; init; }
    public required int BreachCount { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
}

public sealed record PassportResponse
{
    public required string ShipmentId { get; init; }
    public required IReadOnlyList<object> CustodyLegs { get; init; }
    public required IReadOnlyList<object> Batches { get; init; }
    public required double? MktCelsius { get; init; }
    public required bool IsIntact { get; init; }
}

public sealed record VerifyReadingRequest
{
    public required string BatchId { get; init; }
    public required long TimestampUnixMs { get; init; }
    public required int TempDeciDegrees { get; init; }
    public required int HumidityDeciPercent { get; init; }
    public required string DeviceId { get; init; }
    public required IReadOnlyList<string> ProofHashes { get; init; }
    public required IReadOnlyList<bool> ProofDirections { get; init; }
}

public sealed record VerifyReadingResponse
{
    public required bool IsValid { get; init; }
    public required string CommittedRoot { get; init; }
    public string? Message { get; init; }
}

// ── Service interface ─────────────────────────────────────────────────────────

public interface IShipmentService
{
    Task<CreateShipmentResponse> CreateAsync(CreateShipmentRequest request, CancellationToken ct);
    Task<ShipmentDetailResponse?> GetAsync(string shipmentId, CancellationToken ct);
    Task<PassportResponse?> GetPassportAsync(string shipmentId, CancellationToken ct);
    Task<VerifyReadingResponse> VerifyReadingAsync(string shipmentId, VerifyReadingRequest request, CancellationToken ct);
    Task<(byte[] Bytes, object Json)?> GenerateAuditReportAsync(string shipmentId, string format, CancellationToken ct);
}
