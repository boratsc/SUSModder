# Wspólny dialog `ModalDialog` (SUS-50)

`SUSModder/Views/ModalDialog.cs` buduje w kodzie dialog według wzorca E6 (ikona w okręgu, tytuł,
zdanie, treść, przyciski). Kolory i typografia pochodzą ze `Styles/ModalStyle.axaml` (globalnie),
animacje wejścia ze `Styles/ModalDialogStyle.axaml` (dołączany do okna). Nie dopisuj nowego okna `.axaml`
dla zwykłego potwierdzenia, komunikatu albo postępu.

## Gdzie się pokazuje: nakładka w oknie głównym

Wzorem jest panel „sukces instalacji” (`PostInstallSuccessView`): dialog nie jest osobnym oknem, tylko kartą E6
(`Border.modal-card`) na półprzezroczystym tle (`Border.tool-modal-overlay`) w warstwie `ModalOverlayHost`
okna głównego (`MainWindow.axaml`, `x:Name="ModalOverlay"`, nad menu „Więcej”, pod toastami). Wejście jak
`fade-in-panel` (0,4 s); wjazdy ikony i treści z `ModalDialogStyle.axaml` są w nakładce wyłączone.

`ModalDialog` nadal dziedziczy po `Window`, ale ukrywa (`new`) `ShowDialog`, `ShowDialog<T>`, `Show(owner)` i `Close`.
Wywołanie na typie dialogu wybiera miejsce samo:

| Właściciel (`owner`) | Gdzie |
|---|---|
| okno z `ModalOverlayHost` (MainWindow), widoczne | nakładka; drugi `ShowDialog` czeka w kolejce, aż zamknie się pierwszy |
| dialog pokazany w nakładce (np. `MessageDialog` z `VelopackUpdateDialog`) | nakładka, od razu na wierzchu (bez kolejki, inaczej zakleszczenie) |
| `Show(owner)` (okna postępu) | nakładka, od razu; nie blokuje kolejki (dialogi z przepływu aktualizacji wchodzą nad nim) |
| splash, inne okno, ukryte okno główne, testy bez `ModalOverlayHost` | zwykłe okno jak dotąd |

Zachowanie w nakładce: Enter/Escape obsługują przyciski `IsDefault`/`IsCancel` (karty spod wierzchu są odłączone,
więc reaguje tylko dialog z wierzchu; `MainWindow_KeyDown` oddaje Escape nakładce), Tab krąży w karcie, `Opened`/`Closed`
(i `OnOpened`/`OnClosed`) są wywoływane jak dla okna, `FindControl` i nazwy kontrolek działają bez zmian.
Zamknięcie okna głównego kończy otwarte i czekające dialogi wynikiem `null` (jak krzyżyk).
Zamiast `IsVisible` sprawdzaj `IsOpen` (dialog w nakładce nie jest widocznym oknem); `IsInOverlay` mówi, gdzie jest.

Uwaga: wywołanie przez referencję typu `Window` (np. `Window w = dialog; w.ShowDialog(...)`) omija nakładkę.
Okno, które nie jest `ModalDialog`, nie może mieć za właściciela dialogu z nakładki (to nie jest widoczne okno).

## Nowy dialog bez własnej klasy

```csharp
var dialog = new ModalDialog(new ModalDialogOptions
{
    WindowTitle = loc.Get("Moja.WindowTitle"),
    Icon = Symbol.Delete,                 // FluentIcons Symbol albo tekst, np. "✓"
    Tone = ModalDialogTone.Danger,        // Accent (złoty), Success, Danger
    Title = loc.Get("Moja.Title"),
    Message = loc.Get("Moja.Message"),
    CheckBoxes = new[] { new ModalDialogCheckBox("KeepConfigCheckBox", loc.Get("Moja.KeepConfig")) },
    Buttons = new[]
    {
        new ModalDialogButton("ConfirmButton", loc.Get("Moja.Confirm"), ModalButtonRole.Danger) { Result = true, ShakeIntensity = 8 },
        new ModalDialogButton("CancelButton", loc.Get("UI.Buttons.Cancel"), ModalButtonRole.Secondary) { Result = false, IsCancel = true }
    }
}) { Width = 480, Height = 360 };

var confirmed = await dialog.ShowDialog<bool>(owner);   // albo: await dialog.ShowDialog(owner); dialog.ResultValue
```

Zamknięcie krzyżykiem (w oknie) albo `Close()` daje `ResultValue == null` (dla `ShowDialog<bool>`: `false`).

## Co daje `ModalDialogOptions`

| Parametr | Do czego |
|---|---|
| `Icon`, `IconFontSize`, `Tone` | ikona w okręgu; tekst zamiast symbolu (np. „✓”) |
| `Title`, `Message`, `MessageMaxWidth`, `MessageMargin` | nagłówek i zdanie (`TitleText`, `MessageText`) |
| `Body` | dowolna treść własna (ostrzeżenie, lista, nazwa); nazwane kontrolki znajdzie `FindControl` |
| `StretchBody` | `Body` zajmuje całą wolną wysokość karty (listy, logi z własnym `ScrollViewer`) |
| `CheckBoxes` | pola wyboru; stan w `ModalDialogCheckBox.IsChecked` po zamknięciu |
| `InfoLoader`, `InfoIcon` | wiersz informacji liczony w tle (np. rozmiar katalogów: `DirectorySize.Measure`); null/wyjątek = ukryty |
| `Details` | treść pod zwiniętym „Szczegóły” |
| `ShowProgress`, `ProgressTrackWidth` | procent w okręgu i pasek; aktualizacja `SetProgress(int)` |
| `ContentMaxHeight` | przewijanie treści |
| `Buttons` | rola (`Primary` GOLD, `Secondary` outlined, `Danger`), `Result`, `IsDefault` (Enter), `IsCancel` (Escape), `ShakeIntensity`, `OnClick` (własna obsługa bez automatycznego zamknięcia) |
| `ExtendIntoTitleBar`, `Animation` | okno bez ramki z akrylem / zwykła ramka; animacje pełne, sam fade albo brak |
| `Padding`, `ContentSpacing`, `ActionsMargin`, `PinActionsToBottom`, `ContentInGridRows` | układ (domyślnie jak dialogi potwierdzeń) |

`ExtendIntoTitleBar`, `WindowTitle` i rozmiar okna dotyczą tylko trybu okna; w nakładce `Width`/`Height` dialogu
wyznaczają rozmiar karty.

Klocki do treści: `CreateText` (kolor z zasobu motywu), `CreateValueGrid` (etykieta: wartość),
`CreateInfoRow` + `ShowInfoWhenReady`, `CreateDetails`.

## Okno z własnym API

Gdy wywołujący potrzebuje typowanego wyniku albo metod (postęp, podsumowanie), zrób cienką klasę pochodną:
konstruktor ustawia `Width`/`Height`, buduje opcje i woła `Build(options)`; wynik wystawia jako właściwość
nad `ResultValue`. Wzory: `MessageDialog`, `ConfirmDialog`, `PromptDialog` (ogólne), `UninstallConfirmDialog` (najprostszy), `SUStatsConfirmDialog` (trzy wyniki),
`UpdateProgressDialog` (postęp), `UpdateModConfirmDialog` (rozbudowane „Szczegóły”).

Treść z bindingami do viewmodelu, szablonami list albo własnymi stylami zostaje w XAML jako `UserControl`
(`XxxView.axaml`, z `x:DataType`) podany w `Body` ze `StretchBody = true`; klasa dialogu ustawia `DataContext`
przed `Build` (karta nakładki dostaje `DataContext` dialogu). Zamykanie z viewmodelu idzie zdarzeniem
(`CloseRequested`), które woła `Close()` dialogu, nigdy przez referencję `Window` w viewmodelu (ominęłaby nakładkę).
Wczytywanie danych po otwarciu: zdarzenie `Opened`, nie `Loaded` treści (w nakładce treść podpina się ponownie,
gdy zamknie się dialog nad nią). Własna obsługa klawiszy (np. Escape przerywa pomiar): handler na `TopLevel`
treści podpinany w `AttachedToVisualTree` (wzór: `StorageOverviewDialog`). Okna, które dało się powiększać,
zostawiają `CanResize` i minimalny rozmiar w trybie okna; w nakładce karta ma stały rozmiar `Width`/`Height`.
Wzory: `EpicErrorDialog`, `ModChangelogDialog`, `FirewallModSelectionDialog`, `StorageOverviewDialog`,
`EnvironmentCheckReportDialog`, `LoadServerConfigDialog`, `SteamQrAuthDialog`, `ChangePresetNamesDialog`.

## Testy

Testy headless: `SUSModder.Tests/Headless/ModalDialogHeadlessTests.cs` (sam `ModalDialog`),
`ModalDialogsCharacterizationTests.cs` (zachowanie dawnych okien), `SpecializedDialogsOverlayTests.cs` i
`MediumDialogsOverlayTests.cs` (okna przeniesione w partiach 2 i 3, dane z `Support/DialogSamples.cs`), `ModalOverlayHeadlessTests.cs` (nakładka: wynik,
Enter/Escape, kolejka, dialog zagnieżdżony, postęp, zamknięcie właściciela, fallback do okna) oraz
`ModalOverlayRenderTests.cs`: render Skia KAŻDEGO dialogu na `ModalDialog` w nakładce prawdziwego `MainWindow`
(1270x960) i jako zwykłe okno (fallback), ze stylami i zasobami czytanymi z `App.axaml`. Sprawdza Opacity treści,
rozmiar ikony i tytułu oraz render obszaru nad przyciskami (odsetek pikseli różnych od tła, jasne piksele tekstu).
Klatki: katalog tymczasowy, `sus50-overlay-<dialog>.png` i `sus50-window-<dialog>.png`.
Testy struktury nie wykryją niewidocznej treści: nowy sposób pokazywania sprawdzaj renderem.

**Reguła: nowy dialog = nowa fabryka w teście renderu.** Klasa pochodna `ModalDialog` wymaga wpisu w
`ModalOverlayRenderTests.Factories` (z danymi przykładowymi), a `new ModalDialog(...)` w kodzie produkcyjnym wpisu w
`DirectUses` (klucz: ścieżka pliku). Testy `EveryModalDialogSubclassHasRenderFactory` i `EveryDirectNewModalDialogIsListed`
padają z nazwą brakującego dialogu.

Test nie zależy od zegara animacji: w nakładce kończy przejście `fade-in-panel` od razu (warstwa bez `Transitions`),
a w trybie okna usuwa z dialogu `ModalDialogStyle.axaml` przed `ShowDialog` (klasy animacji są dodawane jak w aplikacji,
ale nic ich nie animuje). W obu trybach wymaga Opacity 1 i jasnego tekstu nad przyciskami. Animacje wejścia okna
w headless potrafią stanąć w połowie, więc czekanie na nie dawało niestabilne wyniki.

Klasy animacji wejścia (`modal-fade`, `modal-icon-anim`, `content-panel`) `ModalDialog` dodaje dopiero przy pokazaniu
jako okno. Dodane wcześniej startowały na zegarze niepokazanego okna i w nakładce treść zostawała z Opacity 0. Uruchomienie: `Headless-vm201.md`.
