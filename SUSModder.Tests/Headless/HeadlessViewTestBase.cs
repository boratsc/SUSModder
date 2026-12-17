using System.Reflection;
using System.Reactive.Concurrency;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI;
using ReactiveUI.Reactive;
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

    private readonly IScheduler _previousScheduler = RxSchedulers.MainThreadScheduler;

    /// <summary>Kontener podmieniony w App._serviceProvider na czas testu.</summary>
    protected IServiceProvider Services => _provider;

    /// <param name="configure">Dodatkowe usługi (np. ToastService) obok fake lokalizacji.</param>
    protected HeadlessViewTestBase(Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection()
            .AddSingleton<ILocalizationService>(new FakeLocalizationService());
        configure?.Invoke(services);
        _provider = services.BuildServiceProvider();
        ServiceProviderField.SetValue(null, _provider);
        // ReactiveCommand wykonuje się na MainThreadScheduler; w headless bez platformy ReactiveUI
        // synchronizujemy go, żeby komendy z widoków kończyły się w obrębie testu.
        RxSchedulers.MainThreadScheduler = ImmediateScheduler.Instance;
    }

    public virtual void Dispose()
    {
        RxSchedulers.MainThreadScheduler = _previousScheduler;
        ServiceProviderField.SetValue(null, _previous);
        _provider.Dispose();
    }
}
