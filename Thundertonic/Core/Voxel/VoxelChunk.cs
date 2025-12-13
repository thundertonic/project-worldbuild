using System;
using System.Collections.Generic;
using Godot;

#nullable enable

namespace Thundertonic.Worldbuilder.Core;

public partial class VoxelChunk : Node3D
{
    public enum ChunkState
    {
        Unloaded,
        Loaded,
        Rendered,
        Physical
    }

    private readonly object _stateLock = new();
    private VoxelVolume? _volume;
    private StaticBody3D? _physicsBody;
    private List<ArrayMesh>? _meshes;
    private VoxelContainer? _container;
    private bool _initialized;
    private Dictionary<Voxel, uint>? _voxelToIndex;
    private List<Voxel?>? _indexToVoxel;

    public Vector3I Origin { get; private set; }
    public Vector3I Size { get; private set; }
    public IntAabb Bounds => IntAabb.FromPositionSize(Origin, Size);
    public ChunkState State { get; private set; } = ChunkState.Unloaded;

    public void Initialize(Vector3I origin, Vector3I size, VoxelContainer container)
    {
        if (_initialized)
        {
            throw new InvalidOperationException("VoxelChunk is already initialized.");
        }

        Origin = origin;
        Size = size;
        _container = container;
        State = ChunkState.Unloaded;
        _initialized = true;
        Name = $"Chunk_{origin.X}_{origin.Y}_{origin.Z}";
    }

    public VoxelContainer? GetContainer() => _container;

    public void EnsureLoaded(Func<Vector3I, Voxel> sampler)
    {
        if (!_initialized)
        {
            throw new InvalidOperationException("Chunk must be initialized before loading.");
        }

        if (sampler == null)
        {
            throw new ArgumentNullException(nameof(sampler));
        }

        lock (_stateLock)
        {
            if (State != ChunkState.Unloaded)
            {
                return;
            }

            _volume = new VoxelVolume(Size);
            _voxelToIndex = new Dictionary<Voxel, uint>();
            _indexToVoxel = new();
            var volume = _volume;
            var origin = Origin;

            for (int lx = 0; lx < Size.X; lx++)
            {
                for (int ly = 0; ly < Size.Y; ly++)
                {
                    for (int lz = 0; lz < Size.Z; lz++)
                    {
                        var global = new Vector3I(origin.X + lx, origin.Y + ly, origin.Z + lz);
                        var sampled = sampler(global) ?? _container?.AirVoxel;
                        if (sampled == null)
                        {
                            throw new InvalidOperationException("Sampler returned a null voxel and no fallback is available.");
                        }

                        volume[lx, ly, lz] = MapVoxelLocked(sampled, volume);
                    }
                }
            }

            State = ChunkState.Loaded;
        }
    }

    public Voxel GetVoxel(Vector3I localPosition, Func<Vector3I, Voxel> sampler)
    {
        if (localPosition.X >= 0 && localPosition.X < Size.X &&
            localPosition.Y >= 0 && localPosition.Y < Size.Y &&
            localPosition.Z >= 0 && localPosition.Z < Size.Z)
        {
            lock (_stateLock)
            {
                if (_volume != null && _indexToVoxel != null)
                {
                    var id = _volume[localPosition.X, localPosition.Y, localPosition.Z];
                    return ResolveVoxelLocked(id);
                }
            }
        }

        var global = Origin + localPosition;
        var fallback = sampler(global) ?? _container?.AirVoxel;
        if (fallback == null)
        {
            throw new InvalidOperationException("Sampler returned a null voxel and no fallback voxel is available.");
        }

        return fallback;
    }

    public bool SetVoxel(Vector3I localPosition, Voxel voxel)
    {
        if (localPosition.X < 0 || localPosition.X >= Size.X ||
            localPosition.Y < 0 || localPosition.Y >= Size.Y ||
            localPosition.Z < 0 || localPosition.Z >= Size.Z)
        {
            return false;
        }

        if (voxel == null)
        {
            throw new ArgumentNullException(nameof(voxel));
        }

        lock (_stateLock)
        {
            if (_volume == null)
            {
                return false;
            }

            var encoded = MapVoxelLocked(voxel, _volume);
            var current = _volume[localPosition.X, localPosition.Y, localPosition.Z];
            if (current == encoded)
            {
                return false;
            }

            _volume[localPosition.X, localPosition.Y, localPosition.Z] = encoded;
            return true;
        }
    }

    public void MarkRendered()
    {
        lock (_stateLock)
        {
            if (State == ChunkState.Unloaded)
            {
                throw new InvalidOperationException("Chunk must be loaded before it can be marked as rendered.");
            }

            State = ChunkState.Rendered;
        }
    }

    public void PrepareForMeshUpdate()
    {
        lock (_stateLock)
        {
            ClearPhysicsLocked();
            ClearMeshInstancesLocked();
            _meshes = null;
        }
    }

    public void SetMeshes(List<ArrayMesh>? meshes)
    {
        lock (_stateLock)
        {
            _meshes = meshes;
        }
    }

    public void MakePhysical()
    {
    StaticBody3D? newBody = null;
    List<ArrayMesh>? meshes = null;

        lock (_stateLock)
        {
            if (State != ChunkState.Rendered)
            {
                throw new InvalidOperationException("Chunk must be rendered before it can be made physical.");
            }

            meshes = _meshes != null ? new List<ArrayMesh>(_meshes) : null;
            if (meshes == null || meshes.Count == 0)
            {
                return;
            }

            ClearPhysicsLocked();

            newBody = new StaticBody3D
            {
                Name = "PhysicsBody"
            };

            _physicsBody = newBody;
        }

        if (newBody == null || meshes == null)
        {
            return;
        }

        AddChild(newBody);
        if (Engine.IsEditorHint())
        {
            newBody.Owner = Owner;
        }

        foreach (var mesh in meshes)
        {
            var shape = mesh.CreateTrimeshShape();
            if (shape == null)
            {
                continue;
            }

            var collisionShape = new CollisionShape3D
            {
                Shape = shape
            };

            newBody.AddChild(collisionShape);
            if (Engine.IsEditorHint())
            {
                collisionShape.Owner = Owner;
            }
        }

        lock (_stateLock)
        {
            State = ChunkState.Physical;
        }
    }

    public void DemoteToRendered()
    {
        lock (_stateLock)
        {
            if (State != ChunkState.Physical)
            {
                return;
            }

            ClearPhysicsLocked();
            State = ChunkState.Rendered;
        }
    }

    public void DemoteToLoaded()
    {
        lock (_stateLock)
        {
            if (State == ChunkState.Unloaded)
            {
                return;
            }

            ClearPhysicsLocked();
            ClearMeshInstancesLocked();
            _meshes = null;
            _voxelToIndex = null;
            _indexToVoxel = null;
            State = ChunkState.Loaded;
        }

        var parent = GetParent();
        parent?.RemoveChild(this);
    }

    public void Unload()
    {
        lock (_stateLock)
        {
            if (State == ChunkState.Unloaded)
            {
                return;
            }

            ClearPhysicsLocked();
            ClearMeshInstancesLocked();
            _meshes = null;
            _volume = null;
            _voxelToIndex = null;
            _indexToVoxel = null;
            State = ChunkState.Unloaded;
        }

        var parent = GetParent();
        parent?.RemoveChild(this);
    }

    public static VoxelChunk? FindFromNode(Node? node)
    {
        var current = node;
        while (current != null)
        {
            if (current is VoxelChunk chunk)
            {
                return chunk;
            }

            current = current.GetParent();
        }

        return null;
    }

    private void ClearPhysicsLocked()
    {
        if (_physicsBody == null)
        {
            return;
        }

        var body = _physicsBody;
        _physicsBody = null;
        body.QueueFree();
    }

    private void ClearMeshInstancesLocked()
    {
        var children = GetChildren();
        foreach (var child in children)
        {
            if (child is MeshInstance3D mesh)
            {
                mesh.QueueFree();
            }
        }
    }

    private uint MapVoxelLocked(Voxel voxel, VoxelVolume volume)
    {
        _voxelToIndex ??= new Dictionary<Voxel, uint>();
        _indexToVoxel ??= new();

        if (_voxelToIndex.TryGetValue(voxel, out var existing))
        {
            return existing;
        }

        if (_indexToVoxel.Count > volume.MaxValue)
        {
            throw new InvalidOperationException("Chunk voxel mapping exceeded available encoding range.");
        }

        if (_indexToVoxel.Count >= int.MaxValue)
        {
            throw new InvalidOperationException("Chunk voxel mapping exceeded supported limit.");
        }

        var id = (uint)_indexToVoxel.Count;
        _voxelToIndex[voxel] = id;
        _indexToVoxel.Add(voxel);

        return id;
    }

    private Voxel ResolveVoxelLocked(uint id)
    {
        if (_indexToVoxel == null)
        {
            throw new InvalidOperationException("Chunk has no voxel mapping.");
        }

        if (id >= (uint)_indexToVoxel.Count)
        {
            throw new InvalidOperationException($"Unknown voxel id {id} encountered.");
        }

        var voxel = _indexToVoxel[(int)id];
        if (voxel != null)
        {
            return voxel;
        }

        var fallback = _container?.AirVoxel;
        if (fallback == null)
        {
            throw new InvalidOperationException($"Voxel index {id} is null and no fallback voxel is available.");
        }

        GD.PushWarning($"Voxel at index {id} was null; using fallback '{fallback.VoxelId}'.");
        _indexToVoxel[(int)id] = fallback;
        return fallback;
    }
}
