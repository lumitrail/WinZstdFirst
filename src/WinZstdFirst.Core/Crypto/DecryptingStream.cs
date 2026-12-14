using System.Security.Cryptography;

namespace WinZstdFirst.Core.Crypto;

/// <summary>읽기 전용 스트림. WZE 형식을 복호화한다. 생성 시 헤더를 읽고 첫 레코드로 암호를 검증한다.</summary>
public sealed class DecryptingStream : Stream
{
    private readonly Stream _inner;
    private readonly bool _leaveOpen;
    private readonly EncryptionFormat.Header _header;
    private readonly AesGcm _aes;
    private readonly byte[] _key;
    private readonly byte[] _record;
    private readonly byte[] _plain;
    private readonly byte[] _aadNormal;
    private readonly byte[] _aadFinal;
    private int _plainPos;
    private int _plainLen;
    private ulong _counter;
    private bool _finished;
    private int _pendingByte = -1; // 다음 레코드의 첫 바이트(마지막 레코드 판별용으로 미리 읽음)
    private bool _disposed;

    public DecryptingStream(Stream inner, string password, bool leaveOpen = false)
    {
        if (string.IsNullOrEmpty(password)) throw new ArchiveException(ArchiveErrorKind.PasswordRequired);
        _inner = inner;
        _leaveOpen = leaveOpen;
        _header = EncryptionFormat.ReadHeader(inner);
        _key = EncryptionFormat.DeriveKey(password, _header);
        _aes = new AesGcm(_key, EncryptionFormat.TagSize);
        _record = new byte[_header.ChunkSize + EncryptionFormat.TagSize];
        _plain = new byte[_header.ChunkSize];
        _aadNormal = EncryptionFormat.BuildAad(_header, final: false);
        _aadFinal = EncryptionFormat.BuildAad(_header, final: true);

        // 첫 레코드를 바로 복호화해서 암호가 틀리면 여기서 실패하게 한다.
        try
        {
            LoadNextRecord();
        }
        catch
        {
            _aes.Dispose();
            CryptographicOperations.ZeroMemory(_key);
            throw;
        }
    }

    public override bool CanRead => !_disposed;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty) return 0;

        while (_plainPos == _plainLen)
        {
            if (_finished) return 0;
            LoadNextRecord();
        }

        int n = Math.Min(buffer.Length, _plainLen - _plainPos);
        _plain.AsSpan(_plainPos, n).CopyTo(buffer);
        _plainPos += n;
        return n;
    }

    private void LoadNextRecord()
    {
        int len = ReadRecordBytes();
        if (len < EncryptionFormat.TagSize)
            throw new ArchiveException(ArchiveErrorKind.CorruptArchive, message: "암호화된 데이터가 잘려 있습니다.");

        bool final;
        if (len < _record.Length)
        {
            final = true;
        }
        else
        {
            // 꽉 찬 레코드면 뒤에 데이터가 더 있는지 1바이트 미리 읽어서 판단한다.
            int next = _inner.ReadByte();
            final = next < 0;
            _pendingByte = next;
        }

        int cipherLen = len - EncryptionFormat.TagSize;
        Span<byte> nonce = stackalloc byte[EncryptionFormat.NonceSize];
        EncryptionFormat.BuildNonce(_header, _counter, nonce);
        try
        {
            _aes.Decrypt(nonce, _record.AsSpan(0, cipherLen), _record.AsSpan(cipherLen, EncryptionFormat.TagSize),
                _plain.AsSpan(0, cipherLen), final ? _aadFinal : _aadNormal);
        }
        catch (AuthenticationTagMismatchException ex)
        {
            // 첫 레코드 실패 = 거의 확실히 암호 오류. 이후 레코드 실패 = 손상/변조.
            throw _counter == 0
                ? new ArchiveException(ArchiveErrorKind.InvalidPassword, inner: ex, message: "암호가 올바르지 않습니다.")
                : new ArchiveException(ArchiveErrorKind.CorruptArchive, inner: ex, message: "암호화된 데이터가 손상되었습니다.");
        }

        _counter++;
        _plainPos = 0;
        _plainLen = cipherLen;
        _finished = final;
    }

    private int ReadRecordBytes()
    {
        int total = 0;
        if (_pendingByte >= 0)
        {
            _record[0] = (byte)_pendingByte;
            _pendingByte = -1;
            total = 1;
        }
        total += _inner.ReadAtLeast(_record.AsSpan(total), _record.Length - total, throwOnEndOfStream: false);
        return total;
    }

    public override void Flush() { }

    protected override void Dispose(bool disposing)
    {
        if (!_disposed && disposing)
        {
            _disposed = true;
            _aes.Dispose();
            CryptographicOperations.ZeroMemory(_key);
            CryptographicOperations.ZeroMemory(_plain);
            if (!_leaveOpen) _inner.Dispose();
        }
        base.Dispose(disposing);
    }

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
