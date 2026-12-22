using System;
using System.Globalization;
using System.Numerics;

namespace Fanzi.FanControl.AI.Watcher;

/// <summary>
/// Exact rational number used by Watcher's symbolic verifier (Neumathway-style "exact rational verification"):
/// every threshold test and percentage Watcher states is recomputed with integer arithmetic, never floating point.
/// </summary>
public readonly struct WatcherRational : IComparable<WatcherRational>
{
    public BigInteger Num { get; }
    public BigInteger Den { get; }

    public WatcherRational(BigInteger numerator, BigInteger denominator)
    {
        if (denominator.IsZero) throw new DivideByZeroException("WatcherRational denominator cannot be zero.");
        if (denominator.Sign < 0) { numerator = -numerator; denominator = -denominator; }
        BigInteger g = BigInteger.GreatestCommonDivisor(BigInteger.Abs(numerator), denominator);
        Num = numerator / g;
        Den = denominator / g;
    }

    public static WatcherRational FromLong(long value) => new(value, BigInteger.One);
    public static implicit operator WatcherRational(long value) => FromLong(value);

    /// <summary>Exact rational from the decimal value of a sensor reading (4 decimal places, as reported by Windows).</summary>
    public static WatcherRational FromDouble(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) throw new ArgumentOutOfRangeException(nameof(value));
        decimal d = Math.Round((decimal)value, 4, MidpointRounding.AwayFromZero);
        decimal scaled = d * 10000m;
        return new WatcherRational(new BigInteger(scaled), 10000);
    }

    public static WatcherRational operator +(WatcherRational a, WatcherRational b) => new(a.Num * b.Den + b.Num * a.Den, a.Den * b.Den);
    public static WatcherRational operator *(WatcherRational a, WatcherRational b) => new(a.Num * b.Num, a.Den * b.Den);
    public static WatcherRational operator /(WatcherRational a, WatcherRational b) => new(a.Num * b.Den, a.Den * b.Num);

    public int CompareTo(WatcherRational other) => (Num * other.Den).CompareTo(other.Num * Den);
    public static bool operator >(WatcherRational a, WatcherRational b) => a.CompareTo(b) > 0;
    public static bool operator <(WatcherRational a, WatcherRational b) => a.CompareTo(b) < 0;
    public static bool operator >=(WatcherRational a, WatcherRational b) => a.CompareTo(b) >= 0;
    public static bool operator <=(WatcherRational a, WatcherRational b) => a.CompareTo(b) <= 0;

    /// <summary>Rounds half-up to an integer using integer arithmetic only.</summary>
    public BigInteger RoundToInteger()
    {
        BigInteger sign = Num.Sign < 0 ? -1 : 1;
        BigInteger abs = BigInteger.Abs(Num);
        BigInteger q = BigInteger.DivRem(abs, Den, out BigInteger r);
        if (r * 2 >= Den) q += 1;
        return sign * q;
    }

    public double ToDouble() => (double)Num / (double)Den;

    /// <summary>Percentage rounded to 2 decimals exactly: e.g. 9466/10240 → 92.44.</summary>
    public decimal RoundPercent2()
    {
        WatcherRational pct = this * new WatcherRational(10000, 1); // pct * 100 * 100 (for 2 decimals)
        BigInteger q = pct.RoundToInteger();
        return (decimal)q / 100m;
    }

    public string ToFractionString() => Den.IsOne ? Num.ToString(CultureInfo.InvariantCulture) : $"{Num.ToString(CultureInfo.InvariantCulture)}/{Den.ToString(CultureInfo.InvariantCulture)}";

    public override string ToString() => (Den.IsOne ? Num.ToString(CultureInfo.InvariantCulture) : ((double)Num / (double)Den).ToString("0.####", CultureInfo.InvariantCulture));
}
