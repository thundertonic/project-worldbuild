using System;
using System.Collections.Generic;
using Godot;

namespace Thundertonic.Worldbuilder.Core;

public sealed class VoxelVolume
{
    private readonly IVoxelStorage _storage;

    public VoxelVolume(Vector3I size)
    {
        if (size.X <= 0 || size.Y <= 0 || size.Z <= 0)
        {
            throw new ArgumentException("Volume dimensions must be positive.");
        }

        Size = size;
        var capacity = (long)size.X * size.Y * size.Z;
        Encoding = DetermineEncoding(capacity);
        MaxValue = Encoding switch
        {
            VoxelEncoding.Byte => byte.MaxValue,
            VoxelEncoding.UShort => ushort.MaxValue,
            VoxelEncoding.UInt => uint.MaxValue,
            _ => throw new ArgumentOutOfRangeException(nameof(Encoding))
        };

        _storage = Encoding switch
        {
            VoxelEncoding.Byte => new ByteVoxelStorage(size),
            VoxelEncoding.UShort => new UShortVoxelStorage(size),
            VoxelEncoding.UInt => new UIntVoxelStorage(size),
            _ => throw new ArgumentOutOfRangeException(nameof(Encoding))
        };
    }

    public Vector3I Size { get; }
    public VoxelEncoding Encoding { get; }
    public uint MaxValue { get; }

    public uint this[int x, int y, int z]
    {
        get => _storage.Get(x, y, z);
        set => _storage.Set(x, y, z, value);
    }

    public IEnumerable<uint> UniqueValues()
    {
        var seen = new HashSet<uint>();
        for (int x = 0; x < Size.X; x++)
        {
            for (int y = 0; y < Size.Y; y++)
            {
                for (int z = 0; z < Size.Z; z++)
                {
                    var value = this[x, y, z];
                    if (seen.Add(value))
                    {
                        yield return value;
                    }
                }
            }
        }
    }

    private static VoxelEncoding DetermineEncoding(long capacity)
    {
        if (capacity <= byte.MaxValue)
        {
            return VoxelEncoding.Byte;
        }

        if (capacity <= ushort.MaxValue)
        {
            return VoxelEncoding.UShort;
        }

        if (capacity <= uint.MaxValue)
        {
            return VoxelEncoding.UInt;
        }

        throw new ArgumentOutOfRangeException(nameof(capacity), "Voxel volume exceeds supported encoding capacity.");
    }

    private interface IVoxelStorage
    {
        uint Get(int x, int y, int z);
        void Set(int x, int y, int z, uint value);
    }

    private sealed class ByteVoxelStorage : IVoxelStorage
    {
        private readonly byte[,,] _data;

        public ByteVoxelStorage(Vector3I size)
        {
            _data = new byte[size.X, size.Y, size.Z];
        }

        public uint Get(int x, int y, int z) => _data[x, y, z];

        public void Set(int x, int y, int z, uint value)
        {
            if (value > byte.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "Value exceeds byte capacity.");
            }

            _data[x, y, z] = (byte)value;
        }
    }

    private sealed class UShortVoxelStorage : IVoxelStorage
    {
        private readonly ushort[,,] _data;

        public UShortVoxelStorage(Vector3I size)
        {
            _data = new ushort[size.X, size.Y, size.Z];
        }

        public uint Get(int x, int y, int z) => _data[x, y, z];

        public void Set(int x, int y, int z, uint value)
        {
            if (value > ushort.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "Value exceeds ushort capacity.");
            }

            _data[x, y, z] = (ushort)value;
        }
    }

    private sealed class UIntVoxelStorage : IVoxelStorage
    {
        private readonly uint[,,] _data;

        public UIntVoxelStorage(Vector3I size)
        {
            _data = new uint[size.X, size.Y, size.Z];
        }

        public uint Get(int x, int y, int z) => _data[x, y, z];

        public void Set(int x, int y, int z, uint value)
        {
            _data[x, y, z] = value;
        }
    }
}

public enum VoxelEncoding
{
    Byte,
    UShort,
    UInt
}
