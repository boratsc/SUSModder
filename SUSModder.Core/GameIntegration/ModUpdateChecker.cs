using System.ComponentModel;
using System.Runtime.CompilerServices;
using SUSModder.Core.Configuration;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.GameIntegration
{
    public class ModUpdateInfo : INotifyPropertyChanged
    {
        private bool _isSelected = true;
        public string ModName { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;

        public ModConfiguration? LocalMod { get; set; }
        public ModConfiguration? RemoteMod { get; set; }
        public string CurrentVersion { get; set; } = string.Empty;
        public string NewVersion { get; set; } = string.Empty;

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                _isSelected = value;
                OnPropertyChanged();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    // Null-object pattern dla progresu, jeśli nie przekazano adaptera
    public class NullProgressReporter : IProgressReporter
    {
        public void Report(int percent, string? message = null) { }
    }
}
