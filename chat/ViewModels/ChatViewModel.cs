using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using SolidEdgeMcp.Chat.Engine;
using SolidEdgeMcp.Chat.SolidEdge;
using SolidEdgeMcp.Guide;

namespace SolidEdgeMcp.Chat.ViewModels
{
    /// <summary>
    /// A conversa. Tudo aqui roda na thread da janela: o que vem de fora entra por <c>post</c>.
    /// Nenhum comando daqui muda o modo da guia MCP; só explica onde o usuário clica.
    /// </summary>
    internal sealed class ChatViewModel : Observable, IDisposable
    {
        public const string PrivacyText =
@"Esta conversa usa o Claude Code instalado neste computador, com a sua conta da Anthropic.

O que você escreve e o que a IA lê do modelo (geometria, medidas, nomes de arquivo, propriedades e imagens da tela, quando pedidas) saem deste computador e vão para a Anthropic.

Não use com peça de cliente que tenha acordo de sigilo que proíba isso.

A IA só recebe as ferramentas do Solid Edge: não abre terminal, não mexe em arquivos e não navega na internet. Toda operação que altera pede a sua confirmação aqui, mesmo com a escrita liberada na guia MCP.";

        private const string CaptureTool = "se_screenshot";
        private readonly ISolidEdge _se;
        private readonly ConversationStore _store;
        private readonly ToolPolicy _policy;
        private readonly Func<IChatEngine?> _newEngine;
        private readonly Action<Action> _post;
        private IChatEngine? _engine;
        private AiItem? _writing;
        private ActiveDocument? _active;
        private string? _session, _resuming, _lastPrompt, _title, _askTitle;
        private string _document = "", _input = "", _status = "", _ai = "Claude Code", _usage = "";
        private GuideState _guide = GuideState.NotLoaded;
        private bool _busy, _stopping, _privacy, _useSelection, _seeScreen, _watchQueue, _ticking, _topmost = true, _disposed, _checking, _checkAgain, _checkFailed;
        private DateTime _stopAsked, _docAsked, _checkedAt;
        private int _turn;

        public ChatViewModel(ISolidEdge se, ConversationStore store, Func<IChatEngine?> newEngine, Action<Action> post)
        {
            _se = se; _store = store; _newEngine = newEngine; _post = post; _policy = new ToolPolicy(se);
            _privacy = !store.PrivacyAccepted;
            Send = new Command(DoSend, () => CanSend);
            Stop = new Command(DoStop, () => Busy && !_stopping);
            NewConversation = new Command(() => { Open(ConversationDocument, null, []); }, () => !Busy && Items.Count > 0);
            GoToDocument = new Command(() => OpenActive(), () => !Busy && OtherDocument);
            KeepConversation = new Command(() => { ConversationDocument = Key(_active!); _store.Save(ConversationDocument, _session, Items); }, () => !Busy && CanKeep);
            AcceptPrivacy = new Command(() => { _store.PrivacyAccepted = true; ShowPrivacy = false; });
        }

        public ObservableCollection<ChatItem> Items { get; } = [];
        public Command Send { get; }
        public Command Stop { get; }
        public Command NewConversation { get; }
        public Command GoToDocument { get; }
        public Command KeepConversation { get; }
        public Command AcceptPrivacy { get; }

        public string Input { get => _input; set => Set(ref _input, value); }
        public bool UseSelection { get => _useSelection; set => Set(ref _useSelection, value); }
        public bool SeeScreen { get => _seeScreen; set => Set(ref _seeScreen, value); }
        public bool CanSeeScreen => _policy.Has(CaptureTool);
        public bool ShowPrivacy { get => _privacy; private set => Set(ref _privacy, value); }
        public string Privacy => PrivacyText;
        public bool Topmost { get => _topmost; set => Set(ref _topmost, value); }
        public bool Busy { get => _busy; private set => Set(ref _busy, value); }
        public string Status { get => _status; private set => Set(ref _status, value); }
        public string Ai { get => _ai; private set => Set(ref _ai, value); }
        public string Usage { get => _usage; private set => Set(ref _usage, value); }
        public bool CanSend => !Busy && !ShowPrivacy && Input.Trim().Length > 0;

        public string ActiveName => _active?.Name is { Length: > 0 } n ? ChatItem.Visible(n) : "nenhum documento aberto";
        /// <summary>Caminho, ou nome quando nunca foi salvo, do documento desta conversa.</summary>
        public string ConversationDocument { get => _document; private set { if (Set(ref _document, value)) Raise(nameof(OtherDocument), nameof(CanKeep)); } }
        public bool OtherDocument => _active != null && Items.Count > 0 && !string.Equals(Key(_active), ConversationDocument, StringComparison.OrdinalIgnoreCase);
        /// <summary>A conversa começou antes de o documento ser salvo, e o ativo ainda não tem a sua: pode ser o mesmo. Só o usuário sabe.</summary>
        public bool CanKeep => OtherDocument && !ConversationStore.Persistent(ConversationDocument) && ConversationStore.Persistent(_active!.Path) && !_store.Has(_active.Path);

        public GuideState Guide
        {
            get => _guide;
            private set
            {
                if (!Set(ref _guide, value)) return;
                Raise(nameof(GuideText), nameof(GuideHelp));
                foreach (var t in Items.OfType<ToolItem>().Where(t => t.Asking)) t.Warning = WriteWarning();
            }
        }
        public string GuideText => Guide switch { GuideState.Write => "Escrita liberada", GuideState.Read => "Somente leitura", GuideState.Off => "Desligado", _ => "Guia MCP sem resposta" };
        public string GuideHelp => GuideClient.Explain(Guide);

        private string WriteWarning() => Guide switch
        {
            GuideState.Write => "",
            GuideState.Read => "A escrita está bloqueada. Para liberar, no Solid Edge abra a guia MCP e clique em \"Liberar escrita\"; depois volte aqui e permita. Se permitir agora, o que altera será recusado.",
            _ => GuideClient.Explain(Guide)
        };

        // ---------------------------------------------------------------- conversa

        private void DoSend()
        {
            var text = Input.Trim();
            var prompt = text; var shown = text;
            if (UseSelection) { prompt += "\n\n[Contexto da janela: o usuário selecionou algo no Solid Edge. Leia com se_selection.]"; shown += "\n(com a seleção)"; }
            if (SeeScreen && CanSeeScreen) { prompt += "\n\n[Contexto da janela: capture a tela com " + CaptureTool + " e olhe antes de responder.]"; shown += "\n(com a tela)"; }
            if (Items.Count == 0 && _active != null) ConversationDocument = Key(_active);
            Items.Add(new UserItem(shown));
            Input = ""; UseSelection = SeeScreen = false;
            Deliver(prompt);
        }

        private void Deliver(string prompt)
        {
            _turn++; Busy = true; _stopping = false; _writing = null; _lastPrompt = prompt; Status = "pensando…";
            try
            {
                if (_engine is not { Running: true })
                {
                    DropEngine();
                    var e = _newEngine();
                    if (e == null)
                    {
                        EndTurn("Não achei o Claude Code neste computador. Instale-o pelo site da Anthropic (claude.com/claude-code), entre com a sua conta e mande a mensagem de novo.");
                        return;
                    }
                    _engine = e; _resuming = _session;
                    e.Event += ev => _post(() => { if (ReferenceEquals(e, _engine)) On(ev); }); // evento atrasado de um motor trocado não entra
                    e.Start(_session);
                }
                _engine!.Send(prompt);
            }
            catch (Exception ex) { Log.Error("chat: " + ex); DropEngine(); EndTurn("Não consegui falar com o Claude Code: " + ex.Message); }
        }

        private void On(ChatEvent e)
        {
            switch (e)
            {
                case Ready r:
                    _resuming = null; if (r.SessionId.Length > 0) _session = r.SessionId;
                    Ai = r.Model.Length > 0 ? "Claude Code · " + r.Model : "Claude Code";
                    if (!r.SolidEdgeConnected) Items.Add(new NoticeItem("O servidor do Solid Edge não respondeu ao Claude Code. A IA está sem as ferramentas nesta resposta."));
                    break;
                case TextDelta d: Writing().Text += d.Text; Status = "respondendo…"; break;
                case TextDone d: Writing().Text = d.Text; _writing = null; break;
                case ToolStarted t:
                    _writing = null;
                    if (Find(t.Id) == null) Items.Add(new ToolItem(t.Id, t.Name, TitleOf(t.Name), t.InputJson));
                    Status = "usando o Solid Edge…";
                    break;
                case ToolFinished f when Find(f.Id) is { } item:
                    item.Output = f.Text;
                    if (item.State is ToolState.Running or ToolState.Asking) item.State = f.IsError ? ToolState.Failed : ToolState.Done;
                    Status = "pensando…";
                    break;
                case PlanUsage u:
                    Usage = string.Join(" · ", new[] { (u.FiveHours, "5 h"), (u.SevenDays, "7 dias") }.Where(x => x.Item1 != null).Select(x => Math.Round(x.Item1!.Value * 100) + "% em " + x.Item2));
                    break;
                case TurnEnded t:
                    if (_resuming != null && !_stopping && StreamJson.IsGone(t.Error)) StartOver();
                    else if (t.LoginNeeded)
                    {
                        var login = _engine?.LoginCommand;
                        DropEngine();
                        EndTurn("O login do Claude Code neste computador venceu. Abra o PowerShell, rode o comando abaixo, entre com a sua conta e mande a mensagem de novo. Esta janela não vê a sua senha.\n" + login);
                    }
                    else EndTurn(t.IsError && !_stopping ? "O Claude Code não terminou a resposta: " + (t.Error.Length > 0 ? t.Error : "sem detalhe.") : null);
                    break;
                case EngineExited x:
                    if (_resuming != null && !_stopping && StreamJson.IsGone(x.Error)) { StartOver(); break; }
                    DropEngine();
                    if (Busy) EndTurn(_stopping ? null : "O Claude Code fechou no meio da resposta. " + x.Error);
                    break;
            }
        }

        /// <summary>O Claude Code não tem mais a conversa: a mesma mensagem vai para uma nova.</summary>
        private void StartOver()
        {
            DropEngine(); _session = null; Log.Warn("chat: a conversa a retomar não existe mais");
            Items.Add(new NoticeItem("Não consegui retomar a conversa anterior. A IA recomeça sem lembrar do que está acima."));
            Deliver(_lastPrompt!);
        }

        private AiItem Writing()
        {
            if (_writing == null) Items.Add(_writing = new AiItem());
            return _writing;
        }

        private ToolItem? Find(string id) => id.Length == 0 ? null : Items.OfType<ToolItem>().LastOrDefault(t => t.Id == id);
        private string TitleOf(string name) => name == ClaudeEngine.SearchTool ? "Procurar ferramenta" : _policy.Info(name) is { } i ? i.Title : ToolPolicy.ShortName(name);

        private void EndTurn(string? notice)
        {
            foreach (var t in Items.OfType<ToolItem>()) t.Cancel();
            _writing = null;
            if (_stopping) { Items.Add(new NoticeItem("Você parou a resposta.")); _watchQueue = true; }
            if (notice != null) Items.Add(new NoticeItem(notice));
            Status = ""; Busy = _stopping = false; _title = null; // a IA pode ter trocado o documento: ler de novo
            Raise(nameof(OtherDocument), nameof(CanKeep));
            _store.Save(ConversationDocument, _session, Items);
            if (_watchQueue) Tick(); // sem esperar os dois segundos: o usuário acabou de clicar em Parar
        }

        private void DoStop()
        {
            _stopping = true; _stopAsked = DateTime.UtcNow; Status = "parando…";
            foreach (var t in Items.OfType<ToolItem>()) t.Cancel();
            try { _engine?.Stop(); } catch (Exception ex) { Log.Warn("chat: parar: " + ex.Message); DropEngine(); EndTurn(null); }
        }

        private void DropEngine() { var e = _engine; _engine = null; _resuming = null; e?.Dispose(); }

        private void Open(string document, string? session, List<ChatItem> items)
        {
            DropEngine(); _policy.Forget();
            _session = session; _writing = null; Items.Clear();
            foreach (var i in items) Items.Add(i);
            ConversationDocument = document; Raise(nameof(OtherDocument), nameof(CanKeep));
        }

        private void OpenActive()
        {
            var key = Key(_active!); var s = _store.Load(key);
            Open(key, s.Session, s.Items);
        }

        private static string Key(ActiveDocument d) => d.Path.Length > 0 ? d.Path : d.Name;

        // ---------------------------------------------------------------- confirmação

        /// <summary>Chamado pelo pipe de confirmação, de outra thread.</summary>
        public Task<ConfirmAnswer> Confirm(ConfirmRequest r)
        {
            var done = new TaskCompletionSource<ConfirmAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
            _post(async () =>
            {
                try { done.TrySetResult(await Decide(r)); }
                catch (Exception ex) { Log.Error("chat: confirmação: " + ex); done.TrySetResult(new ConfirmAnswer(false, "A janela falhou ao perguntar; a operação não foi feita.")); }
            });
            return done.Task;
        }

        private async Task<ConfirmAnswer> Decide(ConfirmRequest r)
        {
            var turn = _turn;
            bool Over() => _disposed || !Busy || _stopping || turn != _turn; // parou, ou já é outra resposta
            var stopped = new ConfirmAnswer(false, "O usuário parou a conversa.");
            var what = await _policy.Decide(r.Tool);
            if (Over()) return stopped;
            if (what == Decision.Allow) return new ConfirmAnswer(true);
            if (what == Decision.Deny) return new ConfirmAnswer(false, "Só as ferramentas do Solid Edge podem ser usadas aqui.");
            var item = Find(r.ToolUseId);
            if (item == null) Items.Add(item = new ToolItem(r.ToolUseId, r.Tool, TitleOf(r.Tool), ""));
            while (true)
            {
                item.Warning = WriteWarning(); item.Seen = null; _askTitle = null;
                Status = "esperando a sua confirmação";
                var answer = item.Ask(r.Tool, TitleOf(r.Tool), Json.Serialize(r.Input, true), _policy.CanRemember(r.Tool), () => _policy.Remember(r.Tool));
                _ = CheckDocument(false);
                var a = await answer;
                if (Over()) return a.Allow ? stopped : a;
                Status = a.Allow ? "usando o Solid Edge…" : "pensando…";
                if (!a.Allow || item.Seen is not { } seen) return a;
                // O usuário pode ter trocado de documento logo antes do clique: vale o que ele viu no cartão.
                var now = await _se.Document();
                if (Over()) return stopped;
                if (now == null || string.Equals(Key(now), Key(seen), StringComparison.OrdinalIgnoreCase)) return a;
                Items.Add(new NoticeItem("O documento ativo mudou antes da sua resposta, e nada foi feito. Confira o nome no pedido e responda de novo."));
            }
        }

        private List<ToolItem> Asking() => Items.OfType<ToolItem>().Where(t => t.Asking).ToList();

        /// <summary>Põe nas perguntas da tela o documento que está ativo agora: é nele que a operação cairia.</summary>
        /// <param name="changed">O que está no cartão já não vale: some até a leitura voltar.</param>
        private async Task CheckDocument(bool changed)
        {
            if (_checking) { _checkAgain = true; return; }
            _checking = true;
            try
            {
                do
                {
                    _checkAgain = false;
                    foreach (var t in Asking().Where(t => changed || t.Seen == null)) { t.Seen = null; t.Document = "conferindo…"; }
                    var d = await _se.Document();
                    if (_disposed) return;
                    _checkFailed = d == null; _checkedAt = DateTime.UtcNow;
                    if (d != null) SetActive(d);
                    foreach (var t in Asking()) { t.Seen = d; t.Document = d == null ? "não deu para conferir agora" : ActiveName; }
                } while (_checkAgain);
            }
            catch (Exception ex) { Log.Warn("chat: documento: " + ex.Message); }
            finally { _checking = false; }
        }

        // ---------------------------------------------------------------- estado do Solid Edge

        /// <summary>A cada dois segundos, pela janela.</summary>
        public async void Tick()
        {
            if (_ticking || _disposed) return;
            _ticking = true;
            try
            {
                var (guide, title, holder) = await Task.Run(() => (_se.Guide(), _se.WindowTitle(), _watchQueue ? _se.Holder() : null));
                Guide = guide;
                if (Asking().Count > 0 && (title != _askTitle || (_checkFailed && DateTime.UtcNow - _checkedAt > TimeSpan.FromSeconds(10)))) { var changed = _askTitle != null; _askTitle = title; _ = CheckDocument(changed); }
                if (_watchQueue)
                {
                    if (!Busy) Status = holder == null ? "" : "O Solid Edge ainda está terminando: " + holder;
                    _watchQueue = holder != null && !Busy;
                }
                if (_stopping && DateTime.UtcNow - _stopAsked > TimeSpan.FromSeconds(10)) { DropEngine(); EndTurn(null); } // não atendeu o pedido de parar
                if (!Busy && !_watchQueue && (title != _title || (_active == null && DateTime.UtcNow - _docAsked > TimeSpan.FromSeconds(10))))
                {
                    _title = title; _docAsked = DateTime.UtcNow;
                    if (!CanSeeScreen) { await _policy.Refresh(); Raise(nameof(CanSeeScreen)); }
                    SetActive(await _se.Document());
                    if (_active != null && Items.Count == 0 && !Busy && ConversationDocument != Key(_active)) OpenActive();
                }
            }
            catch (Exception ex) { Log.Warn("chat: estado: " + ex.Message); }
            finally { _ticking = false; }
        }

        private void SetActive(ActiveDocument? d) { if (_active == d) return; _active = d; Raise(nameof(ActiveName), nameof(OtherDocument), nameof(CanKeep)); }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var t in Items.OfType<ToolItem>()) t.Cancel();
            if (Busy) _store.Save(ConversationDocument, _session, Items);
            DropEngine(); _se.Dispose();
        }
    }
}
