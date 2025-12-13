using Godot;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;

#nullable enable

namespace Thundertonic.Worldbuilder.Core;

public partial class VoxelContainer : Node3D
{
    private const int ChunkEdgeLength = 16;

    [Export] public float VoxelSize { get; set; } = 1.0f;
    [Export] public bool BuildOnReady { get; set; } = true;
    [Export(PropertyHint.Range, "0,4,1")] public int MorphRadius { get; set; } = 0;
    [Export(PropertyHint.Range, "0,3,1")] public int SmoothPasses { get; set; } = 1;
    [Export(PropertyHint.Range, "0,1,0.001")] public float NormalConfidenceThreshold { get; set; } = 0.3f;
    [Export] public Vector2I WorldFootprint { get; set; } = new(128, 128);
    [Export(PropertyHint.Range, "8,256,1")] public int WorldHeight { get; set; } = 64;
    [Export(PropertyHint.Range, "0,256,0.1")] public float TerrainMinHeight { get; set; } = 10.0f;
    [Export(PropertyHint.Range, "0,256,0.1")] public float TerrainMaxHeight { get; set; } = 20.0f;
    [Export] public NoiseTexture2D? HeightMapTexture { get; set; }
    [Export(PropertyHint.ResourceType, nameof(Substance))] public Substance? AirSubstanceResource { get; set; }
    [Export(PropertyHint.ResourceType, nameof(Substance))] public Substance? SurfaceSubstanceResource { get; set; }
    [Export(PropertyHint.ResourceType, nameof(Substance))] public Substance? UndergroundSubstanceResource { get; set; }
    [Export] public Godot.Collections.Array<SubstanceMaterialBinding> SubstanceMaterials { get; set; } = new();

    private float _remeshTickInterval = 0.1f;
    [Export(PropertyHint.Range, "0.05,5.0,0.05")]
    public float RemeshTickInterval
    {
        get => _remeshTickInterval;
        set
        {
            _remeshTickInterval = Mathf.Max(0.01f, value);
            if (_remeshTimer != null)
            {
                _remeshTimer.WaitTime = _remeshTickInterval;
                if (_remeshTimer.IsStopped())
                {
                    _remeshTimer.Start();
                }
            }
        }
    }

    private NodePath _remeshTimerPath = new();
    [Export]
    public NodePath RemeshTimerPath
    {
        get => _remeshTimerPath;
        set => _remeshTimerPath = value;
    }

    private Node3D? _meshRoot;
    private NoiseTerrainGenerator? _terrainGenerator;
    private SurfaceMeshBuilder? _meshBuilder;
    private readonly ConcurrentQueue<ChunkBuildResult> _completedChunks = new();
    private readonly List<Task> _activeGenerationTasks = new();
    private readonly Dictionary<Vector3I, VoxelChunk> _chunks = new();
    private readonly HashSet<VoxelChunk> _dirtyChunks = new();
    private readonly Dictionary<Substance, Material?> _substanceMaterialMap = new();
    private Timer? _remeshTimer;
    private bool _isGenerating;
    private int _generationVersion;
    private Vector3I _worldSize = Vector3I.Zero;
    private IntAabb _worldBounds = IntAabb.Empty;
    internal Substance AirSubstance => RequireSubstance(AirSubstanceResource, "air");
    internal Substance SurfaceSubstance => RequireSubstance(SurfaceSubstanceResource, "surface");
    internal Substance UndergroundSubstance => RequireSubstance(UndergroundSubstanceResource, "underground");
    internal Voxel? AirVoxel { get; private set; }

    public override void _Ready()
    {
        // Initialize registries
        SubstanceRegistry.EnsureInitialized(GetTree(), enableHotReload: !Engine.IsEditorHint());
        VoxelRegistry.EnsureInitialized(GetTree(), enableHotReload: !Engine.IsEditorHint());

        RebuildMaterialMap();
        // Set up the remesh timer
        _remeshTimer = GetNode<Timer>(RemeshTimerPath);
        _remeshTimer.Timeout += OnRemeshTimerTimeout;
        _remeshTimer.WaitTime = RemeshTickInterval;
        _remeshTimer.Start();

        if (BuildOnReady)
        {
            Rebuild();
        }
    }

    public override void _ExitTree()
    {
        base._ExitTree();
    }

    public override void _Process(double delta)
    {
        ProcessCompletedChunks();

        if (!_isGenerating)
        {
            return;
        }

        for (int i = _activeGenerationTasks.Count - 1; i >= 0; i--)
        {
            var task = _activeGenerationTasks[i];
            if (!task.IsCompleted)
            {
                continue;
            }

            if (task.IsFaulted && task.Exception != null)
            {
                GD.PushError(task.Exception.Flatten().Message);
            }

            _activeGenerationTasks.RemoveAt(i);
        }

        if (_activeGenerationTasks.Count == 0)
        {
            ProcessCompletedChunks();

            if (_completedChunks.IsEmpty)
            {
                _isGenerating = false;
                SetProcess(false);
                GD.Print("World generation complete.");
            }
        }
    }

    public void Rebuild()
    {
        RebuildMaterialMap();
        ResetGenerationState();
        EnsureMeshRoot();
        ClearMeshRoot();

        if (!TryGetConfiguredSubstances(out var airSubstance, out var surfaceSubstance, out var undergroundSubstance))
        {
            return;
        }

        if (HeightMapTexture == null)
        {
            GD.PushWarning("HeightMapTexture is not assigned; skipping generation.");
            return;
        }

        if (TerrainMaxHeight < TerrainMinHeight)
        {
            (TerrainMinHeight, TerrainMaxHeight) = (TerrainMaxHeight, TerrainMinHeight);
        }

        var worldHeight = Math.Max(1, WorldHeight);
        var footprint = new Vector2I(Math.Max(1, WorldFootprint.X), Math.Max(1, WorldFootprint.Y));
        var worldSize = new Vector3I(footprint.X, worldHeight, footprint.Y);

        try
        {
            _terrainGenerator = new NoiseTerrainGenerator(
                HeightMapTexture,
                footprint,
                worldHeight,
                TerrainMinHeight,
                TerrainMaxHeight,
                airSubstance,
                surfaceSubstance,
                undergroundSubstance);
            
            AirVoxel = _terrainGenerator.AirVoxel;
        }
        catch (Exception ex)
        {
            GD.PushError($"Failed to initialize terrain generator: {ex.Message}");
            return;
        }

        _worldSize = worldSize;
        _worldBounds = IntAabb.FromPositionSize(Vector3I.Zero, worldSize);
        _meshBuilder = new SurfaceMeshBuilder(VoxelSize, MorphRadius, SmoothPasses, NormalConfidenceThreshold);

        var chunks = CreateChunks(worldSize);
        if (chunks.Count == 0)
        {
            return;
        }

        _chunks.Clear();
        foreach (var chunk in chunks)
        {
            _chunks[chunk.Origin] = chunk;
        }

        QueueChunkGeneration(chunks);
    }

    private void ResetGenerationState()
    {
        _isGenerating = false;
        _terrainGenerator = null;
        _meshBuilder = null;
        _activeGenerationTasks.Clear();
        while (_completedChunks.TryDequeue(out _))
        {
        }

        lock (_dirtyChunks)
        {
            _dirtyChunks.Clear();
        }

        _generationVersion++;
        SetProcess(false);
        _chunks.Clear();
        _worldSize = Vector3I.Zero;
        _worldBounds = IntAabb.Empty;
    }

    private void QueueChunkGeneration(List<VoxelChunk> chunks)
    {
        var builder = _meshBuilder;
        if (builder == null)
        {
            return;
        }

        var version = _generationVersion;

        foreach (var chunk in chunks)
        {
            var job = CreateSurfaceMeshJob(chunk);

            var task = Task.Run(() =>
            {
                try
                {
                    var meshes = builder.Build(this, job);
                    var result = new ChunkBuildResult(version, chunk, job, meshes);
                    _completedChunks.Enqueue(result);
                }
                catch (Exception ex)
                {
                    GD.PushError($"Chunk generation failed: {ex.Message}");
                }
            });

            _activeGenerationTasks.Add(task);
        }

        if (_activeGenerationTasks.Count == 0)
        {
            return;
        }

        GD.Print($"Queued {_activeGenerationTasks.Count} terrain chunks for generation (version {version}).");

        _isGenerating = true;
        SetProcess(true);
    }

    private void ProcessCompletedChunks()
    {
        while (_completedChunks.TryDequeue(out var result))
        {
            if (result.GenerationId != _generationVersion)
            {
                continue;
            }

            InstantiateChunkResult(result);
        }
    }

    private void InstantiateChunkResult(ChunkBuildResult result)
    {
        var chunk = result.Chunk;

        chunk.PrepareForMeshUpdate();

        if (result.Meshes.Count == 0)
        {
            chunk.SetMeshes(null);
            chunk.MarkRendered();

            var parent = chunk.GetParent();
            parent?.RemoveChild(chunk);
            return;
        }

        if (_meshRoot == null)
        {
            chunk.SetMeshes(null);
            chunk.MarkRendered();
            return;
        }

        if (chunk.GetParent() != _meshRoot)
        {
            chunk.GetParent()?.RemoveChild(chunk);
            _meshRoot.AddChild(chunk);
            if (Engine.IsEditorHint())
            {
                chunk.Owner = GetOwner();
            }
        }

        chunk.Position = ToVector3(chunk.Origin) * VoxelSize;

        var arrayMeshes = new List<ArrayMesh>();

        foreach (var meshResult in result.Meshes)
        {
            var substance = meshResult.Substance ?? AirSubstance;
            var label = string.IsNullOrWhiteSpace(substance.DisplayName)
                ? substance.GetType().Name
                : substance.DisplayName;

            var meshInstance = new MeshInstance3D { Name = $"Substance_{label}" };
            var arrayMesh = CreateArrayMesh(meshResult.Buffers);

            var material = ResolveMaterial(substance);
            if (material != null)
            {
                arrayMesh.SurfaceSetMaterial(0, material);
            }

            meshInstance.Mesh = arrayMesh;
            chunk.AddChild(meshInstance);
            if (Engine.IsEditorHint())
            {
                var owner = chunk.Owner ?? GetOwner();
                if (owner != null)
                {
                    meshInstance.Owner = owner;
                }
            }

            arrayMeshes.Add(arrayMesh);
        }

        chunk.SetMeshes(arrayMeshes);
        chunk.MarkRendered();

        try
        {
            chunk.MakePhysical();
        }
        catch (Exception ex)
        {
            GD.PushError($"Failed to make chunk physical: {ex.Message}");
        }
    }

    public Substance GetVoxel(Vector3I globalPosition)
    {
        var voxel = GetVoxelAsVoxel(globalPosition);
        if (voxel is ShapedVoxel shaped && shaped.Constituent != null)
        {
            return shaped.Constituent;
        }

        return AirSubstance;
    }

    internal Voxel GetVoxelAsVoxel(Vector3I globalPosition)
    {
        var generator = _terrainGenerator;
        if (generator == null || _worldBounds.IsEmpty)
        {
            return AirVoxel ?? throw new InvalidOperationException("AirVoxel is not initialized.");
        }

        if (!IsInsideWorld(globalPosition))
        {
            return AirVoxel!;
        }

        var chunkOrigin = ComputeChunkOrigin(globalPosition);
        if (!_chunks.TryGetValue(chunkOrigin, out var chunk))
        {
            return AirVoxel!;
        }

        chunk.EnsureLoaded(generator.SampleVoxel);

        var local = globalPosition - chunk.Origin;
        return chunk.GetVoxel(local, generator.SampleVoxel);
    }

    /// <summary>
    /// Gets the chunk at the specified origin position.
    /// </summary>
    public VoxelChunk? GetChunk(Vector3I origin)
    {
        return _chunks.TryGetValue(origin, out var chunk) ? chunk : null;
    }

    /// <summary>
    /// Promotes a chunk from Rendered to Physical state, adding collision shapes.
    /// </summary>
    public void MakeChunkPhysical(Vector3I origin)
    {
        if (!_chunks.TryGetValue(origin, out var chunk))
        {
            GD.PushWarning($"Chunk at {origin} not found.");
            return;
        }

        try
        {
            chunk.MakePhysical();
        }
        catch (Exception ex)
        {
            GD.PushError($"Failed to make chunk physical at {origin}: {ex.Message}");
        }
    }

    /// <summary>
    /// Demotes a chunk from Physical to Rendered state, removing collision shapes.
    /// </summary>
    public void DemoteChunkToRendered(Vector3I origin)
    {
        if (!_chunks.TryGetValue(origin, out var chunk))
        {
            GD.PushWarning($"Chunk at {origin} not found.");
            return;
        }

        chunk.DemoteToRendered();
    }

    /// <summary>
    /// Demotes a chunk from Rendered to Loaded state, removing visual meshes but keeping voxel data.
    /// </summary>
    public void DemoteChunkToLoaded(Vector3I origin)
    {
        if (!_chunks.TryGetValue(origin, out var chunk))
        {
            GD.PushWarning($"Chunk at {origin} not found.");
            return;
        }

        chunk.DemoteToLoaded();
    }

    /// <summary>
    /// Unloads a chunk completely, freeing all resources.
    /// </summary>
    public void UnloadChunk(Vector3I origin)
    {
        if (!_chunks.TryGetValue(origin, out var chunk))
        {
            GD.PushWarning($"Chunk at {origin} not found.");
            return;
        }

        chunk.Unload();
    }

    /// <summary>
    /// Gets all chunk origins in the world.
    /// </summary>
    public IEnumerable<Vector3I> GetChunkOrigins()
    {
        return _chunks.Keys;
    }

    /// <summary>
    /// Fills a sphere of voxels centered at the given world position with the specified voxel type.
    /// </summary>
    public void FillSphere(Vector3 worldPosition, float radius, Voxel voxel)
    {
        if (voxel == null)
        {
            GD.PushWarning("FillSphere called with null voxel.");
            return;
        }

        if (_chunks.Count == 0 || _worldBounds.IsEmpty)
        {
            return;
        }

        GD.Print($"FillSphere called with parameters: worldPosition={worldPosition}, radius={radius}, voxel={voxel.DisplayName}");

        // Convert world position to the container's local space before sampling voxels
        var localCenter = ToLocal(worldPosition);
        var centerInVoxelSpace = localCenter / VoxelSize;
        var radiusInVoxels = radius / VoxelSize;
        var radiusSquared = radiusInVoxels * radiusInVoxels;

        var sphereBounds = IntAabb.FromCenterRadius(centerInVoxelSpace, radiusInVoxels);
        if (sphereBounds.IsEmpty)
        {
            return;
        }

        var smoothingMargin = Math.Max(0, SurfaceMeshBuilder.ComputeRequiredPadding(MorphRadius, SmoothPasses));
        var expandedBounds = sphereBounds
            .Grow(smoothingMargin) // grow for smoothing so adjacent chunks remesh correctly
            .Intersection(_worldBounds);

        GD.Print($"FillSphere voxel bounds: {expandedBounds}");

        if (expandedBounds.IsEmpty)
        {
            return;
        }

        var dirtyChunks = new HashSet<VoxelChunk>();
        var generator = _terrainGenerator;

        for (int x = expandedBounds.Min.X; x <= expandedBounds.Max.X; x++)
        {
            for (int y = expandedBounds.Min.Y; y <= expandedBounds.Max.Y; y++)
            {
                for (int z = expandedBounds.Min.Z; z <= expandedBounds.Max.Z; z++)
                {
                    var dx = (x + 0.5f) - centerInVoxelSpace.X;
                    var dy = (y + 0.5f) - centerInVoxelSpace.Y;
                    var dz = (z + 0.5f) - centerInVoxelSpace.Z;
                    var distanceSquared = dx * dx + dy * dy + dz * dz;

                    if (distanceSquared > radiusSquared)
                    {
                        continue;
                    }

                    var voxelCoord = new Vector3I(x, y, z);
                    var chunkOrigin = ComputeChunkOrigin(voxelCoord);
                    if (!_chunks.TryGetValue(chunkOrigin, out var chunk))
                    {
                        continue;
                    }

                    if (generator != null)
                    {
                        chunk.EnsureLoaded(generator.SampleVoxel);
                    }

                    var localPosition = voxelCoord - chunk.Origin;
                    if (!chunk.SetVoxel(localPosition, voxel))
                    {
                        continue;
                    }

                    dirtyChunks.Add(chunk);
                }
            }
        }

        if (dirtyChunks.Count == 0)
        {
            return;
        }

        foreach (var chunk in GetChunksIntersectingBounds(expandedBounds))
        {
            dirtyChunks.Add(chunk);
        }

        GD.Print($"Filled sphere at {worldPosition} with radius {radius}, affecting {dirtyChunks.Count} chunks.");

        lock (_dirtyChunks)
        {
            foreach (var chunk in dirtyChunks)
            {
                _dirtyChunks.Add(chunk);
            }
        }
    }

    /// <summary>
    /// Remeshes all dirty chunks and clears the dirty list.
    /// Called on each remesh tick.
    /// </summary>
    public void Remesh()
    {
        List<VoxelChunk> chunksToRemesh;

        lock (_dirtyChunks)
        {
            if (_dirtyChunks.Count == 0)
            {
                return;
            }

            chunksToRemesh = [.. _dirtyChunks];
            _dirtyChunks.Clear();
        }

        QueueChunkGeneration(chunksToRemesh);
    }

    private void OnRemeshTimerTimeout()
    {
        Remesh();
    }

    private bool IsInsideWorld(Vector3I position)
    {
        return _worldBounds.HasPoint(position);
    }

    private Vector3I ComputeChunkOrigin(Vector3I position)
    {
        if (_worldBounds.IsEmpty)
        {
            return Vector3I.Zero;
        }

        var clamped = _worldBounds.ClampPoint(position);

        return new Vector3I(
            (clamped.X / ChunkEdgeLength) * ChunkEdgeLength,
            (clamped.Y / ChunkEdgeLength) * ChunkEdgeLength,
            (clamped.Z / ChunkEdgeLength) * ChunkEdgeLength);
    }

    private IEnumerable<VoxelChunk> GetChunksIntersectingBounds(IntAabb bounds)
    {
        if (bounds.IsEmpty)
        {
            yield break;
        }

        var minChunk = new Vector3I(
            bounds.Min.X / ChunkEdgeLength,
            bounds.Min.Y / ChunkEdgeLength,
            bounds.Min.Z / ChunkEdgeLength);

        var maxChunk = new Vector3I(
            bounds.Max.X / ChunkEdgeLength,
            bounds.Max.Y / ChunkEdgeLength,
            bounds.Max.Z / ChunkEdgeLength);

        for (int cx = minChunk.X; cx <= maxChunk.X; cx++)
        {
            for (int cy = minChunk.Y; cy <= maxChunk.Y; cy++)
            {
                for (int cz = minChunk.Z; cz <= maxChunk.Z; cz++)
                {
                    var origin = new Vector3I(
                        cx * ChunkEdgeLength,
                        cy * ChunkEdgeLength,
                        cz * ChunkEdgeLength);

                    if (_chunks.TryGetValue(origin, out var chunk) && chunk.Bounds.Intersects(bounds))
                    {
                        yield return chunk;
                    }
                }
            }
        }
    }

    private SurfaceMeshBuilder.SurfaceMeshJob CreateSurfaceMeshJob(VoxelChunk chunk)
    {
        var padding = SurfaceMeshBuilder.ComputeRequiredPadding(MorphRadius, SmoothPasses);
        var bounds = chunk.Bounds;
        return SurfaceMeshBuilder.SurfaceMeshJob.Create(bounds.Min, bounds.Size, padding);
    }

    private List<VoxelChunk> CreateChunks(Vector3I worldSize)
    {
        var chunks = new List<VoxelChunk>();

        for (int x = 0; x < worldSize.X; x += ChunkEdgeLength)
        {
            var chunkSizeX = Math.Min(ChunkEdgeLength, worldSize.X - x);

            for (int y = 0; y < worldSize.Y; y += ChunkEdgeLength)
            {
                var chunkSizeY = Math.Min(ChunkEdgeLength, worldSize.Y - y);

                for (int z = 0; z < worldSize.Z; z += ChunkEdgeLength)
                {
                    var chunkSizeZ = Math.Min(ChunkEdgeLength, worldSize.Z - z);

                    var chunk = new VoxelChunk();
                    chunk.Initialize(
                        new Vector3I(x, y, z),
                        new Vector3I(chunkSizeX, chunkSizeY, chunkSizeZ),
                        this);

                    chunks.Add(chunk);
                }
            }
        }

        return chunks;
    }

    private void EnsureMeshRoot()
    {
        if (_meshRoot != null)
        {
            return;
        }

        const string containerName = "GeneratedMeshes";
        _meshRoot = GetNodeOrNull<Node3D>(containerName);
        if (_meshRoot == null)
        {
            _meshRoot = new Node3D { Name = containerName };
            AddChild(_meshRoot);
            if (Engine.IsEditorHint())
            {
                _meshRoot.Owner = GetOwner();
            }
        }
    }

    private void ClearMeshRoot()
    {
        if (_meshRoot == null)
        {
            return;
        }

        var children = _meshRoot.GetChildren();
        foreach (var child in children)
        {
            if (child is Node node)
            {
                node.QueueFree();
            }
        }
    }

    private static Vector3 ToVector3(Vector3I value) => new(value.X, value.Y, value.Z);

    private static ArrayMesh CreateArrayMesh(SurfaceMeshBuilder.SurfaceMeshBuffers buffers)
    {
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);

        arrays[(int)Mesh.ArrayType.Vertex] = buffers.Vertices.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = buffers.Normals.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = buffers.Indices.ToArray();

        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    private void RebuildMaterialMap()
    {
        _substanceMaterialMap.Clear();

        if (SubstanceMaterials == null)
        {
            return;
        }

        foreach (var binding in SubstanceMaterials)
        {
            if (binding?.Substance == null)
            {
                continue;
            }

            _substanceMaterialMap[binding.Substance] = binding.Material;
        }
    }

    internal Material? ResolveMaterial(Voxel voxel)
    {
        if (voxel == null)
        {
            return null;
        }

        // Extract substance from ShapedVoxel if applicable
        Substance? substance = null;
        if (voxel is ShapedVoxel shapedVoxel)
        {
            substance = shapedVoxel.Constituent;
        }

        if (substance != null)
        {
            if (_substanceMaterialMap.TryGetValue(substance, out var material) && material != null)
            {
                return material;
            }

            if (substance.Visual is MeshSubstanceVisual meshVisual)
            {
                return meshVisual.Material;
            }
        }

        return null;
    }

    private Material? ResolveMaterial(Substance substance)
    {
        if (substance == null)
        {
            return null;
        }

        if (_substanceMaterialMap.TryGetValue(substance, out var material) && material != null)
        {
            return material;
        }

        if (substance.Visual is MeshSubstanceVisual meshVisual)
        {
            return meshVisual.Material;
        }

        return null;
    }

    private static Substance RequireSubstance(Substance? substance, string role)
    {
        if (substance == null)
        {
            throw new InvalidOperationException($"Required {role} substance is not assigned.");
        }

        return substance;
    }

    private bool TryGetConfiguredSubstances(out Substance air, out Substance surface, out Substance underground)
    {
        try
        {
            air = AirSubstance;
            surface = SurfaceSubstance;
            underground = UndergroundSubstance;
            return true;
        }
        catch (Exception ex)
        {
            GD.PushError(ex.Message);
            air = surface = underground = null!;
            return false;
        }
    }

    private sealed class ChunkBuildResult
    {
        public ChunkBuildResult(
            int generationId,
            VoxelChunk chunk,
            SurfaceMeshBuilder.SurfaceMeshJob job,
            IReadOnlyList<SurfaceMeshBuilder.SurfaceMeshResult> meshes)
        {
            GenerationId = generationId;
            Chunk = chunk;
            Job = job;
            Meshes = meshes;
        }

        public int GenerationId { get; }
        public VoxelChunk Chunk { get; }
        public SurfaceMeshBuilder.SurfaceMeshJob Job { get; }
        public IReadOnlyList<SurfaceMeshBuilder.SurfaceMeshResult> Meshes { get; }
    }
}
