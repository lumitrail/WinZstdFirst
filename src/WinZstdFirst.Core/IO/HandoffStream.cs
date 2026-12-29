using System.Buffers;
using System.Collections.Concurrent;

namespace WinZstdFirst.Core.IO;

/// <summary>
/// 쓰는 쪽과 받는 쪽을 다른 스레드로 나누는 쓰기 전용 스트림.
/// 여기에 쓴 내용은 블록 단위로 대기열에 쌓이고, 따로 도는 스레드가 꺼내서 대상 스트림에 쓴다.
///
/// 압축에서 "파일 읽기 + tar 묶기"와 "zstd에 넘기기"를 겹쳐 돌리려고 쓴다. 한 스레드가 둘을 번갈아 하면
/// zstd에 넘기는 동안 파일 읽기가 멈춰서, 전체 시간이 두 단계의 합에 가까워진다.
///
/// 대기열 크기가 정해져 있어서 받는 쪽이 느리면 쓰는 쪽이 기다린다(메모리가 한없이 늘지 않는다).
/// 대상 스트림은 닫지 않는다.
/// </summary>
internal sealed class HandoffStream : Stream
{
    private readonly int _blockSize;
    private readonly BlockingCollection<(byte[] Buffer, int Length)> _queue;
    private readonly CancellationTokenSource _abort = new();
    private readonly Task _consumer;
    private byte[]? _block;
    private int _filled;
    private bool _completed;

    /// <param name="maxBlocks">대기열에 쌓아 둘 수 있는 블록 수. 메모리는 최대 blockSize × (maxBlocks + 2)쯤 쓴다.</param>
    public HandoffStream(Stream destination, int blockSize, int maxBlocks)
    {
        _blockSize = blockSize;
        _queue = new BlockingCollection<(byte[], int)>(maxBlocks);
        _consumer = Task.Factory.StartNew(() => Consume(destination), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>받는 쪽에서 난 오류(예: 결과 파일을 쓰다가 디스크가 가득 참). 없으면 null.</summary>
    public Exception? ConsumerError => _consumer.IsFaulted ? _consumer.Exception!.InnerException : null;

    private void Consume(Stream destination)
    {
        try
        {
            foreach (var (buffer, length) in _queue.GetConsumingEnumerable(_abort.Token))
            {
                try
                {
                    destination.Write(buffer, 0, length);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }
        }
        catch (OperationCanceledException) when (_abort.IsCancellationRequested)
        {
            // 쓰는 쪽이 중단시켰다(Abort).
        }
        catch
        {
            _abort.Cancel(); // 대기열이 차서 기다리고 있을 수 있는 쓰는 쪽을 깨운다.
            throw;
        }
    }

    public override void Write(ReadOnlySpan<byte> source)
    {
        while (!source.IsEmpty)
        {
            _block ??= ArrayPool<byte>.Shared.Rent(_blockSize);
            int n = Math.Min(source.Length, _blockSize - _filled);
            source[..n].CopyTo(_block.AsSpan(_filled));
            _filled += n;
            source = source[n..];
            if (_filled == _blockSize) Enqueue();
        }
    }

    private void Enqueue()
    {
        if (_block is null || _filled == 0) return;
        var item = (_block, _filled);
        _block = null;
        _filled = 0;
        try
        {
            _queue.Add(item, _abort.Token);
        }
        catch (OperationCanceledException)
        {
            ArrayPool<byte>.Shared.Return(item.Item1);
            // 받는 쪽이 실패해서 깨운 것이면 그 오류를 그대로 던진다. 아니면(Abort) 취소로 둔다.
            _consumer.GetAwaiter().GetResult();
            throw;
        }
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    // 비동기로 불러도 그 자리에서 복사하고 끝낸다. 대기열이 차 있으면 여기서 기다린다
    // (압축 작업 전체가 작업 스레드에서 돌기 때문에 괜찮다).
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Write(buffer.Span);
        return ValueTask.CompletedTask;
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <summary>남은 내용을 넘기고, 받는 쪽이 전부 쓸 때까지 기다린다. 받는 쪽에서 오류가 났으면 여기서 던진다.</summary>
    public async Task CompleteAsync()
    {
        if (_completed) return;
        Enqueue();
        _completed = true;
        _queue.CompleteAdding();
        await _consumer.ConfigureAwait(false);
    }

    /// <summary>실패·취소 시: 받는 쪽을 멈추고 끝날 때까지 기다린다. 대기열에 남은 내용은 버린다. 예외를 던지지 않는다.</summary>
    public void Abort()
    {
        _completed = true;
        _abort.Cancel();
        try
        {
            _consumer.Wait();
        }
        catch (AggregateException)
        {
            // 받는 쪽의 오류는 ConsumerError로 읽는다.
        }
    }

    public override void Flush() { } // 블록이 차야 넘긴다. 마지막은 CompleteAsync가 넘긴다.
    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (!_completed) Abort();
            if (_block is not null) ArrayPool<byte>.Shared.Return(_block);
            _block = null;
            _abort.Dispose();
            _queue.Dispose();
        }
        base.Dispose(disposing);
    }
}
