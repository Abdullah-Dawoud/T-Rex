using System.IO.Compression;
using Trex.Core.Skills;

namespace Trex.Tests;

public sealed class TrexSkillArchiveBoundsTests
{
    [Theory]
    [InlineData(0u)]
    [InlineData(4u * 1024 * 1024 - 1)]
    [InlineData(5u * 1024 * 1024)]
    public void Malformed_entry_lengths_are_refused_or_remain_bounded_by_runtime(uint declaredLength)
    {
        using var box = new Sandbox("skill-dishonest-zip");
        var path = Path.Combine(box.Root,"package.zip");
        using(var archive = ZipFile.Open(path,ZipArchiveMode.Create))
        for(var index=0;index<(declaredLength == 0 ? 6 : 1);index++)
        {
            using var entry=archive.CreateEntry($"file-{index}.txt",CompressionLevel.SmallestSize).Open();
            entry.Write(new byte[4*1024*1024]);
        }
        var data=File.ReadAllBytes(path);
        for(var offset=0;offset<data.Length-30;offset++)
        {
            var signature=BitConverter.ToUInt32(data,offset);
            if(signature==0x02014b50) BitConverter.GetBytes(declaredLength).CopyTo(data,offset+24);
            if(signature==0x04034b50) BitConverter.GetBytes(declaredLength).CopyTo(data,offset+22);
        }
        File.WriteAllBytes(path,data);
        var target=Path.Combine(box.Root,"extracted");
        if (declaredLength > 4u * 1024 * 1024)
            Assert.Throws<InvalidDataException>(()=>SafeArchive.Extract(path,target));
        else
        {
            // .NET 10 truncates entry reads at understated header lengths. This is not an expansion bypass.
            SafeArchive.Extract(path,target);
            Assert.All(Directory.EnumerateFiles(target), file => Assert.Equal((long)declaredLength, new FileInfo(file).Length));
        }
        Assert.True(Directory.EnumerateFiles(target,"*",SearchOption.AllDirectories).Sum(file=>new FileInfo(file).Length)<=SafeArchive.MaxTotalBytes);
    }

    [Fact]
    public void Honest_archive_keeps_existing_extraction_behavior()
    {
        using var box=new Sandbox("skill-honest-zip");
        var path=Path.Combine(box.Root,"valid.zip");
        using(var archive=ZipFile.Open(path,ZipArchiveMode.Create))
        using(var writer=new StreamWriter(archive.CreateEntry("SKILL.md").Open())) writer.Write("---\nname: checked\ndescription: Preserve useful extraction.\n---\nRead source.");
        var target=Path.Combine(box.Root,"extracted"); SafeArchive.Extract(path,target);
        Assert.Contains("Preserve useful extraction.",File.ReadAllText(Path.Combine(target,"SKILL.md")));
    }
}
