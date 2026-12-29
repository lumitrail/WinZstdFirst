using WinZstdFirst.Core;

namespace WinZstdFirst.App;

internal enum Verb
{
    Home,
    Compress,
    CompressQuick,
    Extract,
    ExtractQuick,
    Open,
    Register,
    Unregister,
}

/// <summary>
/// 실행 인자. 탐색기 우클릭 메뉴는 아래 형식으로 실행한다.
///   WinZstdFirst.exe compress|compress-quick &lt;경로...&gt;
///   WinZstdFirst.exe extract|extract-quick|open &lt;아카이브&gt;
///   WinZstdFirst.exe register|unregister
/// 동사 없이 경로만 오면(exe에 끌어다 놓기, "연결 프로그램") 아카이브 1개는 열기, 그 외는 압축 창.
/// </summary>
internal sealed record StartupCommand(Verb Verb, IReadOnlyList<string> Paths, string? Message = null)
{
    public static readonly StartupCommand Home = new(Verb.Home, []);

    public static StartupCommand Parse(string[] args)
    {
        if (args.Length == 0) return Home;

        string first = args[0].ToLowerInvariant();
        var rest = args.Skip(1).ToArray();
        Verb? verb = first switch
        {
            "compress" => Verb.Compress,
            "compress-quick" => Verb.CompressQuick,
            "extract" => Verb.Extract,
            "extract-quick" => Verb.ExtractQuick,
            "open" => Verb.Open,
            "register" => Verb.Register,
            "unregister" => Verb.Unregister,
            _ => null,
        };

        if (verb is null)
        {
            // 동사 없이 경로만 온 경우
            if (args.Length == 1 && ArchiveNaming.IsArchivePath(args[0])) return new(Verb.Open, args);
            return new(Verb.Compress, args);
        }

        bool needsPaths = verb is not (Verb.Register or Verb.Unregister);
        if (needsPaths && rest.Length == 0)
            return Home with { Message = L.T("'{0}' 명령에 경로가 없습니다.", first) };

        return new(verb.Value, rest);
    }
}
