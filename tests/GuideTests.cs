using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading.Tasks;
using SolidEdgeMcp.AutoEdm;
using SolidEdgeMcp.Guide;
using Xunit;

namespace SolidEdgeMcp.Tests
{
    internal static class FakeGuide
    {
        public static void Set(GuideState s) { WriteGate.Guide = () => s; WriteGate.GuideOf = pid => s; McpServer.SolidEdgePid = () => Process.GetCurrentProcess().Id; Tools.ChangeCheck.AppOf = pid => null; }
        public static void Reset() { WriteGate.Guide = null; WriteGate.GuideOf = GuideClient.Ask; McpServer.SolidEdgePid = McpServer.ConnectedPid; Tools.ChangeCheck.AppOf = Tools.ChangeCheck.HostApp; }
    }

    /// <summary>A guia MCP: o pipe de verdade (GuideHost do add-in × GuideClient) e cada linha da tabela da trava.</summary>
    public class GuideTests : IDisposable
    {
        private static readonly int Me = Process.GetCurrentProcess().Id;
        private readonly StringWriter _out = new StringWriter();

        public GuideTests() { Config.AllowWrite = true; }
        public void Dispose() { Config.AllowWrite = false; WriteGate.Probe = null; FakeGuide.Reset(); }

        private static GuideHost Host(GuideMode m) { return new GuideHost(GuideProtocol.PipeFor(Me), "1.2.3", m, null); }

        // ---------------------------------------------------------------- pipe

        [Fact]
        public void Estado_segue_o_botao_na_hora()
        {
            using (var h = Host(GuideMode.Off))
            {
                Assert.Equal(GuideState.Off, GuideClient.Ask(Me));
                h.Mode = GuideMode.Read; Assert.Equal(GuideState.Read, GuideClient.Ask(Me));
                h.Mode = GuideMode.Write; Assert.Equal(GuideState.Write, GuideClient.Ask(Me));
                h.Mode = GuideMode.Off; Assert.Equal(GuideState.Off, GuideClient.Ask(Me));
            }
            Assert.Equal(GuideState.NotLoaded, GuideClient.Ask(Me)); // add-in descarregado
        }

        [Fact]
        public void Varios_clientes_ao_mesmo_tempo()
        {
            // Threads próprias: Task.Run bloqueado esgota o pool, que o GuideHost também usa neste processo.
            var got = new GuideState[12];
            using (Host(GuideMode.Read))
            {
                var ts = Enumerable.Range(0, got.Length).Select(i => new System.Threading.Thread(() => got[i] = GuideClient.Ask(Me))).ToList();
                ts.ForEach(t => t.Start()); ts.ForEach(t => t.Join());
            }
            Assert.All(got, s => Assert.Equal(GuideState.Read, s));
        }

        [Fact]
        public void Nada_que_o_cliente_mande_muda_o_modo_nem_prende_a_guia()
        {
            using (var h = Host(GuideMode.Read))
            {
                using (var c = new NamedPipeClientStream(".", GuideProtocol.PipeFor(Me), PipeDirection.InOut))
                {
                    c.Connect(2000);
                    var b = System.Text.Encoding.UTF8.GetBytes(GuideProtocol.Line(GuideMode.Write, "9") + "\n");
                    try { c.Write(b, 0, b.Length); } catch (IOException) { } // a guia não lê e derruba quem insiste
                    System.Threading.Thread.Sleep(50);
                    Assert.Equal(GuideMode.Read, h.Mode);
                    // conectado e calado: a guia o larga e atende o próximo
                }
                using (var idle = new NamedPipeClientStream(".", GuideProtocol.PipeFor(Me), PipeDirection.InOut))
                {
                    idle.Connect(2000);
                    System.Threading.Thread.Sleep(1300);
                    Assert.Equal(GuideState.Read, GuideClient.Ask(Me));
                }
            }
        }

        [Fact]
        public void Pipe_de_outro_processo_e_ignorado()
        {
            const int other = 4; // "System": existe sempre e nunca é este processo
            using (new GuideHost(GuideProtocol.PipeFor(other), "1", GuideMode.Write, null))
                Assert.Equal(GuideState.Foreign, GuideClient.Ask(other));
        }

        [Fact]
        public void Pipe_que_nao_fala_o_contrato_nao_libera()
        {
            using (var s = new NamedPipeServerStream(GuideProtocol.PipeFor(Me), PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
            {
                var ask = Task.Run(() => GuideClient.Ask(Me));
                s.WaitForConnection();
                Assert.Equal(GuideState.NoAnswer, ask.Result); // mudo
            }
        }

        [Theory]
        [InlineData("SolidEdgeMcp.Guia.v1 escrita 1.0", true)]
        [InlineData("SolidEdgeMcp.Guia.v2 escrita 1.0", false)]
        [InlineData("SolidEdgeMcp.Guia.v1 Escrita 1.0", false)]
        [InlineData("SolidEdgeMcp.Guia.v1 escrita", false)]
        [InlineData("escrita", false)] [InlineData("", false)] [InlineData(null, false)]
        public void Linha_do_contrato(string line, bool ok) { GuideMode m; Assert.Equal(ok, GuideProtocol.TryParse(line, out m)); Assert.Equal(ok, m == GuideMode.Write); }

        // ---------------------------------------------------------------- tabela da trava

        [Theory] // estado, nativa lê, nativa escreve, AutoEDM lê, AutoEDM escreve
        [InlineData(GuideState.Write, true, true, true, true)]
        [InlineData(GuideState.Read, true, false, true, false)]
        [InlineData(GuideState.Off, false, false, false, false)]
        [InlineData(GuideState.NotLoaded, true, false, false, false)]
        [InlineData(GuideState.NoAnswer, true, false, false, false)]
        [InlineData(GuideState.Foreign, true, false, false, false)]
        [InlineData(GuideState.NoSolidEdge, true, false, false, false)]
        internal void Tabela(GuideState s, bool read, bool write, bool remoteRead, bool remoteWrite)
        {
            FakeGuide.Set(s);
            Assert.Equal(read, WriteGate.ReadRefusal("x") == null);
            Assert.Equal(write, WriteGate.Refusal("x") == null);
            Assert.Equal(remoteRead, WriteGate.RemoteRefusal("x", false, Me) == null);
            Assert.Equal(remoteWrite, WriteGate.RemoteRefusal("x", true, Me) == null);
            Config.AllowWrite = false; // sem SE_MCP_MODE=write ninguém escreve, e a leitura não muda
            Assert.NotNull(WriteGate.Refusal("x")); Assert.NotNull(WriteGate.RemoteRefusal("x", true, Me));
            Assert.Equal(read, WriteGate.ReadRefusal("x") == null);
            Assert.Equal(remoteRead, WriteGate.RemoteRefusal("x", false, Me) == null);
        }

        [Fact]
        public void Sem_ninguem_a_perguntar_nao_escreve() { FakeGuide.Reset(); Assert.NotNull(WriteGate.Refusal("x")); }

        [Theory] // o mais restritivo: com o AutoEDM carregado, as duas liberações
        [InlineData(GuideState.Write, BridgeState.Write, true)] [InlineData(GuideState.Write, BridgeState.Read, false)]
        [InlineData(GuideState.Write, BridgeState.Off, false)] [InlineData(GuideState.Write, BridgeState.Busy, false)]
        [InlineData(GuideState.Write, BridgeState.NotInstalled, true)] [InlineData(GuideState.Read, BridgeState.Write, false)]
        internal void Nativa_precisa_das_duas(GuideState g, BridgeState b, bool ok)
        { FakeGuide.Set(g); WriteGate.Probe = () => b; Assert.Equal(ok, WriteGate.Refusal("x") == null); }

        // ---------------------------------------------------------------- pelo servidor

        private Dictionary<string, object> Call(McpServer s, string tool, params object[] args)
        {
            var a = new Dictionary<string, object>();
            for (int i = 0; i < args.Length; i += 2) a[(string)args[i]] = args[i + 1];
            _out.GetStringBuilder().Clear();
            var d = new Dispatcher(s, TimeSpan.FromHours(1));
            d.Post(Json.Serialize(new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", 7 }, { "method", "tools/call" },
                { "params", new Dictionary<string, object> { { "name", tool }, { "arguments", a } } } }));
            d.Complete(); d.Run();
            return Json.Obj((Dictionary<string, object>)Json.Parse(_out.ToString().Trim()), "result");
        }

        private static string Text(Dictionary<string, object> r) { return Json.Str((Dictionary<string, object>)Json.Arr(r, "content")[0], "text"); }

        private McpServer Server(FakeBridge b)
        { var s = new McpServer(_out, new AutoEdmBridge(b.Name, () => AddInPresence.Loaded)); Init(s); return s; }

        private void Init(McpServer s)
        {
            var d = new Dispatcher(s, TimeSpan.FromHours(1));
            d.Post("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-11-25\"}}");
            d.Complete(); d.Run();
        }

        [Theory]
        [InlineData("se_document_properties")] [InlineData("se_feature_tree")] [InlineData("se_part_geometry")] [InlineData("se_selection")]
        [InlineData("se_assembly_occurrences")] [InlineData("se_inspect")] [InlineData("se_get")] [InlineData("se_call")] [InlineData("se_batch")] [InlineData("se_api_dump")]
        [InlineData("se_api_search")] [InlineData("se_hole_table")] [InlineData("se_occurrence_faces")] [InlineData("se_relations")]
        [InlineData("se_new_block")] [InlineData("se_save_copy_as")] [InlineData("se_place_part")] [InlineData("se_relate")] [InlineData("se_unground")]
        [InlineData("se_criar_eletrodos")] [InlineData("se_captura")]
        public void Desligado_barra_tudo(string tool)
        {
            using (var b = new FakeBridge { Mode = "escrita" })
            {
                FakeGuide.Set(GuideState.Off);
                var r = Call(Server(b), tool);
                Assert.Equal(true, r["isError"]); Assert.Contains("DESLIGADO", Text(r));
                Assert.DoesNotContain("se_captura", b.Tools); Assert.DoesNotContain("se_criar_eletrodos", b.Tools);
            }
        }

        [Theory] // ponte fora do ar: só o Solid Edge dizendo "desligado" tira o AutoEDM da conta
        [InlineData(true, false)] [InlineData(null, false)] [InlineData(false, true)]
        public void AutoEDM_desligado_no_gerenciador_nao_prende_as_nativas(bool? connected, bool opens)
        {
            var old = McpServer.AutoEdmConnected;
            try
            {
                FakeGuide.Set(GuideState.Write);
                new McpServer(_out, new AutoEdmBridge("SolidEdgeMcp.Test.ausente." + Guid.NewGuid().ToString("N"), () => AddInPresence.Loaded));
                McpServer.AutoEdmConnected = () => connected;
                Assert.Equal(opens, WriteGate.Refusal("x") == null);
                FakeGuide.Set(GuideState.Read);
                Assert.NotNull(WriteGate.Refusal("x"));
            }
            finally { McpServer.AutoEdmConnected = old; }
        }

        [Fact]
        public void Status_do_AutoEDM_recusado_termina_na_linha_que_a_barra_de_status_le()
        {
            using (var b = new FakeBridge())
            {
                FakeGuide.Set(GuideState.Off);
                var s = Server(b);
                Assert.EndsWith("estado: {\"ponte\":\"desligada\",\"documento\":null,\"tipo\":null,\"ambiente\":null}", Text(Call(s, "autoedm_se_status")));
                Assert.DoesNotContain("estado:", Text(Call(s, "se_captura")));
            }
        }

        [Fact]
        public void Nativa_fora_da_trava_so_status_e_reconectar()
        { Assert.Equal(new[] { "se_reconnect", "se_status" }, Tools.Registry.All().Where(t => t.Ungated).Select(t => t.Name).OrderBy(n => n)); }

        [Fact]
        public void AutoEDM_liberado_mas_guia_em_leitura_recusa_sem_chegar_ao_add_in()
        {
            using (var b = new FakeBridge { Mode = "escrita" })
            {
                FakeGuide.Set(GuideState.Read);
                var s = Server(b);
                Assert.Contains("guia MCP", Text(Call(s, "se_criar_eletrodos")));
                Assert.Contains("guia MCP", Text(Call(s, "autoedm_chamar", "ferramenta", "se_criar_eletrodos")));
                Assert.Contains("guia MCP", Text(Call(s, "autoedm_chamar", "ferramenta", "se_inventada"))); // desconhecida = escreve
                Assert.DoesNotContain("se_criar_eletrodos", b.Tools); Assert.DoesNotContain("se_inventada", b.Tools);
                Assert.Equal(false, Call(s, "se_captura")["isError"]);
                Assert.Equal(false, Call(s, "autoedm_chamar", "ferramenta", "se_captura")["isError"]);
            }
        }

        [Fact]
        public void A_guia_consultada_e_a_do_processo_que_hospeda_a_ponte()
        {
            using (var b = new FakeBridge { Mode = "escrita" })
            {
                int asked = 0;
                FakeGuide.Set(GuideState.Off); WriteGate.GuideOf = pid => { asked = pid; return GuideState.Write; };
                Assert.Equal(false, Call(Server(b), "se_criar_eletrodos")["isError"]);
                Assert.Equal(Me, asked);
            }
        }
    }
}
