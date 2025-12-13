using Godot;

#nullable enable

namespace Thundertonic.Worldbuilder.Core;

/// <summary>
/// Abstract base for voxels that require a constituent substance.
/// Examples: SmoothVoxel, CubeVoxel, ChamferVoxel.
/// </summary>
[GlobalClass]
public abstract partial class ShapedVoxel : Voxel
{
    /// <summary>
    /// The substance that forms this voxel's material properties.
    /// </summary>
    [Export]
    public Substance? Constituent { get; set; }
}
