using System;

namespace SUSModder.Core.Services
{
    public sealed record RenameInstanceResult(RenameMapStatus MapStatus, Exception? MapError = null);
}
