using System.Globalization;

namespace WinZstdFirst.App;

internal static class Format
{
    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < units.Length - 1)
        {
            v /= 1024;
            u++;
        }
        return u == 0 ? $"{bytes:N0} B" : v.ToString(v < 10 ? "0.##" : v < 100 ? "0.#" : "0", CultureInfo.CurrentCulture) + " " + units[u];
    }

    public static string Date(DateTimeOffset value) => value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);

    public static string Date(DateTime utc) => Date(new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)));

    public static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}시간 {t.Minutes}분"
        : t.TotalMinutes >= 1 ? $"{t.Minutes}분 {t.Seconds}초"
        : $"{Math.Max(1, (int)Math.Ceiling(t.TotalSeconds))}초";
}
