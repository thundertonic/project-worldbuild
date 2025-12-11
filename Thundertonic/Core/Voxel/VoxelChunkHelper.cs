using Godot;

#nullable enable

namespace Thundertonic.Worldbuilder.Core;

/// <summary>
/// Helper class for working with VoxelChunks from GDScript.
/// Provides static methods to query chunk relationships and ownership.
/// </summary>
public static class VoxelChunkHelper
{
    /// <summary>
    /// Attempts to find the VoxelChunk that owns the given physics body.
    /// Returns null if the body doesn't belong to a chunk.
    /// </summary>
    public static VoxelChunk? GetChunkFromRigidBody(Node rigidBody)
    {
        if (rigidBody == null)
        {
            return null;
        }

        return VoxelChunk.FindFromNode(rigidBody);
    }

    /// <summary>
    /// Gets the VoxelContainer that owns the given chunk.
    /// Returns null if the chunk doesn't belong to a container.
    /// </summary>
    public static VoxelContainer? GetContainerFromChunk(VoxelChunk? chunk)
    {
        if (chunk == null)
        {
            return null;
        }

        return chunk.GetContainer();
    }

}
