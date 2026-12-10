using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using ToppingEnhanced.App;
using ToppingEnhanced.Core.Storage;
using Xunit;

namespace ToppingEnhanced.Core.Tests;

public sealed class LocalizationTests
{
    [Fact]
    public void CompiledWpfDictionariesHaveIdenticalKeysAndFormatArguments()
    {
        var resources = new ResourceDictionary();
        L10n.Apply(resources, "en", CultureInfo.GetCultureInfo("ko-KR"));
        var english = Assert.Single(resources.MergedDictionaries);
        L10n.Apply(resources, "ko", CultureInfo.GetCultureInfo("en-US"));
        var korean = Assert.Single(resources.MergedDictionaries);
        Assert.Equal("Follow Windows", english["LanguageAuto"]);
        Assert.Equal("Windows 설정 따름", korean["LanguageAuto"]);
        var keys = english.Keys.Cast<string>().OrderBy(key => key).ToArray();
        Assert.Equal(keys, korean.Keys.Cast<string>().OrderBy(key => key));
        Assert.NotEmpty(keys);
        foreach (var key in keys)
        {
            var original = Assert.IsType<string>(english[key]);
            var translation = Assert.IsType<string>(korean[key]);
            Assert.False(string.IsNullOrWhiteSpace(original), key);
            Assert.False(string.IsNullOrWhiteSpace(translation), key);
            Assert.Equal(CompositeFormat.Parse(original).MinimumArgumentCount,
                CompositeFormat.Parse(translation).MinimumArgumentCount);
        }
        Assert.Equal("2 채널", L10n.Format("ChannelCount", 2));
    }

    [Theory]
    [InlineData(6, 6, 21, "en")]
    [InlineData(6, 6, 21, "ko")]
    [InlineData(12, 12, 33, "en")]
    [InlineData(12, 12, 33, "ko")]
    [InlineData(12, 8, 13, "en")]
    [InlineData(12, 8, 13, "ko")]
    public void PresetConfirmationUsesTheImportedWindowsNameBatchCount(int pairs, int provisioned, int expected, string language)
    {
        var directory = Directory.CreateTempSubdirectory("ToppingEnhancedPresetNames-");
        try
        {
            var preset = ChannelConfiguration.Default(pairs);
            if (provisioned < pairs) preset = preset with { ActiveVirtualSlots = [0, 6, 11] };
            string path = Path.Combine(directory.FullName, "preset.json");
            PortablePreset.Export(path, preset);
            var imported = PortablePreset.Import(path, ChannelConfiguration.Default(), out int importedPairs);
            var keys = PortablePreset.WindowsNameKeys(imported, importedPairs, provisioned);
            Assert.Equal(expected, keys.Length);
            L10n.Apply(new ResourceDictionary(), language, CultureInfo.InvariantCulture);
            string expectedText = language == "ko"
                ? $"프리셋의 엔드포인트 이름 {expected}개를 Windows 사운드 장치에도 적용하시겠습니까?"
                : $"Apply {expected} endpoint names from this preset to Windows sound devices as well?";
            Assert.Equal(expectedText, L10n.Format("ConfirmPresetNames", keys.Length));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(null, "ko-KR", "ko")]
    [InlineData(null, "en-US", "en")]
    [InlineData(null, "ja-JP", "en")]
    [InlineData(null, null, "en")]
    [InlineData("auto", "ko", "ko")]
    [InlineData("auto", "ko-KR", "ko")]
    [InlineData("auto", "en", "en")]
    [InlineData("auto", "en-US", "en")]
    [InlineData("auto", "ja-JP", "en")]
    [InlineData("auto", "zh-CN", "en")]
    [InlineData("auto", "de-DE", "en")]
    [InlineData("auto", "fr-FR", "en")]
    [InlineData("auto", "es-ES", "en")]
    [InlineData("auto", "", "en")]
    [InlineData("auto", null, "en")]
    [InlineData("", "", "en")]
    [InlineData("en", "ko-KR", "en")]
    [InlineData("ko", "en-US", "ko")]
    public void ResolvesSystemLanguageAndExplicitOverrides(string? preference, string? culture, string expected)
    {
        Assert.Equal(expected, L10n.Resolve(preference, culture is null ? null : CultureInfo.GetCultureInfo(culture)));
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("en")]
    [InlineData("ko")]
    public void PersistsLanguageAndLoadsLegacyConfigurations(string language)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var store = new ChannelConfigStore(directory.FullName);
            Assert.Equal("auto", store.Load().Language);
            store.Save(store.Load() with { Language = language });
            Assert.Equal(language, new ChannelConfigStore(directory.FullName).Load().Language);
            string path = Path.Combine(directory.FullName, "channel-config.json");
            var saved = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            Assert.Equal(language, saved["Language"]!.GetValue<string>());
            saved.Remove("Language");
            File.WriteAllText(path, saved.ToJsonString());
            Assert.Equal("auto", store.Load().Language);
        }
        finally { directory.Delete(recursive: true); }
    }
}
