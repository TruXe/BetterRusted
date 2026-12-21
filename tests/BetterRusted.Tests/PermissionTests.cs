using BetterRusted.Permissions;
using NUnit.Framework;

namespace BetterRusted.Tests;

public class PermissionTests
{
    private const ulong Alice = 76561198000000001;
    private const ulong Bob = 76561198000000002;

    private static BRPermissionService Build()
    {
        var p = new BRPermissionService();
        p.SaveGroup(new BRGroup("vip", "VIP", 10, "default"));
        p.SaveGroup(new BRGroup("mod", "Moderators", 50, "vip"));
        p.SetGroupPermission("default", "chat.use", true);
        p.SetGroupPermission("vip", "kits.vip", true);
        p.SetGroupPermission("mod", "moderation.*", true);
        p.SetPlayerGroup(Alice, "mod", true);
        return p;
    }

    [Test]
    public void EveryPlayerIsInTheDefaultGroup()
    {
        var p = Build();
        Assert.That(p.HasPermission(Bob, "chat.use"), Is.True);
        Assert.That(p.HasPermission(Bob, "kits.vip"), Is.False);
    }

    [Test]
    public void PermissionsAreInheritedThroughParents()
    {
        var p = Build();
        Assert.That(p.HasPermission(Alice, "kits.vip"), Is.True);
        Assert.That(p.HasPermission(Alice, "chat.use"), Is.True);
        Assert.That(p.EffectiveGroupPermissions("mod"), Does.Contain("kits.vip"));
    }

    [Test]
    public void WildcardsMatchPrefixesOnly()
    {
        var p = Build();
        Assert.That(p.HasPermission(Alice, "moderation.kick"), Is.True);
        Assert.That(p.HasPermission(Alice, "moderationx.kick"), Is.False);
        p.SetPlayerPermission(Bob, "*", true);
        Assert.That(p.HasPermission(Bob, "anything.at.all"), Is.True);
    }

    [Test]
    public void DirectGrantAndRevoke()
    {
        var p = Build();
        p.SetPlayerPermission(Bob, "kits.vip", true);
        Assert.That(p.HasPermission(Bob, "kits.vip"), Is.True);
        p.SetPlayerPermission(Bob, "kits.vip", false);
        Assert.That(p.HasPermission(Bob, "kits.vip"), Is.False);
    }

    [Test]
    public void InheritanceCyclesAreRejected()
    {
        var p = Build();
        Assert.That(new Action(() => { p.SaveGroup(new BRGroup("vip", "VIP", 10, "mod")); }), Throws.InstanceOf<InvalidOperationException>().Or.InstanceOf<ArgumentException>());
    }

    [Test]
    public void BuiltInGroupsCannotBeDeleted()
    {
        var p = Build();
        Assert.That(new Action(() => { p.DeleteGroup("default"); }), Throws.Exception);
        Assert.That(new Action(() => { p.DeleteGroup("admin"); }), Throws.Exception);
    }

    [Test]
    public void DeletingAGroupRemovesMembership()
    {
        var p = Build();
        p.DeleteGroup("mod");
        Assert.That(p.HasPermission(Alice, "moderation.kick"), Is.False);
        Assert.That(p.PlayerGroups(Alice), Does.Not.Contain("mod"));
    }

    [TestCase("Bad Name")]
    [TestCase("x.")]
    [TestCase("")]
    [TestCase("a..b")]
    public void InvalidPermissionNamesAreRejected(string name)
    {
        Assert.That(new Action(() => { BRPermissionService.ValidatePermission(name); }), Throws.InstanceOf<ArgumentException>());
    }

    [Test]
    public void RegisteredPermissionsAreRemovedWithTheirOwner()
    {
        var p = Build();
        var owner = new TestOwner("Demo");
        p.Register(owner, "demo.use");
        Assert.That(p.RegisteredPermissions().ContainsKey("demo.use"), Is.True);
        p.UnregisterAll(owner);
        Assert.That(p.RegisteredPermissions().ContainsKey("demo.use"), Is.False);
    }
}
