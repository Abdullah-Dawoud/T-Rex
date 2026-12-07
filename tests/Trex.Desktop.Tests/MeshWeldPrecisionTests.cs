using System.Numerics;
using Trex.Core.Attachments;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Item 160: corners were welded by a key computed in float, which stops being
/// exact past about 3350 units, so separate corners of a large mesh shared a key.
/// </summary>
public sealed class MeshWeldPrecisionTests
{
    // Adjacent floats 0.000244 apart, more than the 1/5000 weld distance.
    // In float, x * 5000 rounds both to 17000002.
    private const float X1 = 3400.000244140625f;
    private const float X2 = 3400.00048828125f;

    [Fact]
    public void Separate_corners_of_a_large_mesh_get_separate_keys()
    {
        Assert.NotEqual(MeshPreview.WeldKey(new Vector3(X1, 0, 0)), MeshPreview.WeldKey(new Vector3(X2, 0, 0)));
        Assert.Equal(MeshPreview.WeldKey(new Vector3(1, 2, 3)), MeshPreview.WeldKey(new Vector3(1.00005f, 2, 3)));
        // Past the int range of the scaled value the key still keeps corners apart.
        Assert.NotEqual(MeshPreview.WeldKey(new Vector3(500_000f, 0, 0)), MeshPreview.WeldKey(new Vector3(500_000.0625f, 0, 0)));
    }

    [Fact]
    public void Faces_that_do_not_share_a_corner_are_not_smoothed_together()
    {
        var flat = new MeshTriangle(new(X1, 0, 0), new(X1 + 1, 0, 0), new(X1, 1, 0));
        var tilted = new MeshTriangle(new(X2, 0, 0), new(X2 + 1, 0, .5f), new(X2, 1, 0));

        var normals = MeshPreview.SmoothNormals([flat, tilted]);

        Assert.All(normals[0], n => Assert.Equal(Vector3.UnitZ, n));
        var own = Vector3.Normalize(new Vector3(-.5f, 0, 1));
        Assert.All(normals[1], n => Assert.True(Vector3.Distance(own, n) < 1e-5f));
    }

    [Fact]
    public void Faces_that_share_a_corner_are_still_smoothed()
    {
        var flat = new MeshTriangle(new(0, 0, 0), new(1, 0, 0), new(0, 1, 0));
        var tilted = new MeshTriangle(new(0, 0, 0), new(1, 0, .5f), new(0, 1, 0));

        var normals = MeshPreview.SmoothNormals([flat, tilted]);

        Assert.True(normals[0][0].X < -.01f);
        Assert.Equal(normals[0][0], normals[1][0]);
    }
}
