using System.Text;
using DepotTithe.Core.Storage;

namespace DepotTithe.Core.Tests;

public sealed class CompressibilityEstimatorTests
{
    [Fact]
    public void Estimate_HighlyCompressibleFixture_ReportsHighPotential()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"DepotTithe-Est-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempDir);
            string filePath = Path.Combine(tempDir, "compressible.dat");
            byte[] data = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("DEPOTTITHE-STRUCTURED-GAME-ASSET-RECORD-0123456789\r\n", 10000)));
            File.WriteAllBytes(filePath, data);

            FileStorageSnapshot snap = MakeSnapshot(filePath, "compressible.dat", data.Length, CompressionBackingKind.Uncompressed);
            CompressibilityEstimate estimate = CompressibilityEstimator.Estimate([snap]);

            Assert.Equal(CompressibilityVerdict.HighPotential, estimate.Verdict);
            Assert.Equal(1, estimate.SampledFileCount);
            Assert.True(estimate.EstimatedSavingsPercent > 50.0);
            Assert.True(estimate.EstimatedReclaimableBytes > data.Length / 2);
            Assert.Equal(100.0, estimate.CoveragePercent, precision: 1);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void Estimate_IncompressibleRandomFixture_ReportsLowPotential()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"DepotTithe-Est-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempDir);
            string filePath = Path.Combine(tempDir, "random.bin");
            byte[] data = new byte[512 * 1024];
            new Random(12345).NextBytes(data);
            File.WriteAllBytes(filePath, data);

            FileStorageSnapshot snap = MakeSnapshot(filePath, "random.bin", data.Length, CompressionBackingKind.Uncompressed);
            CompressibilityEstimate estimate = CompressibilityEstimator.Estimate([snap]);

            Assert.Equal(CompressibilityVerdict.LowPotential, estimate.Verdict);
            Assert.Equal(0L, estimate.EstimatedReclaimableBytes);
            Assert.Equal(0.0, estimate.EstimatedSavingsPercent);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void Estimate_AllAlreadyWofCompressed_ReportsAlreadyCompressed()
    {
        FileStorageSnapshot snap = MakeSnapshot(@"C:\Fake\asset.dat", "asset.dat", 512 * 1024, CompressionBackingKind.WofFileProvider);

        CompressibilityEstimate estimate = CompressibilityEstimator.Estimate([snap]);

        Assert.Equal(CompressibilityVerdict.AlreadyCompressed, estimate.Verdict);
        Assert.Equal(0L, estimate.EstimatedReclaimableBytes);
    }

    private static FileStorageSnapshot MakeSnapshot(string fullPath, string relPath, long length, CompressionBackingKind backing) =>
        new(
            FullPath: fullPath,
            RelativePath: relPath,
            Attributes: FileAttributes.Normal,
            IsHidden: false,
            IsSystem: false,
            IsReadOnly: false,
            IsSparse: false,
            HasNtfsCompressedAttribute: false,
            ReparseClassification: ReparsePointClassification.None,
            ReparseTag: 0,
            HardLinkCount: 1,
            VolumeSerialNumber: 1,
            FileIndex: 1,
            LogicalSizeBytes: length,
            CompressedSizeBytes: backing == CompressionBackingKind.WofFileProvider ? length / 2 : length,
            DataStreamAllocationBytes: length,
            TotalStreamAllocationBytes: length,
            StreamCount: 1,
            HasWofCompressedDataStream: false,
            BackingKind: backing,
            WofProvider: backing == CompressionBackingKind.WofFileProvider ? 2u : null,
            WofAlgorithm: backing == CompressionBackingKind.WofFileProvider ? WofCompressionAlgorithm.Lzx : WofCompressionAlgorithm.None,
            WofInfoBufferLength: backing == CompressionBackingKind.WofFileProvider ? 8u : null);
}
