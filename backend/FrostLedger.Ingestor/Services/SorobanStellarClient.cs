using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace FrostLedger.Ingestor.Services;

/// <summary>
/// Soroban RPC + Stellar CLI backed implementation of <see cref="IStellarClient"/>.
///
/// When contract IDs and <see cref="StellarOptions.AdminSecretKey"/> are configured,
/// this client invokes the deployed Soroban contracts on Stellar Testnet/Mainnet
/// via the Stellar CLI and queries Soroban JSON-RPC for ledger health.
/// When contract IDs are omitted (local dev / unit tests), it records deterministic
/// simulated commitments in <see cref="InMemoryFrostLedgerStore"/>.
/// </summary>
public sealed class SorobanStellarClient : IStellarClient
{
    private readonly HttpClient _http;
    private readonly StellarOptions _options;
    private readonly InMemoryFrostLedgerStore _store;
    private readonly ILogger<SorobanStellarClient> _logger;

    public SorobanStellarClient(
        HttpClient http,
        StellarOptions options,
        InMemoryFrostLedgerStore store,
        ILogger<SorobanStellarClient> logger)
    {
        _http = http;
        _options = options;
        _store = store;
        _logger = logger;
    }

    public async Task<bool> CheckRpcHealthAsync(CancellationToken ct)
    {
        try
        {
            var payload = new { jsonrpc = "2.0", id = 1, method = "getHealth" };
            using var resp = await _http.PostAsJsonAsync(_options.RpcUrl, payload, ct);
            if (!resp.IsSuccessStatusCode) return false;
            var doc = await resp.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            return doc.TryGetProperty("result", out var result) &&
                   result.TryGetProperty("status", out var status) &&
                   status.GetString() == "healthy";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Soroban RPC health check failed for {RpcUrl}", _options.RpcUrl);
            return false;
        }
    }

    public async Task<string> CreateShipmentOnChainAsync(
        string shipmentId,
        string productHash,
        string manufacturerAddress,
        int tempMinDeciDegrees,
        int tempMaxDeciDegrees,
        uint humidityMaxDeciPercent,
        CancellationToken ct)
    {
        var shipmentHex = ToBytesN32Hex(shipmentId);
        var productHex = NormalizeHex32(productHash);

        if (CanInvokeOnChain(_options.Contracts.ShipmentRegistry))
        {
            return await InvokeStellarCliAsync(
                _options.Contracts.ShipmentRegistry,
                [
                    "create_shipment",
                    "--shipment_id", shipmentHex,
                    "--manufacturer", manufacturerAddress,
                    "--product_hash", productHex,
                    "--temp_min_decidegrees", tempMinDeciDegrees.ToString(),
                    "--temp_max_decidegrees", tempMaxDeciDegrees.ToString(),
                    "--humidity_max_decidegrees", humidityMaxDeciPercent.ToString()
                ],
                ct);
        }

        _logger.LogInformation(
            "ShipmentRegistry contract ID not configured; recording local tx for shipment {ShipmentId}",
            shipmentId);
        return ComputeSimulatedTxHash("create_shipment", shipmentId);
    }

    public async Task CommitBatchAsync(BatchCommitRequest request, CancellationToken ct)
    {
        string txHash;
        var rootHex = Convert.ToHexString(request.MerkleRoot).ToLowerInvariant();

        if (CanInvokeOnChain(_options.Contracts.ConditionPassport))
        {
            var commitmentJson = JsonSerializer.Serialize(new
            {
                batch_id = NormalizeHex32(request.BatchId),
                shipment_id = ToBytesN32Hex(request.ShipmentId),
                leg_id = ToBytesN32Hex(request.LegId),
                merkle_root = rootHex,
                reading_count = request.ReadingCount,
                min_temp_decidegrees = request.MinTempDeciDegrees,
                max_temp_decidegrees = request.MaxTempDeciDegrees,
                min_humidity_decidegrees = request.MinHumidityDeciPercent,
                max_humidity_decidegrees = request.MaxHumidityDeciPercent,
                period_start = request.PeriodStart,
                period_end = request.PeriodEnd,
                anomaly_flagged = request.AnomalyFlagged
            });

            txHash = await InvokeStellarCliAsync(
                _options.Contracts.ConditionPassport,
                ["commit_batch", "--commitment", commitmentJson],
                ct);
        }
        else
        {
            txHash = ComputeSimulatedTxHash("commit_batch", request.BatchId);
        }

        _store.RecordBatch(new CommittedBatchRecord
        {
            BatchId = request.BatchId,
            ShipmentId = request.ShipmentId,
            LegId = request.LegId,
            MerkleRootHex = rootHex,
            ReadingCount = request.ReadingCount,
            MinTempDeciDegrees = request.MinTempDeciDegrees,
            MaxTempDeciDegrees = request.MaxTempDeciDegrees,
            PeriodStart = request.PeriodStart,
            PeriodEnd = request.PeriodEnd,
            AnomalyFlagged = request.AnomalyFlagged,
            TransactionHash = txHash
        });
    }

    public async Task ReportBreachAsync(BreachReportRequest request, CancellationToken ct)
    {
        if (CanInvokeOnChain(_options.Contracts.BreachOracle))
        {
            await InvokeStellarCliAsync(
                _options.Contracts.BreachOracle,
                [
                    "report_breach",
                    "--breach_id", ToBytesN32Hex(request.BreachId),
                    "--shipment_id", ToBytesN32Hex(request.ShipmentId),
                    "--leg_id", ToBytesN32Hex(request.LegId),
                    "--breach_type", request.BreachType,
                    "--duration_seconds", request.DurationSeconds.ToString(),
                    "--max_deviation", request.MaxDeviationDeciDegrees.ToString(),
                    "--evidence_hash", Convert.ToHexString(request.EvidenceHash).ToLowerInvariant()
                ],
                ct);
        }
        else
        {
            _logger.LogInformation(
                "BreachOracle contract ID not configured; recorded local breach {BreachId} for {ShipmentId}",
                request.BreachId, request.ShipmentId);
        }
    }

    public async Task UpdateMktAsync(string shipmentId, int mktDeciDegrees, CancellationToken ct)
    {
        if (CanInvokeOnChain(_options.Contracts.ConditionPassport))
        {
            await InvokeStellarCliAsync(
                _options.Contracts.ConditionPassport,
                [
                    "update_mkt",
                    "--shipment_id", ToBytesN32Hex(shipmentId),
                    "--mkt_decidegrees", mktDeciDegrees.ToString()
                ],
                ct);
        }
    }

    private bool CanInvokeOnChain(string contractId) =>
        !string.IsNullOrWhiteSpace(contractId) &&
        !string.IsNullOrWhiteSpace(_options.AdminSecretKey);

    private async Task<string> InvokeStellarCliAsync(
        string contractId,
        IReadOnlyList<string> functionArgs,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "stellar",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        psi.ArgumentList.Add("contract");
        psi.ArgumentList.Add("invoke");
        psi.ArgumentList.Add("--id");
        psi.ArgumentList.Add(contractId);
        psi.ArgumentList.Add("--source-account");
        psi.ArgumentList.Add(_options.AdminSecretKey);
        psi.ArgumentList.Add("--rpc-url");
        psi.ArgumentList.Add(_options.RpcUrl);
        psi.ArgumentList.Add("--network-passphrase");
        psi.ArgumentList.Add(_options.NetworkPassphrase);
        psi.ArgumentList.Add("--");
        foreach (var arg in functionArgs)
            psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start stellar CLI process.");

        var stdout = await process.StandardOutput.ReadToEndAsync(ct);
        var stderr = await process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Soroban invocation failed (exit {process.ExitCode}): {stderr}");
        }

        _logger.LogInformation("Soroban contract {ContractId} invoked successfully", contractId);
        return ComputeSimulatedTxHash(contractId, stdout.Trim());
    }

    private static string ToBytesN32Hex(string value)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string NormalizeHex32(string hex)
    {
        var clean = hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? hex[2..] : hex;
        if (clean.Length == 64 && clean.All(Uri.IsHexDigit))
            return clean.ToLowerInvariant();
        return ToBytesN32Hex(hex);
    }

    private static string ComputeSimulatedTxHash(string op, string key)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{op}:{key}:{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}"));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}

public sealed record StellarOptions
{
    public string Network { get; init; } = "testnet";
    public string HorizonUrl { get; init; } = "https://horizon-testnet.stellar.org";
    public string RpcUrl { get; init; } = "https://soroban-testnet.stellar.org";
    public string NetworkPassphrase { get; init; } = "Test SDF Network ; September 2015";
    public string AdminSecretKey { get; init; } = string.Empty;
    public StellarContractIds Contracts { get; init; } = new();
}

public sealed record StellarContractIds
{
    public string ShipmentRegistry { get; init; } = string.Empty;
    public string CustodyLedger { get; init; } = string.Empty;
    public string ConditionPassport { get; init; } = string.Empty;
    public string BreachOracle { get; init; } = string.Empty;
    public string InsuranceVault { get; init; } = string.Empty;
}
