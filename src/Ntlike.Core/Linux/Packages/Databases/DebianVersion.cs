namespace Ntlike.Core.Linux.Packages.Databases;

/// <summary>Ordre des versions Debian (deb-version(7)).</summary>
internal static class DebianVersion
{
    public static int Compare(string left, string right)
    {
        var (leftEpoch, leftUpstream, leftRevision) = Split(left);
        var (rightEpoch, rightUpstream, rightRevision) = Split(right);
        return leftEpoch != rightEpoch ? leftEpoch.CompareTo(rightEpoch)
            : ComparePart(leftUpstream, rightUpstream) is var upstream and not 0 ? upstream
            : ComparePart(leftRevision, rightRevision);
    }

    /// <summary>Vrai si <paramref name="version"/> satisfait « opérateur version » ; sans opérateur, toujours.</summary>
    public static bool Satisfies(string? version, string? relation, string? wanted)
    {
        if (string.IsNullOrEmpty(relation))
        {
            return true;
        }

        if (string.IsNullOrEmpty(version))
        {
            return false;
        }

        var order = Compare(version, wanted ?? string.Empty);
        return relation switch
        {
            "<<" => order < 0,
            "<=" => order <= 0,
            "=" => order == 0,
            ">=" => order >= 0,
            ">>" => order > 0,
            _ => false,
        };
    }

    private static (long Epoch, string Upstream, string Revision) Split(string version)
    {
        var epoch = 0L;
        if (version.IndexOf(':', StringComparison.Ordinal) is var colon and >= 0)
        {
            _ = long.TryParse(version.AsSpan(0, colon), out epoch);
            version = version[(colon + 1)..];
        }

        var dash = version.LastIndexOf('-');
        return dash < 0 ? (epoch, version, string.Empty) : (epoch, version[..dash], version[(dash + 1)..]);
    }

    private static int ComparePart(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
    {
        int i = 0, j = 0;
        while (i < left.Length || j < right.Length)
        {
            while ((i < left.Length && !char.IsAsciiDigit(left[i])) || (j < right.Length && !char.IsAsciiDigit(right[j])))
            {
                var order = Weight(left, i) - Weight(right, j);
                if (order != 0)
                {
                    return order;
                }

                i++;
                j++;
            }

            while (i < left.Length && left[i] == '0')
            {
                i++;
            }

            while (j < right.Length && right[j] == '0')
            {
                j++;
            }

            var first = 0;
            while (i < left.Length && char.IsAsciiDigit(left[i]) && j < right.Length && char.IsAsciiDigit(right[j]))
            {
                first = first == 0 ? left[i] - right[j] : first;
                i++;
                j++;
            }

            if (i < left.Length && char.IsAsciiDigit(left[i]))
            {
                return 1;
            }

            if (j < right.Length && char.IsAsciiDigit(right[j]))
            {
                return -1;
            }

            if (first != 0)
            {
                return first;
            }
        }

        return 0;
    }

    /// <summary>« ~ » avant la fin, la fin avant les lettres, les lettres avant le reste.</summary>
    private static int Weight(ReadOnlySpan<char> text, int index) => index >= text.Length || char.IsAsciiDigit(text[index]) ? 0
        : text[index] == '~' ? -1
        : char.IsAsciiLetter(text[index]) ? text[index]
        : text[index] + 256;
}
