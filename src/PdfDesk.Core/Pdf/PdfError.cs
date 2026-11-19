namespace PdfDesk.Pdf;

public enum PdfError
{
    Success = 0,
    Unknown = 1,
    File = 2,
    Format = 3,
    Password = 4,
    Security = 5,
    Page = 6,
    XfaLoad = 7,
    XfaLayout = 8,
}

public sealed class PdfiumException : Exception
{
    public PdfiumException(PdfError error, string? path)
        : base(FormatMessage(error, path))
    {
        Error = error;
        Path = path;
    }

    public PdfError Error { get; }

    public string? Path { get; }

    public bool IsPasswordError => Error == PdfError.Password;

    private static string FormatMessage(PdfError error, string? path)
    {
        string detail = error switch
        {
            PdfError.File => "文件不存在或无法打开",
            PdfError.Format => "文件不是有效的 PDF 或已损坏",
            PdfError.Password => "需要密码或密码错误",
            PdfError.Security => "不支持的加密方式",
            PdfError.Page => "页面不存在或内容损坏",
            PdfError.XfaLoad or PdfError.XfaLayout => "XFA 表单解析失败",
            _ => "未知错误",
        };

        return path is null ? detail : $"{detail}：{path}";
    }
}
