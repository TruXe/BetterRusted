using BetterRusted.Config;
using BetterRusted.Data;
using BetterRusted.Data.Infrastructure;
using NUnit.Framework;

namespace BetterRusted.Tests;

public class MigrationTests
{
    [Test]
    public void FileNamesAreParsedStrictly()
    {
        Assert.That(BRMigrationPlanner.FromFile("0003_add_index.sql", "x")!.Version, Is.EqualTo(3));
        Assert.That(BRMigrationPlanner.FromFile("3_add.sql", "x"), Is.Null);
        Assert.That(BRMigrationPlanner.FromFile("0003_Add.sql", "x"), Is.Null);
    }

    [Test]
    public void PlanReturnsPendingInOrder()
    {
        var m1 = new BRMigration(1, "0001_a", "select 1");
        var m2 = new BRMigration(2, "0002_b", "select 2");
        var m3 = new BRMigration(3, "0003_c", "select 3");
        var plan = BRMigrationPlanner.Plan(new[] { m3, m1, m2 }, new Dictionary<int, string> { [1] = m1.Checksum });
        Assert.That(plan.Select(m => m.Version), Is.EqualTo(new[] { 2, 3 }));
    }

    [Test]
    public void PlanRejectsChangedGapsAndUnknownVersions()
    {
        var m1 = new BRMigration(1, "0001_a", "select 1");
        var m3 = new BRMigration(3, "0003_c", "select 3");
        Assert.That(new Action(() => { BRMigrationPlanner.Plan(new[] { m1 }, new Dictionary<int, string> { [1] = "different" }); }), Throws.InvalidOperationException);
        Assert.That(new Action(() => { BRMigrationPlanner.Plan(new[] { m1, m3 }, new Dictionary<int, string>()); }), Throws.InvalidOperationException);
        Assert.That(new Action(() => { BRMigrationPlanner.Plan(new[] { m1 }, new Dictionary<int, string> { [1] = m1.Checksum, [2] = "x" }); }), Throws.InvalidOperationException);
    }

    [Test]
    public void StatementsSplitOutsideStringsAndComments()
    {
        var parts = BRMigrationPlanner.SplitStatements("-- a; comment\nCREATE TABLE a (x VARCHAR(5) DEFAULT ';');\n/* b; */ INSERT INTO a VALUES ('it''s; ok');\n");
        Assert.That(parts.Count, Is.EqualTo(2));
        Assert.That(parts[1], Does.Contain("it''s; ok"));
    }

    [Test]
    public void EmbeddedMigrationsAreContiguous()
    {
        var all = BRMigrationPlanner.Embedded();
        Assert.That(all.Select(m => m.Version), Is.EqualTo(Enumerable.Range(1, all.Count)));
        Assert.That(BRMigrationPlanner.Plan(all, new Dictionary<int, string>()).Count, Is.EqualTo(all.Count));
    }
}

public class WriteQueueTests
{
    [Test]
    public void RunsPreserveOrderAndGroupByKind()
    {
        var items = new[]
        {
            new WriteItem(WriteKind.Chat, new object?[] { 1 }),
            new WriteItem(WriteKind.Chat, new object?[] { 2 }),
            new WriteItem(WriteKind.SessionStart, new object?[] { 3 }),
            new WriteItem(WriteKind.Chat, new object?[] { 4 })
        };
        var runs = BRWriteQueue.Runs(items);
        Assert.That(runs.Select(r => r.Count), Is.EqualTo(new[] { 2, 1, 1 }));
        Assert.That(runs[2][0].Values[0], Is.EqualTo(4));
    }

    [Test]
    public void BatchInsertsUseParametersOnly()
    {
        var evil = "x'); DROP TABLE admin_users; --";
        var run = new List<WriteItem>
        {
            new(WriteKind.Console, new object?[] { DateTime.UtcNow, "INFO", "src", evil }),
            new(WriteKind.Console, new object?[] { DateTime.UtcNow, "INFO", "src", "ok" })
        };
        using var cmd = BRWriteQueue.BuildInsert(null, run);
        Assert.That(cmd.CommandText, Does.Not.Contain("DROP"));
        Assert.That(cmd.Parameters.Cast<MySqlConnector.MySqlParameter>().Select(p => p.Value), Does.Contain(evil));
    }
}

/// <summary>
/// Runs against a real MySQL 8 server when BR_TEST_MYSQL is set as "host;port;database;user;password".
/// The database is dropped and recreated, so point it at a scratch schema.
/// </summary>
[Explicit("Needs MySQL; set BR_TEST_MYSQL")]
public class MySqlIntegrationTests
{
    private static FrameworkConfig Config()
    {
        var spec = Environment.GetEnvironmentVariable("BR_TEST_MYSQL");
        if (string.IsNullOrEmpty(spec))
        {
            Assert.Ignore("BR_TEST_MYSQL is not set");
        }
        var p = spec!.Split(';');
        return new FrameworkConfig { MySqlHost = p[0], MySqlPort = int.Parse(p[1]), MySqlDatabase = p[2], MySqlUser = p[3], MySqlPassword = p[4] };
    }

    [Test]
    public async Task MigratesSeedsOnceAndStoresOnlyHashes()
    {
        var cfg = Config();
        using var data = new BRDataLayer(cfg);
        await using (var conn = await data.Database.OpenRawAsync())
        {
            await using var drop = new MySqlConnector.MySqlCommand(
                "SET FOREIGN_KEY_CHECKS = 0; DROP TABLE IF EXISTS " + string.Join(", ", Tables.Select(t => "`" + t + "`")) + "; SET FOREIGN_KEY_CHECKS = 1;", conn);
            await drop.ExecuteNonQueryAsync();
        }
        Assert.That(await data.TryBringOnlineAsync(), Is.True);
        Assert.That(await data.Admins.DefaultAdminPendingAsync(), Is.True);
        var admin = await data.Admins.FindByUsernameAsync("admin");
        Assert.That(admin, Is.Not.Null);
        Assert.That(admin!.Role, Is.EqualTo(BetterRusted.Plugins.BRAdminRole.Owner));
        Assert.That(admin.MustChangePassword, Is.True);
        var rows = await data.Database.QueryJsonAsync("SELECT password_hash FROM admin_users", null);
        Assert.That(((BetterRusted.Json.JsonObject)rows[0]!).GetString("password_hash"), Does.StartWith("$2"));

        await data.Admins.SetPasswordAsync(admin.Id, BRPasswordHasher.Hash("Another-Long-Pass-77"), false);
        Assert.That(await data.TryBringOnlineAsync(), Is.True);
        Assert.That(Convert.ToInt32(await data.Database.ScalarAsync("SELECT COUNT(*) FROM admin_users", null)), Is.EqualTo(1), "seeded twice");
        Assert.That(await data.Admins.DefaultAdminPendingAsync(), Is.False);
    }

    private static readonly string[] Tables =
    {
        "schema_migrations", "admin_sessions", "admin_users", "player_names", "player_ips", "player_sessions", "bans", "mutes",
        "group_permissions", "player_groups", "player_permissions", "permissions", "groups", "players", "plugins", "plugin_data",
        "chat_log", "console_log", "audit_log", "server_metrics"
    };
}
