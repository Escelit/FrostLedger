using System.Text;
using System.Text.Json;

namespace FrostLedger.Api.Middleware;

/// <summary>
/// HTTP 402 (x402 / MPP) micropayment middleware for agent-native access to
/// regulatory audit exports and Merkle reading verification endpoints.
///
/// When enabled and no Bearer JWT is present, callers must include an
/// <c>X-Payment</c> header containing a base64-encoded JSON
/// <see cref="X402PaymentProof"/>.
/// </summary>
public sealed class X402PaymentMiddleware
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly RequestDelegate _next;
    private readonly X402Options _options;

    public X402PaymentMiddleware(RequestDelegate next, X402Options options)
    {
        _next = next;
        _options = options;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!_options.Enabled || HasBearerAuth(context.Request))
        {
            await _next(context);
            return;
        }

        var requiredStroops = GetRequiredAmountStroops(context.Request.Path.Value);
        if (requiredStroops <= 0)
        {
            await _next(context);
            return;
        }

        if (!context.Request.Headers.TryGetValue("X-Payment", out var paymentHeader) ||
            string.IsNullOrWhiteSpace(paymentHeader))
        {
            await WritePaymentRequiredAsync(
                context,
                requiredStroops,
                "Payment required for agent-native endpoint access.");
            return;
        }

        if (!TryValidatePayment(paymentHeader.ToString(), requiredStroops, out var reason, out var proof))
        {
            await WritePaymentRequiredAsync(context, requiredStroops, reason);
            return;
        }

        var receipt = new
        {
            settled = true,
            network = _options.Network,
            asset = _options.AssetCode,
            amountStroops = proof!.AmountStroops,
            transactionHash = proof.TransactionHash ?? "xdr-submitted"
        };
        context.Response.Headers["X-Payment-Response"] =
            Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(receipt, JsonOptions)));

        await _next(context);
    }

    private long GetRequiredAmountStroops(string? path)
    {
        if (string.IsNullOrEmpty(path)) return 0;
        if (path.EndsWith("/audit-report", StringComparison.OrdinalIgnoreCase))
            return _options.AuditReportPriceStroops;
        if (path.EndsWith("/verify-reading", StringComparison.OrdinalIgnoreCase))
            return _options.VerifyReadingPriceStroops;
        return 0;
    }

    private bool TryValidatePayment(
        string headerValue,
        long requiredStroops,
        out string reason,
        out X402PaymentProof? proof)
    {
        proof = null;
        try
        {
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(headerValue));
            proof = JsonSerializer.Deserialize<X402PaymentProof>(json, JsonOptions);
        }
        catch (Exception)
        {
            reason = "Invalid base64 JSON in X-Payment header.";
            return false;
        }

        if (proof is null)
        {
            reason = "Empty X-Payment payload.";
            return false;
        }

        if (!string.Equals(proof.Network, _options.Network, StringComparison.OrdinalIgnoreCase))
        {
            reason = $"Unsupported network '{proof.Network}'. Expected '{_options.Network}'.";
            return false;
        }

        if (!string.Equals(proof.Asset, _options.AssetCode, StringComparison.OrdinalIgnoreCase))
        {
            reason = $"Unsupported asset '{proof.Asset}'. Expected '{_options.AssetCode}'.";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(_options.PayToAddress) &&
            !string.Equals(proof.PayTo, _options.PayToAddress, StringComparison.Ordinal))
        {
            reason = "PayTo address mismatch.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(proof.TransactionHash) &&
            string.IsNullOrWhiteSpace(proof.SignedXdr))
        {
            reason = "Payment proof must include transactionHash or signedXdr.";
            return false;
        }

        if (proof.AmountStroops < requiredStroops)
        {
            reason = $"Insufficient payment: {proof.AmountStroops} < {requiredStroops} stroops.";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    private async Task WritePaymentRequiredAsync(
        HttpContext context,
        long requiredStroops,
        string message)
    {
        var challenge = new
        {
            scheme = "exact",
            network = _options.Network,
            asset = _options.AssetCode,
            amountStroops = requiredStroops,
            payTo = _options.PayToAddress,
            resource = context.Request.Path.Value ?? string.Empty
        };

        var encodedChallenge = Convert.ToBase64String(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(challenge, JsonOptions)));

        context.Response.StatusCode = StatusCodes.Status402PaymentRequired;
        context.Response.Headers["X-Payment-Required"] = encodedChallenge;
        await context.Response.WriteAsJsonAsync(new
        {
            error = message,
            challenge.scheme,
            challenge.network,
            challenge.asset,
            challenge.amountStroops,
            challenge.payTo,
            challenge.resource
        });
    }

    private static bool HasBearerAuth(HttpRequest request) =>
        request.Headers.TryGetValue("Authorization", out var auth) &&
        auth.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);
}

public sealed record X402Options
{
    public bool Enabled { get; init; } = false;
    public string Network { get; init; } = "stellar-testnet";
    public string AssetCode { get; init; } = "USDC";
    public string PayToAddress { get; init; } = string.Empty;
    public long AuditReportPriceStroops { get; init; } = 100_000;   // 0.01 USDC
    public long VerifyReadingPriceStroops { get; init; } = 10_000;  // 0.001 USDC
}

public sealed record X402PaymentProof
{
    public required string Network { get; init; }
    public required string Asset { get; init; }
    public required long AmountStroops { get; init; }
    public string? PayTo { get; init; }
    public string? TransactionHash { get; init; }
    public string? SignedXdr { get; init; }
}
