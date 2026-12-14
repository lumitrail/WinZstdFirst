using System.Buffers.Binary;
using System.Security.Cryptography;

namespace WinZstdFirst.Core.Crypto;

/// <summary>
/// 자체 암호화 컨테이너 형식(WZE v1). tar.zst 표준에는 암호화가 없어서 직접 정의했다.
///
/// 파일 = 헤더(40바이트) + 레코드*
///   헤더: magic "WZSTENC" + 0x01(버전) | kdf(1)=1 PBKDF2-SHA256 | reserved(3) | iterations(u32 LE)
///         | chunkSize(u32 LE) | salt(16) | noncePrefix(4)
///   레코드: AES-256-GCM 암호문(평문 chunkSize 바이트, 마지막 레코드만 더 짧을 수 있음) + 태그(16)
///   nonce = noncePrefix(4) || 레코드 번호(u64 BE)
///   AAD   = 헤더 전체 || 마지막 레코드 여부(1바이트)
/// 마지막 여부를 AAD에 넣어서 레코드 단위로 잘린 파일(truncation)도 검출한다.
/// 평문은 이미 zstd로 압축된 데이터다(압축 후 암호화).
/// </summary>
public static class EncryptionFormat
{
    public static ReadOnlySpan<byte> Magic => "WZSTENC\u0001"u8;

    public const int HeaderSize = 40;
    public const int TagSize = 16;
    public const int KeySize = 32;
    public const int SaltSize = 16;
    public const int NonceSize = 12;
    public const byte KdfPbkdf2Sha256 = 1;

    public const int DefaultIterations = 600_000;
    public const int DefaultChunkSize = 256 * 1024;

    // 악의적인 헤더로 인한 과도한 CPU/메모리 사용 방지.
    internal const int MaxIterations = 10_000_000;
    internal const int MaxChunkSize = 16 * 1024 * 1024;

    internal sealed record Header(int Iterations, int ChunkSize, byte[] Salt, byte[] NoncePrefix, byte[] Raw);

    /// <summary>스트림 앞부분이 WZE 헤더인지 확인한다. 탐색 가능한 스트림이면 위치를 되돌린다.</summary>
    public static bool IsEncrypted(Stream stream)
    {
        Span<byte> buf = stackalloc byte[8];
        long pos = stream.CanSeek ? stream.Position : -1;
        int n = stream.ReadAtLeast(buf, buf.Length, throwOnEndOfStream: false);
        if (pos >= 0) stream.Position = pos;
        return n == 8 && buf.SequenceEqual(Magic);
    }

    public static bool IsEncrypted(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return IsEncrypted(fs);
    }

    internal static Header CreateHeader(int iterations, int chunkSize)
    {
        var raw = new byte[HeaderSize];
        Magic.CopyTo(raw);
        raw[8] = KdfPbkdf2Sha256;
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(12), iterations);
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(16), chunkSize);
        RandomNumberGenerator.Fill(raw.AsSpan(20, SaltSize));
        RandomNumberGenerator.Fill(raw.AsSpan(36, 4));
        return Parse(raw);
    }

    internal static Header ReadHeader(Stream stream)
    {
        var raw = new byte[HeaderSize];
        int n = stream.ReadAtLeast(raw, HeaderSize, throwOnEndOfStream: false);
        if (n < HeaderSize || !raw.AsSpan(0, 8).SequenceEqual(Magic))
            throw new ArchiveException(ArchiveErrorKind.CorruptArchive, message: "암호화 헤더가 올바르지 않습니다.");
        return Parse(raw);
    }

    private static Header Parse(byte[] raw)
    {
        if (raw[8] != KdfPbkdf2Sha256)
            throw new ArchiveException(ArchiveErrorKind.CorruptArchive, message: "지원하지 않는 암호화 방식입니다.");

        int iterations = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(12));
        int chunkSize = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(16));
        if (iterations < 1 || iterations > MaxIterations || chunkSize < 1 || chunkSize > MaxChunkSize)
            throw new ArchiveException(ArchiveErrorKind.CorruptArchive, message: "암호화 헤더 값이 올바르지 않습니다.");

        return new Header(iterations, chunkSize, raw[20..36], raw[36..40], raw);
    }

    internal static byte[] DeriveKey(string password, Header header) =>
        Rfc2898DeriveBytes.Pbkdf2(password, header.Salt, header.Iterations, HashAlgorithmName.SHA256, KeySize);

    internal static void BuildNonce(Header header, ulong counter, Span<byte> nonce)
    {
        header.NoncePrefix.CopyTo(nonce);
        BinaryPrimitives.WriteUInt64BigEndian(nonce[4..], counter);
    }

    internal static byte[] BuildAad(Header header, bool final)
    {
        var aad = new byte[HeaderSize + 1];
        header.Raw.CopyTo(aad, 0);
        aad[HeaderSize] = final ? (byte)1 : (byte)0;
        return aad;
    }
}
