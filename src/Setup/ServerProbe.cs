using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SolidEdgeMcp.Setup
{
    /// <summary>Sobe o servidor como o programa de IA faria, com o comando e as variáveis gravados, e pergunta o se_status.</summary>
    internal static class ServerProbe
    {
        public static string Run(ServerEntry e, int timeoutMs = 40000)
        {
            var si = new ProcessStartInfo(e.Command, string.Join(" ", e.Args.Select(Cli.Quote)))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            foreach (var v in e.Env) si.EnvironmentVariables[v.Key] = v.Value;
            using (var p = new Process { StartInfo = si })
            {
                try { p.Start(); } catch (Exception ex) { return "NÃO FUNCIONA: não consegui abrir " + e.Command + " (" + ex.Message + ")"; }
                try
                {
                    p.ErrorDataReceived += (s, a) => { }; p.BeginErrorReadLine();
                    var clock = Stopwatch.StartNew();
                    Send(p, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\",\"capabilities\":{},\"clientInfo\":{\"name\":\"teste-configurador\",\"version\":\"1\"}}}");
                    var init = Reply(p, 1, timeoutMs);
                    if (init == null) return "NÃO FUNCIONA: o servidor abriu, mas não respondeu.";
                    var version = Json.Str(Json.Obj(Json.Obj(init, "result"), "serverInfo"), "version", "?");
                    Send(p, "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
                    Send(p, "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"se_status\",\"arguments\":{}}}");
                    var r = Reply(p, 2, Math.Max(1000, timeoutMs - (int)clock.ElapsedMilliseconds));
                    if (r == null) return "O servidor " + version + " respondeu, mas o Solid Edge não. Feche a caixa de diálogo que estiver aberta nele e tente de novo.";
                    return Describe(version, Json.Obj(r, "result"));
                }
                catch (Exception ex) { return "NÃO FUNCIONA: " + ex.Message; }
                finally { try { p.StandardInput.Close(); if (!p.WaitForExit(3000)) p.Kill(); } catch { } } // é nosso filho
            }
        }

        internal static string Describe(string version, Dictionary<string, object> result)
        {
            var content = Json.Arr(result, "content");
            var text = content == null || content.Length == 0 ? "" : Json.Str(content[0] as Dictionary<string, object>, "text", "");
            Dictionary<string, object> s = null;
            try { s = Json.Parse(text) as Dictionary<string, object>; } catch { }
            if (s == null || !Json.Bool(s, "connected", false)) return "O servidor " + version + " funciona. O Solid Edge não: " + (s == null ? text : Json.Str(s, "error", text));
            var doc = Json.Obj(s, "activeDocument");
            return "FUNCIONA. Servidor " + version + ", Solid Edge " + Json.Str(s, "seVersion", "?") + (doc == null ? "" : ", documento " + Json.Str(doc, "name", "?")) + ".\n"
                 + (Json.Bool(s, "writeAllowed", false) ? "Neste momento a IA pode alterar." : "Neste momento a IA só lê.");
        }

        private static void Send(Process p, string line)
        {
            var b = new UTF8Encoding(false).GetBytes(line + "\n");
            p.StandardInput.BaseStream.Write(b, 0, b.Length); p.StandardInput.BaseStream.Flush();
        }

        private static Dictionary<string, object> Reply(Process p, int id, int timeoutMs)
        {
            var clock = Stopwatch.StartNew();
            while (true)
            {
                Task<string> t = p.StandardOutput.ReadLineAsync();
                if (!t.Wait((int)Math.Max(1, timeoutMs - clock.ElapsedMilliseconds)) || t.Result == null) return null;
                var m = Json.Parse(t.Result) as Dictionary<string, object>;
                if (Json.Int(m, "id", 0) == id) return m;
            }
        }
    }
}
