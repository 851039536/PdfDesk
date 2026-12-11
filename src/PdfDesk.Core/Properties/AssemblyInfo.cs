using System.Runtime.CompilerServices;

// 单测需要断言翻译请求体/错误映射等纯函数（internal 即可，不必为测试放宽公开 API）。
[assembly: InternalsVisibleTo("PdfDesk.Core.Tests")]
[assembly: InternalsVisibleTo("PdfDesk.Integration.Tests")]
