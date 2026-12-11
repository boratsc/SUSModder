using SUSModder.Core.GameIntegration;

namespace SUSModder.Core.Tests.Support;

internal sealed class NullEpicUserInteraction : IEpicUserInteraction
{
    public bool Confirm(string message) => false;
    public void ShowError(string message) { }
    public string? Prompt(string message, string title = "") => null;
    public Task<string?> ShowEpicAuthDialogAsync(string browserUrl) => Task.FromResult<string?>(null);
}
