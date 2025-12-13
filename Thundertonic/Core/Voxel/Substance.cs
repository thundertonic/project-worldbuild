using System;
using Godot;
using Godot.Collections;

#nullable enable

namespace Thundertonic.Worldbuilder.Core;

/// <summary>
/// Data-driven resource describing a voxel substance.
/// </summary>
[GlobalClass]
public partial class Substance : Resource
{
    internal const string DefaultSubstanceId = "default:substance";
    private string _substanceId = DefaultSubstanceId;

    /// <summary>
    /// Persistence-friendly identifier formatted as "namespace:name".
    /// </summary>
    [Export]
    public string SubstanceId
    {
        get => _substanceId;
        set => _substanceId = ValidateSubstanceId(value);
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
    /// Visual definition controlling how the substance is rendered.
    /// </summary>
    [Export(PropertyHint.ResourceType, nameof(SubstanceVisual))]
    public SubstanceVisual? Visual { get; set; }

    /// <summary>
    /// Optional behavior scripts executed during simulation or ticks.
    /// </summary>
    [Export(PropertyHint.ResourceType, nameof(SubstanceBehavior))]
    public Array<SubstanceBehavior> Behaviors { get; set; } = new();

    /// <summary>
    /// Returns the namespace component of <see cref="SubstanceId"/>.
    /// </summary>
    public string Namespace => SplitId(SubstanceId).Namespace;

    /// <summary>
    /// Returns the name component of <see cref="SubstanceId"/>.
    /// </summary>
    public string Name => SplitId(SubstanceId).Name;

    private static (string Namespace, string Name) SplitId(string id)
    {
        var index = id.IndexOf(':');
        if (index <= 0 || index >= id.Length - 1)
        {
            throw new ArgumentException("SubstanceId must be in namespace:name format.", nameof(id));
        }

        return (id[..index], id[(index + 1)..]);
    }

    private static string ValidateSubstanceId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("SubstanceId cannot be empty.");
        }

        var trimmed = value.Trim();
        var parts = trimmed.Split(':');
        if (parts.Length != 2)
        {
            throw new ArgumentException("SubstanceId must contain exactly one ':' separating namespace and name.");
        }

        var ns = parts[0];
        var name = parts[1];

        if (string.IsNullOrWhiteSpace(ns) || ns.Contains(' ') || ns.Contains(':'))
        {
            throw new ArgumentException("Substance namespace cannot be empty or contain spaces/colons.");
        }

        foreach (var ch in ns)
        {
            if (char.IsUpper(ch))
            {
                throw new ArgumentException("Substance namespace cannot contain uppercase characters.");
            }
        }

        if (string.IsNullOrWhiteSpace(name) || name.Contains(':') || name.Contains(' '))
        {
            throw new ArgumentException("Substance name cannot be empty or contain spaces/colons.");
        }

        return $"{ns}:{name}";
    }

    /// <summary>
    /// Arbitrarily and deterministically compares two substances.
    /// This ensures deterministic ordering for stable material assignment across chunks,
    /// preventing Z-fighting when multiple materials could apply to the same polygon.
    /// </summary>
    /// <param name="a">First substance to compare.</param>
    /// <param name="b">Second substance to compare.</param>
    /// <returns>
    /// Negative if a precedes b, zero if equal, positive if a follows b.
    /// </returns>
    public static int ArbitraryLessThan(Substance a, Substance b)
    {
        return string.CompareOrdinal(a.SubstanceId, b.SubstanceId);
    }
}
