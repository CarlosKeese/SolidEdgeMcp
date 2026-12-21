using System;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace SolidEdgeMcp.Guide
{
    /// <summary>
    /// Dono do estado e do pipe que o informa. O pipe fica no ar também com o modo em "desligado": é assim que o
    /// servidor distingue "o usuário desligou" de "o add-in não está carregado".
    /// Não há COM aqui: responde mesmo com uma caixa de diálogo aberta no SE.
    /// </summary>
    internal sealed class GuideHost : IDisposable
    {
        private readonly string _name, _version;
        private readonly Action<string> _log;
        private readonly Thread _thread;
        private volatile bool _stop;
        private volatile NamedPipeServerStream _pipe;
        private int _mode;

        public GuideHost(string pipeName, string version, GuideMode start, Action<string> log)
        {
            _name = pipeName; _version = version; _mode = (int)start; _log = log ?? (m => { });
            _thread = new Thread(Loop) { IsBackground = true, Name = "guia-mcp" };
            _thread.Start();
        }

        public GuideMode Mode
        {
            get { return (GuideMode)Volatile.Read(ref _mode); }
            set { Volatile.Write(ref _mode, (int)value); _log("modo agora é " + GuideProtocol.NameOf(value)); }
        }

        private void Loop()
        {
            bool failed = false;
            while (!_stop)
            {
                try
                {
                    using (var pipe = Open())
                    {
                        _pipe = pipe;
                        if (_stop) return;
                        if (failed) { failed = false; _log("pipe de estado no ar"); }
                        pipe.WaitForConnectionAsync().GetAwaiter().GetResult();
                        var line = Encoding.UTF8.GetBytes(GuideProtocol.Line(Mode, _version) + "\n");
                        pipe.WriteAsync(line, 0, line.Length).Wait(1000);
                        // Espera o cliente fechar, para não descartar a linha antes de lida. O que ele mandar é ignorado.
                        pipe.ReadAsync(new byte[1], 0, 1).Wait(1000);
                    }
                }
                catch (Exception ex)
                {
                    if (_stop) return;
                    if (!failed) { failed = true; _log("pipe de estado: " + ex.GetBaseException().Message); }
                    Thread.Sleep(200);
                }
            }
        }

        /// <summary>Só o usuário corrente entra.</summary>
        private NamedPipeServerStream Open()
        {
            var acl = new PipeSecurity();
            acl.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl, AccessControlType.Allow));
            return new NamedPipeServerStream(_name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, acl);
        }

        public void Dispose()
        {
            _stop = true;
            var p = _pipe;
            if (p != null) { try { p.Dispose(); } catch { } }
            _thread.Join(2500);
        }
    }
}
