using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BetterRusted.Logging;
using MySqlConnector;

namespace BetterRusted.Data.Infrastructure
{
    /// <summary>One numbered SQL migration.</summary>
    public sealed class BRMigration
    {
        /// <summary>Creates a migration.</summary>
        public BRMigration(int version, string name, string sql)
        {
            Version = version;
            Name = name;
            Sql = sql;
            using var sha = SHA256.Create();
            Checksum = string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(sql.Replace("\r\n", "\n"))).Select(b => b.ToString("x2")));
        }

        /// <summary>Number from the file name prefix.</summary>
        public int Version { get; }

        /// <summary>File name without extension.</summary>
        public string Name { get; }

        /// <summary>Script text.</summary>
        public string Sql { get; }

        /// <summary>SHA-256 of the script with normalized line endings.</summary>
        public string Checksum { get; }
    }

    /// <summary>Migration ordering and validation, independent of MySQL.</summary>
    public static class BRMigrationPlanner
    {
        private static readonly Regex FileName = new Regex("^(\\d{4})_([a-z0-9_]+)\\.sql$", RegexOptions.Compiled);

        /// <summary>Parses "0001_init.sql" style names. Returns null when the name does not match.</summary>
        public static BRMigration? FromFile(string fileName, string sql)
        {
            var m = FileName.Match(fileName);
            if (!m.Success)
            {
                return null;
            }
            return new BRMigration(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), Path.GetFileNameWithoutExtension(fileName), sql);
        }

        /// <summary>
        /// Returns migrations to apply in order. Throws <see cref="InvalidOperationException"/> on duplicate versions, gaps,
        /// applied versions missing from disk, or checksum changes of applied migrations.
        /// </summary>
        public static List<BRMigration> Plan(IEnumerable<BRMigration> available, IDictionary<int, string> appliedChecksums)
        {
            var ordered = available.OrderBy(m => m.Version).ToList();
            for (var i = 0; i < ordered.Count; i++)
            {
                if (i > 0 && ordered[i].Version == ordered[i - 1].Version)
                {
                    throw new InvalidOperationException("Duplicate migration version " + ordered[i].Version);
                }
                if (ordered[i].Version != i + 1)
                {
                    throw new InvalidOperationException("Migration versions must be contiguous from 1; found " + ordered[i].Version + " at position " + (i + 1));
                }
            }
            foreach (var kv in appliedChecksums)
            {
                var m = ordered.FirstOrDefault(x => x.Version == kv.Key);
                if (m == null)
                {
                    throw new InvalidOperationException("Database has migration " + kv.Key + " which this build does not know; refusing to run an older build against a newer schema");
                }
                if (!string.Equals(m.Checksum, kv.Value, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("Migration " + m.Name + " was modified after it was applied (checksum mismatch)");
                }
            }
            return ordered.Where(m => !appliedChecksums.ContainsKey(m.Version)).ToList();
        }

        /// <summary>Splits a script into statements on ';' outside quotes and comments.</summary>
        public static List<string> SplitStatements(string sql)
        {
            var result = new List<string>();
            var sb = new StringBuilder();
            char quote = '\0';
            for (var i = 0; i < sql.Length; i++)
            {
                var c = sql[i];
                var next = i + 1 < sql.Length ? sql[i + 1] : '\0';
                if (quote != '\0')
                {
                    sb.Append(c);
                    if (c == '\\' && quote != '`' && next != '\0')
                    {
                        sb.Append(next);
                        i++;
                    }
                    else if (c == quote)
                    {
                        quote = '\0';
                    }
                    continue;
                }
                if (c == '-' && next == '-')
                {
                    while (i < sql.Length && sql[i] != '\n')
                    {
                        i++;
                    }
                    sb.Append('\n');
                    continue;
                }
                if (c == '/' && next == '*')
                {
                    var end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = end < 0 ? sql.Length : end + 1;
                    continue;
                }
                if (c == '\'' || c == '"' || c == '`')
                {
                    quote = c;
                    sb.Append(c);
                    continue;
                }
                if (c == ';')
                {
                    Flush();
                    continue;
                }
                sb.Append(c);
            }
            Flush();
            return result;

            void Flush()
            {
                var s = sb.ToString().Trim();
                if (s.Length > 0)
                {
                    result.Add(s);
                }
                sb.Clear();
            }
        }

        /// <summary>Loads migrations embedded in this assembly (db/migrations/*.sql).</summary>
        public static List<BRMigration> Embedded()
        {
            var asm = typeof(BRMigrationPlanner).Assembly;
            const string prefix = "BetterRusted.Migrations.";
            var list = new List<BRMigration>();
            foreach (var res in asm.GetManifestResourceNames().Where(n => n.StartsWith(prefix, StringComparison.Ordinal)))
            {
                using var stream = asm.GetManifestResourceStream(res)!;
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var m = FromFile(res.Substring(prefix.Length), reader.ReadToEnd());
                if (m != null)
                {
                    list.Add(m);
                }
            }
            return list;
        }
    }

    /// <summary>Applies pending migrations. Each migration's statements run in order; MySQL DDL commits implicitly.</summary>
    internal static class BRMigrationRunner
    {
        public static async Task<int> RunAsync(BRDatabase db, IReadOnlyList<BRMigration> migrations)
        {
            using var conn = await db.OpenRawAsync().ConfigureAwait(false);
            var applied = await AppliedAsync(conn).ConfigureAwait(false);
            var plan = BRMigrationPlanner.Plan(migrations, applied);
            foreach (var m in plan)
            {
                BRLog.Info("Database", "Applying migration " + m.Name);
                foreach (var statement in BRMigrationPlanner.SplitStatements(m.Sql))
                {
                    using var cmd = new MySqlCommand(statement, conn) { CommandTimeout = 300 };
                    await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
                }
                using var record = new MySqlCommand(
                    "INSERT INTO schema_migrations (version, name, checksum, applied_at) VALUES (@v, @n, @c, UTC_TIMESTAMP(3))", conn);
                record.Parameters.AddWithValue("@v", m.Version);
                record.Parameters.AddWithValue("@n", m.Name);
                record.Parameters.AddWithValue("@c", m.Checksum);
                await record.ExecuteNonQueryAsync().ConfigureAwait(false);
            }
            return plan.Count;
        }

        private static async Task<Dictionary<int, string>> AppliedAsync(MySqlConnection conn)
        {
            var result = new Dictionary<int, string>();
            using (var exists = new MySqlCommand(
                       "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'schema_migrations'", conn))
            {
                if (Convert.ToInt64(await exists.ExecuteScalarAsync().ConfigureAwait(false)) == 0)
                {
                    return result;
                }
            }
            using var cmd = new MySqlCommand("SELECT version, checksum FROM schema_migrations", conn);
            using var reader = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                result[Convert.ToInt32(reader.GetValue(0))] = reader.GetString(1);
            }
            return result;
        }
    }
}
