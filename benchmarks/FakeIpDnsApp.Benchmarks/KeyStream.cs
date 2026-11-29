using System;
using System.Numerics;

namespace FakeIpDnsApp.Benchmarks;

/// <summary>
/// Детерминированный поток ключей: адреса реального мира не идут подряд, поэтому сравнение хранилищ
/// честно проверяет и хеш, и линейный пробинг.
/// </summary>
public static class KeyStream
{
    public static uint[] NextUInt32(int count)
    {
        var keys = new uint[count];
        var state = 0x9E3779B97F4A7C15UL;

        for (var i = 0; i < count; i++)
        {
            state ^= state << 13;
            state ^= state >> 7;
            state ^= state << 17;

            keys[i] = unchecked((uint)(state >> 13));

            if (keys[i] == 0)
            {
                keys[i] = 1;
            }
        }

        return keys;
    }

    public static UInt128[] NextUInt128(int count)
    {
        var keys = new UInt128[count];
        var state = 0xC2B2AE3D27D4EB4FUL;

        for (var i = 0; i < count; i++)
        {
            state ^= state << 13;
            state ^= state >> 7;
            state ^= state << 17;

            var high = state;

            state ^= state << 13;
            state ^= state >> 7;
            state ^= state << 17;

            keys[i] = new UInt128(high, state);
        }

        return keys;
    }
}
