using System.Text.RegularExpressions;

namespace Swiftlet.Application.Sync;

/// <summary>
/// Finds the verification code (one-time password) in a message, so the new mail pop-up can offer to copy it.
/// A code counts only when a keyword such as "verification code" stands close to it, which keeps order numbers,
/// amounts, years, zip codes and phone numbers from being mistaken for one.
/// </summary>
public static partial class VerificationCodeExtractor
{
    /// <summary>
    /// The number of characters of the body that are looked at.
    /// </summary>
    private const int MaxBodyLength = 2000;

    /// <summary>
    /// How far before a keyword a code may stand.
    /// </summary>
    private const int WindowBefore = 30;

    /// <summary>
    /// How far after a keyword a code may stand.
    /// </summary>
    private const int WindowAfter = 40;

    /// <summary>
    /// Finds the code of a message.
    /// </summary>
    /// <param name="subject">The subject; may be <see langword="null"/>.</param>
    /// <param name="bodyText">The plain-text body; may be <see langword="null"/>.</param>
    /// <returns>The code, or <see langword="null"/> when the message has none.</returns>
    public static string? Find(string? subject, string? bodyText)
    {
        var body = string.IsNullOrEmpty(bodyText) || bodyText.Length <= MaxBodyLength ? bodyText : bodyText[..MaxBodyLength];
        var code = FindIn(subject) ?? FindIn(body);
        if (code is not null)
        {
            return code;
        }

        // The subject announces a code and the body is only the code, as banks and Google write it.
        return HasKeyword(subject) ? FindAloneOnLine(body) : null;
    }

    /// <summary>
    /// Determines whether a text holds a keyword that announces a code.
    /// </summary>
    /// <param name="text">The text; may be <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if it does.</returns>
    private static bool HasKeyword(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        try
        {
            return Keyword().IsMatch(text);
        }
        catch (RegexMatchTimeoutException)
        {
            // A pathological text has no keyword worth finding.
            return false;
        }
    }

    /// <summary>
    /// Finds a code that is the only thing on its line.
    /// </summary>
    /// <param name="text">The text; may be <see langword="null"/>.</param>
    /// <returns>The code, or <see langword="null"/>.</returns>
    private static string? FindAloneOnLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }

                var match = Candidate().Match(trimmed);
                if (match.Success && match.Length == trimmed.Length && IsPlausible(trimmed, match))
                {
                    return Normalize(match.Value);
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // A pathological text: there is no code to offer.
            return null;
        }

        return null;
    }

    /// <summary>
    /// Finds the code in one text: the candidate nearest to any keyword.
    /// </summary>
    /// <param name="text">The text; may be <see langword="null"/>.</param>
    /// <returns>The code, or <see langword="null"/>.</returns>
    private static string? FindIn(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            var candidates = Candidate().Matches(text).Where(m => IsPlausible(text, m)).ToList();
            if (candidates.Count == 0)
            {
                return null;
            }

            Match? best = null;
            var bestDistance = int.MaxValue;
            foreach (Match keyword in Keyword().Matches(text))
            {
                var keywordEnd = keyword.Index + keyword.Length;
                foreach (var candidate in candidates)
                {
                    var after = candidate.Index >= keywordEnd;
                    var distance = after ? candidate.Index - keywordEnd : keyword.Index - (candidate.Index + candidate.Length);
                    if (distance < 0 || distance > (after ? WindowAfter : WindowBefore) || distance >= bestDistance)
                    {
                        continue;
                    }

                    best = candidate;
                    bestDistance = distance;
                }
            }

            return best is null ? null : Normalize(best.Value);
        }
        catch (RegexMatchTimeoutException)
        {
            // A pathological text: there is no code to offer, and the mail itself is unaffected.
            return null;
        }
    }

    /// <summary>
    /// Removes the separator of a code written in two groups, such as <c>123 456</c>.
    /// </summary>
    /// <param name="code">The code as written.</param>
    /// <returns>The code to copy.</returns>
    private static string Normalize(string code)
    {
        return code.Replace(" ", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
    }

    /// <summary>
    /// Rejects candidates that are part of something else: an amount, a percentage, a decimal, a time, a phone number,
    /// a date, or a number with a unit such as minutes.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="match">The candidate.</param>
    /// <returns><see langword="true"/> if the candidate may be a code.</returns>
    private static bool IsPlausible(string text, Match match)
    {
        if (match.Index > 0)
        {
            var before = text[match.Index - 1];
            if (before is '$' or '¥' or '￥' or '€' or '£' or '.' or ',' or '/')
            {
                return false;
            }

            // "555-1234" is a phone number, while "G-123456" is a code with a prefix.
            if (before == '-' && match.Index > 1 && char.IsDigit(text[match.Index - 2]))
            {
                return false;
            }

            // "December 10, 2026" is a date.
            var start = Math.Max(0, match.Index - 20);
            if (DatePrefix().IsMatch(text.AsSpan(start, match.Index - start)))
            {
                return false;
            }
        }

        var end = match.Index + match.Length;
        if (end < text.Length)
        {
            var after = text[end];
            if (after is '%' or '/')
            {
                return false;
            }

            if (end + 1 < text.Length && char.IsDigit(text[end + 1]) && after is '.' or ',' or '-' or ':')
            {
                return false;
            }

            if (UnitSuffix().IsMatch(text.AsSpan(end, Math.Min(12, text.Length - end))))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Matches the words that announce a code, in English, Simplified and Traditional Chinese. A bare "code" does not
    /// count, because zip, promo and area codes are no verification codes.
    /// </summary>
    /// <returns>The compiled regex.</returns>
    [GeneratedRegex(
        @"验证码|校验码|动态码|确认码|驗證碼|校驗碼|確認碼|動態碼|(?:verification|security|confirmation|authentication|access|login|sign-in|one-time)\s+(?:code|passcode|pin)|one-time\s+password|\byour\s+code\b|passcode|\bOTP\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 2000)]
    private static partial Regex Keyword();

    /// <summary>
    /// Matches what a code looks like: 4 to 8 digits, two groups of 3 digits, or 5 to 8 upper-case letters and
    /// digits with at least one of each, not part of a longer word or number.
    /// </summary>
    /// <returns>The compiled regex.</returns>
    [GeneratedRegex(
        @"(?<![A-Za-z0-9])(?:\d{3}[ -]\d{3}(?![A-Za-z0-9])|\d{4,8}|(?=[A-Z0-9]{5,8}(?![A-Za-z0-9]))(?=[A-Z0-9]*\d)(?=[A-Z0-9]*[A-Z])[A-Z0-9]{5,8})(?![A-Za-z0-9])",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 2000)]
    private static partial Regex Candidate();

    /// <summary>
    /// Matches the end of a text that is a month and a day, so the number after it is a year.
    /// </summary>
    /// <returns>The compiled regex.</returns>
    [GeneratedRegex(
        @"(?:jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*\.?\s+\d{1,2},?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 2000)]
    private static partial Regex DatePrefix();

    /// <summary>
    /// Matches a unit word at the start of a text, which makes the number before it a duration or an amount.
    /// </summary>
    /// <returns>The compiled regex.</returns>
    [GeneratedRegex(
        @"^\s*(?:minutes?|mins?|seconds?|secs?|hours?|hrs?|days?|USD|EUR|CNY|RMB|元|分钟|分鐘|秒|小时|小時|天)(?![A-Za-z])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 2000)]
    private static partial Regex UnitSuffix();
}
