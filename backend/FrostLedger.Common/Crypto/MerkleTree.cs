using System.Security.Cryptography;
using System.Text;

namespace FrostLedger.Common.Crypto;

/// <summary>
/// Binary Merkle tree implementation used to commit batches of sensor
/// readings to the ConditionPassport Soroban contract.
///
/// Each leaf is SHA-256(timestamp_unix_ms || temp_decidegrees || humidity_decidegrees || device_id).
/// Interior nodes are SHA-256(left_child || right_child).
/// Odd-length levels duplicate the last node (standard Bitcoin-style padding).
/// </summary>
public sealed class MerkleTree
{
    private readonly List<byte[]> _leaves;
    private byte[]? _root;

    public MerkleTree(IEnumerable<SensorReadingLeaf> readings)
    {
        _leaves = readings.Select(ComputeLeaf).ToList();
        if (_leaves.Count == 0)
            throw new ArgumentException("Cannot build a Merkle tree from zero readings.");
    }

    public byte[] Root => _root ??= ComputeRoot();

    public string RootHex => Convert.ToHexString(Root).ToLowerInvariant();

    /// <summary>
    /// Compute the Merkle proof path for the leaf at <paramref name="index"/>.
    /// Returns a list of (sibling_hash, is_right_sibling) pairs from leaf to root.
    /// </summary>
    public IReadOnlyList<(byte[] Hash, bool IsRight)> GetProof(int index)
    {
        if (index < 0 || index >= _leaves.Count)
            throw new ArgumentOutOfRangeException(nameof(index));

        var proof = new List<(byte[], bool)>();
        var level = _leaves.ToList();
        var idx = index;

        while (level.Count > 1)
        {
            if (level.Count % 2 != 0)
                level.Add(level[^1]); // duplicate last

            var siblingIdx = idx % 2 == 0 ? idx + 1 : idx - 1;
            proof.Add((level[siblingIdx], siblingIdx > idx));
            idx /= 2;
            level = ComputeNextLevel(level);
        }

        return proof;
    }

    /// <summary>
    /// Verify that <paramref name="leaf"/> at a given position is included in
    /// the tree with <paramref name="rootHex"/> root using <paramref name="proof"/>.
    /// </summary>
    public static bool Verify(
        SensorReadingLeaf leaf,
        string rootHex,
        IReadOnlyList<(byte[] Hash, bool IsRight)> proof)
    {
        var hash = ComputeLeaf(leaf);
        foreach (var (sibling, isRight) in proof)
        {
            hash = isRight
                ? HashPair(hash, sibling)
                : HashPair(sibling, hash);
        }
        return Convert.ToHexString(hash).Equals(rootHex, StringComparison.OrdinalIgnoreCase);
    }

    // ── Private helpers ───────────────────────────────────────────────────────

    private byte[] ComputeRoot()
    {
        if (_leaves.Count == 1)
            return _leaves[0];

        var level = _leaves.ToList();
        while (level.Count > 1)
        {
            if (level.Count % 2 != 0)
                level.Add(level[^1]);
            level = ComputeNextLevel(level);
        }
        return level[0];
    }

    private static List<byte[]> ComputeNextLevel(List<byte[]> level)
    {
        var next = new List<byte[]>(level.Count / 2);
        for (var i = 0; i < level.Count; i += 2)
            next.Add(HashPair(level[i], level[i + 1]));
        return next;
    }

    private static byte[] ComputeLeaf(SensorReadingLeaf r)
    {
        // Layout: 8-byte timestamp || 4-byte temp_decidegrees || 4-byte humidity_decidegrees || device_id UTF-8
        using var ms = new MemoryStream(64);
        ms.Write(BitConverter.GetBytes(r.TimestampUnixMs));
        ms.Write(BitConverter.GetBytes(r.TempDeciDegrees));
        ms.Write(BitConverter.GetBytes(r.HumidityDeciPercent));
        ms.Write(Encoding.UTF8.GetBytes(r.DeviceId));
        return SHA256.HashData(ms.ToArray());
    }

    private static byte[] HashPair(byte[] left, byte[] right)
    {
        var combined = new byte[left.Length + right.Length];
        Buffer.BlockCopy(left, 0, combined, 0, left.Length);
        Buffer.BlockCopy(right, 0, combined, left.Length, right.Length);
        return SHA256.HashData(combined);
    }
}

/// <summary>Minimal leaf data needed to build or verify a Merkle tree.</summary>
public sealed record SensorReadingLeaf(
    long TimestampUnixMs,
    int TempDeciDegrees,
    int HumidityDeciPercent,
    string DeviceId);
