using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using SolidEdgeMcp.AutoEdm;
using SolidEdgeMcp.Com;
using SolidEdgeMcp.Guide;
using SolidEdgeMcp.Tools;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace SolidEdgeMcp.Tests
{
    /// <summary>Ponte falsa num named pipe real, um cliente por vez, como a do add-in.</summary>
    internal sealed class FakeBridge : IDisposable
    {
        public readonly string Name = "SolidEdgeMcp.Test." + Guid.NewGuid().ToString("N");
        public readonly List<string> Tools = new List<string>();
        public string Mode = "leitura";
        public bool OldAddIn;
        public bool Mute;
        /// <summary>O que a ferramenta de escrita faz no modelo, antes de responder.</summary>
        public Action Work = () => { };
        /// <summary>Cai no meio: executa e fecha a conexão sem responder.</summary>
        public bool Drops;
        public readonly ManualResetEventSlim Entered = new ManualResetEventSlim(false), Gate = new ManualResetEventSlim(true);
        private volatile bool _stop;
        private NamedPipeServerStream _pipe;
        private readonly Thread _thread;

        public FakeBridge() { Open(); _thread = new Thread(Loop) { IsBackground = true }; _thread.Start(); }

        private void Open() { _pipe = new NamedPipeServerStream(Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous); }

        private void Loop()
        {
            while (!_stop)
            {
                try
                {
                    _pipe.WaitForConnection();
                    var utf8 = new UTF8Encoding(false);
                    var r = new StreamReader(_pipe, utf8); var w = new StreamWriter(_pipe, utf8) { AutoFlush = true };
                    string line;
                    while ((line = r.ReadLine()) != null)
                    {
                        var m = (Dictionary<string, object>)Json.Parse(line);
                        lock (Tools) Tools.Add((string)m["tool"]);
                        if ((string)m["tool"] == "se_captura") { Entered.Set(); Gate.Wait(20000); }
                        if (Drops && (string)m["tool"] == "se_criar_eletrodos") { Work(); break; }
                        if (!Mute) foreach (var a in Answer(m)) w.WriteLine(Json.Serialize(a));
                    }
                }
                catch { }
                try { _pipe.Dispose(); } catch { }
                if (!_stop) Open();
            }
        }

        private IEnumerable<Dictionary<string, object>> Answer(Dictionary<string, object> m)
        {
            var tool = (string)m["tool"];
            Dictionary<string, object> R(bool ok, string text) => new Dictionary<string, object> { { "id", m["id"] }, { "ok", ok }, { "text", text }, { "v", 1 } };
            if (tool == "se_status") yield return R(true, "Solid Edge\r\n\r\nestado: {\"ponte\":\"" + Mode + "\",\"documento\":null}");
            else if (tool == "autoedm_catalogo" && !OldAddIn)
            {
                var r = R(true, "ok");
                r["catalog"] = new Dictionary<string, object> { { "version", "teste" }, { "tools", new object[] {
                    Spec("se_status", false), Spec("se_criar_eletrodos", true), Spec("se_captura", false), Spec("se_sem_writes", null), Spec("se_com_chamar", true) } } };
                yield return r;
            }
            else if (tool == "se_criar_eletrodos")
            {
                if (true.Equals(m["progress"])) { var p = R(true, null); p["progress"] = "etapa 1"; yield return p; }
                if (Mode == "escrita") Work();
                yield return Mode == "escrita" ? R(true, "criado " + m["args"]) : R(false, "RECUSADO pelo add-in");
            }
            else if (tool == "se_com_chamar") { Work(); yield return R(true, "ok"); }
            else if (tool == "se_captura") { var r = R(true, "tela"); r["image"] = "QUJD"; r["mime"] = "image/png"; yield return r; }
            else yield return R(false, "Ferramenta desconhecida: '" + tool + "'.");
        }

        private static object Spec(string name, bool? writes)
        {
            var d = new Dictionary<string, object> { { "name", name }, { "description", "Faz " + name + ". Mais." },
                { "schema", "{\"type\":\"object\",\"properties\":{\"x\":{\"type\":\"integer\"}}}" }, { "additive", true } };
            if (writes != null) d["writes"] = writes.Value;
            return d;
        }

        public void Dispose() { _stop = true; try { _pipe.Dispose(); } catch { } _thread.Join(1000); }
    }

    public class BridgeTests : IDisposable
    {
        private readonly StringWriter _out = new StringWriter();
        private int _read;

        public BridgeTests() { Config.AllowWrite = true; FakeGuide.Set(GuideState.Write); }
        public void Dispose() { Config.AllowWrite = false; WriteGate.Probe = null; FakeGuide.Reset(); }

        private McpServer Server(string pipe, AddInPresence presence = AddInPresence.Loaded)
        {
            var s = new McpServer(_out, new AutoEdmBridge(pipe, () => presence));
            Ask(s, "initialize", new Dictionary<string, object> { { "protocolVersion", "2025-11-25" } });
            return s;
        }

        private List<Dictionary<string, object>> Ask(McpServer s, string method, object prms)
        {
            var d = new Dispatcher(s, TimeSpan.FromHours(1));
            d.Post(Json.Serialize(new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", 7 }, { "method", method }, { "params", prms } }));
            d.Complete(); d.Run();
            var all = _out.ToString(); var mine = all.Substring(_read); _read = all.Length;
            return mine.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).Where(l => l.Trim().Length > 0)
                .Select(l => (Dictionary<string, object>)Json.Parse(l)).ToList();
        }

        private Dictionary<string, object> Call(McpServer s, string tool, object args = null)
        { return Json.Obj(Ask(s, "tools/call", new Dictionary<string, object> { { "name", tool }, { "arguments", args ?? new Dictionary<string, object>() } }).Last(), "result"); }

        private static string Text(Dictionary<string, object> r) { return Json.Str((Dictionary<string, object>)Json.Arr(r, "content")[0], "text"); }
        private static bool IsError(Dictionary<string, object> r) { return (bool)r["isError"]; }

        private Dictionary<string, Dictionary<string, object>> Tools(McpServer s)
        { return Json.Arr(Json.Obj(Ask(s, "tools/list", new Dictionary<string, object>()).Last(), "result"), "tools").Cast<Dictionary<string, object>>().ToDictionary(t => (string)t["name"]); }

        private static string NoPipe() { return "SolidEdgeMcp.Test.ausente." + Guid.NewGuid().ToString("N"); }

        [Fact]
        public void Lista_curta_tira_as_do_AutoEDM_da_lista_mas_nao_do_alcance()
        {
            using (var b = new FakeBridge())
                try
                {
                    Config.ShortList = true;
                    var s = Server(b.Name); var t = Tools(s);
                    Assert.Equal(24 + 2, t.Count); Assert.Contains("autoedm_chamar", t.Keys); Assert.DoesNotContain("se_captura", t.Keys);
                    Assert.Contains("se_captura", Text(Call(s, "autoedm_ferramentas")));
                    Assert.False(IsError(Call(s, "autoedm_chamar", new Dictionary<string, object> { { "ferramenta", "se_captura" } })));
                    Assert.False(IsError(Call(s, "se_captura")));
                    Config.AllowWrite = false; // a lista não é trava, e também não a afrouxa
                    Assert.True(IsError(Call(s, "autoedm_chamar", new Dictionary<string, object> { { "ferramenta", "se_criar_eletrodos" } })));
                }
                finally { Config.ShortList = false; Config.AllowWrite = true; }
        }

        [Theory]
        [InlineData("essencial", true)] [InlineData(" Essencial ", true)] [InlineData("true", true)] [InlineData("1", true)]
        [InlineData(null, false)] [InlineData("", false)] [InlineData("tudo", false)] [InlineData("false", false)] [InlineData("${user_config.short_list}", false)] [InlineData("esencial", false)]
        public void Perfil_desconhecido_mostra_tudo(string value, bool shortList) { Assert.Equal(shortList, Config.ParseShortList(value)); }

        [Fact]
        public void Ligado_lista_nativas_e_do_add_in_sem_nome_repetido()
        {
            using (var b = new FakeBridge())
            {
                var t = Tools(Server(b.Name));
                Assert.Equal(24 + 2 + 5, t.Count);
                Assert.Contains("se_status", t.Keys); Assert.Contains("autoedm_se_status", t.Keys);
                Assert.Equal(false, Json.Obj(t["se_criar_eletrodos"], "annotations")["readOnlyHint"]);
                Assert.Equal(false, Json.Obj(t["se_sem_writes"], "annotations")["readOnlyHint"]); // ausente = escreve
                Assert.Equal(true, Json.Obj(t["se_captura"], "annotations")["readOnlyHint"]);
                Assert.True(Json.Obj(Json.Obj(t["se_captura"], "inputSchema"), "properties").ContainsKey("x"));
            }
        }

        [Theory]
        [InlineData(AddInPresence.Loaded)]
        [InlineData(AddInPresence.NotLoaded)]
        [InlineData(AddInPresence.NotInstalled)]
        internal void Sem_ponte_lista_so_nativas_e_fixas(AddInPresence p)
        {
            var s = Server(NoPipe(), p);
            Assert.Equal(26, Tools(s).Count);
            var r = Call(s, "autoedm_ferramentas");
            Assert.False(IsError(r)); Assert.Contains("\"disponivel\": false", Text(r));
            Assert.True(IsError(Call(s, "autoedm_chamar", new Dictionary<string, object> { { "ferramenta", "se_captura" } })));
        }

        [Fact]
        public void Add_in_antigo_lista_nativas_e_ainda_chama_pelo_nome()
        {
            using (var b = new FakeBridge { OldAddIn = true })
            {
                var s = Server(b.Name);
                Assert.Equal(26, Tools(s).Count);
                Assert.Contains("versão", Text(Call(s, "autoedm_ferramentas")));
                Assert.False(IsError(Call(s, "autoedm_chamar", new Dictionary<string, object> { { "ferramenta", "se_captura" } })));
            }
        }

        [Fact]
        public void Nome_repetido_chega_ao_add_in_com_o_nome_verdadeiro()
        {
            using (var b = new FakeBridge())
            {
                var s = Server(b.Name);
                Assert.Contains("estado:", Text(Call(s, "autoedm_se_status")));
                Assert.Equal("se_status", b.Tools.Last());
                Assert.Contains("estado:", Text(Call(s, "autoedm_chamar", new Dictionary<string, object> { { "ferramenta", "se_status" } })));
            }
        }

        [Fact]
        public void Ferramenta_do_add_in_aparece_sem_novo_tools_list()
        {
            using (var b = new FakeBridge { Mode = "escrita" })
                Assert.Equal("criado {\"x\":3}", Text(Call(Server(b.Name), "se_criar_eletrodos", new Dictionary<string, object> { { "x", 3 } })));
        }

        [Fact]
        public void Recusa_do_add_in_volta_como_erro_e_imagem_volta_como_imagem()
        {
            using (var b = new FakeBridge())
            {
                var s = Server(b.Name);
                var no = Call(s, "se_criar_eletrodos");
                Assert.True(IsError(no)); Assert.Equal("RECUSADO pelo add-in", Text(no));
                var img = (Dictionary<string, object>)Json.Arr(Call(s, "se_captura"), "content")[1];
                Assert.Equal("image/png", img["mimeType"]);
            }
        }

        [Fact]
        public void Progresso_sai_quando_o_cliente_pede()
        {
            using (var b = new FakeBridge())
            {
                var m = Ask(Server(b.Name), "tools/call", new Dictionary<string, object> { { "name", "se_criar_eletrodos" },
                    { "arguments", new Dictionary<string, object>() }, { "_meta", new Dictionary<string, object> { { "progressToken", "t" } } } });
                Assert.Equal(2, m.Count);
                Assert.EndsWith(": etapa 1", Json.Str(Json.Obj(m[0], "params"), "message"));
            }
        }

        // ---------------------------------------------------------------- conferência (fase 3)

        private static string Check(Dictionary<string, object> r)
        {
            var c = Json.Arr(r, "content"); return c.Length < 2 ? null : Json.Str((Dictionary<string, object>)c.Last(), "text");
        }

        private static FakeDoc Part()
        {
            var doc = new FakeDoc(); var app = new FakeApp(doc);
            ChangeCheck.AppOf = pid => pid == Process.GetCurrentProcess().Id ? app : null; // o PID é o de quem hospeda o pipe
            return doc;
        }

        [Fact]
        public void Escrita_do_add_in_e_conferida_num_bloco_proprio()
        {
            var doc = Part();
            using (var b = new FakeBridge { Mode = "escrita", Work = doc.Hole })
            {
                var r = Call(Server(b.Name), "se_criar_eletrodos");
                Assert.False(IsError(r)); Assert.Equal("criado {}", Text(r)); // o texto do add-in vai intacto
                Assert.StartsWith("Conferência: Peça2: volume 40000 → 39214,6 mm³", Check(r)); Assert.DoesNotContain("Aviso", Check(r));

                b.Work = () => doc.Add("Furo 2", 1216476311);
                r = Call(Server(b.Name), "autoedm_chamar", new Dictionary<string, object> { { "ferramenta", "se_criar_eletrodos" } });
                Assert.False(IsError(r)); Assert.Contains("\nAviso: Furo 2 entrou com FALHA", Check(r)); // aviso não vira erro
            }
        }

        [Fact]
        public void Recusa_e_conexao_perdida_tambem_sao_conferidas()
        {
            var doc = Part();
            using (var b = new FakeBridge { Work = doc.Hole })
            {
                var r = Call(Server(b.Name), "se_criar_eletrodos");
                Assert.True(IsError(r)); Assert.Equal("Conferência: Peça2: sem mudança no sólido, na quantidade de planos nem na árvore", Check(r));
                b.Drops = true;
                r = Call(Server(b.Name), "se_criar_eletrodos");
                Assert.True(IsError(r)); Assert.Contains("PODE ter sido executado", Text(r)); Assert.Contains("faces 6 → 7", Check(r));
            }
        }

        [Fact]
        public void Leitura_do_add_in_e_pedido_barrado_nao_tiram_foto()
        {
            var doc = Part();
            using (var b = new FakeBridge { Mode = "escrita" })
            {
                var s = Server(b.Name);
                Assert.Null(Check(Call(s, "autoedm_se_status")));
                Assert.Equal(2, Json.Arr(Call(s, "se_captura"), "content").Length); // texto e imagem
                FakeGuide.Set(GuideState.Read); Part();
                Assert.Null(Check(Call(s, "se_criar_eletrodos")));
                Assert.Equal(0, doc.Reads); Assert.DoesNotContain("se_criar_eletrodos", b.Tools);
            }
            FakeGuide.Set(GuideState.Write); Part();
            Assert.Null(Check(Call(Server(NoPipe()), "autoedm_chamar", new Dictionary<string, object> { { "ferramenta", "se_criar_eletrodos" } })));
        }

        [Fact]
        public void Solid_Edge_da_ponte_fora_de_alcance_sai_como_nao_medido()
        {
            using (var b = new FakeBridge { Mode = "escrita" })
            {
                ChangeCheck.AppOf = pid => null;
                Assert.StartsWith("Conferência: não medido: sem conexão", Check(Call(Server(b.Name), "se_criar_eletrodos")));
                ChangeCheck.AppOf = pid => throw new InvalidOperationException("quebrou");
                var r = Call(Server(b.Name), "se_criar_eletrodos");
                Assert.False(IsError(r)); Assert.Equal("Conferência: não medido: InvalidOperationException: quebrou", Check(r));
                ChangeCheck.AppOf = pid => new FakeApp(null);
                Assert.Null(Check(Call(Server(b.Name), "se_criar_eletrodos"))); // sem documento antes nem depois: nada a dizer
            }
        }

        [Fact]
        public void Undo_pela_chamada_livre_do_add_in_nao_acusa_perda_do_historico()
        {
            var doc = Part();
            using (var b = new FakeBridge { Mode = "escrita", Work = () => doc.Undo = 0 })
            {
                var s = Server(b.Name);
                Assert.DoesNotContain("Aviso", Check(Call(s, "se_com_chamar", new Dictionary<string, object> { { "caminho", "doc" }, { "membro", "Undo" } })));
                doc.Undo = 3;
                Assert.Contains("histórico de desfazer foi a zero", Check(Call(s, "se_com_chamar", new Dictionary<string, object> { { "caminho", "doc" }, { "membro", "Add" } })));
            }
        }

        // ---------------------------------------------------------------- trava

        [Theory]
        [InlineData("se_new_block")] [InlineData("se_save_copy_as")] [InlineData("se_place_part")] [InlineData("se_relate")] [InlineData("se_unground")]
        public void Nativa_de_escrita_obedece_a_ribbon(string tool)
        {
            using (var b = new FakeBridge())
            {
                var r = Call(Server(b.Name), tool);
                Assert.True(IsError(r)); Assert.Contains("Liberar escrita", Text(r));
            }
        }

        [Theory]
        [InlineData("method", "Delete")] [InlineData("put", "Name")] [InlineData("method", "Isolate")]
        public void Se_call_de_escrita_obedece_a_ribbon(string kind, string member)
        {
            using (var b = new FakeBridge())
            {
                var r = Call(Server(b.Name), "se_call", new Dictionary<string, object> { { "target", "doc" }, { "member", member }, { "kind", kind } });
                Assert.True(IsError(r)); Assert.Contains("Liberar escrita", Text(r));
            }
        }

        [Fact]
        public void Trava_segue_o_botao_na_hora()
        {
            using (var b = new FakeBridge { Mode = "escrita" })
            {
                Server(b.Name);
                Assert.Null(WriteGate.Refusal("x"));
                b.Mode = "leitura"; Assert.NotNull(WriteGate.Refusal("x"));
                Config.AllowWrite = false; b.Mode = "escrita"; Assert.Contains("SE_MCP_MODE", WriteGate.Refusal("x"));
            }
        }

        [Fact]
        public void Ponte_ocupada_nao_libera()
        {
            using (var b = new FakeBridge { Mode = "escrita" })
            using (var other = new NamedPipeClientStream(".", b.Name, PipeDirection.InOut))
            {
                other.Connect(2000);
                var bridge = new AutoEdmBridge(b.Name, () => AddInPresence.Loaded);
                Assert.Equal(BridgeState.Busy, bridge.Probe());
                WriteGate.Probe = bridge.Probe; Assert.NotNull(WriteGate.Refusal("x"));
            }
        }

        [Fact]
        public void Ponte_muda_nao_libera()
        {
            using (var b = new FakeBridge { Mode = "escrita", Mute = true })
                Assert.Equal(BridgeState.NoAnswer, new AutoEdmBridge(b.Name, () => AddInPresence.Loaded).Probe());
        }

        [Theory]
        [InlineData(AddInPresence.Loaded, false)] [InlineData(AddInPresence.Unknown, false)]
        [InlineData(AddInPresence.NotLoaded, true)] [InlineData(AddInPresence.NotInstalled, true)]
        internal void Sem_ponte_so_libera_com_o_add_in_fora_do_SE(AddInPresence p, bool opens)
        {
            WriteGate.Probe = new AutoEdmBridge(NoPipe(), () => p).Probe;
            Assert.Equal(opens, WriteGate.Refusal("x") == null);
        }

        [Theory]
        [InlineData("  Modo da ponte MCP: ESCRITA LIBERADA", BridgeState.Write)]
        [InlineData("  Modo da ponte MCP: SOMENTE-LEITURA", BridgeState.Read)]
        [InlineData("documento 'ESCRITA LIBERADA.par'", BridgeState.NoAnswer)]
        [InlineData("estado: {quebrado", BridgeState.NoAnswer)]
        [InlineData(null, BridgeState.NoAnswer)]
        internal void Modo_lido_do_status(string text, BridgeState expected) { Assert.Equal(expected, AutoEdmBridge.ModeFromStatus(text)); }

        [Fact]
        public void Leitura_nao_aceita_metodo()
        {
            var ms = new[] { new MemberSig { Name = "Save", Kind = "method" }, new MemberSig { Name = "Models", Kind = "get" } };
            Assert.True(ReadGuard.IsPlainProperty(ms, "models"));
            Assert.False(ReadGuard.IsPlainProperty(ms, "Save"));
            Assert.False(ReadGuard.IsPlainProperty(ms, "Oculto"));
            Assert.True(ReadGuard.ReadsByName("GetRange")); Assert.True(ReadGuard.ReadsByName("Item"));
            Assert.False(ReadGuard.ReadsByName("Isolate")); Assert.False(ReadGuard.ReadsByName("Delete"));
        }

        [Fact]
        public void Nao_instalado_quando_nao_ha_pasta()
        { Assert.Equal(AddInPresence.NotInstalled, AutoEdmBridge.DetectAddIn(Path.Combine(Path.GetTempPath(), NoPipe()))); }

        // ---------------------------------------------------------------- executável

        [Fact]
        public void Executavel_fala_com_a_ponte_por_stdio()
        {
            using (var b = new FakeBridge())
            {
                FakeGuide.Reset();
                var data = Path.Combine(Path.GetTempPath(), NoPipe());
                var psi = new ProcessStartInfo(typeof(McpServer).Assembly.Location)
                { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = new UTF8Encoding(false) };
                psi.EnvironmentVariables["SE_MCP_AUTOEDM_PIPE"] = b.Name;
                psi.EnvironmentVariables["SE_MCP_DATA"] = data;
                psi.EnvironmentVariables["SE_MCP_MODE"] = "write";
                using (var p = Process.Start(psi))
                {
                    p.StandardInput.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-11-25\"}}");
                    p.StandardInput.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}");
                    p.StandardInput.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"se_new_block\",\"arguments\":{}}}");
                    p.StandardInput.Close();
                    var read = p.StandardOutput.ReadToEndAsync();
                    if (!p.WaitForExit(20000)) { p.Kill(); Assert.Fail("o servidor não encerrou"); }
                    var lines = read.Result.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    Assert.Equal(3, lines.Length);
                    Assert.Contains("2025-11-25", lines[0]); Assert.Contains("se_criar_eletrodos", lines[1]); Assert.Contains("\"isError\":true", lines[2]); // com ou sem SE aberto: esta guia nunca está liberada para a ponte falsa
                }
                try { Directory.Delete(data, true); } catch { }
            }
        }
    }
}
