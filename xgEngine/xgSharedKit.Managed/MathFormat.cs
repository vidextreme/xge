// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;

// Shared formatting and parsing for the math value types (IFormattable / TryParse).
// Accepted input: an optional type name, then components separated by commas, semicolons
// or spaces, optionally wrapped in () [] or {}: "1, 2, 3", "(1 2 3)", "Vector3(1, 2, 3)".

namespace xg.math
{
    internal static class MathFormat
    {
        public static string Format(string typeName, string? format, IFormatProvider? provider, ReadOnlySpan<float> components)
        {
            provider ??= CultureInfo.InvariantCulture;
            format ??= "F4";
            var sb = new System.Text.StringBuilder(typeName.Length + components.Length * 10);
            sb.Append(typeName).Append('(');
            for (int i = 0; i < components.Length; ++i)
            {
                if (i > 0)
                    sb.Append(", ");
                sb.Append(components[i].ToString(format, provider));
            }
            return sb.Append(')').ToString();
        }

        public static bool TryParse(ReadOnlySpan<char> text, Span<float> components, IFormatProvider? provider = null)
        {
            provider ??= CultureInfo.InvariantCulture;
            text = text.Trim();
            int open = text.IndexOfAny('(', '[', '{');
            if (open >= 0)
            {
                for (int i = 0; i < open; ++i)
                    if (!char.IsLetterOrDigit(text[i]) && text[i] != '_' && text[i] != '.')
                        return false;
                char close = text[open] == '(' ? ')' : (text[open] == '[' ? ']' : '}');
                if (text.Length == 0 || text[^1] != close)
                    return false;
                text = text[(open + 1)..^1];
            }
            int count = 0;
            int pos = 0;
            while (pos < text.Length)
            {
                while (pos < text.Length && IsSeparator(text[pos]))
                    ++pos;
                if (pos >= text.Length)
                    break;
                int start = pos;
                while (pos < text.Length && !IsSeparator(text[pos]))
                    ++pos;
                if (count >= components.Length)
                    return false;
                if (!float.TryParse(text[start..pos], NumberStyles.Float, provider, out components[count]))
                    return false;
                ++count;
            }
            return count == components.Length;
        }

        private static bool IsSeparator(char c) => c == ',' || c == ';' || char.IsWhiteSpace(c);
    }
}
