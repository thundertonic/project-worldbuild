using System;
using System.Collections.Generic;
using System.IO;
using Godot;

#nullable enable

namespace Thundertonic.Worldbuilder.Core;

/// <summary>
/// Discovers voxel resources from the content folder at runtime.
/// </summary>
public static partial class VoxelRegistry
{
    private const string VoxelFolder = "res://voxels";

    private static readonly Dictionary<string, Voxel> _byId = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Voxel> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private static IReadOnlyList<Voxel> _cachedVoxels = Array.Empty<Voxel>();
    private static readonly object _sync = new();

    private static bool _initialized;
    private static FileSystemWatcher? _watcher;
    private static VoxelRegistryReloader? _reloadNode;
    private static DateTime _lastReloadRequest = DateTime.MinValue;
    private const double HotReloadCooldownSeconds = 0.25;

    /// <summary>
    /// Raised whenever the registry reloads voxels from disk.
    /// </summary>
    public static event Action? Changed;

    /// <summary>
    /// Ensures voxels are loaded from disk. No-op while running in the editor.
    /// </summary>
    /// <param name="tree">SceneTree used for hot-reload dispatch. Optional if hot reload is disabled.</param>
    /// <param name="enableHotReload">When true, file changes under res://voxels trigger a reload.</param>
    public static void EnsureInitialized(SceneTree? tree, bool enableHotReload = true)
    {
        if (Engine.IsEditorHint())
        {
            return;
        }

        lock (_sync)
        {
            if (_initialized)
            {
                return;
            }

            LoadFromDisk();

            if (enableHotReload)
            {
                TryEnableHotReload(tree);
            }

            _initialized = true;
        }
    }

    /// <summary>
    /// Forces a reload from disk.
    /// </summary>
    public static void Reload()
    {
        if (Engine.IsEditorHint())
        {
            return;
        }

        lock (_sync)
        {
            LoadFromDisk();
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Returns all discovered voxels.
    /// </summary>
    public static IReadOnlyList<Voxel> GetAll()
    {
        lock (_sync)
        {
            return _cachedVoxels;
        }
    }

    public static bool TryGetById(string id, out Voxel? voxel)
    {
        lock (_sync)
        {
            return _byId.TryGetValue(id, out voxel);
        }
    }

    public static Voxel GetRequired(string id)
    {
        if (!TryGetById(id, out var voxel) || voxel == null)
        {
            throw new InvalidOperationException($"Voxel '{id}' has not been registered.");
        }

        return voxel;
    }

    private static void LoadFromDisk()
    {
        _byId.Clear();
        _byPath.Clear();

        var discovered = new List<Voxel>();
        foreach (var path in EnumerateVoxelFiles(VoxelFolder))
        {
            var resource = ResourceLoader.Load<Voxel>(path);
            if (resource == null)
            {
                GD.PushWarning($"Failed to load voxel resource at '{path}'.");
                continue;
            }

            var id = resource.VoxelId;
            try
            {
                resource.VoxelId = id; // trigger validation to normalize formatting
                id = resource.VoxelId;
            }
            catch (Exception ex)
            {
                GD.PushError($"Voxel at '{path}' has invalid VoxelId: {ex.Message}");
                continue;
            }

            if (string.IsNullOrWhiteSpace(id) || string.Equals(id, Voxel.DefaultVoxelId, StringComparison.OrdinalIgnoreCase))
            {
                GD.PushError($"Voxel at '{path}' must set a unique VoxelId.");
                continue;
            }

            if (resource is ShapedVoxel shaped && shaped.Constituent == null)
            {
                GD.PushWarning($"ShapedVoxel '{resource.VoxelId}' is missing a Constituent substance.");
            }

            if (_byId.TryGetValue(resource.VoxelId, out var existing))
            {
                GD.PushError($"Duplicate voxel id '{resource.VoxelId}' between '{existing.ResourcePath}' and '{path}'. Skipping duplicate.");
                continue;
            }

            _byId[resource.VoxelId] = resource;
            if (!string.IsNullOrEmpty(resource.ResourcePath))
            {
                _byPath[resource.ResourcePath] = resource;
            }

            discovered.Add(resource);
        }

        _cachedVoxels = discovered.AsReadOnly();
    }

    private static IEnumerable<string> EnumerateVoxelFiles(string root)
    {
        var dir = DirAccess.Open(root);
        if (dir == null)
        {
            GD.PushWarning($"Voxel folder '{root}' not found.");
            yield break;
        }

        try
        {
            dir.ListDirBegin();
            while (true)
            {
                var entry = dir.GetNext();
                if (string.IsNullOrEmpty(entry))
                {
                    break;
                }

                if (entry == "." || entry == "..")
                {
                    continue;
                }

                var entryPath = root + "/" + entry;
                if (dir.CurrentIsDir())
                {
                    foreach (var nested in EnumerateVoxelFiles(entryPath))
                    {
                        yield return nested;
                    }

                    continue;
                }

                if (IsSupportedResource(entry))
                {
                    yield return entryPath;
                }
            }
        }
        finally
        {
            dir.ListDirEnd();
            dir.Dispose();
        }
    }

    private static void TryEnableHotReload(SceneTree? tree)
    {
        if (tree == null)
        {
            GD.PushWarning("Hot reload requested but no SceneTree was provided. Skipping file watcher setup.");
            return;
        }

        var absolutePath = ProjectSettings.GlobalizePath(VoxelFolder);
        if (!Directory.Exists(absolutePath))
        {
            GD.PushWarning($"Cannot enable voxel hot reload because '{absolutePath}' does not exist.");
            return;
        }

        _reloadNode ??= new VoxelRegistryReloader();
        if (_reloadNode.GetParent() == null)
        {
            tree.Root.AddChild(_reloadNode);
        }

        if (_watcher != null)
        {
            return;
        }

        _watcher = new FileSystemWatcher(absolutePath)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
            Filter = "*.*",
            EnableRaisingEvents = true
        };

        _watcher.Changed += (_, e) => OnFileChanged(e);
        _watcher.Created += (_, e) => OnFileChanged(e);
        _watcher.Deleted += (_, e) => OnFileChanged(e);
        _watcher.Renamed += (_, e) => OnFileChanged(e);
    }

    private static void OnFileChanged(FileSystemEventArgs e)
    {
        if (!IsSupportedResource(e.Name ?? string.Empty))
        {
            return;
        }

        var now = DateTime.UtcNow;
        if ((now - _lastReloadRequest).TotalSeconds < HotReloadCooldownSeconds)
        {
            return;
        }

        _lastReloadRequest = now;
        _reloadNode?.RequestReload();
    }

    private static bool IsSupportedResource(string fileName)
    {
        return fileName.EndsWith(".tres", StringComparison.OrdinalIgnoreCase) ||
               fileName.EndsWith(".res", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Internal helper node to dispatch file-changed events to the main thread.
/// </summary>
internal partial class VoxelRegistryReloader : Node
{
    private bool _reloadPending;

    public void RequestReload()
    {
        _reloadPending = true;
    }

    public override void _Process(double delta)
    {
        if (_reloadPending)
        {
            _reloadPending = false;
            VoxelRegistry.Reload();
        }
    }
}
