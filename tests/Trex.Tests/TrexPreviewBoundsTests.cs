using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using Trex.Core.Attachments;

namespace Trex.Tests;

public sealed class TrexPreviewBoundsTests
{
    [Fact]
    public async Task Xml_external_entities_cannot_read_unrelated_local_files()
    {
        using var box = new Sandbox("preview-dtd"); var secret=Path.Combine(box.Root,"private.txt"); File.WriteAllText(secret,"DO_NOT_READ_THIS_FILE");
        var document=Path.Combine(box.Root,"malicious.docx");
        using(var archive=ZipFile.Open(document,ZipArchiveMode.Create))
        using(var writer=new StreamWriter(archive.CreateEntry("word/document.xml").Open()))
            writer.Write($"<!DOCTYPE document [<!ENTITY xxe SYSTEM '{new Uri(secret).AbsoluteUri}'>]><document><p><t>&xxe;</t></p></document>");
        var preview=await FilePreviewService.LoadAsync(document,CancellationToken.None);
        Assert.False(preview.Supported); Assert.DoesNotContain("DO_NOT_READ_THIS_FILE",preview.Text+preview.Limitation);
    }

    [Fact]
    public async Task Pdf_decompression_bomb_is_bounded()
    {
        using var box=new Sandbox("preview-pdf-bomb"); var path=Path.Combine(box.Root,"bomb.pdf");
        using var compressed=new MemoryStream();
        using(var compressor=new ZLibStream(compressed,CompressionLevel.SmallestSize,true))
        using(var writer=new StreamWriter(compressor)) writer.Write(new string('x',FilePreviewService.MaxXmlChars+1));
        using(var file=File.Create(path))
        {
            file.Write(System.Text.Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj << /Filter /FlateDecode >>\nstream\n"));
            file.Write(compressed.ToArray()); file.Write(System.Text.Encoding.ASCII.GetBytes("\nendstream\nendobj\n%%EOF"));
        }
        var result=await FilePreviewService.LoadAsync(path,CancellationToken.None);
        Assert.False(result.Supported); Assert.Contains("limit",result.Limitation);
    }

    [Fact]
    public async Task Large_text_measurement_records_bounded_preview_without_scanning_full_file()
    {
        using var box=new Sandbox("preview-benchmark"); var path=Path.Combine(box.Root,"large.log");
        await File.WriteAllTextAsync(path,new string('x',10_000_000));
        var samples=new List<double>(); var allocationStart=GC.GetTotalAllocatedBytes();
        for(var i=0;i<10;i++)
        {
            var timer=Stopwatch.StartNew(); var result=await FilePreviewService.LoadAsync(path,CancellationToken.None); timer.Stop();
            Assert.Equal(FilePreviewService.MaxTextChars,result.Text.Length); Assert.True(result.Truncated); samples.Add(timer.Elapsed.TotalMilliseconds);
        }
        var repository=new DirectoryInfo(AppContext.BaseDirectory);
        while(repository is not null&&!File.Exists(Path.Combine(repository.FullName,"Trex.slnx"))) repository=repository.Parent;
        var output=Path.Combine(repository!.FullName,".tmp","trex-intelligence-file-benchmark.json");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.WriteAllText(output,JsonSerializer.Serialize(new {Scenario="10 MB text; first 120,000 characters; 10 sequential local reads",SamplesMs=samples,MeanMs=samples.Average(),ProcessAllocationDeltaBytes=GC.GetTotalAllocatedBytes()-allocationStart,Note="Managed allocation includes concurrent test activity. Hot OS cache; not a before/after claim."},new JsonSerializerOptions{WriteIndented=true}));
    }
}
