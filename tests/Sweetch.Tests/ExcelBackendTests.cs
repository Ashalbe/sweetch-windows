using System.Security.Cryptography;
using ClosedXML.Excel;
using Sweetch.Core;
using Sweetch.Core.Backends;
using Sweetch.Core.Operations;
using UglyToad.PdfPig;

namespace Sweetch.Tests;

public class ExcelBackendTests
{
    [Theory]
    [InlineData("xlsx", "pdf", true)]
    [InlineData("ods", "xlsx", true)]
    [InlineData("xlsm", "ods", true)]
    [InlineData("docx", "pdf", false)]
    [InlineData("xlsx", "pptx", false)]
    public void Supports_only_spreadsheet_routes(string input, string output, bool expected) =>
        Assert.Equal(expected && OperatingSystem.IsWindows(), ExcelBackend.CanConvert(input, output));

    [Fact]
    public async Task Excel_exports_all_sheets_and_preserves_source_and_existing_output()
    {
        var tools = new ToolLocator();
        if (!tools.Has(ExternalTool.Excel)) return;
        var dir = OutputPaths.TempDirectory();
        try
        {
            var input = Path.Combine(dir, "таблица ' $ (Excel).xlsx");
            using (var workbook = new XLWorkbook())
            {
                var summary = workbook.AddWorksheet("Сводка");
                summary.Cell("A1").Value = "Sweetch Excel 12345";
                summary.Cell("A2").FormulaA1 = "SUM(2,3)";
                summary.Cell("A1").Style.Font.Bold = true;
                summary.Column(1).Width = 35;
                workbook.AddWorksheet("Детали").Cell("A1").Value = "Вторая страница";
                workbook.SaveAs(input);
            }
            var hash = SHA256.HashData(await File.ReadAllBytesAsync(input));
            var context = new OperationContext { Tools = tools, OutputDirectory = dir };
            var ops = Catalog.Build();
            async Task<IReadOnlyList<string>> Run(string target, string path)
            {
                var op = ops.Single(o => o.Id == "sheet.to." + target);
                var items = new[] { new FileItem(path) };
                Assert.True(op.IsAvailable(tools, items));
                return (await op.ExecuteAsync(items, context)).Outputs;
            }

            var pdf = Assert.Single(await Run("pdf", input));
            using (var document = PdfDocument.Open(pdf))
            {
                Assert.Equal(2, document.NumberOfPages);
                Assert.Contains("Sweetch Excel 12345", document.GetPage(1).Text);
                Assert.Contains(document.GetPage(1).GetWords(), word => word.Text == "5");
            }
            var pdfHash = SHA256.HashData(await File.ReadAllBytesAsync(pdf));
            var secondPdf = Assert.Single(await Run("pdf", input));
            Assert.NotEqual(pdf, secondPdf);
            Assert.Equal(pdfHash, SHA256.HashData(await File.ReadAllBytesAsync(pdf)));

            var ods = Assert.Single(await Run("ods", input));
            var xlsx = Assert.Single(await Run("xlsx", ods));
            using (var back = new XLWorkbook(xlsx))
            {
                Assert.Equal(2, back.Worksheets.Count);
                Assert.Equal("Sweetch Excel 12345", back.Worksheet("Сводка").Cell("A1").GetString());
                var formulaCell = back.Worksheet("Сводка").Cell("A2");
                Assert.True(formulaCell.CachedValue.IsNumber,
                    $"Formula={formulaCell.FormulaA1}; cached={formulaCell.CachedValue}; calculated={formulaCell.Value}");
                Assert.Equal(5, formulaCell.CachedValue.GetNumber());
                Assert.True(back.Worksheet("Сводка").Cell("A2").HasFormula);
                Assert.True(back.Worksheet("Сводка").Cell("A1").Style.Font.Bold);
            }
            var csv = await Run("csv", ods);
            Assert.Equal(2, csv.Count);
            Assert.Contains(csv, file => File.ReadAllText(file).Contains("Вторая страница"));
            Assert.Equal(hash, SHA256.HashData(await File.ReadAllBytesAsync(input)));
            Assert.Empty(Directory.GetFiles(dir, "*.part.*"));
        }
        finally { OutputPaths.TryDelete(dir); }
    }

    [Fact]
    public async Task Invalid_workbook_fails_without_partial_output()
    {
        var tools = new ToolLocator();
        if (!tools.Has(ExternalTool.Excel)) return;
        var dir = OutputPaths.TempDirectory();
        try
        {
            var input = Path.Combine(dir, "invalid.xlsx");
            await File.WriteAllTextAsync(input, "This is not an Excel workbook.");
            await Assert.ThrowsAsync<ConversionException>(() => ExcelBackend.ConvertAsync(
                new FileItem(input), "pdf", new OperationContext { Tools = tools, OutputDirectory = dir }));
            Assert.Single(Directory.GetFiles(dir));
        }
        finally { OutputPaths.TryDelete(dir); }
    }

    [Fact]
    public async Task Cancellation_does_not_start_excel_or_create_output()
    {
        var tools = new ToolLocator();
        if (!tools.Has(ExternalTool.Excel)) return;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ExcelBackend.ConvertAsync(
            new FileItem("unused.xlsx"), "pdf", new OperationContext { Tools = tools, CancellationToken = cancellation.Token }));
    }
}
