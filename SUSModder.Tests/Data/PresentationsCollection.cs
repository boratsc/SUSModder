using Xunit;

namespace SUSModder.Tests.Data;

/// <summary>
/// Kolekcja testów, które zmieniają lub odczytują <c>CultureInfo.CurrentUICulture</c> (stan procesu)
/// albo opierają się na wybranym języku prezentacji. Wyłączenie ich równoległości w tym zestawie
/// usuwa niedeterministyczne migotanie PL/EN. Uwaga: <c>CurrentUICulture</c> ≠ język aplikacji;
/// to nie testuje zgodności z wyborem języka użytkownika.
/// </summary>
[CollectionDefinition("Presentations", DisableParallelization = true)]
public sealed class PresentationsCollection
{
}
