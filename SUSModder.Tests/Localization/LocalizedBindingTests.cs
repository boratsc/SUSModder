using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Data;
using Microsoft.Extensions.DependencyInjection;
using SUSModder.Core.Services.Localization;
using SUSModder.Services.Localization;
using Xunit;

namespace SUSModder.Tests.Localization;

[CollectionDefinition("Localization binding", DisableParallelization = true)]
public sealed class LocalizationBindingCollection;

// ProvideValue podmienia statyczny App._serviceProvider, więc klasa nie może biec równolegle
// z innymi testami korzystającymi z DI.
[Collection("Localization binding")]
public class LocalizedBindingTests
{
    [Fact]
    public void Cache_ReusesWrapperAndSubscribesOnceUnderConcurrency()
    {
        var service = new TestLocalizationService();
        var key = Guid.NewGuid().ToString();
        var bindings = new LocalizedBinding[100];

        Parallel.For(0, bindings.Length, i => bindings[i] = LocalizeExtension.GetBinding(service, key));

        Assert.All(bindings, binding => Assert.Same(bindings[0], binding));
        Assert.Equal(1, service.SubscriptionCount);
        Assert.NotSame(bindings[0], LocalizeExtension.GetBinding(service, key + "-other"));
        Assert.Equal(2, service.SubscriptionCount);
        var otherService = new TestLocalizationService();
        Assert.NotSame(bindings[0], LocalizeExtension.GetBinding(otherService, key));
        Assert.Equal(1, otherService.SubscriptionCount);
    }

    [Theory]
    [InlineData(nameof(ILocalizationService.CurrentCulture))]
    [InlineData("")]
    [InlineData(null)]
    public void CultureChange_NotifiesAllListenersAndReadsCurrentValue(string? propertyName)
    {
        var service = new TestLocalizationService();
        var key = Guid.NewGuid().ToString();
        var binding = LocalizeExtension.GetBinding(service, key);
        var firstNotifications = new List<string?>();
        var secondNotifications = new List<string?>();
        binding.PropertyChanged += (_, e) => firstNotifications.Add(e.PropertyName);
        binding.PropertyChanged += (_, e) => secondNotifications.Add(e.PropertyName);

        Assert.Equal("pl:" + key, binding.Value);
        service.ChangeCultureAndNotify("en", propertyName);

        Assert.Equal("en:" + key, binding.Value);
        Assert.Equal(new[] { nameof(LocalizedBinding.Value) }, firstNotifications);
        Assert.Equal(new[] { nameof(LocalizedBinding.Value) }, secondNotifications);
    }

    [Fact]
    public void UnrelatedPropertyChange_DoesNotNotify()
    {
        var service = new TestLocalizationService();
        var binding = new LocalizedBinding(service, "key");
        var notified = false;
        binding.PropertyChanged += (_, _) => notified = true;

        service.ChangeCultureAndNotify("en", "Other");

        Assert.False(notified);
    }

    [Fact]
    public void ProvideValue_ReturnsOneWayBindingWithSharedCachedSource()
    {
        var field = typeof(SUSModder.App).GetField("_serviceProvider", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previous = field.GetValue(null);
        var service = new TestLocalizationService();
        var provider = new ServiceCollection()
            .AddSingleton<ILocalizationService>(service)
            .BuildServiceProvider();
        field.SetValue(null, provider);
        try
        {
            var key = Guid.NewGuid().ToString();
            var result = new LocalizeExtension(key).ProvideValue(null!);

            var binding = Assert.IsType<Binding>(result);
            Assert.Same(LocalizeExtension.GetBinding(service, key), binding.Source);
            Assert.Equal(nameof(LocalizedBinding.Value), binding.Path);
            Assert.Equal(BindingMode.OneWay, binding.Mode);
        }
        finally
        {
            field.SetValue(null, previous);
        }
    }

    private sealed class TestLocalizationService : ILocalizationService
    {
        private PropertyChangedEventHandler? _propertyChanged;
        private int _subscriptionCount;
        public int SubscriptionCount => _subscriptionCount;
        public event PropertyChangedEventHandler? PropertyChanged
        {
            add { Interlocked.Increment(ref _subscriptionCount); _propertyChanged += value; }
            remove { _propertyChanged -= value; }
        }

        public string CurrentCulture { get; private set; } = "pl";
        public string Get(string key) => CurrentCulture + ":" + key;
        public string GetFormatted(string key, params object[] args) => Get(key);
        public void ChangeCulture(string culture) => ChangeCultureAndNotify(culture, nameof(CurrentCulture));
        public bool IsCultureAvailable(string culture) => true;
        public IEnumerable<string> GetAvailableCultures() => Enumerable.Empty<string>();
        public void ChangeCultureAndNotify(string culture, string? propertyName)
        {
            CurrentCulture = culture;
            _propertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
