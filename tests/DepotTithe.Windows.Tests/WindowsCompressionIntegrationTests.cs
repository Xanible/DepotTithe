using System.Buffers.Binary;
using DepotTithe.Core.Steam;
using DepotTithe.Core.Storage;
using DepotTithe.Windows.Compression;
using DepotTithe.Windows.Steam;
using DepotTithe.Windows.Storage;
using DepotTithe.Windows.Validation;

namespace DepotTithe.Windows.Tests;

public sealed class WindowsCompressionIntegrationTests
{
    [Fact]
    public async Task LiveWindowsNtfsSelfTest_CompressesRestoresVerifiesSha256AndEnforcesSafetyInvariants()
    {
        WindowsFileInspector inspector = new();
        Assert.True(inspector.IsWofApiAvailable(out string wofDetail), wofDetail);

        CompactExeBackend backend = new(inspector);
        Assert.True(backend.IsCompactExecutableAvailable(), "compact.exe must be present on Windows 11.");

        CompressionValidationRunner runner = new(inspector, backend);
        SelfTestReport report = await runner.RunSelfTestAsync(keepArtifacts: false);

        Assert.True(report.OverallPassed, string.Join(Environment.NewLine, report.Failures));
        Assert.True(report.AllReadableHashesVerified);
        Assert.True(report.JunctionCreated);
        Assert.True(report.HardLinkCreated);
        Assert.True(report.RestrictedAclApplied);
        Assert.True(report.JunctionExternalSentinelUntouched);
        Assert.True(report.DirectorySymlinkExternalSentinelUntouched);
        Assert.True(report.SymlinkExternalSentinelUntouched);
        Assert.True(report.HardLinksUntouched);
        Assert.True(report.LockedFileFailedSafely);
        Assert.True(report.RestrictedFileBehaviorVerified);
        Assert.True(report.ReadOnlyFileCompressedAndRestored);

        // Verify WOF state is NOT inferred from classic FILE_ATTRIBUTE_COMPRESSED
        FileVerificationRecord repText = Assert.Single(report.FileVerifications, v => v.RelativePath.EndsWith("repetitive_text.txt", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(CompressionBackingKind.WofFileProvider, repText.AfterCompressBacking);
        Assert.Equal(WofCompressionAlgorithm.Lzx, repText.AfterCompressAlgorithm);
        Assert.False(repText.AfterCompressHasNtfsAttr);
        Assert.True(repText.AfterCompressBytes < repText.LogicalSizeBytes);
        Assert.Equal(CompressionBackingKind.Uncompressed, repText.AfterRestoreBacking);

        // Verify classic NTFS compression was distinguished from WOF compression
        FileVerificationRecord classicNtfs = Assert.Single(report.FileVerifications, v => v.RelativePath.EndsWith("pre_ntfs_classic.dat", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(CompressionBackingKind.NtfsClassic, classicNtfs.BaselineBacking);
        Assert.Equal(CompressionBackingKind.NtfsClassic, classicNtfs.AfterCompressBacking); // Skipped without /F
        Assert.Equal(CompressionBackingKind.Uncompressed, classicNtfs.AfterRestoreBacking); // Converted on /F, restored on /U /EXE

        // Verify incompressible pseudorandom file stays uncompressed without corruption
        FileVerificationRecord randomFile = Assert.Single(report.FileVerifications, v => v.RelativePath.EndsWith("pseudorandom.bin", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(CompressionBackingKind.Uncompressed, randomFile.AfterCompressBacking);
        Assert.True(randomFile.CompressHashMatches && randomFile.RestoreHashMatches);

        // Verify compressed storage usage vs actual cluster allocation divergence on unaligned uncompressed file
        FileVerificationRecord unaligned = Assert.Single(report.FileVerifications, v => v.RelativePath.EndsWith("unaligned_5000b.bin", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(5000L, unaligned.LogicalSizeBytes);
        Assert.Equal(5000L, unaligned.AfterCompressBytes);
        Assert.True(unaligned.AfterCompressDataStreamAllocBytes >= 8192L);

        // Verify workspace was cleaned up
        Assert.False(Directory.Exists(report.WorkspaceRoot));
    }

    [Fact]
    public void ParseWofFileProviderAlgorithm_HandlesBoth8ByteAnd12ByteStructures()
    {
        // WOF_FILE_COMPRESSION_INFO_V1 (8 bytes: Algorithm, Flags)
        byte[] v1 = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(v1.AsSpan(0, 4), 1u); // LZX
        BinaryPrimitives.WriteUInt32LittleEndian(v1.AsSpan(4, 4), 0u);
        Assert.Equal(WofCompressionAlgorithm.Lzx, WindowsFileInspector.ParseWofFileProviderAlgorithm(v1, 8));

        // FILE_PROVIDER_EXTERNAL_INFO_V1 (12 bytes: Version=1, Algorithm, Flags)
        byte[] extV1 = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(extV1.AsSpan(0, 4), 1u); // Version 1
        BinaryPrimitives.WriteUInt32LittleEndian(extV1.AsSpan(4, 4), 3u); // XPRESS16K
        BinaryPrimitives.WriteUInt32LittleEndian(extV1.AsSpan(8, 4), 0u);
        Assert.Equal(WofCompressionAlgorithm.Xpress16K, WindowsFileInspector.ParseWofFileProviderAlgorithm(extV1, 12));
    }

    [Fact]
    public void LiveWindowsSteamDiscovery_SyntheticDisposableTreeWithRealJunction_DetectsValidStaleAndReparseGames()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"DepotTithe-SteamFixture-{Guid.NewGuid():N}");
        string steamRoot = Path.Combine(tempRoot, "SteamRoot");
        string commonDir = Path.Combine(steamRoot, "steamapps", "common");
        string realGameDir = Path.Combine(commonDir, "RealFixtureGame");
        string externalDir = Path.Combine(tempRoot, "ExternalJunctionTarget");
        string junctionGameDir = Path.Combine(commonDir, "JunctionFixtureGame");

        try
        {
            Directory.CreateDirectory(realGameDir);
            Directory.CreateDirectory(externalDir);
            File.WriteAllText(Path.Combine(realGameDir, "readme.txt"), "Disposable Steam discovery fixture.");
            File.WriteAllText(Path.Combine(externalDir, "secret.txt"), "Outside library root.");

            bool junctionOk = CompressionValidationRunner.TryCreateDirectoryJunction(junctionGameDir, externalDir, out int err);
            Assert.True(junctionOk, $"Failed to create test junction (Win32 {err}).");

            File.WriteAllText(Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf"), $$"""
                "libraryfolders"
                {
                    "0"
                    {
                        "path" "{{steamRoot.Replace(@"\", @"\\")}}"
                    }
                }
                """);

            File.WriteAllText(Path.Combine(steamRoot, "steamapps", "appmanifest_1001.acf"), """
                "AppState"
                {
                    "appid" "1001"
                    "name" "Real Fixture Game"
                    "installdir" "RealFixtureGame"
                    "SizeOnDisk" "128"
                    "buildid" "4242"
                    "StateFlags" "4"
                }
                """);

            File.WriteAllText(Path.Combine(steamRoot, "steamapps", "appmanifest_1002.acf"), """
                "AppState"
                {
                    "appid" "1002"
                    "name" "Junction Fixture Game"
                    "installdir" "JunctionFixtureGame"
                    "SizeOnDisk" "256"
                    "buildid" "4243"
                    "StateFlags" "4"
                }
                """);

            WindowsSteamEnvironmentReader reader = new();
            SteamDiscoveryService service = new(reader);
            SteamDiscoveryReport report = service.Discover(explicitSteamRootOverride: steamRoot);

            SteamGameEntry valid = Assert.Single(report.FindByAppId(1001));
            Assert.Equal(SteamGameStatus.Valid, valid.Status);
            Assert.False(valid.IsInstallDirReparsePoint);

            SteamGameEntry junction = Assert.Single(report.FindByAppId(1002));
            Assert.Equal(SteamGameStatus.ReparsePointInstallDirectory, junction.Status);
            Assert.True(junction.IsInstallDirReparsePoint);
            Assert.Equal(0xA0000003u, junction.InstallDirReparseTag);
        }
        finally
        {
            if (Directory.Exists(junctionGameDir))
            {
                Directory.Delete(junctionGameDir, recursive: false);
            }

            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
