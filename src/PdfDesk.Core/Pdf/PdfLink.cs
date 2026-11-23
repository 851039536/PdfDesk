namespace PdfDesk.Pdf;

/// <summary>
/// A link annotation. The rectangle is in PDF page space (origin bottom-left,
/// y increases upward), i.e. unaffected by /Rotate or the user's rotation.
/// </summary>
public readonly record struct PdfLink(
    double Left,
    double Bottom,
    double Right,
    double Top,
    int DestinationPage,
    double DestinationYPoints,
    string? Uri)
{
    public bool HasArea => Right > Left && Top > Bottom;

    public bool IsInternal => DestinationPage >= 0;

    public bool IsExternal => !string.IsNullOrEmpty(Uri);

    public bool Contains(double x, double y)
    {
        return HasArea && x >= Left && x <= Right && y >= Bottom && y <= Top;
    }

    /// <summary>
    /// Topmost link at a page-space point. Link annotations are enumerated from the
    /// bottom of the z-order up, so the last match is the one the user sees on top.
    /// </summary>
    public static PdfLink? FindAt(IReadOnlyList<PdfLink> links, double x, double y)
    {
        for (int i = links.Count - 1; i >= 0; i--)
        {
            if (links[i].Contains(x, y))
            {
                return links[i];
            }
        }

        return null;
    }
}
