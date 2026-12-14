using System.Diagnostics;

namespace WinZstdFirst.App;

/// <summary>Windows 탐색기 열기 도우미.</summary>
internal static class Shell
{
    /// <param name="selectFile">true면 상위 폴더를 열고 해당 파일을 선택, false면 폴더 자체를 연다.</param>
    public static void Reveal(string path, bool selectFile)
    {
        try
        {
            // explorer.exe는 인자 파싱이 독특해서 ArgumentList 대신 직접 따옴표를 붙인다.
            string args = selectFile ? $"/select,\"{path}\"" : $"\"{path}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = false });
        }
        catch
        {
            // 탐색기를 못 열어도 치명적이지 않다.
        }
    }
}
