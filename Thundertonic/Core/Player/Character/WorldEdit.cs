using System;
using Godot;
using Thundertonic.Worldbuilder.Core;

#nullable enable

/// <summary>
/// Handles world editing operations for the player character.
/// This node receives "use" action requests and performs world edits
/// on voxel chunks when appropriate.
/// </summary>
public partial class WorldEdit : Node
{
    /// <summary>
    /// Radius of the sphere to fill when editing voxels
    /// </summary>
    [Export] public float EditRadius { get; set; } = 2.0f;

    /// <summary>
    /// Voxel resource used when filling the world during edits.
    /// </summary>
    [Export]
    public Voxel? EditVoxel { get; set; }


    /// <summary>
    /// Called by the parent Character when a "use" action is performed
    /// </summary>
    /// <param name="position">The 3D world position where the action should take effect</param>
    /// <param name="target">The physics body being targeted (null if no target)</param>
    public void PerformUse(Vector3 position, Node? target)
    {
        // Only proceed if we have a valid target that is a physics body
        if (target == null || (target is not RigidBody3D && target is not StaticBody3D))
        {
            return;
        }

        var chunk = VoxelChunk.FindFromNode(target);
        if (chunk == null)
        {
            GD.Print("No VoxelChunk found for the targeted physics body.");
            return;
        }

        GD.Print("Found VoxelChunk at origin: " + chunk.Origin.ToString());

        // Get the VoxelContainer from the chunk
        var voxelContainer = chunk.GetContainer();
        if (voxelContainer == null)
        {
            return;
        }

        // Request the voxel container to fill a sphere at the target position
        var voxel = ResolveEditVoxel();
        voxelContainer.FillSphere(position, EditRadius, voxel);
    }

    private Voxel ResolveEditVoxel()
    {
        if (EditVoxel == null)
        {
            throw new InvalidOperationException("EditVoxel is not configured.");
        }

        return EditVoxel;
    }
}
