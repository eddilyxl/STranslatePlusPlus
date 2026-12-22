using System.IO;
using STranslate.Core;

namespace STranslate.Tests;

public sealed class StorageBaseTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "STranslate.StorageTests", Guid.NewGuid().ToString("N"));
    private string SettingsPath => Path.Combine(_directory, "Settings.json");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavedPreferencesSurviveANewStorageInstance(bool asynchronous)
    {
        var storage = new StorageBase<Preferences>(SettingsPath);
        var settings = storage.Load();
        settings.InlineDictionaryEnabled = true;
        settings.InlineDictionaryAccent = InlineDictionaryAccentMode.American;
        settings.InlineDictionaryResumeBehavior = InlineDictionaryResumeMode.Restart;
        settings.InlineDictionaryFontSize = 13;
        settings.InlineDictionaryTranslationServiceId = "test-translator";
        await SaveAsync(storage, asynchronous);

        settings.InlineDictionaryFontSize = 10;
        await SaveAsync(storage, asynchronous);
        var restored = await new StorageBase<Preferences>(SettingsPath).LoadAsync();

        Assert.True(restored.InlineDictionaryEnabled);
        Assert.Equal(InlineDictionaryAccentMode.American, restored.InlineDictionaryAccent);
        Assert.Equal(InlineDictionaryResumeMode.Restart, restored.InlineDictionaryResumeBehavior);
        Assert.Equal(10, restored.InlineDictionaryFontSize);
        Assert.Equal("test-translator", restored.InlineDictionaryTranslationServiceId);
        Assert.False(File.Exists(SettingsPath + ".tmp"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CorruptPrimaryRecoversLastValidBackup(bool asynchronous)
    {
        var storage = new StorageBase<Preferences>(SettingsPath);
        var settings = storage.Load();
        settings.InlineDictionaryEnabled = true;
        storage.Save();
        settings.InlineDictionaryEnabled = false;
        storage.Save();
        await File.WriteAllTextAsync(SettingsPath, "{truncated");

        var reloaded = new StorageBase<Preferences>(SettingsPath);
        var restored = asynchronous ? await reloaded.LoadAsync() : reloaded.Load();

        Assert.True(restored.InlineDictionaryEnabled);
        Assert.True(new StorageBase<Preferences>(SettingsPath).Load().InlineDictionaryEnabled);
    }

    [Fact]
    public async Task AsyncSaveReplacesLongerAbandonedTemporaryFile()
    {
        var storage = new StorageBase<Preferences>(SettingsPath);
        storage.Load().InlineDictionaryEnabled = true;
        await File.WriteAllTextAsync(SettingsPath + ".tmp", new string('x', 100000));

        await storage.SaveAsync();

        Assert.True(new StorageBase<Preferences>(SettingsPath).Load().InlineDictionaryEnabled);
        Assert.False(File.Exists(SettingsPath + ".tmp"));
    }

    private static Task SaveAsync(StorageBase<Preferences> storage, bool asynchronous)
    {
        if (asynchronous) return storage.SaveAsync();
        storage.Save();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task ConcurrentSavesLeaveACompleteSettingsFile()
    {
        var storage = new StorageBase<Preferences>(SettingsPath);
        var serviceId = new string('x', 1024 * 1024);
        storage.Load().InlineDictionaryTranslationServiceId = serviceId;

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => storage.SaveAsync()));

        Assert.Equal(serviceId, new StorageBase<Preferences>(SettingsPath).Load().InlineDictionaryTranslationServiceId);
        Assert.False(File.Exists(SettingsPath + ".tmp"));
    }

    [Fact]
    public void DataDirectoryUsesRoamingAfterPortableConfigurationIsMigrated()
    {
        var portable = Path.Combine(_directory, "PortableConfig");
        var roaming = Path.Combine(_directory, "RoamingConfig");

        Assert.Equal(portable, DataLocation.ResolveDataPath(portable, roaming));
        Directory.CreateDirectory(roaming);
        Assert.Equal(roaming, DataLocation.ResolveDataPath(portable, roaming));
        Directory.CreateDirectory(portable);
        Assert.Equal(portable, DataLocation.ResolveDataPath(portable, roaming));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    public sealed class Preferences
    {
        public bool InlineDictionaryEnabled { get; set; }
        public InlineDictionaryAccentMode InlineDictionaryAccent { get; set; }
        public InlineDictionaryResumeMode InlineDictionaryResumeBehavior { get; set; }
        public int InlineDictionaryFontSize { get; set; }
        public string InlineDictionaryTranslationServiceId { get; set; } = "";
    }
}
