using System;
using Godot;

#nullable enable

namespace Thundertonic.Worldbuilder.Core;

[GlobalClass]
public sealed partial class NoiseTerrainGenerator : VoxelGenerator
{
    [Export] public NoiseTexture2D? HeightMapTexture { get; set; }
    [Export(PropertyHint.Range, "0,256,0.1")] public float TerrainMinHeight { get; set; } = 10.0f;
    [Export(PropertyHint.Range, "0,256,0.1")] public float TerrainMaxHeight { get; set; } = 20.0f;
    [Export(PropertyHint.ResourceType, nameof(Voxel))] public Voxel? AirVoxelResource { get; set; }
    [Export(PropertyHint.ResourceType, nameof(Voxel))] public Voxel? SurfaceVoxelResource { get; set; }
    [Export(PropertyHint.ResourceType, nameof(Voxel))] public Voxel? UndergroundVoxelResource { get; set; }

    private Vector2I _worldFootprint;
    private int _worldHeight;
    private float _minHeight;
    private float _maxHeight;
    private int[,] _heightMap = new int[0, 0];
    private Voxel _airVoxel = default!;
    private Voxel _surfaceVoxel = default!;
    private Voxel _undergroundVoxel = default!;

    protected override void OnInitialized()
    {
        var noiseTexture = HeightMapTexture ?? throw new InvalidOperationException("HeightMapTexture must be assigned.");
        if (noiseTexture.Noise == null)
        {
            throw new InvalidOperationException("HeightMapTexture must have an assigned Noise resource.");
        }

        _worldFootprint = new Vector2I(Math.Max(1, WorldSize.X), Math.Max(1, WorldSize.Z));
        _worldHeight = Math.Max(1, WorldSize.Y);
        _minHeight = TerrainMinHeight;
        _maxHeight = TerrainMaxHeight;
        if (_maxHeight < _minHeight)
        {
            (_minHeight, _maxHeight) = (_maxHeight, _minHeight);
        }

        _airVoxel = RequireVoxel(AirVoxelResource, "air");
        _surfaceVoxel = RequireVoxel(SurfaceVoxelResource, "surface");
        _undergroundVoxel = RequireVoxel(UndergroundVoxelResource, "underground");

        _heightMap = BuildHeightMap(noiseTexture);
    }

    private int[,] BuildHeightMap(NoiseTexture2D noiseTexture)
    {
        var map = new int[_worldFootprint.X, _worldFootprint.Y];
        var sizeX = Math.Max(1, _worldFootprint.X);
        var sizeZ = Math.Max(1, _worldFootprint.Y);

        for (int x = 0; x < sizeX; x++)
        {
            var nx = (float)x / sizeX * noiseTexture.GetWidth();
            for (int z = 0; z < sizeZ; z++)
            {
                var nz = (float)z / sizeZ * noiseTexture.GetHeight();
                var value = noiseTexture.Noise.GetNoise2D(nx, nz);
                var normalized = Mathf.Clamp((value * 0.5f) + 0.5f, 0.0f, 1.0f);
                var height = Mathf.Lerp(_minHeight, _maxHeight, normalized);
                map[x, z] = Mathf.Clamp(Mathf.RoundToInt(height), 0, _worldHeight - 1);
            }
        }

        return map;
    }

    public override Voxel SampleVoxel(Vector3I position) => SampleVoxel(position.X, position.Y, position.Z);

    public override Voxel SampleVoxel(int globalX, int globalY, int globalZ)
    {
        if (globalX < 0 || globalZ < 0 || globalX >= _worldFootprint.X || globalZ >= _worldFootprint.Y)
        {
            return _airVoxel;
        }

        if (globalY < 0 || globalY >= _worldHeight)
        {
            return _airVoxel;
        }

        var height = _heightMap[globalX, globalZ];
        if (globalY > height)
        {
            return _airVoxel;
        }

        if (globalY > height - 1)
        {
            return _surfaceVoxel;
        }

        return _undergroundVoxel;
    }

    public override Voxel AirVoxel => _airVoxel;

    private static Voxel RequireVoxel(Voxel? voxel, string role)
    {
        if (voxel == null)
        {
            throw new InvalidOperationException($"Required {role} voxel is not assigned.");
        }

        return voxel;
    }
}
