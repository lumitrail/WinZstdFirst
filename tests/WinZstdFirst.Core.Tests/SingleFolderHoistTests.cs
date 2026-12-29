using WinZstdFirst.Core;

namespace WinZstdFirst.Core.Tests;

public class SingleFolderHoistTests
{
    [Fact]
    public async Task Single_folder_with_same_name_replaces_wrapper()
    {
        using var tmp = new TempDir();
        tmp.WriteFile("Data/data/a.txt", "a"); // 대소문자만 다른 이름도 같은 이름으로 본다.
        tmp.WriteFile("Data/data/sub/b.txt", "b");

        var r = await SingleFolderHoist.TryHoistAsync(tmp.Combine("Data"), "Data");

        Assert.Equal(new HoistResult(HoistOutcome.Hoisted, tmp.Combine("Data")), r);
        Assert.Equal("a", File.ReadAllText(tmp.Combine("Data", "a.txt")));
        Assert.Equal("b", File.ReadAllText(tmp.Combine("Data", "sub", "b.txt")));
        Assert.Single(Directory.GetFileSystemEntries(tmp.Path)); // 임시 이름이 남지 않는다.
    }

    [Fact]
    public async Task Numbered_wrapper_keeps_its_own_place()
    {
        // "data"가 이미 있어서 "data (2)"에 풀었고 안에 "data" 하나뿐인 경우: "data (2)\*"가 된다.
        using var tmp = new TempDir();
        tmp.WriteFile("data/old.txt", "old");
        tmp.WriteFile("data (2)/data/new.txt", "new");

        var r = await SingleFolderHoist.TryHoistAsync(tmp.Combine("data (2)"), "data");

        Assert.Equal(new HoistResult(HoistOutcome.Hoisted, tmp.Combine("data (2)")), r);
        Assert.True(File.Exists(tmp.Combine("data (2)", "new.txt")));
        Assert.True(File.Exists(tmp.Combine("data", "old.txt")));
        Assert.Equal(2, Directory.GetFileSystemEntries(tmp.Path).Length);
    }

    [Fact]
    public async Task Other_name_several_items_or_single_file_are_left_alone()
    {
        using var tmp = new TempDir();
        tmp.WriteFile("backup/project/a.txt", "a");
        tmp.WriteFile("many/many/a.txt", "a");
        tmp.WriteFile("many/readme.txt", "r");
        tmp.WriteFile("onefile/onefile", "a");
        Directory.CreateDirectory(tmp.Combine("empty"));

        foreach (string name in new[] { "backup", "many", "onefile", "empty" })
        {
            var r = await SingleFolderHoist.TryHoistAsync(tmp.Combine(name), name);
            Assert.Equal(new HoistResult(HoistOutcome.NotApplicable, tmp.Combine(name)), r);
        }
        Assert.True(File.Exists(tmp.Combine("backup", "project", "a.txt")));
        Assert.True(File.Exists(tmp.Combine("many", "many", "a.txt")));
        Assert.True(File.Exists(tmp.Combine("onefile", "onefile")));
    }

    [Fact]
    public async Task Locked_folder_stays_where_it_is()
    {
        using var tmp = new TempDir();
        string file = tmp.WriteFile("data/data/a.txt", "a");

        HoistResult r;
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            r = await SingleFolderHoist.TryHoistAsync(tmp.Combine("data"), "data");

        Assert.Equal(new HoistResult(HoistOutcome.Failed, tmp.Combine("data", "data")), r);
        Assert.True(File.Exists(file));
        Assert.Single(Directory.GetFileSystemEntries(tmp.Path));
    }
}
