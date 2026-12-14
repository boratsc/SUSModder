# Generator bazy SUSModder 3.1.5 (SUS-48)

Tworzy `susmodder.db` dokladnie tak, jak robi to kod Core z wydania v3.1.5 (schemat v18), do testu aktualizacji 3.x -> 4.x
(`SUSModder.E2E.Tests/Upgrade/Fixtures/susmodder-3.1.5.db`). Nie nalezy do zadnego .sln.

```bash
git worktree add /tmp/sus-v315 v3.1.5-release
cp SUSModder.Core/Secrets.cs /tmp/sus-v315/SUSModder.Core/Secrets.cs      # gitignorowany, dummy
cd SKRYPTY/Test/gen-3x-fixture
mkdir -p /tmp/fakehome && HOME=/tmp/fakehome dotnet run -c Release -p:Core315Csproj=/tmp/sus-v315/SUSModder.Core/SUSModder.Core.csproj
# wynik: ./SUSModder/susmodder.db (na Linuksie ApplicationData jest puste, wiec katalog wzgledny)
```

Uwaga: w 3.1.5 `ModRepository.AddMod/UpsertMod` nie wiaza parametru `@Id` (InvalidOperationException), dlatego generator zapisuje mody przez `ApplyRemoteCatalogAsync`.
