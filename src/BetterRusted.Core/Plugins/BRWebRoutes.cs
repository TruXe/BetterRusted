using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BetterRusted.Json;

namespace BetterRusted.Plugins
{
    /// <summary>Admin panel role, ordered by privilege.</summary>
    public enum BRAdminRole
    {
        /// <summary>Read-only access.</summary>
        Viewer = 0,
        /// <summary>Moderation actions (kick, mute, ban).</summary>
        Moderator = 1,
        /// <summary>Server administration.</summary>
        Admin = 2,
        /// <summary>Full control including admin accounts and settings.</summary>
        Owner = 3
    }

    /// <summary>A request to a plugin admin endpoint.</summary>
    public sealed class BRWebRequest
    {
        /// <summary>Creates a request.</summary>
        public BRWebRequest(string method, string path, IReadOnlyDictionary<string, string> query, JsonObject? body, string adminUser, BRAdminRole role)
        {
            Method = method;
            Path = path;
            Query = query;
            Body = body;
            AdminUser = adminUser;
            Role = role;
        }

        /// <summary>HTTP method.</summary>
        public string Method { get; }

        /// <summary>Path below the plugin prefix, starting with '/'.</summary>
        public string Path { get; }

        /// <summary>Query string values.</summary>
        public IReadOnlyDictionary<string, string> Query { get; }

        /// <summary>Parsed JSON body, or null.</summary>
        public JsonObject? Body { get; }

        /// <summary>Authenticated admin user name.</summary>
        public string AdminUser { get; }

        /// <summary>Role of the admin user.</summary>
        public BRAdminRole Role { get; }
    }

    /// <summary>Handler of a plugin endpoint. Runs on a background thread; returns a JSON-serializable value.</summary>
    public delegate Task<object?> BRWebHandler(BRWebRequest request);

    /// <summary>Registers plugin endpoints under /api/ext/&lt;plugin&gt;/. Authentication, CSRF and auditing are applied by the panel.</summary>
    public interface IBRWebRoutes
    {
        /// <summary>Registers an endpoint. <paramref name="path"/> is relative, e.g. "/stats".</summary>
        IDisposable Register(IBRPluginOwner owner, string method, string path, BRAdminRole minimumRole, BRWebHandler handler);

        /// <summary>Removes every endpoint of an owner.</summary>
        int RemoveAll(IBRPluginOwner owner);
    }
}
