using System.Globalization;
using System.Text;
using FrostLedger.Common.Models;
using Org.BouncyCastle.Math.EC.Rfc8032;

namespace FrostLedger.Common.Crypto;

/// <summary>
/// Verifies Ed25519 signatures produced by IoT sensor devices over their readings.
/// </summary>
public interface IDeviceSignatureVerifier
{
    bool Verify(SensorReading reading, string publicKeyBase64);
}

/// <summary>
/// RFC 8032 Ed25519 signature verifier backed by BouncyCastle.
/// </summary>
public sealed class Ed25519DeviceSignatureVerifier : IDeviceSignatureVerifier
{
    /// <summary>
    /// Canonical byte payload signed by IoT devices:
    /// <c>{ReadingId}:{ShipmentId}:{Timestamp:O}:{TemperatureCelsius:F4}:{HumidityPercent:F4}</c>
    /// using invariant culture.
    /// </summary>
    public static byte[] BuildCanonicalPayload(SensorReading reading)
    {
        var formatted = string.Create(
            CultureInfo.InvariantCulture,
            $"{reading.ReadingId}:{reading.ShipmentId}:{reading.Timestamp.ToUniversalTime():O}:" +
            $"{reading.TemperatureCelsius:F4}:{reading.HumidityPercent:F4}");
        return Encoding.UTF8.GetBytes(formatted);
    }

    public bool Verify(SensorReading reading, string publicKeyBase64)
    {
        if (string.IsNullOrWhiteSpace(publicKeyBase64) ||
            string.IsNullOrWhiteSpace(reading.DeviceSignatureBase64))
        {
            return false;
        }

        try
        {
            var pubKeyBytes = Convert.FromBase64String(publicKeyBase64);
            var sigBytes = Convert.FromBase64String(reading.DeviceSignatureBase64);

            if (pubKeyBytes.Length != Ed25519.PublicKeySize ||
                sigBytes.Length != Ed25519.SignatureSize)
            {
                return false;
            }

            var payload = BuildCanonicalPayload(reading);
            return Ed25519.Verify(sigBytes, 0, pubKeyBytes, 0, payload, 0, payload.Length);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
