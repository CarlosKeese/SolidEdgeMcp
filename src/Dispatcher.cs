using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace SolidEdgeMcp
{
    /// <summary>
    /// Separa a leitura do stdin da execução das ferramentas. Só tools/call vai para a fila, atendida em
    /// ordem pela thread STA (Run); o resto responde na hora, mesmo com uma ferramenta rodando no SE.
    ///
    /// Uma operação que já está no SE não tem como ser interrompida. Cancelar faz o que é seguro:
    ///   - chamada ainda na fila, ou esperando outro cliente (SeQueue): nunca chega ao SE;
    ///   - chamada em andamento: termina no SE, e a resposta não é enviada.
    /// </summary>
    internal sealed class Dispatcher
    {
        private sealed class Job
        {
            public Dictionary<string, object> Msg;
            public string Key, Tool;
            public object ProgressToken;
        }

        private readonly McpServer _server;
        private readonly TimeSpan _progressEvery;
        private readonly BlockingCollection<Job> _queue = new BlockingCollection<Job>();
        private readonly ConcurrentDictionary<string, bool> _pending = new ConcurrentDictionary<string, bool>(); // valor: cancelado?

        public Dispatcher(McpServer server, TimeSpan? progressEvery = null)
        {
            _server = server;
            _progressEvery = progressEvery ?? TimeSpan.FromSeconds(5);
        }

        /// <summary>Uma linha do stdin (thread de leitura).</summary>
        public void Post(string line)
        {
            Dictionary<string, object> error;
            var msg = _server.Parse(line, out error);
            if (msg == null) { _server.Send(error); return; }

            object id;
            bool hasId = msg.TryGetValue("id", out id) && id != null;
            var method = Json.Method(msg);
            var prms = Json.Obj(msg, "params");

            if (!hasId && method == "notifications/cancelled")
            {
                object target = null;
                if (prms != null) prms.TryGetValue("requestId", out target);
                var key = Json.Serialize(target);
                // Só o que está pendente: id já respondido não fica guardado.
                Log.Info("cliente cancelou o pedido " + key + (_pending.TryUpdate(key, true, false) ? "" : " (já respondido)"));
                return;
            }
            if (hasId && method == "tools/call")
            {
                object token = null;
                var meta = Json.Obj(prms, "_meta");
                if (meta != null) meta.TryGetValue("progressToken", out token);
                var job = new Job { Msg = msg, Key = Json.Serialize(id), Tool = Json.Str(prms, "name", "?"), ProgressToken = token };
                _pending[job.Key] = false;
                _queue.Add(job);
                return;
            }
            _server.Send(_server.Handle(msg, null));
        }

        /// <summary>Fim do stdin: Run atende o que já está na fila e volta.</summary>
        public void Complete() { _queue.CompleteAdding(); }

        /// <summary>Atende a fila até Complete. Toda chamada COM acontece aqui.</summary>
        public void Run()
        {
            foreach (var job in _queue.GetConsumingEnumerable())
            {
                try
                {
                    if (Cancelled(job)) { Log.Info(job.Tool + " cancelada na fila: não chegou ao SE"); continue; }
                    Dictionary<string, object> response;
                    using (var ticker = job.ProgressToken == null ? null : new Ticker(this, job))
                        response = _server.Handle(job.Msg, ticker == null ? null : (Action<string>)ticker.Step,
                            () => Cancelled(job) || _queue.IsAddingCompleted);
                    if (Cancelled(job)) { Log.Info(job.Tool + " terminou depois do cancelamento: resposta descartada"); continue; }
                    _server.Send(response);
                }
                finally { bool ignored; _pending.TryRemove(job.Key, out ignored); }
            }
        }

        private bool Cancelled(Job job) { bool c; return _pending.TryGetValue(job.Key, out c) && c; }

        /// <summary>Avisos de progresso: a cada etapa que a ponte manda e, sem etapa, de tempos em tempos. Nenhum sai depois da resposta.</summary>
        private sealed class Ticker : IDisposable
        {
            private readonly Dispatcher _owner;
            private readonly Job _job;
            private readonly Stopwatch _clock = Stopwatch.StartNew();
            private readonly object _gate = new object();
            private readonly Timer _timer;
            private string _step;
            private int _count;
            private bool _done;

            public Ticker(Dispatcher owner, Job job)
            {
                _owner = owner; _job = job;
                _timer = new Timer(x => Send(null), null, owner._progressEvery, owner._progressEvery);
            }

            public void Step(string text) { Send(text); }

            private void Send(string step)
            {
                lock (_gate)
                {
                    if (_done || _owner.Cancelled(_job)) return;
                    if (step != null) _step = step;
                    var head = _job.Tool + " (" + (int)_clock.Elapsed.TotalSeconds + " s): ";
                    try
                    {
                        _owner._server.Send(new Dictionary<string, object>
                        {
                            { "jsonrpc", "2.0" }, { "method", "notifications/progress" },
                            { "params", new Dictionary<string, object>
                                {
                                    { "progressToken", _job.ProgressToken },
                                    { "progress", ++_count }, // só cresce; o tempo repetiria em duas etapas no mesmo segundo
                                    { "message", head + (_step ?? "o Solid Edge ainda está executando") }
                                } }
                        });
                    }
                    catch { }
                }
            }

            public void Dispose() { lock (_gate) _done = true; _timer.Dispose(); }
        }
    }
}
