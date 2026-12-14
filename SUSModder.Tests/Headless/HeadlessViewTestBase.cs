using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using SUSModder.Core.Services.Localization;
using SUSModder.Tests.Support;

namespace SUSModder.Tests.Headless;

// Jedna kolekcja bez równoległości: wspólna jest statyczna platforma Avalonii (Dispatcher.UIThread,
// Application.Current) i App._serviceProvider, które dzielą też inne testy widoków.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class HeadlessUiCollection
{
    public const string Name = "Headless UI";
}

/// <summary>Podmienia App._serviceProvider na fake lokalizacji (klucze zamiast tekstów) i przywraca po teście.</summary>
[Collection(HeadlessUiCollection.Name)]
public abstract class HeadlessViewTestBase : IDisposable
{
    private static readonly FieldInfo ServiceProviderField = typeof(App).GetField(
        "_serviceProvider", BindingFlags.Static | BindingFlags.NonPublic)!;

    private readonly object? _previous = ServiceProviderField.GetValue(null);
    private readonly ServiceProvider _provider;

    protected HeadlessViewTestBase()
    {
        _provider = new ServiceCollection()
            .AddSingleton<ILocalizationService>(new FakeLocalizationService())
            .BuildServiceProvider();
        ServiceProviderField.SetValue(null, _provider);
    }

    public void Dispose()
    {
        ServiceProviderField.SetValue(null, _previous);
        _provider.Dispose();
    }
}
