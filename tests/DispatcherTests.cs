using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using SolidEdgeMcp.AutoEdm;
using Xunit;

namespace SolidEdgeMcp.Tests
{
    /// <summary>O stdin continua atendido com uma ferramenta em andamento; cancelamento; a revisão 2026-07-28.</summary>
    public class DispatcherTests : IDisposable
    {
        private sealed class Sink : StringWriter
        {
            public readonly List<Dictionary<string, object>> Sent = new List<Dictionary<string, object>>();
            public override void WriteLine(string value) { lock (Sent) Sent.Add((Dictionary<string, object>)Json.Parse(value)); }
            public List<Dictionary<string, object>> All() { lock (Sent) return Sent.ToList(); }
            public Dictionary<string, object> ById(int id) { return All().FirstOrDefault(m => m.ContainsKey("id") && id.Equals(m["id"])); }
        }

        private const string Meta = "\"_meta\":{\"io.modelcontextprotocol/protocolVersion\":\"2026-07-28\",\"io.modelcontextprotocol/clientCapabilities\":{}";
        private readonly FakeBridge _b = new FakeBridge();
        private readonly Sink _out = new Sink();
        private readonly Dispatcher _d;
        private readonly Thread _worker;

        public DispatcherTests()
        {
            FakeGuide.Set(Guide.GuideState.Write);
            _d = new Dispatcher(new McpServer(_out, new AutoEdmBridge(_b.Name, () => AddInPresence.Loaded)), TimeSpan.FromMilliseconds(40));
            _worker = new Thread(_d.Run) { IsBackground = true };
            _worker.Start();
        }

        public void Dispose() { _b.Gate.Set(); try { _d.Complete(); } catch { } _worker.Join(5000); _b.Dispose(); WriteGate.Probe = null; FakeGuide.Reset(); }

        private void Post(int id, string method, string prms = "", string extraMeta = "")
        { _d.Post("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"" + method + "\",\"params\":{" + prms + Meta + extraMeta + "}}}"); }

        private void Finish() { _b.Gate.Set(); _d.Complete(); Assert.True(_worker.Join(10000)); }

        private static int Code(Dictionary<string, object> m) { return (int)Json.Obj(m, "error")["code"]; }

        [Fact]
        public void Ping_e_lista_respondem_com_ferramenta_em_andamento()
        {
            Post(1, "tools/list");
            _b.Gate.Reset(); Post(2, "tools/call", "\"name\":\"se_captura\",");
            Assert.True(_b.Entered.Wait(10000));
            Post(3, "tools/list"); Post(4, "server/discover");
            Assert.Null(_out.ById(2));
            Assert.Equal(Json.Arr(Json.Obj(_out.ById(1), "result"), "tools").Length, Json.Arr(Json.Obj(_out.ById(3), "result"), "tools").Length);
            Assert.NotNull(_out.ById(4));
            Finish();
            Assert.NotNull(_out.ById(2));
        }

        [Fact]
        public void Cancelada_na_fila_nunca_chega_ao_SE_e_em_andamento_nao_responde()
        {
            _b.Gate.Reset(); Post(1, "tools/call", "\"name\":\"se_captura\",");
            Assert.True(_b.Entered.Wait(10000));
            Post(2, "tools/call", "\"name\":\"se_criar_eletrodos\",");
            Post(3, "tools/call", "\"name\":\"autoedm_se_status\",");
            foreach (var id in new[] { 1, 2, 99 })
                _d.Post("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/cancelled\",\"params\":{\"requestId\":" + id + "}}");
            Finish();
            Assert.Null(_out.ById(1)); Assert.Null(_out.ById(2)); Assert.NotNull(_out.ById(3));
            Assert.DoesNotContain("se_criar_eletrodos", _b.Tools);
        }

        [Fact]
        public void Progresso_periodico_cresce_e_para_na_resposta()
        {
            _b.Gate.Reset(); Post(1, "tools/call", "\"name\":\"se_captura\",", ",\"progressToken\":\"t\"");
            Assert.True(_b.Entered.Wait(10000));
            Assert.True(SpinWait.SpinUntil(() => _out.All().Count >= 3, 10000));
            Finish(); Thread.Sleep(150);
            var all = _out.All();
            Assert.Equal(1, all.Last()["id"]);
            var n = all.Take(all.Count - 1).Select(m => (int)Json.Obj(m, "params")["progress"]).ToList();
            Assert.Equal(Enumerable.Range(1, n.Count), n);
        }

        [Fact]
        public void Era_nova_sem_handshake()
        {
            Post(1, "server/discover"); Post(2, "tools/list"); Post(3, "tools/call", "\"name\":\"autoedm_se_status\",");
            Post(4, "tools/call", "\"name\":\"nao_existe\","); Post(5, "ping"); Post(6, "tools/call", "\"name\":\"se_status\",\"arguments\":[1],");
            Finish();
            var d = Json.Obj(_out.ById(1), "result");
            Assert.Equal("2026-07-28", Json.Arr(d, "supportedVersions")[0]);
            foreach (var id in new[] { 1, 2, 3 })
            {
                var res = Json.Obj(_out.ById(id), "result");
                Assert.Equal("complete", res["resultType"]);
                Assert.Equal("solid-edge", Json.Str(Json.Obj(Json.Obj(res, "_meta"), "io.modelcontextprotocol/serverInfo"), "name"));
            }
            Assert.Equal("private", Json.Obj(_out.ById(2), "result")["cacheScope"]);
            Assert.Equal(-32602, Code(_out.ById(4))); Assert.Equal(-32601, Code(_out.ById(5)));
            Assert.Equal(true, Json.Obj(_out.ById(6), "result")["isError"]);
        }

        [Theory]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}", -32602)]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\",\"params\":{\"_meta\":{\"io.modelcontextprotocol/protocolVersion\":\"2099-01-01\"}}}", -32022)]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\",\"params\":{\"_meta\":{\"io.modelcontextprotocol/protocolVersion\":\"2026-07-28\"}}}", -32602)]
        [InlineData("{quebrado", -32700)]
        [InlineData("[1]", -32600)]
        public void Pedido_malformado(string line, int code) { _d.Post(line); Finish(); Assert.Equal(code, Code(_out.All().Single())); }

        [Theory]
        [InlineData("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}")]
        [InlineData("{\"jsonrpc\":\"2.0\",\"method\":\"tools/call\",\"params\":{\"name\":\"se_status\"}}")]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":5,\"result\":{}}")]
        public void Sem_resposta_para_notificacao_e_resposta(string line) { _d.Post(line); Finish(); Assert.Empty(_out.All()); }
    }
}
