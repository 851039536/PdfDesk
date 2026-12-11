namespace PdfDesk.Opening;

/// <summary>
/// Finds the PDF path in a raw command line or activation-arguments string.
/// The shell quotes paths that contain spaces ("C:\FW\FW Release Note.pdf"), so the
/// arguments cannot be split on spaces: a quoted segment is one argument, quotes removed.
/// </summary>
public static class CommandLineFile
{
    /// <summary>Returns the first existing .pdf path in <paramref name="arguments"/>, or null.</summary>
    public static string? FindPdfPath(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
        {
            return null;
        }

        // A launch activation can pass the bare path, quotes included or not.
        string whole = TrimQuotes(arguments.Trim());
        if (IsExistingPdf(whole))
        {
            return whole;
        }

        foreach (string token in Tokenize(arguments))
        {
            string candidate = TrimQuotes(token);
            if (IsExistingPdf(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>Returns the first existing .pdf path among already-split arguments.</summary>
    public static string? FindPdfPath(IEnumerable<string> arguments)
    {
        foreach (string raw in arguments)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string candidate = TrimQuotes(raw.Trim());
            if (IsExistingPdf(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static bool IsExistingPdf(string candidate)
    {
        return candidate.Length > 0
            && candidate.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
            && File.Exists(candidate);
    }

    private static string TrimQuotes(string value)
    {
        return value.Length >= 2 && value[0] == '"' && value[^1] == '"'
            ? value[1..^1]
            : value;
    }

    /// <summary>
    /// Splits a Windows command line into arguments: double quotes group spaces and are
    /// dropped, everything else is kept verbatim. Backslashes in paths are not escapes.
    /// </summary>
    private static IEnumerable<string> Tokenize(string commandLine)
    {
        var token = new System.Text.StringBuilder();
        bool quoted = false;
        bool started = false;

        foreach (char c in commandLine)
        {
            if (c == '"')
            {
                quoted = !quoted;
                started = true;
                continue;
            }

            if (!quoted && char.IsWhiteSpace(c))
            {
                if (started || token.Length > 0)
                {
                    yield return token.ToString();
                    token.Clear();
                    started = false;
                }

                continue;
            }

            token.Append(c);
            started = true;
        }

        if (started || token.Length > 0)
        {
            yield return token.ToString();
        }
    }
}
