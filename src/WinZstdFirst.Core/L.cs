using System.Globalization;

namespace WinZstdFirst.Core;

/// <summary>
/// 다국어 번역기. <b>한국어 문장 자체가 키</b>다: <c>L.T("압축 완료")</c>.
/// 번역표가 없거나 그 문장이 번역표에 없으면 한국어 원문을 그대로 돌려준다.
/// 번역표를 어디서 읽을지는 호출하는 쪽(앱)이 정해서 <see cref="Use"/>로 넣어 준다.
/// 그래서 이 라이브러리는 UI나 파일 형식에 의존하지 않는다.
/// </summary>
public static class L
{
    private static IReadOnlyDictionary<string, string> s_translations = new Dictionary<string, string>();

    /// <summary>번역표(한국어 원문 → 번역문)를 정한다. null이면 한국어로 되돌린다. 시작할 때 한 번 호출한다.</summary>
    public static void Use(IReadOnlyDictionary<string, string>? translations) =>
        s_translations = translations ?? new Dictionary<string, string>();

    public static string T(string korean) =>
        s_translations.TryGetValue(korean, out string? translated) && translated.Length > 0 ? translated : korean;

    /// <summary>
    /// 값이 들어가는 문장. 문장 안의 {0}, {1}… 자리에 값을 넣는다(예: "항목 {0:N0}개"에 개수를 넘김).
    /// 번역문에서는 어순에 맞게 자리 순서를 바꿔도 된다.
    /// </summary>
    public static string T(string korean, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, T(korean), args);
}
