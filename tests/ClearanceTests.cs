using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using SolidEdgeMcp.Tools;
using Xunit;

namespace SolidEdgeMcp.Tests
{
    /// <summary>se_clearance (docs/PLANO_FOLGA.md). Os casos são os medidos no SE 226.00.11.04; aqui, só a escolha dos pares e a classificação.</summary>
    public class ClearanceTests
    {
        private int _distances, _interferences;

        private static Leaf Part(string path, double x, double size = 10) { return new Leaf { Path = path, Box = new[] { x, 0, 0, x + size, size, size } }; }

        private Dictionary<string, object> Scan(Leaf a, Leaf b, double? distance, int status, double limit = 0.5, string thread = null, Func<string> stop = null, bool touching = false)
        {
            var s = new ClearanceScan
            {
                LimitMm = limit, Stop = stop, Thread = (x, y) => thread,
                Distance = (x, y) => { _distances++; if (distance == null) throw new COMException("falhou", unchecked((int)0x80004005)); return new[] { distance.Value, 1, 2, 3, 4, 5, 6 }; },
                Interferes = (x, y) => { _interferences++; if (status < 0) throw new COMException("falhou", unchecked((int)0x80004005)); return status; }
            };
            s.Run(new List<Leaf> { a, b }, null);
            return s.Report(40, touching);
        }

        private static int Count(Dictionary<string, object> r, string key) { return r.ContainsKey(key) ? ((List<object>)r[key]).Count : 0; }
        private static string Unknown(Dictionary<string, object> r) { return r.ContainsKey("naoMedido") ? string.Join("|", (List<object>)r["naoMedido"]) : ""; }

        [Theory]
        [InlineData(0.0, 2, 1, 0, 0)] [InlineData(0.0, 4, 1, 0, 0)]      // invade
        [InlineData(0.0, 1, 0, 0, 1)] [InlineData(0.001, 1, 0, 0, 1)]    // encosta
        [InlineData(0.02, 1, 0, 1, 0)] [InlineData(0.499, 1, 0, 1, 0)]   // quase
        [InlineData(0.4999999999, 1, 0, 0, 0)] [InlineData(4.0, 1, 0, 0, 0)]
        public void Classifica(double d, int status, int invades, int near, int touch)
        {
            var r = Scan(Part("a.par:1", 0), Part("b.par:1", 10), d, status, touching: true);
            Assert.Equal(invades, Count(r, "invade")); Assert.Equal(near, Count(r, "quaseEncosta")); Assert.Equal(touch, Count(r, "encosta")); Assert.Equal("", Unknown(r));
        }

        [Fact]
        public void Peca_enterrada_na_outra_tem_distancia_e_mesmo_assim_invade()
        {
            var inner = new Leaf { Path = "pino.par:1", Box = new double[] { 5, 5, 5, 15, 15, 15 } };
            Assert.Equal(1, Count(Scan(Part("bloco.par:1", 0, 20), inner, 5, 2), "invade"));
        }

        [Fact]
        public void Longe_nao_pergunta_nada_e_com_folga_nao_pergunta_a_interferencia()
        {
            Scan(Part("a.par:1", 0), Part("b.par:1", 10.6), 0.6, 1); Assert.Equal(0, _distances + _interferences);
            Scan(Part("a.par:1", 0), Part("b.par:1", 10.2), 0.2, 1); Assert.Equal(1, _distances); Assert.Equal(0, _interferences);
        }

        [Fact]
        public void O_que_nao_foi_medido_e_dito()
        {
            Leaf a = Part("a.par:1", 0), b = Part("b.par:1", 10);
            Assert.Contains("não mediu a folga: 1 (a.par:1 × b.par:1)", Unknown(Scan(a, b, null, 1)));
            Assert.Contains("encosta ou invade", Unknown(Scan(a, b, 0, -1)));
            Assert.Contains("interferência não verificada", Unknown(Scan(a, b, null, 5)));
            Assert.Contains("faltaram 1 de 1 pares", Unknown(Scan(a, b, 0, 2, stop: () => "acabou o tempo de 1 s")));
            Assert.Contains("sem caixa legível", Unknown(Scan(a, new Leaf { Path = "c.par:1" }, 0, 2)));
            b.Inactive = true; _distances = 0;
            Assert.Contains("ative as peças", Unknown(Scan(a, b, 0, 1))); Assert.Equal(0, _distances);
            Assert.Equal(1, Count(Scan(a, b, 0, 2), "invade")); // a invasão se verifica com a peça inativa
        }

        [Fact]
        public void Perder_o_Solid_Edge_nao_vira_par_nao_medido()
        {
            var s = new ClearanceScan { LimitMm = 1, Distance = (x, y) => { throw new COMException("caiu", unchecked((int)0x80010108)); }, Interferes = (x, y) => 1 };
            Assert.Throws<COMException>(() => s.Run(new List<Leaf> { Part("a.par:1", 0), Part("b.par:1", 10) }, null));
        }

        [Fact]
        public void Rosca_sai_a_parte_e_continua_contada()
        {
            var r = Scan(Part("placa.par:1", 0), Part("100.asm:1/paraf.par:3", 10), 0, 2, thread: "M6");
            Assert.Equal(0, Count(r, "invade")); Assert.Equal("paraf.par × placa.par (M6): 1 par", ((List<object>)r["possivelRosca"]).Single());
            Assert.Contains("0 invadem, 1 invadem e podem ser só rosca", (string)r["resumo"]);
        }

        [Fact]
        public void Pares_dos_mesmos_arquivos_viram_uma_linha_com_a_menor_folga()
        {
            var parts = new List<Leaf> { Part("placa.par:1", 0) }; for (int i = 1; i <= 3; i++) parts.Add(Part("m.asm:" + i + "/pino.par:1", 10));
            var s = new ClearanceScan { LimitMm = 0.5, Distance = (x, y) => new[] { x.File == y.File ? 9 : 0.1 * (5 - (y.Path[6] - '0')), 0, 0, 0, 0, 0, 0 }, Interferes = (x, y) => 1 };
            s.Run(parts, null);
            var line = (Dictionary<string, object>)((List<object>)s.Report(40, false)["quaseEncosta"]).Single();
            Assert.Equal(0.2, line["folga_mm"]); Assert.StartsWith("3 pares", (string)line["paresIguais"]);
        }

        [Fact]
        public void So_os_pares_das_escolhidas()
        {
            var l = new List<Leaf> { Part("a.par:1", 0), Part("b.par:1", 10), Part("c.par:1", 20) };
            Assert.Equal(2, ClearanceScan.Pairs(l, null, 0.5).Count);
            Assert.Equal("a.par:1", ClearanceScan.Pairs(l, new HashSet<Leaf> { l[0] }, 0.5).Single().Key.Path);
        }

        [Theory]
        [InlineData("201.par:1", true)] [InlineData("100.asm:1", true)] [InlineData("100.ASM:1/201.par:1", true)]
        [InlineData("201.par", false)] [InlineData("1.par:1", false)] [InlineData("", false)]
        public void Nome_da_ocorrencia(string spec, bool match) { Assert.Equal(match, Part("100.asm:1/201.par:1", 0).Matches(spec)); }

        public class Hole { public int TreatmentType { get; set; } public double ThreadNominalDiameter { get; set; } public string ThreadDescription { get; set; } }
        public class Cyl { public double Radius { get; set; } }
        public class CylFace { public Cyl Geometry { get; set; } }
        public class PartBody { public FakeList<CylFace> All = new FakeList<CylFace>(); public FakeList<CylFace> Faces(int q) { return q == 10 ? All : null; } }
        public class PartModel { public PartBody Body { get; } = new PartBody(); }
        public class PartDoc { public string FullName { get; set; } public FakeList<Hole> HoleDataCollection { get; } = new FakeList<Hole>(); public FakeList<PartModel> Models { get; } = new FakeList<PartModel>(); }
        public class Occ { public PartDoc OccurrenceDocument { get; set; } }

        private static Leaf Doc(string name, double thin, double[] cylinders, params double[] tapped)
        {
            var d = new PartDoc { FullName = name }; var m = new PartModel(); d.Models.All.Add(m);
            m.Body.All.All.AddRange(cylinders.Select(c => new CylFace { Geometry = new Cyl { Radius = c / 2000 } }));
            d.HoleDataCollection.All.AddRange(tapped.Select(t => new Hole { TreatmentType = t > 0 ? 37 : 44, ThreadNominalDiameter = Math.Abs(t) / 1000, ThreadDescription = "M" + t }));
            return new Leaf { Path = name + ":1", Source = new Occ { OccurrenceDocument = d }, Box = new[] { 0, 0, 0, thin, 100, 100 } };
        }

        [Fact]
        public void So_e_rosca_quando_o_cilindro_do_parafuso_e_o_do_furo_roscado()
        {
            Leaf plate = Doc("placa", 50, new[] { 5.0 }, 12, 6), m6 = Doc("m6", 12, new[] { 6.0, 12.0 });
            Assert.Equal("M6", new ThreadGuess().Of(plate, m6)); Assert.Equal("M6", new ThreadGuess().Of(m6, plate)); // a cabeça Ø12 não faz dele um M12
            Assert.Null(new ThreadGuess().Of(plate, Doc("m8", 13, new[] { 8.0, 13.0 })));
            Assert.Null(new ThreadGuess().Of(plate, Doc("bloco", 40, new[] { 6.0 })));        // grosso demais para parafuso
            Assert.Null(new ThreadGuess().Of(plate, Doc("placa2", 10, new[] { 6.0 }, -6)));   // tem furo próprio: é placa
            Assert.Null(new ThreadGuess().Of(Doc("lisa", 50, new[] { 6.0 }, -6), m6));        // furo sem rosca
        }

        [Fact]
        public void Avisa_so_quando_foi_a_medida_que_marcou_a_montagem()
        {
            Assert.Null(ClearanceTool.MarkNote(false, false)); Assert.Null(ClearanceTool.MarkNote(true, true)); Assert.Null(ClearanceTool.MarkNote(null, false));
            Assert.Contains("marcou a montagem", ClearanceTool.MarkNote(false, true));
            foreach (var n in new[] { ClearanceTool.MarkNote(null, true), ClearanceTool.MarkNote(false, null), ClearanceTool.MarkNote(null, null) }) Assert.StartsWith("Não deu para ler", n);
        }

        [Fact]
        public void E_so_leitura_e_espera_a_vez()
        {
            var t = Registry.All().Single(x => x.Name == "se_clearance");
            Assert.False(t.CanWrite); Assert.False(t.NoQueue); Assert.False(t.Ungated);
        }
    }
}
