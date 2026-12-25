using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using SolidEdgeMcp.Chat.Engine;
using SolidEdgeMcp.Chat.SolidEdge;

namespace SolidEdgeMcp.Chat.ViewModels
{
    internal abstract class ChatItem : Observable
    {
        /// <summary>Caracteres invisíveis que invertem ou escondem texto: o usuário tem de ver o que aprova.</summary>
        internal static string Visible(string s) => Hidden.Replace(s, m => string.Concat(m.Value.Select(c => "\\u" + ((int)c).ToString("X4"))));
        // Controle, formato e separadores de linha, por categoria; os que aparecem em branco sem ser espaço; e os de etiqueta (U+E0000 em diante).
        private static readonly Regex Hidden = new(@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}\u00AD\u034F\u115F\u1160\u180E\u2060-\u2069\u2800\u3164\uFFA0-[\r\n\t]]|\uDB40[\uDC00-\uDFFF]");
        internal static string Cut(string s, int max) => s.Length <= max ? s : s.Substring(0, max) + "\n… (" + (s.Length - max) + " caracteres a mais)";
    }

    internal sealed class UserItem(string text) : ChatItem { public string Text { get; } = text; }
    internal sealed class NoticeItem(string text) : ChatItem { public string Text { get; } = text; }

    internal sealed class AiItem : ChatItem
    {
        private string _text = "";
        public string Text { get => _text; set => Set(ref _text, value); }
        public Command Copy => new(() => { try { System.Windows.Clipboard.SetDataObject(Text); } catch (System.Runtime.InteropServices.ExternalException) { } }); // área de transferência ocupada
    }

    internal enum ToolState { Running, Asking, Done, Failed, Denied, Stopped }

    /// <summary>Uma chamada de ferramenta. Quando altera algo, a confirmação aparece no próprio cartão.</summary>
    internal sealed class ToolItem : ChatItem
    {
        private const int MaxOutput = 20000;
        private TaskCompletionSource<ConfirmAnswer>? _answer;
        private Action _remember = delegate { };
        private string _title, _input, _output = "", _document = "", _warning = "";
        private ToolState _state = ToolState.Running;
        private bool _expanded, _canRemember;

        public ToolItem(string id, string name, string title, string input)
        {
            Id = id; Name = name; _title = title; _input = Visible(input);
            Allow = new Command(() => Answer(true, false), () => State == ToolState.Asking);
            AllowAlways = new Command(() => Answer(true, true), () => State == ToolState.Asking && CanRemember);
            Deny = new Command(() => Answer(false, false), () => State == ToolState.Asking);
        }

        public string Id { get; }
        public string Name { get; private set; }
        public string Title { get => _title; private set => Set(ref _title, value); }
        /// <summary>Inteiros, sem corte: é o que se aprova.</summary>
        public string Input { get => _input; private set => Set(ref _input, value); }
        public string Output { get => _output; set => Set(ref _output, Cut(Visible(value), MaxOutput)); }
        public string Document { get => _document; set => Set(ref _document, value); }
        /// <summary>O documento que o usuário viu no cartão; null enquanto não foi lido.</summary>
        public ActiveDocument? Seen { get; set; }
        /// <summary>Por que a operação seria recusada agora (guia em leitura); muda enquanto a pergunta está na tela.</summary>
        public string Warning { get => _warning; set => Set(ref _warning, value); }
        public bool CanRemember { get => _canRemember; private set => Set(ref _canRemember, value); }
        public bool Expanded { get => _expanded; set => Set(ref _expanded, value); }
        public ToolState State { get => _state; set { if (Set(ref _state, value)) Raise(nameof(StateText), nameof(Asking)); } }
        public bool Asking => State == ToolState.Asking;
        public string StateText => State switch
        {
            ToolState.Running => "executando…", ToolState.Asking => "espera a sua confirmação", ToolState.Done => "feito",
            ToolState.Failed => "falhou", ToolState.Denied => "negado", _ => "interrompido"
        };

        public Command Allow { get; }
        public Command AllowAlways { get; }
        public Command Deny { get; }

        /// <summary>Mostra exatamente o pedido que será executado, e não o que a conversa disse antes.</summary>
        public Task<ConfirmAnswer> Ask(string name, string title, string input, bool canRemember, Action remember)
        {
            Name = Visible(name); Title = Visible(title); Input = Visible(input); CanRemember = canRemember; _remember = remember;
            _answer = new TaskCompletionSource<ConfirmAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
            Expanded = true; State = ToolState.Asking;
            return _answer.Task;
        }

        private void Answer(bool allow, bool always)
        {
            if (always) _remember();
            State = allow ? ToolState.Running : ToolState.Denied; Expanded = false;
            _answer?.TrySetResult(allow ? new ConfirmAnswer(true) : new ConfirmAnswer(false, "O usuário negou na janela do chat. Não tente de novo por outro caminho; pergunte o que ele prefere."));
        }

        /// <summary>Parou ou a janela fechou: o que esperava resposta vira recusa.</summary>
        public void Cancel()
        {
            if (State is not (ToolState.Asking or ToolState.Running)) return;
            State = ToolState.Stopped; Expanded = false;
            _answer?.TrySetResult(new ConfirmAnswer(false, "O usuário parou a conversa."));
        }
    }
}
