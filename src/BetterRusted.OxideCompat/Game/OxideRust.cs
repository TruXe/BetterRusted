using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BetterRusted.Compat.Oxide;
using Oxide.Core;
using Oxide.Core.Libraries;
using Oxide.Core.Libraries.Covalence;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Libraries;
using UnityEngine;

namespace Oxide.Game.Rust.Libraries
{
    /// <summary>The <c>rust</c> field of Rust plugins.</summary>
    public sealed class Rust : Library
    {
        public string QuoteSafe(string str) => "\"" + (str ?? string.Empty).Replace("\"", "\\\"").TrimEnd('\\') + "\"";

        public string UserIDFromPlayer(BasePlayer player) => player?.UserIDString ?? string.Empty;

        public string UserIDFromConnection(Network.Connection connection) => connection?.userid.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

        public BasePlayer FindPlayer(string nameOrIdOrIp) => BasePlayer.FindAwakeOrSleeping(nameOrIdOrIp);

        public BasePlayer FindPlayerById(ulong id) => BasePlayer.FindByID(id) ?? BasePlayer.FindSleeping(id);

        public BasePlayer FindPlayerByIdString(string id) => ulong.TryParse(id, out var u) ? FindPlayerById(u) : null;

        public BasePlayer FindPlayerByName(string name) => BasePlayer.FindAwakeOrSleeping(name);

        public void ForcePlayerPosition(BasePlayer player, Vector3 destination) => player?.Teleport(destination);

        public void BroadcastChat(string name, string message = null, string userId = "0")
        {
            var text = message == null ? name : (string.IsNullOrEmpty(name) ? message : "<color=orange>" + name + "</color>: " + message);
            ConsoleNetwork.BroadcastToAllClients("chat.add", 2, ToId(userId), text);
        }

        public void SendChatMessage(BasePlayer player, string name, string message = null, string userId = "0")
        {
            if (player?.net?.connection == null)
            {
                return;
            }
            var text = message == null ? name : (string.IsNullOrEmpty(name) ? message : "<color=orange>" + name + "</color>: " + message);
            ConsoleNetwork.SendClientCommand(player.net.connection, "chat.add", 2, ToId(userId), text);
        }

        public void BroadcastChat(string name, string message, ulong userId) => BroadcastChat(name, message, userId.ToString(CultureInfo.InvariantCulture));

        public void SendChatMessage(BasePlayer player, string name, string message, ulong userId) =>
            SendChatMessage(player, name, message, userId.ToString(CultureInfo.InvariantCulture));

        public void RunServerCommand(string command, params object[] args) => ConsoleSystem.Run(ConsoleSystem.Option.Server, command, args ?? Array.Empty<object>());

        public void RunClientCommand(BasePlayer player, string command, params object[] args) => player?.SendConsoleCommand(command, args ?? Array.Empty<object>());

        public void PrivateBindingFlag() { }

        private static ulong ToId(string id) => ulong.TryParse(id, out var u) ? u : 0;
    }

    /// <summary>The <c>cmd</c> field of Rust plugins: chat and console commands registered at runtime.</summary>
    public sealed class Command : Library
    {
        public void AddChatCommand(string command, Plugin plugin, string callbackName) =>
            OxideCommands.RegisterChat(plugin, command, (player, cmd, args) => plugin.Call(callbackName, player, cmd, args));

        public void AddChatCommand(string command, Plugin plugin, Action<BasePlayer, string, string[]> callback) =>
            OxideCommands.RegisterChat(plugin, command, callback);

        public void AddConsoleCommand(string command, Plugin plugin, string callbackName) =>
            OxideCommands.RegisterConsole(plugin, command, arg => plugin.Call(callbackName, arg) is bool b ? b : true);

        public void AddConsoleCommand(string command, Plugin plugin, Func<ConsoleSystem.Arg, bool> callback) =>
            OxideCommands.RegisterConsole(plugin, command, callback);

        public void RemoveChatCommand(string command, Plugin plugin) => OxideCommands.Unregister(plugin, command);

        public void RemoveConsoleCommand(string command, Plugin plugin) => OxideCommands.Unregister(plugin, command);
    }

    /// <summary>Player helpers.</summary>
    public sealed class Player : Library
    {
        public void Message(BasePlayer player, string message, string prefix = null, ulong userId = 0)
        {
            var text = string.IsNullOrEmpty(prefix) ? message : prefix + " " + message;
            if (player?.net?.connection == null)
            {
                return;
            }
            if (userId == 0)
            {
                player.ChatMessage(text);
            }
            else
            {
                ConsoleNetwork.SendClientCommand(player.net.connection, "chat.add", 2, userId, text);
            }
        }

        public void Message(BasePlayer player, string message, ulong userId) => Message(player, message, null, userId);

        public void Message(BasePlayer player, string message, string prefix, ulong userId, params object[] args) =>
            Message(player, args != null && args.Length > 0 ? OxideMod.Format(message, args) : message, prefix, userId);

        public void Reply(BasePlayer player, string message, string prefix = null, ulong userId = 0) => Message(player, message, prefix, userId);

        public void Reply(BasePlayer player, string message, ulong userId) => Message(player, message, null, userId);

        /// <summary>Connected players.</summary>
        public IEnumerable<BasePlayer> Players => BasePlayer.activePlayerList;

        /// <summary>Sleeping players.</summary>
        public IEnumerable<BasePlayer> Sleepers => BasePlayer.sleepingPlayerList;

        public void Teleport(BasePlayer player, Vector3 destination) => player?.Teleport(destination);

        public bool IsAdmin(BasePlayer player) => player != null && player.IsAdmin;

        public bool IsAdmin(ulong id) => ServerUsers.Is(id, ServerUsers.UserGroup.Owner) || ServerUsers.Is(id, ServerUsers.UserGroup.Moderator);

        public bool IsBanned(ulong id) => ServerUsers.Is(id, ServerUsers.UserGroup.Banned);

        public bool IsBanned(BasePlayer player) => player != null && IsBanned(player.userID);

        public bool IsConnected(BasePlayer player) => player != null && player.IsConnected;

        public void Ban(ulong id, string reason = "")
        {
            if (IsBanned(id))
            {
                return;
            }
            var p = BasePlayer.FindAwakeOrSleeping(id.ToString(CultureInfo.InvariantCulture));
            ServerUsers.Set(id, ServerUsers.UserGroup.Banned, p?.displayName ?? "Unknown", reason ?? string.Empty, -1L);
            ServerUsers.Save();
            if (p != null && p.IsConnected)
            {
                p.Kick("Banned: " + reason);
            }
        }

        public void Ban(string id, string reason = "")
        {
            if (ulong.TryParse(id, out var u))
            {
                Ban(u, reason);
            }
        }

        public void Ban(BasePlayer player, string reason = "")
        {
            if (player != null)
            {
                Ban(player.userID, reason);
            }
        }

        public void Unban(ulong id)
        {
            if (!IsBanned(id))
            {
                return;
            }
            ServerUsers.Remove(id);
            ServerUsers.Save();
        }

        public void Unban(string id)
        {
            if (ulong.TryParse(id, out var u))
            {
                Unban(u);
            }
        }

        public void Unban(BasePlayer player)
        {
            if (player != null)
            {
                Unban(player.userID);
            }
        }

        public void Kick(BasePlayer player, string reason = "") => player?.Kick(reason ?? string.Empty);

        public void Heal(BasePlayer player, float amount) => player?.Heal(amount);

        public void Hurt(BasePlayer player, float amount) => player?.Hurt(amount);

        public void Kill(BasePlayer player) => player?.Die();

        public void Rename(BasePlayer player, string name)
        {
            if (player == null)
            {
                return;
            }
            player.displayName = name;
            player.SendNetworkUpdateImmediate();
        }

        public BasePlayer FindById(ulong id) => BasePlayer.FindByID(id) ?? BasePlayer.FindSleeping(id);

        public BasePlayer FindById(string id) => ulong.TryParse(id, out var u) ? FindById(u) : null;

        public BasePlayer Find(string nameOrIdOrIp) => BasePlayer.FindAwakeOrSleeping(nameOrIdOrIp);
    }

    /// <summary>Server helpers.</summary>
    public sealed class Server : Library
    {
        public void Broadcast(string message, string prefix = null, ulong userId = 0) =>
            ConsoleNetwork.BroadcastToAllClients("chat.add", 2, userId, string.IsNullOrEmpty(prefix) ? message : prefix + ": " + message);

        public void Broadcast(string message, ulong userId) => Broadcast(message, null, userId);

        public void Broadcast(string message, string prefix, ulong userId, params object[] args) =>
            Broadcast(args != null && args.Length > 0 ? OxideMod.Format(message, args) : message, prefix, userId);

        public void Command(string command, params object[] args) => ConsoleSystem.Run(ConsoleSystem.Option.Server, command, args ?? Array.Empty<object>());
    }
}

namespace Oxide.Plugins
{
    using Oxide.Game.Rust.Cui;

    /// <summary>Base class of Rust Oxide plugins.</summary>
    public abstract class RustPlugin : CSharpPlugin
    {
        protected Command cmd;
        protected Oxide.Game.Rust.Libraries.Rust rust;
        protected Oxide.Game.Rust.Libraries.Player Player;
        protected Oxide.Game.Rust.Libraries.Server Server;

        protected RustPlugin()
        {
            cmd = Interface.Oxide.GetLibrary<Command>();
            rust = Interface.Oxide.GetLibrary<Oxide.Game.Rust.Libraries.Rust>();
            Player = Interface.Oxide.GetLibrary<Oxide.Game.Rust.Libraries.Player>();
            Server = Interface.Oxide.GetLibrary<Oxide.Game.Rust.Libraries.Server>();
        }

        protected void PrintToConsole(BasePlayer player, string format, params object[] args) =>
            player?.ConsoleMessage(OxideMod.Format(format, args));

        protected void PrintToConsole(string format, params object[] args)
        {
            var text = OxideMod.Format(format, args);
            foreach (var p in BasePlayer.activePlayerList)
            {
                p.ConsoleMessage(text);
            }
        }

        protected void PrintToChat(BasePlayer player, string format, params object[] args) =>
            player?.ChatMessage(OxideMod.Format(format, args));

        protected void PrintToChat(string format, params object[] args) =>
            ConsoleNetwork.BroadcastToAllClients("chat.add", 2, 0, OxideMod.Format(format, args));

        protected void SendReply(BasePlayer player, string format, params object[] args) => PrintToChat(player, format, args);

        protected void SendReply(ConsoleSystem.Arg arg, string format, params object[] args)
        {
            var text = OxideMod.Format(format, args);
            var player = arg?.Connection?.player as BasePlayer;
            if (player != null)
            {
                player.ConsoleMessage(text);
                return;
            }
            arg?.ReplyWith(text);
            Puts(text);
        }

        protected void SendWarning(ConsoleSystem.Arg arg, string format, params object[] args) => SendReply(arg, format, args);

        protected void SendError(ConsoleSystem.Arg arg, string format, params object[] args) => SendReply(arg, format, args);

        protected void ForcePlayerPosition(BasePlayer player, Vector3 destination) => player?.Teleport(destination);
    }

    /// <summary>Base class of cross-game (covalence) plugins.</summary>
    public abstract class CovalencePlugin : CSharpPlugin
    {
        protected IPlayerManager players;
        protected IServer server;

        protected CovalencePlugin()
        {
            players = covalence.Players;
            server = covalence.Server;
        }

        protected void Message(IPlayer player, string format, params object[] args) => player?.Message(OxideMod.Format(format, args));
    }
}

namespace Oxide.Game.Rust.Cui
{
    using Newtonsoft.Json;

    public interface ICuiComponent
    {
        [JsonProperty("type")]
        string Type { get; }
    }

    public interface ICuiColor
    {
        [JsonProperty("color")]
        string Color { get; set; }
    }

    public class CuiTextComponent : ICuiComponent, ICuiColor
    {
        public string Type => "UnityEngine.UI.Text";
        [JsonProperty("text")] public string Text { get; set; }
        [JsonProperty("fontSize")] public int FontSize { get; set; }
        [JsonProperty("font")] public string Font { get; set; }
        [JsonProperty("align")] [JsonConverter(typeof(Newtonsoft.Json.Converters.StringEnumConverter))] public TextAnchor Align { get; set; }
        [JsonProperty("color")] public string Color { get; set; }
        [JsonProperty("verticalOverflow")] [JsonConverter(typeof(Newtonsoft.Json.Converters.StringEnumConverter))] public VerticalWrapMode VerticalOverflow { get; set; }
        [JsonProperty("fadeIn")] public float FadeIn { get; set; }
    }

    public class CuiImageComponent : ICuiComponent, ICuiColor
    {
        public string Type => "UnityEngine.UI.Image";
        [JsonProperty("sprite")] public string Sprite { get; set; }
        [JsonProperty("material")] public string Material { get; set; }
        [JsonProperty("color")] public string Color { get; set; }
        [JsonProperty("imagetype")] [JsonConverter(typeof(Newtonsoft.Json.Converters.StringEnumConverter))] public UnityEngine.UI.Image.Type ImageType { get; set; }
        [JsonProperty("png")] public string Png { get; set; }
        [JsonProperty("fadeIn")] public float FadeIn { get; set; }
        [JsonProperty("itemid")] public int ItemId { get; set; }
        [JsonProperty("skinid")] public ulong SkinId { get; set; }
    }

    public class CuiRawImageComponent : ICuiComponent, ICuiColor
    {
        public string Type => "UnityEngine.UI.RawImage";
        [JsonProperty("sprite")] public string Sprite { get; set; }
        [JsonProperty("color")] public string Color { get; set; }
        [JsonProperty("material")] public string Material { get; set; }
        [JsonProperty("url")] public string Url { get; set; }
        [JsonProperty("png")] public string Png { get; set; }
        [JsonProperty("fadeIn")] public float FadeIn { get; set; }
    }

    public class CuiButtonComponent : ICuiComponent, ICuiColor
    {
        public string Type => "UnityEngine.UI.Button";
        [JsonProperty("command")] public string Command { get; set; }
        [JsonProperty("close")] public string Close { get; set; }
        [JsonProperty("sprite")] public string Sprite { get; set; }
        [JsonProperty("material")] public string Material { get; set; }
        [JsonProperty("color")] public string Color { get; set; }
        [JsonProperty("imagetype")] [JsonConverter(typeof(Newtonsoft.Json.Converters.StringEnumConverter))] public UnityEngine.UI.Image.Type ImageType { get; set; }
        [JsonProperty("fadeIn")] public float FadeIn { get; set; }
    }

    public class CuiOutlineComponent : ICuiComponent, ICuiColor
    {
        public string Type => "UnityEngine.UI.Outline";
        [JsonProperty("color")] public string Color { get; set; }
        [JsonProperty("distance")] public string Distance { get; set; }
        [JsonProperty("useGraphicAlpha")] public bool UseGraphicAlpha { get; set; }
    }

    public class CuiInputFieldComponent : ICuiComponent, ICuiColor
    {
        public string Type => "UnityEngine.UI.InputField";
        [JsonProperty("text")] public string Text { get; set; } = string.Empty;
        [JsonProperty("fontSize")] public int FontSize { get; set; }
        [JsonProperty("font")] public string Font { get; set; }
        [JsonProperty("align")] [JsonConverter(typeof(Newtonsoft.Json.Converters.StringEnumConverter))] public TextAnchor Align { get; set; }
        [JsonProperty("color")] public string Color { get; set; }
        [JsonProperty("characterLimit")] public int CharsLimit { get; set; }
        [JsonProperty("command")] public string Command { get; set; }
        [JsonProperty("password")] public bool IsPassword { get; set; }
        [JsonProperty("readOnly")] public bool ReadOnly { get; set; }
        [JsonProperty("needsKeyboard")] public bool NeedsKeyboard { get; set; }
        [JsonProperty("lineType")] [JsonConverter(typeof(Newtonsoft.Json.Converters.StringEnumConverter))] public UnityEngine.UI.InputField.LineType LineType { get; set; }
        [JsonProperty("autofocus")] public bool Autofocus { get; set; }
        [JsonProperty("hudMenuInput")] public bool HudMenuInput { get; set; }
    }

    public class CuiCountdownComponent : ICuiComponent
    {
        public string Type => "Countdown";
        [JsonProperty("endTime")] public float EndTime { get; set; }
        [JsonProperty("startTime")] public float StartTime { get; set; }
        [JsonProperty("step")] public float Step { get; set; }
        [JsonProperty("command")] public string Command { get; set; }
        [JsonProperty("fadeIn")] public float FadeIn { get; set; }
    }

    public class CuiNeedsCursorComponent : ICuiComponent
    {
        public string Type => "NeedsCursor";
    }

    public class CuiNeedsKeyboardComponent : ICuiComponent
    {
        public string Type => "NeedsKeyboard";
    }

    public class CuiRectTransformComponent : ICuiComponent
    {
        public string Type => "RectTransform";
        [JsonProperty("anchormin")] public string AnchorMin { get; set; }
        [JsonProperty("anchormax")] public string AnchorMax { get; set; }
        [JsonProperty("offsetmin")] public string OffsetMin { get; set; }
        [JsonProperty("offsetmax")] public string OffsetMax { get; set; }
    }

    public class CuiRectTransform
    {
        public string AnchorMin { get; set; }
        public string AnchorMax { get; set; }
        public string OffsetMin { get; set; }
        public string OffsetMax { get; set; }
    }

    public class CuiElement
    {
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("parent")] public string Parent { get; set; }
        [JsonProperty("destroyUi", NullValueHandling = NullValueHandling.Ignore)] public string DestroyUi { get; set; }
        [JsonProperty("components")] public List<ICuiComponent> Components { get; } = new List<ICuiComponent>();
        [JsonProperty("fadeOut")] public float FadeOut { get; set; }
        [JsonProperty("update", NullValueHandling = NullValueHandling.Ignore)] public bool Update { get; set; }
    }

    public class CuiButton
    {
        public CuiButtonComponent Button { get; } = new CuiButtonComponent();
        public CuiRectTransformComponent RectTransform { get; } = new CuiRectTransformComponent();
        public CuiTextComponent Text { get; } = new CuiTextComponent();
        public float FadeOut { get; set; }
    }

    public class CuiPanel
    {
        public CuiImageComponent Image { get; set; } = new CuiImageComponent();
        public CuiRawImageComponent RawImage { get; set; }
        public CuiRectTransformComponent RectTransform { get; } = new CuiRectTransformComponent();
        public bool CursorEnabled { get; set; }
        public bool KeyboardEnabled { get; set; }
        public float FadeOut { get; set; }
    }

    public class CuiLabel
    {
        public CuiTextComponent Text { get; } = new CuiTextComponent();
        public CuiRectTransformComponent RectTransform { get; } = new CuiRectTransformComponent();
        public float FadeOut { get; set; }
    }

    public class CuiInputField
    {
        public CuiInputFieldComponent InputField { get; } = new CuiInputFieldComponent();
        public CuiRectTransformComponent RectTransform { get; } = new CuiRectTransformComponent();
        public bool CursorEnabled { get; set; }
        public bool KeyboardEnabled { get; set; }
        public float FadeOut { get; set; }
    }

    /// <summary>A list of UI elements sent to a player in one call.</summary>
    public class CuiElementContainer : List<CuiElement>
    {
        public string Add(CuiButton button, string parent = "Hud", string name = null, string destroyUi = null)
        {
            name ??= CuiHelper.GetGuid();
            Add(new CuiElement { Name = name, Parent = parent, FadeOut = button.FadeOut, DestroyUi = destroyUi, Components = { button.Button, button.RectTransform } });
            if (!string.IsNullOrEmpty(button.Text.Text))
            {
                Add(new CuiElement { Parent = name, FadeOut = button.FadeOut, Name = CuiHelper.GetGuid(), Components = { button.Text, new CuiRectTransformComponent() } });
            }
            return name;
        }

        public string Add(CuiLabel label, string parent = "Hud", string name = null, string destroyUi = null)
        {
            name ??= CuiHelper.GetGuid();
            Add(new CuiElement { Name = name, Parent = parent, FadeOut = label.FadeOut, DestroyUi = destroyUi, Components = { label.Text, label.RectTransform } });
            return name;
        }

        public string Add(CuiPanel panel, string parent = "Hud", string name = null, string destroyUi = null)
        {
            name ??= CuiHelper.GetGuid();
            var e = new CuiElement { Name = name, Parent = parent, FadeOut = panel.FadeOut, DestroyUi = destroyUi };
            if (panel.Image != null)
            {
                e.Components.Add(panel.Image);
            }
            if (panel.RawImage != null)
            {
                e.Components.Add(panel.RawImage);
            }
            e.Components.Add(panel.RectTransform);
            if (panel.CursorEnabled)
            {
                e.Components.Add(new CuiNeedsCursorComponent());
            }
            if (panel.KeyboardEnabled)
            {
                e.Components.Add(new CuiNeedsKeyboardComponent());
            }
            Add(e);
            return name;
        }

        public string Add(CuiInputField input, string parent = "Hud", string name = null, string destroyUi = null)
        {
            name ??= CuiHelper.GetGuid();
            var e = new CuiElement { Name = name, Parent = parent, FadeOut = input.FadeOut, DestroyUi = destroyUi, Components = { input.InputField, input.RectTransform } };
            if (input.CursorEnabled)
            {
                e.Components.Add(new CuiNeedsCursorComponent());
            }
            if (input.KeyboardEnabled)
            {
                e.Components.Add(new CuiNeedsKeyboardComponent());
            }
            Add(e);
            return name;
        }

        public string ToJson() => CuiHelper.ToJson(this);
    }

    public static class CuiHelper
    {
        private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            DefaultValueHandling = DefaultValueHandling.Ignore,
            NullValueHandling = NullValueHandling.Ignore
        };

        public static string ToJson(List<CuiElement> elements, bool format = false) =>
            JsonConvert.SerializeObject(elements, format ? Formatting.Indented : Formatting.None, Settings).Replace("\\n", "\n");

        public static List<CuiElement> FromJson(string json) => JsonConvert.DeserializeObject<List<CuiElement>>(json);

        public static string GetGuid() => Guid.NewGuid().ToString().Replace("-", string.Empty);

        public static bool AddUi(BasePlayer player, List<CuiElement> elements) => AddUi(player, ToJson(elements));

        public static bool AddUi(BasePlayer player, string json)
        {
            if (player?.net?.connection == null || BetterRusted.BRServices.World == null)
            {
                return false;
            }
            BetterRusted.BRServices.World.CuiAdd(player.userID, json);
            return true;
        }

        public static bool DestroyUi(BasePlayer player, string elem)
        {
            if (player?.net?.connection == null || BetterRusted.BRServices.World == null)
            {
                return false;
            }
            BetterRusted.BRServices.World.CuiDestroy(player.userID, elem);
            return true;
        }

        public static void SetColor(this ICuiColor elem, Color color) =>
            elem.Color = color.r.ToString(CultureInfo.InvariantCulture) + " " + color.g.ToString(CultureInfo.InvariantCulture) + " " +
                         color.b.ToString(CultureInfo.InvariantCulture) + " " + color.a.ToString(CultureInfo.InvariantCulture);

        public static Color GetColor(this ICuiColor elem)
        {
            var p = (elem.Color ?? "1 1 1 1").Split(' ').Select(s => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 1f).ToArray();
            return new Color(p.Length > 0 ? p[0] : 1, p.Length > 1 ? p[1] : 1, p.Length > 2 ? p[2] : 1, p.Length > 3 ? p[3] : 1);
        }
    }
}
