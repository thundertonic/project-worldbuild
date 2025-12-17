using Godot;
using System;
using System.Collections.Generic;

#nullable enable

namespace Thundertonic.Worldbuilder.Core;

/// <summary>
/// Builds cubic voxel meshes (no greedy merging) for CubeVoxel,
/// and simple face emission for ChamferVoxel.
/// </summary>
public sealed class CubicSurfaceMeshBuilder
{
    private readonly float _voxelSize;

    public CubicSurfaceMeshBuilder(float voxelSize)
    {
        _voxelSize = Math.Max(0.001f, voxelSize);
    }

    /// <summary>
    /// Builds cubic meshes from a voxel volume sampled from the container.
    /// Returns per-substance mesh results.
    /// </summary>
    public IReadOnlyList<CubicMeshResult> Build(
        CubicSampledVolume sampledVolume,
        Vector3I renderOffset,
        Vector3I renderSize)
    {
        var results = new List<CubicMeshResult>();

        // Group voxels by substance for mesh generation
        var substanceVoxels = new Dictionary<Substance, List<(Vector3I pos, Voxel voxel)>>(ReferenceEqualityComparer.Instance);

        var volume = sampledVolume.Volume;
        var idToVoxel = sampledVolume.IdToVoxel;
        var size = volume.Size;

        var renderMax = renderOffset + renderSize;

        for (int x = 0; x < size.X; x++)
        {
            for (int y = 0; y < size.Y; y++)
            {
                for (int z = 0; z < size.Z; z++)
                {
                    // Only emit faces for voxels inside the render region
                    if (x < renderOffset.X || x >= renderMax.X ||
                        y < renderOffset.Y || y >= renderMax.Y ||
                        z < renderOffset.Z || z >= renderMax.Z)
                    {
                        continue;
                    }

                    var id = volume[x, y, z];
                    if (id == sampledVolume.AirId || id >= idToVoxel.Count)
                    {
                        continue;
                    }

                    var voxel = idToVoxel[(int)id];
                    if (voxel == null || voxel is SmoothVoxel)
                    {
                        continue; // Skip smooth voxels, they're handled by SurfaceMeshBuilder
                    }

                    Substance? substance = null;
                    if (voxel is ShapedVoxel shaped)
                    {
                        substance = shaped.Constituent;
                    }

                    if (substance == null)
                    {
                        continue;
                    }

                    if (!substanceVoxels.TryGetValue(substance, out var list))
                    {
                        list = new List<(Vector3I, Voxel)>();
                        substanceVoxels[substance] = list;
                    }

                    list.Add((new Vector3I(x, y, z), voxel));
                }
            }
        }

        // Build meshes per substance
        foreach (var (substance, voxelList) in substanceVoxels)
        {
            var buffers = new MeshBuffers();

            // Separate cubes from other shapes
            var cubes = new List<(Vector3I pos, CubeVoxel cube)>();
            var others = new List<(Vector3I pos, Voxel voxel)>();

            foreach (var (pos, voxel) in voxelList)
            {
                if (voxel is CubeVoxel cube)
                {
                    cubes.Add((pos, cube));
                }
                else
                {
                    others.Add((pos, voxel));
                }
            }

            var isCurrentTransparent = substance.Visual is MeshSubstanceVisual mv && mv.IsTransparent;

            // Per-face emission for cubes (no greedy merge)
            foreach (var (pos, cube) in cubes)
            {
                EmitCubeFaces(pos, cube, substance, isCurrentTransparent, sampledVolume, buffers, renderOffset);
            }

            // Simple face emission for other shapes (chamfers, etc.)
            foreach (var (pos, voxel) in others)
            {
                if (voxel is ChamferVoxel chamfer)
                {
                    EmitChamferFaces(pos, chamfer, buffers, renderOffset);
                }
            }

            if (buffers.Vertices.Count > 0)
            {
                results.Add(new CubicMeshResult(substance, buffers));
            }
        }

        return results;
    }

    private bool ShouldOcclude(Substance currentSubstance, bool currentIsTransparent, CubicSampledVolume sampledVolume, Vector3I pos)
    {
        if (currentIsTransparent)
        {
            return false;
        }

        var volume = sampledVolume.Volume;
        var size = volume.Size;

        if (pos.X < 0 || pos.Y < 0 || pos.Z < 0 ||
            pos.X >= size.X || pos.Y >= size.Y || pos.Z >= size.Z)
        {
            return false; // outside sampled volume, render the face
        }

        var id = volume[pos.X, pos.Y, pos.Z];
        if (id == sampledVolume.AirId || id >= sampledVolume.IdToVoxel.Count)
        {
            return false;
        }

        var voxel = sampledVolume.IdToVoxel[(int)id];
        // Only cubic voxels can occlude; smooth voxels do not
        if (voxel is not CubeVoxel && voxel is not ChamferVoxel)
        {
            return false;
        }

        if (voxel is not ShapedVoxel shaped || shaped.Constituent == null)
        {
            return false;
        }

        var neighborSubstance = shaped.Constituent;
        var isNeighborTransparent = neighborSubstance.Visual is MeshSubstanceVisual mv && mv.IsTransparent;

        // Both current and neighbor must be opaque to occlude
        if (isNeighborTransparent)
        {
            return false;
        }

        return true;
    }

    private void EmitCubeFaces(
        Vector3I pos,
        CubeVoxel cube,
        Substance substance,
        bool substanceIsTransparent,
        CubicSampledVolume sampledVolume,
        MeshBuffers buffers,
        Vector3I renderOffset)
    {
        // Six face directions
        var dirs = new[]
        {
            new Vector3I(-1, 0, 0),
            new Vector3I(1, 0, 0),
            new Vector3I(0, -1, 0),
            new Vector3I(0, 1, 0),
            new Vector3I(0, 0, -1),
            new Vector3I(0, 0, 1)
        };

        foreach (var dir in dirs)
        {
            if (ShouldOcclude(substance, substanceIsTransparent, sampledVolume, pos + dir))
            {
                continue;
            }

            EmitSingleFace(pos, dir, buffers, renderOffset);
        }
    }

    private void EmitSingleFace(Vector3I origin, Vector3I dir, MeshBuffers buffers, Vector3I renderOffset)
    {
        var voxelOrigin = (origin - renderOffset).As<float>() * _voxelSize;
        var size = _voxelSize;

        // Determine axis and winding
        Vector3[] corners;
        Vector3 normal;

        if (dir == new Vector3I(-1, 0, 0) || dir == new Vector3I(1, 0, 0))
        {
            var x = dir.X < 0 ? 0 : size;
            corners = new[]
            {
                voxelOrigin + new Vector3(x, 0, 0),
                voxelOrigin + new Vector3(x, size, 0),
                voxelOrigin + new Vector3(x, size, size),
                voxelOrigin + new Vector3(x, 0, size)
            };
            normal = dir.X < 0 ? new Vector3(-1, 0, 0) : new Vector3(1, 0, 0);
        }
        else if (dir == new Vector3I(0, -1, 0) || dir == new Vector3I(0, 1, 0))
        {
            var y = dir.Y < 0 ? 0 : size;
            corners = new[]
            {
                voxelOrigin + new Vector3(0, y, 0),
                voxelOrigin + new Vector3(0, y, size),
                voxelOrigin + new Vector3(size, y, size),
                voxelOrigin + new Vector3(size, y, 0)
            };
            normal = dir.Y < 0 ? new Vector3(0, -1, 0) : new Vector3(0, 1, 0);
        }
        else
        {
            var z = dir.Z < 0 ? 0 : size;
            corners = new[]
            {
                voxelOrigin + new Vector3(0, 0, z),
                voxelOrigin + new Vector3(size, 0, z),
                voxelOrigin + new Vector3(size, size, z),
                voxelOrigin + new Vector3(0, size, z)
            };
            normal = dir.Z < 0 ? new Vector3(0, 0, -1) : new Vector3(0, 0, 1);
        }

        var startIndex = buffers.Vertices.Count;
        foreach (var corner in corners)
        {
            buffers.Vertices.Add(corner);
            buffers.Normals.Add(normal);
        }

        // Choose winding based on normal to keep consistent orientation
        if (normal.X < 0 || normal.Y < 0 || normal.Z < 0)
        {
            buffers.Indices.Add(startIndex + 0);
            buffers.Indices.Add(startIndex + 1);
            buffers.Indices.Add(startIndex + 2);
            buffers.Indices.Add(startIndex + 0);
            buffers.Indices.Add(startIndex + 2);
            buffers.Indices.Add(startIndex + 3);
        }
        else
        {
            buffers.Indices.Add(startIndex + 0);
            buffers.Indices.Add(startIndex + 3);
            buffers.Indices.Add(startIndex + 2);
            buffers.Indices.Add(startIndex + 0);
            buffers.Indices.Add(startIndex + 2);
            buffers.Indices.Add(startIndex + 1);
        }
    }

    private void EmitChamferFaces(
        Vector3I pos,
        ChamferVoxel chamfer,
        MeshBuffers buffers,
        Vector3I renderOffset)
    {
        // TODO: Implement chamfer geometry based on Facing and Rotation
        // For now, emit a simple cube as placeholder
        var voxelPos = (pos - renderOffset).As<float>() * _voxelSize;
        var size = _voxelSize;

        // Simple cube for chamfer placeholder
        var corners = new[]
        {
            voxelPos,
            voxelPos + new Vector3(size, 0, 0),
            voxelPos + new Vector3(size, size, 0),
            voxelPos + new Vector3(0, size, 0),
            voxelPos + new Vector3(0, 0, size),
            voxelPos + new Vector3(size, 0, size),
            voxelPos + new Vector3(size, size, size),
            voxelPos + new Vector3(0, size, size),
        };

        var startIndex = buffers.Vertices.Count;
        foreach (var corner in corners)
        {
            buffers.Vertices.Add(corner);
        }

        // Cube faces with normals
        var faces = new[]
        {
            (new[] { 0, 3, 2, 1 }, new Vector3(0, 0, -1)), // Front
            (new[] { 4, 5, 6, 7 }, new Vector3(0, 0, 1)),  // Back
            (new[] { 0, 1, 5, 4 }, new Vector3(0, -1, 0)), // Bottom
            (new[] { 3, 7, 6, 2 }, new Vector3(0, 1, 0)),  // Top
            (new[] { 0, 4, 7, 3 }, new Vector3(-1, 0, 0)), // Left
            (new[] { 1, 2, 6, 5 }, new Vector3(1, 0, 0))   // Right
        };

        foreach (var (indices, normal) in faces)
        {
            for (int i = 0; i < 4; i++)
            {
                buffers.Normals.Add(normal);
            }

            buffers.Indices.Add(startIndex + indices[0]);
            buffers.Indices.Add(startIndex + indices[1]);
            buffers.Indices.Add(startIndex + indices[2]);
            buffers.Indices.Add(startIndex + indices[0]);
            buffers.Indices.Add(startIndex + indices[2]);
            buffers.Indices.Add(startIndex + indices[3]);
        }
    }

    public sealed class CubicSampledVolume
    {
        public CubicSampledVolume(VoxelVolume volume, List<Voxel?> idToVoxel, uint airId)
        {
            Volume = volume;
            IdToVoxel = idToVoxel;
            AirId = airId;
        }

        public VoxelVolume Volume { get; }
        public List<Voxel?> IdToVoxel { get; }
        public uint AirId { get; }
    }

    public sealed class CubicMeshResult
    {
        public CubicMeshResult(Substance substance, MeshBuffers buffers)
        {
            Substance = substance;
            Buffers = buffers;
        }

        public Substance Substance { get; }
        public MeshBuffers Buffers { get; }
    }

    public sealed class MeshBuffers
    {
        public List<Vector3> Vertices { get; } = new();
        public List<Vector3> Normals { get; } = new();
        public List<int> Indices { get; } = new();
    }
}

internal static class Vector3IExtensions
{
    public static Vector3 As<T>(this Vector3I v) => new(v.X, v.Y, v.Z);
}
