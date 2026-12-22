using Microsoft.Extensions.Logging.Abstractions;
using STranslate.Core;
using STranslate.Plugin;

namespace STranslate.Tests;

public class InternationalizationTests
{
    [Fact]
    public void NewlyInstalledPluginLoadsMetadataWithoutXaml()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var languages = directory.CreateSubdirectory("Languages");
            File.WriteAllText(Path.Combine(languages.FullName, "en.json"),
                """{"Name":"Localized name","Description":"Localized description"}""");
            var plugin = new PluginMetaData { PluginDirectory = directory.FullName, Name = "Manifest name" };
            var i18n = new Internationalization(NullLogger<Internationalization>.Instance, null!);

            i18n.LoadInstalledPluginLanguages(plugin);

            Assert.Equal("Localized name", plugin.Name);
            Assert.Equal("Localized description", plugin.Description);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void MissingOrPartialTranslationFallsBackWithoutRetainingPreviousLanguage()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var languages = directory.CreateSubdirectory("Languages");
            File.WriteAllText(Path.Combine(directory.FullName, "plugin.json"),
                """{"Name":"Manifest name","Description":"Manifest description"}""");
            File.WriteAllText(Path.Combine(languages.FullName, "en.json"),
                """{"Name":"English name"}""");
            File.WriteAllText(Path.Combine(languages.FullName, "zh-cn.json"),
                """{"Name":"Chinese name","Description":"Chinese description"}""");
            File.WriteAllText(Path.Combine(languages.FullName, "ja.json"),
                """{"Description":"Japanese description"}""");
            var plugin = new PluginMetaData { PluginDirectory = directory.FullName };
            var i18n = new Internationalization(NullLogger<Internationalization>.Instance, null!);

            i18n.UpdatePluginMetadataTranslation(plugin, "zh-cn");
            Assert.Equal("Chinese name", plugin.Name);
            Assert.Equal("Chinese description", plugin.Description);

            i18n.UpdatePluginMetadataTranslation(plugin, "ja");
            Assert.Equal("English name", plugin.Name);
            Assert.Equal("Japanese description", plugin.Description);

            i18n.UpdatePluginMetadataTranslation(plugin, "ko");
            Assert.Equal("English name", plugin.Name);
            Assert.Equal("Manifest description", plugin.Description);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
