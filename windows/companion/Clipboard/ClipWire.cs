#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SuperAssist;

// Same UTF-8 byte count and lowercase hex digest as Android ClipboardProfile.
internal sealed record ClipText(string Text, string Hash, int Size, long Stamp)
{
    internal const int MaxSize = 65536;
    internal const int BodyLimit = 416 * 1024;
    internal static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    internal object Wire => new { type = "text", text = Text, hash = Hash, size = Size, stamp = Stamp,
        has_data = false, data_name = (string?)null, source = "SuperAssist-Windows" };

    internal static ClipText? Create(string? value, long stamp)
    {
        if (value is null || value.Length > MaxSize || string.IsNullOrWhiteSpace(value)
            || value.Contains('\0') || stamp < 0 || stamp > Now + 300000) return null;
        var bytes = Encoding.UTF8.GetBytes(value);
        if (bytes.Length > MaxSize) return null;
        return new(value, Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes.Length, stamp);
    }

    internal static ClipText? Parse(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object
            || !body.TryGetProperty("text", out var t) || t.ValueKind != JsonValueKind.String
            || !body.TryGetProperty("type", out var ty) || !ty.ValueEquals("text")
            || !body.TryGetProperty("has_data", out var data) || data.ValueKind != JsonValueKind.False
            || (body.TryGetProperty("data_name", out var n) && n.ValueKind != JsonValueKind.Null))
            return null;
        long stamp = 0;
        if (body.TryGetProperty("stamp", out var s) && !s.TryGetInt64(out stamp)) return null;
        var clip = Create(t.GetString(), stamp);
        return clip != null && body.TryGetProperty("hash", out var h) && h.ValueEquals(clip.Hash)
            && body.TryGetProperty("size", out var size) && size.TryGetInt32(out var length)
            && length == clip.Size ? clip : null;
    }

    // Conservative second guard after the Windows attribution flags. It cannot identify every secret.
    private static readonly Regex Secrets = new(
        @"(?i)(?:^\s*\d{4,8}\s*$|验证码|动态口令|一次性密码|(?:密码|口令|授权码|password|secret|api[_-]?key|token)\s*[:=：]|-----BEGIN .*?PRIVATE KEY-----|(?:\bBearer\s+|gh[pousr]_|github_pat_|sk-)[\w.-]{12,}|cyime://(?:pair|relay)\?)",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);
    internal bool Sensitive => Secrets.IsMatch(Text);
}

internal sealed class ClipOrder
{
    internal ClipText? Current { get; private set; }
    internal bool Remote { get; private set; }
    private long last;

    internal ClipText? Local(string? value)
    {
        var next = ClipText.Create(value, Math.Max(ClipText.Now, last + 1));
        if (next is null || next.Sensitive) { Invalidate(); return null; }
        if (next.Hash == Current?.Hash) return null;
        Current = next;
        Remote = false;
        last = next.Stamp;
        return next;
    }

    internal void Invalidate()
    {
        Current = null;
        last = Math.Max(last, ClipText.Now);
    }

    // Advance the watermark only after a successful OS write. Duplicate/reordered delivery is idempotent.
    internal bool Accept(ClipText clip, Func<string,bool> write)
    {
        if (clip.Sensitive) return false;
        var stamp = clip.Stamp == 0 ? Math.Max(ClipText.Now, last + 1) : clip.Stamp;
        if (stamp <= last) return true;
        if (clip.Hash != Current?.Hash)
        {
            if (!write(clip.Text)) return false;
            Remote = true;
        }
        Current = clip with { Stamp = stamp };
        last = stamp;
        return true;
    }
}

internal sealed record ClipGrant(Guid Device, Guid Client, string Name, string TokenHash, string? PushOrigin=null, string? PushPin=null, string? PushToken=null);
internal sealed record ClipOffer(Guid Id, string Secret, DateTimeOffset Until);
internal static class ClipWire
{
    public static string Url64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
    public static string NewSecret() => Url64(RandomNumberGenerator.GetBytes(32));
    public static string Digest(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static bool IsSecret(string? value) => value?.Length == 43 && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_');
    public static bool Same(string a, string b) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a),Encoding.UTF8.GetBytes(b));
    public static bool IsLan(IPAddress? ip)
    {
        if (ip == null) return false;
        byte[] b = ip.GetAddressBytes();
        return b.Length == 4 && (b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31
            || b[0] == 192 && b[1] == 168);
    }

    // Android compact v2 offer. UUIDs and integers use network byte order.
    public static string PairingUri(Guid server, string pin, IPAddress address, int port, ClipOffer offer)
    {
        var bytes = new byte[112];
        bytes[0] = 2;
        bytes[1] = 1;
        address.GetAddressBytes().CopyTo(bytes, 2);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(6), checked((ushort)port));
        server.TryWriteBytes(bytes.AsSpan(8), true, out _);
        Convert.FromHexString(pin).CopyTo(bytes, 24);
        offer.Id.TryWriteBytes(bytes.AsSpan(56), true, out _);
        Convert.FromBase64String(offer.Secret.Replace('-','+').Replace('_','/')+"=").CopyTo(bytes, 72);
        BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(104), offer.Until.ToUnixTimeSeconds());
        return "cyime://pair?v=2&c=" + Url64(bytes);
    }

    public static string Code(string pin, string proof)
    {
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes("cyime-nearby-v1\n"+pin+"\n"+proof));
        return (BinaryPrimitives.ReadUInt32BigEndian(bytes) % 100000000).ToString("D8", CultureInfo.InvariantCulture);
    }
}
