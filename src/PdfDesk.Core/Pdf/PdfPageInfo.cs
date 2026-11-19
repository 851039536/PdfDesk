namespace PdfDesk.Pdf;

public sealed record PdfPageInfo(
    int Index,
    float WidthPoints,
    float HeightPoints,
    int Rotation,
    string? Label)
{
    // FPDF_GetPageSizeByIndexF already applies /Rotate, so Width/Height are display
    // dimensions. The raw user-space box is recovered by swapping back for odd rotations.
    public float DisplayWidthPoints => WidthPoints;

    public float DisplayHeightPoints => HeightPoints;

    public float RawWidthPoints => Rotation % 2 == 0 ? WidthPoints : HeightPoints;

    public float RawHeightPoints => Rotation % 2 == 0 ? HeightPoints : WidthPoints;
}

public sealed record PdfOutlineNode(
    string Title,
    int PageIndex,
    string? Uri,
    IReadOnlyList<PdfOutlineNode> Children);

public sealed record PdfMetadata(
    string? Title,
    string? Author,
    string? Subject,
    string? Creator,
    string? Producer);
