using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using SolidEdgeMcp.Com;
using SolidEdgeMcp.Tools;
using Xunit;

namespace SolidEdgeMcp.Tests
{
    public class FakeOccurrence
    {
        public int OccurrenceID { get; set; }
        public string Name { get; set; }
        public int Status { get; set; } = 4;
        public double X, Turn; public bool RowVector = true; public Exception Fail;
        public void GetMatrix(ref double[] m)
        {
            if (Fail != null) throw Fail;
            double c = Math.Cos(Turn), s = Math.Sin(Turn);
            m = RowVector ? new[] { c, s, 0, 0, -s, c, 0, 0, 0, 0, 1, 0, X, 0, 0, 1 } : new[] { c, -s, 0, X, s, c, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
        }
    }

    public class FakeRelation
    {
        public int Type { get; set; } = -2058948880;
        public int DetailedStatus { get; set; } = 1;
        public FakeOccurrence One, Two; public int NameReads;
        public FakeOccurrence Occurrence1 { get { NameReads++; return One; } }
        public FakeOccurrence Occurrence2 { get { return Two; } }
    }

    public class FakeAsm : FakeDoc
    {
        public FakeList<FakeOccurrence> Occurrences { get; } = new FakeList<FakeOccurrence>();
        public FakeList<FakeRelation> Relations3d { get; } = new FakeList<FakeRelation>();
        public FakeAsm() { Name = "Asm1"; Type = 3; for (int i = 1; i <= 3; i++) Add(i); }
        public FakeOccurrence Add(int i) { var o = new FakeOccurrence { OccurrenceID = 400 + i, Name = "bloco.par:" + i, X = 0.1 * i }; Occurrences.All.Add(o); return o; }
        public FakeOccurrence this[int i] { get { return Occurrences.All[i - 1]; } }
        public FakeRelation Relate(int one, int two, int status = 1)
        {
            var r = new FakeRelation { One = this[one], Two = this[two], DetailedStatus = status };
            Relations3d.All.Add(r); return r;
        }
    }

    /// <summary>Conferência em montagem (docs/PLANO_CONFERENCIA.md, fase 2). As situações são as medidas no SE 226.00.11.04.</summary>
    public class AssemblyCheckTests : IDisposable
    {
        private const string Same = "Asm1: mesmas peças, posições e situações nesta montagem, e mesma quantidade de planos; o interior das peças e submontagens não é medido";
        private const int Well = 1, Fixed = 2, Over = 32776;
        private readonly FakeAsm _asm = new FakeAsm();
        private readonly FakeApp _app;
        private readonly int _slow = ChangeCheck.SlowMs, _max = AssemblyCheck.MaxItems;

        public AssemblyCheckTests() { _app = new FakeApp(_asm); ChangeCheck.App = () => _app; ChangeCheck.SlowMs = 60000; }
        public void Dispose()
        {
            ChangeCheck.App = ChangeCheck.ConnectedApp; ChangeCheck.SlowMs = _slow; AssemblyCheck.MaxItems = _max; ChangeCheck.ForgetSlow(); ChangeCheck.Movers = null;
        }

        private static CheckResult Around(Action work, params string[] movers)
        {
            var c = new ChangeCheck(); c.Before(); if (movers.Length > 0) ChangeCheck.Movers = movers; work(); return c.After(false);
        }

        [Theory] [InlineData(3)] [InlineData(10)]
        public void Nada_mudou(int type)
        {
            _asm.Type = type; _asm.Relate(1, 2);
            var r = Around(() => { }); Assert.Equal(Same, r.Line); Assert.Empty(r.Warnings);
            Assert.DoesNotContain("sem mudança", r.Line); // o que mudou dentro de uma peça ou submontagem não foi lido
        }

        [Fact]
        public void Peca_que_entra_e_que_sai()
        {
            var r = Around(() => _asm.Add(4)); Assert.Equal("Asm1: peças 3 → 4 (entrou bloco.par:4)", r.Line); Assert.Empty(r.Warnings);
            Assert.Equal("Asm1: peças 4 → 3 (saiu bloco.par:1)", Around(() => _asm.Occurrences.All.RemoveAt(0)).Line);
            Assert.Equal("Asm1: peças 3 → 3 (entrou bloco.par:5; saiu bloco.par:2)", Around(() => { _asm.Occurrences.All.RemoveAt(0); _asm.Add(5); }).Line);
        }

        [Fact]
        public void Plano_da_montagem_que_entra_ou_sai()
        {
            var r = Around(() => _asm.Planes.All.Add(4)); Assert.Equal("Asm1: planos de referência 3 → 4", r.Line); Assert.Empty(r.Warnings);
            AssemblyCheck.MaxItems = 1;
            Assert.Contains("): planos de referência 4 → 3; posições", Around(() => _asm.Planes.All.RemoveAt(3)).Line);
            AssemblyCheck.MaxItems = _max; _asm.NoPlanes = new COMException("falhou", unchecked((int)0x80004005));
            Assert.Equal("Asm1: planos não medidos", Around(() => { }).Line);
        }

        [Theory] [InlineData(true)] [InlineData(false)]
        public void Peca_que_anda_e_que_gira_nos_dois_layouts_da_matriz(bool rowVector)
        {
            foreach (var o in _asm.Occurrences.All) o.RowVector = rowVector;
            Assert.Equal("Asm1: andou bloco.par:2 (12,5 mm)", Around(() => _asm[2].X += 0.0125).Line);
            Assert.Equal("Asm1: andou bloco.par:2 (girou 90°)", Around(() => _asm[2].Turn = Math.PI / 2).Line);
            Assert.Equal("Asm1: andou bloco.par:2 (10 mm, girou 180°)", Around(() => { _asm[2].X += 0.01; _asm[2].Turn += Math.PI; }).Line);
        }

        [Fact]
        public void Ruido_da_posicao_nao_e_movimento_e_passo_pequeno_e()
        {
            Assert.Equal(Same, Around(() => { _asm[2].X += 1e-12; _asm[2].Turn = 1e-9; }).Line);
            Assert.Contains("(0,005 mm)", Around(() => _asm[2].X += 5e-6).Line);
        }

        [Fact]
        public void So_acusa_movimento_quando_sabe_qual_era_a_peca()
        {
            Action both = () => { _asm[2].X += 0.01; _asm[3].X += 0.01; };
            var r = Around(both); Assert.Equal("Asm1: andou bloco.par:2 (10 mm), bloco.par:3 (10 mm)", r.Line); Assert.Empty(r.Warnings);
            Assert.Equal("bloco.par:3 andou (10 mm) sem ser a peça do pedido.", Assert.Single(Around(both, "bloco.par:2").Warnings));
            Assert.Null(new Func<ICollection<string>>(() => { new ChangeCheck(); return ChangeCheck.Movers; })()); // não passa de uma chamada para outra
        }

        [Fact]
        public void Sobredefinida_avisa_uma_vez_so()
        {
            _asm[3].Status = Well; var old = _asm.Relate(3, 2);
            var r = Around(() => { _asm[3].Status = Over; old.DetailedStatus = 0; _asm.Relate(3, 2, 5); });
            Assert.Equal("Asm1: situação: bloco.par:3 bem definida → SOBREDEFINIDA; relações 1 → 2", r.Line);
            Assert.Equal(new[] {
                "bloco.par:3 ficou SOBREDEFINIDA: há relações sobrando ou em conflito.",
                "Relação plana entre bloco.par:3 e bloco.par:2: situação desconhecida, o Solid Edge não a resolveu.",
                "Relação plana entre bloco.par:3 e bloco.par:2: NÃO SATISFEITA." }, r.Warnings);
            Assert.Empty(Around(() => { }).Warnings);
            Assert.Empty(Around(() => { _asm.Relations3d.All.RemoveAt(1); old.DetailedStatus = 1; _asm[3].Status = Well; }).Warnings); // consertou
        }

        [Fact]
        public void Peca_que_ja_entra_sobredefinida_avisa()
        {
            Assert.StartsWith("bloco.par:4 ficou SOBREDEFINIDA", Assert.Single(Around(() => _asm.Add(4).Status = Over).Warnings));
        }

        [Fact]
        public void Relacao_entre_fixas_avisa_e_a_que_governa_nao_tem_o_nome_lido()
        {
            _asm[1].Status = _asm[2].Status = Fixed; var good = _asm.Relate(1, 3);
            var r = Around(() => _asm.Relate(2, 1, 4));
            Assert.Equal("Asm1: relações 1 → 2", r.Line);
            Assert.Equal("Relação plana entre bloco.par:2 e bloco.par:1: ENTRE PEÇAS FIXAS (não governa nada).", Assert.Single(r.Warnings));
            Assert.Equal(0, good.NameReads);
        }

        [Fact]
        public void Suprimir_relacao_ou_renomear_peca_nao_passa_por_sem_mudanca()
        {
            var rel = _asm.Relate(1, 2);
            var r = Around(() => rel.DetailedStatus = 2); Assert.Equal("Asm1: relações: mesma quantidade, mudou tipo, ordem ou situação", r.Line); Assert.Empty(r.Warnings);
            Assert.Equal("Asm1: nome ou arquivo: bloco.par:1 → base.par:1", Around(() => _asm[1].Name = "base.par:1").Line);
        }

        [Fact]
        public void Muitas_mudancas_nao_enchem_a_resposta()
        {
            for (int i = 4; i <= 9; i++) _asm.Add(i);
            var r = Around(() => { foreach (var o in _asm.Occurrences.All) { o.X += 0.01; o.Status = Over; } });
            Assert.Contains("bloco.par:5 (10 mm) e mais 4;", r.Line); Assert.Equal(6, r.Warnings.Count); Assert.Equal("E mais 4 avisos: veja se_relations.", r.Warnings[5]);
        }

        [Fact]
        public void Montagem_grande_ou_lenta_fica_resumida_e_diz_isso()
        {
            const string head = "Asm1: conferência resumida (montagem grande ou lenta de medir): ", tail = "; posições e situações não medidas";
            AssemblyCheck.MaxItems = 2; _asm[1].Fail = new InvalidOperationException("não era para ler");
            Assert.Equal(head + "peças 3 → 4; relações 0 → 1" + tail, Around(() => { _asm.Add(4); _asm.Relate(1, 2); }).Line);
            Assert.Equal(head + "mesma quantidade de peças, de relações e de planos" + tail, Around(() => _asm[2].X += 1).Line);
            _asm[1].Fail = null; AssemblyCheck.MaxItems = 500; ChangeCheck.SlowMs = -1; Around(() => { });
            Assert.StartsWith(head, Around(() => { }).Line);
        }

        [Fact]
        public void Passar_do_limite_no_meio_nao_inventa_mudanca()
        {
            AssemblyCheck.MaxItems = 3;
            var r = Around(() => _asm.Add(4)); Assert.Contains("conferência resumida", r.Line); Assert.Contains("peças 3 → 4", r.Line); Assert.Empty(r.Warnings);
        }

        [Fact]
        public void Falha_ao_ler_e_documento_trocado()
        {
            _asm[2].Fail = new COMException("falhou", unchecked((int)0x80004005));
            Assert.Equal("Asm1: não medido: E_FAIL (0x80004005)", Around(() => { }).Line);
            _asm[2].Fail = null; _asm.Relate(1, 2);
            Assert.Equal("documento ativo agora é Peça2: 6 faces, 40000 mm³", Around(() => _app.Open(new FakeDoc())).Line);
            Assert.Equal("documento ativo agora é Asm1: 3 peças, 1 relação", Around(() => _app.ActiveDocument = _asm).Line);
        }

        [Fact]
        public void Ferramentas_de_montagem_que_escrevem_sao_conferidas()
        {
            var writes = AssemblyTools.Defs().Where(t => t.Writes).ToList();
            Assert.Equal(3, writes.Count); Assert.All(writes, t => Assert.True(t.Checked, t.Name));
            Assert.All(AssemblyTools.Defs().Where(t => !t.Writes), t => Assert.False(t.Checked, t.Name));
        }
    }
}
