using DepotTithe.Core.Steam;

namespace DepotTithe.Core.Tests;

public sealed class KeyValuesParserTests
{
    [Fact]
    public void Parse_ModernLibraryFoldersVdf_ExtractsEscapedPathsAndNestedApps()
    {
        const string vdf = """
            // Valve library folders
            "libraryfolders"
            {
                "0"
                {
                    "path"      "C:\\Program Files (x86)\\Steam"
                    "label"     ""
                    "contentid" "123456789"
                    "apps"
                    {
                        "413150"    "691852341"
                    }
                }
                "1"
                {
                    "path"      "D:\\SteamLibrary"
                    "label"     "NVME Games"
                    "apps"
                    {
                        "1091500"   "81497000000"
                    }
                }
            }
            """;

        KeyValuesParseResult result = KeyValuesParser.Parse("\uFEFF" + vdf);

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Root);
        Assert.Equal("libraryfolders", result.Root.Key);
        Assert.True(result.Root.TryGetChild("0", out KeyValuesNode? lib0));
        Assert.NotNull(lib0);
        Assert.True(lib0.TryGetValue("path", out string? path0));
        Assert.Equal(@"C:\Program Files (x86)\Steam", path0);

        Assert.True(result.Root.TryGetChild("1", out KeyValuesNode? lib1));
        Assert.NotNull(lib1);
        Assert.True(lib1.TryGetValue("path", out string? path1));
        Assert.Equal(@"D:\SteamLibrary", path1);
        Assert.True(lib1.TryGetValue("label", out string? label1));
        Assert.Equal("NVME Games", label1);
    }

    [Fact]
    public void Parse_AppManifestAcf_ExtractsMetadataAndHandlesQuotes()
    {
        const string acf = """
            "AppState"
            {
                "appid"         "22380"
                "Universe"      "1"
                "name"          "Fallout: \"New Vegas\""
                "StateFlags"    "4"
                "installdir"    "Fallout New Vegas"
                "SizeOnDisk"    "9876543210"
                "buildid"       "1510068"
            }
            """;

        KeyValuesParseResult result = KeyValuesParser.Parse(acf);

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Root);
        Assert.Equal("AppState", result.Root.Key);
        Assert.True(result.Root.TryGetValue("appid", out string? appId));
        Assert.Equal("22380", appId);
        Assert.True(result.Root.TryGetValue("name", out string? name));
        Assert.Equal("Fallout: \"New Vegas\"", name);
        Assert.True(result.Root.TryGetValue("SizeOnDisk", out string? size));
        Assert.Equal("9876543210", size);
        Assert.True(result.Root.TryGetValue("buildid", out string? buildId));
        Assert.Equal("1510068", buildId);
    }

    [Fact]
    public void Parse_UnquotedTokensConditionalsAndDuplicateKeys_PreservesAllEntries()
    {
        const string vdf = """
            RootNode
            {
                key1 value1 [$WIN32]
                dup "first"
                dup "second"
                unescaped_path "D:\Games\Test"
            }
            """;

        KeyValuesParseResult result = KeyValuesParser.Parse(vdf);

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Root);
        Assert.True(result.Root.TryGetValue("key1", out string? val1));
        Assert.Equal("value1", val1);
        Assert.Equal(2, result.Root.GetChildren("dup").Count());
        Assert.True(result.Root.TryGetValue("unescaped_path", out string? rawPath));
        Assert.Equal(@"D:\Games\Test", rawPath);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   // only a comment")]
    [InlineData("\"AppState\" { \"name\" \"unterminated")]
    [InlineData("\"AppState\" { \"appid\" \"123\"")]
    [InlineData("}")]
    [InlineData("\"AppState\" { \"orphan_key\" }")]
    public void Parse_MalformedInput_ReturnsDiagnosticsWithoutThrowing(string malformed)
    {
        KeyValuesParseResult result = KeyValuesParser.Parse(malformed);

        Assert.False(result.Succeeded);
        Assert.NotEmpty(result.Diagnostics);
    }

    [Fact]
    public void Parse_ExcessiveNestingDepth_RejectsGracefully()
    {
        string deep = string.Concat(Enumerable.Repeat("\"a\" { ", KeyValuesParser.MaxNestingDepth + 5)) +
                      "\"leaf\" \"1\"" +
                      string.Concat(Enumerable.Repeat(" }", KeyValuesParser.MaxNestingDepth + 5));

        KeyValuesParseResult result = KeyValuesParser.Parse(deep);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("maximum depth", StringComparison.OrdinalIgnoreCase));
    }
}
