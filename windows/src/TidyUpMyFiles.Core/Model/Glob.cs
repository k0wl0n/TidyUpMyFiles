namespace TidyUpMyFiles.Core.Model;

/// <summary>Shell-style pattern matching (<c>*</c>, <c>?</c>, <c>[abc]</c>), case-insensitive.</summary>
internal static class Glob
{
    public static bool IsMatch(string pattern, string text) => Match(pattern, 0, text, 0);

    private static bool Match(string pattern, int p, string text, int t)
    {
        while (p < pattern.Length)
        {
            switch (pattern[p])
            {
                case '*':
                    while (p < pattern.Length && pattern[p] == '*')
                    {
                        p++;
                    }
                    if (p == pattern.Length)
                    {
                        return true;
                    }
                    for (var start = t; start <= text.Length; start++)
                    {
                        if (Match(pattern, p, text, start))
                        {
                            return true;
                        }
                    }
                    return false;
                case '?':
                    if (t >= text.Length)
                    {
                        return false;
                    }
                    p++;
                    t++;
                    break;
                case '[' when TryMatchSet(pattern, p, text, t, out var matched, out var next):
                    if (!matched)
                    {
                        return false;
                    }
                    p = next;
                    t++;
                    break;
                default:
                    if (t >= text.Length || !SameCharacter(pattern[p], text[t]))
                    {
                        return false;
                    }
                    p++;
                    t++;
                    break;
            }
        }
        return t == text.Length;
    }

    private static bool TryMatchSet(string pattern, int open, string text, int t, out bool matched, out int next)
    {
        matched = false;
        next = open;
        var close = open + 2 < pattern.Length ? pattern.IndexOf(']', open + 2) : -1;
        if (close < 0)
        {
            return false;
        }
        if (t >= text.Length)
        {
            next = close + 1;
            return true;
        }
        var negated = pattern[open + 1] is '!' or '^';
        var index = open + (negated ? 2 : 1);
        var inSet = false;
        while (index < close)
        {
            if (index + 2 < close && pattern[index + 1] == '-')
            {
                var low = char.ToLowerInvariant(pattern[index]);
                var high = char.ToLowerInvariant(pattern[index + 2]);
                var c = char.ToLowerInvariant(text[t]);
                inSet |= c >= low && c <= high;
                index += 3;
            }
            else
            {
                inSet |= SameCharacter(pattern[index], text[t]);
                index++;
            }
        }
        matched = inSet != negated;
        next = close + 1;
        return true;
    }

    private static bool SameCharacter(char a, char b) => char.ToLowerInvariant(a) == char.ToLowerInvariant(b);
}
