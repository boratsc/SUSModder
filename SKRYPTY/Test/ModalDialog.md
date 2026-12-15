# Wspólny dialog `ModalDialog` (SUS-50)

`SUSModder/Views/ModalDialog.cs` buduje w kodzie okno dialogowe według wzorca E6 (ikona w okręgu, tytuł,
zdanie, treść, przyciski). Kolory i typografia pochodzą ze `Styles/ModalStyle.axaml` (globalnie),
animacje wejścia ze `Styles/ModalDialogStyle.axaml` (dołączany do okna). Nie dopisuj nowego okna `.axaml`
dla zwykłego potwierdzenia, komunikatu albo postępu.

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

Zamknięcie krzyżykiem daje `ResultValue == null` (dla `ShowDialog<bool>`: `false`).

## Co daje `ModalDialogOptions`

| Parametr | Do czego |
|---|---|
| `Icon`, `IconFontSize`, `Tone` | ikona w okręgu; tekst zamiast symbolu (np. „✓”) |
| `Title`, `Message`, `MessageMaxWidth`, `MessageMargin` | nagłówek i zdanie (`TitleText`, `MessageText`) |
| `Body` | dowolna treść własna (ostrzeżenie, lista, nazwa); nazwane kontrolki znajdzie `FindControl` |
| `CheckBoxes` | pola wyboru; stan w `ModalDialogCheckBox.IsChecked` po zamknięciu |
| `InfoLoader`, `InfoIcon` | wiersz informacji liczony w tle (np. rozmiar katalogów: `DirectorySize.Measure`); null/wyjątek = ukryty |
| `Details` | treść pod zwiniętym „Szczegóły” |
| `ShowProgress`, `ProgressTrackWidth` | procent w okręgu i pasek; aktualizacja `SetProgress(int)` |
| `ContentMaxHeight` | przewijanie treści |
| `Buttons` | rola (`Primary` GOLD, `Secondary` outlined, `Danger`), `Result`, `IsDefault` (Enter), `IsCancel` (Escape), `ShakeIntensity`, `OnClick` (własna obsługa bez automatycznego zamknięcia) |
| `ExtendIntoTitleBar`, `Animation` | okno bez ramki z akrylem / zwykła ramka; animacje pełne, sam fade albo brak |
| `Padding`, `ContentSpacing`, `ActionsMargin`, `PinActionsToBottom`, `ContentInGridRows` | układ (domyślnie jak dialogi potwierdzeń) |

Klocki do treści: `CreateText` (kolor z zasobu motywu), `CreateValueGrid` (etykieta: wartość),
`CreateInfoRow` + `ShowInfoWhenReady`, `CreateDetails`.

## Okno z własnym API

Gdy wywołujący potrzebuje typowanego wyniku albo metod (postęp, podsumowanie), zrób cienką klasę pochodną:
konstruktor ustawia `Width`/`Height`, buduje opcje i woła `Build(options)`; wynik wystawia jako właściwość
nad `ResultValue`. Wzory: `UninstallConfirmDialog` (najprostszy), `SUStatsConfirmDialog` (trzy wyniki),
`UpdateProgressDialog` (postęp), `UpdateModConfirmDialog` (rozbudowane „Szczegóły”).

## Testy

Testy headless: `SUSModder.Tests/Headless/ModalDialogHeadlessTests.cs` (sam `ModalDialog`) i
`ModalDialogsCharacterizationTests.cs` (zachowanie dawnych okien). Uruchomienie: `Headless-vm201.md`.
