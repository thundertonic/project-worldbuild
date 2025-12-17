using System;
using Godot;

#nullable enable

namespace Thundertonic.Worldbuilder.Core;

[GlobalClass]
public sealed partial class DebugGenerator : VoxelGenerator
{
    [Export] public Godot.Collections.Array<Voxel> ExhibitVoxelTypes { get; set; } = new();
    [Export(PropertyHint.ResourceType, nameof(Voxel))] public Voxel? EmptyVoxelType { get; set; }
    [Export(PropertyHint.Range, "1,256,1")] public int ExhibitSize { get; set; } = 3;
    [Export(PropertyHint.Range, "0,256,1")] public int PaddingSize { get; set; } = 1;

    private Voxel? _emptyVoxel;
    private int _exhibitSize;
    private int _blockStride;
    private int _blocksX;
    private int _blocksY;
    private int _blocksZ;
    private int _maxExhibits;
    private bool _warnedCapacity;

    public override Voxel AirVoxel => _emptyVoxel ?? EmptyVoxelType ?? throw new InvalidOperationException("EmptyVoxelType must be assigned.");

    protected override void OnInitialized()
    {
        _emptyVoxel = EmptyVoxelType ?? throw new InvalidOperationException("EmptyVoxelType must be assigned.");

        _exhibitSize = Math.Max(1, ExhibitSize);
        var clampedPadding = Math.Max(0, PaddingSize);
        _blockStride = _exhibitSize + clampedPadding;

        _blocksX = _blockStride > 0 ? WorldSize.X / _blockStride : 0;
        _blocksY = _blockStride > 0 ? WorldSize.Y / _blockStride : 0;
        _blocksZ = _blockStride > 0 ? WorldSize.Z / _blockStride : 0;
        _maxExhibits = _blocksX * _blocksY * _blocksZ;

        if (_maxExhibits == 0 && ExhibitVoxelTypes.Count > 0)
        {
            GD.PushWarning("DebugGenerator has no room for exhibits in the current container size.");
            _warnedCapacity = true;
        }

        if (_maxExhibits > 0 && ExhibitVoxelTypes.Count > _maxExhibits)
        {
            GD.PushWarning($"DebugGenerator exhibits ({ExhibitVoxelTypes.Count}) exceed capacity ({_maxExhibits}); extra exhibits will be skipped.");
            _warnedCapacity = true;
        }
    }

    public override Voxel SampleVoxel(Vector3I position)
    {
        return SampleVoxel(position.X, position.Y, position.Z);
    }

    public override Voxel SampleVoxel(int globalX, int globalY, int globalZ)
    {
        if (_blockStride <= 0 || _blocksX == 0 || _blocksY == 0 || _blocksZ == 0)
        {
            return _emptyVoxel ?? EmptyVoxelType ?? throw new InvalidOperationException("DebugGenerator not initialized.");
        }

        if (globalX < 0 || globalY < 0 || globalZ < 0 || globalX >= WorldSize.X || globalY >= WorldSize.Y || globalZ >= WorldSize.Z)
        {
            return _emptyVoxel!;
        }

        var blockX = globalX / _blockStride;
        var blockY = globalY / _blockStride;
        var blockZ = globalZ / _blockStride;

        if (blockX >= _blocksX || blockY >= _blocksY || blockZ >= _blocksZ)
        {
            return _emptyVoxel!;
        }

        var exhibitIndex = (blockZ * _blocksY * _blocksX) + (blockY * _blocksX) + blockX;
        if (exhibitIndex >= ExhibitVoxelTypes.Count)
        {
            if (!_warnedCapacity && ExhibitVoxelTypes.Count > _maxExhibits)
            {
                GD.PushWarning($"DebugGenerator ran out of space after placing {_maxExhibits} exhibits.");
                _warnedCapacity = true;
            }

            return _emptyVoxel!;
        }

        var localX = globalX % _blockStride;
        var localY = globalY % _blockStride;
        var localZ = globalZ % _blockStride;
        if (localX >= _exhibitSize || localY >= _exhibitSize || localZ >= _exhibitSize)
        {
            return _emptyVoxel!;
        }

        var exhibitVoxel = ExhibitVoxelTypes[exhibitIndex];
        return exhibitVoxel ?? _emptyVoxel!;
    }
}
