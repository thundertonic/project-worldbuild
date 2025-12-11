using Godot;
using System;

#nullable enable

namespace Thundertonic.Worldbuilder.Core;

/// <summary>
/// Integer axis-aligned bounding box helper that mirrors the Godot <see cref="Aabb"/> API.
/// Stores inclusive minimum and maximum voxel coordinates.
/// </summary>
public readonly struct IntAabb : IEquatable<IntAabb>
{
    private IntAabb(Vector3I min, Vector3I max, bool isEmpty)
    {
        Min = min;
        Max = max;
        IsEmpty = isEmpty;
    }

    private IntAabb(Vector3I min, Vector3I max)
    {
        Min = min;
        Max = max;
        IsEmpty = false;
    }

    public static IntAabb Empty { get; } = new IntAabb(Vector3I.Zero, new Vector3I(-1, -1, -1), true);

    public Vector3I Min { get; }
    public Vector3I Max { get; }
    public bool IsEmpty { get; }

    public Vector3I Position => Min;

    public Vector3I Size => IsEmpty
        ? Vector3I.Zero
        : new Vector3I(Max.X - Min.X + 1, Max.Y - Min.Y + 1, Max.Z - Min.Z + 1);

    public Vector3I End => IsEmpty ? Min : new Vector3I(Max.X + 1, Max.Y + 1, Max.Z + 1);

    public Vector3 GetCenter() => IsEmpty
        ? Vector3.Zero
        : new Vector3((Min.X + Max.X) * 0.5f, (Min.Y + Max.Y) * 0.5f, (Min.Z + Max.Z) * 0.5f);

    public static IntAabb FromMinMax(Vector3I min, Vector3I max)
    {
        if (max.X < min.X || max.Y < min.Y || max.Z < min.Z)
        {
            return Empty;
        }

        return new IntAabb(min, max);
    }

    public static IntAabb FromPositionSize(Vector3I position, Vector3I size)
    {
        if (size.X <= 0 || size.Y <= 0 || size.Z <= 0)
        {
            return Empty;
        }

        var max = new Vector3I(position.X + size.X - 1, position.Y + size.Y - 1, position.Z + size.Z - 1);
        return new IntAabb(position, max);
    }

    public static IntAabb FromFloatExtents(Vector3 min, Vector3 max)
    {
        var intMin = new Vector3I(
            Mathf.FloorToInt(min.X),
            Mathf.FloorToInt(min.Y),
            Mathf.FloorToInt(min.Z));

        var intMax = new Vector3I(
            Mathf.CeilToInt(max.X),
            Mathf.CeilToInt(max.Y),
            Mathf.CeilToInt(max.Z));

        return FromMinMax(intMin, intMax);
    }

    public static IntAabb FromCenterRadius(Vector3 center, float radius)
    {
        var clampedRadius = Mathf.Max(0.0f, radius);
        var offset = new Vector3(clampedRadius, clampedRadius, clampedRadius);
        return FromFloatExtents(center - offset, center + offset);
    }

    public bool HasPoint(Vector3I point)
    {
        if (IsEmpty)
        {
            return false;
        }

        return point.X >= Min.X && point.X <= Max.X &&
               point.Y >= Min.Y && point.Y <= Max.Y &&
               point.Z >= Min.Z && point.Z <= Max.Z;
    }

    public Vector3I ClampPoint(Vector3I point)
    {
        if (IsEmpty)
        {
            return point;
        }

        return new Vector3I(
            Math.Clamp(point.X, Min.X, Max.X),
            Math.Clamp(point.Y, Min.Y, Max.Y),
            Math.Clamp(point.Z, Min.Z, Max.Z));
    }

    public IntAabb Grow(int amount)
    {
        if (IsEmpty || amount == 0)
        {
            return this;
        }

        var delta = new Vector3I(amount, amount, amount);
        var grown = new Vector3I(Min.X - delta.X, Min.Y - delta.Y, Min.Z - delta.Z);
        var grownMax = new Vector3I(Max.X + delta.X, Max.Y + delta.Y, Max.Z + delta.Z);
        return FromMinMax(grown, grownMax);
    }

    public IntAabb Intersection(IntAabb other)
    {
        if (IsEmpty || other.IsEmpty)
        {
            return Empty;
        }

        var min = new Vector3I(
            Math.Max(Min.X, other.Min.X),
            Math.Max(Min.Y, other.Min.Y),
            Math.Max(Min.Z, other.Min.Z));

        var max = new Vector3I(
            Math.Min(Max.X, other.Max.X),
            Math.Min(Max.Y, other.Max.Y),
            Math.Min(Max.Z, other.Max.Z));

        return FromMinMax(min, max);
    }

    public bool Intersects(IntAabb other)
    {
        if (IsEmpty || other.IsEmpty)
        {
            return false;
        }

        return Max.X >= other.Min.X && Min.X <= other.Max.X &&
               Max.Y >= other.Min.Y && Min.Y <= other.Max.Y &&
               Max.Z >= other.Min.Z && Min.Z <= other.Max.Z;
    }

    public IntAabb Merge(IntAabb other)
    {
        if (IsEmpty)
        {
            return other;
        }

        if (other.IsEmpty)
        {
            return this;
        }

        var min = new Vector3I(
            Math.Min(Min.X, other.Min.X),
            Math.Min(Min.Y, other.Min.Y),
            Math.Min(Min.Z, other.Min.Z));

        var max = new Vector3I(
            Math.Max(Max.X, other.Max.X),
            Math.Max(Max.Y, other.Max.Y),
            Math.Max(Max.Z, other.Max.Z));

        return new IntAabb(min, max);
    }

    public IntAabb Translate(Vector3I offset)
    {
        if (IsEmpty)
        {
            return this;
        }

        return new IntAabb(Min + offset, Max + offset);
    }

    public override string ToString()
    {
        return IsEmpty ? "IntAabb(Empty)" : $"IntAabb(Min={Min}, Max={Max})";
    }

    public bool Equals(IntAabb other)
    {
        if (IsEmpty && other.IsEmpty)
        {
            return true;
        }

        return Min == other.Min && Max == other.Max && IsEmpty == other.IsEmpty;
    }

    public override bool Equals(object? obj)
    {
        return obj is IntAabb other && Equals(other);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(Min, Max, IsEmpty);
    }
}
