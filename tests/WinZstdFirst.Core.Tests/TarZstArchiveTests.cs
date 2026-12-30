using System.Formats.Tar;
using ZstdSharp;

namespace WinZstdFirst.Core.Tests;

public class TarZstArchiveTests
{
    private static byte[] RandomBytes(int size, int seed)
    {
        var b = new byte[size];
        new Random(seed).NextBytes(b);
        return b;
    }

    private static void AssertDirectoriesEqual(string expected, string actual)
    {
        var e = Directory.GetFiles(expected, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(expected, p)).Order().ToArray();
        var a = Directory.GetFiles(actual, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(actual, p)).Order().ToArray();
        Assert.Equal(e, a);
        foreach (var rel in e)
            Assert.Equal(File.ReadAllBytes(Path.Combine(expected, rel)), File.ReadAllBytes(Path.Combine(actual, rel)));
    }

    [Fact]
    public async Task Folder_roundtrip_preserves_content_and_empty_dirs()
    {
        using var tmp = new TempDir();
        tmp.WriteFile("src/Data/a.txt", "hello");
        tmp.WriteFile("src/Data/한글 파일.txt", "유니코드");
        tmp.WriteFile("src/Data/sub/big.bin", RandomBytes(3_000_000, 1));
        Directory.CreateDirectory(tmp.Combine("src", "Data", "empty"));

        string archive = tmp.Combine("out.tar.zst");
        var result = await TarZstArchive.CompressAsync([tmp.Combine("src", "Data")], archive);
        Assert.Equal(3, result.FileCount);
        Assert.True(File.Exists(archive));

        var extracted = await TarZstArchive.ExtractAsync(archive, tmp.Combine("dst"));
        Assert.Equal(3, extracted.FileCount);
        AssertDirectoriesEqual(tmp.Combine("src"), tmp.Combine("dst"));
        Assert.True(Directory.Exists(tmp.Combine("dst", "Data", "empty")));
    }

    [Fact]
    public async Task Output_is_standard_zstd_tar_readable_by_other_tools()
    {
        using var tmp = new TempDir();
        string file = tmp.WriteFile("a.txt", "standard");
        string archive = tmp.Combine("a.tar.zst");
        await TarZstArchive.CompressAsync([file], archive);

        // ZstdSharp + System.Formats.Tar 로 직접 읽어서 표준 형식인지 확인
        await using var fs = File.OpenRead(archive);
        await using var z = new DecompressionStream(fs);
        await using var reader = new TarReader(z);
        var entry = await reader.GetNextEntryAsync(copyData: true);
        Assert.NotNull(entry);
        Assert.Equal("a.txt", entry.Name);
        using var sr = new StreamReader(entry.DataStream!);
        Assert.Equal("standard", await sr.ReadToEndAsync());
    }

    [Fact]
    public async Task Truncated_archive_is_detected()
    {
        using var tmp = new TempDir();
        string file = tmp.WriteFile("a.bin", RandomBytes(1_000_000, 7));
        string archive = tmp.Combine("a.tar.zst");
        await TarZstArchive.CompressAsync([file], archive);

        var bytes = File.ReadAllBytes(archive);
        File.WriteAllBytes(archive, bytes[..(bytes.Length / 2)]);

        var ex = await Assert.ThrowsAsync<ArchiveException>(() => TarZstArchive.ExtractAsync(archive, tmp.Combine("dst")));
        Assert.Equal(ArchiveErrorKind.CorruptArchive, ex.Kind);
    }

    // 구조(zstd 블록, tar 헤더)는 멀쩡하고 내용이나 끝부분만 달라진 경우. zstd 체크섬까지 읽어야 알 수 있다.
    // 무작위 데이터는 압축되지 않아 원본 바이트 그대로 들어가므로, 가운데 바이트를 바꿔도 해독 오류가 나지 않는다.
    [Theory]
    [InlineData("middle")]    // 파일 내용 1바이트
    [InlineData("checksum")]  // 맨 끝의 체크섬 4바이트 중 하나
    [InlineData("cut-tail")]  // 끝 1바이트가 잘림
    [InlineData("garbage")]   // 뒤에 다른 데이터가 붙음
    public async Task Damaged_content_is_detected_by_checksum(string damage)
    {
        using var tmp = new TempDir();
        string file = tmp.WriteFile("a.bin", RandomBytes(1_000_000, 7));
        string archive = tmp.Combine("a.tar.zst");
        await TarZstArchive.CompressAsync([file], archive);

        byte[] bytes = File.ReadAllBytes(archive);
        switch (damage)
        {
            case "middle": bytes[bytes.Length / 2] ^= 1; break;
            case "checksum": bytes[^1] ^= 1; break;
            case "cut-tail": bytes = bytes[..^1]; break;
            case "garbage": bytes = [.. bytes, .. new byte[16]]; break;
        }
        File.WriteAllBytes(archive, bytes);

        var ex = await Assert.ThrowsAsync<ArchiveException>(() => TarZstArchive.ExtractAsync(archive, tmp.Combine("dst")));
        Assert.Equal(ArchiveErrorKind.CorruptArchive, ex.Kind);
        Assert.Equal(archive, ex.Path);
        // 이미 푼 파일은 남긴다(어느 파일이 깨졌는지 알 수 없으므로 지우지 않는다).
        Assert.True(File.Exists(tmp.Combine("dst", "a.bin")));

        ex = await Assert.ThrowsAsync<ArchiveException>(async () =>
        {
            await foreach (var _ in TarZstArchive.ListAsync(archive)) { }
        });
        Assert.Equal(ArchiveErrorKind.CorruptArchive, ex.Kind);
    }

    [Fact]
    public async Task Damaged_plain_zst_is_detected_and_output_removed()
    {
        using var tmp = new TempDir();
        string archive = tmp.Combine("data.bin.zst");
        using (var fs = File.Create(archive))
        using (var z = new CompressionStream(fs, 3))
        {
            z.SetParameter(ZstdSharp.Unsafe.ZSTD_cParameter.ZSTD_c_checksumFlag, 1);
            z.Write(RandomBytes(500_000, 3));
        }
        byte[] bytes = File.ReadAllBytes(archive);
        bytes[bytes.Length / 2] ^= 1;
        File.WriteAllBytes(archive, bytes);

        var ex = await Assert.ThrowsAsync<ArchiveException>(() => TarZstArchive.ExtractAsync(archive, tmp.Combine("dst")));
        Assert.Equal(ArchiveErrorKind.CorruptArchive, ex.Kind);
        // 결과가 파일 하나뿐이라 깨진 것이 그 파일임이 확실하다. 남기지 않는다.
        Assert.False(File.Exists(tmp.Combine("dst", "data.bin")));
    }

    // 덮어쓰기는 되돌릴 수 없으므로, 첫 덮어쓰기 전에 아카이브를 먼저 검사한다. 손상이면 기존 파일은 그대로 남아야 한다.
    [Fact]
    public async Task Damaged_archive_does_not_overwrite_existing_files()
    {
        using var tmp = new TempDir();
        byte[] a = RandomBytes(300_000, 1), b = RandomBytes(300_000, 2);
        tmp.WriteFile("src/a.bin", a);
        tmp.WriteFile("src/b.bin", b);
        string archive = tmp.Combine("src.tar.zst");
        await TarZstArchive.CompressAsync([tmp.Combine("src")], archive);
        byte[] good = File.ReadAllBytes(archive);

        string existing = tmp.WriteFile("dst/src/b.bin", "old");
        var overwrite = new ExtractOptions { DefaultConflictAction = ConflictAction.Overwrite };

        // a.bin의 내용 안쪽(앞 1/4 지점)을 바꾼다. b.bin 자체는 멀쩡하지만 어느 파일이 깨졌는지는 알 수 없다.
        byte[] bad = (byte[])good.Clone();
        bad[bad.Length / 4] ^= 1;
        File.WriteAllBytes(archive, bad);

        var ex = await Assert.ThrowsAsync<ArchiveException>(() => TarZstArchive.ExtractAsync(archive, tmp.Combine("dst"), overwrite));
        Assert.Equal(ArchiveErrorKind.CorruptArchive, ex.Kind);
        Assert.Equal("old", File.ReadAllText(existing));

        // 멀쩡한 아카이브는 검사를 통과하고 덮어쓴다. 진행률은 검사한 만큼 전체가 늘어나고 끝에서 꽉 찬다.
        File.WriteAllBytes(archive, good);
        var reports = new List<ArchiveProgress>();
        var r = await TarZstArchive.ExtractAsync(archive, tmp.Combine("dst"), overwrite, null, new SyncProgress(reports.Add));
        Assert.Equal(2, r.FileCount);
        Assert.Equal(a, File.ReadAllBytes(tmp.Combine("dst", "src", "a.bin")));
        Assert.Equal(b, File.ReadAllBytes(existing));
        Assert.Equal(good.Length * 2L, reports[^1].TotalBytes);
        Assert.Equal(reports[^1].TotalBytes, reports[^1].ProcessedBytes);
    }

    [Fact]
    public async Task Damaged_plain_zst_does_not_overwrite_existing_file()
    {
        using var tmp = new TempDir();
        string archive = tmp.Combine("data.bin.zst");
        using (var fs = File.Create(archive))
        using (var z = new CompressionStream(fs, 3))
        {
            z.SetParameter(ZstdSharp.Unsafe.ZSTD_cParameter.ZSTD_c_checksumFlag, 1);
            z.Write(RandomBytes(500_000, 3));
        }
        byte[] bytes = File.ReadAllBytes(archive);
        bytes[bytes.Length / 2] ^= 1;
        File.WriteAllBytes(archive, bytes);
        string existing = tmp.WriteFile("dst/data.bin", "old");

        var ex = await Assert.ThrowsAsync<ArchiveException>(() => TarZstArchive.ExtractAsync(archive, tmp.Combine("dst"),
            new ExtractOptions { DefaultConflictAction = ConflictAction.Overwrite }));
        Assert.Equal(ArchiveErrorKind.CorruptArchive, ex.Kind);
        Assert.Equal("old", File.ReadAllText(existing));
    }

    // GNU tar는 끝 표시 뒤를 0으로 채워 10KB 단위로 맞춘다. 끝까지 읽을 때 이것을 손상으로 보면 안 된다.
    [Fact]
    public async Task Zero_padding_after_tar_end_is_accepted()
    {
        using var tmp = new TempDir();
        string archive = tmp.Combine("padded.tar.zst");
        using (var fs = File.Create(archive))
        using (var z = new CompressionStream(fs, 3))
        {
            z.SetParameter(ZstdSharp.Unsafe.ZSTD_cParameter.ZSTD_c_checksumFlag, 1);
            using (var tar = new TarWriter(z, TarEntryFormat.Pax, leaveOpen: true))
            {
                var entry = new PaxTarEntry(TarEntryType.RegularFile, "a.txt") { DataStream = new MemoryStream("padded"u8.ToArray()) };
                tar.WriteEntry(entry);
            }
            z.Write(new byte[10240 * 20]);
        }

        var r = await TarZstArchive.ExtractAsync(archive, tmp.Combine("dst"));
        Assert.Equal(1, r.FileCount);
        Assert.Equal("padded", File.ReadAllText(tmp.Combine("dst", "a.txt")));

        var entries = new List<ArchiveEntryInfo>();
        await foreach (var e in TarZstArchive.ListAsync(archive)) entries.Add(e);
        Assert.Single(entries);
    }

    private static void WritePlainZst(string path, byte[] content)
    {
        using var fs = File.Create(path);
        using var z = new CompressionStream(fs, 3);
        z.Write(content);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]      // tar 블록(512바이트)보다 작은 경우
    [InlineData(512)]
    [InlineData(2_000_000)]
    public async Task Plain_zst_is_extracted_as_single_file(int size)
    {
        using var tmp = new TempDir();
        byte[] content = RandomBytes(size, size + 1);
        string archive = tmp.Combine("data.bin.zst");
        WritePlainZst(archive, content);

        Assert.Equal(ArchiveKind.SingleFile, TarZstArchive.DetectKind(archive));

        var entries = new List<ArchiveEntryInfo>();
        await foreach (var e in TarZstArchive.ListAsync(archive)) entries.Add(e);
        var entry = Assert.Single(entries);
        Assert.Equal("data.bin", entry.Name);
        Assert.Equal(size, entry.Size);

        var r = await TarZstArchive.ExtractAsync(archive, tmp.Combine("dst"));
        Assert.Equal(1, r.FileCount);
        Assert.Equal(size, r.ExtractedBytes);
        Assert.Equal(content, File.ReadAllBytes(tmp.Combine("dst", "data.bin")));
    }

    [Fact]
    public async Task Plain_zst_conflict_and_kind_detection()
    {
        using var tmp = new TempDir();
        string archive = tmp.Combine("note.txt.zst");
        WritePlainZst(archive, "new"u8.ToArray());
        string existing = tmp.WriteFile("dst/note.txt", "old");

        // 처리기가 없으면 기본 동작(이름 바꾸기)
        await TarZstArchive.ExtractAsync(archive, tmp.Combine("dst"));
        Assert.Equal("old", File.ReadAllText(existing));
        Assert.Equal("new", File.ReadAllText(tmp.Combine("dst", "note (2).txt")));

        FileConflict? seen = null;
        await TarZstArchive.ExtractAsync(archive, tmp.Combine("dst"), null, (c, _) =>
        {
            seen = c;
            return ValueTask.FromResult(new ConflictResolution(ConflictAction.Overwrite));
        });
        Assert.Equal(-1, seen!.IncomingSize);
        Assert.Equal("new", File.ReadAllText(existing));

        // 진짜 tar.zst는 tar로 판별된다.
        string tarZst = tmp.Combine("t.tar.zst");
        await TarZstArchive.CompressAsync([existing], tarZst);
        Assert.Equal(ArchiveKind.Tar, TarZstArchive.DetectKind(tarZst));
    }

    [Theory]
    [InlineData("data.bin.zst", "data.bin")]
    [InlineData("data.bin.ZSTD", "data.bin")]
    [InlineData("data.tar.zst", "data.tar")]
    [InlineData("data.tzst", "data.tar")]
    [InlineData("data", "data.out")]
    public void Single_file_name_rule(string archive, string expected) =>
        Assert.Equal(expected, ArchiveNaming.GetSingleFileName(archive));

    [Fact]
    public async Task Corrupt_or_non_archive_file_reports_corrupt()
    {
        using var tmp = new TempDir();
        string bogus = tmp.WriteFile("bogus.tar.zst", "this is not zstd");
        var ex = await Assert.ThrowsAsync<ArchiveException>(() => TarZstArchive.ExtractAsync(bogus, tmp.Combine("dst")));
        Assert.Equal(ArchiveErrorKind.CorruptArchive, ex.Kind);
    }

    [Fact]
    public async Task Missing_source_and_destination_errors()
    {
        using var tmp = new TempDir();
        var e1 = await Assert.ThrowsAsync<ArchiveException>(() =>
            TarZstArchive.CompressAsync([tmp.Combine("nope.txt")], tmp.Combine("o.tar.zst")));
        Assert.Equal(ArchiveErrorKind.SourceNotFound, e1.Kind);

        string file = tmp.WriteFile("a.txt", "x");
        var e2 = await Assert.ThrowsAsync<ArchiveException>(() =>
            TarZstArchive.CompressAsync([file], tmp.Combine("no-such-dir", "o.tar.zst")));
        Assert.Equal(ArchiveErrorKind.DestinationNotFound, e2.Kind);

        var e3 = await Assert.ThrowsAsync<ArchiveException>(() =>
            TarZstArchive.ExtractAsync(tmp.Combine("missing.tar.zst"), tmp.Combine("dst")));
        Assert.Equal(ArchiveErrorKind.SourceNotFound, e3.Kind);
    }

    [Fact]
    public async Task Existing_output_is_not_overwritten_unless_requested()
    {
        using var tmp = new TempDir();
        string file = tmp.WriteFile("a.txt", "x");
        string archive = tmp.WriteFile("a.tar.zst", "existing");

        var ex = await Assert.ThrowsAsync<ArchiveException>(() => TarZstArchive.CompressAsync([file], archive));
        Assert.Equal(ArchiveErrorKind.DestinationExists, ex.Kind);
        Assert.Equal("existing", File.ReadAllText(archive)); // 원래 파일은 그대로

        await TarZstArchive.CompressAsync([file], archive, new CompressOptions { Overwrite = true });
        Assert.NotEqual("existing", File.ReadAllText(archive));
    }

    [Fact]
    public async Task Cancelled_compression_deletes_partial_archive()
    {
        using var tmp = new TempDir();
        string file = tmp.WriteFile("big.bin", RandomBytes(20_000_000, 3));
        string archive = tmp.Combine("big.tar.zst");
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(p => { if (p.ProcessedBytes > 0) cts.Cancel(); });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            TarZstArchive.CompressAsync([file], archive, null, null, progress, cts.Token));
        Assert.False(File.Exists(archive));
    }

    [Fact]
    public async Task Locked_file_is_skipped_and_reported()
    {
        using var tmp = new TempDir();
        tmp.WriteFile("src/ok.txt", "ok");
        string locked = tmp.WriteFile("src/locked.txt", "locked");
        string archive = tmp.Combine("o.tar.zst");

        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var r = await TarZstArchive.CompressAsync([tmp.Combine("src")], archive);
            Assert.Equal(1, r.FileCount);
            Assert.Single(r.Skipped);
            Assert.Equal(locked, r.Skipped[0].Path);
        }
    }

    [Fact]
    public async Task Unreadable_handler_can_retry_skip_or_cancel()
    {
        using var tmp = new TempDir();
        tmp.WriteFile("src/a-locked.txt", "locked");
        tmp.WriteFile("src/b-locked.txt", "locked");
        tmp.WriteFile("src/c-locked.txt", "locked");
        tmp.WriteFile("src/ok.txt", "ok");
        string src = tmp.Combine("src");

        var locks = new Dictionary<string, FileStream>();
        foreach (var name in new[] { "a-locked.txt", "b-locked.txt", "c-locked.txt" })
        {
            string path = Path.Combine(src, name);
            locks[path] = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }

        try
        {
            // a: 잠금을 풀고 다시 시도 → 포함된다. b: "모두 건너뛰기" → c는 묻지 않고 건너뛴다.
            var asked = new List<string>();
            UnreadableHandler handler = (item, _) =>
            {
                asked.Add(Path.GetFileName(item.Path));
                if (item.Path.EndsWith("a-locked.txt"))
                {
                    locks[item.Path].Dispose();
                    return ValueTask.FromResult(new UnreadableResolution(UnreadableAction.Retry));
                }
                return ValueTask.FromResult(new UnreadableResolution(UnreadableAction.Skip, ApplyToAll: true));
            };

            var r = await TarZstArchive.CompressAsync([src], tmp.Combine("o.tar.zst"), null, handler);
            Assert.Equal(["a-locked.txt", "b-locked.txt"], asked);
            Assert.Equal(2, r.FileCount);
            Assert.Equal(2, r.Skipped.Count);

            // 취소를 고르면 작업이 취소되고 만들던 파일은 남지 않는다.
            string cancelled = tmp.Combine("cancelled.tar.zst");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TarZstArchive.CompressAsync([src], cancelled, null,
                (_, _) => ValueTask.FromResult(new UnreadableResolution(UnreadableAction.Cancel))));
            Assert.False(File.Exists(cancelled));

            // 처리기가 없고 계속하지 않는 설정이면 실패한다.
            var ex = await Assert.ThrowsAsync<ArchiveException>(() => TarZstArchive.CompressAsync([src],
                tmp.Combine("fail.tar.zst"), new CompressOptions { ContinueOnUnreadableFile = false }));
            Assert.Equal(ArchiveErrorKind.FileInUse, ex.Kind);
        }
        finally
        {
            foreach (var l in locks.Values) l.Dispose();
        }
    }

    [Fact]
    public async Task Conflict_handler_controls_existing_files()
    {
        using var tmp = new TempDir();
        string file = tmp.WriteFile("src/a.txt", "new");
        string archive = tmp.Combine("a.tar.zst");
        await TarZstArchive.CompressAsync([file], archive);

        tmp.WriteFile("dst/a.txt", "old");

        // 건너뛰기
        var r1 = await TarZstArchive.ExtractAsync(archive, tmp.Combine("dst"), null,
            (_, _) => ValueTask.FromResult(new ConflictResolution(ConflictAction.Skip)));
        Assert.Equal("old", File.ReadAllText(tmp.Combine("dst", "a.txt")));
        Assert.Equal(0, r1.FileCount);

        // 이름 바꾸기
        await TarZstArchive.ExtractAsync(archive, tmp.Combine("dst"), null,
            (_, _) => ValueTask.FromResult(new ConflictResolution(ConflictAction.Rename)));
        Assert.Equal("new", File.ReadAllText(tmp.Combine("dst", "a (2).txt")));

        // 덮어쓰기 (읽기 전용 파일도)
        File.SetAttributes(tmp.Combine("dst", "a.txt"), FileAttributes.ReadOnly);
        await TarZstArchive.ExtractAsync(archive, tmp.Combine("dst"), null,
            (_, _) => ValueTask.FromResult(new ConflictResolution(ConflictAction.Overwrite)));
        Assert.Equal("new", File.ReadAllText(tmp.Combine("dst", "a.txt")));

        // 취소
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TarZstArchive.ExtractAsync(archive, tmp.Combine("dst"), null,
            (_, _) => ValueTask.FromResult(new ConflictResolution(ConflictAction.Cancel))));
    }

    [Fact]
    public async Task Malicious_entries_are_neutralized()
    {
        using var tmp = new TempDir();
        string archive = tmp.Combine("evil.tar.zst");

        // 직접 위험한 tar를 만든다.
        await using (var fs = File.Create(archive))
        await using (var z = new CompressionStream(fs))
        await using (var w = new TarWriter(z, TarEntryFormat.Pax))
        {
            foreach (var name in new[] { "../escape.txt", "/abs.txt", "ok/../../x.txt", "con.txt", "a:b?.txt", "trail. " })
            {
                var e = new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream("x"u8.ToArray()) };
                await w.WriteEntryAsync(e);
            }
            await w.WriteEntryAsync(new PaxTarEntry(TarEntryType.SymbolicLink, "link") { LinkName = "C:/Windows" });
        }

        string dst = tmp.Combine("dst");
        var r = await TarZstArchive.ExtractAsync(archive, dst);

        Assert.False(File.Exists(tmp.Combine("escape.txt")));
        Assert.False(File.Exists(tmp.Combine("x.txt")));
        Assert.True(File.Exists(Path.Combine(dst, "abs.txt")));
        Assert.True(File.Exists(Path.Combine(dst, "_con.txt")));
        Assert.True(File.Exists(Path.Combine(dst, "a_b_.txt")));
        Assert.True(File.Exists(Path.Combine(dst, "trail__")));
        Assert.Equal(3, r.Skipped.Count); // ../escape, ok/../../x, link
        Assert.NotEmpty(r.Warnings);
    }

    [Fact]
    public async Task List_and_filtered_extract()
    {
        using var tmp = new TempDir();
        tmp.WriteFile("src/A/1.txt", "1");
        tmp.WriteFile("src/A/2.txt", "2");
        tmp.WriteFile("src/B/3.txt", "3");
        string archive = tmp.Combine("o.tar.zst");
        await TarZstArchive.CompressAsync([tmp.Combine("src", "A"), tmp.Combine("src", "B")], archive);

        var names = new List<string>();
        await foreach (var e in TarZstArchive.ListAsync(archive)) names.Add(e.Name);
        Assert.Equal(["A/", "A/1.txt", "A/2.txt", "B/", "B/3.txt"], names);

        await TarZstArchive.ExtractAsync(archive, tmp.Combine("dst"),
            new ExtractOptions { EntryFilter = n => n.StartsWith("B/") });
        Assert.False(Directory.Exists(tmp.Combine("dst", "A")));
        Assert.True(File.Exists(tmp.Combine("dst", "B", "3.txt")));
    }

    [Fact]
    public void Zstd_multithreading_is_supported()
    {
        using var ms = new MemoryStream();
        using var z = new CompressionStream(ms, 3, leaveOpen: true);
        z.SetParameter(ZstdSharp.Unsafe.ZSTD_cParameter.ZSTD_c_nbWorkers, 4);
        Assert.Equal(4, z.GetParameter(ZstdSharp.Unsafe.ZSTD_cParameter.ZSTD_c_nbWorkers));
    }

    [Fact]
    public async Task Skipping_tiny_entries_works()
    {
        // .NET 9 TarReader가 탐색 불가능한 스트림에서 1바이트 엔트리를 건너뛸 때 깨지는 버그의 회귀 테스트.
        using var tmp = new TempDir();
        for (int i = 0; i < 5; i++) tmp.WriteFile($"src/f{i}.txt", "x");
        string archive = tmp.Combine("o.tar.zst");
        await TarZstArchive.CompressAsync([tmp.Combine("src")], archive);

        int count = 0;
        await foreach (var _ in TarZstArchive.ListAsync(archive)) count++;
        Assert.Equal(6, count);

        var r = await TarZstArchive.ExtractAsync(archive, tmp.Combine("dst"),
            new ExtractOptions { EntryFilter = n => n.EndsWith("f4.txt") });
        Assert.Equal(1, r.FileCount);
    }

    [Fact]
    public async Task Archive_inside_source_folder_is_not_included_in_itself()
    {
        using var tmp = new TempDir();
        tmp.WriteFile("src/a.txt", "a");
        string archive = tmp.Combine("src", "self.tar.zst");
        await TarZstArchive.CompressAsync([tmp.Combine("src")], archive);

        var names = new List<string>();
        await foreach (var e in TarZstArchive.ListAsync(archive)) names.Add(e.Name);
        Assert.DoesNotContain(names, n => n.EndsWith("self.tar.zst"));
    }

    [Fact]
    public async Task Long_paths_work()
    {
        using var tmp = new TempDir();
        string deep = string.Join(Path.DirectorySeparatorChar, Enumerable.Repeat(new string('d', 50), 6));
        string file = tmp.WriteFile(Path.Combine("src", deep, "file.txt"), "deep");
        Assert.True(file.Length > 260);

        string archive = tmp.Combine("o.tar.zst");
        await TarZstArchive.CompressAsync([tmp.Combine("src")], archive);
        var r = await TarZstArchive.ExtractAsync(archive, tmp.Combine("dst"));
        Assert.Equal(1, r.FileCount);
        Assert.Contains(r.Warnings, w => w.Contains("260"));
    }

    /// <summary>Progress&lt;T&gt;는 비동기로 콜백하므로 테스트에서는 즉시 호출하는 구현을 쓴다.</summary>
    private sealed class SyncProgress(Action<ArchiveProgress> action) : IProgress<ArchiveProgress>
    {
        public void Report(ArchiveProgress value) => action(value);
    }
}
