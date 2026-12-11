namespace PdfDesk.Ocr;

/// <summary>
/// 一行识别文本及其在 PDF 用户空间中的包围盒（原点左下、y 向上，与 <c>PdfCharBox</c> 同约定）。
/// 坐标在识别完成时就换算好，之后缩放/旋转都用页面变换统一处理。
/// </summary>
public sealed record OcrLine(
    string Text,
    float Confidence,
    double Left,
    double Bottom,
    double Right,
    double Top)
{
    public double Width => Right - Left;

    public double Height => Top - Bottom;

    public double CenterY => (Top + Bottom) / 2;
}
