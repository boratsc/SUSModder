using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Utilities;
using SUSModder.Tests.Support;
using SUSModder.ViewModels;
using SUSModder.Views;
using static SUSModder.Tests.Headless.HeadlessViewHelpers;

namespace SUSModder.Tests.Headless;

/// <summary>SUS-70: lista paczek udostępnionych (SharedPacksListView) z prawdziwym SharedModPacksViewModel i stubem serwisu.</summary>
public sealed class SharedPacksListViewHeadlessTests : HeadlessViewTestBase
{
    private sealed class Harness
    {
        public SharedPacksListView View = null!;
        public SharedModPacksViewModel Vm = null!;
        public ModPackServiceStub Svc = null!;
        public List<(string Title, string Message)> Messages = new();
        public List<(string Message, string Title)> Errors = new();
        public List<string> ConfirmMessages = new();
        public bool ConfirmAnswer = true;
        public int Closed;
    }

    private static Harness Create(ModPackListResult? list = null)
    {
        var h = new Harness();
        var svc = DispatchProxy.Create<IModPackService, ModPackServiceStub>();
        h.Svc = (ModPackServiceStub)(object)svc;
        if (list != null) h.Svc.ListResult = list;
        h.Vm = new SharedModPacksViewModel(
            svc,
            new FakeLocalizationService(),
            (_, msg, _, _, _) => { h.ConfirmMessages.Add(msg); return Task.FromResult(h.ConfirmAnswer); },
            (t, m) => { h.Messages.Add((t, m)); return Task.CompletedTask; },
            (m, t) => { h.Errors.Add((m, t)); return Task.CompletedTask; },
            a => a(),
            () => h.Closed++);
        h.View = new SharedPacksListView { DataContext = h.Vm };
        Host(h.View);
        return h;
    }

    private static ModPackListEntry Entry(string code, string? name = "Mod", string vt = "clean", string? mode = null,
        DateTimeOffset? expires = null) =>
        new() { PackCode = code, ModName = name, VtStatus = vt, OwnershipMode = mode, ExpiresAt = expires };

    private static ModPackListResult Listing(int active, int max, params ModPackListEntry[] entries) =>
        new() { Success = true, ActiveCount = active, MaxAllowed = max, Packs = entries };

    private static void Refresh(Harness h)
    {
        Press(All<Button>(h.View).First());
        Dispatcher.UIThread.RunJobs();
        h.View.UpdateLayout(); // kontenery ItemsControl powstają dopiero w przebiegu layoutu
    }

    private static IEnumerable<Button> CardButtons(Harness h) => All<Button>(h.View).Skip(1).SkipLast(1);

    // ---------- stan początkowy ----------

    [AvaloniaFact]
    public void Initial_ShowsEmptyStateWithLocalizedTexts()
    {
        var h = Create();
        var empty = All<TextBlock>(h.View).Single(t => t.Text == "ModPacks.Shared.Empty");
        Assert.True(empty.IsEffectivelyVisible);
        Assert.Contains("ModPacks.Shared.EmptyHint", Texts(h.View));
    }

    [AvaloniaFact]
    public void Initial_HeaderUsesCountFormatKeyAndLimitMarkerHidden()
    {
        var h = Create();
        Assert.Contains("ModPacks.Shared.HeaderCount", Texts(h.View));
        Assert.False(All<TextBlock>(h.View).Single(t => t.Text == "⚠").IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void Initial_ErrorBannerHiddenAndRefreshAndCloseLabelled()
    {
        var h = Create();
        Assert.False(h.Vm.HasError);
        Assert.Contains("ModPacks.Shared.Refresh", Texts(h.View));
        Assert.Contains("UI.Buttons.Close", Texts(h.View));
    }

    [AvaloniaFact]
    public void Initial_RefreshButtonIsBoundToRefreshCommand()
    {
        var h = Create();
        Assert.Same(h.Vm.RefreshCommand, All<Button>(h.View).First().Command);
    }

    [AvaloniaFact]
    public void Initial_NoCardsBeforeRefresh()
    {
        var h = Create();
        Assert.Empty(h.Vm.Packs);
        Assert.Empty(CardButtons(h));
    }

    // ---------- odświeżanie ----------

    [AvaloniaFact]
    public void Refresh_ShowsOneCardPerPackWithNameAndCode()
    {
        var h = Create(Listing(2, 10, Entry("AAAA-BBBB-CCCC", "Pierwszy"), Entry("DDDD-EEEE-FFFF", "Drugi")));
        Refresh(h);
        var texts = Texts(h.View).ToList();
        Assert.Contains("Pierwszy", texts);
        Assert.Contains("DDDD-EEEE-FFFF", texts);
        Assert.Equal(2, h.Vm.Packs.Count);
    }

    [AvaloniaFact]
    public void Refresh_HidesEmptyStateWhenPacksExist()
    {
        var h = Create(Listing(1, 10, Entry("AAAA-BBBB-CCCC")));
        Refresh(h);
        Assert.False(All<TextBlock>(h.View).Single(t => t.Text == "ModPacks.Shared.Empty").IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void Refresh_PackWithoutNameUsesUnnamedKey()
    {
        var h = Create(Listing(1, 10, Entry("AAAA-BBBB-CCCC", name: null)));
        Refresh(h);
        Assert.Contains("ModPacks.Shared.UnnamedPack", Texts(h.View));
    }

    [AvaloniaTheory]
    [InlineData("clean", "ModPacks.Shared.VtClean")]
    [InlineData("PENDING", "ModPacks.Shared.VtPending")]
    [InlineData("suspicious", "ModPacks.Shared.VtSuspicious")]
    [InlineData("cokolwiek", "ModPacks.Shared.VtUnknown")]
    public void Refresh_CardShowsVirusTotalStatusKey(string vt, string expectedKey)
    {
        var h = Create(Listing(1, 10, Entry("AAAA-BBBB-CCCC", vt: vt)));
        Refresh(h);
        Assert.Contains(expectedKey, Texts(h.View));
    }

    [AvaloniaFact]
    public void Refresh_PackWithoutExpiryShowsNeverExpires()
    {
        var h = Create(Listing(1, 10, Entry("AAAA-BBBB-CCCC")));
        Refresh(h);
        Assert.Contains("ModPacks.NeverExpires", Texts(h.View));
    }

    [AvaloniaFact]
    public void Refresh_PackWithExpiryShowsFormattedLocalDate()
    {
        var when = new DateTimeOffset(2031, 5, 6, 7, 8, 0, TimeSpan.Zero);
        var h = Create(Listing(1, 10, Entry("AAAA-BBBB-CCCC", expires: when)));
        Refresh(h);
        Assert.Contains(when.LocalDateTime.ToString("yyyy-MM-dd HH:mm"), Texts(h.View));
    }

    [AvaloniaFact]
    public void Refresh_ActiveCountEqualToLimitShowsWarningMarker()
    {
        var h = Create(Listing(3, 3, Entry("AAAA-BBBB-CCCC")));
        Refresh(h);
        Assert.True(h.Vm.IsAtLimit);
        Assert.True(All<TextBlock>(h.View).Single(t => t.Text == "⚠").IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void Refresh_BelowLimitKeepsWarningMarkerHidden()
    {
        var h = Create(Listing(2, 3, Entry("AAAA-BBBB-CCCC")));
        Refresh(h);
        Assert.False(All<TextBlock>(h.View).Single(t => t.Text == "⚠").IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void Refresh_ZeroActiveCountFallsBackToPackCount()
    {
        var h = Create(Listing(0, 0, Entry("AAAA-BBBB-CCCC"), Entry("DDDD-EEEE-FFFF")));
        Refresh(h);
        Assert.Equal(2, h.Vm.ActiveCount);
        Assert.Equal(10, h.Vm.MaxAllowed);
    }

    [AvaloniaTheory]
    [InlineData("NOT_FOUND", "ModPacks.Shared.ListNotAvailable")]
    [InlineData("NETWORK_ERROR", "ModPacks.Shared.NetworkError")]
    [InlineData("COS_INNEGO", "ModPacks.Shared.LoadFailed")]
    public void Refresh_FailureShowsErrorBannerWithMappedMessage(string code, string expected)
    {
        var h = Create(new ModPackListResult { Success = false, ErrorCode = code });
        Refresh(h);
        Assert.True(h.Vm.HasError);
        Assert.True(All<TextBlock>(h.View).Single(t => t.Text == expected).IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void Refresh_SuccessAfterFailureClearsErrorBanner()
    {
        var h = Create(new ModPackListResult { Success = false, ErrorCode = "NETWORK_ERROR" });
        Refresh(h);
        h.Svc.ListResult = Listing(1, 10, Entry("AAAA-BBBB-CCCC"));
        Refresh(h);
        Assert.False(h.Vm.HasError);
        Assert.DoesNotContain("ModPacks.Shared.NetworkError", Texts(h.View).Where(t => t != null));
    }

    [AvaloniaFact]
    public void Refresh_SecondRefreshReplacesCards()
    {
        var h = Create(Listing(1, 10, Entry("AAAA-BBBB-CCCC", "Stary")));
        Refresh(h);
        h.Svc.ListResult = Listing(1, 10, Entry("DDDD-EEEE-FFFF", "Nowy"));
        Refresh(h);
        Assert.Contains("Nowy", Texts(h.View));
        Assert.DoesNotContain("Stary", Texts(h.View));
    }

    // ---------- akcje na karcie ----------

    [AvaloniaFact]
    public void Card_ManageablePackHasCopyLinkAndDeleteButtons()
    {
        var h = Create(Listing(1, 10, Entry("AAAA-BBBB-CCCC")));
        Refresh(h);
        var buttons = CardButtons(h).ToList();
        Assert.Equal(3, buttons.Count);
        Assert.All(buttons, b => Assert.True(b.IsEffectivelyVisible));
    }

    [AvaloniaFact]
    public void Card_OwnerTokenPackWithoutTokenHidesDeleteAndShowsExplanation()
    {
        var h = Create(Listing(1, 10, Entry("AAAA-BBBB-CCCC", mode: "ownerToken")));
        Refresh(h);
        var buttons = CardButtons(h).ToList();
        Assert.False(buttons[2].IsEffectivelyVisible);
        Assert.True(buttons[0].IsEffectivelyVisible);
        Assert.True(All<TextBlock>(h.View).Single(t => t.Text == "ModPacks.Shared.OwnerTokenLost").IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void Card_OwnerTokenPackWithTokenKeepsDeleteVisible()
    {
        var h = Create(Listing(1, 10, Entry("AAAA-BBBB-CCCC", mode: "ownerToken")));
        h.Svc.Tokens["AAAA-BBBB-CCCC"] = OwnerTokenState.Available;
        Refresh(h);
        Assert.True(CardButtons(h).ElementAt(2).IsEffectivelyVisible);
        Assert.False(h.Vm.Packs[0].IsWriteBlocked);
        Assert.DoesNotContain("ModPacks.Shared.OwnerTokenLost", Texts(h.View));
    }

    [AvaloniaFact]
    public void Card_CopyCodeRaisesCopyRequestedWithPackCode()
    {
        var h = Create(Listing(1, 10, Entry("AAAA-BBBB-CCCC")));
        Refresh(h);
        var copied = new List<string>();
        h.Vm.Packs[0].CopyRequested += (_, text) => copied.Add(text);
        Press(CardButtons(h).ElementAt(0));
        Assert.Equal(new[] { "AAAA-BBBB-CCCC" }, copied);
    }

    [AvaloniaFact]
    public void Card_CopyLinkRaisesCopyRequestedWithShareUrl()
    {
        var h = Create(Listing(1, 10, Entry("AAAA-BBBB-CCCC")));
        Refresh(h);
        var copied = new List<string>();
        h.Vm.Packs[0].CopyRequested += (_, text) => copied.Add(text);
        Press(CardButtons(h).ElementAt(1));
        Assert.Equal(new[] { "https://susmodder.app/pack/AAAA-BBBB-CCCC" }, copied);
    }

    [AvaloniaFact]
    public void Card_DeleteAfterConfirmRemovesCardAndReportsSuccess()
    {
        var h = Create(Listing(2, 10, Entry("AAAA-BBBB-CCCC", "Jeden"), Entry("DDDD-EEEE-FFFF", "Dwa")));
        Refresh(h);
        Press(CardButtons(h).ElementAt(2));
        Dispatcher.UIThread.RunJobs();
        h.View.UpdateLayout();

        Assert.Equal(new[] { "AAAA-BBBB-CCCC" }, h.Svc.DeletedCodes);
        Assert.Single(h.Vm.Packs);
        Assert.Equal(1, h.Vm.ActiveCount);
        Assert.DoesNotContain("Jeden", Texts(h.View));
        Assert.Equal("ModPacks.Shared.DeleteSuccess", Assert.Single(h.Messages).Message);
    }

    [AvaloniaFact]
    public void Card_DeleteAsksForConfirmationWithCodeAndName()
    {
        var h = Create(Listing(1, 10, Entry("AAAA-BBBB-CCCC", "Jeden")));
        Refresh(h);
        Press(CardButtons(h).ElementAt(2));
        Assert.Single(h.ConfirmMessages);
    }

    [AvaloniaFact]
    public void Card_DeleteDeclinedKeepsCardAndSkipsService()
    {
        var h = Create(Listing(1, 10, Entry("AAAA-BBBB-CCCC")));
        h.ConfirmAnswer = false;
        Refresh(h);
        Press(CardButtons(h).ElementAt(2));
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(h.Svc.DeletedCodes);
        Assert.Single(h.Vm.Packs);
        Assert.Empty(h.Messages);
    }

    [AvaloniaTheory]
    [InlineData("NOT_PACK_OWNER", "ModPacks.Shared.DeleteNotOwner")]
    [InlineData("PACK_NOT_FOUND", "ModPacks.Shared.DeleteNotFound")]
    [InlineData("NETWORK_ERROR", "ModPacks.Shared.NetworkError")]
    [InlineData("COS", "ModPacks.Shared.DeleteFailed")]
    public void Card_DeleteFailureReportsMappedErrorAndKeepsCard(string code, string expected)
    {
        var h = Create(Listing(1, 10, Entry("AAAA-BBBB-CCCC")));
        h.Svc.DeleteResult = new ModPackDeleteResult { Success = false, ErrorCode = code };
        Refresh(h);
        Press(CardButtons(h).ElementAt(2));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(expected, Assert.Single(h.Errors).Message);
        Assert.Single(h.Vm.Packs);
        Assert.False(h.Vm.Packs[0].IsBusy);
    }

    // ---------- zamknięcie ----------

    [AvaloniaFact]
    public void Close_ButtonInvokesOnCloseCallback()
    {
        var h = Create();
        Press(All<Button>(h.View).Last());
        Assert.Equal(1, h.Closed);
    }
}
