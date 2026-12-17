using Xunit;

namespace SUSModder.Core.Tests.Data;

/// <summary>
/// Kolekcja testów, które zmieniają lub odczytują <c>CultureInfo.CurrentUICulture</c> (stan procesu)
/// albo weryfikują wybrany język prezentacji statusu. Wyłączenie ich równoległości usuwa migotanie PL/EN.
/// </summary>
[CollectionDefinition("Presentations", DisableParallelization = true)]
public sealed class PresentationsCollection
{
}
