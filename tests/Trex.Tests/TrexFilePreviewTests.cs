using System.IO.Compression;
using Trex.Core.Attachments;

namespace Trex.Tests;

public sealed class TrexFilePreviewTests
{
    [Fact]
    public void Sparse_spreadsheet_values_keep_cell_coordinates_and_bounded_far_columns()
    {
        using var box = new Sandbox("preview-sparse-sheet");
        var path = Path.Combine(box.Root, "sparse.xlsx");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("xl/worksheets/sheet1.xml").Open()))
            writer.Write("<worksheet><row r='1'><c r='A1' t='inlineStr'><is><t>Name</t></is></c><c r='B1' t='inlineStr'><is><t>Age</t></is></c><c r='C1' t='inlineStr'><is><t>Salary</t></is></c></row><row r='2'><c r='A2' t='inlineStr'><is><t>Alice</t></is></c><c r='C2'><v>42000</v></c><c r='XFD2'><v>7</v></c></row></worksheet>");
        var text = AttachmentService.ExtractOfficeText(path);
        Assert.Contains("A1=Name", text); Assert.Contains("B1=Age", text); Assert.Contains("C1=Salary", text);
        Assert.Contains("A2=Alice", text); Assert.Contains("C2=42000", text); Assert.Contains("XFD2=7", text);
        Assert.DoesNotContain("B2=42000", text);
        Assert.True(text.Length < 300); // no thousands of padding cells for XFD
    }

    [Theory]
    [InlineData("XFE1")]
    [InlineData("A1048577")]
    [InlineData("A0")]
    public async Task Spreadsheet_references_outside_supported_grid_are_refused(string reference)
    {
        using var box = new Sandbox("preview-invalid-grid");
        var path = Path.Combine(box.Root, "invalid.xlsx");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("xl/worksheets/sheet1.xml").Open()))
            writer.Write($"<worksheet><row><c r='{reference}'><v>1</v></c></row></worksheet>");
        var preview = await FilePreviewService.LoadAsync(path, default);
        Assert.False(preview.Supported);
    }

    [Fact]
    public void Office_without_safe_extraction_is_withheld_consistently_with_disclosure()
    {
        using var box = new Sandbox("preview-office-refusal");
        var core = box.Core();
        var office = new Attachment { Path = "broken.docx", Name = "broken.docx", Kind = AttachmentKind.Office };
        foreach (var adapter in new[] { core.Registry.Get("codex")!, core.Registry.Get("hermes")! })
        {
            var plan = AttachmentService.Plan([office], [(adapter, (string?)null, false)]).Single().Lines.Single();
            Assert.Contains("not sent", plan);
            Assert.Contains("original Office file withheld", plan);
            Assert.Empty(AttachmentService.ForAdapter([office], adapter, false));
        }
        var converted = office with { ExtractedTextPath = "converted.txt" };
        Assert.Single(AttachmentService.ForAdapter([converted], core.Registry.Get("codex")!, false));
        Assert.Contains("plus the original file", AttachmentService.Plan([converted], [(core.Registry.Get("codex")!, (string?)null, false)]).Single().Lines.Single());
    }

    [Theory]
    [InlineData(".txt")]
    [InlineData(".jsonl")]
    [InlineData(".yaml")]
    public async Task Text_preview_is_bounded_and_cancellable(string extension)
    {
        using var box = new Sandbox("preview-text");
        var path = Path.Combine(box.Root, "large" + extension);
        await File.WriteAllTextAsync(path, new string('x', 500_000));
        var preview = await FilePreviewService.LoadAsync(path, CancellationToken.None);
        Assert.True(preview.Truncated);
        Assert.InRange(preview.Text.Length, 1, FilePreviewService.MaxTextChars);
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FilePreviewService.LoadAsync(path, cancel.Token));
    }

    [Theory]
    [InlineData(".docx", "word/document.xml", "<document><p><t>Review Arabic مرحبا</t></p></document>")]
    [InlineData(".pptx", "ppt/slides/slide1.xml", "<slide><p><t>Review Arabic مرحبا</t></p></slide>")]
    [InlineData(".xlsx", "xl/worksheets/sheet1.xml", "<worksheet><row><c t='inlineStr'><is><t>Review Arabic مرحبا</t></is></c></row></worksheet>")]
    public async Task Office_preview_extracts_only_text_with_explicit_limits(string extension, string entry, string xml)
    {
        using var box = new Sandbox("preview-office");
        var path = Path.Combine(box.Root, "sample" + extension);
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry(entry).Open())) writer.Write(xml);
        var result = await FilePreviewService.LoadAsync(path, CancellationToken.None);
        Assert.Contains("Review Arabic مرحبا", result.Text);
        Assert.Contains("formatting", result.Limitation);
    }

    [Fact]
    public async Task Office_zip_bomb_and_dtd_are_rejected()
    {
        using var box = new Sandbox("preview-malformed");
        var path = Path.Combine(box.Root, "bomb.docx");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("word/document.xml").Open()))
            writer.Write(new string('x', FilePreviewService.MaxXmlChars + 1));
        var result = await FilePreviewService.LoadAsync(path, CancellationToken.None);
        Assert.False(result.Supported);
        Assert.Contains("limit", result.Limitation);
        Assert.Throws<System.IO.InvalidDataException>(() => AttachmentService.ExtractOfficeText(path));
    }

    [Fact]
    public async Task Pdf_literal_text_subset_is_useful_and_does_not_claim_layout_or_ocr()
    {
        using var box = new Sandbox("preview-pdf");
        var path = Path.Combine(box.Root, "sample.pdf");
        await File.WriteAllTextAsync(path, "%PDF-1.4\n1 0 obj << /Length 40 >>\nstream\nBT /F1 12 Tf (Design review) Tj ET\nendstream\nendobj\n%%EOF");
        var result = await FilePreviewService.LoadAsync(path, CancellationToken.None);
        Assert.Contains("Design review", result.Text);
        Assert.Contains("OCR", result.Limitation);
        Assert.Contains("subset", result.Limitation);
    }

    [Fact]
    public async Task Svg_script_and_remote_references_are_never_rendered()
    {
        using var box = new Sandbox("preview-svg");
        var path = Path.Combine(box.Root, "unsafe.svg");
        await File.WriteAllTextAsync(path, "<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script><image href='https://example.org/private'/></svg>");
        var result = await FilePreviewService.LoadAsync(path, CancellationToken.None);
        Assert.False(result.Supported);
        Assert.Contains("unsafe", result.Limitation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Read_files_does_not_prove_vision_and_text_only_provider_explains_omission()
    {
        using var box = new Sandbox("preview-plan");
        var core = box.Core();
        var image = new Attachment { Path = "design.png", Name = "design.png", Kind = AttachmentKind.Image };
        var plans = AttachmentService.Plan([image], [(core.Registry.Get("hermes")!, null, false), (core.Registry.Get("codex")!, "gpt-5.6-luna", true)]);
        Assert.Contains("not sent", plans[0].Lines.Single());
        Assert.Equal("design.png: image", plans[1].Lines.Single());
    }
}
