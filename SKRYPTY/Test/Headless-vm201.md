# Testy UI headless (Avalonia.Headless) na vm201

Testy zachowania widoków (SUS-70) leżą w `SUSModder.Tests/Headless/` i używają `[AvaloniaFact]`
z pakietu `Avalonia.Headless.XUnit` (wersja zgodna z Avalonią projektu, obecnie 12.1.4).
Uruchamiają się tylko na Windows (TFM `net11.0-windows`), czyli na vm201; na Linuksie da się je co najwyżej zbudować:
`dotnet build SUSModder.Tests -p:EnableWindowsTargeting=true`.

## Uruchomienie (vm201, worktree `C:\Development\SUSModder-SUS-n`)

```powershell
dotnet test SUSModder.Tests --filter "FullyQualifiedName~SUSModder.Tests.Headless"
```

Cały projekt (sprawdza, że headless nie psuje reszty): `dotnet test SUSModder.Tests`.

## Jak jest izolowany bootstrap platformy

- Platforma Avalonii startuje leniwie, dopiero przy pierwszym `[AvaloniaFact]` (assembly-level
  `[AvaloniaTestApplication]` w `HeadlessTestApp.cs`). Zwykłe `[Fact]` jej nie ruszają.
- Własna aplikacja `HeadlessTestApp` (tylko FluentTheme), nie `SUSModder.App` (DI, tray, WebView, Velopack).
- Testy dziedziczą po `HeadlessViewTestBase`: kolekcja `Headless UI` z `DisableParallelization`,
  podmiana `App._serviceProvider` na fake lokalizacji (klucze zamiast tekstów) i przywrócenie po teście.
- Nie używać `[assembly: AvaloniaTestFramework]`: przejęłoby wszystkie testy assembly.

## Dodawanie scenariuszy

Dziedzicz po `HeadlessViewTestBase`, oznacz `[AvaloniaFact]`/`[AvaloniaTheory]`, otwórz widok przez `Show()`,
klikaj `button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent))`, po akcjach asynchronicznych `Dispatcher.UIThread.RunJobs()`.

## Wersja xunit.v3

`Avalonia.Headless.XUnit` 12.1.4 do 12.2.1 jest zbudowany przeciw `xunit.v3.extensibility.core` 3.2.2 i używa jego
wewnętrznego API (`TestIntrospectionHelper.GetTestCaseDetails`). Z xunit.v3 4.0.x discovery kończy się
`MissingMethodException`, dlatego `SUSModder.Tests` ma `xunit.v3.mtp-off` 3.2.2 (reszta repo zostaje na 4.0.4).
Przy podbijaniu xunit.v3 sprawdź nuspec nowej wersji Avalonia.Headless.XUnit.

Stan na 2026-12-14 (.NET 11): nuspec `Avalonia.Headless.XUnit` 12.2.1 (najnowszy stabilny) nadal wymaga
`xunit.v3.extensibility.core` 3.2.2; analiza referencji assembly pokazuje dwa wywołania składowych usuniętych
w `xunit.v3.extensibility.core` 4.0.4 (`IXunitTestAssembly::get_Assembly`, `IXunitTestClass::get_Class`),
więc podbicie xunit.v3 w SUSModder.Tests do 4.0.x nadal kończyłoby się `MissingMethodException`.
