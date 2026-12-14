using FluentAssertions;
using FrostLedger.Common.Crypto;
using Xunit;

namespace FrostLedger.Tests;

public sealed class MerkleTreeTests
{
    private static SensorReadingLeaf Leaf(int i) =>
        new(TimestampUnixMs: 1_700_000_000_000L + i * 300_000,
            TempDeciDegrees: 50 + i,
            HumidityDeciPercent: 650,
            DeviceId: $"dev-{i:D3}");

    [Fact]
    public void SingleLeaf_RootIsDeterministic()
    {
        var tree1 = new MerkleTree([Leaf(0)]);
        var tree2 = new MerkleTree([Leaf(0)]);
        tree1.RootHex.Should().Be(tree2.RootHex);
    }

    [Fact]
    public void TwoLeaves_RootDiffersFromOneLeaf()
    {
        var t1 = new MerkleTree([Leaf(0)]);
        var t2 = new MerkleTree([Leaf(0), Leaf(1)]);
        t1.RootHex.Should().NotBe(t2.RootHex);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(100)]
    public void ProofVerifiesForAllLeaves(int count)
    {
        var leaves = Enumerable.Range(0, count).Select(Leaf).ToList();
        var tree = new MerkleTree(leaves);

        for (var i = 0; i < count; i++)
        {
            var proof = tree.GetProof(i);
            var valid = MerkleTree.Verify(leaves[i], tree.RootHex, proof);
            valid.Should().BeTrue(
                $"leaf {i} of {count} should verify against root {tree.RootHex}");
        }
    }

    [Fact]
    public void TamperedLeaf_FailsVerification()
    {
        var leaves = Enumerable.Range(0, 5).Select(Leaf).ToList();
        var tree = new MerkleTree(leaves);
        var proof = tree.GetProof(2);

        // Tamper: change temp by 1 decidegree
        var tampered = leaves[2] with { TempDeciDegrees = leaves[2].TempDeciDegrees + 1 };
        var valid = MerkleTree.Verify(tampered, tree.RootHex, proof);
        valid.Should().BeFalse("tampered reading should not verify");
    }

    [Fact]
    public void EmptyInput_Throws()
    {
        var act = () => new MerkleTree([]);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void OutOfRangeProofIndex_Throws()
    {
        var tree = new MerkleTree([Leaf(0), Leaf(1)]);
        var act = () => tree.GetProof(5);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }
}
