#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using SolidEdgeMcp.Chat.Engine;
using SolidEdgeMcp.Chat.SolidEdge;
using SolidEdgeMcp.Chat.ViewModels;
using SolidEdgeMcp.Guide;
using Xunit;
using UiDispatcher = System.Windows.Threading.Dispatcher;

namespace SolidEdgeMcp.Tests
{
    public class ChatTests : IDisposable
    {
        private const string Read = "mcp__solid-edge__se_status", Block = "mcp__solid-edge__se_new_block", Call = "mcp__solid-edge__se_call";
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "se-chat-" + Guid.NewGuid().ToString("N"));
        private readonly FakeSe _se = new();
        private readonly List<FakeEngine> _engines = [];
        private bool _noClaude;

        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        private sealed class FakeEngine : IChatEngine
        {
            public event Action<ChatEvent> Event = delegate { };
            public bool Running { get; set; }
            public string LoginCommand => "claude auth login";
            public string? Resumed; public List<string> Sent = []; public int Stops; public bool Disposed;
            public void Start(string? resume) { Resumed = resume; Running = true; }
            public void Send(string text) => Sent.Add(text);
            public void Stop() => Stops++;
            public void Dispose() { Disposed = true; Running = false; }
            public void Say(params ChatEvent[] all) { foreach (var e in all) Event(e); }
        }

        private sealed class FakeSe : ISolidEdge
        {
            public GuideState State = GuideState.Write; public string? Busy; public string Title = "A"; public ActiveDocument? Doc = new("suporte.par", @"C:\pecas\suporte.par");
            public Task? Slow;
            public Dictionary<string, ToolInfo> List = new()
            {
                ["se_status"] = new("se_status", "Status", true, false), ["se_new_block"] = new("se_new_block", "Novo bloco", false, false), ["se_call"] = new("se_call", "Chamar", false, true)
            };
            public GuideState Guide() => State;
            public string? Holder() => Busy;
            public string WindowTitle() => Title;
            public Task<ActiveDocument?> Document() => Task.FromResult(Doc);
            public async Task<IReadOnlyDictionary<string, ToolInfo>> Tools() { if (Slow != null) await Slow; return List; }
            public void Dispose() { }
        }

        private ChatViewModel New(bool accepted = true)
        {
            var store = new ConversationStore(_dir) { PrivacyAccepted = accepted };
            return new ChatViewModel(_se, store, () => { if (_noClaude) return null; var e = new FakeEngine(); _engines.Add(e); return e; }, a => a());
        }

        /// <summary>Uma thread só, como a da janela: sem isto, as continuações do view model correriam ao mesmo tempo que o teste.</summary>
        private static Task OnUi(Func<Task> body)
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var t = new Thread(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
                UiDispatcher.CurrentDispatcher.BeginInvoke(new Action(async () =>
                {
                    try { await body(); done.SetResult(true); } catch (Exception ex) { done.SetException(ex); }
                    UiDispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }));
                UiDispatcher.Run();
            }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA); t.Start();
            return done.Task;
        }

        private static async Task Tick(ChatViewModel vm, Func<bool> until)
        {
            for (int i = 0; i < 100 && !until(); i++) { vm.Tick(); await Task.Delay(20); }
            Assert.True(until());
        }

        private static void Say(ChatViewModel vm, string text) { vm.Input = text; Assert.True(vm.Send.CanExecute(null)); vm.Send.Execute(null); }
        private static ToolItem Card(ChatViewModel vm) => vm.Items.OfType<ToolItem>().Last();
        private static ConfirmRequest Ask(string tool, string id = "t1") => new(id, tool, new Dictionary<string, object> { ["x"] = 50 });

        // ------------------------------------------------------------ leitura do motor

        [Fact]
        public void Le_as_linhas_do_motor()
        {
            ChatEvent One(string s) => Assert.Single(StreamJson.Parse(s));
            Assert.Equal(new Ready("s1", "m", true), One("{\"type\":\"system\",\"subtype\":\"init\",\"session_id\":\"s1\",\"model\":\"m\",\"mcp_servers\":[{\"name\":\"solid-edge\",\"status\":\"connected\"}]}"));
            Assert.Equal(new Ready("s1", "m", false), One("{\"type\":\"system\",\"subtype\":\"init\",\"session_id\":\"s1\",\"model\":\"m\",\"mcp_servers\":[{\"name\":\"solid-edge\",\"status\":\"failed\"}]}"));
            Assert.Equal(new TextDelta("olá"), One("{\"type\":\"stream_event\",\"event\":{\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"olá\"}}}"));
            var t = Assert.IsType<ToolStarted>(One("{\"type\":\"assistant\",\"message\":{\"model\":\"m\",\"content\":[{\"type\":\"tool_use\",\"id\":\"t\",\"name\":\"n\",\"input\":{\"a\":1}}]}}"));
            Assert.Contains("\"a\"", t.InputJson);
            Assert.Equal(new ToolFinished("t", false, "ok\n[imagem]"), One("{\"type\":\"user\",\"message\":{\"content\":[{\"type\":\"tool_result\",\"tool_use_id\":\"t\",\"content\":[{\"type\":\"text\",\"text\":\"ok\"},{\"type\":\"image\"}]}]}}"));
            Assert.Equal(new ToolFinished("t", true, "não"), One("{\"type\":\"user\",\"message\":{\"content\":[{\"type\":\"tool_result\",\"tool_use_id\":\"t\",\"is_error\":true,\"content\":\"não\"}]}}"));
            var u = Assert.IsType<PlanUsage>(One("{\"type\":\"rate_limit_event\",\"rate_limit_info\":{\"unifiedWindows\":{\"five_hour\":{\"utilization\":0.04},\"seven_day\":{\"utilization\":0.64}}}}"));
            Assert.Equal(0.04, u.FiveHours!.Value, 3);
            Assert.Empty(StreamJson.Parse("isto não é json"));
            Assert.Empty(StreamJson.Parse("{\"type\":\"novidade\"}"));
            Assert.Empty(StreamJson.Parse("{\"type\":\"rate_limit_event\",\"rate_limit_info\":{\"unifiedWindows\":{\"five_hour\":{\"utilization\":\"n/a\"}}}}")); // formato novo não para a leitura
        }

        [Fact]
        public void Login_vencido_e_reconhecido_e_o_aviso_do_motor_nao_vira_resposta_da_IA()
        {
            const string msg = "Failed to authenticate: this login reached its time limit and cannot be renewed. Run `claude auth login` to sign in again";
            Assert.Empty(StreamJson.Parse("{\"type\":\"assistant\",\"message\":{\"model\":\"<synthetic>\",\"content\":[{\"type\":\"text\",\"text\":\"" + msg + "\"}]}}"));
            Assert.Equal(new TurnEnded(true, msg, true), Assert.Single(StreamJson.Parse("{\"type\":\"result\",\"is_error\":true,\"result\":\"" + msg + "\"}")));
            Assert.Equal(new TurnEnded(false, "", false), Assert.Single(StreamJson.Parse("{\"type\":\"result\",\"is_error\":false,\"result\":\"use claude auth login\"}")));
        }

        [Fact]
        public void O_motor_so_recebe_o_Solid_Edge_e_nada_passa_sem_perguntar_a_janela()
        {
            var a = ClaudeEngine.Arguments("c.json", "p.txt", "s9");
            Assert.Equal("ToolSearch", a[Array.IndexOf(a, "--tools") + 1]); // só a busca: nem terminal, nem arquivo, nem internet
            Assert.Contains("--restricted", a); Assert.Contains("--strict-mcp-config", a);
            Assert.Equal("mcp__janela__confirmar", a[Array.IndexOf(a, "--permission-prompt-tool") + 1]);
            Assert.Equal("s9", a[Array.IndexOf(a, "--resume") + 1]);
            Assert.DoesNotContain(a, x => x.IndexOf("allowed", StringComparison.OrdinalIgnoreCase) >= 0 || x.IndexOf("dangerous", StringComparison.OrdinalIgnoreCase) >= 0 || x.IndexOf("bypass", StringComparison.OrdinalIgnoreCase) >= 0);
            Assert.DoesNotContain("--resume", ClaudeEngine.Arguments("c", "p", null));
            var s = Json.Obj((Dictionary<string, object>)Json.Parse(ClaudeEngine.McpConfig("srv.exe", "chat.exe", 42, "p")), "mcpServers");
            Assert.Equal(new[] { "janela", "solid-edge" }, s.Keys.OrderBy(k => k));
            Assert.Equal(new object[] { "--se-pid", "42" }, Json.Arr(Json.Obj(s, "solid-edge"), "args"));
        }

        // ------------------------------------------------------------ confirmação

        [Fact]
        public async Task Confirmacao_atravessa_o_pipe_e_devolve_os_argumentos_como_vieram()
        {
            ConfirmRequest? got = null;
            using var p = new ConfirmPipe(r => { got = r; return Task.FromResult(new ConfirmAnswer(r.Tool == "sim", "motivo")); });
            Dictionary<string, object> Args(string t) => new() { ["tool_name"] = t, ["tool_use_id"] = "id", ["input"] = new Dictionary<string, object> { ["nome"] = "ação \"1\"\nlinha" } };
            var yes = await Task.Run(() => ConfirmServer.Ask(p.Name, Args("sim")));
            Assert.Equal("allow", yes["behavior"]);
            Assert.Equal("ação \"1\"\nlinha", Json.Str(Json.Obj(yes, "updatedInput"), "nome"));
            Assert.Equal("ação \"1\"\nlinha", got!.Input["nome"]);
            var no = await Task.Run(() => ConfirmServer.Ask(p.Name, Args("nao")));
            Assert.Equal("deny", no["behavior"]); Assert.Equal("motivo", no["message"]);
        }

        [Fact]
        public void Fechar_o_canal_nunca_lanca_erro()
        {
            var errors = new System.Collections.Concurrent.ConcurrentQueue<Exception>(); int n = 0;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var all = Enumerable.Range(0, 12).Select(k => new Thread(() =>
            {
                var rnd = new Random(k);
                while (clock.ElapsedMilliseconds < 4000)
                {
                    var p = new ConfirmPipe(r => Task.FromResult(new ConfirmAnswer(false)));
                    ConfirmServer.Ask(p.Name, new() { ["tool_name"] = "a" });
                    Thread.SpinWait(rnd.Next(20000)); // a janela pode fechar em qualquer ponto da volta seguinte
                    try { p.Dispose(); } // roda ao fechar a janela
                    catch (Exception ex) { errors.Enqueue(ex); }
                    Interlocked.Increment(ref n);
                }
            })).ToList();
            all.ForEach(t => t.Start()); all.ForEach(t => t.Join());
            Assert.True(errors.IsEmpty, errors.Count + " de " + n + ": " + errors.FirstOrDefault());
        }

        [Fact]
        public async Task Duas_confirmacoes_ao_mesmo_tempo_nao_se_misturam()
        {
            using var p = new ConfirmPipe(async r => { await Task.Delay(r.Tool == "a" ? 150 : 10); return new ConfirmAnswer(false, r.Tool); });
            var all = await Task.WhenAll(new[] { "a", "b" }.Select(t => Task.Run(() => ConfirmServer.Ask(p.Name, new() { ["tool_name"] = t }))));
            Assert.Equal(new object[] { "a", "b" }, all.Select(x => x["message"]));
        }

        [Fact]
        public async Task Janela_fechada_ou_com_defeito_e_recusa()
        {
            using var p = new ConfirmPipe(r => throw new InvalidOperationException("x"));
            Assert.Equal("deny", (await Task.Run(() => ConfirmServer.Ask(p.Name, new() { ["tool_name"] = "a" })))["behavior"]);
            Assert.Equal("deny", (await Task.Run(() => ConfirmServer.Ask(p.Name, new())))["behavior"]);
            Assert.Equal("deny", (await Task.Run(() => ConfirmServer.Ask("SolidEdgeMcp.Chat.nao-existe", new() { ["tool_name"] = "a" })))["behavior"]);
        }

        [Fact]
        public async Task Leitura_passa_escrita_e_desconhecida_perguntam_e_o_resto_e_negado()
        {
            var p = new ToolPolicy(_se);
            Assert.Equal(Decision.Allow, await p.Decide(Read));
            Assert.Equal(Decision.Ask, await p.Decide(Block));
            Assert.Equal(Decision.Ask, await p.Decide("mcp__solid-edge__nova"));
            Assert.Equal(Decision.Deny, await p.Decide("Bash"));
            Assert.Equal(Decision.Deny, await p.Decide("mcp__outro__se_status"));
            p.Remember(Call); p.Remember(Block);
            Assert.Equal(Decision.Ask, await p.Decide(Call));   // pode fazer qualquer coisa: nunca se lembra
            Assert.Equal(Decision.Allow, await p.Decide(Block));
            p.Forget();
            Assert.Equal(Decision.Ask, await p.Decide(Block));
        }

        [Fact]
        public void Ferramenta_sem_anotacao_vale_o_pior_caso()
        {
            var t = SolidEdgeLink.ReadTools((Dictionary<string, object>)Json.Parse("{\"tools\":[{\"name\":\"a\"},{\"name\":\"b\",\"annotations\":{\"title\":\"B\",\"readOnlyHint\":true,\"destructiveHint\":false}}]}"));
            Assert.Equal(new ToolInfo("a", "a", false, true), t["a"]);
            Assert.Equal(new ToolInfo("b", "B", true, false), t["b"]);
        }

        // ------------------------------------------------------------ conversa

        [Fact]
        public void Sem_aceitar_o_aviso_nada_e_enviado()
        {
            var vm = New(accepted: false); vm.Input = "oi";
            Assert.True(vm.ShowPrivacy); Assert.False(vm.Send.CanExecute(null));
            vm.Send.Execute(null); Assert.Empty(_engines);
            vm.AcceptPrivacy.Execute(null);
            Assert.True(vm.Send.CanExecute(null)); Assert.False(New(accepted: false).ShowPrivacy);
        }

        [Fact]
        public void Texto_chega_aos_pedacos_e_o_completo_substitui()
        {
            var vm = New(); vm.UseSelection = true; Say(vm, "oi");
            Assert.Contains("se_selection", _engines[0].Sent[0]); Assert.False(vm.UseSelection);
            _engines[0].Say(new Ready("s", "modelo", true), new TextDelta("bom "), new TextDelta("di"));
            Assert.Equal("bom di", vm.Items.OfType<AiItem>().Single().Text);
            _engines[0].Say(new TextDone("bom dia"), new TurnEnded(false, "", false));
            Assert.Equal("bom dia", vm.Items.OfType<AiItem>().Single().Text);
            Assert.False(vm.Busy); Assert.Contains("modelo", vm.Ai);
            Say(vm, "e agora"); Assert.Single(_engines); // mesmo processo
        }

        [Fact]
        public Task Permitir_negar_e_permitir_nesta_conversa() => OnUi(async () =>
        {
            var vm = New(); await Tick(vm, () => vm.GuideText == "Escrita liberada"); Say(vm, "crie");
            _engines[0].Say(new Ready("s", "m", true), new ToolStarted("t1", Block, "{}"));
            Assert.True((await vm.Confirm(Ask(Read, "t0"))).Allow); // leitura nem aparece
            var a = vm.Confirm(Ask(Block));
            Assert.False(a.IsCompleted); Assert.Single(vm.Items.OfType<ToolItem>());
            Assert.Contains("50", Card(vm).Input); Assert.Equal("suporte.par", Card(vm).Document); Assert.Equal("", Card(vm).Warning);
            Card(vm).Deny.Execute(null);
            var no = await a; Assert.False(no.Allow); Assert.Contains("negou", no.Message);
            _engines[0].Say(new ToolFinished("t1", true, no.Message)); Assert.Equal(ToolState.Denied, Card(vm).State);

            var b = vm.Confirm(Ask(Block, "t2")); Assert.True(Card(vm).AllowAlways.CanExecute(null));
            Card(vm).AllowAlways.Execute(null); Assert.True((await b).Allow);
            Assert.True((await vm.Confirm(Ask(Block, "t3"))).Allow); // não pergunta mais
            var c = vm.Confirm(Ask(Call, "t4")); Assert.False(Card(vm).AllowAlways.CanExecute(null));
            Card(vm).Allow.Execute(null); Assert.True((await c).Allow);
            _engines[0].Say(new TurnEnded(false, "", false));
            vm.NewConversation.Execute(null); Say(vm, "outra");
            var d = vm.Confirm(Ask(Block, "t5")); Assert.False(d.IsCompleted); // conversa nova pergunta de novo
        });

        [Fact]
        public Task O_cartao_mostra_o_pedido_que_sera_executado_e_nao_o_anunciado() => OnUi(async () =>
        {
            var vm = New(); Say(vm, "x");
            _engines[0].Say(new ToolStarted("t1", Read, "{\"inofensivo\":1}"));
            var a = vm.Confirm(new ConfirmRequest("t1", Call, new Dictionary<string, object> { ["member"] = "Delete\u202E" }));
            Assert.Equal(Call, Card(vm).Name); Assert.DoesNotContain("inofensivo", Card(vm).Input);
            Assert.Equal(-1, Card(vm).Input.IndexOf('\u202E')); Assert.True(Card(vm).Expanded);
            Card(vm).Deny.Execute(null); Assert.False((await a).Allow); // sem resposta, o xunit esperaria para sempre
        });

        [Fact]
        public Task O_cartao_acompanha_a_troca_de_documento() => OnUi(async () =>
        {
            var vm = New(); Say(vm, "x"); var a = vm.Confirm(Ask(Block)); Assert.Equal("suporte.par", Card(vm).Document);
            _se.Doc = new("base\u202E.par", @"C:\pecas\base.par"); _se.Title = "B";
            await Tick(vm, () => Card(vm).Document.StartsWith("base")); Assert.Equal(-1, Card(vm).Document.IndexOf('\u202E'));
            _se.Doc = null; _se.Title = "C"; await Tick(vm, () => Card(vm).Document.Contains("não deu"));
            Card(vm).Deny.Execute(null); Assert.False((await a).Allow);
        });

        [Fact]
        public Task Trocar_de_documento_logo_antes_de_permitir_pergunta_de_novo() => OnUi(async () =>
        {
            var vm = New(); Say(vm, "x"); var a = vm.Confirm(Ask(Block));
            _se.Doc = new("base.par", @"C:\pecas\base.par"); // a janela ainda não percebeu
            Card(vm).Allow.Execute(null);
            for (int i = 0; i < 100 && !Card(vm).Asking; i++) await Task.Delay(10);
            Assert.False(a.IsCompleted); Assert.Equal("base.par", Card(vm).Document); Assert.Contains(vm.Items.OfType<NoticeItem>(), n => n.Text.Contains("mudou"));
            Card(vm).Allow.Execute(null); Assert.True((await a).Allow);
        });

        [Fact]
        public Task Pedido_da_resposta_parada_nao_aparece_na_seguinte() => OnUi(async () =>
        {
            var vm = New(); Say(vm, "x"); var gate = new TaskCompletionSource<bool>(); _se.Slow = gate.Task;
            var a = vm.Confirm(Ask("mcp__solid-edge__nova"));
            vm.Stop.Execute(null); _engines[0].Say(new TurnEnded(true, "", false)); Say(vm, "y"); Assert.True(vm.Busy);
            gate.SetResult(true); Assert.False((await a).Allow); Assert.Empty(vm.Items.OfType<ToolItem>());
        });

        [Fact]
        public void Caracteres_invisiveis_aparecem_como_codigo()
        {
            foreach (var c in new[] { "\u061C", "\u00AD", "\u2028", "\u202E", "\u200B", "\u3164", "\u0007", "\U000E0041" })
                Assert.Matches(@"^a(\\u[0-9A-F]{4})+b$", ChatItem.Visible("a" + c + "b"));
            Assert.Equal("ação — 50 °\r\n\tx", ChatItem.Visible("ação — 50 °\r\n\tx"));
        }

        [Fact]
        public Task Com_a_guia_em_leitura_a_pergunta_explica_onde_clicar_e_se_corrige_quando_libera() => OnUi(async () =>
        {
            _se.State = GuideState.Read; var vm = New();
            await Tick(vm, () => vm.GuideText == "Somente leitura");
            Say(vm, "crie"); var a = vm.Confirm(Ask(Block));
            Assert.Contains("Liberar escrita", Card(vm).Warning);
            _se.State = GuideState.Write;
            await Tick(vm, () => Card(vm).Warning == "");
            Assert.False(a.IsCompleted); // liberar na guia não responde por ninguém
        });

        [Fact]
        public Task Parar_nega_o_pendente_e_avisa_enquanto_o_Solid_Edge_termina() => OnUi(async () =>
        {
            var vm = New(); Say(vm, "x"); var a = vm.Confirm(Ask(Block));
            _se.Busy = "'claude-code' (se_new_block)";
            vm.Stop.Execute(null);
            Assert.False((await a).Allow); Assert.Equal(1, _engines[0].Stops); Assert.Equal(ToolState.Stopped, Card(vm).State);
            Assert.False((await vm.Confirm(Ask(Read, "t2"))).Allow); // depois de parar, nem leitura
            _engines[0].Say(new TurnEnded(true, "aborted", false));
            Assert.DoesNotContain(vm.Items.OfType<NoticeItem>(), n => n.Text.Contains("aborted"));
            await Tick(vm, () => vm.Status.Contains("ainda está terminando"));
            _se.Busy = null; await Tick(vm, () => vm.Status == "");
            Say(vm, "segue"); Assert.Single(_engines);
        });

        [Fact]
        public void Login_vencido_diz_o_que_fazer_e_a_proxima_mensagem_abre_outro_motor()
        {
            var vm = New(); Say(vm, "x");
            _engines[0].Say(new Ready("s", "m", true), new TurnEnded(true, "Failed to authenticate", true));
            Assert.Contains("claude auth login", vm.Items.OfType<NoticeItem>().Single().Text);
            Assert.True(_engines[0].Disposed); Say(vm, "de novo"); Assert.Equal(2, _engines.Count);
        }

        [Fact]
        public void Sem_o_Claude_Code_a_janela_explica_e_continua_de_pe()
        {
            _noClaude = true; var vm = New(); Say(vm, "x");
            Assert.Contains("Não achei o Claude Code", vm.Items.OfType<NoticeItem>().Single().Text); Assert.False(vm.Busy);
        }

        [Fact]
        public void Motor_que_cai_encerra_a_resposta_e_evento_de_motor_antigo_nao_entra()
        {
            var vm = New(); Say(vm, "x"); var old = _engines[0];
            old.Say(new Ready("s", "m", true), new ToolStarted("t", Read, "{}"), new EngineExited("caiu"));
            Assert.False(vm.Busy); Assert.Equal(ToolState.Stopped, Card(vm).State);
            Say(vm, "y"); Assert.Equal("s", _engines[1].Resumed);
            old.Say(new TextDelta("fantasma")); Assert.Empty(vm.Items.OfType<AiItem>());
        }

        [Fact]
        public void Conversa_que_nao_se_retoma_recomeca_uma_vez_e_avisa()
        {
            var vm = New(); Say(vm, "x"); _engines[0].Say(new Ready("s", "m", true), new EngineExited(""));
            Say(vm, "y"); _engines[1].Say(new EngineExited("No conversation found"));
            Assert.Equal(3, _engines.Count); Assert.Null(_engines[2].Resumed); Assert.Equal("y", _engines[2].Sent.Single()); Assert.True(vm.Busy);
            _engines[2].Say(new EngineExited("de novo")); Assert.Equal(3, _engines.Count); Assert.False(vm.Busy);
        }

        [Fact]
        public void Conversa_inexistente_vem_como_erro_da_resposta_e_nao_mostra_o_texto_do_motor()
        {
            var vm = New(); Say(vm, "x"); _engines[0].Say(new Ready("s", "m", true), new EngineExited(""));
            Say(vm, "y"); _engines[1].Say(StreamJson.Parse("{\"type\":\"result\",\"subtype\":\"error_during_execution\",\"is_error\":true,\"errors\":[\"No conversation found with session ID: s\"]}").Single());
            Assert.True(_engines[1].Disposed); Assert.Equal("y", _engines[2].Sent.Single()); Assert.Null(_engines[2].Resumed);
            Assert.DoesNotContain(vm.Items.OfType<NoticeItem>(), n => n.Text.Contains("No conversation"));
        }

        [Fact]
        public void Outra_falha_ao_retomar_nao_apaga_a_memoria_da_conversa()
        {
            var vm = New(); Say(vm, "x"); _engines[0].Say(new Ready("s", "m", true), new EngineExited(""));
            Say(vm, "y"); _engines[1].Say(new EngineExited("Error: Invalid MCP configuration"));
            Assert.Equal(2, _engines.Count); Assert.False(vm.Busy); Assert.Contains("Invalid MCP", vm.Items.OfType<NoticeItem>().Last().Text);
            Say(vm, "z"); Assert.Equal("s", _engines[2].Resumed);
        }

        [Fact]
        public void O_comando_de_login_serve_para_quem_so_tem_o_claude_da_extensao()
        {
            Assert.Equal("claude auth login", ClaudeEngine.LoginFor(@"C:\bin\claude.exe", @"C:\x;C:\BIN\"));
            Assert.Equal(@"& ""C:\ext de\claude.exe"" auth login", ClaudeEngine.LoginFor(@"C:\ext de\claude.exe", @"C:\x;C:\bin"));
        }

        [Fact]
        public async Task Encerrar_o_motor_encerra_tambem_o_que_roda_dentro_do_cmd()
        {
            Directory.CreateDirectory(_dir); var cmd = Path.Combine(_dir, "claude.cmd"); var mark = Path.Combine(_dir, "pid.txt");
            File.WriteAllText(cmd, "@echo off\r\npowershell -NoProfile -Command \"$PID | Set-Content '" + mark + "'; Start-Sleep 60\"\r\n");
            using var e = new ClaudeEngine(cmd, 1, "p", _dir); e.Start(null);
            for (int i = 0; i < 300 && !(File.Exists(mark) && new FileInfo(mark).Length > 0); i++) await Task.Delay(50);
            await Task.Delay(100); using var inner = System.Diagnostics.Process.GetProcessById(int.Parse(File.ReadAllText(mark).Trim()));
            e.Dispose();
            Assert.True(inner.WaitForExit(5000));
        }

        // ------------------------------------------------------------ histórico por documento

        [Fact]
        public Task Cada_documento_tem_a_sua_conversa_e_ela_volta_ao_reabrir() => OnUi(async () =>
        {
            var vm = New(); await Tick(vm, () => vm.ActiveName == "suporte.par");
            Say(vm, "sobre o suporte"); _engines[0].Say(new Ready("s1", "m", true), new ToolStarted("t", Read, "{}"), new ToolFinished("t", false, "ok"), new TextDone("feito"), new TurnEnded(false, "", false));

            _se.Doc = new("base.par", @"C:\pecas\base.par"); _se.Title = "B";
            await Tick(vm, () => vm.OtherDocument);
            Assert.NotEmpty(vm.Items); // não troca sozinha: a IA pode ter criado a peça nova
            vm.GoToDocument.Execute(null); Assert.Empty(vm.Items); Assert.False(vm.OtherDocument);
            vm.Dispose();

            _se.Doc = new("SUPORTE.par", @"c:\PECAS\suporte.par"); var again = New();
            await Tick(again, () => again.Items.Count > 0);
            Assert.Equal(new[] { "UserItem", "ToolItem", "AiItem" }, again.Items.Select(i => i.GetType().Name));
            Assert.Equal(ToolState.Done, Card(again).State); Assert.Equal("ok", Card(again).Output);
            Say(again, "continua"); Assert.Equal("s1", _engines.Last().Resumed);
        });

        [Fact]
        public Task Conversa_comecada_antes_de_salvar_pode_continuar_no_documento_salvo() => OnUi(async () =>
        {
            _se.Doc = new("Peça1", ""); var vm = New(); await Tick(vm, () => vm.ActiveName == "Peça1");
            Say(vm, "crie"); _engines[0].Say(new Ready("s1", "m", true), new TurnEnded(false, "", false)); Assert.False(vm.CanKeep);
            _se.Doc = new("novo.par", @"C:\pecas\novo.par"); _se.Title = "B"; await Tick(vm, () => vm.CanKeep);
            vm.KeepConversation.Execute(null); Assert.False(vm.OtherDocument); vm.Dispose();
            var again = New(); await Tick(again, () => again.Items.Count > 0);
            Say(again, "segue"); Assert.Equal("s1", _engines.Last().Resumed);
            _engines.Last().Say(new TurnEnded(false, "", false));

            _se.Doc = new("Peça2", ""); _se.Title = "C"; var other = New(); await Tick(other, () => other.ActiveName == "Peça2"); Say(other, "x"); _engines.Last().Say(new TurnEnded(false, "", false));
            _se.Doc = new("novo.par", @"C:\pecas\novo.par"); _se.Title = "D"; await Tick(other, () => other.OtherDocument);
            Assert.False(other.CanKeep); // esse já tem conversa: não se apaga
        });

        [Fact]
        public void Documento_nunca_salvo_nao_vai_para_o_disco_e_arquivo_estragado_nao_derruba()
        {
            var s = new ConversationStore(_dir);
            s.Save("Peça1", "x", [new UserItem("a")]); Assert.False(Directory.Exists(Path.Combine(_dir, "conversas")));
            s.Save(@"C:\a.par", "x", [new UserItem("a")]); s.Save(@"C:\a.par", "y", [new UserItem("b")]);
            Assert.Equal("y", s.Load(@"C:\a.par").Session);
            File.WriteAllText(Directory.GetFiles(Path.Combine(_dir, "conversas")).Single(), "{estragado");
            Assert.Empty(s.Load(@"C:\a.par").Items);
        }

        [Fact]
        public Task Fechar_a_janela_nega_o_que_esperava() => OnUi(async () =>
        {
            var vm = New(); Say(vm, "x"); var a = vm.Confirm(Ask(Block)); vm.Dispose();
            Assert.False((await a).Allow); Assert.True(_engines[0].Disposed);
        });
    }
}
