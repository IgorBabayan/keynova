using System.Security.Cryptography;

namespace Keynova.Infrastructure.Ai;

/// <summary>
/// NaCl <c>crypto_box</c> (Curve25519, XSalsa20, Poly1305): what KeePassXC's browser integration uses to encrypt its
/// messages. A direct port of the public-domain TweetNaCl reference code, kept to the functions the protocol needs, so no
/// native library ships with Keynova. Speed doesn't matter here: a handful of boxes per question.
/// </summary>
internal static class NaCl
{
    public const int KeyBytes = 32;
    public const int NonceBytes = 24;
    public const int MacBytes = 16;

    private static readonly byte[] Sigma = "expand 32-byte k"u8.ToArray();
    private static readonly byte[] Nine = [9, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
    private static readonly long[] Gf121665 = [0xDB41, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
    private static readonly uint[] MinusP = [5, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 252];

    /// <summary>A new key pair: (public, secret).</summary>
    public static (byte[] Public, byte[] Secret) CreateKeyPair()
    {
        var secret = RandomNumberGenerator.GetBytes(KeyBytes);
        return (PublicKey(secret), secret);
    }

    public static byte[] PublicKey(byte[] secret)
    {
        var result = new byte[KeyBytes];
        ScalarMult(result, secret, Nine);
        return result;
    }

    /// <summary>libsodium's <c>crypto_box_easy</c>: the 16-byte authenticator followed by the encrypted message.</summary>
    public static byte[] Box(ReadOnlySpan<byte> message, byte[] nonce, byte[] theirPublic, byte[] mySecret)
    {
        var key = SharedKey(theirPublic, mySecret);
        var padded = new byte[32 + message.Length];
        message.CopyTo(padded.AsSpan(32));
        var sealedBox = new byte[padded.Length];
        StreamXSalsa20Xor(sealedBox, padded, nonce, key);
        OneTimeAuth(sealedBox.AsSpan(16, 16), sealedBox.AsSpan(32), sealedBox.AsSpan(0, 32));
        return sealedBox[16..];
    }

    /// <summary>libsodium's <c>crypto_box_open_easy</c>; null when the box was tampered with or isn't for this key.</summary>
    public static byte[]? Open(ReadOnlySpan<byte> box, byte[] nonce, byte[] theirPublic, byte[] mySecret)
    {
        if (box.Length < MacBytes)
        {
            return null;
        }

        var key = SharedKey(theirPublic, mySecret);
        var padded = new byte[16 + box.Length];
        box.CopyTo(padded.AsSpan(16));
        var subkey = new byte[32];
        StreamXSalsa20Xor(subkey, new byte[32], nonce, key);
        Span<byte> expected = stackalloc byte[16];
        OneTimeAuth(expected, padded.AsSpan(32), subkey);
        if (!CryptographicOperations.FixedTimeEquals(expected, padded.AsSpan(16, 16)))
        {
            return null;
        }

        var plain = new byte[padded.Length];
        StreamXSalsa20Xor(plain, padded, nonce, key);
        return plain[32..];
    }

    /// <summary>Adds one to a nonce read as a little-endian number (libsodium's <c>sodium_increment</c>).</summary>
    public static byte[] Increment(byte[] nonce)
    {
        var result = (byte[])nonce.Clone();
        var carry = 1;
        for (var i = 0; i < result.Length; i++)
        {
            carry += result[i];
            result[i] = (byte)carry;
            carry >>= 8;
        }

        return result;
    }

    /// <summary>crypto_box_beforenm: HSalsa20 of the X25519 shared point.</summary>
    internal static byte[] SharedKey(byte[] theirPublic, byte[] mySecret)
    {
        var shared = new byte[32];
        ScalarMult(shared, mySecret, theirPublic);
        var key = new byte[32];
        Core(key, new byte[16], shared, Sigma, hsalsa: true);
        return key;
    }

    // ── Salsa20 ──────────────────────────────────────────────────────────────

    private static uint Rotate(uint x, int c) => (x << c) | (x >> (32 - c));

    private static uint Load32(ReadOnlySpan<byte> x) => x[0] | ((uint)x[1] << 8) | ((uint)x[2] << 16) | ((uint)x[3] << 24);

    private static void Store32(Span<byte> x, uint u)
    {
        x[0] = (byte)u;
        x[1] = (byte)(u >> 8);
        x[2] = (byte)(u >> 16);
        x[3] = (byte)(u >> 24);
    }

    private static void Core(Span<byte> output, ReadOnlySpan<byte> input, ReadOnlySpan<byte> k, ReadOnlySpan<byte> c, bool hsalsa)
    {
        Span<uint> w = stackalloc uint[16];
        Span<uint> x = stackalloc uint[16];
        Span<uint> y = stackalloc uint[16];
        Span<uint> t = stackalloc uint[4];
        for (var i = 0; i < 4; i++)
        {
            x[5 * i] = Load32(c[(4 * i)..]);
            x[1 + i] = Load32(k[(4 * i)..]);
            x[6 + i] = Load32(input[(4 * i)..]);
            x[11 + i] = Load32(k[(16 + (4 * i))..]);
        }

        x.CopyTo(y);
        for (var i = 0; i < 20; i++)
        {
            for (var j = 0; j < 4; j++)
            {
                for (var m = 0; m < 4; m++)
                {
                    t[m] = x[((5 * j) + (4 * m)) % 16];
                }

                t[1] ^= Rotate(t[0] + t[3], 7);
                t[2] ^= Rotate(t[1] + t[0], 9);
                t[3] ^= Rotate(t[2] + t[1], 13);
                t[0] ^= Rotate(t[3] + t[2], 18);
                for (var m = 0; m < 4; m++)
                {
                    w[(4 * j) + ((j + m) % 4)] = t[m];
                }
            }

            w.CopyTo(x);
        }

        if (hsalsa)
        {
            for (var i = 0; i < 16; i++)
            {
                x[i] += y[i];
            }

            for (var i = 0; i < 4; i++)
            {
                x[5 * i] -= Load32(c[(4 * i)..]);
                x[6 + i] -= Load32(input[(4 * i)..]);
            }

            for (var i = 0; i < 4; i++)
            {
                Store32(output[(4 * i)..], x[5 * i]);
                Store32(output[(16 + (4 * i))..], x[6 + i]);
            }
        }
        else
        {
            for (var i = 0; i < 16; i++)
            {
                Store32(output[(4 * i)..], x[i] + y[i]);
            }
        }
    }

    /// <summary>XSalsa20: <paramref name="output"/> = <paramref name="message"/> XOR the key stream (same length).</summary>
    private static void StreamXSalsa20Xor(Span<byte> output, ReadOnlySpan<byte> message, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> key)
    {
        Span<byte> subkey = stackalloc byte[32];
        Core(subkey, nonce[..16], key, Sigma, hsalsa: true);
        Span<byte> z = stackalloc byte[16];
        Span<byte> block = stackalloc byte[64];
        z.Clear();
        nonce.Slice(16, 8).CopyTo(z);
        var offset = 0;
        while (offset < message.Length)
        {
            Core(block, z, subkey, Sigma, hsalsa: false);
            var count = Math.Min(64, message.Length - offset);
            for (var i = 0; i < count; i++)
            {
                output[offset + i] = (byte)(message[offset + i] ^ block[i]);
            }

            offset += count;
            uint u = 1;
            for (var i = 8; i < 16; i++)
            {
                u += z[i];
                z[i] = (byte)u;
                u >>= 8;
            }
        }
    }

    // ── Poly1305 ─────────────────────────────────────────────────────────────

    private static void Add1305(Span<uint> h, ReadOnlySpan<uint> c)
    {
        uint u = 0;
        for (var j = 0; j < 17; j++)
        {
            u += h[j] + c[j];
            h[j] = u & 255;
            u >>= 8;
        }
    }

    private static void OneTimeAuth(Span<byte> output, ReadOnlySpan<byte> message, ReadOnlySpan<byte> key)
    {
        Span<uint> x = stackalloc uint[17];
        Span<uint> r = stackalloc uint[17];
        Span<uint> h = stackalloc uint[17];
        Span<uint> c = stackalloc uint[17];
        Span<uint> g = stackalloc uint[17];
        r.Clear();
        h.Clear();
        for (var j = 0; j < 16; j++)
        {
            r[j] = key[j];
        }

        r[3] &= 15;
        r[4] &= 252;
        r[7] &= 15;
        r[8] &= 252;
        r[11] &= 15;
        r[12] &= 252;
        r[15] &= 15;

        var m = message;
        while (m.Length > 0)
        {
            c.Clear();
            var take = Math.Min(16, m.Length);
            for (var j = 0; j < take; j++)
            {
                c[j] = m[j];
            }

            c[take] = 1;
            m = m[take..];
            Add1305(h, c);
            for (var i = 0; i < 17; i++)
            {
                x[i] = 0;
                for (var j = 0; j < 17; j++)
                {
                    x[i] += h[j] * (j <= i ? r[i - j] : 320 * r[i + 17 - j]);
                }
            }

            x.CopyTo(h);
            uint u = 0;
            for (var j = 0; j < 16; j++)
            {
                u += h[j];
                h[j] = u & 255;
                u >>= 8;
            }

            u += h[16];
            h[16] = u & 3;
            u = 5 * (u >> 2);
            for (var j = 0; j < 16; j++)
            {
                u += h[j];
                h[j] = u & 255;
                u >>= 8;
            }

            u += h[16];
            h[16] = u;
        }

        h.CopyTo(g);
        Add1305(h, MinusP);
        var s = (uint)-(int)(h[16] >> 7);
        for (var j = 0; j < 17; j++)
        {
            h[j] ^= s & (g[j] ^ h[j]);
        }

        for (var j = 0; j < 16; j++)
        {
            c[j] = key[j + 16];
        }

        c[16] = 0;
        Add1305(h, c);
        for (var j = 0; j < 16; j++)
        {
            output[j] = (byte)h[j];
        }
    }

    // ── Curve25519 ───────────────────────────────────────────────────────────

    private static void Carry(Span<long> o)
    {
        for (var i = 0; i < 16; i++)
        {
            o[i] += 1L << 16;
            var c = o[i] >> 16;
            o[(i + 1) * (i < 15 ? 1 : 0)] += c - 1 + (37 * (c - 1) * (i == 15 ? 1 : 0));
            o[i] -= c << 16;
        }
    }

    private static void Select(Span<long> p, Span<long> q, long b)
    {
        var c = ~(b - 1);
        for (var i = 0; i < 16; i++)
        {
            var t = c & (p[i] ^ q[i]);
            p[i] ^= t;
            q[i] ^= t;
        }
    }

    private static void Pack(Span<byte> o, ReadOnlySpan<long> n)
    {
        Span<long> m = stackalloc long[16];
        Span<long> t = stackalloc long[16];
        n.CopyTo(t);
        Carry(t);
        Carry(t);
        Carry(t);
        for (var j = 0; j < 2; j++)
        {
            m[0] = t[0] - 0xffed;
            for (var i = 1; i < 15; i++)
            {
                m[i] = t[i] - 0xffff - ((m[i - 1] >> 16) & 1);
                m[i - 1] &= 0xffff;
            }

            m[15] = t[15] - 0x7fff - ((m[14] >> 16) & 1);
            var b = (m[15] >> 16) & 1;
            m[14] &= 0xffff;
            Select(t, m, 1 - b);
        }

        for (var i = 0; i < 16; i++)
        {
            o[2 * i] = (byte)(t[i] & 0xff);
            o[(2 * i) + 1] = (byte)(t[i] >> 8);
        }
    }

    private static void Unpack(Span<long> o, ReadOnlySpan<byte> n)
    {
        for (var i = 0; i < 16; i++)
        {
            o[i] = n[2 * i] + ((long)n[(2 * i) + 1] << 8);
        }

        o[15] &= 0x7fff;
    }

    private static void Add(Span<long> o, ReadOnlySpan<long> a, ReadOnlySpan<long> b)
    {
        for (var i = 0; i < 16; i++)
        {
            o[i] = a[i] + b[i];
        }
    }

    private static void Subtract(Span<long> o, ReadOnlySpan<long> a, ReadOnlySpan<long> b)
    {
        for (var i = 0; i < 16; i++)
        {
            o[i] = a[i] - b[i];
        }
    }

    private static void Multiply(Span<long> o, ReadOnlySpan<long> a, ReadOnlySpan<long> b)
    {
        Span<long> t = stackalloc long[31];
        t.Clear();
        for (var i = 0; i < 16; i++)
        {
            for (var j = 0; j < 16; j++)
            {
                t[i + j] += a[i] * b[j];
            }
        }

        for (var i = 0; i < 15; i++)
        {
            t[i] += 38 * t[i + 16];
        }

        t[..16].CopyTo(o);
        Carry(o);
        Carry(o);
    }

    private static void Square(Span<long> o, ReadOnlySpan<long> a) => Multiply(o, a, a);

    private static void Invert(Span<long> o, ReadOnlySpan<long> input)
    {
        Span<long> c = stackalloc long[16];
        input.CopyTo(c);
        for (var a = 253; a >= 0; a--)
        {
            Square(c, c);
            if (a != 2 && a != 4)
            {
                Multiply(c, c, input);
            }
        }

        c.CopyTo(o);
    }

    private static void ScalarMult(Span<byte> q, ReadOnlySpan<byte> n, ReadOnlySpan<byte> p)
    {
        Span<byte> z = stackalloc byte[32];
        n[..31].CopyTo(z);
        z[31] = (byte)((n[31] & 127) | 64);
        z[0] &= 248;
        Span<long> x = stackalloc long[16];
        Span<long> a = stackalloc long[16];
        Span<long> b = stackalloc long[16];
        Span<long> c = stackalloc long[16];
        Span<long> d = stackalloc long[16];
        Span<long> e = stackalloc long[16];
        Span<long> f = stackalloc long[16];
        Unpack(x, p);
        x.CopyTo(b);
        a.Clear();
        c.Clear();
        d.Clear();
        a[0] = 1;
        d[0] = 1;
        for (var i = 254; i >= 0; --i)
        {
            long r = (z[i >> 3] >> (i & 7)) & 1;
            Select(a, b, r);
            Select(c, d, r);
            Add(e, a, c);
            Subtract(a, a, c);
            Add(c, b, d);
            Subtract(b, b, d);
            Square(d, e);
            Square(f, a);
            Multiply(a, c, a);
            Multiply(c, b, e);
            Add(e, a, c);
            Subtract(a, a, c);
            Square(b, a);
            Subtract(c, d, f);
            Multiply(a, c, Gf121665);
            Add(a, a, d);
            Multiply(c, c, a);
            Multiply(a, d, f);
            Multiply(d, b, x);
            Square(b, e);
            Select(a, b, r);
            Select(c, d, r);
        }

        Invert(c, c);
        Multiply(a, a, c);
        Pack(q, a);
    }
}
