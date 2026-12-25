using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace SolidEdgeMcp.Chat.ViewModels
{
    internal abstract class Observable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        /// <summary>O estado muda por eventos da IA, sem tecla nem clique: os botões têm de ser reavaliados aqui (o WPF junta os pedidos).</summary>
        protected void Raise(params string[] names)
        {
            foreach (var n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
            CommandManager.InvalidateRequerySuggested();
        }
        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = "")
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value; Raise(name); return true;
        }
    }

    internal sealed class Command(Action run, Func<bool>? can = null) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
        public bool CanExecute(object? _) => can == null || can();
        public void Execute(object? _) { if (CanExecute(null)) run(); }
    }
}
