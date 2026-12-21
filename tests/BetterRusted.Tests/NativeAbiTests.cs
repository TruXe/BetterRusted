using System.Runtime.InteropServices;
using BetterRusted.Native;
using NUnit.Framework;

namespace BetterRusted.Tests;

/// <summary>Managed mirrors must match the C header layout measured with GCC and Clang on x86-64.</summary>
public class NativeAbiTests
{
    [Test]
    public void StructSizesMatchTheHeader()
    {
        Assume.That(IntPtr.Size, Is.EqualTo(8), "layout is specified for 64-bit hosts");
        Assert.That(Marshal.SizeOf<Interop.BrHookArgs>(), Is.EqualTo(104));
        Assert.That(Marshal.SizeOf<Interop.BrHostApi>(), Is.EqualTo(104));
        Assert.That(Marshal.SizeOf<Interop.BrPluginMeta>(), Is.EqualTo(40));
        Assert.That(Marshal.SizeOf<Interop.BrString>(), Is.EqualTo(16));
    }

    [Test]
    public void FieldOffsetsMatchTheHeader()
    {
        Assume.That(IntPtr.Size, Is.EqualTo(8));
        Assert.That(Marshal.OffsetOf<Interop.BrHookArgs>("Text").ToInt32(), Is.EqualTo(32));
        Assert.That(Marshal.OffsetOf<Interop.BrHookArgs>("EntityPrefab").ToInt32(), Is.EqualTo(72));
        Assert.That(Marshal.OffsetOf<Interop.BrHookArgs>("X").ToInt32(), Is.EqualTo(88));
        Assert.That(Marshal.OffsetOf<Interop.BrHostApi>("FreeBuffer").ToInt32(), Is.EqualTo(96));
    }
}
