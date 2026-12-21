using System.Runtime.InteropServices;

namespace Edgemont.Planning.Native;

/// <summary>
/// Owns a 64-byte-aligned unmanaged scratch memory buffer allocated via <see cref="NativeMemory.AlignedAlloc"/>.
/// Used to satisfy zero-allocation native C++23 kernels that require SIMD/cache-line alignment
/// (which managed GC arrays do not guarantee).
/// </summary>
public sealed unsafe class AlignedScratchBuffer : IDisposable
{
    private const nuint AlignmentBytes = 64;
    private byte* _ptr;
    private nuint _byteLength;

    /// <summary>
    /// Allocates a 64-byte-aligned native buffer of at least <paramref name="byteLength"/> bytes.
    /// </summary>
    /// <param name="byteLength">Number of bytes to allocate (must be strictly positive).</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="byteLength"/> is zero.</exception>
    public AlignedScratchBuffer(nuint byteLength)
    {
        if (byteLength == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(byteLength), "Scratch buffer length must be positive.");
        }

        _ptr = (byte*)NativeMemory.AlignedAlloc(byteLength, AlignmentBytes);
        _byteLength = byteLength;
    }

    /// <summary>
    /// Gets the raw 64-byte-aligned address for passing to native C ABI entry points.
    /// </summary>
    /// <exception cref="ObjectDisposedException">Thrown if the buffer has already been disposed.</exception>
    public byte* Data
    {
        get
        {
            ObjectDisposedException.ThrowIf(_ptr is null, this);
            return _ptr;
        }
    }

    /// <summary>
    /// Gets the allocated byte length of the buffer.
    /// </summary>
    public nuint ByteLength => _byteLength;

    /// <summary>
    /// Frees the underlying aligned unmanaged memory idempotently.
    /// </summary>
    public void Dispose()
    {
        if (_ptr is not null)
        {
            NativeMemory.AlignedFree(_ptr);
            _ptr = null;
            _byteLength = 0;
        }
    }
}
