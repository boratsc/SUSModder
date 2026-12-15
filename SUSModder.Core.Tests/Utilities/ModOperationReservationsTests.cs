using SUSModder.Core.Utilities;
using Xunit;

namespace SUSModder.Core.Tests.Utilities;

public class ModOperationReservationsTests
{
    [Fact]
    public void SecondReservationOfTheSameModIsRefusedUntilReleased()
    {
        var r = new ModOperationReservations();

        Assert.True(r.TryReserve("Town of Us"));
        Assert.False(r.TryReserve("town of us")); // nazwy bez rozróżniania wielkości liter
        Assert.True(r.TryReserve("Other"));

        r.Release("Town of Us");
        Assert.True(r.TryReserve("Town of Us"));
    }

    // SUS-49 C1: odinstalowanie w trakcie aktualizacji (rezerwację trzyma aktualizacja, flaga karty nie).
    [Fact]
    public void TryBeginIsRefusedWhileAnotherOperationHoldsTheReservationEvenWithoutCardFlag()
    {
        var r = new ModOperationReservations();
        Assert.True(r.TryReserve("Mod")); // aktualizacja z oknem postępu: rezerwacja bez IsInstalling

        Assert.False(r.TryBegin("Mod", cardFlagBusy: false));
    }

    // SUS-49 C2: uruchomienie nie może ani wejść w cudzą operację, ani jej zwolnić.
    [Fact]
    public void RefusedTryBeginLeavesTheOwnersReservationIntact()
    {
        var r = new ModOperationReservations();
        Assert.True(r.TryBegin("Mod", cardFlagBusy: false)); // właściciel (aktualizacja)

        Assert.False(r.TryBegin("Mod", cardFlagBusy: false)); // uruchomienie z zasobnika: odmowa, bez zwalniania
        Assert.False(r.TryReserve("Mod")); // rezerwacja właściciela nadal trzyma

        r.Release("Mod"); // dopiero właściciel zwalnia
        Assert.True(r.TryBegin("Mod", cardFlagBusy: false));
    }

    [Fact]
    public void BusyCardFlagRefusesWithoutLeavingAReservation()
    {
        var r = new ModOperationReservations();

        Assert.False(r.TryBegin("Mod", cardFlagBusy: true));
        Assert.True(r.TryReserve("Mod")); // odmowa nie zostawiła rezerwacji
    }
}
