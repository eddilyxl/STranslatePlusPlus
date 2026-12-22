using STranslate.Core;
using STranslate.Plugin;

namespace STranslate.Tests;

public class PluginSettingsMigrationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DuplicatePluginKeepsSettingsFromBothInstallationLocations(bool selectedIsPreinstalled)
    {
        var settings = Directory.CreateTempSubdirectory();
        try
        {
            const string assemblyName = "STranslate.Plugin.Tts.AzureSpeech";
            var pluginId = Guid.NewGuid().ToString("N");
            var previousPath = settings.CreateSubdirectory(selectedIsPreinstalled ? $"{assemblyName}_{pluginId}" : assemblyName);
            var selectedPath = settings.CreateSubdirectory(selectedIsPreinstalled ? assemblyName : $"{assemblyName}_{pluginId}");
            var previousServiceFile = $"{Guid.NewGuid():N}.json";
            var currentServiceFile = $"{Guid.NewGuid():N}.json";
            File.WriteAllText(Path.Combine(previousPath.FullName, previousServiceFile), """{"volume":10}""");
            File.WriteAllText(Path.Combine(previousPath.FullName, currentServiceFile), """{"volume":20}""");
            File.WriteAllText(Path.Combine(selectedPath.FullName, currentServiceFile), """{"volume":30}""");
            var selected = new PluginMetaData
            {
                PluginID = pluginId,
                AssemblyName = assemblyName,
                IsPrePlugin = selectedIsPreinstalled,
                PluginSettingsDirectoryPath = selectedPath.FullName
            };
            var previous = new PluginMetaData
            {
                PluginID = pluginId,
                ExecuteFileName = assemblyName + ".dll",
                IsPrePlugin = !selectedIsPreinstalled
            };

            PluginManager.ImportDuplicateServiceSettings(selected, previous, settings.FullName);
            PluginManager.ImportDuplicateServiceSettings(selected, previous, settings.FullName);

            Assert.Equal("""{"volume":10}""", File.ReadAllText(Path.Combine(selectedPath.FullName, previousServiceFile)));
            Assert.Equal("""{"volume":30}""", File.ReadAllText(Path.Combine(selectedPath.FullName, currentServiceFile)));
            Assert.True(File.Exists(Path.Combine(previousPath.FullName, previousServiceFile)));
        }
        finally
        {
            settings.Delete(recursive: true);
        }
    }
}
