using Godot;

#nullable enable

namespace Thundertonic.Worldbuilder.Core;

/// <summary>
/// Visual description for solid/filled substances rendered via marching cubes.
/// </summary>
[GlobalClass]
public partial class MeshSubstanceVisual : SubstanceVisual
{
    /// <summary>
    /// Material applied to generated meshes for this substance.
    /// </summary>
    [Export]
    public Material? Material { get; set; }

    /// <summary>
    /// When true, this substance acts as "air-like" to other substances (no occlusion),
    /// but still occludes faces when adjacent to the same substance.
    /// </summary>
    [Export]
    public bool IsTransparent { get; set; }
}
