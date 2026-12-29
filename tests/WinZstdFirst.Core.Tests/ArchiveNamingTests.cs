namespace WinZstdFirst.Core.Tests;

public class ArchiveNamingTests
{
    [Theory]
    [InlineData(@"C:\x\data.tar.zst", "data")]
    [InlineData(@"C:\x\data.TAR.ZST", "data")]
    [InlineData(@"C:\x\data.tzst", "data")]
    [InlineData(@"C:\x\data.v1.tar.zst", "data.v1")]
    [InlineData(@"C:\x\data.zst", "data")]
    public void Base_name_strips_archive_extension(string path, string expected) =>
        Assert.Equal(expected, ArchiveNaming.GetArchiveBaseName(path));

    [Fact]
    public void Quick_extract_directory_is_sibling_named_folder() =>
        Assert.Equal(@"C:\x\data", ArchiveNaming.GetQuickExtractDirectory(@"C:\x\data.tar.zst"));

    [Fact]
    public void Quick_name_single_file_and_folder_and_multiple()
    {
        using var tmp = new TempDir();
        string file = tmp.WriteFile("parent/report.docx", "x");
        string file2 = tmp.WriteFile("parent/other.txt", "y");
        Directory.CreateDirectory(tmp.Combine("parent", "Photos"));

        Assert.Equal(tmp.Combine("parent", "report.tar.zst"), ArchiveNaming.GetQuickArchivePath([file]));
        Assert.Equal(tmp.Combine("parent", "Photos.tar.zst"), ArchiveNaming.GetQuickArchivePath([tmp.Combine("parent", "Photos")]));
        Assert.Equal(tmp.Combine("parent", "parent.tar.zst"), ArchiveNaming.GetQuickArchivePath([file, file2]));
    }

    [Fact]
    public void Quick_paths_follow_given_target_directory()
    {
        using var tmp = new TempDir();
        string file = tmp.WriteFile("parent/report.docx", "x");
        string file2 = tmp.WriteFile("parent/other.txt", "y");
        string target = tmp.Combine("backup");

        // 이름 규칙은 그대로이고 위치만 바뀐다.
        Assert.Equal(Path.Combine(target, "report.tar.zst"), ArchiveNaming.GetQuickArchivePath([file], target));
        Assert.Equal(Path.Combine(target, "parent.tar.zst"), ArchiveNaming.GetQuickArchivePath([file, file2], target));
        Assert.Equal(Path.Combine(target, "data"), ArchiveNaming.GetQuickExtractDirectory(@"C:\x\data.tar.zst", target));
    }

    [Fact]
    public void Unique_path_keeps_compound_extension()
    {
        using var tmp = new TempDir();
        string a = tmp.WriteFile("a.tar.zst", "x");
        Assert.Equal(tmp.Combine("a (2).tar.zst"), ArchiveNaming.GetUniquePath(a));
        tmp.WriteFile("a (2).tar.zst", "x");
        Assert.Equal(tmp.Combine("a (3).tar.zst"), ArchiveNaming.GetUniquePath(a));
    }

    [Theory]
    [InlineData("a/b/c.txt", EntryPathSanitizer.Result.Ok)]
    [InlineData("./a/b", EntryPathSanitizer.Result.Ok)]
    [InlineData("../a", EntryPathSanitizer.Result.Rejected)]
    [InlineData("a/../../b", EntryPathSanitizer.Result.Rejected)]
    [InlineData("a\\..\\..\\b", EntryPathSanitizer.Result.Rejected)]
    [InlineData("/etc/passwd", EntryPathSanitizer.Result.Modified)]
    [InlineData("nul", EntryPathSanitizer.Result.Modified)]
    [InlineData("C:/x", EntryPathSanitizer.Result.Modified)]
    [InlineData("", EntryPathSanitizer.Result.Rejected)]
    [InlineData("./", EntryPathSanitizer.Result.Rejected)]
    public void Sanitizer_classifies(string name, EntryPathSanitizer.Result expected) =>
        Assert.Equal(expected, EntryPathSanitizer.TrySanitize(name, out _));
}
