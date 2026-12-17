namespace SUSModder.Core.Services
{
    public sealed partial class ModInstanceInstaller
    {
        public enum RenameMapStatus { Updated, Missing, Failed }

        public sealed record RenameInstanceResult(RenameMapStatus MapStatus, System.Exception? MapError = null);
    }
}
