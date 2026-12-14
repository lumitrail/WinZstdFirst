using System.Diagnostics;
using System.IO.Pipes;
using System.Text;

namespace WinZstdFirst.App;

/// <summary>
/// 탐색기에서 여러 파일을 골라 우클릭 메뉴를 실행하면 파일마다 프로세스가 하나씩 뜬다.
/// 먼저 뜬 프로세스(주 인스턴스)가 이름 있는 파이프로 나머지의 경로를 모아 한 번에 처리한다.
/// 나머지 프로세스는 경로만 넘기고 바로 종료한다.
/// </summary>
internal static class SingleInstanceCollector
{
    /// <summary>마지막 경로를 받은 뒤 이 시간 동안 더 오지 않으면 수집을 끝낸다.</summary>
    private const int IdleMilliseconds = 700;
    private const int MaxCollectMilliseconds = 15_000;
    private const int ClientConnectTimeout = 2_000;

    /// <returns>주 인스턴스면 모은 전체 경로, 다른 인스턴스에 넘겼으면 null.</returns>
    public static IReadOnlyList<string>? Collect(string key, IReadOnlyList<string> paths)
    {
        var full = paths.Select(Path.GetFullPath).ToList();
        string name = $"WinZstdFirst.{key}.{Environment.UserName}.{Process.GetCurrentProcess().SessionId}"
            .Replace('\\', '_');

        for (int attempt = 0; attempt < 3; attempt++)
        {
            using var mutex = new Mutex(false, @"Local\" + name);
            bool owner;
            try
            {
                owner = mutex.WaitOne(0);
            }
            catch (AbandonedMutexException)
            {
                owner = true;
            }

            if (owner)
            {
                try
                {
                    return RunServer(name, full);
                }
                finally
                {
                    mutex.ReleaseMutex();
                }
            }

            if (TrySend(name, full)) return null;
            // 주 인스턴스가 막 수집을 끝낸 경우: 다시 시도해서 이번엔 직접 주 인스턴스가 된다.
        }

        return full; // 넘기지 못하면 혼자 처리
    }

    private static List<string> RunServer(string name, List<string> initial)
    {
        var paths = new List<string>(initial);
        var total = Stopwatch.StartNew();

        while (total.ElapsedMilliseconds < MaxCollectMilliseconds)
        {
            using var server = new NamedPipeServerStream(name, PipeDirection.In,
                NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            using var idle = new CancellationTokenSource(IdleMilliseconds);
            try
            {
                server.WaitForConnectionAsync(idle.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                using var reader = new StreamReader(server, Encoding.UTF8);
                while (reader.ReadLine() is { } line)
                    if (line.Length > 0) paths.Add(line);
            }
            catch (IOException)
            {
                // 클라이언트가 중간에 끊긴 경우: 받은 데까지만 쓴다.
            }
        }

        return paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool TrySend(string name, List<string> paths)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(ClientConnectTimeout);
            using var writer = new StreamWriter(client, new UTF8Encoding(false));
            foreach (var p in paths) writer.WriteLine(p);
            writer.Flush();
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
