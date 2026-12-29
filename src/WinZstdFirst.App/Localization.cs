using System.Globalization;
using System.Text.Json;
using Avalonia.Markup.Xaml;
using WinZstdFirst.Core;

namespace WinZstdFirst.App;

/// <summary>
/// exe 안에 리소스로 들어 있는 번역 파일(Lang\xx.json)을 읽어 <see cref="L"/>에 넣는다.
/// 번역 파일은 { "한국어 원문": "번역문" } 꼴이다. 디스크에는 아무것도 꺼내지 않는다.
/// </summary>
internal static class Localization
{
    /// <summary>
    /// Windows 표시 언어를 따른다. 한국어면 번역표 없이 원문을 쓰고,
    /// 그 외 언어는 해당 언어 파일 → 없으면 영어 순서로 찾는다.
    /// 환경 변수 WINZSTD_LANG(예: en, ko)으로 강제할 수 있다(시험용).
    /// </summary>
    public static void Initialize()
    {
        try
        {
            string? forced = Environment.GetEnvironmentVariable("WINZSTD_LANG");
            string language = string.IsNullOrWhiteSpace(forced)
                ? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName
                : forced.Trim().ToLowerInvariant();

            if (language == "ko") return;
            L.Use(Load(language) ?? Load("en"));
        }
        catch
        {
            // 번역을 읽지 못하면 한국어로 뜬다.
        }
    }

    private static Dictionary<string, string>? Load(string language)
    {
        var assembly = typeof(Localization).Assembly;
        using var stream = assembly.GetManifestResourceStream($"WinZstdFirst.App.Lang.{language}.json");
        return stream is null ? null : JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
    }
}

/// <summary>XAML에서 쓰는 번역: <c>Text="{l:T '저장 위치'}"</c>. 창을 만들 때 한 번 번역된다.</summary>
public sealed class TExtension(string key) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(key);
}
