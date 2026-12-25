using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SolidEdgeMcp.Chat.Engine
{
    /// <summary>Pedido de confirmação: a ferramenta que a IA quer usar, com os argumentos.</summary>
    internal sealed record ConfirmRequest(string ToolUseId, string Tool, Dictionary<string, object> Input);
    internal sealed record ConfirmAnswer(bool Allow, string Message = "");

    /// <summary>
    /// SolidEdgeMcp.Chat.exe --confirmar PIPE: servidor MCP mínimo, aberto pelo motor (--permission-prompt-tool, o caminho documentado).
    /// Leva cada pedido à janela e devolve a resposta. Qualquer falha no caminho vira recusa.
    /// </summary>
    internal static class ConfirmServer
    {
        public const string Arg = "--confirmar", Server = "janela", Tool = "confirmar";

        public static int Run(string pipe)
        {
            var input = StdIo.Open(StdIo.STD_INPUT_HANDLE, FileAccess.Read, "stdin");
            var output = StdIo.Open(StdIo.STD_OUTPUT_HANDLE, FileAccess.Write, "stdout");
            using var reader = new StreamReader(input, new UTF8Encoding(false));
            void Out(object o)
            {
                var b = new UTF8Encoding(false).GetBytes(Json.Serialize(o) + "\n");
                lock (output) { output.Write(b, 0, b.Length); output.Flush(); }
            }
            while (reader.ReadLine() is { } line)
            {
                if (Json.Parse(line) is not Dictionary<string, object> m || !m.TryGetValue("id", out var id)) continue;
                if (Json.Str(m, "method") == "tools/call")
                    Task.Run(() => Out(Reply(id, Content(Json.Serialize(Ask(pipe, Json.Obj(Json.Obj(m, "params"), "arguments"))))))); // podem vir dois ao mesmo tempo
                else Out(Handle(m, id));
            }
            return 0;
        }

        internal static Dictionary<string, object> Handle(Dictionary<string, object> m, object id) => Json.Str(m, "method") switch
        {
            "initialize" => Reply(id, new Dictionary<string, object>
            {
                ["protocolVersion"] = Json.Str(Json.Obj(m, "params"), "protocolVersion", "2025-06-18"),
                ["capabilities"] = new Dictionary<string, object> { ["tools"] = new Dictionary<string, object>() },
                ["serverInfo"] = new Dictionary<string, object> { ["name"] = Server, ["version"] = Program.ServerVersion }
            }),
            "tools/list" => Reply(id, new Dictionary<string, object>
            {
                ["tools"] = new object[] { new Dictionary<string, object>
                {
                    ["name"] = Tool, ["description"] = "Pergunta ao usuário, na janela do chat, se a operação pode ser feita.",
                    ["inputSchema"] = Json.Parse("{\"type\":\"object\",\"properties\":{\"tool_name\":{\"type\":\"string\"},\"input\":{\"type\":\"object\"},\"tool_use_id\":{\"type\":\"string\"}},\"required\":[\"tool_name\",\"input\"]}")
                } }
            }),
            "ping" => Reply(id, new Dictionary<string, object>()),
            _ => new Dictionary<string, object> { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new Dictionary<string, object> { ["code"] = -32601, ["message"] = "não suportado" } }
        };

        internal static Dictionary<string, object> Ask(string pipe, Dictionary<string, object>? args)
        {
            try
            {
                using var c = new NamedPipeClientStream(".", pipe, PipeDirection.InOut);
                c.Connect(5000);
                var w = new StreamWriter(c, new UTF8Encoding(false)) { AutoFlush = true };
                w.WriteLine(Json.Serialize(args));
                var answer = new StreamReader(c, new UTF8Encoding(false)).ReadLine();
                if (answer != null && Json.Parse(answer) is Dictionary<string, object> a)
                {
                    // Os argumentos voltam como vieram: a janela aprova ou nega, não reescreve.
                    if (Json.Bool(a, "allow", false)) return new Dictionary<string, object> { ["behavior"] = "allow", ["updatedInput"] = Json.Obj(args, "input") ?? new Dictionary<string, object>() };
                    return Deny(Json.Str(a, "message", "Negado."));
                }
            }
            catch (Exception ex) { Log.Warn("chat: confirmação: " + ex.Message); }
            return Deny("A janela do chat não respondeu; a operação não foi feita.");
        }

        private static Dictionary<string, object> Deny(string why) => new() { ["behavior"] = "deny", ["message"] = why };
        private static Dictionary<string, object> Reply(object id, object result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };
        private static Dictionary<string, object> Content(string text) => new() { ["content"] = new object[] { new Dictionary<string, object> { ["type"] = "text", ["text"] = text } } };
    }

    /// <summary>Lado da janela: um pipe de nome sorteado, só para esta conversa. Cada pedido é uma conexão.</summary>
    internal sealed class ConfirmPipe : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly Func<ConfirmRequest, Task<ConfirmAnswer>> _ask;
        public string Name { get; } = "SolidEdgeMcp.Chat." + Guid.NewGuid().ToString("N");

        public ConfirmPipe(Func<ConfirmRequest, Task<ConfirmAnswer>> ask) { _ask = ask; Listen(); }

        private void Listen() => Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                var s = new NamedPipeServerStream(Name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                try { await s.WaitForConnectionAsync(_stop.Token); }
                catch { s.Dispose(); if (_stop.IsCancellationRequested) return; continue; }
                _ = Serve(s);
            }
        });

        private async Task Serve(NamedPipeServerStream s)
        {
            using (s)
                try
                {
                    var line = await new StreamReader(s, new UTF8Encoding(false)).ReadLineAsync();
                    var a = line == null ? null : Json.Parse(line) as Dictionary<string, object>;
                    var tool = Json.Str(a, "tool_name");
                    var answer = tool == null ? new ConfirmAnswer(false, "Pedido ilegível.")
                        : await _ask(new ConfirmRequest(Json.Str(a, "tool_use_id", ""), tool, Json.Obj(a, "input") ?? new Dictionary<string, object>()));
                    var w = new StreamWriter(s, new UTF8Encoding(false)) { AutoFlush = true };
                    await w.WriteLineAsync(Json.Serialize(new Dictionary<string, object> { ["allow"] = answer.Allow, ["message"] = answer.Message }));
                    s.WaitForPipeDrain();
                }
                catch (Exception ex) { Log.Warn("chat: pipe de confirmação: " + ex.Message); }
        }

        public void Dispose()
        {
            // Se uma conexão termina neste instante, o .NET Framework tenta cancelar uma espera já fechada e lança.
            try { _stop.Cancel(); } catch (AggregateException ex) { Log.Warn("chat: ao fechar o canal: " + ex.InnerException?.Message); }
        }
    }
}
