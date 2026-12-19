using System.Runtime.InteropServices;

namespace LetsClip.Services.Capture;

public sealed unsafe class SegmentBuffer : SafeHandle
{
    internal SegmentBuffer(byte* memory, int length)
        : base(0, ownsHandle: true)
    {
        SetHandle((nint)memory);
        Length = length;
    }

    public int Length { get; }

    public override bool IsInvalid => handle == 0;

    public static SegmentBuffer Of(ReadOnlySpan<byte> bytes)
    {
        var memory = (byte*)NativeMemory.Alloc((nuint)Math.Max(bytes.Length, 1));
        bytes.CopyTo(new Span<byte>(memory, bytes.Length));
        return new SegmentBuffer(memory, bytes.Length);
    }

    public ReadOnlySpan<byte> Read(int offset, int count)
    {
        return new ReadOnlySpan<byte>((byte*)handle + offset, count);
    }

    protected override bool ReleaseHandle()
    {
        NativeMemory.Free((void*)handle);
        return true;
    }
}

public sealed unsafe class SegmentBuilder(int capacity) : IDisposable
{
    private byte* _memory = (byte*)NativeMemory.Alloc((nuint)Math.Max(capacity, 1));
    private int _capacity = Math.Max(capacity, 1);

    public int Length { get; private set; }

    public void Append(ReadOnlySpan<byte> bytes)
    {
        if (Length + bytes.Length > _capacity)
        {
            _capacity = Math.Max(_capacity * 2, Length + bytes.Length);
            _memory = (byte*)NativeMemory.Realloc(_memory, (nuint)_capacity);
        }

        bytes.CopyTo(new Span<byte>(_memory + Length, bytes.Length));
        Length += bytes.Length;
    }

    public SegmentBuffer? Finish()
    {
        if (Length == 0)
        {
            return null;
        }

        var memory = (byte*)NativeMemory.Realloc(_memory, (nuint)Length);
        _memory = null;
        return new SegmentBuffer(memory, Length);
    }

    public void Dispose()
    {
        NativeMemory.Free(_memory);
        _memory = null;
        GC.SuppressFinalize(this);
    }
}
