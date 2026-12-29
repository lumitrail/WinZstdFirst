using WinZstdFirst.Core.IO;

namespace WinZstdFirst.Core.Tests;

public class HandoffStreamTests
{
    /// <summary>쓰기마다 잠깐 쉬거나, 정해진 양을 넘으면 실패하는 대상 스트림.</summary>
    private sealed class TestSink(int delayMs = 0, long failAfter = long.MaxValue) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (delayMs > 0) Thread.Sleep(delayMs);
            if (Length + count > failAfter) throw new IOException("디스크가 가득 찼습니다(테스트).");
            base.Write(buffer, offset, count);
        }
    }

    [Fact]
    public async Task Content_arrives_complete_and_in_order()
    {
        byte[] data = new byte[1_000_003];
        new Random(1).NextBytes(data);
        var sink = new TestSink();

        using (var handoff = new HandoffStream(sink, blockSize: 4096, maxBlocks: 4))
        {
            // 블록보다 작은 쓰기, 큰 쓰기, 비동기 쓰기를 섞는다.
            int pos = 0;
            var sizes = new[] { 1, 511, 4096, 70_000, 3 };
            for (int i = 0; pos < data.Length; i++)
            {
                int n = Math.Min(sizes[i % sizes.Length], data.Length - pos);
                if (i % 2 == 0) handoff.Write(data, pos, n);
                else await handoff.WriteAsync(data.AsMemory(pos, n));
                pos += n;
            }
            await handoff.CompleteAsync();
            Assert.Null(handoff.ConsumerError);
        }

        Assert.Equal(data, sink.ToArray());
    }

    [Fact]
    public async Task Destination_error_reaches_the_writer_instead_of_hanging()
    {
        var sink = new TestSink(failAfter: 10_000);
        using var handoff = new HandoffStream(sink, blockSize: 4096, maxBlocks: 2);
        byte[] chunk = new byte[4096];

        // 대기열(2블록)보다 훨씬 많이 쓴다. 받는 쪽이 죽어도 쓰는 쪽이 멈춰 있으면 안 된다.
        var writer = Task.Run(async () =>
        {
            for (int i = 0; i < 1000; i++) handoff.Write(chunk, 0, chunk.Length);
            await handoff.CompleteAsync();
        });

        var ex = await Assert.ThrowsAsync<IOException>(() => writer.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Contains("테스트", ex.Message);
        handoff.Abort();
        Assert.IsType<IOException>(handoff.ConsumerError);
    }

    [Fact]
    public async Task Abort_stops_a_slow_destination_without_hanging()
    {
        var sink = new TestSink(delayMs: 50);
        using var handoff = new HandoffStream(sink, blockSize: 1024, maxBlocks: 4);
        byte[] chunk = new byte[1024];
        for (int i = 0; i < 4; i++) handoff.Write(chunk, 0, chunk.Length);

        await Task.Run(handoff.Abort).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Null(handoff.ConsumerError);
        Assert.True(sink.Length < 4 * 1024, "중단한 뒤에는 남은 내용을 쓰지 않아야 한다.");
        Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            for (int i = 0; i < 16; i++) handoff.Write(chunk, 0, chunk.Length);
        });
    }
}
