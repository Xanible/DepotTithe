using DepotTithe.Core.Safety;

namespace DepotTithe.Core.Tests;

public sealed class PathSafetyTests
{
    [Fact]
    public void IsPathWithinRoot_EnforcesDirectorySegmentBoundary()
    {
        string root = Path.Combine(Path.GetTempPath(), "DepotTitheRoot", "Game");
        string child = Path.Combine(root, "Data", "asset.bin");
        string siblingWithSamePrefix = Path.Combine(Path.GetTempPath(), "DepotTitheRoot", "Game2", "asset.bin");

        Assert.True(PathSafety.IsPathWithinRoot(child, root, allowEqual: false));
        Assert.False(PathSafety.IsPathWithinRoot(root, root, allowEqual: false));
        Assert.True(PathSafety.IsPathWithinRoot(root, root, allowEqual: true));
        Assert.False(PathSafety.IsPathWithinRoot(siblingWithSamePrefix, root, allowEqual: true));
    }

    [Theory]
    [InlineData("Fallout New Vegas")]
    [InlineData("SubDir/Game Name")]
    [InlineData("日本語ゲーム")]
    public void TryResolveSafeRelativeSubpath_ValidRelativePaths_SucceedsWithinRoot(string relativePath)
    {
        string commonRoot = Path.Combine(Path.GetTempPath(), "FakeSteam", "steamapps", "common");

        bool ok = PathSafety.TryResolveSafeRelativeSubpath(commonRoot, relativePath, out string resolved, out string? reason);

        Assert.True(ok, reason);
        Assert.Null(reason);
        Assert.True(PathSafety.IsPathWithinRoot(resolved, commonRoot, allowEqual: false));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData(@"..\Windows")]
    [InlineData(@"Game\..\..\Windows")]
    [InlineData(@"C:\Windows\System32")]
    [InlineData(@"\\attacker-server\share\game")]
    [InlineData(@"/etc/passwd")]
    [InlineData(@"C:relative_drive")]
    [InlineData(@"Game\")]
    [InlineData(@"Game.")]
    [InlineData("bad\0null")]
    [InlineData("bad\nnewline")]
    public void TryResolveSafeRelativeSubpath_UntrustedOrEscapingPaths_Rejected(string untrusted)
    {
        string commonRoot = Path.Combine(Path.GetTempPath(), "FakeSteam", "steamapps", "common");

        bool ok = PathSafety.TryResolveSafeRelativeSubpath(commonRoot, untrusted, out _, out string? reason);

        Assert.False(ok);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    [Fact]
    public void TryValidateDisposableTestRoot_RejectsSystemDriveAndProtectedSteamRoots()
    {
        string tempSafe = Path.Combine(Path.GetTempPath(), "DepotTithe-UnitTest-Safe");
        string fakeSteam = Path.Combine(Path.GetTempPath(), "FakeSteamLibrary");

        Assert.True(PathSafety.TryValidateDisposableTestRoot(tempSafe, [fakeSteam], out _, out string? okErr), okErr);
        Assert.False(PathSafety.TryValidateDisposableTestRoot(Path.GetPathRoot(tempSafe)!, [fakeSteam], out _, out _));
        Assert.False(PathSafety.TryValidateDisposableTestRoot(Path.Combine(fakeSteam, "sub"), [fakeSteam], out _, out _));
        Assert.False(PathSafety.TryValidateDisposableTestRoot(Path.Combine(tempSafe, "steamapps", "common", "Game"), null, out _, out _));

        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(winDir))
        {
            Assert.False(PathSafety.TryValidateDisposableTestRoot(Path.Combine(winDir, "Temp"), null, out _, out _));
        }
    }
}
