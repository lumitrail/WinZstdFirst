using System.IO.Pipes;
using System.Text;

namespace WinZstdFirst.App;

/// <summary>
/// 셸 확장 DLL이 넘겨주는 경로 목록을 읽는다.
/// DLL은 이름 있는 파이프를 만들고 exe를 <c>--paths-from-pipe &lt;이름&gt;</c>으로 실행한 뒤,
/// 고른 항목의 경로를 UTF-8로 한 줄에 하나씩 쓴다. 명령줄 길이 제한(약 32,000자) 때문에 파이프를 쓴다.
/// </summary>
internal static class ShellPipe
{
    private const int ConnectTimeoutMilliseconds = 5_000;

    /// <returns>읽은 경로 목록. 파이프에 연결하지 못하면 빈 목록.</returns>
    public static IReadOnlyList<string> ReadPaths(string pipeName)
    {
        var paths = new List<string>();
        try
        {
            // CurrentUserOnly: 파이프를 만든 쪽이 지금 사용자인지 확인한다.
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.In, PipeOptions.CurrentUserOnly);
            client.Connect(ConnectTimeoutMilliseconds);
            using var reader = new StreamReader(client, Encoding.UTF8);
            while (reader.ReadLine() is { } line)
                if (line.Length > 0) paths.Add(line);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            // 중간에 끊기면 받은 데까지만 쓴다. 하나도 못 받았으면 호출한 쪽이 오류로 처리한다.
        }
        return paths;
    }
}
