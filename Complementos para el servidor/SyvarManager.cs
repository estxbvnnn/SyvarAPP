using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Oxide.Core;
using Oxide.Core.Libraries.Covalence;
using Oxide.Core.Plugins;

namespace Oxide.Plugins
{
    [Info("SyvarManager", "estxbvnn", "1.8.1")]
    [Description("Companion para Syvar RCON: configs/data de plugins + métricas (servidor y por jugador) + moderación (mute) por RCON.")]
    public class SyvarManager : CovalencePlugin
    {
        private string ConfigDir => Interface.Oxide.ConfigDirectory;
        private string DataDir => Interface.Oxide.DataDirectory;

        private int _perfReqId = 1;

        // steamid -> instante (Unix ms) en que caduca el mute. 0 = permanente.
        private Dictionary<string, long> _muted = new Dictionary<string, long>();

        private void OnServerInitialized()
        {
            // Pide a cada cliente su reporte de rendimiento en formato "rcon":
            // el servidor lo reemite por RCON nativamente (RCon.Broadcast ClientPerf).
            timer.Every(8f, RequestPlayerPerf);
            try { _muted = Interface.Oxide.DataFileSystem.ReadObject<Dictionary<string, long>>("SyvarMuted") ?? new Dictionary<string, long>(); }
            catch { _muted = new Dictionary<string, long>(); }
        }

        // ---- Moderación: silenciar el chat de un jugador ----

        private static long NowMs() => (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;

        private bool IsMuted(string steamid)
        {
            if (!_muted.TryGetValue(steamid, out var until)) return false;
            if (until != 0 && NowMs() > until)
            {
                _muted.Remove(steamid);
                SaveMuted();
                return false;
            }
            return true;
        }

        private void SaveMuted()
        {
            try { Interface.Oxide.DataFileSystem.WriteObject("SyvarMuted", _muted); } catch { }
        }

        // Cancela el chat de los jugadores silenciados (hook nativo de Rust).
        private object OnPlayerChat(BasePlayer player, string message)
        {
            if (player == null) return null;
            if (IsMuted(player.UserIDString))
            {
                player.ChatMessage("Estás silenciado por un administrador.");
                return false; // cualquier valor no-nulo cancela el mensaje
            }
            return null;
        }

        // syvar.mute <steamid> [minutos]  (0 o sin valor = permanente)
        [Command("syvar.mute")]
        private void CmdMute(IPlayer player, string command, string[] args)
        {
            if (!player.IsServer && !player.IsAdmin) return; // solo RCON, consola o admins
            if (args.Length < 1) { player.Reply(Err("uso: syvar.mute <steamid> [minutos]")); return; }
            long until = 0;
            if (args.Length >= 2 && int.TryParse(args[1], out var mins) && mins > 0)
                until = NowMs() + (long)mins * 60000L;
            _muted[args[0]] = until;
            SaveMuted();
            player.Reply(new JObject { ["t"] = "mute", ["ok"] = true, ["steamid"] = args[0], ["until"] = until }.ToString(Formatting.None));
        }

        // syvar.unmute <steamid>
        [Command("syvar.unmute")]
        private void CmdUnmute(IPlayer player, string command, string[] args)
        {
            if (!player.IsServer && !player.IsAdmin) return; // solo RCON, consola o admins
            if (args.Length < 1) { player.Reply(Err("uso: syvar.unmute <steamid>")); return; }
            _muted.Remove(args[0]);
            SaveMuted();
            player.Reply(new JObject { ["t"] = "unmute", ["ok"] = true, ["steamid"] = args[0] }.ToString(Formatting.None));
        }

        // syvar.muted -> {"t":"muted","items":[{"steamid":..,"until":..},...]}
        [Command("syvar.muted")]
        private void CmdMuted(IPlayer player, string command, string[] args)
        {
            if (!player.IsServer && !player.IsAdmin) return; // solo RCON, consola o admins
            var arr = new JArray();
            foreach (var kv in _muted)
            {
                if (kv.Value != 0 && NowMs() > kv.Value) continue; // ignora caducados
                arr.Add(new JObject { ["steamid"] = kv.Key, ["until"] = kv.Value });
            }
            player.Reply(new JObject { ["t"] = "muted", ["items"] = arr }.ToString(Formatting.None));
        }

        private void RequestPlayerPerf()
        {
            var id = _perfReqId++;
            foreach (var p in BasePlayer.activePlayerList)
            {
                if (p == null || !p.IsConnected) continue;
                try { p.ClientRPC(RpcTarget.Player("GetPerformanceReport", p.Connection), "rcon", id); }
                catch { }
            }
        }

        // Lista los .json de config (plano) y data (recursivo) -> {"t":"files","config":[...],"data":[...]}
        [Command("syvar.files")]
        private void CmdFiles(IPlayer player, string command, string[] args)
        {
            if (!player.IsServer && !player.IsAdmin) return; // solo RCON, consola o admins
            try
            {
                var o = new JObject
                {
                    ["t"] = "files",
                    ["config"] = ListJson(ConfigDir, SearchOption.TopDirectoryOnly),
                    ["data"] = ListJson(DataDir, SearchOption.AllDirectories),
                };
                player.Reply(o.ToString(Formatting.None));
            }
            catch (Exception e) { player.Reply(Err(e.Message)); }
        }

        // Lee un archivo -> {"t":"read","kind":..,"name":..,"content":{...}}
        [Command("syvar.read")]
        private void CmdRead(IPlayer player, string command, string[] args)
        {
            if (!player.IsServer && !player.IsAdmin) return; // solo RCON, consola o admins
            if (args.Length < 2) { player.Reply(Err("uso: syvar.read <config|data> <nombre>")); return; }
            try
            {
                var path = Resolve(args[0], args[1]);
                if (path == null) { player.Reply(Err("ruta no válida")); return; }
                if (!File.Exists(path)) { player.Reply(Err("no encontrado: " + args[1])); return; }
                var o = new JObject
                {
                    ["t"] = "read",
                    ["kind"] = args[0],
                    ["name"] = args[1],
                    ["content"] = JToken.Parse(File.ReadAllText(path)),
                };
                player.Reply(o.ToString(Formatting.None));
            }
            catch (Exception e) { player.Reply(Err(e.Message)); }
        }

        // Escribe (Base64 del JSON) -> {"t":"write","ok":true,...}. Si es config, recarga el plugin.
        [Command("syvar.write")]
        private void CmdWrite(IPlayer player, string command, string[] args)
        {
            if (!player.IsServer && !player.IsAdmin) return; // solo RCON, consola o admins
            if (args.Length < 3) { player.Reply(Err("uso: syvar.write <config|data> <nombre> <base64>")); return; }
            try
            {
                var path = Resolve(args[0], args[1]);
                if (path == null) { player.Reply(Err("ruta no válida")); return; }
                var json = Encoding.UTF8.GetString(Convert.FromBase64String(args[2]));
                JToken.Parse(json); // valida
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, json);
                string reloaded = null;
                if (args[0] == "config")
                {
                    // El nombre del archivo de config NO siempre coincide con el nombre
                    // que espera oxide.reload (que es el del .cs / Plugin.Name). Buscamos
                    // el plugin CARGADO cuyo Name o Title coincide y recargamos ESE exacto.
                    var fileName = Path.GetFileNameWithoutExtension(path);
                    reloaded = FindLoadedPluginName(fileName) ?? fileName;
                    server.Command("oxide.reload", reloaded);
                }
                var o = new JObject { ["t"] = "write", ["ok"] = true, ["kind"] = args[0], ["name"] = args[1] };
                if (reloaded != null) o["reloaded"] = reloaded;
                player.Reply(o.ToString(Formatting.None));
            }
            catch (Exception e) { player.Reply(Err(e.Message)); }
        }

        // Métricas finas de rendimiento desde Performance.current -> {"t":"perf", <campos numéricos>}
        [Command("syvar.perf")]
        private void CmdPerf(IPlayer player, string command, string[] args)
        {
            if (!player.IsServer && !player.IsAdmin) return; // solo RCON, consola o admins
            var o = new JObject { ["t"] = "perf" };
            try
            {
                var perfType = Type.GetType("Performance, Assembly-CSharp");
                object cur = null;
                if (perfType != null)
                {
                    var fld = perfType.GetField("current", BindingFlags.Public | BindingFlags.Static);
                    if (fld != null) cur = fld.GetValue(null);
                    if (cur == null)
                    {
                        var prop = perfType.GetProperty("current", BindingFlags.Public | BindingFlags.Static);
                        if (prop != null) cur = prop.GetValue(null);
                    }
                }
                if (cur != null)
                {
                    foreach (var f in cur.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
                        AddNumeric(o, f.Name, f.GetValue(cur));
                    foreach (var p in cur.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                    {
                        try { if (p.GetIndexParameters().Length == 0) AddNumeric(o, p.Name, p.GetValue(cur)); }
                        catch { }
                    }
                }
            }
            catch (Exception e) { o["warn"] = e.Message; }
            player.Reply(o.ToString(Formatting.None));
        }

        // Posiciones de los jugadores para el mapa en vivo
        // -> {"t":"positions","world":..,"seed":..,"players":[{id,name,x,z,y,hp,sleeping,dead},...]}
        [Command("syvar.positions")]
        private void CmdPositions(IPlayer player, string command, string[] args)
        {
            if (!player.IsServer && !player.IsAdmin) return; // solo RCON, consola o admins
            try
            {
                var arr = new JArray();
                foreach (var p in BasePlayer.activePlayerList)
                {
                    if (p == null) continue;
                    arr.Add(PlayerPosJson(p, false));
                }
                foreach (var p in BasePlayer.sleepingPlayerList)
                {
                    if (p == null) continue;
                    arr.Add(PlayerPosJson(p, true));
                }
                var o = new JObject
                {
                    ["t"] = "positions",
                    ["world"] = (int)World.Size,
                    ["seed"] = (long)World.Seed,
                    ["players"] = arr,
                };
                player.Reply(o.ToString(Formatting.None));
            }
            catch (Exception e) { player.Reply(Err(e.Message)); }
        }

        // Mapa de alturas del terreno para el mapa 3D. Muestrea una rejilla res x res.
        // -> {"t":"heightmap","res":N,"world":S,"min":..,"max":..,"heights":[ints...]}
        // heights[z*res + x], con z=0 al SUR (-Z) y x=0 al OESTE (-X).
        [Command("syvar.heightmap")]
        private void CmdHeightmap(IPlayer player, string command, string[] args)
        {
            if (!player.IsServer && !player.IsAdmin) return; // solo RCON, consola o admins
            try
            {
                int res = 128;
                if (args.Length >= 1 && int.TryParse(args[0], out var r))
                    res = Math.Max(16, Math.Min(200, r));

                var hm = TerrainMeta.HeightMap;
                if (hm == null) { player.Reply(Err("sin heightmap")); return; }

                float size = World.Size;
                float half = size * 0.5f;
                var heights = new JArray();
                int min = int.MaxValue, max = int.MinValue;
                for (int z = 0; z < res; z++)
                {
                    float wz = -half + (z / (float)(res - 1)) * size;
                    for (int x = 0; x < res; x++)
                    {
                        float wx = -half + (x / (float)(res - 1)) * size;
                        int h = (int)Math.Round(hm.GetHeight(new UnityEngine.Vector3(wx, 0f, wz)));
                        if (h < min) min = h;
                        if (h > max) max = h;
                        heights.Add(h);
                    }
                }
                var o = new JObject
                {
                    ["t"] = "heightmap",
                    ["res"] = res,
                    ["world"] = (int)size,
                    ["min"] = min,
                    ["max"] = max,
                    ["heights"] = heights,
                };
                player.Reply(o.ToString(Formatting.None));
            }
            catch (Exception e) { player.Reply(Err(e.Message)); }
        }

        // Lista de monumentos del mapa (cualquier mapa, incl. custom) para el mapa en vivo.
        // -> {"t":"monuments","items":[{name,x,z},...]}
        [Command("syvar.monuments")]
        private void CmdMonuments(IPlayer player, string command, string[] args)
        {
            if (!player.IsServer && !player.IsAdmin) return; // solo RCON, consola o admins
            try
            {
                var arr = new JArray();
                var path = TerrainMeta.Path;
                if (path != null && path.Monuments != null)
                {
                    foreach (var m in path.Monuments)
                    {
                        if (m == null) continue;
                        var pos = m.transform.position;
                        var size = m.Bounds.size; // huella + altura del monumento (espacio local)
                        var yaw = m.transform.rotation.eulerAngles.y;
                        arr.Add(new JObject
                        {
                            ["name"] = MonumentName(m),
                            ["x"] = (float)Math.Round(pos.x, 1),
                            ["z"] = (float)Math.Round(pos.z, 1),
                            ["sx"] = (float)Math.Round(size.x, 1),
                            ["sy"] = (float)Math.Round(size.y, 1),
                            ["sz"] = (float)Math.Round(size.z, 1),
                            ["rot"] = (float)Math.Round(yaw, 1),
                        });
                    }
                }
                var o = new JObject { ["t"] = "monuments", ["items"] = arr };
                player.Reply(o.ToString(Formatting.None));
            }
            catch (Exception e) { player.Reply(Err(e.Message)); }
        }

        private static string MonumentName(MonumentInfo m)
        {
            try
            {
                if (m.displayPhrase != null && !string.IsNullOrEmpty(m.displayPhrase.english))
                    return m.displayPhrase.english.Trim();
            }
            catch { }
            // Respaldo: limpia el nombre del prefab (p.ej. "launch_site_1" -> "Launch Site 1").
            var n = m.name ?? "";
            var slash = n.LastIndexOf('/');
            if (slash >= 0) n = n.Substring(slash + 1);
            n = n.Replace(".prefab", "").Replace('_', ' ').Trim();
            return n;
        }

        private static JObject PlayerPosJson(BasePlayer p, bool sleeping)
        {
            var pos = p.transform.position;
            return new JObject
            {
                ["id"] = p.UserIDString,
                ["name"] = p.displayName ?? "",
                ["x"] = (float)Math.Round(pos.x, 1),
                ["y"] = (float)Math.Round(pos.y, 1),
                ["z"] = (float)Math.Round(pos.z, 1),
                ["hp"] = (int)Math.Round(Math.Max(0f, p.health)),
                ["sleeping"] = sleeping,
                ["dead"] = p.IsDead(),
            };
        }

        private static void AddNumeric(JObject o, string name, object v)
        {
            if (v is float f) o[name] = f;
            else if (v is double d) o[name] = d;
            else if (v is int i) o[name] = i;
            else if (v is long l) o[name] = l;
            else if (v is uint ui) o[name] = ui;
            else if (v is ulong ul) o[name] = ul;
            else if (v is short s) o[name] = s;
            else if (v is byte b) o[name] = b;
        }

        private JArray ListJson(string dir, SearchOption opt)
        {
            var a = new JArray();
            if (!Directory.Exists(dir)) return a;
            foreach (var f in Directory.GetFiles(dir, "*.json", opt))
            {
                var rel = f.Substring(dir.Length).TrimStart('\\', '/');
                rel = rel.Substring(0, rel.Length - 5).Replace('\\', '/'); // quita ".json"
                a.Add(rel);
            }
            return a;
        }

        private string Resolve(string kind, string name)
        {
            if (name.Contains("..")) return null; // anti path-traversal
            var dir = kind == "data" ? DataDir : ConfigDir;
            var safe = name.Replace('/', Path.DirectorySeparatorChar);
            return Path.Combine(dir, safe + ".json");
        }

        // Busca entre los plugins CARGADOS el que corresponde al archivo de config
        // (comparando por Name o Title normalizados) y devuelve su Name exacto, que es
        // lo que oxide.reload necesita. Devuelve null si no hay ninguno cargado que cuadre.
        private string FindLoadedPluginName(string configFileName)
        {
            var target = NormName(configFileName);
            if (target.Length == 0) return null;
            try
            {
                foreach (var pl in Interface.Oxide.RootPluginManager.GetPlugins())
                {
                    if (pl == null) continue;
                    if (NormName(pl.Name) == target) return pl.Name;
                    try { if (!string.IsNullOrEmpty(pl.Title) && NormName(pl.Title) == target) return pl.Name; }
                    catch { }
                }
            }
            catch { }
            return null;
        }

        private static string NormName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder();
            foreach (var c in s.ToLowerInvariant())
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            return sb.ToString();
        }

        private static string Err(string m) =>
            new JObject { ["t"] = "error", ["error"] = m }.ToString(Formatting.None);
    }
}
