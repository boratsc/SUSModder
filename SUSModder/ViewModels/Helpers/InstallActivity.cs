using System.Threading;

namespace SUSModder.ViewModels.Helpers;

public static class InstallActivity
{
    private static int _count;
    public static bool IsBusy => Volatile.Read(ref _count) > 0;
    public static void Enter() => Interlocked.Increment(ref _count);
    public static void Exit() => Interlocked.Decrement(ref _count);
}
