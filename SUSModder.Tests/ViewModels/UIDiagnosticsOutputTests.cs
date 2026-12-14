using System.Threading.Tasks;
using SUSModder.ViewModels.Helpers;
using Xunit;

namespace SUSModder.Tests.ViewModels;

public class UIDiagnosticsOutputTests
{
    [Fact]
    public async Task WithoutMarshalling_CallbackRunsSynchronouslyOnCallerThread()
    {
        int? callbackThread = null;
        var output = new UIDiagnosticsOutput(_ => callbackThread = System.Environment.CurrentManagedThreadId, marshalToUiThread: false);

        var callerThread = await Task.Run(() =>
        {
            output.Write("x");
            return System.Environment.CurrentManagedThreadId;
        });

        Assert.Equal(callerThread, callbackThread);
    }
}
