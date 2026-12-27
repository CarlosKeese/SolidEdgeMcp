using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SolidEdgeMcp.AutoEdm;
using SolidEdgeMcp.Com;
using SolidEdgeMcp.Guide;
using SolidEdgeMcp.Tools;
using Xunit;

namespace SolidEdgeMcp.Tests
{
    /// <summary>Alvo das operações do lote: anota cada chamada que chegou.</summary>
    public class Bench
    {
        public readonly List<string> Seen = new List<string>();
        public Action OnMake;
        public FakeDoc Doc;
        public object Make(string name) { Seen.Add("Make " + name); OnMake?.Invoke(); return new BenchPart { Name = name }; }
        public void Join(object a, object b) { Seen.Add("Join " + ((BenchPart)a).Name + "+" + ((BenchPart)b).Name); }
        public object MakeBad() { Seen.Add("MakeBad"); return Doc.Add("Furo 9", 1216476311); }
        public object GetBad() { Seen.Add("GetBad"); return new FakeFeature { Status = 1216476311 }; }
        public object GetNothing() { return null; }
        public int GetNumber() { return 7; }
        public void Break() { Seen.Add("Break"); throw new InvalidOperationException("quebrou no meio"); }
        public void Undo() { Doc.Undo = 0; }
        public void GetPair(ref int a) { a = 5; }
        public string GetText(string s) { return s; }
    }

    public class BenchPart { public string Name { get; set; } = ""; public BenchPart GetTwin(int n) { return new BenchPart { Name = Name + n }; } }

    /// <summary>Lote de operações (docs/PLANO_LOTE.md).</summary>
    public class BatchTests : IDisposable
    {
        private readonly FakeDoc _doc = new FakeDoc();
        private readonly Bench _bench;
        private readonly string _h;
        private readonly TimeSpan _max = BatchTool.MaxTime;
        private readonly McpServer _server;

        public BatchTests()
        {
            var app = new FakeApp(_doc); ChangeCheck.App = () => app;
            _bench = new Bench { Doc = _doc }; _h = Handles.Register(_bench);
            Config.AllowWrite = true; FakeGuide.Set(GuideState.Write);
            _server = new McpServer(new StringWriter(), new AutoEdmBridge("SolidEdgeMcp.Test.ausente." + Guid.NewGuid().ToString("N"), () => AddInPresence.NotInstalled));
            _server.Handle(new Dictionary<string, object> { { "id", 1 }, { "method", "initialize" }, { "params", new Dictionary<string, object> { { "protocolVersion", "2025-11-25" } } } }, null);
        }

        public void Dispose()
        {
            // O que o lote liga para si não pode sobrar para a chamada seguinte.
            Assert.Null(Handles.Names); Assert.False(ArgBuilder.Strict); Assert.Null(WriteGate.Accepted);
            BatchTool.MaxTime = _max; ChangeCheck.App = ChangeCheck.ConnectedApp; ChangeCheck.ForgetSlow(); Handles.Clear();
            Config.AllowWrite = false; WriteGate.Probe = null; FakeGuide.Reset();
        }

        private Dictionary<string, object> Call(string tool, string args, out bool isError, Action<string> progress = null, Func<bool> giveUp = null)
        {
            var r = _server.Handle(new Dictionary<string, object> { { "id", 2 }, { "method", "tools/call" },
                { "params", new Dictionary<string, object> { { "name", tool }, { "arguments", Json.Parse(args.Replace("$H", _h)) } } } }, progress, giveUp);
            var result = Json.Obj((Dictionary<string, object>)Json.Parse(Json.Serialize(r)), "result");
            isError = (bool)result["isError"];
            var text = Json.Str((Dictionary<string, object>)Json.Arr(result, "content")[0], "text");
            return text.StartsWith("{") ? (Dictionary<string, object>)Json.Parse(text) : new Dictionary<string, object> { { "texto", text } };
        }

        private Dictionary<string, object> Ok(string ops) { bool e; var r = Call("se_batch", "{\"ops\":" + ops + "}", out e); Assert.False(e, Json.Serialize(r)); return r; }
        private Dictionary<string, object> Stops(string ops, Action<string> progress = null, Func<bool> giveUp = null)
        {
            bool e; var r = Call("se_batch", "{\"ops\":" + ops + "}", out e, progress, giveUp); Assert.True(e, Json.Serialize(r)); return r;
        }
        private static string Why(Dictionary<string, object> r) { return Json.Str(Json.Obj(r, "parou"), "erro"); }
        private const string A = "{\"as\":\"a\",\"target\":\"$H\",\"member\":\"Make\",\"args\":[\"A\"]}", B = "{\"as\":\"b\",\"target\":\"$H\",\"member\":\"Make\",\"args\":[\"B\"]}";

        // ---------------------------------------------------------------- resultados com nome

        [Fact]
        public void O_resultado_de_uma_serve_a_outra_no_alvo_e_nos_argumentos()
        {
            var r = Ok("[" + A + ",{\"as\":\"b\",\"target\":\"a\",\"member\":\"GetTwin\",\"args\":[2]},{\"target\":\"$H\",\"member\":\"Join\",\"args\":[\"@a\",{\"$handle\":\"b\"}]},{\"target\":\"$H\",\"member\":\"Join\",\"args\":[{\"$path\":\"a.GetTwin(3)\"},\"@A\"]}]");
            Assert.Equal(new[] { "Make A", "Join A+A2", "Join A3+A" }, _bench.Seen);
            Assert.Equal("4 de 4", r["feitas"]);
            var objs = Json.Obj(r, "objetos");
            Assert.Equal(new[] { "a", "b" }, objs.Keys);
            Assert.IsType<BenchPart>(Handles.Resolve(((string)objs["b"]).Split(' ')[0])); // o handle continua valendo depois
            Assert.False(r.ContainsKey("valores")); // método sem retorno não ocupa a resposta
        }

        [Fact]
        public void Valor_e_argumento_de_saida_voltam_pela_operacao()
        {
            var r = Ok("[{\"as\":\"n\",\"target\":\"$H\",\"member\":\"GetNumber\"},{\"as\":\"par\",\"target\":\"$H\",\"member\":\"GetPair\",\"args\":[{\"$out\":\"int\"}]},{\"target\":\"$H\",\"member\":\"GetNothing\"},{\"target\":\"$H.GetNumber()\"},{\"target\":\"$H.GetNothing()\"}]");
            var v = Json.Obj(r, "valores");
            Assert.Equal(7, v["n"]); Assert.Equal(7, v["4"]); Assert.True(v.ContainsKey("5")); Assert.Null(v["5"]); Assert.False(v.ContainsKey("3"));
            Assert.Equal(5, Json.Obj(Json.Obj(r, "outArgs"), "par")["0"]); Assert.False(v.ContainsKey("par"));
        }

        [Fact]
        public void Texto_com_arroba_passa_com_string()
        {
            Assert.Equal("@fulano", Json.Obj(Ok("[{\"target\":\"$H\",\"member\":\"GetText\",\"args\":[{\"$string\":\"@fulano\"}]}]"), "valores")["1"]);
        }

        [Fact]
        public void O_nome_nao_vale_na_chamada_seguinte()
        {
            Ok("[" + A + "]");
            Assert.Contains("lote recusado", ((string)Stops("[{\"target\":\"a.Name\"}]")["texto"]).ToLowerInvariant());
            bool e; Call("se_call", "{\"target\":\"$H\",\"member\":\"Join\",\"args\":[\"@a\",\"@a\"]}", out e);
            Assert.True(e); Assert.Equal(new[] { "Make A" }, _bench.Seen);
        }

        // ---------------------------------------------------------------- recusado antes de executar

        [Theory]
        [InlineData("[]", "Informe 'ops'")]
        [InlineData("[1]", "tem de ser um objeto")]
        [InlineData("[{\"member\":\"X\"}]", "falta 'target'")]
        [InlineData("[{\"target\":\"doc\",\"args\":[1]}]", "pedem 'member'")]
        [InlineData("[{\"target\":\"doc\",\"member\":\"X\",\"kind\":\"set\"}]", "kind deve ser")]
        [InlineData("[{\"target\":\"doc\",\"nome\":\"x\"}]", "campo desconhecido 'nome'")]
        [InlineData("[" + A + "," + A + "]", "Operação 2: o nome 'a' já foi usado")]
        [InlineData("[{\"as\":\"h2\",\"target\":\"doc\"}]", "reservado")] [InlineData("[{\"as\":\"Doc\",\"target\":\"doc\"}]", "reservado")]
        [InlineData("[{\"as\":\"2x\",\"target\":\"doc\"}]", "só pode ter letras")]
        [InlineData("[" + A + ",{\"target\":\"perfi.Holes2d\"}]", "Operação 2: o caminho 'perfi.Holes2d'")]
        [InlineData("[{\"target\":\"$H\",\"member\":\"Join\",\"args\":[\"@a\",1]}," + A + "]", "Operação 1: \"@a\" não é handle nem resultado anterior")]
        [InlineData("[{\"as\":\"a\",\"target\":\"a.GetTwin(1)\"}]", "tem de começar por")]
        [InlineData("[" + A + ",{\"target\":\"$H\",\"member\":\"Join\",\"args\":[{\"$array\":\"SolidEdgePart.Profile\",\"items\":[\"@zz\"]}]}]", "\"@zz\"")]
        [InlineData("[" + A + ",{\"target\":\"h99999.Name\"}]", "o handle 'h99999' não existe")]
        [InlineData("[" + A + ",{\"target\":\"a.Item(@b)\"}]", "'b' não é handle")]
        public void Lote_com_engano_nao_executa_nada(string ops, string expected)
        {
            var r = Stops(ops);
            Assert.Contains("nada foi executado", (string)r["texto"]); Assert.Contains(expected, (string)r["texto"]);
            Assert.Empty(_bench.Seen); Assert.Equal(0, _doc.Reads);
        }

        [Fact]
        public void Lista_longa_demais_e_recusada()
        {
            var ops = Enumerable.Repeat("{\"target\":\"$H\",\"member\":\"GetNumber\"}", BatchTool.MaxOps + 1).ToArray();
            Assert.Contains("limite é 40", (string)Stops("[" + string.Join(",", ops) + "]")["texto"]);
            Ok("[" + string.Join(",", ops.Skip(1)) + "]");
        }

        // ---------------------------------------------------------------- parar

        [Fact]
        public void Para_no_primeiro_erro_e_diz_o_que_ja_foi_feito()
        {
            _bench.OnMake = _doc.Hole;
            var r = Stops("[" + A + ",{\"target\":\"$H\",\"member\":\"Break\"}," + B + ",{\"target\":\"b.Name\"}]");
            Assert.Equal(new[] { "Make A", "Break" }, _bench.Seen);
            Assert.Equal("1 de 4", r["feitas"]); Assert.Equal(2, Json.Obj(r, "parou")["op"]); Assert.Contains("quebrou no meio", Why(r));
            Assert.Equal("3 a 4", r["naoExecutadas"]); Assert.Contains("não repita", (string)r["atencao"]);
            Assert.Contains("a", Json.Obj(r, "objetos").Keys); Assert.Contains("faces 6 → 7", (string)r["conferencia"]);
        }

        [Fact]
        public void Para_na_feature_com_falha_que_criou_e_nao_na_que_so_leu()
        {
            Ok("[{\"as\":\"velha\",\"target\":\"$H\",\"member\":\"GetBad\"},{\"target\":\"$H\",\"member\":\"GetNumber\"}]");
            var r = Stops("[{\"target\":\"$H\",\"member\":\"MakeBad\"}," + A + "]");
            Assert.Equal(new[] { "GetBad", "MakeBad" }, _bench.Seen);
            Assert.Contains("FALHA", Why(r)); Assert.Contains("igFeatureFailed", (string)Json.Obj(r, "objetos")["1"]); // sem nome, mas precisa dele para apagar
            Assert.Contains("Furo 9 entrou com FALHA", (string)Json.Arr(r, "avisos").Single());
        }

        [Fact]
        public void Resultado_nulo_nao_vira_argumento()
        {
            var r = Stops("[{\"as\":\"nada\",\"target\":\"$H\",\"member\":\"GetNothing\"},{\"target\":\"$H\",\"member\":\"Join\",\"args\":[\"@nada\",\"@nada\"]}]");
            Assert.Contains("'nada' veio nulo", Why(r)); Assert.Empty(_bench.Seen);
        }

        [Fact]
        public void Tempo_e_cancelamento_param_entre_operacoes()
        {
            BatchTool.MaxTime = TimeSpan.Zero;
            var r = Stops("[" + A + "," + B + "]");
            Assert.Equal("1 de 2", r["feitas"]); Assert.Contains("passou de", Why(r));
            BatchTool.MaxTime = _max; _bench.Seen.Clear();

            var steps = new List<string>();
            r = Stops("[" + A + "," + B + "]", steps.Add, () => _bench.Seen.Count > 0);
            Assert.Equal(new[] { "Make A" }, _bench.Seen); Assert.Contains("cancelado", Why(r));
            Assert.Equal("operação 1 de 2: " + _h + ".Make", steps.Single());
        }

        // ---------------------------------------------------------------- trava

        [Fact]
        public void Sem_escrita_liberada_nao_comeca()
        {
            FakeGuide.Set(GuideState.Read);
            var r = Stops("[{\"target\":\"$H\",\"member\":\"GetBad\"}," + A + "]");
            Assert.Contains("nada foi executado", (string)r["texto"]); Assert.Contains("Operação 2", (string)r["texto"]); Assert.Contains("Liberar escrita", (string)r["texto"]);
            Assert.Empty(_bench.Seen);
            Ok("[{\"target\":\"$H\",\"member\":\"GetNumber\"}]"); // só leitura continua valendo
        }

        [Fact]
        public void Escrita_desligada_no_meio_recusa_a_proxima()
        {
            _bench.OnMake = () => FakeGuide.Set(GuideState.Read);
            var r = Stops("[" + A + ",{\"target\":\"$H\",\"member\":\"GetNumber\"}," + B + "]");
            Assert.Equal(new[] { "Make A" }, _bench.Seen);
            Assert.Equal("2 de 3", r["feitas"]); Assert.False(r.ContainsKey("naoExecutadas")); Assert.Contains("Liberar escrita", Why(r));
        }

        // ---------------------------------------------------------------- conferência

        [Fact]
        public void Uma_conferencia_para_o_lote_inteiro()
        {
            _bench.OnMake = _doc.Hole;
            var r = Ok("[" + A + "," + B + "]");
            Assert.Contains("features 1 → 3", (string)r["conferencia"]);
            Assert.Equal(2, _doc.Reads); // uma foto antes, outra depois
        }

        [Fact]
        public void Lote_que_so_le_nao_tira_foto()
        {
            Assert.False(Ok("[{\"target\":\"$H\",\"member\":\"GetNumber\"}]").ContainsKey("conferencia")); Assert.Equal(0, _doc.Reads);
        }

        [Fact]
        public void Undo_dentro_do_lote_nao_acusa_perda_do_historico()
        {
            Assert.False(Ok("[{\"target\":\"$H\",\"member\":\"Undo\"}]").ContainsKey("avisos"));
        }

        [Fact]
        public void Anuncia_se_como_escrita_destrutiva()
        {
            var t = Registry.All().Single(x => x.Name == "se_batch");
            var hints = Json.Obj(t.Describe(), "annotations");
            Assert.Equal(false, hints["readOnlyHint"]); Assert.Equal(true, hints["destructiveHint"]); Assert.False(t.NoQueue); Assert.False(t.Ungated);
        }
    }
}
