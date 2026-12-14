using System.Security.Cryptography;

namespace WinZstdFirst.Core.Crypto;

/// <summary>쓰기 전용 스트림. 쓰인 데이터를 WZE 형식으로 암호화해 내부 스트림에 쓴다.</summary>
public sealed class EncryptingStream : Stream
{
    private readonly Stream _inner;
    private readonly bool _leaveOpen;
    private readonly EncryptionFormat.Header _header;
    private readonly AesGcm _aes;
    private readonly byte[] _key;
    private readonly byte[] _plain;
    private readonly byte[] _cipher;
    private readonly byte[] _tag = new byte[EncryptionFormat.TagSize];
    private readonly byte[] _aadNormal;
    private readonly byte[] _aadFinal;
    private int _count;
    private ulong _counter;
    private bool _disposed;

    public EncryptingStream(Stream inner, string password, bool leaveOpen = false,
        int iterations = EncryptionFormat.DefaultIterations, int chunkSize = EncryptionFormat.DefaultChunkSize)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        _inner = inner;
        _leaveOpen = leaveOpen;
        _header = EncryptionFormat.CreateHeader(iterations, chunkSize);
        _key = EncryptionFormat.DeriveKey(password, _header);
        _aes = new AesGcm(_key, EncryptionFormat.TagSize);
        _plain = new byte[chunkSize];
        _cipher = new byte[chunkSize];
        _aadNormal = EncryptionFormat.BuildAad(_header, final: false);
        _aadFinal = EncryptionFormat.BuildAad(_header, final: true);
        _inner.Write(_header.Raw);
    }

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => !_disposed;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        while (!buffer.IsEmpty)
        {
            // 버퍼가 꽉 찬 상태에서 데이터가 더 들어올 때만 내보낸다.
            // 그래야 마지막 레코드를 Dispose 시점에 "final"로 표시할 수 있다.
            if (_count == _plain.Length) EmitRecord(final: false);
            int n = Math.Min(buffer.Length, _plain.Length - _count);
            buffer[..n].CopyTo(_plain.AsSpan(_count));
            _count += n;
            buffer = buffer[n..];
        }
    }

    private void EmitRecord(bool final)
    {
        Span<byte> nonce = stackalloc byte[EncryptionFormat.NonceSize];
        EncryptionFormat.BuildNonce(_header, _counter, nonce);
        _aes.Encrypt(nonce, _plain.AsSpan(0, _count), _cipher.AsSpan(0, _count), _tag, final ? _aadFinal : _aadNormal);
        _inner.Write(_cipher, 0, _count);
        _inner.Write(_tag);
        _counter++;
        _count = 0;
    }

    public override void Flush() => _inner.Flush();

    protected override void Dispose(bool disposing)
    {
        if (!_disposed && disposing)
        {
            _disposed = true;
            try
            {
                EmitRecord(final: true);
                _inner.Flush();
            }
            finally
            {
                _aes.Dispose();
                CryptographicOperations.ZeroMemory(_key);
                CryptographicOperations.ZeroMemory(_plain);
                if (!_leaveOpen) _inner.Dispose();
            }
        }
        base.Dispose(disposing);
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
