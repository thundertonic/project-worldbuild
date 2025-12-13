using System;
using Godot;

#nullable enable

namespace Thundertonic.Worldbuilder.Core;

/// <summary>
/// Base resource describing a voxel type that can be placed in the world.
/// Voxels may be parameterless (like LongGrass) or parameterized (like SmoothVoxel with a Substance).
/// </summary>
[GlobalClass]
public partial class Voxel : Resource
{
    internal const string DefaultVoxelId = "default:voxel";
    private string _voxelId = DefaultVoxelId;

    /// <summary>
    /// Persistence-friendly identifier formatted as "namespace:name".
    /// </summary>
    [Export]
    public string VoxelId
    {
        get => _voxelId;
        set => _voxelId = ValidateVoxelId(value);
    }

    /// <summary>
    /// Human-readable label shown in editors or menus.
    /// </summary>
    [Export]
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// Optional localized description for tooltips.
    /// </summary>
    [Export(PropertyHint.MultilineText)]
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// Optional icon displayed in selection UI.
    /// </summary>
    [Export]
    public Texture2D? Icon { get; set; }

    /// <summary>
    /// Returns the namespace component of <see cref="VoxelId"/>.
    /// </summary>
    public string Namespace => SplitId(VoxelId).Namespace;

    /// <summary>
    /// Returns the name component of <see cref="VoxelId"/>.
    /// </summary>
    public string Name => SplitId(VoxelId).Name;

    private static (string Namespace, string Name) SplitId(string id)
    {
        var index = id.IndexOf(':');
        if (index <= 0 || index >= id.Length - 1)
        {
            throw new ArgumentException("VoxelId must be in namespace:name format.", nameof(id));
        }

        return (id[..index], id[(index + 1)..]);
    }

    private static string ValidateVoxelId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("VoxelId cannot be empty.");
        }

        var trimmed = value.Trim();
        var parts = trimmed.Split(':');
        if (parts.Length != 2)
        {
            throw new ArgumentException("VoxelId must contain exactly one ':' separating namespace and name.");
        }

        var ns = parts[0];
        var name = parts[1];

        if (string.IsNullOrWhiteSpace(ns) || ns.Contains(' ') || ns.Contains(':'))
        {
            throw new ArgumentException("Voxel namespace cannot be empty or contain spaces/colons.");
        }

        foreach (var ch in ns)
        {
            if (char.IsUpper(ch))
            {
                throw new ArgumentException("Voxel namespace cannot contain uppercase characters.");
            }
        }

        if (string.IsNullOrWhiteSpace(name) || name.Contains(':') || name.Contains(' '))
        {
            throw new ArgumentException("Voxel name cannot be empty or contain spaces/colons.");
        }

        return $"{ns}:{name}";
    }

    /// <summary>
    /// Arbitrarily and deterministically compares two voxels.
    /// This ensures deterministic ordering for stable material assignment across chunks.
    /// </summary>
    public static int ArbitraryLessThan(Voxel a, Voxel b)
    {
        return string.CompareOrdinal(a.VoxelId, b.VoxelId);
    }
}
