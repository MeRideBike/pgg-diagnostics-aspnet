namespace PGG.Diagnostics.AspNetCore.Logging;

/// <summary>
/// Shared log-injection and terminal-escape sanitizer neutralizing C0/DEL/C1 controls
/// (including ESC <c>0x1B</c> and CSI <c>0x9B</c>), Unicode line/paragraph separators
/// (<c>U+2028</c>/<c>U+2029</c>), and bidirectional override/isolate controls while preserving
/// UTF-16 surrogate pairs on truncation.
/// </summary>
internal static class LogSanitizer
{
    public static bool IsUnsafeChar(char c, bool allowNewlines)
    {
        if (allowNewlines && c is '\r' or '\n')
            return false;

        if (char.IsControl(c))
            return true;

        return c is '\u2028' or '\u2029'
            or '\u200E' or '\u200F' or '\u061C'
            or (>= '\u202A' and <= '\u202E')
            or (>= '\u2066' and <= '\u2069');
    }

    public static string Sanitize(string? input, int maxLength, bool allowNewlines = false)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        int len = SafeTruncateLength(input, maxLength);
        if (len == 0)
            return string.Empty;

        bool needsClean = len != input.Length;
        if (!needsClean)
        {
            for (int i = 0; i < len; i++)
            {
                if (IsUnsafeChar(input[i], allowNewlines))
                {
                    needsClean = true;
                    break;
                }
            }
        }

        if (!needsClean)
            return input;

        return string.Create(len, (Input: input, AllowNewlines: allowNewlines), static (span, state) =>
        {
            for (int i = 0; i < span.Length; i++)
            {
                char c = state.Input[i];
                span[i] = IsUnsafeChar(c, state.AllowNewlines) ? ' ' : c;
            }
        });
    }

    private static int SafeTruncateLength(string s, int maxLength)
    {
        if (maxLength <= 0)
            return 0;
        if (s.Length <= maxLength)
            return s.Length;
        if (char.IsHighSurrogate(s[maxLength - 1]))
            return maxLength - 1;
        return maxLength;
    }
}
