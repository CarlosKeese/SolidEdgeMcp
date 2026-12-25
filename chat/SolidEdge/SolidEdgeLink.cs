using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SolidEdgeMcp.Guide;

namespace SolidEdgeMcp.Chat.SolidEdge
{
    internal sealed record ToolInfo(string Name, string Title, bool ReadOnly, bool Destructive);
    internal sealed record ActiveDocument(string Name, string Path);

    /// <summary>O que a janela precisa saber do Solid Edge, sem passar pela IA.</summary>
    internal interface ISolidEdge : IDisposable
    {
        GuideState Guide();
        /// <summary>Quem está com a vez neste Solid Edge, ou null.</summary>
        string? Holder();
        /// <summary>Muda quando o usuário troca de documento; barato de ler.</summary>
        string WindowTitle();
        Task<ActiveDocument?> Document();
        Task<IReadOnlyDictionary<string, ToolInfo>> Tools();
    }

    /// <summary>Um SolidEdgeMcp.exe próprio da janela, sempre em somente leitura, para o cabeçalho e a lista de ferramentas.</summary>
    internal sealed class SolidEdgeLink(int sePid, string serverExe) : ISolidEdge
    {
        private readonly SemaphoreSlim _one = new(1, 1);
        private Process? _p;
        private int _id;
        private bool _closed;

        public GuideState Guide() => GuideClient.Ask(sePid);
        public string? Holder() => SeQueue.Holder(sePid);
        public string WindowTitle() { try { using var p = Process.GetProcessById(sePid); return p.MainWindowTitle; } catch { return ""; } }

        public async Task<ActiveDocument?> Document()
        {
            var r = await Request("tools/call", new Dictionary<string, object> { ["name"] = "se_status", ["arguments"] = new Dictionary<string, object>() }, 15000);
            var text = (Json.Arr(r, "content") ?? []).OfType<Dictionary<string, object>>().Select(c => Json.Str(c, "text")).FirstOrDefault();
            if (string.IsNullOrEmpty(text) || Json.Bool(r, "isError", false)) return null;
            try { return Json.Parse(text) is Dictionary<string, object> s && Json.Obj(s, "activeDocument") is { } d ? new ActiveDocument(Json.Str(d, "name", ""), Json.Str(d, "fullName", "")) : null; }
            catch (ArgumentException) { return null; }
        }

        public async Task<IReadOnlyDictionary<string, ToolInfo>> Tools() => ReadTools(await Request("tools/list", new Dictionary<string, object>(), 15000));

        internal static Dictionary<string, ToolInfo> ReadTools(Dictionary<string, object>? result)
        {
            var d = new Dictionary<string, ToolInfo>();
            foreach (var t in (Json.Arr(result, "tools") ?? []).OfType<Dictionary<string, object>>())
            {
                var a = Json.Obj(t, "annotations"); var name = Json.Str(t, "name", "");
                // Sem anotação, vale o pior caso.
                d[name] = new ToolInfo(name, Json.Str(a, "title") ?? Json.Str(t, "title") ?? name, Json.Bool(a, "readOnlyHint", false), Json.Bool(a, "destructiveHint", true));
            }
            return d;
        }

        private async Task<Dictionary<string, object>?> Request(string method, object args, int timeoutMs)
        {
            await _one.WaitAsync();
            try
            {
                if (_closed) return null;
                return await Task.Run(() =>
                {
                    if (_p == null || _p.HasExited) Open(timeoutMs);
                    return Call(method, args, timeoutMs);
                });
            }
            catch (Exception ex) { Log.Warn("chat: " + method + ": " + ex.Message); Close(); return null; }
            finally { _one.Release(); }
        }

        private void Open(int timeoutMs)
        {
            var si = new ProcessStartInfo(serverExe, "--se-pid " + sePid)
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
            si.EnvironmentVariables["SE_MCP_MODE"] = "read";
            _p = Process.Start(si)!;
            _p.ErrorDataReceived += (_, _) => { }; _p.BeginErrorReadLine();
            Call("initialize", new Dictionary<string, object>
            { ["protocolVersion"] = "2025-06-18", ["capabilities"] = new Dictionary<string, object>(), ["clientInfo"] = new Dictionary<string, object> { ["name"] = "janela do chat", ["version"] = Program.ServerVersion } }, timeoutMs);
            Send(new Dictionary<string, object> { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" });
        }

        private Dictionary<string, object>? Call(string method, object args, int timeoutMs)
        {
            int id = ++_id;
            Send(new Dictionary<string, object> { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = args });
            var clock = Stopwatch.StartNew();
            while (true)
            {
                var t = _p!.StandardOutput.ReadLineAsync();
                if (!t.Wait((int)Math.Max(1, timeoutMs - clock.ElapsedMilliseconds))) throw new TimeoutException("o servidor não respondeu"); // Close() descarta a leitura pendente
                if (t.Result == null) throw new EndOfStreamException("o servidor fechou");
                if (Json.Parse(t.Result) is Dictionary<string, object> m && Json.Int(m, "id", 0) == id) return Json.Obj(m, "result");
            }
        }

        private void Send(object o)
        {
            var b = new UTF8Encoding(false).GetBytes(Json.Serialize(o) + "\n");
            _p!.StandardInput.BaseStream.Write(b, 0, b.Length); _p.StandardInput.BaseStream.Flush();
        }

        private void Close() { var p = _p; _p = null; try { if (p is { HasExited: false }) p.Kill(); } catch { } }
        public void Dispose() { _closed = true; Close(); }
    }

    internal enum Decision { Allow, Ask, Deny }

    /// <summary>
    /// O que passa sem perguntar. Só a leitura que o servidor declara como tal; o resto pergunta, inclusive o desconhecido.
    /// A trava do servidor vale por cima: permitir aqui não libera escrita.
    /// </summary>
    internal sealed class ToolPolicy(ISolidEdge se)
    {
        private const string Prefix = "mcp__" + Program.ServerName + "__";
        private readonly HashSet<string> _always = [];
        private IReadOnlyDictionary<string, ToolInfo> _tools = new Dictionary<string, ToolInfo>();

        public static string ShortName(string full) => full.StartsWith(Prefix, StringComparison.Ordinal) ? full.Substring(Prefix.Length) : full;
        public ToolInfo? Info(string full) => _tools.TryGetValue(ShortName(full), out var t) ? t : null;
        public bool Has(string name) => _tools.ContainsKey(name);
        public async Task Refresh() { var t = await se.Tools(); if (t.Count > 0) _tools = t; }

        public async Task<Decision> Decide(string full)
        {
            if (!full.StartsWith(Prefix, StringComparison.Ordinal)) return Decision.Deny;
            if (Info(full) == null) await Refresh(); // as do AutoEDM aparecem quando a ponte sobe
            if (Info(full) is not { } t) return Decision.Ask;
            return t.ReadOnly || _always.Contains(t.Name) ? Decision.Allow : Decision.Ask;
        }

        /// <summary>"Permitir nesta conversa" não vale para o que pode apagar ou trocar qualquer coisa, como se_call.</summary>
        public bool CanRemember(string full) => Info(full) is { Destructive: false };
        public void Remember(string full) { if (CanRemember(full)) _always.Add(ShortName(full)); }
        public void Forget() => _always.Clear();
    }
}
