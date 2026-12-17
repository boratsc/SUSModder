using System.Threading.Tasks;

namespace SUSModder.Core.GameIntegration
{
    public interface IEpicUserInteraction
    {
        bool Confirm(string message);
        void ShowError(string message);
        string? Prompt(string message, string title = "");
        /// <summary>
        /// Pokazuje dedykowany dialog authentication dla Epic Games (async).
        /// </summary>
        /// <param name="browserUrl">URL do otwarcia w przeglądarce (legendary OAuth URL)</param>
        /// <returns>User input (JSON, URL lub kod) lub null jeśli anulowano</returns>
        Task<string?> ShowEpicAuthDialogAsync(string browserUrl);
    }
}
