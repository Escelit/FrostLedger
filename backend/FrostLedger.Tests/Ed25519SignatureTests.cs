using FluentAssertions;
using FrostLedger.Common.Crypto;
using FrostLedger.Common.Models;
using Org.BouncyCastle.Math.EC.Rfc8032;
using Org.BouncyCastle.Security;
using Xunit;

namespace FrostLedger.Tests;

public sealed class Ed25519SignatureTests
{
    private readonly Ed25519DeviceSignatureVerifier _verifier = new();

    private static (byte[] PrivateKey, string PublicKeyBase64) GenerateKeyPair()
    {
        var rng = new SecureRandom();
        var privKey = new byte[Ed25519.SecretKeySize];
        var pubKey = new byte[Ed25519.PublicKeySize];
        Ed25519.GeneratePrivateKey(rng, privKey);
        Ed25519.GeneratePublicKey(privKey, 0, pubKey, 0);
        return (privKey, Convert.ToBase64String(pubKey));
    }

    private static SensorReading CreateSignedReading(byte[] privKey, double temp = 4.25, double humidity = 61.5)
    {
        var unsigned = new SensorReading
        {
            ReadingId = Guid.Parse("11111111-2222-3333-4444-555555555555"),
            ShipmentId = "ship-001",
            LegId = "leg-001",
            DeviceId = "dev-001",
            Timestamp = new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero),
            TemperatureCelsius = temp,
            HumidityPercent = humidity,
            DeviceSignatureBase64 = string.Empty,
        };

        var payload = Ed25519DeviceSignatureVerifier.BuildCanonicalPayload(unsigned);
        var sig = new byte[Ed25519.SignatureSize];
        Ed25519.Sign(privKey, 0, payload, 0, payload.Length, sig, 0);

        return unsigned with { DeviceSignatureBase64 = Convert.ToBase64String(sig) };
    }

    [Fact]
    public void ValidSignature_VerifiesTrue()
    {
        var (privKey, pubKeyBase64) = GenerateKeyPair();
        var reading = CreateSignedReading(privKey);

        _verifier.Verify(reading, pubKeyBase64).Should().BeTrue();
    }

    [Fact]
    public void TamperedTemperature_FailsVerification()
    {
        var (privKey, pubKeyBase64) = GenerateKeyPair();
        var reading = CreateSignedReading(privKey, temp: 4.25);
        var tampered = reading with { TemperatureCelsius = 12.50 };

        _verifier.Verify(tampered, pubKeyBase64).Should().BeFalse();
    }

    [Fact]
    public void WrongPublicKey_FailsVerification()
    {
        var (privKey, _) = GenerateKeyPair();
        var (_, otherPubKeyBase64) = GenerateKeyPair();
        var reading = CreateSignedReading(privKey);

        _verifier.Verify(reading, otherPubKeyBase64).Should().BeFalse();
    }

    [Theory]
    [InlineData("", "AAAA")]
    [InlineData("not-base64!!!", "AAAA")]
    [InlineData("AAAA", "short")]
    public void MalformedOrWrongLengthInputs_ReturnFalse(string pubKey, string sig)
    {
        var reading = new SensorReading
        {
            ReadingId = Guid.NewGuid(),
            ShipmentId = "ship-001",
            LegId = "leg-001",
            DeviceId = "dev-001",
            Timestamp = DateTimeOffset.UtcNow,
            TemperatureCelsius = 4.0,
            HumidityPercent = 50.0,
            DeviceSignatureBase64 = sig,
        };

        _verifier.Verify(reading, pubKey).Should().BeFalse();
    }
}
