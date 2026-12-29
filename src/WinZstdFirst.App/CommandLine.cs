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
///
/// 동사 뒤에 올 수 있는 옵션(셸 확장 DLL이 쓴다):
///   --to &lt;폴더&gt;                결과를 놓을 폴더(드래그 앤 드롭의 "여기에"). compress, compress-quick, extract-quick에 적용.
///   --subfolder                 extract-quick --to와 함께: 그 폴더 아래에 압축 파일 이름의 폴더를 만들어 푼다.
///   --paths-from-pipe &lt;이름&gt;   경로 목록을 명령줄 대신 이름 있는 파이프에서 읽는다(<see cref="ShellPipe"/>).
/// </summary>
internal sealed record StartupCommand(Verb Verb, IReadOnlyList<string> Paths, string? Message = null)
{
    public static readonly StartupCommand Home = new(Verb.Home, []);

    /// <summary>결과를 놓을 폴더. null이면 원본(압축 파일) 옆.</summary>
    public string? TargetDirectory { get; init; }

    public bool Subfolder { get; init; }

    /// <summary>경로 목록을 읽을 파이프 이름. Program.Main이 읽어서 <see cref="Paths"/>에 채운다.</summary>
    public string? PipeName { get; init; }

    public static StartupCommand Parse(string[] args)
    {
        if (args.Length == 0) return Home;

        string first = args[0].ToLowerInvariant();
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
            // 동사 없이 경로만 온 경우. 폴더는 이름이 .zst로 끝나도 압축 파일이 아니다.
            if (args.Length == 1 && ArchiveNaming.IsArchivePath(args[0]) && !Directory.Exists(args[0])) return new(Verb.Open, args);
            return new(Verb.Compress, args);
        }

        var paths = new List<string>();
        string? target = null, pipe = null;
        bool subfolder = false;
        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--to" when i + 1 < args.Length:
                    target = args[++i];
                    break;
                case "--paths-from-pipe" when i + 1 < args.Length:
                    pipe = args[++i];
                    break;
                case "--subfolder":
                    subfolder = true;
                    break;
                default:
                    paths.Add(args[i]);
                    break;
            }
        }

        bool needsPaths = verb is not (Verb.Register or Verb.Unregister);
        if (needsPaths && paths.Count == 0 && pipe is null)
            return Home with { Message = L.T("'{0}' 명령에 경로가 없습니다.", first) };

        return new(verb.Value, paths) { TargetDirectory = target, Subfolder = subfolder, PipeName = pipe };
    }
}
