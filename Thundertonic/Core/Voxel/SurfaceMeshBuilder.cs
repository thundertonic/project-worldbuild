using Godot;
using System;
using System.Collections.Generic;

#nullable enable

namespace Thundertonic.Worldbuilder.Core;

/// <summary>
/// Converts voxel data into surface meshes by sampling voxel information from a container.
/// Handles both smooth (marching cubes) and cubic voxel meshing.
/// </summary>
public sealed class SurfaceMeshBuilder
{
    private readonly float _voxelSize;
    private readonly MarchingCubesGenerator _marchingCubes;
    private readonly CubicSurfaceMeshBuilder _cubicMesher;

    public SurfaceMeshBuilder(float voxelSize, int morphRadius, int smoothPasses, float normalConfidenceThreshold)
    {
        _voxelSize = Math.Max(0.001f, voxelSize);
        _marchingCubes = new MarchingCubesGenerator(_voxelSize, morphRadius, smoothPasses, normalConfidenceThreshold);
        _cubicMesher = new CubicSurfaceMeshBuilder(_voxelSize);
    }

    public static int ComputeRequiredPadding(int morphRadius, int smoothPasses)
    {
        // TODO: compute exact padding based on parameters
        return 4;
    }

    public IReadOnlyList<SurfaceMeshResult> Build(VoxelContainer container, SurfaceMeshJob job)
    {
        if (container is null)
        {
            throw new ArgumentNullException(nameof(container));
        }

        var (smoothVolume, cubicVolume) = AcquireVoxelVolumes(container, job);
        var smoothResults = BuildSmoothMeshes(smoothVolume, job);
        var cubicResults = BuildCubicMeshes(cubicVolume, job);

        // Combine results
        var combined = new List<SurfaceMeshResult>(smoothResults.Count + cubicResults.Count);
        combined.AddRange(smoothResults);
        combined.AddRange(cubicResults);

        return combined;
    }

    private (SampledVolume smooth, CubicSurfaceMeshBuilder.CubicSampledVolume cubic) AcquireVoxelVolumes(
        VoxelContainer container,
        SurfaceMeshJob job)
    {
        var volume = new VoxelVolume(job.SampleSize);
        var origin = job.SampleOrigin;
        var size = job.SampleSize;
        var airVoxel = container.AirVoxel ?? throw new InvalidOperationException("AirVoxel not initialized.");
        
        // First pass: collect all unique voxels and substances
        var uniqueVoxels = new HashSet<Voxel>(ReferenceEqualityComparer.Instance);
        var uniqueSubstances = new HashSet<Substance>(ReferenceEqualityComparer.Instance);
        
        for (int x = 0; x < size.X; x++)
        {
            for (int y = 0; y < size.Y; y++)
            {
                for (int z = 0; z < size.Z; z++)
                {
                    var global = new Vector3I(origin.X + x, origin.Y + y, origin.Z + z);
                    var voxel = container.GetVoxelAsVoxel(global);
                    var key = voxel ?? airVoxel;
                    
                    if (!ReferenceEquals(key, airVoxel))
                    {
                        uniqueVoxels.Add(key);
                        
                        // Extract substance for smooth meshing
                        if (key is ShapedVoxel shaped && shaped.Constituent != null && ShouldRenderSubstance(shaped.Constituent))
                        {
                            uniqueSubstances.Add(shaped.Constituent);
                        }
                    }
                }
            }
        }

        // Sort voxels and substances for stable ordering
        var sortedVoxels = new List<Voxel>(uniqueVoxels);
        sortedVoxels.Sort(Voxel.ArbitraryLessThan);
        
        var sortedSubstances = new List<Substance>(uniqueSubstances);
        sortedSubstances.Sort(Substance.ArbitraryLessThan);

        // Build ID mappings
        var voxelIdLookup = new List<Voxel?> { airVoxel };
        var voxelIdMap = new Dictionary<Voxel, uint>(ReferenceEqualityComparer.Instance) { [airVoxel] = 0 };
        var airId = 0u;

        foreach (var voxel in sortedVoxels)
        {
            var id = (uint)voxelIdLookup.Count;
            if (id > volume.MaxValue)
            {
                throw new InvalidOperationException("Sample volume voxel mapping exceeded available encoding range.");
            }
            voxelIdMap[voxel] = id;
            voxelIdLookup.Add(voxel);
        }

        // Build substance mapping for smooth meshing
        var substanceIdLookup = new List<Substance> { container.AirSubstance };
        var substanceIdMap = new Dictionary<Substance, uint>(ReferenceEqualityComparer.Instance) { [container.AirSubstance] = 0 };

        foreach (var substance in sortedSubstances)
        {
            var id = (uint)substanceIdLookup.Count;
            if (id > volume.MaxValue)
            {
                throw new InvalidOperationException("Sample volume substance mapping exceeded available encoding range.");
            }
            substanceIdMap[substance] = id;
            substanceIdLookup.Add(substance);
        }

        // Second pass: populate volumes
        var voxelVolume = new VoxelVolume(size);
        var smoothVolume = new VoxelVolume(size);
        
        for (int x = 0; x < size.X; x++)
        {
            for (int y = 0; y < size.Y; y++)
            {
                for (int z = 0; z < size.Z; z++)
                {
                    var global = new Vector3I(origin.X + x, origin.Y + y, origin.Z + z);
                    var voxel = container.GetVoxelAsVoxel(global);
                    var key = voxel ?? airVoxel;
                    
                    // Store voxel ID for cubic meshing
                    uint voxelId = ReferenceEquals(key, airVoxel) ? airId : voxelIdMap[key];
                    voxelVolume[x, y, z] = voxelId;
                    
                    // Store substance ID for smooth meshing (only for SmoothVoxel)
                    uint substanceId = airId;
                    if (key is SmoothVoxel smooth && smooth.Constituent != null)
                    {
                        var substance = smooth.Constituent;
                        if (ShouldRenderSubstance(substance))
                        {
                            substanceId = substanceIdMap[substance];
                        }
                    }
                    smoothVolume[x, y, z] = substanceId;
                }
            }
        }

        return (
            new SampledVolume(smoothVolume, substanceIdLookup, airId),
            new CubicSurfaceMeshBuilder.CubicSampledVolume(voxelVolume, voxelIdLookup, airId)
        );
    }

    private SampledVolume AcquireVolume(VoxelContainer container, SurfaceMeshJob job)
    {
        var (smoothVolume, _) = AcquireVoxelVolumes(container, job);
        return smoothVolume;
    }

    private IReadOnlyList<SurfaceMeshResult> BuildSmoothMeshes(SampledVolume sampledVolume, SurfaceMeshJob job)
    {
        var aggregate = _marchingCubes.BuildAggregate(sampledVolume.Volume, sampledVolume.AirId);
        if (aggregate == null)
        {
            return Array.Empty<SurfaceMeshResult>();
        }

        return TrimAggregateToJob(aggregate.Value, job, sampledVolume);
    }

    private IReadOnlyList<SurfaceMeshResult> BuildCubicMeshes(CubicSurfaceMeshBuilder.CubicSampledVolume cubicVolume, SurfaceMeshJob job)
    {
        var renderOffset = new Vector3I(job.Padding, job.Padding, job.Padding);
        var cubicResults = _cubicMesher.Build(cubicVolume, renderOffset, job.RenderSize);
        
        var results = new List<SurfaceMeshResult>(cubicResults.Count);
        foreach (var cubicResult in cubicResults)
        {
            var buffers = new SurfaceMeshBuffers(
                cubicResult.Buffers.Vertices,
                cubicResult.Buffers.Normals,
                cubicResult.Buffers.Indices);
            
            results.Add(new SurfaceMeshResult(cubicResult.Substance, buffers));
        }
        
        return results;
    }

    private IReadOnlyList<SurfaceMeshResult> BuildFromVolume(SampledVolume sampledVolume, SurfaceMeshJob job)
    {
        return BuildSmoothMeshes(sampledVolume, job);
    }

    private IReadOnlyList<SurfaceMeshResult> TrimAggregateToJob(SurfaceMeshAggregate aggregate, SurfaceMeshJob job, SampledVolume sample)
    {
        var padding = job.Padding;
        var renderMin = new Vector3(padding, padding, padding) * _voxelSize;
        var renderMax = new Vector3(
            padding + job.RenderSize.X,
            padding + job.RenderSize.Y,
            padding + job.RenderSize.Z) * _voxelSize;
        var offset = new Vector3(padding, padding, padding) * _voxelSize;

        var vertices = aggregate.Vertices;
        var normals = aggregate.Normals;
        var indices = aggregate.Indices;
        var triangleMaterials = aggregate.TriangleMaterials;

        var perMaterial = new Dictionary<uint, MeshAccumulator>();

        for (int tri = 0, idx = 0; tri < triangleMaterials.Count && idx + 2 < indices.Count; tri++)
        {
            var ia = indices[idx++];
            var ib = indices[idx++];
            var ic = indices[idx++];

            var va = vertices[ia];
            var vb = vertices[ib];
            var vc = vertices[ic];

            var triMin = new Vector3(
                Mathf.Min(va.X, Mathf.Min(vb.X, vc.X)),
                Mathf.Min(va.Y, Mathf.Min(vb.Y, vc.Y)),
                Mathf.Min(va.Z, Mathf.Min(vb.Z, vc.Z)));

            var triMax = new Vector3(
                Mathf.Max(va.X, Mathf.Max(vb.X, vc.X)),
                Mathf.Max(va.Y, Mathf.Max(vb.Y, vc.Y)),
                Mathf.Max(va.Z, Mathf.Max(vb.Z, vc.Z)));

            if (!BoxesOverlap(triMin, triMax, renderMin, renderMax))
            {
                continue;
            }

            var materialId = triangleMaterials[tri];
            if (materialId == sample.AirId)
            {
                continue;
            }

            if (!perMaterial.TryGetValue(materialId, out var accumulator))
            {
                accumulator = new MeshAccumulator();
                perMaterial.Add(materialId, accumulator);
            }

            AddIndex(accumulator, ia, va, normals[ia]);
            AddIndex(accumulator, ib, vb, normals[ib]);
            AddIndex(accumulator, ic, vc, normals[ic]);
        }

        var orderedMaterials = new List<uint>(perMaterial.Keys);
        orderedMaterials.Sort();

        var results = new List<SurfaceMeshResult>(orderedMaterials.Count);
        foreach (var materialId in orderedMaterials)
        {
            var accumulator = perMaterial[materialId];
            if (accumulator.Indices.Count == 0)
            {
                continue;
            }

            for (int i = 0; i < accumulator.Vertices.Count; i++)
            {
                accumulator.Vertices[i] -= offset;
            }

            var substance = sample.ResolveSubstance(materialId);
            var buffers = new SurfaceMeshBuffers(accumulator.Vertices, accumulator.Normals, accumulator.Indices);
            results.Add(new SurfaceMeshResult(substance, buffers));
        }

        return results;

        static void AddIndex(MeshAccumulator accumulator, int originalIndex, Vector3 vertex, Vector3 normal)
        {
            if (!accumulator.VertexRemap.TryGetValue(originalIndex, out var newIndex))
            {
                newIndex = accumulator.Vertices.Count;
                accumulator.VertexRemap.Add(originalIndex, newIndex);
                accumulator.Vertices.Add(vertex);
                accumulator.Normals.Add(normal);
            }

            accumulator.Indices.Add(newIndex);
        }
    }

    private static bool BoxesOverlap(Vector3 minA, Vector3 maxA, Vector3 minB, Vector3 maxB)
    {
        const float epsilon = 1e-4f;
        return minA.X <= maxB.X + epsilon && maxA.X + epsilon >= minB.X &&
               minA.Y <= maxB.Y + epsilon && maxA.Y + epsilon >= minB.Y &&
               minA.Z <= maxB.Z + epsilon && maxA.Z + epsilon >= minB.Z;
    }

    private static Vector3 ToVector3(Vector3I value) => new(value.X, value.Y, value.Z);

    private static bool ShouldRenderSubstance(Substance substance)
    {
        if (substance == null)
        {
            return false;
        }

        return substance.Visual is not EmptySubstanceVisual;
    }

    public readonly struct SurfaceMeshJob
    {
        private SurfaceMeshJob(
            Vector3I renderOrigin,
            Vector3I renderSize,
            Vector3I sampleOrigin,
            Vector3I sampleSize,
            int padding)
        {
            RenderOrigin = renderOrigin;
            RenderSize = renderSize;
            SampleOrigin = sampleOrigin;
            SampleSize = sampleSize;
            Padding = padding;
        }

        public Vector3I RenderOrigin { get; }
        public Vector3I RenderSize { get; }
        public Vector3I SampleOrigin { get; }
        public Vector3I SampleSize { get; }
        public int Padding { get; }
        public Vector3I RenderEnd => RenderOrigin + RenderSize;
        public Vector3I SampleEnd => SampleOrigin + SampleSize;

        public static SurfaceMeshJob Create(
            Vector3I renderOrigin,
            Vector3I renderSize,
            int padding)
        {
            if (renderSize.X <= 0 || renderSize.Y <= 0 || renderSize.Z <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(renderSize), "Render size must be positive.");
            }

            if (padding < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(padding), "Padding cannot be negative.");
            }

            var sampleOrigin = new Vector3I(
                renderOrigin.X - padding,
                renderOrigin.Y - padding,
                renderOrigin.Z - padding);

            var sampleSize = new Vector3I(
                renderSize.X + 2 * padding,
                renderSize.Y + 2 * padding,
                renderSize.Z + 2 * padding);

            return new SurfaceMeshJob(renderOrigin, renderSize, sampleOrigin, sampleSize, padding);
        }
    }

    public readonly struct SurfaceMeshResult
    {
        public SurfaceMeshResult(Substance substance, SurfaceMeshBuffers buffers)
        {
            Substance = substance;
            Buffers = buffers;
        }

        public Substance Substance { get; }
        public SurfaceMeshBuffers Buffers { get; }
    }

    public readonly struct SurfaceMeshBuffers
    {
        public SurfaceMeshBuffers(List<Vector3> vertices, List<Vector3> normals, List<int> indices)
        {
            Vertices = vertices;
            Normals = normals;
            Indices = indices;
        }

        public List<Vector3> Vertices { get; }
        public List<Vector3> Normals { get; }
        public List<int> Indices { get; }
    }

    private readonly struct SampledVolume
    {
        public SampledVolume(VoxelVolume volume, List<Substance> idLookup, uint airId)
        {
            Volume = volume;
            IdLookup = idLookup;
            AirId = airId;
        }

        public VoxelVolume Volume { get; }
        public IReadOnlyList<Substance> IdLookup { get; }
        public uint AirId { get; }

        public Substance ResolveSubstance(uint id)
        {
            if (id >= (uint)IdLookup.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(id), $"Sampled volume has no substance for id {id}.");
            }

            return IdLookup[(int)id];
        }
    }

    private readonly struct SurfaceMeshAggregate
    {
        public SurfaceMeshAggregate(List<Vector3> vertices, List<Vector3> normals, List<int> indices, List<uint> triangleMaterials)
        {
            Vertices = vertices;
            Normals = normals;
            Indices = indices;
            TriangleMaterials = triangleMaterials;
        }

        public List<Vector3> Vertices { get; }
        public List<Vector3> Normals { get; }
        public List<int> Indices { get; }
        public List<uint> TriangleMaterials { get; }
    }

    private sealed class MarchingCubesGenerator
    {
        private readonly float _voxelSize;
        private readonly int _morphRadius;
        private readonly int _smoothPasses;
        private readonly float _isoLevel = 0.5f;
        private readonly float _normalConfidenceThreshold;

        private static readonly Vector3I[] CornerOffsets =
        {
            new(0, 0, 0),
            new(1, 0, 0),
            new(1, 1, 0),
            new(0, 1, 0),
            new(0, 0, 1),
            new(1, 0, 1),
            new(1, 1, 1),
            new(0, 1, 1)
        };

        private static readonly Vector3I[] NeighborOffsets =
        {
            new(-1, 0, 0),
            new(1, 0, 0),
            new(0, -1, 0),
            new(0, 1, 0),
            new(0, 0, -1),
            new(0, 0, 1)
        };

        public MarchingCubesGenerator(float voxelSize, int morphRadius, int smoothPasses, float normalConfidenceThreshold)
        {
            _voxelSize = Math.Max(0.001f, voxelSize);
            _morphRadius = Math.Max(0, morphRadius);
            _smoothPasses = Math.Max(0, smoothPasses);
            _normalConfidenceThreshold = Math.Max(0.0f, normalConfidenceThreshold);
        }

        public SurfaceMeshAggregate? BuildAggregate(VoxelVolume volume, uint airMaterialId)
        {
            var size = volume.Size;
            var inside = new bool[size.X, size.Y, size.Z];
            var hasSolid = false;

            for (int x = 0; x < size.X; x++)
            {
                for (int y = 0; y < size.Y; y++)
                {
                    for (int z = 0; z < size.Z; z++)
                    {
                        var isInside = volume[x, y, z] != airMaterialId;
                        inside[x, y, z] = isInside;
                        hasSolid |= isInside;
                    }
                }
            }

            if (!hasSolid)
            {
                return null;
            }

            if (_morphRadius > 0)
            {
                inside = MorphologicalClosing(inside, _morphRadius);
            }

            var field = BuildScalarField(inside, _smoothPasses);
            var gradients = ComputeGradients(field, _voxelSize);

            var dims = new Vector3I(size.X - 1, size.Y - 1, size.Z - 1);
            var vertices = new List<Vector3>();
            var indices = new List<int>();
            var edgeVertices = new Vector3[12];
            var edgeMaterials = new uint[12];
            var cubeValues = new float[8];
            var cornerMaterials = new uint[8];
            var triangleMaterials = new List<uint>();
            var triVertexMaterials = new uint[3];

            for (int x = 0; x < dims.X; x++)
            {
                for (int y = 0; y < dims.Y; y++)
                {
                    for (int z = 0; z < dims.Z; z++)
                    {
                        var flagIndex = 0;
                        var hasMaterial = false;
                        for (int i = 0; i < CornerOffsets.Length; i++)
                        {
                            var corner = CornerOffsets[i];
                            cornerMaterials[i] = volume[x + corner.X, y + corner.Y, z + corner.Z];
                            hasMaterial |= cornerMaterials[i] != airMaterialId;
                            var value = field[x + corner.X, y + corner.Y, z + corner.Z];
                            cubeValues[i] = value;
                            if (value <= _isoLevel)
                            {
                                flagIndex |= 1 << i;
                            }
                        }

                        if (!hasMaterial)
                        {
                            continue;
                        }

                        var edgeFlags = MarchingCubeTables.CubeEdgeFlags[flagIndex];
                        if (edgeFlags == 0)
                        {
                            continue;
                        }

                        var cellOrigin = new Vector3(x, y, z);

                        for (int edge = 0; edge < 12; edge++)
                        {
                            if ((edgeFlags & (1 << edge)) == 0)
                            {
                                continue;
                            }

                            var a = MarchingCubeTables.EdgeConnection[edge, 0];
                            var b = MarchingCubeTables.EdgeConnection[edge, 1];
                            var valueA = cubeValues[a];
                            var valueB = cubeValues[b];
                            var offset = GetOffset(valueA, valueB);

                            var baseVertex = MarchingCubeTables.VertexOffset[a];
                            var direction = MarchingCubeTables.EdgeDirection[edge];

                            var point = baseVertex + direction * offset;
                            edgeVertices[edge] = (cellOrigin + point) * _voxelSize;

                            edgeMaterials[edge] = DetermineEdgeMaterial(
                                cornerMaterials,
                                cubeValues,
                                a,
                                b,
                                airMaterialId);
                        }

                        for (int tri = 0; tri < 5; tri++)
                        {
                            var tableIndex = MarchingCubeTables.TriangleConnectionTable[flagIndex, tri * 3];
                            if (tableIndex < 0)
                            {
                                break;
                            }

                            var vertexStart = vertices.Count;
                            for (int cornerIndex = 0; cornerIndex < 3; cornerIndex++)
                            {
                                var edgeIndex = MarchingCubeTables.TriangleConnectionTable[flagIndex, tri * 3 + cornerIndex];
                                var vertex = edgeVertices[edgeIndex];
                                vertices.Add(vertex);
                                indices.Add(vertexStart + MarchingCubeTables.WindingOrder[cornerIndex]);
                                triVertexMaterials[cornerIndex] = edgeMaterials[edgeIndex];
                            }

                            var faceMaterial = DetermineFaceMaterial(triVertexMaterials, airMaterialId);
                            triangleMaterials.Add(faceMaterial);
                        }
                    }
                }
            }

            if (indices.Count == 0 || vertices.Count == 0)
            {
                return null;
            }

            var normals = OrientFacesAndComputeVertexNormals(vertices, indices, triangleMaterials, gradients, _voxelSize, _normalConfidenceThreshold);
            return new SurfaceMeshAggregate(vertices, normals, indices, triangleMaterials);
        }

        private float GetOffset(float valueA, float valueB)
        {
            var delta = valueB - valueA;
            if (Math.Abs(delta) < 1e-6f)
            {
                return 0.5f;
            }

            var t = (_isoLevel - valueA) / delta;
            return Mathf.Clamp(t, 0.0f, 1.0f);
        }

        private static List<Vector3> OrientFacesAndComputeVertexNormals(
            List<Vector3> vertices,
            List<int> indices,
            List<uint> triangleMaterials,
            (float[,,] gx, float[,,] gy, float[,,] gz) gradients,
            float voxelSize,
            float normalConfidenceThreshold)
        {
            var accumulated = new Vector3[vertices.Count];
            var ambiguousTriangles = normalConfidenceThreshold > 0.0f
                ? new List<(int ia, int ib, int ic, uint material)>()
                : null;
            var confidenceThresholdSq = normalConfidenceThreshold > 0.0f
                ? normalConfidenceThreshold * normalConfidenceThreshold
                : 0.0f;
            var idx = 0;
            var triangleIndex = 0;
            while (idx < indices.Count)
            {
                var ia = indices[idx];
                var ib = indices[idx + 1];
                var ic = indices[idx + 2];

                var va = vertices[ia];
                var vb = vertices[ib];
                var vc = vertices[ic];

                var faceNormal = (vb - va).Cross(vc - va);
                if (faceNormal.LengthSquared() < 1e-12f)
                {
                    indices.RemoveRange(idx, 3);
                    triangleMaterials.RemoveAt(triangleIndex);
                    continue;
                }

                var centroidVoxel = (va + vb + vc) / (3.0f * Math.Max(voxelSize, 1e-6f));
                var gradient = SampleGradient(gradients, centroidVoxel);
                var gradientLengthSquared = gradient.LengthSquared();

                if (gradientLengthSquared > 1e-10f && faceNormal.Dot(gradient) < 0.0f)
                {
                    (indices[idx + 1], indices[idx + 2]) = (indices[idx + 2], indices[idx + 1]);
                    ib = indices[idx + 1];
                    ic = indices[idx + 2];
                    vb = vertices[ib];
                    vc = vertices[ic];
                    faceNormal = (vb - va).Cross(vc - va);
                    if (faceNormal.LengthSquared() < 1e-12f)
                    {
                        indices.RemoveRange(idx, 3);
                        triangleMaterials.RemoveAt(triangleIndex);
                        continue;
                    }
                }

                if (ambiguousTriangles != null && confidenceThresholdSq > 0.0f && gradientLengthSquared <= confidenceThresholdSq)
                {
                    var material = triangleMaterials[triangleIndex];
                    ambiguousTriangles.Add((ia, ib, ic, material));
                }

                accumulated[ia] -= faceNormal;
                accumulated[ib] -= faceNormal;
                accumulated[ic] -= faceNormal;
                idx += 3;
                triangleIndex++;
            }

            if (ambiguousTriangles != null && ambiguousTriangles.Count > 0)
            {
                foreach (var (ia, ib, ic, material) in ambiguousTriangles)
                {
                    indices.Add(ia);
                    indices.Add(ic);
                    indices.Add(ib);
                    triangleMaterials.Add(material);
                }
            }

            var voxelScale = Math.Max(voxelSize, 1e-6f);
            var normalList = new List<Vector3>(vertices.Count);
            for (int i = 0; i < vertices.Count; i++)
            {
                var samplePoint = vertices[i] / voxelScale;
                var gradient = SampleGradient(gradients, samplePoint);
                Vector3 normal;

                // Use the scalar field gradient to drive smooth shading; fall back if the sample is unreliable.
                if (gradient.LengthSquared() >= 1e-12f)
                {
                    normal = (-gradient).Normalized();
                }
                else
                {
                    var fallback = accumulated[i];
                    normal = fallback.LengthSquared() < 1e-12f ? Vector3.Up : fallback.Normalized();
                }

                normalList.Add(normal);
            }

            return normalList;
        }

        private uint DetermineEdgeMaterial(
            uint[] cornerMaterials,
            float[] cubeValues,
            int cornerIndexA,
            int cornerIndexB,
            uint airMaterialId)
        {
            var materialA = cornerMaterials[cornerIndexA];
            var materialB = cornerMaterials[cornerIndexB];

            var solidA = materialA != airMaterialId;
            var solidB = materialB != airMaterialId;

            if (solidA && !solidB)
            {
                return materialA;
            }

            if (solidB && !solidA)
            {
                return materialB;
            }

            if (solidA && solidB)
            {
                if (Mathf.IsEqualApprox(cubeValues[cornerIndexA], cubeValues[cornerIndexB], 1e-6f))
                {
                    return materialA >= materialB ? materialA : materialB;
                }

                return cubeValues[cornerIndexA] >= cubeValues[cornerIndexB] ? materialA : materialB;
            }

            return DetermineDominantMaterial(cornerMaterials, airMaterialId);
        }

        private uint DetermineFaceMaterial(uint[] vertexMaterials, uint airMaterialId)
        {
            uint selected = airMaterialId;
            for (int i = 0; i < vertexMaterials.Length; i++)
            {
                var candidate = vertexMaterials[i];
                if (candidate == airMaterialId)
                {
                    continue;
                }

                if (candidate > selected)
                {
                    selected = candidate;
                }
            }

            return selected;
        }

        private uint DetermineDominantMaterial(uint[] cornerMaterials, uint airMaterialId)
        {
            Span<uint> materials = stackalloc uint[8];
            Span<int> votes = stackalloc int[8];
            var uniqueCount = 0;

            for (int i = 0; i < cornerMaterials.Length; i++)
            {
                var material = cornerMaterials[i];
                if (material == airMaterialId)
                {
                    continue;
                }

                var foundIndex = -1;
                for (int j = 0; j < uniqueCount; j++)
                {
                    if (materials[j] == material)
                    {
                        foundIndex = j;
                        break;
                    }
                }

                if (foundIndex >= 0)
                {
                    votes[foundIndex]++;
                }
                else
                {
                    materials[uniqueCount] = material;
                    votes[uniqueCount] = 1;
                    uniqueCount++;
                }
            }

            if (uniqueCount == 0)
            {
                return airMaterialId;
            }

            var best = 0;
            for (int i = 1; i < uniqueCount; i++)
            {
                if (votes[i] > votes[best] || (votes[i] == votes[best] && materials[i] > materials[best]))
                {
                    best = i;
                }
            }

            return materials[best];
        }
        private static float[,,] BuildScalarField(bool[,,] inside, int smoothPasses)
        {
            var sx = inside.GetLength(0);
            var sy = inside.GetLength(1);
            var sz = inside.GetLength(2);
            var field = new float[sx, sy, sz];

            for (int x = 0; x < sx; x++)
            {
                for (int y = 0; y < sy; y++)
                {
                    for (int z = 0; z < sz; z++)
                    {
                        field[x, y, z] = inside[x, y, z] ? 1.0f : 0.0f;
                    }
                }
            }

            for (int pass = 0; pass < smoothPasses; pass++)
            {
                field = SmoothField(field);
            }

            return field;
        }

        private static float[,,] SmoothField(float[,,] field)
        {
            var sx = field.GetLength(0);
            var sy = field.GetLength(1);
            var sz = field.GetLength(2);
            var result = new float[sx, sy, sz];

            for (int x = 0; x < sx; x++)
            {
                for (int y = 0; y < sy; y++)
                {
                    for (int z = 0; z < sz; z++)
                    {
                        var sum = field[x, y, z];
                        var count = 1;

                        if (x > 0)
                        {
                            sum += field[x - 1, y, z];
                            count++;
                        }

                        if (x < sx - 1)
                        {
                            sum += field[x + 1, y, z];
                            count++;
                        }

                        if (y > 0)
                        {
                            sum += field[x, y - 1, z];
                            count++;
                        }

                        if (y < sy - 1)
                        {
                            sum += field[x, y + 1, z];
                            count++;
                        }

                        if (z > 0)
                        {
                            sum += field[x, y, z - 1];
                            count++;
                        }

                        if (z < sz - 1)
                        {
                            sum += field[x, y, z + 1];
                            count++;
                        }

                        result[x, y, z] = sum / count;
                    }
                }
            }

            return result;
        }

        private static (float[,,] gx, float[,,] gy, float[,,] gz) ComputeGradients(float[,,] field, float voxelSize)
        {
            var sx = field.GetLength(0);
            var sy = field.GetLength(1);
            var sz = field.GetLength(2);
            var gx = new float[sx, sy, sz];
            var gy = new float[sx, sy, sz];
            var gz = new float[sx, sy, sz];
            var inv = 1.0f / Math.Max(voxelSize, 1e-6f);

            for (int x = 0; x < sx; x++)
            {
                for (int y = 0; y < sy; y++)
                {
                    for (int z = 0; z < sz; z++)
                    {
                        var xPrev = Math.Max(x - 1, 0);
                        var xNext = Math.Min(x + 1, sx - 1);
                        var yPrev = Math.Max(y - 1, 0);
                        var yNext = Math.Min(y + 1, sy - 1);
                        var zPrev = Math.Max(z - 1, 0);
                        var zNext = Math.Min(z + 1, sz - 1);

                        gx[x, y, z] = (field[xNext, y, z] - field[xPrev, y, z]) * 0.5f * inv;
                        gy[x, y, z] = (field[x, yNext, z] - field[x, yPrev, z]) * 0.5f * inv;
                        gz[x, y, z] = (field[x, y, zNext] - field[x, y, zPrev]) * 0.5f * inv;
                    }
                }
            }

            return (gx, gy, gz);
        }

        private static Vector3 SampleGradient((float[,,] gx, float[,,] gy, float[,,] gz) gradients, Vector3 position)
        {
            var gx = gradients.gx;
            var gy = gradients.gy;
            var gz = gradients.gz;
            var nx = Trilinear(gx, position);
            var ny = Trilinear(gy, position);
            var nz = Trilinear(gz, position);
            return new Vector3(nx, ny, nz);
        }

        private static float Trilinear(float[,,] field, Vector3 position)
        {
            var sx = field.GetLength(0);
            var sy = field.GetLength(1);
            var sz = field.GetLength(2);

            var x = Mathf.Clamp(position.X, 0.0f, sx - 1);
            var y = Mathf.Clamp(position.Y, 0.0f, sy - 1);
            var z = Mathf.Clamp(position.Z, 0.0f, sz - 1);

            var x0 = Mathf.FloorToInt(x);
            var y0 = Mathf.FloorToInt(y);
            var z0 = Mathf.FloorToInt(z);
            var x1 = Math.Min(x0 + 1, sx - 1);
            var y1 = Math.Min(y0 + 1, sy - 1);
            var z1 = Math.Min(z0 + 1, sz - 1);

            var xd = x - x0;
            var yd = y - y0;
            var zd = z - z0;

            var c000 = field[x0, y0, z0];
            var c100 = field[x1, y0, z0];
            var c010 = field[x0, y1, z0];
            var c110 = field[x1, y1, z0];
            var c001 = field[x0, y0, z1];
            var c101 = field[x1, y0, z1];
            var c011 = field[x0, y1, z1];
            var c111 = field[x1, y1, z1];

            var c00 = c000 * (1 - xd) + c100 * xd;
            var c10 = c010 * (1 - xd) + c110 * xd;
            var c01 = c001 * (1 - xd) + c101 * xd;
            var c11 = c011 * (1 - xd) + c111 * xd;

            var c0 = c00 * (1 - yd) + c10 * yd;
            var c1 = c01 * (1 - yd) + c11 * yd;

            return c0 * (1 - zd) + c1 * zd;
        }

        private static bool[,,] MorphologicalClosing(bool[,,] source, int radius)
        {
            var sx = source.GetLength(0);
            var sy = source.GetLength(1);
            var sz = source.GetLength(2);

            var work = (bool[,,])source.Clone();
            var temp = new bool[sx, sy, sz];

            for (int i = 0; i < radius; i++)
            {
                BinaryDilate(work, temp);
                (work, temp) = (temp, work);
            }

            for (int i = 0; i < radius; i++)
            {
                BinaryErode(work, temp);
                (work, temp) = (temp, work);
            }

            return work;
        }

        private static void BinaryDilate(bool[,,] source, bool[,,] destination)
        {
            var sx = source.GetLength(0);
            var sy = source.GetLength(1);
            var sz = source.GetLength(2);

            for (int x = 0; x < sx; x++)
            {
                for (int y = 0; y < sy; y++)
                {
                    for (int z = 0; z < sz; z++)
                    {
                        destination[x, y, z] = false;
                        var value = source[x, y, z];
                        if (value)
                        {
                            destination[x, y, z] = true;
                            continue;
                        }

                        foreach (var offset in NeighborOffsets)
                        {
                            var nx = x + offset.X;
                            var ny = y + offset.Y;
                            var nz = z + offset.Z;
                            if (nx < 0 || nx >= sx || ny < 0 || ny >= sy || nz < 0 || nz >= sz)
                            {
                                continue;
                            }

                            if (source[nx, ny, nz])
                            {
                                destination[x, y, z] = true;
                                break;
                            }
                        }
                    }
                }
            }
        }

        private static void BinaryErode(bool[,,] source, bool[,,] destination)
        {
            var sx = source.GetLength(0);
            var sy = source.GetLength(1);
            var sz = source.GetLength(2);

            for (int x = 0; x < sx; x++)
            {
                for (int y = 0; y < sy; y++)
                {
                    for (int z = 0; z < sz; z++)
                    {
                        if (!source[x, y, z])
                        {
                            destination[x, y, z] = false;
                            continue;
                        }

                        var keep = true;
                        foreach (var offset in NeighborOffsets)
                        {
                            var nx = x + offset.X;
                            var ny = y + offset.Y;
                            var nz = z + offset.Z;
                            if (nx < 0 || nx >= sx || ny < 0 || ny >= sy || nz < 0 || nz >= sz)
                            {
                                keep = false;
                                break;
                            }

                            if (!source[nx, ny, nz])
                            {
                                keep = false;
                                break;
                            }
                        }

                        destination[x, y, z] = keep;
                    }
                }
            }
        }
    }

    private sealed class MeshAccumulator
    {
        public Dictionary<int, int> VertexRemap { get; } = new();
        public List<Vector3> Vertices { get; } = new();
        public List<Vector3> Normals { get; } = new();
        public List<int> Indices { get; } = new();
    }
}
