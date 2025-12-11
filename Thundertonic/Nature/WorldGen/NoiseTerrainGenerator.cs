using System;
using Godot;

#nullable enable

namespace Thundertonic.Worldbuilder.Core;

public sealed class NoiseTerrainGenerator
{
    private readonly Vector2I _worldSize;
    private readonly int _worldHeight;
    private readonly float _minHeight;
    private readonly float _maxHeight;
    private readonly Substance _airSubstance;
    private readonly Substance _surfaceSubstance;
    private readonly Substance _undergroundSubstance;
    private readonly int[,] _heightMap;

    public NoiseTerrainGenerator(
        NoiseTexture2D noiseTexture,
        Vector2I worldSize,
        int worldHeight,
        float minHeight,
        float maxHeight,
        Substance airSubstance,
        Substance surfaceSubstance,
        Substance undergroundSubstance)
    {
        if (noiseTexture == null)
        {
            throw new ArgumentNullException(nameof(noiseTexture));
        }

        if (noiseTexture.Noise == null)
        {
            throw new ArgumentException("Noise texture must have a valid Noise resource.", nameof(noiseTexture));
        }

        _worldSize = worldSize;
        _worldHeight = Math.Max(1, worldHeight);
        _minHeight = minHeight;
        _maxHeight = Math.Max(minHeight, maxHeight);
        _airSubstance = airSubstance ?? throw new ArgumentNullException(nameof(airSubstance));
        _surfaceSubstance = surfaceSubstance ?? throw new ArgumentNullException(nameof(surfaceSubstance));
        _undergroundSubstance = undergroundSubstance ?? throw new ArgumentNullException(nameof(undergroundSubstance));

        _heightMap = BuildHeightMap(noiseTexture);
    }

    private int[,] BuildHeightMap(NoiseTexture2D noiseTexture)
    {
        var map = new int[_worldSize.X, _worldSize.Y];
        var sizeX = Math.Max(1, _worldSize.X);
        var sizeZ = Math.Max(1, _worldSize.Y);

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

    public Substance SampleVoxel(Vector3I position) => SampleVoxel(position.X, position.Y, position.Z);

    public string SampleVoxelId(Vector3I position) => SampleVoxelId(position.X, position.Y, position.Z);

    public Substance SampleVoxel(int globalX, int globalY, int globalZ)
    {
        if (globalX < 0 || globalZ < 0 || globalX >= _worldSize.X || globalZ >= _worldSize.Y)
        {
            return _airSubstance;
        }

        if (globalY < 0 || globalY >= _worldHeight)
        {
            return _airSubstance;
        }

        var height = _heightMap[globalX, globalZ];
        if (globalY > height)
        {
            return _airSubstance;
        }

        if (globalY > height - 1)
        {
            return _surfaceSubstance;
        }

        return _undergroundSubstance;
    }

    public string SampleVoxelId(int globalX, int globalY, int globalZ)
    {
        return SampleVoxel(globalX, globalY, globalZ).SubstanceId;
    }
}
