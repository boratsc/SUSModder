---
name: code-review-check
description: Sprawdza wynik automatycznego code review PR-a (CodeRabbit w repo publicznych, Claude Code Action w prywatnych) przed merge do stage/beta/main i przed wydaniem lub deployem. Używaj przy każdym merge PR, przed deployem stage/prod, przy wydaniu wersji oraz gdy użytkownik pyta o CR, review, uwagi CodeRabbita albo claude-review.
---

# Sprawdzenie code review przed merge i wydaniem

Każdy PR do gałęzi integracyjnej (`stage` / `beta`) i do `main` dostaje automatyczne review. Zanim zmergujesz PR albo wdrożysz jego kod, odczytaj wynik i rozlicz uwagi. Merge z nierozliczoną poważną uwagą tylko za jawną zgodą użytkownika. Review jest doradcą, nie zastępuje zielonego CI.

## Który reviewer działa w tym repo

```bash
ls .coderabbit.yaml .github/workflows/claude-review.yml 2>/dev/null
gh pr view --json number,baseRefName,headRefName,headRefOid,url   # z gałęzi PR-a; albo: gh pr list --head <gałąź>
```

Deploy z gałęzi po merge (bez otwartego PR-a): PR-y, które wniosły wdrażany commit, znajdziesz przez `gh api repos/boratsc/<repo>/commits/<sha>/pulls --jq '.[] | "\(.number) \(.state) \(.title)"'` albo `gh pr list --state merged --base <gałąź> -L 20`.

**Werdykt musi dotyczyć aktualnego head PR-a** (`headRefOid`). Starszy wynik nie obejmuje późniejszych pushy: uruchom review ponownie przed merge.

| Plik w repo | Reviewer | Repo |
|---|---|---|
| `.github/workflows/claude-review.yml` | Claude Code Action (sekcja A) | prywatne: Clair-Bot, susmodder-backend, PhaketServer |
| `.coderabbit.yaml` | CodeRabbit (sekcja B) | publiczne: SUSModder, Phaket |

## A. Claude Code Action (`claude-review`)

Działa dla PR-ów do `stage` i `main` przy otwarciu, ponownym otwarciu i wyjściu z draftu. **Nie** przy kolejnych pushach. Pomija drafty i PR-y z forków. Job jedzie na self-hosted runnerze (CT151), zwykle od 30 s do kilku minut. Komentarze idą jako `github-actions[bot]`.

1. Status joba (`review` z workflow `claude-review`) i commit, który sprawdził (`headSha` = `headRefOid`?):
   ```bash
   gh pr checks <PR> --watch
   gh run list --workflow claude-review.yml --branch <gałąź> -L1 --json headSha,conclusion,databaseId
   ```
2. Werdykt: komentarz zbiorczy z "OK do wydania" albo "do poprawy":
   ```bash
   gh pr view <PR> --comments
   ```
3. Uwagi inline: zapytanie o otwarte wątki z sekcji "Rozliczenie uwag".
4. Ponowne review po pushu poprawek: `gh pr close <PR> && gh pr reopen <PR>` (nowe zdarzenie, nowy commit). `gh run rerun` powtarza run na **starym** commicie, używaj go tylko po awarii joba.

Awaria joba to brak review, nie werdykt:
- `401 Invalid bearer token`: zły lub wygasły sekret `CLAUDE_CODE_OAUTH_TOKEN`. Token ustawia użytkownik (`claude setup-token`, potem `gh secret set CLAUDE_CODE_OAUTH_TOKEN -R boratsc/<repo>`). Nie wpisuj tokenów sam.
- `Text file busy` / błąd checksumy: kolizja instalacji na wspólnym HOME runnera. Workflow musi mieć `env: HOME: ${{ runner.temp }}/home` przy kroku akcji.
- Limit planu Claude: odczekaj i zrób `gh run rerun <run-id>` (`gh run list --workflow claude-review.yml --branch <gałąź> -L1`).

## B. CodeRabbit

Działa dla PR-ów do domyślnej gałęzi (`main`) i do gałęzi z `reviews.auto_review.base_branches` w `.coderabbit.yaml` (`beta`, `stage`), także przyrostowo przy każdym pushu. Pisze po polsku jako `coderabbitai[bot]`.

1. Status: `gh pr checks <PR>`, check `CodeRabbit` (pending = review trwa). Zielony check **nie** dowodzi wykonania review: przy limicie ("Review rate limited") albo wstrzymaniu ("Reviews paused", np. po kilku przejrzanych commitach) check bywa zielony bez review. Sprawdź to w komentarzu podsumowania (`gh pr view <PR> --comments`) i wtedy uruchom `@coderabbitai review` (po limicie: po jego zwolnieniu).
2. Uwagi przychodzą jako review z "Actionable comments posted: N" i `commit_id`. Najnowsze jest na końcu; jego commit porównaj z `headRefOid`. Brak review przy wykonanym przeglądzie aktualnego commita (podsumowanie bez limitu/pauzy) = brak uwag:
   ```bash
   gh api --paginate repos/boratsc/<repo>/pulls/<PR>/reviews --jq '.[] | select(.user.login=="coderabbitai[bot]") | "=== \(.commit_id) \(.submitted_at)\n\(.body)"'
   ```
3. Uwagi inline: zapytanie o otwarte wątki niżej. Sekcja "Nitpick comments" nie blokuje merge.
4. Komendy w komentarzu PR: `@coderabbitai review` (przyrostowo), `@coderabbitai full review` (od nowa), `@coderabbitai resolve` (po rozliczeniu wszystkich uwag).

## Rozliczenie uwag (oba reviewery)

Otwarte wątki review:

```bash
gh api graphql --paginate -F o=boratsc -F r=<repo> -F n=<PR> -f query='query($o:String!,$r:String!,$n:Int!,$endCursor:String){repository(owner:$o,name:$r){pullRequest(number:$n){reviewThreads(first:100,after:$endCursor){pageInfo{hasNextPage endCursor} nodes{isResolved path line comments(first:50){nodes{author{login} url body}}}}}}}' \
  --jq '.data.repository.pullRequest.reviewThreads.nodes[] | select(.isResolved|not) | "=== \(.path):\(.line) \(.comments.nodes[0].url)\n" + ([.comments.nodes[] | "--- \(.author.login)\n\(.body)"] | join("\n")) + "\n"'
```

Wypisuje cały wątek z odpowiedziami, w pełnej treści (CodeRabbit dokleja sekcję "Prompt for AI Agents" z gotową instrukcją poprawki). `--paginate` dociąga wszystkie strony wątków.

- Każdą uwagę popraw albo odpowiedz w wątku, dlaczego nie (fałszywy alarm, poza zakresem: wtedy issue).
- Werdykt "do poprawy" albo actionable > 0 bez rozliczenia: **nie merguj**, pokaż użytkownikowi listę.
- PR wydania (`stage`/`beta` → `main`) ma duży diff i review bywa płytsze. Sprawdź też, czy uwagi z cząstkowych PR-ów, które weszły w to wydanie, zostały rozliczone.
- Raport dla użytkownika: reviewer, werdykt, liczba uwag, co poprawione, co zostaje i dlaczego.
