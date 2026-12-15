using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SUSModder.Core.Utilities;
using Xunit;

namespace SUSModder.Core.Tests.Utilities;

/// <summary>SUS-49: gwarancje wspólnej obwiedni operacji (bez MainWindowViewModel).</summary>
public class OperationRunnerTests
{
    private sealed class Card : IOperationTarget
    {
        public string Key { get; init; } = "Mod";
        public bool IsBusy { get; set; }
        public bool ShowsProgress { get; private set; }
        public bool ThrowOnBusy { get; init; }
        public List<string> Calls { get; } = new();

        public void SetBusy(bool busy, bool showProgress)
        {
            Calls.Add($"SetBusy({busy},{showProgress})");
            IsBusy = busy;
            ShowsProgress = busy && showProgress;
            if (busy && ThrowOnBusy)
                throw new InvalidOperationException("Call from invalid thread");
        }
    }

    private sealed class Harness
    {
        public readonly ModOperationReservations Reservations = new();
        public int Counter;
        public readonly List<string> Events = new();
        public readonly List<string> Log = new();
        public bool ThrowOnEnter;

        public OperationRunner Runner => new(
            action => { action(); return Task.CompletedTask; },
            Reservations,
            () =>
            {
                Counter++;
                Events.Add("enter");
                if (ThrowOnEnter) throw new InvalidOperationException("Sync z wątku puli");
            },
            () => { Counter--; Events.Add("exit"); },
            Log.Add);

        public bool IsReserved(string key)
        {
            if (!Reservations.TryReserve(key)) return true;
            Reservations.Release(key);
            return false;
        }
    }

    [Fact]
    public async Task ExceptionInBodyClearsFlagReleasesReservationAndCounterAndReportsOnce()
    {
        var h = new Harness();
        var card = new Card();
        var errors = 0;

        var outcome = await h.Runner.RunAsync(card,
            new OperationOptions { CountsAsInstallation = true, OnError = _ => { errors++; return Task.CompletedTask; } },
            () => throw new InvalidOperationException("baza zablokowana"));

        Assert.Equal(OperationOutcome.Failed, outcome);
        Assert.False(card.IsBusy);
        Assert.False(h.IsReserved("Mod"));
        Assert.Equal(0, h.Counter);
        Assert.Equal(1, errors);
        Assert.Contains(h.Log, l => l.Contains("baza zablokowana"));
    }

    // C11: wyjątek przy wejściu (zapis bindowanej flagi albo licznika z wątku puli) nic nie zostawia.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ExceptionWhileEnteringLeaksNothingAndBodyDoesNotRun(bool throwOnBusy, bool throwOnEnter)
    {
        var h = new Harness { ThrowOnEnter = throwOnEnter };
        var card = new Card { ThrowOnBusy = throwOnBusy };
        var bodyRan = false;
        var errors = 0;

        var outcome = await h.Runner.RunAsync(card,
            new OperationOptions { CountsAsInstallation = true, OnError = _ => { errors++; return Task.CompletedTask; } },
            () => { bodyRan = true; return Task.CompletedTask; });

        Assert.Equal(OperationOutcome.Failed, outcome);
        Assert.False(bodyRan);
        Assert.False(card.IsBusy);
        Assert.False(h.IsReserved("Mod"));
        Assert.Equal(0, h.Counter);
        Assert.Equal(1, errors);
    }

    // C1/C2/C3: druga operacja na tym samym kluczu w trakcie pierwszej jest odrzucana i nie rusza pierwszej.
    [Fact]
    public async Task SecondOperationOnTheSameKeyIsRefusedAndLeavesTheFirstIntact()
    {
        var h = new Harness();
        var card = new Card();
        var gate = new TaskCompletionSource();
        var busyCalls = 0;
        var secondRan = false;

        var first = h.Runner.RunAsync(card, new OperationOptions { CountsAsInstallation = true }, () => gate.Task);

        // Inny obiekt karty z tym samym kluczem (np. wiersz zestawu podmieniony przez odświeżenie listy).
        var refreshedCard = new Card();
        var second = await h.Runner.RunAsync(refreshedCard,
            new OperationOptions { CountsAsInstallation = true, OnBusy = () => { busyCalls++; return Task.CompletedTask; } },
            () => { secondRan = true; return Task.CompletedTask; });

        Assert.Equal(OperationOutcome.Busy, second);
        Assert.False(secondRan);
        Assert.Equal(1, busyCalls);
        Assert.Empty(refreshedCard.Calls);
        Assert.True(card.IsBusy);
        Assert.True(h.IsReserved("Mod"));
        Assert.Equal(1, h.Counter);

        gate.SetResult();
        Assert.Equal(OperationOutcome.Succeeded, await first);
        Assert.False(card.IsBusy);
        Assert.Equal(0, h.Counter);
    }

    [Fact]
    public async Task BusyCardFlagIsRefusedWithoutTakingTheReservation()
    {
        var h = new Harness();
        var card = new Card { IsBusy = true };

        var outcome = await h.Runner.RunAsync(card, new OperationOptions(), () => Task.CompletedTask);

        Assert.Equal(OperationOutcome.Busy, outcome);
        Assert.True(card.IsBusy); // cudza flaga nie jest gaszona
        Assert.False(h.IsReserved("Mod"));
    }

    [Fact]
    public async Task CancelledCleansUpFullyWithoutReportingAnError()
    {
        var h = new Harness();
        var card = new Card();
        var errors = 0;
        OperationOutcome? seenByAfter = null;

        var outcome = await h.Runner.RunAsync(card,
            new OperationOptions
            {
                CountsAsInstallation = true,
                OnError = _ => { errors++; return Task.CompletedTask; },
                After = o => { seenByAfter = o; return Task.CompletedTask; }
            },
            () => Task.FromResult(OperationOutcome.Cancelled));

        Assert.Equal(OperationOutcome.Cancelled, outcome);
        Assert.Equal(OperationOutcome.Cancelled, seenByAfter);
        Assert.Equal(0, errors);
        Assert.False(card.IsBusy);
        Assert.False(h.IsReserved("Mod"));
        Assert.Equal(0, h.Counter);
    }

    // C5: wyjątek w odświeżeniu albo w samym komunikacie błędu nie wychodzi na dispatcher.
    [Fact]
    public async Task ExceptionsInAfterAndOnErrorAreLoggedAndDoNotEscape()
    {
        var h = new Harness();

        var succeeded = await h.Runner.RunAsync(new Card(),
            new OperationOptions { After = _ => throw new InvalidOperationException("odświeżenie") },
            () => Task.CompletedTask);
        var failed = await h.Runner.RunAsync(new Card { Key = "Other" },
            new OperationOptions { OnError = _ => throw new InvalidOperationException("dialog") },
            () => throw new InvalidOperationException("operacja"));

        Assert.Equal(OperationOutcome.Succeeded, succeeded);
        Assert.Equal(OperationOutcome.Failed, failed);
        Assert.Contains(h.Log, l => l.Contains("odświeżenie"));
        Assert.Contains(h.Log, l => l.Contains("dialog"));
    }

    [Fact]
    public async Task WithoutCardProgressTheCardIsStillLockedButShowsNoProgressBar()
    {
        var h = new Harness();
        var card = new Card();
        bool busyInside = false, progressInside = true;

        await h.Runner.RunAsync(card, new OperationOptions { ShowProgress = false }, () =>
        {
            busyInside = card.IsBusy;
            progressInside = card.ShowsProgress;
            return Task.CompletedTask;
        });

        Assert.True(busyInside);
        Assert.False(progressInside);
        Assert.Equal(new[] { "SetBusy(True,False)", "SetBusy(False,False)" }, card.Calls);
        Assert.Equal(0, h.Counter); // bez CountsAsInstallation licznik nietknięty
        Assert.Empty(h.Events);
    }

    // Klucz z mutowalnego źródła (ModItem.Name): zwalniamy ten, który zarezerwowaliśmy.
    [Fact]
    public async Task ReleasesTheKeyTakenAtEntryEvenWhenTheTargetKeyChanges()
    {
        var h = new Harness();
        var card = new Card { Key = "Stara nazwa" };
        var renamed = new Card { Key = "Nowa nazwa" };

        await h.Runner.RunAsync(new RenamingCard(card, renamed), new OperationOptions(), () => Task.CompletedTask);

        Assert.False(h.IsReserved("Stara nazwa"));
        Assert.False(h.IsReserved("Nowa nazwa"));
    }

    private sealed class RenamingCard(Card before, Card after) : IOperationTarget
    {
        private bool _entered;
        public string Key => _entered ? after.Key : before.Key;
        public bool IsBusy => before.IsBusy;
        public void SetBusy(bool busy, bool showProgress)
        {
            _entered = true;
            before.SetBusy(busy, showProgress);
        }
    }

    // Odświeżenie listy pomija pracę przy liczniku > 0, więc After musi widzieć wszystko zwolnione.
    [Fact]
    public async Task AfterRunsOnlyOnceFlagReservationAndCounterAreReleased()
    {
        var h = new Harness();
        var card = new Card();
        (bool busy, bool reserved, int counter)? atAfter = null;

        await h.Runner.RunAsync(card,
            new OperationOptions
            {
                CountsAsInstallation = true,
                After = _ => { atAfter = (card.IsBusy, h.IsReserved("Mod"), h.Counter); return Task.CompletedTask; }
            },
            () => Task.CompletedTask);

        Assert.Equal((false, false, 0), atAfter);
        Assert.Equal(new[] { "enter", "exit" }, h.Events);
    }

    // Etap 4: aktualizacja moda (ręczna, interaktywna, automatyczna, zbiorcza) sprawdza tylko rezerwację.
    [Fact]
    public async Task IgnoreTargetBusy_RunsOnForeignCardFlagWithoutTouchingIt()
    {
        var h = new Harness();
        var card = new Card { IsBusy = true }; // flagę trzyma ktoś inny (bez rezerwacji)
        var ran = false;

        var outcome = await h.Runner.RunAsync(card,
            new OperationOptions { CountsAsInstallation = true, IgnoreTargetBusy = true },
            () => { ran = true; return Task.CompletedTask; });

        Assert.Equal(OperationOutcome.Succeeded, outcome);
        Assert.True(ran);
        Assert.Empty(card.Calls);  // ani blokada, ani zdjęcie cudzej flagi
        Assert.True(card.IsBusy);
        Assert.False(h.IsReserved("Mod"));
        Assert.Equal(new[] { "enter", "exit" }, h.Events);
    }

    [Fact]
    public async Task IgnoreTargetBusy_StillRefusesWhenTheReservationIsHeld()
    {
        var h = new Harness();
        var card = new Card();
        var busyCalls = 0;
        h.Reservations.TryReserve("Mod");

        var outcome = await h.Runner.RunAsync(card,
            new OperationOptions
            {
                CountsAsInstallation = true,
                IgnoreTargetBusy = true,
                OnBusy = () => { busyCalls++; return Task.CompletedTask; }
            },
            () => throw new InvalidOperationException("nie powinno ruszyć"));

        Assert.Equal(OperationOutcome.Busy, outcome);
        Assert.Equal(1, busyCalls);
        Assert.Empty(card.Calls);
        Assert.Empty(h.Events);
        Assert.True(h.IsReserved("Mod")); // rezerwacja właściciela nietknięta
    }

    // Aktualizacja z oknem postępu: karta zablokowana (C1), pasek w oknie, nie na karcie.
    [Fact]
    public async Task IgnoreTargetBusy_OnFreeCardBlocksItLikeAnyOperation()
    {
        var h = new Harness();
        var card = new Card();
        bool? busyInBody = null;

        await h.Runner.RunAsync(card,
            new OperationOptions { IgnoreTargetBusy = true, ShowProgress = false },
            () => { busyInBody = card.IsBusy && !card.ShowsProgress; return Task.CompletedTask; });

        Assert.True(busyInBody);
        Assert.Equal(new[] { "SetBusy(True,False)", "SetBusy(False,False)" }, card.Calls);
    }

    // Cofnięcie konfiguracji po nieudanej aktualizacji jest częścią operacji: biegnie, zanim rezerwacja puści.
    [Fact]
    public async Task WorkAtTheEndOfTheBodyRunsWhileTheModIsStillReserved()
    {
        var h = new Harness();
        bool? reservedDuringRollback = null;

        var outcome = await h.Runner.RunAsync(new Card(),
            new OperationOptions { CountsAsInstallation = true, IgnoreTargetBusy = true },
            async () =>
            {
                await Task.Yield();
                reservedDuringRollback = h.IsReserved("Mod");
                return OperationOutcome.Failed;
            });

        Assert.Equal(OperationOutcome.Failed, outcome);
        Assert.True(reservedDuringRollback);
        Assert.False(h.IsReserved("Mod"));
    }
}
