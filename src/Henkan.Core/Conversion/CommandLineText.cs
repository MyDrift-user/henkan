using System.Text;

namespace Henkan.Core.Conversion;

/// <summary>Reads a raw Windows command line, as a packaged activation hands it over.</summary>
public static class CommandLineText
{
    /// <summary>
    /// Splits a command line the way the C runtime does: whitespace separates, double quotes
    /// group, backslashes are halved before a quote and literal elsewhere.
    /// </summary>
    public static IReadOnlyList<string> Split(string commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);

        var result = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;
        bool hasToken = false;

        for (int i = 0; i < commandLine.Length; i++)
        {
            char c = commandLine[i];

            // Each pair of backslashes before a quote is one backslash, and an odd one out
            // makes the quote literal. So "C:\dir\\" is C:\dir\ and a path keeps its last slash.
            if (c == '\\')
            {
                int run = 1;
                while (i + run < commandLine.Length && commandLine[i + run] == '\\')
                {
                    run++;
                }

                bool quoteFollows = i + run < commandLine.Length && commandLine[i + run] == '"';
                current.Append('\\', quoteFollows ? run / 2 : run);
                hasToken = true;
                i += run - 1;

                if (quoteFollows && run % 2 == 1)
                {
                    current.Append('"');
                    i++;
                }

                continue;
            }

            if (c == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
                continue;
            }

            if (!inQuotes && char.IsWhiteSpace(c))
            {
                if (hasToken)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }

                continue;
            }

            current.Append(c);
            hasToken = true;
        }

        if (hasToken)
        {
            result.Add(current.ToString());
        }

        return result;
    }
}
