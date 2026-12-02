using System;

namespace CarpaNet;

/// <summary>
/// Syntax checks for atproto identifiers.
/// </summary>
public static class ATSyntax
{
    /// <summary>
    /// Whether the value is a syntactically valid DID.
    /// </summary>
    public static bool IsDid(string? value)
    {
        return !string.IsNullOrEmpty(value) && DIDValidator.EnsureValidDid(value!) && DIDValidator.EnsureValidDidRegex(value!);
    }

    /// <summary>
    /// Whether the value is a syntactically valid NSID.
    /// </summary>
    public static bool IsNsid(string? value)
    {
        if (value == null || value.Length < 5 || value.Length > 253 + 1 + 63)
        {
            return false;
        }

        var segmentCount = 0;
        var segmentStart = 0;
        for (var i = 0; i <= value.Length; i++)
        {
            if (i < value.Length && value[i] != '.')
            {
                var c = value[i];
                if (!IsAsciiLetterOrDigit(c) && c != '-')
                {
                    return false;
                }

                continue;
            }

            var length = i - segmentStart;
            if (length < 1 || length > 63)
            {
                return false;
            }

            var first = value[segmentStart];
            var last = value[i - 1];
            if (first == '-' || last == '-')
            {
                return false;
            }

            if (segmentCount == 0 && IsAsciiDigit(first))
            {
                return false;
            }

            // The name segment has no hyphens and no leading digit
            if (i == value.Length && (IsAsciiDigit(first) || value.IndexOf('-', segmentStart) != -1))
            {
                return false;
            }

            segmentCount++;
            segmentStart = i + 1;
        }

        return segmentCount >= 3;
    }

    /// <summary>
    /// Whether the value is a syntactically valid record key.
    /// </summary>
    public static bool IsRecordKey(string? value)
    {
        if (value == null || value.Length < 1 || value.Length > 512 || value == "." || value == "..")
        {
            return false;
        }

        foreach (var c in value)
        {
            if (!IsAsciiLetterOrDigit(c) && c != '.' && c != '-' && c != '_' && c != ':' && c != '~')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether the value is a syntactically valid TID.
    /// </summary>
    public static bool IsTid(string? value)
    {
        if (value == null || value.Length != 13)
        {
            return false;
        }

        // The first character keeps the top bit clear
        if ("234567abcdefghij".IndexOf(value[0]) < 0)
        {
            return false;
        }

        for (var i = 1; i < value.Length; i++)
        {
            if ("234567abcdefghijklmnopqrstuvwxyz".IndexOf(value[i]) < 0)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsAsciiDigit(char c) => c >= '0' && c <= '9';

    private static bool IsAsciiLetterOrDigit(char c) =>
        (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || IsAsciiDigit(c);
}
