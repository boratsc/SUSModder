using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Models;
using SUSModder.Tests.Support;
using SUSModder.ViewModels;
using SUSModder.Views;
using static SUSModder.Tests.Headless.HeadlessViewHelpers;

namespace SUSModder.Tests.Headless;

/// <summary>Stub IModPackService przez DispatchProxy: konfigurowalne wyniki kilku metod, reszta zwraca default.</summary>
public class ModPackServiceStub : DispatchProxy
{
    public ModPackValidationResult Validation { get; set; } = new() { IsValid = true };
    public ModPackListResult ListResult { get; set; } = new() { Success = true };
    public ModPackDeleteResult DeleteResult { get; set; } = new() { Success = true };
    public Dictionary<string, SUSModder.Core.Utilities.OwnerTokenState> Tokens { get; } = new();
    public List<string> DeletedCodes { get; } = new();
    public bool? LastConsent { get; private set; }

    /// <summary>Odpowiedź GetPackAsync (SUS-70); domyślnie null = nieznany kod. Rzucenie w delegacie = błąd sieci.</summary>
    public Func<string, Task<ModPack?>>? GetPack { get; set; }
    public List<string> RequestedCodes { get; } = new();

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        switch (targetMethod?.Name)
        {
            case nameof(Core.Services.IModPackService.GetPackAsync):
                RequestedCodes.Add((string)args![0]!);
                return GetPack?.Invoke((string)args[0]!) ?? Task.FromResult<ModPack?>(null);
            case nameof(Core.Services.IModPackService.ValidatePack):
                LastConsent = (bool)args![1]!;
                return Validation;
            case nameof(Core.Services.IModPackService.ListOwnPacksDetailedAsync):
                return Task.FromResult(ListResult);
            case nameof(Core.Services.IModPackService.DeletePackDetailedAsync):
                DeletedCodes.Add((string)args![0]!);
                return Task.FromResult(DeleteResult);
            case nameof(Core.Services.IModPackService.GetOwnerTokenStates):
                return Tokens;
        }
        return targetMethod is { ReturnType.IsValueType: true } && targetMethod.ReturnType != typeof(void)
            ? Activator.CreateInstance(targetMethod.ReturnType)
            : null;
    }
}

/// <summary>Repozytorium katalogu tylko z listą w pamięci (ConfigManager.LoadConfig bez SQLite).</summary>
internal sealed class InMemoryModRepository(List<ModConfiguration> mods) : IModRepository
{
    public List<ModConfiguration> GetAllMods() => mods;
    public void SaveAllMods(List<ModConfiguration> m) => throw new NotSupportedException();
    public void UpdateMod(ModConfiguration mod) => throw new NotSupportedException();
    public void DeleteMod(int id) => throw new NotSupportedException();
    public void ClearCache() { }
    public Task<bool> RefreshFromApiAsync() => Task.FromResult(false);
    public Task<bool> ApplyRemoteCatalogAsync(List<ModConfiguration> apiMods) => Task.FromResult(false);
    public bool UpdatePopularity(IReadOnlyDictionary<int, int> popularityById) => false;
    public void SaveModVirusTotalData(int modId, string? scanStatus, string? permalink, string? lastCheckedAt,
        string? stats, string? aiReviewStatus, string? aiReviewSummary) => throw new NotSupportedException();
}

/// <summary>SUS-70: widoki paczek modów (kod, wynik, podgląd instalacji) bez MainWindowViewModel.</summary>
public sealed class ModPackViewsHeadlessTests : HeadlessViewTestBase
{
    private static readonly FakeLocalizationService Loc = new();

    public ModPackViewsHeadlessTests()
    {
        ConfigManager.SetRepository(new InMemoryModRepository(new List<ModConfiguration>
        {
            new() { Id = 5, ModName = "Town Of Us" },
            new() { Id = 9, ModName = "Better Crew" }
        }));
    }

    private static TextBlock TextBlockWith(Control root, string text) =>
        All<TextBlock>(root).Single(t => t.Text == text);

    // ---------- ModPackCodeEntryView ----------

    private static (ModPackCodeEntryView View, ModPackCodeEntryViewModel Vm, List<string?> Results) CodeEntry()
    {
        var vm = new ModPackCodeEntryViewModel(Loc);
        var results = new List<string?>();
        vm.Completed += (_, code) => results.Add(code);
        var view = new ModPackCodeEntryView { DataContext = vm };
        Host(view);
        return (view, vm, results);
    }

    private static Button ButtonByContent(Control root, string content) =>
        All<Button>(root).Single(b => Equals(b.Content, content));

    [AvaloniaFact]
    public void CodeEntry_ShowsPromptAndLocalizedButtons()
    {
        var (view, _, _) = CodeEntry();
        Assert.Contains("ModPacks.CodeEntryPrompt", Texts(view));
        Assert.NotNull(ButtonByContent(view, "UI.Buttons.Cancel"));
        Assert.NotNull(ButtonByContent(view, "UI.Buttons.OK"));
    }

    [AvaloniaFact]
    public void CodeEntry_TextBoxUsesPlaceholderAndStartsEmpty()
    {
        var (view, _, _) = CodeEntry();
        var box = All<TextBox>(view).Single();
        Assert.Equal("ModPacks.CodeEntryPlaceholder", box.PlaceholderText);
        Assert.True(string.IsNullOrEmpty(box.Text));
    }

    [AvaloniaFact]
    public void CodeEntry_TypedTextFlowsToViewModel()
    {
        var (view, vm, _) = CodeEntry();
        All<TextBox>(view).Single().Text = "ABCD-EFGH-JKMN";
        Assert.Equal("ABCD-EFGH-JKMN", vm.CodeText);
    }

    [AvaloniaFact]
    public void CodeEntry_ViewModelTextFlowsToTextBox()
    {
        var (view, vm, _) = CodeEntry();
        vm.CodeText = "QRST-UVWX-YZ23";
        Assert.Equal("QRST-UVWX-YZ23", All<TextBox>(view).Single().Text);
    }

    [AvaloniaFact]
    public void CodeEntry_OkWithValidCodeReturnsNormalizedCode()
    {
        var (view, _, results) = CodeEntry();
        All<TextBox>(view).Single().Text = "  abcd-efgh-jkmn ";
        Press(ButtonByContent(view, "UI.Buttons.OK"));
        Assert.Equal(new string?[] { "ABCD-EFGH-JKMN" }, results);
    }

    [AvaloniaFact]
    public void CodeEntry_OkWithInvalidCodeCompletesWithEmptyString()
    {
        var (view, _, results) = CodeEntry();
        All<TextBox>(view).Single().Text = "nie-kod";
        Press(ButtonByContent(view, "UI.Buttons.OK"));
        Assert.Equal(new string?[] { "" }, results);
    }

    [AvaloniaFact]
    public void CodeEntry_OkWithEmptyTextCompletesWithEmptyString()
    {
        var (view, _, results) = CodeEntry();
        Press(ButtonByContent(view, "UI.Buttons.OK"));
        Assert.Equal(new string?[] { "" }, results);
    }

    [AvaloniaFact]
    public void CodeEntry_CodeWithAmbiguousLettersIsRejected()
    {
        // Alfabet kodu pomija I, O, 0 i 1.
        var (view, _, results) = CodeEntry();
        All<TextBox>(view).Single().Text = "ABCD-EFGH-IOO1";
        Press(ButtonByContent(view, "UI.Buttons.OK"));
        Assert.Equal("", Assert.Single(results));
    }

    [AvaloniaFact]
    public void CodeEntry_CancelCompletesWithNullEvenWithValidCode()
    {
        var (view, _, results) = CodeEntry();
        All<TextBox>(view).Single().Text = "ABCD-EFGH-JKMN";
        Press(ButtonByContent(view, "UI.Buttons.Cancel"));
        Assert.Equal(new string?[] { null }, results);
    }

    // ---------- ModPackResultView ----------

    private static (ModPackResultView View, ModPackResultViewModel Vm) Result(string code = "ABCD-EFGH-JKMN", string? url = null)
    {
        var vm = new ModPackResultViewModel(code, url, "Label.Code", "Label.Link", "Btn.CopyCode", "Btn.CopyLink", "Btn.Close");
        var view = new ModPackResultView { DataContext = vm };
        Host(view);
        return (view, vm);
    }

    [AvaloniaFact]
    public void Result_ShowsLabelsAndReadOnlyCodeAndLink()
    {
        var (view, _) = Result();
        Assert.Contains("Label.Code", Texts(view));
        Assert.Contains("Label.Link", Texts(view));
        var boxes = All<TextBox>(view).ToList();
        Assert.Equal(2, boxes.Count);
        Assert.All(boxes, b => Assert.True(b.IsReadOnly));
        Assert.Equal("ABCD-EFGH-JKMN", boxes[0].Text);
    }

    [AvaloniaFact]
    public void Result_DefaultShareLinkIsBuiltFromCode()
    {
        var (view, _) = Result();
        Assert.Equal("https://susmodder.app/pack/ABCD-EFGH-JKMN", All<TextBox>(view).ElementAt(1).Text);
    }

    [AvaloniaFact]
    public void Result_ExplicitShareUrlOverridesDefault()
    {
        var (view, _) = Result(url: "https://example.test/p/1");
        Assert.Equal("https://example.test/p/1", All<TextBox>(view).ElementAt(1).Text);
    }

    [AvaloniaFact]
    public void Result_HasCopyCopyAndCloseButtonsWithLabels()
    {
        var (view, _) = Result();
        Assert.Equal(new[] { "Btn.CopyCode", "Btn.CopyLink", "Btn.Close" },
            All<Button>(view).Select(b => b.Content as string).ToArray());
    }

    [AvaloniaFact]
    public void Result_CloseButtonRaisesCloseRequested()
    {
        var (view, vm) = Result();
        var raised = 0;
        vm.CloseRequested += (_, _) => raised++;
        Press(ButtonByContent(view, "Btn.Close"));
        Assert.Equal(1, raised);
    }

    [AvaloniaFact]
    public void Result_CopyButtonsAreBoundToViewModelCommands()
    {
        var (view, vm) = Result();
        Assert.Same(vm.CopyCodeCommand, ButtonByContent(view, "Btn.CopyCode").Command);
        Assert.Same(vm.CopyLinkCommand, ButtonByContent(view, "Btn.CopyLink").Command);
    }

    [AvaloniaFact]
    public void Result_CopyWithoutMainWindowDoesNotThrow()
    {
        // Brak okna głównego w headless: schowek niedostępny, komenda ma się zakończyć bez wyjątku.
        var (view, _) = Result();
        Press(ButtonByContent(view, "Btn.CopyCode"));
        Press(ButtonByContent(view, "Btn.CopyLink"));
        Dispatcher.UIThread.RunJobs();
    }

    // ---------- ModPackPreviewView ----------

    private static (ModPackPreviewView View, ModPackPreviewViewModel Vm, ModPackServiceStub Svc, List<bool> Completed) Preview(
        ModPack pack, string platform = "steam", ModPackValidationResult? validation = null)
    {
        var svc = DispatchProxy.Create<Core.Services.IModPackService, ModPackServiceStub>();
        var stub = (ModPackServiceStub)(object)svc;
        if (validation != null) stub.Validation = validation;
        var vm = new ModPackPreviewViewModel(pack, svc, Loc, platform);
        var completed = new List<bool>();
        vm.Completed += (_, ok) => completed.Add(ok);
        var view = new ModPackPreviewView { DataContext = vm };
        Host(view);
        return (view, vm, stub, completed);
    }

    private static ModPack Plain() => new() { PackCode = "ABCD-EFGH-JKMN", ModName = "Super Pakiet" };

    private static ModPackExternalDll Dll(string status) =>
        new() { FileName = "x.dll", VtStatus = status };

    private static ModPackCustomArtifact Artifact(string status, string source = "github_dll") =>
        new() { FileName = "a.dll", DisplayName = "Art", SourceKind = source, Status = status, Sha256 = "0123456789abcdef0123" };

    private static string Details(Control view) =>
        All<TextBlock>(view).Single(t => t.Text?.Contains("ModPacks.PlatformVariantLabel") == true).Text!;

    [AvaloniaFact]
    public void Preview_HeaderShowsModNameWithPackCode()
    {
        var (view, _, _, _) = Preview(Plain());
        Assert.Contains("Super Pakiet (ABCD-EFGH-JKMN)", Texts(view));
    }

    [AvaloniaFact]
    public void Preview_HeaderWithoutPackCodeShowsOnlyName()
    {
        var (view, _, _, _) = Preview(new ModPack { ModName = "Sam Mod" });
        Assert.Contains("Sam Mod", Texts(view));
    }

    [AvaloniaFact]
    public void Preview_HeaderFallsBackToCatalogNameOfFullMod()
    {
        var pack = new ModPack { PackCode = "C", FullMod = new ModPackFullMod { Id = 5, Version = "1.0" } };
        var (view, _, _, _) = Preview(pack);
        Assert.Contains("Town Of Us (C)", Texts(view));
    }

    [AvaloniaFact]
    public void Preview_HeaderFallsBackToPackCodeWhenNoNames()
    {
        var (view, _, _, _) = Preview(new ModPack { PackCode = "ZZZZ-ZZZZ-ZZZZ" });
        Assert.Contains("ZZZZ-ZZZZ-ZZZZ (ZZZZ-ZZZZ-ZZZZ)", Texts(view));
    }

    [AvaloniaFact]
    public void Preview_LocalNameBoxStartsWithDisplayNameAndPlaceholder()
    {
        var (view, _, _, _) = Preview(Plain());
        var box = All<TextBox>(view).Single();
        Assert.Equal("Super Pakiet", box.Text);
        Assert.Equal("UI.Packs.LocalNamePlaceholder", box.PlaceholderText);
        Assert.Contains("UI.Packs.InstallAsNew", Texts(view));
    }

    [AvaloniaFact]
    public void Preview_EditedLocalNameFlowsToResolvedName()
    {
        var (view, vm, _, _) = Preview(Plain());
        All<TextBox>(view).Single().Text = "  Moja kopia ";
        Assert.Equal("Moja kopia", vm.ResolvedLocalDisplayName);
    }

    [AvaloniaFact]
    public void Preview_BlankLocalNameResolvesToNull()
    {
        var (view, vm, _, _) = Preview(Plain());
        All<TextBox>(view).Single().Text = "   ";
        Assert.Null(vm.ResolvedLocalDisplayName);
    }

    [AvaloniaFact]
    public void Preview_PlainPackHidesWarningAndConsentAndEnablesInstall()
    {
        var (view, _, _, _) = Preview(Plain());
        Assert.False(TextBlockWith(view, "ModPacks.ExternalDllWarning").IsEffectivelyVisible);
        Assert.False(All<CheckBox>(view).Single().IsEffectivelyVisible);
        Assert.True(ButtonByContent(view, "UI.Packs.InstallAsNewButton").IsEnabled);
    }

    [AvaloniaFact]
    public void Preview_DetailsListAuthorFullModAndPlatform()
    {
        var pack = new ModPack
        {
            PackCode = "C", ModName = "N", CreatorName = "Ala",
            FullMod = new ModPackFullMod { Id = 9, Version = "2.1" }
        };
        var details = Details(Preview(pack, platform: "epic").View);
        Assert.Contains("ModPacks.Author: Ala", details);
        Assert.Contains("ModPacks.FullModLabel: Better Crew v2.1", details);
        Assert.Contains("ModPacks.PlatformVariantLabel|epic", details);
    }

    [AvaloniaFact]
    public void Preview_DetailsUseIdWhenFullModMissingFromCatalog()
    {
        var pack = new ModPack { FullMod = new ModPackFullMod { Id = 404, Version = "1" }, ModName = "N" };
        Assert.Contains("ModPacks.FullModLabel: #404 v1", Details(Preview(pack).View));
    }

    [AvaloniaFact]
    public void Preview_DetailsListDllModsDiscordAndTou()
    {
        var pack = new ModPack
        {
            ModName = "N",
            DllMods = new[] { new ModPackDllMod { DllModId = 9, DllModVersion = "3" }, new ModPackDllMod { DllModId = 77, DllModVersion = "1" } },
            DiscordInvite = "https://discord.gg/abc",
            TouConfig = JsonDocument.Parse("{}").RootElement
        };
        var details = Details(Preview(pack).View);
        Assert.Contains("ModPacks.DllModsLabel:", details);
        Assert.Contains("  • Better Crew v3", details);
        Assert.Contains("  • #77 v1", details);
        Assert.Contains("ModPacks.DiscordLabel: https://discord.gg/abc", details);
        Assert.Contains("ModPacks.TouConfigLabel: ✓", details);
    }

    [AvaloniaFact]
    public void Preview_PackWithoutExpiryShowsNeverExpiresAndNoTtlLine()
    {
        var pack = new ModPack { ModName = "N", TtlDays = 30 };
        var details = Details(Preview(pack).View);
        Assert.Contains("ModPacks.ExpiresAt: ModPacks.NeverExpires", details);
        Assert.DoesNotContain("ModPacks.TtlLabel", details);
    }

    [AvaloniaFact]
    public void Preview_PackWithExpiryShowsTtlLine()
    {
        var pack = new ModPack { ModName = "N", TtlDays = 14, ExpiresAt = new DateTimeOffset(2030, 1, 2, 3, 4, 0, TimeSpan.Zero) };
        var details = Details(Preview(pack).View);
        Assert.Contains("ModPacks.TtlLabel: 14 ModPacks.TtlDaysSuffix", details);
        Assert.DoesNotContain("NeverExpires", details);
    }

    [AvaloniaFact]
    public void Preview_InstallWithValidPackCompletesTrue()
    {
        var (view, _, svc, completed) = Preview(Plain());
        Press(ButtonByContent(view, "UI.Packs.InstallAsNewButton"));
        Assert.Equal(new[] { true }, completed);
        Assert.False(svc.LastConsent);
    }

    [AvaloniaFact]
    public void Preview_InstallRejectedByValidationShowsErrorAndStaysOpen()
    {
        var (view, vm, _, completed) = Preview(Plain(),
            validation: new ModPackValidationResult { IsValid = false, ErrorMessage = "Serwer mówi nie" });
        Press(ButtonByContent(view, "UI.Packs.InstallAsNewButton"));
        Assert.Empty(completed);
        Assert.True(vm.IsBlockedVisible);
        Assert.True(TextBlockWith(view, "Serwer mówi nie").IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void Preview_InstallRejectedWithoutMessageUsesGenericFailureKey()
    {
        var (view, vm, _, completed) = Preview(Plain(), validation: new ModPackValidationResult { IsValid = false });
        Press(ButtonByContent(view, "UI.Packs.InstallAsNewButton"));
        Assert.Empty(completed);
        Assert.Equal("ModPacks.InstallFailed", vm.BlockedText);
    }

    [AvaloniaFact]
    public void Preview_CancelCompletesFalse()
    {
        var (view, _, _, completed) = Preview(Plain());
        Press(ButtonByContent(view, "UI.Buttons.Cancel"));
        Assert.Equal(new[] { false }, completed);
    }

    [AvaloniaFact]
    public void Preview_ExternalDllShowsWarningAndRequiresConsent()
    {
        var pack = new ModPack { ModName = "N", ExternalDlls = new[] { Dll("clean") } };
        var (view, vm, _, _) = Preview(pack);
        Assert.True(TextBlockWith(view, "ModPacks.ExternalDllWarning").IsEffectivelyVisible);
        Assert.True(TextBlockWith(view, "ModPacks.ExternalDllCaution").IsEffectivelyVisible);
        Assert.True(All<CheckBox>(view).Single().IsEffectivelyVisible);
        Assert.False(ButtonByContent(view, "UI.Packs.InstallAsNewButton").IsEnabled);
        Assert.False(vm.IsBlockedVisible);
    }

    [AvaloniaFact]
    public void Preview_ConsentCheckboxUsesCustomContentLabelAndCleanStatus()
    {
        var pack = new ModPack { ModName = "N", ExternalDlls = new[] { Dll("clean") } };
        var (view, _, _, _) = Preview(pack);
        Assert.Equal("ModPacks.CustomContent.InstallConsent", All<CheckBox>(view).Single().Content);
        Assert.Contains("ModPacks.VirusTotalClean", Texts(view));
    }

    [AvaloniaFact]
    public void Preview_TickingConsentEnablesInstallAndUntickingDisablesIt()
    {
        var pack = new ModPack { ModName = "N", ExternalDlls = new[] { Dll("clean") } };
        var (view, vm, _, _) = Preview(pack);
        var install = ButtonByContent(view, "UI.Packs.InstallAsNewButton");
        var consent = All<CheckBox>(view).Single();

        consent.IsChecked = true;
        Assert.True(vm.RiskConsent);
        Assert.True(install.IsEnabled);

        consent.IsChecked = false;
        Assert.False(install.IsEnabled);
    }

    [AvaloniaFact]
    public void Preview_InstallAfterConsentPassesConsentToValidator()
    {
        var pack = new ModPack { ModName = "N", ExternalDlls = new[] { Dll("clean") } };
        var (view, _, svc, completed) = Preview(pack);
        All<CheckBox>(view).Single().IsChecked = true;
        Press(ButtonByContent(view, "UI.Packs.InstallAsNewButton"));
        Assert.True(svc.LastConsent);
        Assert.Equal(new[] { true }, completed);
    }

    [AvaloniaFact]
    public void Preview_SuspiciousExternalDllBlocksInstallEvenWithConsent()
    {
        var pack = new ModPack { ModName = "N", ExternalDlls = new[] { Dll("suspicious") } };
        var (view, vm, _, _) = Preview(pack);
        All<CheckBox>(view).Single().IsChecked = true;
        Assert.False(ButtonByContent(view, "UI.Packs.InstallAsNewButton").IsEnabled);
        Assert.True(vm.IsBlockedVisible);
        Assert.Equal("ModPacks.VirusTotalSuspicious", vm.BlockedText);
        Assert.Contains("ModPacks.VirusTotalSuspicious", Texts(view));
    }

    [AvaloniaFact]
    public void Preview_PendingExternalDllBlocksInstallWithPendingScanMessage()
    {
        var pack = new ModPack { ModName = "N", ExternalDlls = new[] { Dll("pending") } };
        var (view, vm, _, _) = Preview(pack);
        Assert.Equal("ModPacks.CustomContent.InstallBlockedPendingScan", vm.BlockedText);
        Assert.False(ButtonByContent(view, "UI.Packs.InstallAsNewButton").IsEnabled);
    }

    [AvaloniaFact]
    public void Preview_RejectedArtifactBlocksInstallAsSuspicious()
    {
        var pack = new ModPack { ModName = "N", CustomArtifacts = new[] { Artifact("rejected") } };
        var (_, vm, _, _) = Preview(pack);
        Assert.True(vm.IsBlockedVisible);
        Assert.Equal("ModPacks.CustomContent.InstallBlockedSuspicious", vm.BlockedText);
        Assert.False(vm.IsInstallEnabled);
    }

    [AvaloniaFact]
    public void Preview_NotInstallableCustomPackIsBlockedAsPending()
    {
        var pack = new ModPack { ModName = "N", Installable = false, ExternalDlls = new[] { Dll("clean") } };
        var (_, vm, _, _) = Preview(pack);
        Assert.Equal("ModPacks.Errors.PendingScan", vm.BlockedText);
        Assert.False(vm.IsInstallEnabled);
    }

    // SUS-94: zestaw bez własnej zawartości, ale z installable=false, ma od razu zablokowane "Zainstaluj".
    [AvaloniaFact]
    public void Preview_NotInstallablePackWithoutCustomContent_DisablesInstallAtOnceAsPending()
    {
        var (view, vm, _, completed) = Preview(new ModPack { ModName = "N", Installable = false });
        Assert.False(ButtonByContent(view, "UI.Packs.InstallAsNewButton").IsEnabled);
        Assert.False(vm.IsInstallEnabled);
        Assert.True(vm.IsBlockedVisible);
        Assert.Equal("ModPacks.Errors.PendingScan", vm.BlockedText);
        Assert.Empty(completed);
    }

    [AvaloniaTheory]
    [InlineData("malicious")]
    [InlineData("suspicious")]
    public void Preview_NotInstallablePackFlaggedByScan_ShowsBlockedMessage(string vtStatus)
    {
        var (view, vm, _, _) = Preview(new ModPack { ModName = "N", Installable = false, VtStatus = vtStatus });
        Assert.False(ButtonByContent(view, "UI.Packs.InstallAsNewButton").IsEnabled);
        Assert.Equal("ModPacks.Errors.BlockedByScan", vm.BlockedText);
    }

    // SUS-94: zgoda na ryzyko nie może odblokować zestawu, którego serwer nie dopuszcza do instalacji.
    [AvaloniaFact]
    public void Preview_NotInstallableCleanCustomPack_RiskConsentKeepsInstallDisabled()
    {
        var (_, vm, _, _) = Preview(new ModPack { ModName = "N", Installable = false, ExternalDlls = new[] { Dll("clean") } });
        vm.RiskConsent = true;
        Assert.False(vm.IsInstallEnabled);
    }

    [AvaloniaFact]
    public void Preview_InstallablePackWithoutCustomContent_StaysEnabledAndUnblocked()
    {
        var (view, vm, _, _) = Preview(new ModPack { ModName = "N", Installable = true });
        Assert.True(ButtonByContent(view, "UI.Packs.InstallAsNewButton").IsEnabled);
        Assert.False(vm.IsBlockedVisible);
    }

    [AvaloniaFact]
    public void Preview_NotInstallablePlainPackStaysInstallable()
    {
        // Installable=false dotyczy tylko paczek z własną zawartością.
        var (_, vm, _, _) = Preview(new ModPack { ModName = "N", Installable = false });
        Assert.True(vm.IsInstallEnabled);
        Assert.False(vm.IsBlockedVisible);
    }

    [AvaloniaFact]
    public void Preview_PendingCustomFullModKeepsInstallDisabledAndShowsItInDetails()
    {
        var pack = new ModPack
        {
            ModName = "N",
            CustomFullMod = new ModPackCustomArtifact { DisplayName = "Moj Full", Status = "pending", AmongVersion = "2024.1" }
        };
        var (view, vm, _, _) = Preview(pack);
        // BUG?: GetCustomContentStatusKey ma gałąź dla niezweryfikowanego CustomFullMod, ale konstruktor
        // blokuje tylko przy Installable=false/ExternalDll/CustomArtifacts, więc komunikat się nie pokazuje
        // (przycisk zostaje wyłączony, bo UpdateInstallButton wraca wcześniej). Test opisuje stan obecny.
        Assert.False(vm.IsBlockedVisible);
        Assert.False(vm.IsInstallEnabled);
        Assert.True(All<CheckBox>(view).Single().IsEffectivelyVisible);
        var details = Details(view);
        Assert.Contains("ModPacks.FullModLabel: Moj Full (ModPacks.CustomFull.Title, pending)", details);
        Assert.Contains("ModPacks.CustomFull.AmongVersionLabel: 2024.1", details);
    }

    [AvaloniaFact]
    public void Preview_DetailsListExternalDllsAndArtifactsWithShortHash()
    {
        var pack = new ModPack
        {
            ModName = "N",
            ExternalDlls = new[] { Dll("clean") },
            CustomArtifacts = new[] { Artifact("clean"), Artifact("clean", "uploaded_dll") }
        };
        var details = Details(Preview(pack).View);
        Assert.Contains("  • x.dll (clean)", details);
        Assert.Contains("  • Art (GitHub, clean, 0123456789ab…)", details);
        Assert.Contains("ModPacks.CustomContent.SourceUploadedDll", details);
    }

    [AvaloniaFact]
    public void Preview_BlockedTextHiddenForCleanPack()
    {
        var pack = new ModPack { ModName = "N", CustomArtifacts = new[] { Artifact("clean") } };
        var (_, vm, _, _) = Preview(pack);
        Assert.False(vm.IsBlockedVisible);
        Assert.False(vm.IsInstallEnabled);
    }
}
