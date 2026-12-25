using System;
using System.Collections.Generic;
using System.Linq;

namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } } // "record" no .NET Framework

namespace SolidEdgeMcp.Chat.Engine
{
    /// <summary>O que um motor de conversa conta à janela. Nenhum tipo daqui é específico de um provedor.</summary>
    internal abstract record ChatEvent;
    internal sealed record Ready(string SessionId, string Model, bool SolidEdgeConnected) : ChatEvent;
    internal sealed record TextDelta(string Text) : ChatEvent;
    /// <summary>Texto completo de um trecho; substitui os pedaços já recebidos.</summary>
    internal sealed record TextDone(string Text) : ChatEvent;
    internal sealed record ToolStarted(string Id, string Name, string InputJson) : ChatEvent;
    internal sealed record ToolFinished(string Id, bool IsError, string Text) : ChatEvent;
    internal sealed record TurnEnded(bool IsError, string Error, bool LoginNeeded) : ChatEvent;
    /// <summary>Quanto do plano já foi usado (0 a 1), quando o motor informa.</summary>
    internal sealed record PlanUsage(double? FiveHours, double? SevenDays) : ChatEvent;
    internal sealed record EngineExited(string Error) : ChatEvent;

    internal interface IChatEngine : IDisposable
    {
        event Action<ChatEvent> Event;
        bool Running { get; }
        /// <summary>O que o usuário digita no terminal para entrar de novo na conta.</summary>
        string LoginCommand { get; }
        /// <param name="resume">Conversa a retomar, ou null para uma nova.</param>
        void Start(string? resume);
        void Send(string text);
        /// <summary>Para a resposta. O que já começou no Solid Edge vai até o fim.</summary>
        void Stop();
    }

    /// <summary>Uma linha do stream-json do Claude Code vira zero ou mais eventos. O que não se conhece é ignorado.</summary>
    internal static class StreamJson
    {
        /// <summary>Uma linha em formato inesperado não pode parar a leitura das seguintes.</summary>
        public static IReadOnlyList<ChatEvent> Parse(string line)
        {
            try { return Read(line).ToList(); }
            catch (Exception ex) { Log.Warn("chat: linha do motor em formato inesperado: " + ex.Message); return []; }
        }

        private static IEnumerable<ChatEvent> Read(string line)
        {
            Dictionary<string, object>? e;
            try { e = Json.Parse(line) as Dictionary<string, object>; } catch { yield break; }
            if (e == null) yield break;
            switch (Json.Str(e, "type"))
            {
                case "system" when Json.Str(e, "subtype") == "init":
                    var ok = (Json.Arr(e, "mcp_servers") ?? []).OfType<Dictionary<string, object>>()
                        .Any(s => Json.Str(s, "name") == Program.ServerName && Json.Str(s, "status") is "connected" or "pending");
                    yield return new Ready(Json.Str(e, "session_id", ""), Json.Str(e, "model", ""), ok);
                    break;

                case "stream_event":
                    var ev = Json.Obj(e, "event");
                    var delta = Json.Obj(ev, "delta");
                    if (Json.Str(ev, "type") == "content_block_delta" && Json.Str(delta, "type") == "text_delta") yield return new TextDelta(Json.Str(delta, "text", ""));
                    break;

                case "assistant":
                    if (Json.Str(Json.Obj(e, "message"), "model") == "<synthetic>") break; // aviso do motor: vem de novo no "result"
                    foreach (var b in Blocks(e))
                        if (Json.Str(b, "type") == "text") yield return new TextDone(Json.Str(b, "text", ""));
                        else if (Json.Str(b, "type") == "tool_use")
                            yield return new ToolStarted(Json.Str(b, "id", ""), Json.Str(b, "name", ""), Json.Serialize(b.TryGetValue("input", out var input) ? input : null, true));
                    break;

                case "user":
                    foreach (var b in Blocks(e).Where(b => Json.Str(b, "type") == "tool_result"))
                        yield return new ToolFinished(Json.Str(b, "tool_use_id", ""), Json.Bool(b, "is_error", false), ResultText(b));
                    break;

                case "rate_limit_event":
                    var w = Json.Obj(Json.Obj(e, "rate_limit_info"), "unifiedWindows");
                    if (w != null) yield return new PlanUsage(Json.Num(Json.Obj(w, "five_hour"), "utilization"), Json.Num(Json.Obj(w, "seven_day"), "utilization"));
                    break;

                case "result":
                    var bad = Json.Bool(e, "is_error", false);
                    var why = bad ? Json.Str(e, "result") ?? string.Join("\n", Json.Arr(e, "errors") ?? []) : "";
                    yield return new TurnEnded(bad, why, bad && IsLogin(why));
                    break;
            }
        }

        /// <summary>O motor sobe sem erro com o login vencido; a falha só aparece na primeira resposta, neste texto.</summary>
        internal static bool IsLogin(string error)
            => new[] { "claude auth login", "/login", "Failed to authenticate", "Not logged in", "authentication_error" }.Any(s => error.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0);

        /// <summary>A conversa a retomar não existe mais. Qualquer outra falha ao retomar não é motivo para esquecê-la.</summary>
        internal static bool IsGone(string error) => error.IndexOf("No conversation found", StringComparison.OrdinalIgnoreCase) >= 0;

        private static IEnumerable<Dictionary<string, object>> Blocks(Dictionary<string, object> e)
            => Json.Obj(e, "message") is { } m && m.TryGetValue("content", out var c) && c is object[] a ? a.OfType<Dictionary<string, object>>() : [];

        private static string ResultText(Dictionary<string, object> block)
        {
            if (!block.TryGetValue("content", out var c) || c == null) return "";
            if (c is string s) return s;
            return string.Join("\n", (Json.Arr(block, "content") ?? []).OfType<Dictionary<string, object>>()
                .Select(x => Json.Str(x, "type") == "text" ? Json.Str(x, "text", "") : "[" + (Json.Str(x, "type") == "image" ? "imagem" : Json.Str(x, "type")) + "]"));
        }
    }
}
