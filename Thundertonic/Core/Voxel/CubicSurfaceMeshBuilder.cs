using Godot;
using System;
using System.Collections.Generic;

#nullable enable

namespace Thundertonic.Worldbuilder.Core;

/// <summary>
/// Builds cubic voxel meshes with greedy face merging for CubeVoxel,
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
    public IReadOnlyList<CubicMeshResult> Build(CubicSampledVolume sampledVolume, Vector3I renderOffset)
    {
        var results = new List<CubicMeshResult>();

        // Group voxels by substance for mesh generation
        var substanceVoxels = new Dictionary<Substance, List<(Vector3I pos, Voxel voxel)>>(ReferenceEqualityComparer.Instance);

        var volume = sampledVolume.Volume;
        var idToVoxel = sampledVolume.IdToVoxel;
        var size = volume.Size;

        for (int x = 0; x < size.X; x++)
        {
            for (int y = 0; y < size.Y; y++)
            {
                for (int z = 0; z < size.Z; z++)
                {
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
            var cubes = new List<Vector3I>();
            var others = new List<(Vector3I pos, Voxel voxel)>();

            foreach (var (pos, voxel) in voxelList)
            {
                if (voxel is CubeVoxel)
                {
                    cubes.Add(pos);
                }
                else
                {
                    others.Add((pos, voxel));
                }
            }

            // Greedy mesh cubes
            if (cubes.Count > 0)
            {
                GreedyMeshCubes(cubes, sampledVolume, substance, buffers, renderOffset);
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

    private void GreedyMeshCubes(
        List<Vector3I> cubes,
        CubicSampledVolume sampledVolume,
        Substance substance,
        MeshBuffers buffers,
        Vector3I renderOffset)
    {
        var volume = sampledVolume.Volume;
        var size = volume.Size;
        var voxelSet = new HashSet<Vector3I>(cubes);

        // Check if a voxel at position is a cube of the same substance
        bool IsCubeSameSubstance(Vector3I pos)
        {
            if (pos.X < 0 || pos.Y < 0 || pos.Z < 0 ||
                pos.X >= size.X || pos.Y >= size.Y || pos.Z >= size.Z)
            {
                return false;
            }

            var id = volume[pos.X, pos.Y, pos.Z];
            if (id == sampledVolume.AirId || id >= sampledVolume.IdToVoxel.Count)
            {
                return false;
            }

            var voxel = sampledVolume.IdToVoxel[(int)id];
            if (voxel is not CubeVoxel)
            {
                return false;
            }

            if (voxel is ShapedVoxel shaped && shaped.Constituent == substance)
            {
                return true;
            }

            return false;
        }

        // Check if voxel occludes the given face
        bool IsOccluded(Vector3I pos, Vector3I faceDir)
        {
            var neighbor = pos + faceDir;
            if (!IsCubeSameSubstance(neighbor))
            {
                return false;
            }

            // Check transparency
            if (substance.Visual is MeshSubstanceVisual meshVisual && meshVisual.IsTransparent)
            {
                // Transparent substances only occlude same substance
                return true;
            }

            return true;
        }

        // Greedy mesh each axis
        for (int axis = 0; axis < 3; axis++)
        {
            for (int dir = 0; dir < 2; dir++)
            {
                var faceDir = axis switch
                {
                    0 => dir == 0 ? new Vector3I(-1, 0, 0) : new Vector3I(1, 0, 0),
                    1 => dir == 0 ? new Vector3I(0, -1, 0) : new Vector3I(0, 1, 0),
                    _ => dir == 0 ? new Vector3I(0, 0, -1) : new Vector3I(0, 0, 1)
                };

                var (u, v, w) = axis switch
                {
                    0 => (1, 2, 0), // YZ plane
                    1 => (0, 2, 1), // XZ plane
                    _ => (0, 1, 2)  // XY plane
                };

                var processed = new HashSet<Vector3I>();

                for (int wCoord = 0; wCoord < size[w]; wCoord++)
                {
                    for (int vCoord = 0; vCoord < size[v]; vCoord++)
                    {
                        for (int uCoord = 0; uCoord < size[u]; uCoord++)
                        {
                            var pos = new Vector3I();
                            pos[u] = uCoord;
                            pos[v] = vCoord;
                            pos[w] = wCoord;

                            if (!voxelSet.Contains(pos) || processed.Contains(pos))
                            {
                                continue;
                            }

                            if (IsOccluded(pos, faceDir))
                            {
                                continue;
                            }

                            // Start greedy quad
                            int width = 1;
                            while (uCoord + width < size[u])
                            {
                                var nextPos = new Vector3I();
                                nextPos[u] = uCoord + width;
                                nextPos[v] = vCoord;
                                nextPos[w] = wCoord;

                                if (!voxelSet.Contains(nextPos) || processed.Contains(nextPos) || IsOccluded(nextPos, faceDir))
                                {
                                    break;
                                }

                                width++;
                            }

                            // Try to extend height
                            int height = 1;
                            bool canExtend = true;
                            while (vCoord + height < size[v] && canExtend)
                            {
                                for (int i = 0; i < width; i++)
                                {
                                    var testPos = new Vector3I();
                                    testPos[u] = uCoord + i;
                                    testPos[v] = vCoord + height;
                                    testPos[w] = wCoord;

                                    if (!voxelSet.Contains(testPos) || processed.Contains(testPos) || IsOccluded(testPos, faceDir))
                                    {
                                        canExtend = false;
                                        break;
                                    }
                                }

                                if (canExtend)
                                {
                                    height++;
                                }
                            }

                            // Mark all voxels in quad as processed
                            for (int hh = 0; hh < height; hh++)
                            {
                                for (int ww = 0; ww < width; ww++)
                                {
                                    var markPos = new Vector3I();
                                    markPos[u] = uCoord + ww;
                                    markPos[v] = vCoord + hh;
                                    markPos[w] = wCoord;
                                    processed.Add(markPos);
                                }
                            }

                            // Emit quad
                            EmitCubeFace(pos, width, height, axis, dir, buffers, renderOffset, u, v, w);
                        }
                    }
                }
            }
        }
    }

    private void EmitCubeFace(
        Vector3I origin,
        int width,
        int height,
        int axis,
        int dir,
        MeshBuffers buffers,
        Vector3I renderOffset,
        int u,
        int v,
        int w)
    {
        var voxelOrigin = (origin - renderOffset).As<float>() * _voxelSize;
        var size = _voxelSize;

        // Calculate corner vertices based on axis and direction
        var corners = new Vector3[4];

        if (axis == 0) // X axis
        {
            var x = dir == 0 ? 0 : size;
            corners[0] = voxelOrigin + new Vector3(x, 0, 0);
            corners[1] = voxelOrigin + new Vector3(x, height * size, 0);
            corners[2] = voxelOrigin + new Vector3(x, height * size, width * size);
            corners[3] = voxelOrigin + new Vector3(x, 0, width * size);
        }
        else if (axis == 1) // Y axis
        {
            var y = dir == 0 ? 0 : size;
            corners[0] = voxelOrigin + new Vector3(0, y, 0);
            corners[1] = voxelOrigin + new Vector3(0, y, height * size);
            corners[2] = voxelOrigin + new Vector3(width * size, y, height * size);
            corners[3] = voxelOrigin + new Vector3(width * size, y, 0);
        }
        else // Z axis
        {
            var z = dir == 0 ? 0 : size;
            corners[0] = voxelOrigin + new Vector3(0, 0, z);
            corners[1] = voxelOrigin + new Vector3(width * size, 0, z);
            corners[2] = voxelOrigin + new Vector3(width * size, height * size, z);
            corners[3] = voxelOrigin + new Vector3(0, height * size, z);
        }

        // Calculate normal
        var normal = axis switch
        {
            0 => dir == 0 ? new Vector3(-1, 0, 0) : new Vector3(1, 0, 0),
            1 => dir == 0 ? new Vector3(0, -1, 0) : new Vector3(0, 1, 0),
            _ => dir == 0 ? new Vector3(0, 0, -1) : new Vector3(0, 0, 1)
        };

        // Add vertices
        var startIndex = buffers.Vertices.Count;
        foreach (var corner in corners)
        {
            buffers.Vertices.Add(corner);
            buffers.Normals.Add(normal);
        }

        // Add indices (two triangles)
        if (dir == 0)
        {
            // Counter-clockwise winding for negative face
            buffers.Indices.Add(startIndex + 0);
            buffers.Indices.Add(startIndex + 1);
            buffers.Indices.Add(startIndex + 2);
            buffers.Indices.Add(startIndex + 0);
            buffers.Indices.Add(startIndex + 2);
            buffers.Indices.Add(startIndex + 3);
        }
        else
        {
            // Clockwise winding for positive face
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
