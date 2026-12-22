using System;
using System.Numerics;

namespace Cerith.TelemetryService.Providers.AI.Kiro;

// A sum can briefly need more than decimal's 96-bit coefficient, even if the
// final credit balance is exactly representable. Keep precision until projection.
internal struct KiroCreditTotal
{
    private BigInteger _units;
    private int _scale;

    public void Add(decimal amount)
    {
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(amount, bits);
        var coefficient = ((BigInteger)(uint)bits[2] << 64) |
                          ((BigInteger)(uint)bits[1] << 32) | (uint)bits[0];
        if (decimal.IsNegative(amount)) coefficient = -coefficient;
        int scale = amount.Scale;
        if (_scale < scale)
        {
            _units *= BigInteger.Pow(10, scale - _scale);
            _scale = scale;
        }
        else if (_scale > scale) coefficient *= BigInteger.Pow(10, _scale - scale);
        _units += coefficient;
    }

    public readonly bool TryGetValue(out decimal value)
    {
        value = 0m;
        if (_units.Sign < 0) return false;
        var units = _units;
        int scale = _scale;
        while (units > (BigInteger)decimal.MaxValue)
        {
            if (scale == 0) return false;
            units = BigInteger.DivRem(units, 10, out var remainder);
            if (!remainder.IsZero) return false;
            scale--;
        }
        Span<int> bits = stackalloc int[4];
        decimal.GetBits((decimal)units, bits);
        value = new decimal(bits[0], bits[1], bits[2], false, (byte)scale);
        return true;
    }

    public static bool TryRemaining(decimal limit, decimal used, out decimal remaining)
    {
        var difference = new KiroCreditTotal();
        difference.Add(limit);
        difference.Add(-used);
        return difference.TryGetValue(out remaining);
    }
}
