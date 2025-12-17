using System;
using Godot;

#nullable enable

namespace Thundertonic.Worldbuilder.Core;

[GlobalClass]
public abstract partial class VoxelGenerator : Resource
{
    protected VoxelContainer? Container { get; private set; }
    protected Vector3I WorldSize { get; private set; }

    public void Initialize(VoxelContainer container, Vector3I worldSize)
    {
        Container = container ?? throw new ArgumentNullException(nameof(container));
        WorldSize = worldSize;
        OnInitialized();
    }

    protected virtual void OnInitialized()
    {
    }

    public abstract Voxel SampleVoxel(Vector3I position);

    public virtual Voxel SampleVoxel(int x, int y, int z)
    {
        return SampleVoxel(new Vector3I(x, y, z));
    }

    public abstract Voxel AirVoxel { get; }
}
