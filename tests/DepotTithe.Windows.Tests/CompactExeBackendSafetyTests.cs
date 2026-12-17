using DepotTithe.Core.Compression;
using DepotTithe.Core.Storage;
using DepotTithe.Windows.Compression;

namespace DepotTithe.Windows.Tests;

public sealed class CompactExeBackendSafetyTests
{
    [Fact]
    public void BuildFileArguments_CompressLzx_ProducesExpectedSafeArgumentsWithoutShellOrCompactOs()
    {
        CompactExecutionOptions opts = new(
            Algorithm: WofCompressionAlgorithm.Lzx,
            Force: false,
            IncludeHiddenAndSystem: true,
            IgnoreErrors: false);

        IReadOnlyList<string> args = CompactExeBackend.BuildFileArguments(
            CompactOperationKind.Compress,
            opts,
            @"C:\Temp\folder with spaces\file.dat");

        Assert.Equal(["/C", "/EXE:LZX", "/A", @"C:\Temp\folder with spaces\file.dat"], args);
        Assert.DoesNotContain(args, a => a.StartsWith("/CompactOs", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(args, a => a.StartsWith("/S", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BuildFileArguments_DecompressWof_IncludesExeSwitchSoWofFilesActuallyDecompress()
    {
        CompactExecutionOptions opts = new(
            Algorithm: WofCompressionAlgorithm.Lzx,
            Force: false,
            IncludeHiddenAndSystem: true,
            IgnoreErrors: false);

        IReadOnlyList<string> args = CompactExeBackend.BuildFileArguments(
            CompactOperationKind.Decompress,
            opts,
            @"C:\Temp\file.dat");

        Assert.Equal(["/U", "/EXE", "/A", @"C:\Temp\file.dat"], args);
    }

    [Theory]
    [InlineData(@"C:\Temp\*.dat")]
    [InlineData(@"C:\Temp\file?.dat")]
    [InlineData("/CompactOs:always")]
    [InlineData("/S")]
    public void BuildFileArguments_WildcardsOrSwitchLikeTargets_Throws(string badTarget)
    {
        CompactExecutionOptions opts = new();

        Assert.Throws<ArgumentException>(() =>
            CompactExeBackend.BuildFileArguments(CompactOperationKind.Compress, opts, badTarget));
    }

    [Fact]
    public async Task ExecuteOnDisposableDirectoryAsync_ProtectedOrSteamPath_RefusesExecution()
    {
        CompactExeBackend backend = new();
        string fakeSteamPath = Path.Combine(Path.GetTempPath(), "FakeSteam", "steamapps", "common", "SomeGame");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            backend.ExecuteOnDisposableDirectoryAsync(fakeSteamPath, CompactOperationKind.Compress));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            backend.ExecuteOnDisposableDirectoryAsync(@"C:\", CompactOperationKind.Compress));
    }
}
