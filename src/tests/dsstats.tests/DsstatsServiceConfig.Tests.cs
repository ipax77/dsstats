using dsstats.service.Models;
using dsstats.service.Services;
using System.Text.Json;

namespace dsstats.tests;

[TestClass]
public sealed class DsstatsServiceConfigTests
{
    [TestMethod]
    public void ReadConfig_LoadsDirectAppOptions()
    {
        var appGuid = Guid.NewGuid();
        var config = DsstatsConfigLoader.ReadConfig($$"""
            {
              "ConfigVersion": 3,
              "AppGuid": "{{appGuid}}",
              "CPUCores": 4,
              "AutoDecode": false
            }
            """);

        Assert.IsNotNull(config);
        Assert.AreEqual(3, config.ConfigVersion);
        Assert.AreEqual(appGuid, config.AppGuid);
        Assert.AreEqual(4, config.CPUCores);
        Assert.IsFalse(config.AutoDecode);
    }

    [TestMethod]
    public void ReadConfig_LoadsWrappedAppOptions()
    {
        var appGuid = Guid.NewGuid();
        var config = DsstatsConfigLoader.ReadConfig($$"""
            {
              "AppOptions": {
                "ConfigVersion": 2,
                "AppGuid": "{{appGuid}}",
                "UploadCredential": false
              }
            }
            """);

        Assert.IsNotNull(config);
        Assert.AreEqual(2, config.ConfigVersion);
        Assert.AreEqual(appGuid, config.AppGuid);
        Assert.IsFalse(config.UploadCredential);
    }

    [TestMethod]
    public async Task Load_PrefersHighestConfigVersionAndMigratesToStableConfig()
    {
        var root = CreateTempDirectory();
        var appFolder = Path.Combine(root, "programdata");
        var legacyFolder = Path.Combine(root, "legacy");
        Directory.CreateDirectory(appFolder);
        Directory.CreateDirectory(legacyFolder);

        try
        {
            var oldGuid = Guid.NewGuid();
            var newGuid = Guid.NewGuid();
            await File.WriteAllTextAsync(
                Path.Combine(legacyFolder, "workerconfig.json"),
                $$"""
                {
                  "AppOptions": {
                    "ConfigVersion": 2,
                    "AppGuid": "{{oldGuid}}",
                    "CPUCores": 1
                  }
                }
                """);
            await File.WriteAllTextAsync(
                Path.Combine(legacyFolder, "workerconfig3.json"),
                $$"""
                {
                  "ConfigVersion": 3,
                  "AppGuid": "{{newGuid}}",
                  "CPUCores": 3
                }
                """);

            var result = await DsstatsConfigLoader.Load(appFolder, [legacyFolder]);

            Assert.AreEqual(3, result.Options.ConfigVersion);
            Assert.AreEqual(newGuid, result.Options.AppGuid);
            Assert.AreEqual(3, result.Options.CPUCores);
            Assert.AreEqual(Path.Combine(appFolder, "workerconfig.json"), result.StableConfigPath);
            Assert.IsTrue(File.Exists(result.StableConfigPath));

            var stableConfig = JsonSerializer.Deserialize<AppOptions>(
                await File.ReadAllTextAsync(result.StableConfigPath));
            Assert.IsNotNull(stableConfig);
            Assert.AreEqual(newGuid, stableConfig.AppGuid);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public async Task Load_CreatesDefaultStableConfigWhenNoConfigExists()
    {
        var root = CreateTempDirectory();
        var appFolder = Path.Combine(root, "programdata");

        try
        {
            var result = await DsstatsConfigLoader.Load(appFolder, []);

            Assert.IsTrue(result.CreatedDefault);
            Assert.AreEqual(0, result.ParsedConfigCount);
            Assert.IsTrue(File.Exists(result.StableConfigPath));
            Assert.AreEqual(3, result.Options.ConfigVersion);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public async Task DiscoverReplayPaths_FiltersIgnoredAndExistingReplays()
    {
        var root = CreateTempDirectory();
        var replayFolder = Path.Combine(root, "Replays");
        Directory.CreateDirectory(replayFolder);

        try
        {
            var newestIgnored = CreateReplay(replayFolder, "Direct Strike (5).SC2Replay", DateTime.UtcNow.AddMinutes(5));
            var existing = CreateReplay(replayFolder, "Direct Strike (4).SC2Replay", DateTime.UtcNow.AddMinutes(4));
            var expectedNewest = CreateReplay(replayFolder, "Direct Strike (3).SC2Replay", DateTime.UtcNow.AddMinutes(3));
            var expectedOldest = CreateReplay(replayFolder, "Direct Strike (2).SC2Replay", DateTime.UtcNow.AddMinutes(2));
            _ = CreateReplay(replayFolder, "Other Map.SC2Replay", DateTime.UtcNow.AddMinutes(10));
            _ = CreateReplay(replayFolder, "Direct Strike (1).SC2Replay", DateTime.UtcNow.AddMinutes(1));

            AppOptions config = new()
            {
                IgnoreReplays = [newestIgnored.ToUpperInvariant()],
                Sc2Profiles =
                [
                    new()
                    {
                        Folder = replayFolder,
                        PlayerId = new(1, 1, 1)
                    }
                ]
            };

            var result = await DsstatsService.DiscoverReplayPaths(
                config,
                2,
                (paths, _) => Task.FromResult(paths
                    .Where(path => string.Equals(path, existing, StringComparison.OrdinalIgnoreCase))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase)),
                CancellationToken.None);

            CollectionAssert.AreEqual(
                new[] { expectedNewest, expectedOldest },
                result.ReplayPaths.ToArray());
            Assert.AreEqual(1, result.ReplayFolderCount);
            Assert.AreEqual(5, result.ScannedReplayCount);
            Assert.AreEqual(1, result.IgnoredReplayCount);
            Assert.AreEqual(1, result.ExistingReplayCount);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    [DataRow("{\"UploadCredential\":false,")]
    [DataRow("[]")]
    [DataRow("{\"IgnoreProfiles\":null}")]
    [DataRow("{}")]
    [DataRow("""{"Sc2Profiles":[]}""")]
    [DataRow("""{"AppOptions":{"ActiveProfiles":[],"Unrecognized":true}}""")]
    [DataRow("""{"UploadCredential":false,"uploadCredential":true}""")]
    public async Task InvalidStableConfigRemainsUntouched(string contents)
    {
        var root = CreateTempDirectory();
        try
        {
            var path = Path.Combine(root, "workerconfig.json");
            await File.WriteAllTextAsync(path, contents);
            await File.WriteAllTextAsync(Path.Combine(root, "workerconfig3.json"), """{"UploadCredential":true}""");
            await Assert.ThrowsAsync<InvalidDataException>(() => DsstatsConfigLoader.Load(root, []));
            Assert.AreEqual(contents, await File.ReadAllTextAsync(path));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    [DataRow("""{"CPUCores":2}""")]
    [DataRow("""{"appOptions":{"AutoDecode":true}}""")]
    public async Task PartialSettingsWithoutExplicitConsentStayLocal(string json)
    {
        var root = CreateTempDirectory();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "workerconfig.json"), json);
            var first = await DsstatsConfigLoader.Load(root, []);
            var second = await DsstatsConfigLoader.Load(root, []);
            Assert.IsFalse(first.Options.UploadCredential);
            Assert.IsFalse(second.Options.UploadCredential);
            Assert.AreEqual(first.Options.AppGuid, second.Options.AppGuid);
            Assert.IsTrue(DsstatsConfigLoader.ReadConfig("""{"UploadCredential":true}""")!.UploadCredential);
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task PartialSettingsReceiveOneStableIdentity()
    {
        var root = CreateTempDirectory();
        try
        {
            var path = Path.Combine(root, "workerconfig.json");
            await File.WriteAllTextAsync(path, """{"AppOptions":{"UploadCredential":false,"Extra":"keep"}}""");
            var first = await DsstatsConfigLoader.Load(root, []);
            var second = await DsstatsConfigLoader.Load(root, []);
            Assert.AreEqual(first.Options.AppGuid, second.Options.AppGuid);
            Assert.IsFalse(second.Options.UploadCredential);
            StringAssert.Contains(await File.ReadAllTextAsync(path), "keep");
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task MachineConfigPreservesOptOutAndCustomPathsAgainstNewerLegacyFiles()
    {
        var root = CreateTempDirectory();
        try
        {
            var path = Path.Combine(root, "workerconfig.json");
            var contents = """{"AppGuid":"4ce20d69-47d1-48cb-a703-30e2e8311983","uploadCredential":false,"Sc2Directories":["D:\\SC2"],"CustomFolders":["C:\\Archive"]}""";
            await File.WriteAllTextAsync(path, contents);
            await File.WriteAllTextAsync(Path.Combine(root, "workerconfig3.json"), """{"ConfigVersion":4,"UploadCredential":true}""");
            var result = await DsstatsConfigLoader.Load(root, []);
            Assert.IsFalse(result.Options.UploadCredential);
            Assert.AreEqual(@"D:\SC2", result.Options.Sc2Directories.Single());
            Assert.AreEqual(@"C:\Archive", result.Options.CustomFolders.Single());
            Assert.AreEqual(contents, await File.ReadAllTextAsync(path));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task ServiceFiltersIgnoredProfilesEvenUnderOverlappingManualRoots()
    {
        var root = CreateTempDirectory();
        try
        {
            var first = Directory.CreateDirectory(Path.Combine(root, "1-S2-1-123", "Replays", "Multiplayer")).FullName;
            var second = Directory.CreateDirectory(Path.Combine(root, "2-S2-1-123", "Replays", "Multiplayer")).FullName;
            var expected = CreateReplay(first, "Direct Strike.SC2Replay", DateTime.UtcNow);
            CreateReplay(second, "Direct Strike.SC2Replay", DateTime.UtcNow);
            var config = new AppOptions
            {
                Sc2Profiles =
                [
                    new() { Name = "Active", Folder = first, PlayerId = new(123, 1, 1) },
                    new() { Name = "Active", Folder = first, PlayerId = new(123, 1, 1) },
                    new() { Name = "Ignored", Folder = second, PlayerId = new(123, 1, 2) }
                ],
                IgnoreProfiles = [new() { PlayerId = new(123, 1, 2) }],
                CustomFolders = [root, root + Path.DirectorySeparatorChar]
            };
            var result = await DsstatsService.DiscoverReplayPaths(config, 10,
                (_, _) => Task.FromResult(new HashSet<string>()), CancellationToken.None);
            Assert.AreEqual(expected, result.ReplayPaths.Single());
            Assert.AreEqual(1, result.ScannedReplayCount);
            Assert.AreEqual(1, DsstatsService.GetToonIds(config).Single().Region);
            Assert.AreEqual("Active", DsstatsService.GetUploadProfiles(config).Single().Name);
        }
        finally { Directory.Delete(root, true); }
    }

    private static string CreateReplay(string folder, string fileName, DateTime creationTimeUtc)
    {
        var path = Path.Combine(folder, fileName);
        File.WriteAllText(path, string.Empty);
        File.SetCreationTimeUtc(path, creationTimeUtc);
        File.SetLastWriteTimeUtc(path, creationTimeUtc);
        return path;
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "dsstats-service-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
