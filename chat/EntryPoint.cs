using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using SolidEdgeMcp.Chat.Engine;
using SolidEdgeMcp.Chat.SolidEdge;
using SolidEdgeMcp.Chat.ViewModels;
using SolidEdgeMcp.Chat.Views;
using SolidEdgeMcp.Setup;

namespace SolidEdgeMcp.Chat
{
    /// <summary>
    /// --se-pid N: a janela, uma por Solid Edge, que fecha com ele. Quem abre é o botão Conversar da guia MCP.
    /// --confirmar PIPE: o lado do motor na confirmação (ConfirmServer).
    /// </summary>
    internal static class EntryPoint
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Config.Load(args); Log.Init();
            if (args.Length == 2 && args[0] == ConfirmServer.Arg) return ConfirmServer.Run(args[1]);
            Process? se = null;
            try { if (Config.SePid > 0) se = Process.GetProcessById(Config.SePid); } catch (ArgumentException) { }
            if (se == null) { MessageBox.Show("Abra esta janela pelo botão Conversar da guia MCP do Solid Edge.", "Conversar"); return 1; }

            using var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SolidEdgeMcp.Conversar." + Config.SePid, out var first);
            if (!first) { AllowSetForegroundWindow(-1); show.Set(); return 0; } // já aberta: a outra vem para a frente

            var dir = Path.Combine(Config.DataDir, "chat");
            var here = Path.GetDirectoryName(typeof(EntryPoint).Assembly.Location)!;
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            var ui = app.Dispatcher;
            app.DispatcherUnhandledException += (_, e) => { Log.Error("chat: " + e.Exception); e.Handled = true; };

            ChatViewModel? vm = null;
            using var pipe = new ConfirmPipe(r => vm!.Confirm(r));
            vm = new ChatViewModel(new SolidEdgeLink(Config.SePid, Path.Combine(here, "SolidEdgeMcp.exe")), new ConversationStore(dir),
                () => SetupPaths.ThisUser().ClaudeCli() is { } claude ? new ClaudeEngine(claude, Config.SePid, pipe.Name, dir) : null,
                a => ui.BeginInvoke(a));
            using (vm)
            {
                var window = new ChatWindow { DataContext = vm };
                var timer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => vm.Tick(), ui);
                ThreadPool.RegisterWaitForSingleObject(show, (_, _) => ui.BeginInvoke(new Action(() =>
                { if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal; window.Activate(); })), null, -1, false);
                se.EnableRaisingEvents = true;
                se.Exited += (_, _) => ui.BeginInvoke(new Action(app.Shutdown));
                if (se.HasExited) return 0;
                window.Loaded += (_, _) => vm.Tick();
                app.Run(window);
                timer.Stop();
            }
            return 0;
        }

        [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int pid);
    }
}
