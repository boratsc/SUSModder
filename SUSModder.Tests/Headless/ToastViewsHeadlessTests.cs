using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using SUSModder.ViewModels;
using SUSModder.Views;
using static SUSModder.Tests.Headless.HeadlessViewHelpers;

namespace SUSModder.Tests.Headless;

/// <summary>SUS-70: toasty - widok pojedynczego powiadomienia (typy, czat, zamknięcie) i ToastHost (limit, kolejka).</summary>
public sealed class ToastViewsHeadlessTests : HeadlessViewTestBase
{
    public ToastViewsHeadlessTests() : base(s => s.AddSingleton<ToastService>()) { }

    private ToastService Service => Services.GetRequiredService<ToastService>();

    private static ToastNotificationView Show(ToastNotification toast)
    {
        var view = new ToastNotificationView { DataContext = toast };
        Host(view);
        return view;
    }

    private static IEnumerable<StackPanel> TextPanels(ToastNotificationView view) =>
        All<StackPanel>(view).Where(p => p.Children.OfType<TextBlock>().Any());

    [AvaloniaFact]
    public void OperationalToast_ShowsTitleAndSubtitle()
    {
        var view = Show(ToastNotification.Create(ToastType.Info, "Tytuł", "Podtytuł"));
        var texts = Texts(view).ToArray();
        Assert.Contains("Tytuł", texts);
        Assert.Contains("Podtytuł", texts);
    }

    [AvaloniaFact]
    public void OperationalToast_EmptySubtitleIsHidden()
    {
        var view = Show(ToastNotification.Create(ToastType.Info, "Tytuł"));
        var subtitle = TextPanels(view).First().Children.OfType<TextBlock>().ElementAt(1);
        Assert.False(subtitle.IsVisible);
    }

    [AvaloniaFact]
    public void OperationalToast_ShowsOperationalPanelAndHidesChatPanel()
    {
        var view = Show(ToastNotification.Create(ToastType.Success, "Tytuł", "Sub"));
        var panels = TextPanels(view).ToArray();
        Assert.Equal(2, panels.Length);
        Assert.True(panels[0].IsVisible);
        Assert.False(panels[1].IsVisible);
    }

    [AvaloniaFact]
    public void ChatToast_SwapsPanelsAndShowsAuthorAndPreview()
    {
        var view = Show(ToastNotification.CreateChat("Czat", "Autor", "Cześć wszystkim"));
        var panels = TextPanels(view).ToArray();
        Assert.False(panels[0].IsVisible);
        Assert.True(panels[1].IsVisible);
        var texts = panels[1].Children.OfType<TextBlock>().Select(t => t.Text).ToArray();
        Assert.Equal(new[] { "Czat", "Autor", "Cześć wszystkim" }, texts);
    }

    [AvaloniaFact]
    public void ChatToast_UsesNoWrapEllipsisAndChatClass()
    {
        var view = Show(ToastNotification.CreateChat("Czat", "Autor", "tekst"));
        var preview = All<TextBlock>(view).Single(t => t.Text == "tekst");
        Assert.Equal(Avalonia.Media.TextTrimming.CharacterEllipsis, preview.TextTrimming);
        Assert.Equal(Avalonia.Media.TextWrapping.NoWrap, preview.TextWrapping);
        Assert.Contains(All<Border>(view), b => b.Classes.Contains("chat-toast"));
    }

    [AvaloniaFact]
    public void OperationalToast_DoesNotGetChatClass()
    {
        var view = Show(ToastNotification.Create(ToastType.Error, "Błąd"));
        Assert.DoesNotContain(All<Border>(view), b => b.Classes.Contains("chat-toast"));
    }

    [AvaloniaTheory]
    [InlineData(ToastType.Success, "✅")]
    [InlineData(ToastType.Warning, "⚠️")]
    [InlineData(ToastType.Error, "❌")]
    [InlineData(ToastType.Info, "ℹ️")]
    [InlineData(ToastType.Chat, "💬")]
    public void Toast_IconMatchesType(ToastType type, string icon)
    {
        var view = Show(ToastNotification.Create(type, "T"));
        Assert.Contains(icon, Texts(view));
    }

    [AvaloniaTheory]
    [InlineData(ToastType.Success, "#4CAF50")]
    [InlineData(ToastType.Warning, "#FF9800")]
    [InlineData(ToastType.Error, "#F44336")]
    [InlineData(ToastType.Info, "#2196F3")]
    public void Toast_AccentStripeUsesTypeColor(ToastType type, string hex)
    {
        var view = Show(ToastNotification.Create(type, "T"));
        var stripe = All<Border>(view).Single(b => b.Width == 6);
        var brush = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(stripe.Background);
        Assert.Equal(Avalonia.Media.Color.Parse(hex), brush.Color);
    }

    [AvaloniaFact]
    public void Toast_OpacityIsBoundFromModel()
    {
        var toast = ToastNotification.Create(ToastType.Info, "T");
        toast.Opacity = 0.4;
        var view = Show(toast);
        Assert.Equal(0.4, view.Opacity, 3);
    }

    [AvaloniaFact]
    public void Toast_CloseButtonDismissesFromService()
    {
        Service.ShowInfo("Do zamknięcia", autoCloseMs: 0);
        var toast = Service.ActiveToasts.Single();
        var view = Show(toast);
        var close = All<Button>(view).Single();
        Assert.Equal("✕", close.Content);

        close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Empty(Service.ActiveToasts);
        Assert.False(Service.HasActiveToasts);
    }

    [AvaloniaFact]
    public void Toast_CloseButtonHasLocalizedAccessibleName()
    {
        var view = Show(ToastNotification.Create(ToastType.Info, "T"));
        Assert.Equal("UI.Buttons.Close",
            Avalonia.Automation.AutomationProperties.GetName(All<Button>(view).Single()));
    }

    // ---- ToastHost ----

    private static IReadOnlyList<ToastNotificationView> Realized(ToastHost host) =>
        host.GetVisualDescendants().OfType<ToastNotificationView>().ToList();

    [AvaloniaFact]
    public void Host_IsHiddenWithoutToasts()
    {
        var host = new ToastHost();
        Host(host);
        Assert.False(host.IsVisible);
        Assert.Empty(Realized(host));
    }

    [AvaloniaFact]
    public void Host_AppearsWhenToastIsEnqueuedAndHidesAfterDismiss()
    {
        var host = new ToastHost();
        Host(host);

        Service.ShowSuccess("Gotowe", autoCloseMs: 0);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(host.IsVisible);
        Assert.Single(Realized(host));

        Service.Dismiss(Service.ActiveToasts.Single().Id);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.False(host.IsVisible);
        Assert.Empty(Realized(host));
    }

    [AvaloniaFact]
    public void Host_ShowsAtMostThreeToastsAndPromotesQueuedOneAfterDismiss()
    {
        var host = new ToastHost();
        Host(host);
        for (var i = 1; i <= 4; i++)
            Service.ShowInfo($"Toast {i}", autoCloseMs: 0);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, Realized(host).Count);
        Assert.DoesNotContain("Toast 4", Realized(host).SelectMany(v => Texts(v)));

        Service.Dismiss(Service.ActiveToasts[0].Id);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(3, Realized(host).Count);
        Assert.Contains("Toast 4", Realized(host).SelectMany(v => Texts(v)));
    }

    [AvaloniaFact]
    public void Host_DismissChatToastsRemovesOnlyChatToasts()
    {
        var host = new ToastHost();
        Host(host);
        Service.ShowChat("Czat", "Autor", "wiadomość", null);
        Service.ShowInfo("Info", autoCloseMs: 0);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, Realized(host).Count);

        Service.DismissChatToasts();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        var left = Assert.Single(Realized(host));
        Assert.Contains("Info", Texts(left));
    }
}
