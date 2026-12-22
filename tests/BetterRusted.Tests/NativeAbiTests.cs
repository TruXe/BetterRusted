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
        Assert.That(Marshal.SizeOf<Interop.BrHookArgs>(), Is.EqualTo(144));
        Assert.That(Marshal.SizeOf<Interop.BrHostApi>(), Is.EqualTo(328));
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
        // 1.1 members are appended after the 1.0 layout, which stays unchanged.
        Assert.That(Marshal.OffsetOf<Interop.BrHookArgs>("Amount").ToInt32(), Is.EqualTo(104));
        Assert.That(Marshal.OffsetOf<Interop.BrHookArgs>("Kind").ToInt32(), Is.EqualTo(112));
        Assert.That(Marshal.OffsetOf<Interop.BrHostApi>("HookSetString").ToInt32(), Is.EqualTo(104));
        Assert.That(Marshal.OffsetOf<Interop.BrHostApi>("PlayerState").ToInt32(), Is.EqualTo(208));
        Assert.That(Marshal.OffsetOf<Interop.BrHostApi>("TerrainHeight").ToInt32(), Is.EqualTo(216));
        Assert.That(Marshal.OffsetOf<Interop.BrHostApi>("EntitiesInRadius").ToInt32(), Is.EqualTo(224));
        Assert.That(Marshal.OffsetOf<Interop.BrHostApi>("VendingSetup").ToInt32(), Is.EqualTo(232));
        Assert.That(Marshal.OffsetOf<Interop.BrHostApi>("ItemSetStack").ToInt32(), Is.EqualTo(264));
        Assert.That(Marshal.OffsetOf<Interop.BrHostApi>("TeamShareSetPlayer").ToInt32(), Is.EqualTo(280));
        Assert.That(Marshal.OffsetOf<Interop.BrHostApi>("MapMarkerUpdate").ToInt32(), Is.EqualTo(320));
        Assert.That(Marshal.OffsetOf<Interop.BrHookArgs>("OwnerId").ToInt32(), Is.EqualTo(120));
        Assert.That(Marshal.OffsetOf<Interop.BrHookArgs>("AttackerX").ToInt32(), Is.EqualTo(128));
    }
}
