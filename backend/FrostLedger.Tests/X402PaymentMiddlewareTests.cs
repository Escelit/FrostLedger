using System.Text;
using System.Text.Json;
using FrostLedger.Api.Middleware;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace FrostLedger.Tests;

public sealed class X402PaymentMiddlewareTests
{
    private static readonly X402Options DefaultOptions = new()
    {
        Enabled = true,
        Network = "stellar-testnet",
        AssetCode = "USDC",
        PayToAddress = "GPAYTOADDRESS",
        AuditReportPriceStroops = 100_000,
        VerifyReadingPriceStroops = 10_000
    };

    [Fact]
    public async Task MissingPaymentHeader_Returns402WithChallenge()
    {
        var calledNext = false;
        var middleware = new X402PaymentMiddleware(_ =>
        {
            calledNext = true;
            return Task.CompletedTask;
        }, DefaultOptions);

        var ctx = new DefaultHttpContext();
        ctx.Request.Path = "/api/v1/shipments/SHIP-1/audit-report";
        ctx.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(ctx);

        Assert.False(calledNext);
        Assert.Equal(StatusCodes.Status402PaymentRequired, ctx.Response.StatusCode);
        Assert.True(ctx.Response.Headers.ContainsKey("X-Payment-Required"));
    }

    [Fact]
    public async Task ValidPaymentHeader_PassesThroughAndSetsReceiptHeader()
    {
        var calledNext = false;
        var middleware = new X402PaymentMiddleware(_ =>
        {
            calledNext = true;
            return Task.CompletedTask;
        }, DefaultOptions);

        var proof = new X402PaymentProof
        {
            Network = "stellar-testnet",
            Asset = "USDC",
            AmountStroops = 100_000,
            PayTo = "GPAYTOADDRESS",
            TransactionHash = "tx_abc123"
        };
        var encoded = Convert.ToBase64String(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(proof)));

        var ctx = new DefaultHttpContext();
        ctx.Request.Path = "/api/v1/shipments/SHIP-1/audit-report";
        ctx.Request.Headers["X-Payment"] = encoded;

        await middleware.InvokeAsync(ctx);

        Assert.True(calledNext);
        Assert.True(ctx.Response.Headers.ContainsKey("X-Payment-Response"));
    }

    [Fact]
    public async Task UnderpaidHeader_Returns402()
    {
        var calledNext = false;
        var middleware = new X402PaymentMiddleware(_ =>
        {
            calledNext = true;
            return Task.CompletedTask;
        }, DefaultOptions);

        var proof = new X402PaymentProof
        {
            Network = "stellar-testnet",
            Asset = "USDC",
            AmountStroops = 500, // below 10_000
            PayTo = "GPAYTOADDRESS",
            TransactionHash = "tx_underpaid"
        };
        var encoded = Convert.ToBase64String(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(proof)));

        var ctx = new DefaultHttpContext();
        ctx.Request.Path = "/api/v1/shipments/SHIP-1/verify-reading";
        ctx.Request.Headers["X-Payment"] = encoded;
        ctx.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(ctx);

        Assert.False(calledNext);
        Assert.Equal(StatusCodes.Status402PaymentRequired, ctx.Response.StatusCode);
    }
}
