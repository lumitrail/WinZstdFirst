namespace WinZstdFirst.Core;

public enum HoistOutcome
{
    /// <summary>끌어올릴 것이 없다(안에 항목이 여러 개이거나, 하나뿐인 항목이 그 이름의 폴더가 아니다).</summary>
    NotApplicable,

    /// <summary>안쪽 폴더의 내용이 바깥 폴더 바로 아래로 올라왔다.</summary>
    Hoisted,

    /// <summary>옮기지 못했다(다른 프로그램이 잡고 있음 등). <see cref="HoistResult.Path"/>는 내용이 지금 있는 경로다.</summary>
    Failed,
}

public readonly record struct HoistResult(HoistOutcome Outcome, string Path);

/// <summary>
/// 압축 파일 이름으로 새 폴더를 만들어 풀었더니 그 안에 같은 이름의 폴더 하나만 있을 때, 겹친 폴더를 하나로 줄인다.
/// 예: <c>dir\data\data\*</c> → <c>dir\data\*</c>.
/// tar에는 목차가 없어서 최상위 항목이 하나인지는 다 풀어야 알 수 있다. 그래서 풀기 전에 정하지 않고 푼 뒤에 옮긴다.
/// 같은 드라이브 안의 폴더 이름 바꾸기라서 안에 든 파일 수와 상관없이 바로 끝난다.
/// </summary>
public static class SingleFolderHoist
{
    // 백신·색인 서비스가 방금 푼 파일을 잠깐 잡고 있을 수 있어서 몇 번 다시 시도한다(합쳐서 1.5초).
    private static readonly int[] RetryDelaysMs = [100, 200, 400, 800];

    /// <param name="wrapper">이번 작업이 새로 만든 폴더. 원래 있던 폴더를 넘기면 안 된다.</param>
    /// <param name="innerName">
    /// 안쪽 폴더가 이 이름일 때만 끌어올린다(대소문자 무시). 보통 압축 파일의 기본 이름이다.
    /// 바깥 폴더가 <c>data (2)</c>처럼 번호가 붙은 이름이어도 안쪽이 <c>data</c>면 끌어올려 <c>data (2)\*</c>가 된다.
    /// </param>
    public static async Task<HoistResult> TryHoistAsync(string wrapper, string innerName)
    {
        wrapper = Path.TrimEndingDirectorySeparator(Path.GetFullPath(wrapper));
        string? parent = Path.GetDirectoryName(wrapper);
        string? inner = FindOnlyDirectory(wrapper);
        if (parent is null || inner is null ||
            !string.Equals(Path.GetFileName(inner), innerName, StringComparison.OrdinalIgnoreCase))
            return new(HoistOutcome.NotApplicable, wrapper);

        // 안쪽 폴더를 바깥 폴더 자리에 놓는다: 안쪽 → 임시 이름, 빈 바깥 폴더 삭제, 임시 이름 → 바깥 폴더 자리.
        string temp = Path.Combine(parent, $"{Path.GetFileName(wrapper)}.{Guid.NewGuid():N}.tmp");

        if (!await RetryAsync(() => Directory.Move(inner, temp)))
            return new(HoistOutcome.Failed, inner);

        if (!await RetryAsync(() => Directory.Delete(wrapper)))
        {
            // 원래대로 되돌린다.
            return await RetryAsync(() => Directory.Move(temp, inner))
                ? new(HoistOutcome.Failed, inner)
                : new(HoistOutcome.Failed, temp);
        }

        return await RetryAsync(() => Directory.Move(temp, wrapper))
            ? new(HoistOutcome.Hoisted, wrapper)
            : new(HoistOutcome.Failed, temp);
    }

    /// <summary>폴더 안의 항목이 (링크가 아닌) 폴더 하나뿐이면 그 경로, 아니면 null.</summary>
    private static string? FindOnlyDirectory(string wrapper)
    {
        try
        {
            string? only = null;
            foreach (string entry in Directory.EnumerateFileSystemEntries(wrapper))
            {
                if (only is not null) return null;
                only = entry;
            }
            if (only is null) return null;

            var attributes = File.GetAttributes(only);
            bool plainDirectory = attributes.HasFlag(FileAttributes.Directory) && !attributes.HasFlag(FileAttributes.ReparsePoint);
            return plainDirectory ? only : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task<bool> RetryAsync(Action action)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                action();
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= RetryDelaysMs.Length) return false;
                await Task.Delay(RetryDelaysMs[attempt]).ConfigureAwait(false);
            }
        }
    }
}
