using Godot;

#nullable enable

namespace Thundertonic.Worldbuilder.Core;

/// <summary>
/// Associates a Substance resource with a Godot Material for rendering.
/// </summary>
public sealed partial class SubstanceMaterialBinding : Resource
{
    [Export(PropertyHint.ResourceType, nameof(Substance))]
    public Substance? Substance { get; set; }

    [Export]
    public Material? Material { get; set; }
}
