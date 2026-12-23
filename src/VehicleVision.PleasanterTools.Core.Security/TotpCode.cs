using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace VehicleVision.PleasanterTools.Core.Security;

/// <summary>TOTP（RFC 6238。6 桁・30 秒・SHA-1）の計算と照合。状態を持たず、秘密とコードを記録しない。</summary>
/// <remarks>使用済みのコードの拒否は <see cref="ITotpStepStore"/>、試行回数の制限は <see cref="AttemptGuard"/> が受け持つ。</remarks>
public static class TotpCode
{
    public const int Digits = 6;
    public const int PeriodSeconds = 30;
    public const int MinSecretBytes = 10;
    public const int MaxSecretBytes = 160;
    public const int MaxDriftSteps = 2;

    /// <summary>
    /// Base32（RFC 4648）の秘密をバイト列にする。小文字と末尾の <c>=</c> は許す。
    /// 不正な文字・あり得ない長さ・<see cref="MinSecretBytes"/>～<see cref="MaxSecretBytes"/> バイト以外は null。
    /// </summary>
    public static byte[]? DecodeSecret(string? base32)
    {
        if (base32 is null)
        {
            return null;
        }

        var text = base32.AsSpan().Trim().TrimEnd('=');
        // 5 ビットの並びなので、8 で割った余りが 1・3・6 の長さは作れない。長すぎる入力は確保する前に断る。
        if (text.Length == 0 || text.Length > (MaxSecretBytes * 8 + 4) / 5 || text.Length % 8 is 1 or 3 or 6)
        {
            return null;
        }

        var length = text.Length * 5 / 8;
        if (length is < MinSecretBytes or > MaxSecretBytes)
        {
            return null;
        }

        var bytes = new byte[length];
        var index = 0;
        var buffer = 0;
        var bits = 0;
        foreach (var c in text)
        {
            var value = c switch
            {
                >= 'A' and <= 'Z' => c - 'A',
                >= 'a' and <= 'z' => c - 'a',
                >= '2' and <= '7' => c - '2' + 26,
                _ => -1
            };
            if (value < 0)
            {
                CryptographicOperations.ZeroMemory(bytes);
                return null;
            }

            buffer = ((buffer << 5) | value) & 0xFFF;
            bits += 5;
            if (bits >= 8)
            {
                bits -= 8;
                bytes[index++] = (byte)(buffer >> bits);
            }
        }

        return bytes;
    }

    /// <summary>時刻が属する時間枠の番号。</summary>
    public static long TimeStepOf(DateTimeOffset time) => time.ToUnixTimeSeconds() / PeriodSeconds;

    /// <summary>時間枠 <paramref name="timeStep"/> のコード（先頭の 0 を含む 6 桁）。</summary>
    public static string Compute(ReadOnlySpan<byte> key, long timeStep)
    {
        if (key.IsEmpty)
        {
            throw new ArgumentException("秘密が空です。", nameof(key));
        }

        Span<byte> counter = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(counter, timeStep);
        Span<byte> hash = stackalloc byte[HMACSHA1.HashSizeInBytes];
        HMACSHA1.HashData(key, counter, hash);
        var offset = hash[^1] & 0x0F;
        var binary = BinaryPrimitives.ReadInt32BigEndian(hash[offset..]) & 0x7FFFFFFF;
        return (binary % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 現在の時間枠と前後 <paramref name="driftSteps"/> 枠でコードを照合し、一致した枠の番号を返す（一致なしは null）。
    /// 一致しても途中で抜けず、比較は固定時間で行う。<paramref name="code"/> は ASCII の数字 6 桁だけを受ける。
    /// </summary>
    public static long? FindTimeStep(ReadOnlySpan<byte> key, string? code, DateTimeOffset now, int driftSteps = 1)
    {
        ThrowIfInvalidDrift(driftSteps);
        if (code is not { Length: Digits } || code.AsSpan().ContainsAnyExceptInRange('0', '9'))
        {
            return null;
        }

        var given = Encoding.ASCII.GetBytes(code);
        var current = TimeStepOf(now);
        long? matched = null;
        for (var offset = -driftSteps; offset <= driftSteps; offset++)
        {
            if (CryptographicOperations.FixedTimeEquals(given, Encoding.ASCII.GetBytes(Compute(key, current + offset))))
            {
                matched = current + offset;
            }
        }

        return matched;
    }

    /// <summary>時間枠 <paramref name="timeStep"/> のコードを受けなくなる時刻。使用済みの記録はここまで残す。</summary>
    public static DateTimeOffset AcceptanceEnd(long timeStep, int driftSteps)
    {
        ThrowIfInvalidDrift(driftSteps);
        return DateTimeOffset.FromUnixTimeSeconds((timeStep + driftSteps + 1) * PeriodSeconds);
    }

    private static void ThrowIfInvalidDrift(int driftSteps)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(driftSteps);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(driftSteps, MaxDriftSteps);
    }
}
