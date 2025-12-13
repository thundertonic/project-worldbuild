using Godot;

#nullable enable

namespace Thundertonic.Worldbuilder.Core;

/// <summary>
/// Defines the axis along which the chamfer slope runs.
/// </summary>
public enum ChamferFacing
{
    X,
    Y,
    Z
}

/// <summary>
/// Defines the rotation of the chamfer around its facing axis (0°, 90°, 180°, 270°).
/// </summary>
public enum ChamferRotation
{
    Deg0,
    Deg90,
    Deg180,
    Deg270
}

/// <summary>
/// A voxel with a sloped/chamfered geometry.
/// The slope is parameterized by facing axis and rotation around that axis.
/// </summary>
[GlobalClass]
public partial class ChamferVoxel : ShapedVoxel
{
    /// <summary>
    /// The axis along which the chamfer slope runs.
    /// </summary>
    [Export]
    public ChamferFacing Facing { get; set; } = ChamferFacing.X;

    /// <summary>
    /// The rotation of the chamfer around its facing axis.
    /// </summary>
    [Export]
    public ChamferRotation Rotation { get; set; } = ChamferRotation.Deg0;
}
