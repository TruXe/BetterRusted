using System.Security.Cryptography;
using System.Text;
using BetterRusted.Admin.Api;
using BetterRusted.Config;
using NUnit.Framework;

namespace BetterRusted.Tests;

[NonParallelizable]
public class PanelFeatureTests
{
    private const string Hash = "0000000000000000000000000000000000000000000000000000000000000000";

    [Test]
    public void RegistryIndexIsValidated()
    {
        var json = """
        {"plugins":[
          {"name":"Kits","kind":"native","version":"2.0.0","files":[
             {"url":"https://example.com/Kits.dll","sha256":"%H","target":"Kits.dll"},
             {"url":"https://example.com/Kits.manifest.json","sha256":"%H","target":"Kits.manifest.json"}]},
          {"name":"Plain","kind":"native","files":[{"url":"http://example.com/Plain.dll","sha256":"%H","target":"Plain.dll"}]},
          {"name":"Escape","kind":"oxide","files":[{"url":"https://example.com/x.cs","sha256":"%H","target":"..\\..\\evil.cs"}]},
          {"name":"Other","kind":"oxide","files":[{"url":"https://example.com/x.cs","sha256":"%H","target":"Kits.cs"}]},
          {"name":"WrongExt","kind":"oxide","files":[{"url":"https://example.com/x.dll","sha256":"%H","target":"WrongExt.dll"}]},
          {"name":"NoMain","kind":"csharp","files":[{"url":"https://example.com/x.json","sha256":"%H","target":"NoMain.manifest.json"}]},
          {"name":"BadHash","kind":"csharp","files":[{"url":"https://example.com/x.cs","sha256":"abc","target":"BadHash.cs"}]},
          {"name":"bad name!","kind":"csharp","files":[]},
          {"name":"Oxy","kind":"oxide","version":"1.0.1","files":[{"url":"https://example.com/Oxy.cs","sha256":"%H","target":"Oxy.cs"}]}
        ]}
        """.Replace("%H", Hash);
        var problems = new List<string>();
        var list = PluginRegistry.ParseIndex(json, problems);
        Assert.That(list.Select(p => p.Name), Is.EqualTo(new[] { "Kits", "Oxy" }));
        Assert.That(problems, Has.Count.EqualTo(7));
        Assert.That(problems, Has.Some.Contains("must be https"));
        Assert.That(problems, Has.Some.Contains("Escape: target"));
        Assert.That(problems, Has.Some.Contains("Other: target 'Kits.cs'"));
        Assert.That(problems, Has.Some.Contains(".dll files are not allowed for kind oxide"));
        Assert.That(problems, Has.Some.Contains("no plugin file"));
        Assert.That(problems, Has.Some.Contains("64 hex"));
    }

    [Test]
    public void HashCheck()
    {
        var data = Encoding.UTF8.GetBytes("plugin bytes");
        var hex = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        Assert.That(PluginRegistry.HashMatches(data, hex), Is.True);
        Assert.That(PluginRegistry.HashMatches(data, Hash), Is.False);
    }

    [Test]
    public void WipeScheduleValidatesPersistsAndRotatesSeeds()
    {
        var dir = Path.Combine(Path.GetTempPath(), "br-wipes-" + Guid.NewGuid().ToString("N"));
        var oldPaths = BRServices.Paths;
        BRServices.Paths = new BRPaths(dir);
        WipeScheduler.ResetForTests();
        try
        {
            Assert.That(WipeScheduler.IsValidSeed("random"), Is.True);
            Assert.That(WipeScheduler.IsValidSeed("2147483647"), Is.True);
            Assert.That(WipeScheduler.IsValidSeed("0"), Is.False);
            Assert.That(WipeScheduler.IsValidSeed("-5"), Is.False);
            Assert.That(WipeScheduler.IsValidSeed("99999999999"), Is.False);
            Assert.Throws<ArgumentException>(new Action(() => WipeScheduler.Add(DateTime.UtcNow.AddHours(1), "partial", "random")));
            Assert.Throws<ArgumentException>(new Action(() => WipeScheduler.Add(DateTime.UtcNow.AddHours(1), "map", "abc")));
            Assert.Throws<ArgumentException>(new Action(() => WipeScheduler.Add(DateTime.UtcNow.AddSeconds(10), "map", "random")));

            var e = WipeScheduler.Add(DateTime.UtcNow.AddDays(1), "full", "next");
            WipeScheduler.SetSeedList(new long[] { 111, 222, 111 });
            WipeScheduler.ResetForTests();
            Assert.That(WipeScheduler.Entries.Single().Id, Is.EqualTo(e.Id), "persisted to wipes.json");
            Assert.That(WipeScheduler.SeedList, Is.EqualTo(new long[] { 111, 222 }));
            Assert.That(WipeScheduler.ResolveSeed("next"), Is.EqualTo("111"));
            Assert.That(WipeScheduler.ResolveSeed("next"), Is.EqualTo("222"));
            Assert.That(WipeScheduler.ResolveSeed("next"), Is.EqualTo("111"));
            Assert.That(WipeScheduler.ResolveSeed("keep"), Is.EqualTo("keep"));
            Assert.That(WipeScheduler.Remove(e.Id), Is.True);
            Assert.That(WipeScheduler.Entries, Is.Empty);
        }
        finally
        {
            BRServices.Paths = oldPaths;
            WipeScheduler.ResetForTests();
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
