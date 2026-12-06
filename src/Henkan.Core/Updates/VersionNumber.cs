using System.Globalization;

namespace Henkan.Core.Updates;

/// <summary>
/// A release version such as <c>0.0.2</c>, <c>v0.1.0-beta.2</c> or <c>0.0.1.5</c>, ordered the way
/// semantic versioning orders them: the numbers first, and a pre-release before the release it
/// leads up to. Anything after a <c>+</c> is build metadata and ignored.
/// </summary>
public sealed class VersionNumber : IComparable<VersionNumber>, IEquatable<VersionNumber>
{
    private readonly int[] numbers;
    private readonly string[] pre;

    private VersionNumber(int[] numbers, string[] pre)
    {
        this.numbers = numbers;
        this.pre = pre;
    }

    public bool IsPreRelease => this.pre.Length > 0;

    public static bool TryParse(string? text, out VersionNumber version)
    {
        version = null!;

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string trimmed = text.Trim().TrimStart('v', 'V');
        int plus = trimmed.IndexOf('+', StringComparison.Ordinal);

        if (plus >= 0)
        {
            trimmed = trimmed[..plus];
        }

        string core = trimmed;
        string[] pre = [];
        int dash = trimmed.IndexOf('-', StringComparison.Ordinal);

        if (dash >= 0)
        {
            core = trimmed[..dash];
            pre = trimmed[(dash + 1)..].Split('.');

            if (pre.Any(string.IsNullOrEmpty))
            {
                return false;
            }
        }

        string[] parts = core.Split('.');

        if (parts.Length is < 2 or > 4)
        {
            return false;
        }

        int[] numbers = new int[4];

        for (int i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
            {
                return false;
            }
        }

        version = new VersionNumber(numbers, pre);
        return true;
    }

    public static VersionNumber Parse(string text) =>
        TryParse(text, out VersionNumber v) ? v : throw new FormatException($"'{text}' is not a version.");

    public int CompareTo(VersionNumber? other)
    {
        if (other is null)
        {
            return 1;
        }

        for (int i = 0; i < 4; i++)
        {
            int c = this.numbers[i].CompareTo(other.numbers[i]);

            if (c != 0)
            {
                return c;
            }
        }

        // 1.0.0-rc.1 comes before 1.0.0.
        if (this.pre.Length == 0 || other.pre.Length == 0)
        {
            return other.pre.Length.CompareTo(this.pre.Length);
        }

        for (int i = 0; i < Math.Min(this.pre.Length, other.pre.Length); i++)
        {
            bool aNumber = int.TryParse(this.pre[i], NumberStyles.None, CultureInfo.InvariantCulture, out int a);
            bool bNumber = int.TryParse(other.pre[i], NumberStyles.None, CultureInfo.InvariantCulture, out int b);
            int c = (aNumber, bNumber) switch
            {
                (true, true) => a.CompareTo(b),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(this.pre[i], other.pre[i]),
            };

            if (c != 0)
            {
                return c;
            }
        }

        return this.pre.Length.CompareTo(other.pre.Length);
    }

    public bool Equals(VersionNumber? other) => other is not null && this.CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is VersionNumber v && this.Equals(v);

    public override int GetHashCode() => HashCode.Combine(this.numbers[0], this.numbers[1], this.numbers[2], this.numbers[3], string.Join('.', this.pre));

    public override string ToString()
    {
        int last = this.numbers.Length - 1;

        while (last > 2 && this.numbers[last] == 0)
        {
            last--;
        }

        string core = string.Join('.', this.numbers.Take(last + 1));
        return this.pre.Length == 0 ? core : $"{core}-{string.Join('.', this.pre)}";
    }

    public static bool operator >(VersionNumber a, VersionNumber b) => a.CompareTo(b) > 0;

    public static bool operator <(VersionNumber a, VersionNumber b) => a.CompareTo(b) < 0;

    public static bool operator >=(VersionNumber a, VersionNumber b) => a.CompareTo(b) >= 0;

    public static bool operator <=(VersionNumber a, VersionNumber b) => a.CompareTo(b) <= 0;
}
