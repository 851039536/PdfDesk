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

    /// <summary>
    /// 页面自身 /Rotate 与用户额外旋转的合成角度（0..3）。
    /// 所有「显示坐标」推导都必须走这里，避免各处手写 (Rotation + user) &amp; 3 时漏掉掩码。
    /// </summary>
    public int TotalRotation(int userRotation) => (Rotation + userRotation) & 3;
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
