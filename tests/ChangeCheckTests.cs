using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SolidEdgeMcp.AutoEdm;
using SolidEdgeMcp.Com;
using SolidEdgeMcp.Guide;
using SolidEdgeMcp.Tools;
using Xunit;

namespace SolidEdgeMcp.Tests
{
    // Solid Edge falso: as leituras são late-bound, então objetos .NET com os mesmos nomes servem.
    public class FakeList<T>
    {
        public List<T> All = new List<T>();
        public int Count { get { return All.Count; } }
        public T Item(int i) { return All[i - 1]; }
    }

    public class FakeFeature
    {
        public string Name { get; set; } = "";
        public string EdgebarName { get; set; }
        public int Status { get; set; } = 1216476310;
    }

    public class FakeBody
    {
        public double M3 = 4e-5; public int N = 6; public double Z = 0.02; public Exception Fail;
        public double Volume { get { if (Fail != null) throw Fail; return M3; } }
        public bool IsSolid { get; set; } = true;
        public FakeList<int> Faces(int query) { Assert.Equal(1, query); return new FakeList<int> { All = Enumerable.Repeat(0, N).ToList() }; }
        public void GetExactRange(ref double[] a, ref double[] b) { a = new[] { -0.02, -0.025, 0 }; b = new[] { 0.02, 0.025, Z }; }
    }

    public class FakeModel
    {
        public FakeBody Body { get; set; } = new FakeBody();
        public FakeList<FakeFeature> Features { get; } = new FakeList<FakeFeature>();
    }

    public class FakeFace { public double Area { get; set; } }

    /// <summary>ConstructionModel: superfície ou corpo de construção.</summary>
    public class FakeConstruction
    {
        public FakeSheet Sheet = new FakeSheet(); public bool Used;
        public FakeSheet Body { get { if (Used) throw new COMException("consumida", unchecked((int)0x80004005)); return Sheet; } }
    }

    public class FakeSheet
    {
        public FakeList<FakeFace> All = new FakeList<FakeFace>(); public double Z; public int Asked;
        public bool IsSolid { get; set; }
        public FakeSheet() { Add(1e-4, 3); }
        public void Add(double m2, int n = 1) { for (int i = 0; i < n; i++) All.All.Add(new FakeFace { Area = m2 }); }
        public FakeList<FakeFace> Faces(int query) { Assert.Equal(1, query); Asked++; return All; }
        public void GetExactRange(ref double[] a, ref double[] b) { a = new[] { 0, 0, Z }; b = new[] { 0.01, 0.01, Z }; }
    }

    public class FakeDoc
    {
        public string Name { get; set; } = "Peça2";
        public string FullName { get { return Name; } }
        public int Type { get; set; } = 1;
        public bool Dirty { get; set; } = true;
        public int Undo = 3, Reads;
        public int UndoTransactionCount() { return Undo; }
        public FakeList<FakeModel> Models { get { Reads++; return _models; } }
        public FakeList<FakeConstruction> Constructions { get; } = new FakeList<FakeConstruction>();
        public FakeList<int> Planes = new FakeList<int> { All = { 1, 2, 3 } }; public Exception NoPlanes;
        public FakeList<int> RefPlanes { get { if (NoPlanes != null) throw NoPlanes; return Planes; } }
        public FakeList<int> AsmRefPlanes { get { return RefPlanes; } }
        public FakeList<FakeFeature> DesignEdgebarFeatures { get; } = new FakeList<FakeFeature>();
        private readonly FakeList<FakeModel> _models = new FakeList<FakeModel>();

        public FakeDoc() { _models.All.Add(new FakeModel()); DesignEdgebarFeatures.All.Add(new FakeFeature { Name = "Superior (xy)" }); Add("Protrusão 1"); }
        public FakeBody Body { get { return _models.All[0].Body; } }
        public FakeFeature Add(string name, int status = 1216476310)
        {
            var f = new FakeFeature { Name = name, Status = status };
            _models.All[0].Features.All.Add(f); DesignEdgebarFeatures.All.Add(f); return f;
        }
        public void Hole() { Add("Furo 1"); Body.M3 = 3.92146e-5; Body.N = 7; Undo++; }
    }

    public class FakeApp
    {
        public FakeList<FakeDoc> Documents { get; } = new FakeList<FakeDoc>();
        /// <summary>Quantas leituras de ActiveDocument ainda falham, como logo depois de fechar um documento.</summary>
        public int Misses, Asked;
        private FakeDoc _active;
        public FakeDoc ActiveDocument
        {
            get { Asked++; if (Misses-- > 0) throw new COMException("falhou", unchecked((int)0x80004005)); return _active; }
            set { _active = value; }
        }
        public FakeApp(FakeDoc d) { Open(d); }
        public void Open(FakeDoc d) { if (d != null) Documents.All.Add(d); ActiveDocument = d; }
    }

    /// <summary>Alvo do se_call: cada método é uma escrita com um resultado diferente.</summary>
    public class FakeTarget
    {
        public Action Work;
        public int Create() { Work(); return 1; }
        public int Undo() { Work(); return 1; }
        public int CreateAndFail() { Work(); throw new InvalidOperationException("quebrou no meio"); }
    }

    /// <summary>Conferência automática (docs/PLANO_CONFERENCIA.md).</summary>
    public class ChangeCheckTests : IDisposable
    {
        private const int Failed = 1216476311, Suppressed = 1216476313;
        private readonly FakeDoc _doc = new FakeDoc();
        private readonly FakeApp _app;
        private readonly int _slow = ChangeCheck.SlowMs;

        public ChangeCheckTests() { _app = new FakeApp(_doc); ChangeCheck.App = () => _app; ChangeCheck.SlowMs = 60000; }
        public void Dispose()
        {
            ChangeCheck.App = ChangeCheck.ConnectedApp; ChangeCheck.SlowMs = _slow; ChangeCheck.ForgetSlow(); Handles.Clear();
            Config.AllowWrite = false; WriteGate.Probe = null; WriteGate.Accepted = null; FakeGuide.Reset();
        }

        private static CheckResult Around(Action work, bool undoing = false) { var c = new ChangeCheck(); c.Before(); work(); return c.After(undoing); }

        // ---------------------------------------------------------------- a linha

        [Fact]
        public void Furo_certo_diz_o_que_mudou_e_nao_avisa()
        {
            var r = Around(_doc.Hole);
            Assert.Equal("Peça2: volume 40000 → 39214,6 mm³ (−785,4); faces 6 → 7; caixa igual; features 1 → 2", r.Line);
            Assert.Empty(r.Warnings);
        }

        [Fact]
        public void Nada_mudou()
        {
            var r = Around(() => { });
            Assert.Equal("Peça2: sem mudança no sólido, na quantidade de planos nem na árvore", r.Line); Assert.Empty(r.Warnings);
        }

        [Fact]
        public void Ruido_do_volume_nao_e_mudanca_e_diferenca_pequena_e()
        {
            Assert.Contains("sem mudança", Around(() => _doc.Body.M3 *= 1 + 4e-15).Line);
            Assert.Contains("(+0,001)", Around(() => _doc.Body.M3 += 1e-12).Line);
        }

        [Fact]
        public void Caixa_mostra_as_medidas()
        {
            Assert.Contains("caixa 40 × 50 × 20 → 40 × 50 × 25 mm", Around(() => { _doc.Body.Z = 0.025; _doc.Body.M3 = 5e-5; }).Line);
        }

        [Fact]
        public void Plano_de_referencia_nao_e_feature_sem_efeito()
        {
            var r = Around(() => _doc.DesignEdgebarFeatures.All.Add(new FakeFeature { Name = "Plano 4" }));
            Assert.Equal("Peça2: volume igual; faces iguais; caixa igual; features iguais; itens na árvore 2 → 3", r.Line); Assert.Empty(r.Warnings);
        }

        [Fact]
        public void Plano_que_entra_ou_sai_e_dito_mesmo_fora_da_arvore()
        {
            const string same = "Peça2: volume igual; faces iguais; caixa igual; features iguais; ";
            var r = Around(() => _doc.Planes.All.Add(4)); Assert.Equal(same + "planos de referência 3 → 4", r.Line); Assert.Empty(r.Warnings);
            r = Around(() => _doc.Planes.All.RemoveAt(3)); Assert.Equal(same + "planos de referência 4 → 3", r.Line); Assert.Empty(r.Warnings);
        }

        [Fact]
        public void Planos_internos_de_uma_feature_nova_vem_com_a_ressalva()
        {
            Assert.EndsWith("features 1 → 2; planos de referência 3 → 7 (a feature pode criar os dela)", Around(() => { _doc.Hole(); _doc.Planes.All.AddRange(new[] { 4, 5, 6, 7 }); }).Line);
            Assert.EndsWith("features 2 → 3; planos de referência 7 → 6", Around(() => { _doc.Hole(); _doc.Planes.All.RemoveAt(6); }).Line);
        }

        [Fact]
        public void Planos_que_nao_se_leram_nao_derrubam_a_foto_nem_passam_por_sem_mudanca()
        {
            var fail = new COMException("falhou", unchecked((int)0x80004005));
            var r = Around(() => { _doc.Hole(); _doc.NoPlanes = fail; });
            Assert.Contains("faces 6 → 7", r.Line); Assert.EndsWith("; planos não medidos", r.Line); Assert.Empty(r.Warnings);
            r = Around(() => { }); Assert.EndsWith("; planos não medidos", r.Line); Assert.DoesNotContain("sem mudança", r.Line);
        }

        [Fact]
        public void Renomear_ou_suprimir_nao_passa_por_sem_mudanca()
        {
            Assert.Contains("mudou nome, ordem ou situação", Around(() => _doc.DesignEdgebarFeatures.All[1].Name = "Base").Line);
            var r = Around(() => _doc.DesignEdgebarFeatures.All[1].Status = Suppressed);
            Assert.Contains("mudou nome, ordem ou situação", r.Line); Assert.Empty(r.Warnings);
        }

        // ---------------------------------------------------------------- avisos

        [Fact]
        public void Feature_nova_com_falha_avisa_uma_vez_so()
        {
            var r = Around(() => _doc.Add("Furo 1", Failed));
            Assert.Equal("Furo 1 entrou com FALHA na árvore. Apague antes de tentar de novo.", Assert.Single(r.Warnings));
            Assert.Contains("features 1 → 2", r.Line);
            Assert.Empty(Around(() => { }).Warnings); // falha antiga, já avisada
        }

        [Fact]
        public void Feature_antiga_que_quebra_avisa()
        {
            Assert.Equal("Protrusão 1 passou a FALHAR.", Assert.Single(Around(() => _doc.DesignEdgebarFeatures.All[1].Status = Failed).Warnings));
        }

        [Fact]
        public void Aviso_traz_o_nome_que_o_usuario_ve_e_o_da_API()
        {
            Assert.StartsWith("Recorte 2 (ExtrudedCutout_2) entrou com FALHA", Assert.Single(Around(() => _doc.Add("ExtrudedCutout_2", Failed).EdgebarName = "Recorte 2").Warnings));
        }

        [Fact]
        public void Nome_repetido_conta_certo()
        {
            _doc.Add("Furo", Failed);
            Assert.Contains("entrou com FALHA", Assert.Single(Around(() => _doc.Add("Furo", Failed)).Warnings));
        }

        [Fact]
        public void Muitas_falhas_nao_enchem_a_resposta()
        {
            var w = Around(() => { for (int i = 0; i < 8; i++) _doc.Add("Furo " + i, Failed); }).Warnings;
            Assert.Equal(6, w.Count); Assert.Contains("E mais 3", w[5]);
        }

        [Fact]
        public void Feature_sem_efeito_avisa()
        {
            Assert.Equal("Recorte 1: entrou na árvore sem mudar volume, faces nem caixa.", Assert.Single(Around(() => _doc.Add("Recorte 1")).Warnings));
        }

        [Fact]
        public void Corpo_que_some_aparece_ou_abre()
        {
            Assert.Equal("Surgiu um corpo separado (corpos 1 → 2). Se era para unir, confira.", Assert.Single(Around(() => _doc.Models.All.Add(new FakeModel())).Warnings));
            Assert.StartsWith("Corpos 2 → 1", Assert.Single(Around(() => _doc.Models.All.RemoveAt(1)).Warnings));
            var open = Around(() => _doc.Body.IsSolid = false);
            Assert.Equal("O corpo deixou de ser sólido.", Assert.Single(open.Warnings)); Assert.Contains("volume não medido", open.Line);
            var gone = Around(() => _doc.Models.All.Clear());
            Assert.Equal("O corpo sumiu.", Assert.Single(gone.Warnings)); Assert.Contains("caixa 40 × 50 × 20 mm → nenhuma", gone.Line);
            Assert.Contains("caixa nenhuma → 40 × 50 × 20 mm", Around(() => _doc.Models.All.Add(new FakeModel())).Line);
        }

        [Fact]
        public void Historico_perdido_avisa_so_quando_e_perda()
        {
            Assert.Contains("histórico de desfazer foi a zero (tinha 3 passos)", Assert.Single(Around(() => _doc.Undo = 0).Warnings));
            _doc.Undo = 1; Assert.Empty(Around(() => _doc.Undo = 0, undoing: true).Warnings);
            _doc.Undo = 3; Assert.Empty(Around(() => { _doc.Undo = 0; _doc.Dirty = false; }).Warnings); // salvou
        }

        // ---------------------------------------------------------------- superfícies e corpos de construção

        private const string SameSolid = "Peça2: volume igual; faces iguais; caixa igual; features iguais; ";
        private FakeConstruction Surface() { var c = new FakeConstruction(); _doc.Constructions.All.Add(c); return c; }

        [Fact]
        public void Superficie_nova_diz_faces_e_area()
        {
            var r = Around(() => Surface());
            Assert.Equal(SameSolid + "construções 0 → 1 (faces 0 → 3; área 0 → 300 mm², +300)", r.Line); Assert.Empty(r.Warnings);
        }

        [Fact]
        public void Superficie_alterada_nunca_passa_por_sem_mudanca()
        {
            var s = Surface().Sheet;
            Assert.Equal("Peça2: sem mudança no sólido, nas construções, na quantidade de planos nem na árvore", Around(() => { }).Line);
            Assert.Equal(SameSolid + "construções mudaram (área 300 → 250 mm², −50)", Around(() => s.All.All[0].Area = 5e-5).Line);
            Assert.Equal(SameSolid + "construções mudaram (faces 3 → 4; área 250 → 350 mm², +100)", Around(() => s.Add(1e-4)).Line);
            Assert.Equal(SameSolid + "construções mudaram (forma, posição ou ordem)", Around(() => s.Z = 0.005).Line);
            Assert.Equal(SameSolid + "construções mudaram (fechadas em sólido 0 → 1)", Around(() => s.IsSolid = true).Line);
        }

        [Fact]
        public void Uma_que_cresce_e_outra_que_encolhe_igual_ainda_e_mudanca()
        {
            var a = Surface().Sheet; var b = Surface().Sheet;
            Assert.Contains("construções mudaram", Around(() => { a.All.All[0].Area += 1e-5; b.All.All[0].Area -= 1e-5; }).Line);
        }

        [Fact]
        public void Construcao_que_nao_responde_e_dita_e_nao_derruba_a_foto()
        {
            var c = Surface(); Surface();
            Assert.Equal(SameSolid + "construções mudaram (faces 6 → 3; área 600 → 300 mm², −300; 1 não respondeu)", Around(() => c.Used = true).Line);
            Assert.Equal(SameSolid + "construções sem mudança no que se leu (1 não respondeu)", Around(() => { }).Line);
        }

        [Fact]
        public void Construcao_que_ja_entra_sem_corpo_avisa()
        {
            var r = Around(() => Surface().Used = true);
            Assert.Equal(SameSolid + "construções 0 → 1 (1 não respondeu)", r.Line); Assert.StartsWith("Entrou uma construção sem corpo", Assert.Single(r.Warnings));
            Assert.Empty(Around(() => Surface()).Warnings);
        }

        [Fact]
        public void Malha_de_muitas_faces_nao_tem_a_area_lida()
        {
            Surface().Sheet.Add(1e-6, ChangeCheck.AreaFacesMax);
            Assert.Equal(SameSolid + "construções sem mudança no que se leu (área não medida)", Around(() => { }).Line);
            Assert.Contains("faces 303 → 306; área não medida", Around(() => Surface()).Line);
        }

        [Fact]
        public void Feature_que_so_muda_superficie_nao_e_sem_efeito()
        {
            var s = Surface().Sheet;
            Assert.Empty(Around(() => { _doc.Add("Estender 1"); s.Add(1e-4); }).Warnings);
            Assert.Contains("sem mudar volume", Assert.Single(Around(() => _doc.Add("Estender 2")).Warnings));
        }

        [Fact]
        public void Documento_so_com_superficie_conta_as_construcoes()
        {
            var d = new FakeDoc { Name = "Peça5" }; d.Models.All.Clear(); d.Constructions.All.Add(new FakeConstruction());
            Assert.Equal("documento ativo agora é Peça5: sem corpo, 1 construção", Around(() => _app.Open(d)).Line);
        }

        // ---------------------------------------------------------------- o que não dá para medir

        [Fact]
        public void Documento_trocado_nao_e_comparado()
        {
            Assert.Equal("documento ativo agora é Peça3: 6 faces, 40000 mm³", Around(() => _app.Open(new FakeDoc { Name = "Peça3" })).Line);
            Assert.Equal("documento ativo agora é Folha1: não medido: desenho", Around(() => _app.Open(new FakeDoc { Name = "Folha1", Type = 2 })).Line);
            Assert.Equal("nenhum documento aberto agora (antes: Folha1)", Around(() => { _app.Documents.All.Clear(); _app.ActiveDocument = null; }).Line);
            Assert.True(Around(() => { }).NoDocument);
            Assert.StartsWith("documento ativo agora é Peça4: 6 faces", Around(() => _app.Open(new FakeDoc { Name = "Peça4" })).Line);
        }

        [Theory]
        [InlineData(2, "desenho")] [InlineData(6, "soldagem")] [InlineData(7, "soldagem")] [InlineData(13, "tipo de documento 13")]
        public void Tipo_sem_conferencia_diz_que_nao_mediu(int type, string reason)
        {
            _doc.Type = type;
            Assert.Equal("Peça2: não medido: " + reason, Around(() => { }).Line);
        }

        [Fact]
        public void Falha_ao_ler_nunca_vira_sem_mudanca()
        {
            var fail = new COMException("falhou", unchecked((int)0x80004005));
            var r = Around(() => _doc.Body.Fail = fail);
            Assert.Equal("Peça2: não medido: E_FAIL (0x80004005)", r.Line);
            r = Around(() => _doc.Body.Fail = null);
            Assert.StartsWith("Peça2: não medido antes (E_FAIL", r.Line); Assert.EndsWith("agora 6 faces, 40000 mm³", r.Line);
            _doc.Body.Fail = new COMException("ocupado", unchecked((int)0x80010001));
            Assert.Equal("Peça2: não medido: Solid Edge ocupado ou com um diálogo aberto", Around(() => { }).Line);
            ChangeCheck.App = () => null;
            Assert.StartsWith("não medido: sem conexão", Around(() => { }).Line);
        }

        [Fact]
        public void Foto_de_depois_espera_o_documento_ativo_voltar()
        {
            ChangeCheck.SlowMs = 150; // a espera passa disto e não pode contar como peça lenta
            for (int i = 0; i < 3; i++)
            {
                var r = Around(() => { _doc.Hole(); _app.Misses = 3; });
                Assert.StartsWith("Peça2: volume", r.Line); Assert.Contains("features " + (i + 1) + " → " + (i + 2), r.Line);
            }
        }

        [Fact]
        public void Documento_que_nao_volta_sai_como_nao_medido_e_a_foto_de_antes_nao_espera()
        {
            int wait = ChangeCheck.DocumentWaitMs;
            try
            {
                ChangeCheck.DocumentWaitMs = 250;
                Assert.Equal("não medido: o Solid Edge não informou o documento ativo", Around(() => _app.Misses = 1000).Line);
                _app.Misses = 1000; _app.Asked = 0;
                new ChangeCheck().Before(); Assert.Equal(1, _app.Asked);
            }
            finally { ChangeCheck.DocumentWaitMs = wait; }
        }

        [Fact]
        public void Leitura_que_falha_nao_descarta_handles_do_agente()
        {
            var id = Handles.Register(new object());
            _doc.Body.Fail = new COMException("morreu", unchecked((int)0x80010108)); int timeout = OleMessageFilter.TimeoutMs;
            Assert.Contains("não medido", Around(() => { }).Line);
            Assert.NotNull(Handles.Resolve(id)); Assert.False(Se.KeepHandles); Assert.Equal(timeout, OleMessageFilter.TimeoutMs);
        }

        [Fact]
        public void Peca_lenta_passa_a_conferencia_resumida()
        {
            Around(() => ChangeCheck.SlowMs = -1); ChangeCheck.SlowMs = 60000; // só a segunda foto lenta: ainda mede tudo
            Assert.Contains("sem mudança", Around(() => { }).Line);
            ChangeCheck.SlowMs = -1; Around(() => { }); ChangeCheck.SlowMs = 60000;
            var r = Around(_doc.Hole);
            Assert.Equal("Peça2: conferência resumida (peça lenta de medir): faces 6 → 7; features 1 → 2; volume, construções e falhas não medidos", r.Line);
            Assert.DoesNotContain("sem mudança", Around(() => { }).Line);
            Assert.Contains("): planos de referência 3 → 4; volume", Around(() => _doc.Planes.All.Add(4)).Line);
        }

        // ---------------------------------------------------------------- pelo servidor

        private Dictionary<string, object> SeCall(string member, Action work, string target = null)
        {
            Config.AllowWrite = true; FakeGuide.Set(GuideState.Write);
            var o = new StringWriter();
            var s = new McpServer(o, new AutoEdmBridge("SolidEdgeMcp.Test.ausente." + Guid.NewGuid().ToString("N"), () => AddInPresence.NotInstalled));
            var d = new Dispatcher(s, TimeSpan.FromHours(1));
            var args = new Dictionary<string, object> { { "target", target ?? Handles.Register(new FakeTarget { Work = work }) }, { "member", member } };
            foreach (var m in new object[] {
                new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", 1 }, { "method", "initialize" }, { "params", new Dictionary<string, object> { { "protocolVersion", "2025-11-25" } } } },
                new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", 2 }, { "method", "tools/call" }, { "params", new Dictionary<string, object> { { "name", "se_call" }, { "arguments", args } } } } })
                d.Post(Json.Serialize(m));
            d.Complete(); d.Run();
            Assert.Null(WriteGate.Accepted);
            return Json.Obj((Dictionary<string, object>)Json.Parse(o.ToString().Trim().Split('\n').Last()), "result");
        }

        private static string Text(Dictionary<string, object> r) { return Json.Str((Dictionary<string, object>)Json.Arr(r, "content")[0], "text"); }

        [Fact]
        public void Se_call_devolve_a_conferencia_e_aviso_nao_vira_erro()
        {
            var ok = SeCall("Create", _doc.Hole);
            var d = (Dictionary<string, object>)Json.Parse(Text(ok));
            Assert.False((bool)ok["isError"]); Assert.Contains("faces 6 → 7", (string)d["conferencia"]); Assert.False(d.ContainsKey("avisos"));

            var bad = SeCall("Create", () => _doc.Add("Furo 2", Failed));
            d = (Dictionary<string, object>)Json.Parse(Text(bad));
            Assert.False((bool)bad["isError"]); Assert.Contains("Furo 2 entrou com FALHA", (string)Json.Arr(d, "avisos").Single());
        }

        [Fact]
        public void Erro_com_mudanca_traz_o_erro_e_o_que_mudou()
        {
            var r = SeCall("CreateAndFail", _doc.Hole);
            Assert.True((bool)r["isError"]); Assert.StartsWith("Erro: ", Text(r)); Assert.Contains("quebrou no meio", Text(r));
            Assert.Contains("\nConferência: Peça2: volume 40000 → 39214,6 mm³", Text(r));
        }

        [Fact]
        public void Erro_que_deixa_um_plano_diz_que_ele_ficou()
        {
            var r = SeCall("CreateAndFail", () => _doc.Planes.All.Add(4));
            Assert.True((bool)r["isError"]); Assert.StartsWith("Erro: ", Text(r)); Assert.EndsWith("; planos de referência 3 → 4", Text(r));
        }

        [Fact]
        public void Undo_pelo_se_call_nao_acusa_perda_do_historico()
        {
            Assert.DoesNotContain("avisos", Text(SeCall("Undo", () => _doc.Undo = 0)));
            _doc.Undo = 3;
            Assert.Contains("avisos", Text(SeCall("Create", () => _doc.Undo = 0)));
        }

        [Fact]
        public void Leitura_e_recusa_nao_tiram_foto()
        {
            Assert.DoesNotContain("onfer", Text(SeCall("GetHashCode", () => { })));
            Assert.Equal(0, _doc.Reads);
            FakeGuide.Set(GuideState.Read); var c = new ChangeCheck(); WriteGate.Accepted = c.Before;
            Assert.Throws<SeToolException>(() => WriteGate.Demand("x"));
            Assert.Null(c.After(false)); Assert.Equal(0, _doc.Reads);
        }
    }
}
