using System;
using System.Collections.Generic;
using System.IO;
using Godot;

#nullable enable

namespace Thundertonic.Worldbuilder.Core;

/// <summary>
/// Discovers substance resources from the content folder at runtime.
/// </summary>
public static partial class SubstanceRegistry
{
    private const string SubstanceFolder = "res://substances";

    private static readonly Dictionary<string, Substance> _byId = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Substance> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private static IReadOnlyList<Substance> _cachedSubstances = Array.Empty<Substance>();
    private static readonly object _sync = new();

    private static bool _initialized;
    private static FileSystemWatcher? _watcher;
    private static SubstanceRegistryReloader? _reloadNode;
    private static DateTime _lastReloadRequest = DateTime.MinValue;
    private const double HotReloadCooldownSeconds = 0.25;

    /// <summary>
    /// Raised whenever the registry reloads substances from disk.
    /// </summary>
    public static event Action? Changed;

    /// <summary>
    /// Ensures substances are loaded from disk. No-op while running in the editor.
    /// </summary>
    /// <param name="tree">SceneTree used for hot-reload dispatch. Optional if hot reload is disabled.</param>
    /// <param name="enableHotReload">When true, file changes under res://substances trigger a reload.</param>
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
    /// Returns all discovered substances.
    /// </summary>
    public static IReadOnlyList<Substance> GetAll()
    {
        lock (_sync)
        {
            return _cachedSubstances;
        }
    }

    public static bool TryGetById(string id, out Substance? substance)
    {
        lock (_sync)
        {
            return _byId.TryGetValue(id, out substance);
        }
    }

    public static Substance GetRequired(string id)
    {
        if (!TryGetById(id, out var substance) || substance == null)
        {
            throw new InvalidOperationException($"Substance '{id}' has not been registered.");
        }

        return substance;
    }

    private static void LoadFromDisk()
    {
        _byId.Clear();
        _byPath.Clear();

        var discovered = new List<Substance>();
        foreach (var path in EnumerateSubstanceFiles(SubstanceFolder))
        {
            var resource = ResourceLoader.Load<Substance>(path);
            if (resource == null)
            {
                GD.PushWarning($"Failed to load substance resource at '{path}'.");
                continue;
            }

            var id = resource.SubstanceId;
            try
            {
                resource.SubstanceId = id; // trigger validation to normalize formatting
                id = resource.SubstanceId;
            }
            catch (Exception ex)
            {
                GD.PushError($"Substance at '{path}' has invalid SubstanceId: {ex.Message}");
                continue;
            }

            if (string.IsNullOrWhiteSpace(id) || string.Equals(id, Substance.DefaultSubstanceId, StringComparison.OrdinalIgnoreCase))
            {
                GD.PushError($"Substance at '{path}' must set a unique SubstanceId.");
                continue;
            }

            if (resource.Visual == null)
            {
                GD.PushWarning($"Substance '{resource.SubstanceId}' is missing a visual resource.");
            }

            if (_byId.TryGetValue(resource.SubstanceId, out var existing))
            {
                GD.PushError($"Duplicate substance id '{resource.SubstanceId}' between '{existing.ResourcePath}' and '{path}'. Skipping duplicate.");
                continue;
            }

            _byId[resource.SubstanceId] = resource;
            if (!string.IsNullOrEmpty(resource.ResourcePath))
            {
                _byPath[resource.ResourcePath] = resource;
            }

            discovered.Add(resource);
        }

        _cachedSubstances = discovered.AsReadOnly();
    }

    private static IEnumerable<string> EnumerateSubstanceFiles(string root)
    {
        var dir = DirAccess.Open(root);
        if (dir == null)
        {
            GD.PushWarning($"Substance folder '{root}' not found.");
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
                    foreach (var nested in EnumerateSubstanceFiles(entryPath))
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

        var absolutePath = ProjectSettings.GlobalizePath(SubstanceFolder);
        if (!Directory.Exists(absolutePath))
        {
            GD.PushWarning($"Cannot enable substance hot reload because '{absolutePath}' does not exist.");
            return;
        }

        _reloadNode ??= new SubstanceRegistryReloader();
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

    private static void OnFileChanged(FileSystemEventArgs args)
    {
        if (!IsSupportedResource(args.Name ?? string.Empty))
        {
            return;
        }

        ScheduleReload();
    }

    private static bool IsSupportedResource(string fileName)
    {
        return fileName.EndsWith(".tres", StringComparison.OrdinalIgnoreCase) ||
               fileName.EndsWith(".res", StringComparison.OrdinalIgnoreCase);
    }

    private static void ScheduleReload()
    {
        if ((DateTime.UtcNow - _lastReloadRequest).TotalSeconds < HotReloadCooldownSeconds)
        {
            return;
        }

        _lastReloadRequest = DateTime.UtcNow;
        _reloadNode?.RequestReload();
    }

        private sealed partial class SubstanceRegistryReloader : Node
    {
        public void RequestReload()
        {
                CallDeferred(MethodNames.PerformReload);
        }

        private void PerformReload()
        {
            SubstanceRegistry.Reload();
        }

            private static class MethodNames
        {
            public const string PerformReload = nameof(SubstanceRegistryReloader.PerformReload);
        }
    }
}
