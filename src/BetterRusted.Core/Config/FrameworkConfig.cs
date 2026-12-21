using System;
using System.Globalization;
using System.IO;
using System.Text;
using BetterRusted.Json;
using BetterRusted.Logging;

namespace BetterRusted.Config
{
    /// <summary>Contents of betterrusted.json. Instances are immutable once published; edits create a new instance.</summary>
    public sealed class FrameworkConfig
    {
        /// <summary>Admin panel bind address.</summary>
        public string AdminBind { get; set; } = "0.0.0.0";

        /// <summary>Admin panel TCP port.</summary>
        public int AdminPort { get; set; } = 8777;

        /// <summary>Optional PKCS#12 certificate path; enables HTTPS when set.</summary>
        public string AdminTlsPfxPath { get; set; } = string.Empty;

        /// <summary>Password of the PKCS#12 file.</summary>
        public string AdminTlsPfxPassword { get; set; } = string.Empty;

        /// <summary>Allows the admin panel to be disabled entirely.</summary>
        public bool AdminEnabled { get; set; } = true;

        /// <summary>MySQL host.</summary>
        public string MySqlHost { get; set; } = "127.0.0.1";

        /// <summary>MySQL port.</summary>
        public int MySqlPort { get; set; } = 3306;

        /// <summary>MySQL database name.</summary>
        public string MySqlDatabase { get; set; } = "betterrusted";

        /// <summary>MySQL user.</summary>
        public string MySqlUser { get; set; } = "betterrusted";

        /// <summary>MySQL password.</summary>
        public string MySqlPassword { get; set; } = string.Empty;

        /// <summary>Maximum pooled MySQL connections.</summary>
        public int MySqlMaxPoolSize { get; set; } = 16;

        /// <summary>Minimum log level.</summary>
        public BRLogLevel LogLevel { get; set; } = BRLogLevel.Info;

        /// <summary>Main-thread time budget per frame for queued work, in milliseconds.</summary>
        public double FrameBudgetMs { get; set; } = 2.0;

        /// <summary>Seconds between server metric samples.</summary>
        public int MetricsIntervalSeconds { get; set; } = 10;

        /// <summary>Days of chat, console and metric history kept in MySQL. 0 keeps everything.</summary>
        public int HistoryRetentionDays { get; set; } = 30;

        /// <summary>Loads the config, writing a documented default file when it does not exist.</summary>
        public static FrameworkConfig LoadOrCreate(string path)
        {
            if (!File.Exists(path))
            {
                var fresh = new FrameworkConfig();
                fresh.Save(path);
                return fresh;
            }
            return FromJson(BRJson.ParseObject(File.ReadAllText(path, Encoding.UTF8)));
        }

        /// <summary>Builds a config from parsed JSON, applying defaults for missing keys and validating ranges.</summary>
        public static FrameworkConfig FromJson(JsonObject root)
        {
            var c = new FrameworkConfig();
            var admin = root.GetObject("admin") ?? new JsonObject();
            c.AdminEnabled = admin.GetBool("enabled", c.AdminEnabled);
            c.AdminBind = admin.GetString("bind", c.AdminBind) ?? c.AdminBind;
            c.AdminPort = admin.GetInt("port", c.AdminPort);
            var tls = admin.GetObject("tls") ?? new JsonObject();
            c.AdminTlsPfxPath = tls.GetString("pfxPath", string.Empty) ?? string.Empty;
            c.AdminTlsPfxPassword = tls.GetString("pfxPassword", string.Empty) ?? string.Empty;

            var mysql = root.GetObject("mysql") ?? new JsonObject();
            c.MySqlHost = mysql.GetString("host", c.MySqlHost) ?? c.MySqlHost;
            c.MySqlPort = mysql.GetInt("port", c.MySqlPort);
            c.MySqlDatabase = mysql.GetString("database", c.MySqlDatabase) ?? c.MySqlDatabase;
            c.MySqlUser = mysql.GetString("user", c.MySqlUser) ?? c.MySqlUser;
            c.MySqlPassword = mysql.GetString("password", c.MySqlPassword) ?? c.MySqlPassword;
            c.MySqlMaxPoolSize = mysql.GetInt("maxPoolSize", c.MySqlMaxPoolSize);

            if (Enum.TryParse(root.GetString("logLevel", "Info"), true, out BRLogLevel level))
            {
                c.LogLevel = level;
            }
            c.FrameBudgetMs = root.GetDouble("frameBudgetMs", c.FrameBudgetMs);
            c.MetricsIntervalSeconds = root.GetInt("metricsIntervalSeconds", c.MetricsIntervalSeconds);
            c.HistoryRetentionDays = root.GetInt("historyRetentionDays", c.HistoryRetentionDays);
            c.Validate();
            return c;
        }

        /// <summary>Throws <see cref="ArgumentException"/> when a value is out of range.</summary>
        public void Validate()
        {
            if (AdminPort < 1 || AdminPort > 65535)
            {
                throw new ArgumentException("admin.port must be 1-65535");
            }
            if (MySqlPort < 1 || MySqlPort > 65535)
            {
                throw new ArgumentException("mysql.port must be 1-65535");
            }
            if (MySqlMaxPoolSize < 1 || MySqlMaxPoolSize > 200)
            {
                throw new ArgumentException("mysql.maxPoolSize must be 1-200");
            }
            if (FrameBudgetMs <= 0 || FrameBudgetMs > 50)
            {
                throw new ArgumentException("frameBudgetMs must be greater than 0 and at most 50");
            }
            if (MetricsIntervalSeconds < 1 || MetricsIntervalSeconds > 3600)
            {
                throw new ArgumentException("metricsIntervalSeconds must be 1-3600");
            }
            if (HistoryRetentionDays < 0)
            {
                throw new ArgumentException("historyRetentionDays must be 0 or more");
            }
            if (string.IsNullOrWhiteSpace(AdminBind) || string.IsNullOrWhiteSpace(MySqlHost) || string.IsNullOrWhiteSpace(MySqlDatabase))
            {
                throw new ArgumentException("admin.bind, mysql.host and mysql.database are required");
            }
        }

        /// <summary>Writes the config as commented JSON, atomically.</summary>
        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, ToCommentedJson(), new UTF8Encoding(false));
            if (File.Exists(path))
            {
                File.Replace(tmp, path, null);
            }
            else
            {
                File.Move(tmp, path);
            }
        }

        /// <summary>Returns the config as JSON with every key documented by a comment.</summary>
        public string ToCommentedJson()
        {
            string Q(string s) => BRJson.Quote(s);
            string N(double d) => d.ToString("R", CultureInfo.InvariantCulture);
            var sb = new StringBuilder();
            sb.AppendLine("// BetterRusted framework configuration. Comments are allowed. Keys marked [restart] apply after a server restart.");
            sb.AppendLine("{");
            sb.AppendLine("  \"admin\": {");
            sb.AppendLine("    // [restart] Set false to disable the admin panel.");
            sb.AppendLine("    \"enabled\": " + (AdminEnabled ? "true" : "false") + ",");
            sb.AppendLine("    // [restart] Address the admin panel listens on. 0.0.0.0 = all interfaces, 127.0.0.1 = local only.");
            sb.AppendLine("    \"bind\": " + Q(AdminBind) + ",");
            sb.AppendLine("    // [restart] Admin panel TCP port. Independent of the game, query and RCON ports.");
            sb.AppendLine("    \"port\": " + AdminPort + ",");
            sb.AppendLine("    \"tls\": {");
            sb.AppendLine("      // [restart] Path to a PKCS#12 (.pfx) certificate. Empty = plain HTTP.");
            sb.AppendLine("      \"pfxPath\": " + Q(AdminTlsPfxPath) + ",");
            sb.AppendLine("      // [restart] Password of the .pfx file.");
            sb.AppendLine("      \"pfxPassword\": " + Q(AdminTlsPfxPassword));
            sb.AppendLine("    }");
            sb.AppendLine("  },");
            sb.AppendLine("  \"mysql\": {");
            sb.AppendLine("    // [restart] MySQL 8 server host.");
            sb.AppendLine("    \"host\": " + Q(MySqlHost) + ",");
            sb.AppendLine("    // [restart] MySQL port.");
            sb.AppendLine("    \"port\": " + MySqlPort + ",");
            sb.AppendLine("    // [restart] Database name. Must exist; tables are created by migrations.");
            sb.AppendLine("    \"database\": " + Q(MySqlDatabase) + ",");
            sb.AppendLine("    // [restart] MySQL user.");
            sb.AppendLine("    \"user\": " + Q(MySqlUser) + ",");
            sb.AppendLine("    // [restart] MySQL password. Keep this file readable only by the server account.");
            sb.AppendLine("    \"password\": " + Q(MySqlPassword) + ",");
            sb.AppendLine("    // [restart] Maximum pooled connections.");
            sb.AppendLine("    \"maxPoolSize\": " + MySqlMaxPoolSize);
            sb.AppendLine("  },");
            sb.AppendLine("  // Debug, Info, Warning or Error.");
            sb.AppendLine("  \"logLevel\": " + Q(LogLevel.ToString()) + ",");
            sb.AppendLine("  // Main-thread milliseconds per frame spent running queued work.");
            sb.AppendLine("  \"frameBudgetMs\": " + N(FrameBudgetMs) + ",");
            sb.AppendLine("  // Seconds between server metric samples (dashboard history).");
            sb.AppendLine("  \"metricsIntervalSeconds\": " + MetricsIntervalSeconds + ",");
            sb.AppendLine("  // Days of chat, console and metric history kept in MySQL. 0 = keep forever.");
            sb.AppendLine("  \"historyRetentionDays\": " + HistoryRetentionDays);
            sb.AppendLine("}");
            return sb.ToString();
        }

        /// <summary>Returns the config as a JSON object, with secrets omitted.</summary>
        public JsonObject ToPublicJson() => new JsonObject
        {
            ["admin"] = new JsonObject
            {
                ["enabled"] = AdminEnabled,
                ["bind"] = AdminBind,
                ["port"] = AdminPort,
                ["tls"] = new JsonObject { ["pfxPath"] = AdminTlsPfxPath, ["pfxPasswordSet"] = AdminTlsPfxPassword.Length > 0 }
            },
            ["mysql"] = new JsonObject
            {
                ["host"] = MySqlHost,
                ["port"] = MySqlPort,
                ["database"] = MySqlDatabase,
                ["user"] = MySqlUser,
                ["passwordSet"] = MySqlPassword.Length > 0,
                ["maxPoolSize"] = MySqlMaxPoolSize
            },
            ["logLevel"] = LogLevel.ToString(),
            ["frameBudgetMs"] = FrameBudgetMs,
            ["metricsIntervalSeconds"] = MetricsIntervalSeconds,
            ["historyRetentionDays"] = HistoryRetentionDays
        };

        /// <summary>Creates a copy.</summary>
        public FrameworkConfig Clone() => (FrameworkConfig)MemberwiseClone();
    }
}
