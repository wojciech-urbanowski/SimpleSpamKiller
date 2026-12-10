# SimpleSpamKiller – plan prac

Architektura i decyzje: [ARCHITEKTURA.md](ARCHITEKTURA.md). Każdy etap kończy się czymś, co działa i da się sprawdzić.

## Etap 0 – repozytorium i szkielet (gotowy 2026-12-08)

- Publiczne repozytorium `wojciech-urbanowski/SimpleSpamKiller`, licencja AGPL-3.0-or-later.
- `SimpleSpamKiller.slnx`, `Directory.Build.props` (wersja, `TreatWarningsAsErrors`), `global.json` (Microsoft Testing
  Platform), puste projekty z ARCHITEKTURA.md, xunit.v3, `.gitignore` z `local/`, `.gitattributes` (LF dla `.sh`).
- `README.md`, `CLAUDE.md`, `docs/` (ARCHITEKTURA, ROADMAP, HISTORIA), CI: build + testy.
- **Po stronie użytkownika:** konto Supabase na osobnym adresie e-mail, dwa projekty (prawdziwy i próbny) – potrzebne
  dopiero w etapie 3.

Gotowe, gdy: `dotnet build` i `dotnet test` przechodzą lokalnie i w CI.

## Etap 1 – silnik reguł i IMAP (gotowy 2026-12-08)

- Core: definicje reguł z katalogu startowego, silnik (tryby aktywna/próbna/wyłączona), model konfiguracji.
- Mail: skrzynka o2 (połączenie, `STATUS`, pobieranie nowych UID i okna wstecznego, `MOVE` do Spam, `mark-old-read`).
- CLI `check --config local/dev-config.json [--dry-run]` – konfiguracja tymczasowo z lokalnego pliku (poza repo).
- Testy jednostkowe reguł i silnika; testy na żywo na koncie testowym o2 (dane w `local/`) przez `APPEND` spreparowanych wiadomości.
- Rozpoznanie o2: IDLE, MOVE, SPECIAL-USE, format reklam o2 – wyniki z datą do HISTORIA.md.

Gotowe, gdy: jeden przebieg na koncie testowym przenosi do Spam dokładnie wiadomości pasujące do reguł.

## Etap 2 – agent ciągły i raport dzienny (gotowy 2026-12-08)

Pętle kont (odstęp, IDLE), SQLite, raport (budowa, harmonogram, wysyłka Gmail), `run`, `mail-preview`, dziennik, blokada
i SIGTERM; na koncie testowym: IDLE – 3 s, raport przez Gmail wysłany, przeładowanie konfiguracji w trakcie pracy,
trzygodzinny przebieg bez błędów poza dwoma zerwaniami IDLE przez o2 z udanym ponowieniem (HISTORIA.md).

- Pętle kont (odstęp per konto, IDLE z siatką bezpieczeństwa, ponowne łączenie z rosnącym odstępem).
- SQLite: stan kont (UIDVALIDITY, ostatni UID), dziennik akcji, wysłane raporty; przegląd wsteczny po zmianie reguł.
- Raport dzienny HTML pod telefon przez Gmail (MailKit), `mail-preview` (podgląd do pliku bez wysyłania), nadrabianie
  raportu po przerwie.
- `run`: dzienniki dzienne, jedna instancja (blokada pliku), czyste zatrzymanie na SIGTERM / `stop`.

Gotowe, gdy: `run` pracuje godzinami na komputerze na koncie testowym, a raport wychodzi o swojej porze.

**Skrót do rozważenia:** jeśli zależy Ci na szybkim pozbyciu się haseł z DLL na Pi, instalacja na Pi z lokalnym plikiem
konfiguracji (część etapu 5) może wejść zaraz po etapie 2, a chmura i panel – potem.

## Etap 3 – chmura (gotowy 2026-12-08 na projekcie próbnym)

Migracje, `cloud migrate|status|owner|agent-code|import`, `enroll`, `run` z konfiguracją z chmury, szyfrowanie haseł
kluczem agenta; sprawdzone na projekcie próbnym (HISTORIA.md). Projekt prawdziwy zakłada użytkownik przy wdrożeniu
(etap 5) – te same ustawienia, `cloud migrate` na nim tylko na prośbę.

- Migracje: schemat `spamkiller`, RLS, funkcje agenta (`enroll`, `agent_poll`, `catalog_put`) i właściciela, wyzwalacz
  wersji konfiguracji; testy SQL na próbnym projekcie.
- CLI właściciela: `cloud migrate | owner | import` (import kont i reguł z lokalnego pliku, hasła szyfrowane kluczem agenta).
- Agent: `enroll` (token + para kluczy), `agent_poll` co 15 min z krótkim stanem, katalog definicji, ostatnia dobra kopia
  konfiguracji, odszyfrowanie haseł w pamięci.

Gotowe, gdy: konfiguracja wgrana `cloud import` na próbny projekt dociera do agenta, a stan agenta wraca do bazy.

## Etap 4 – panel WWW (gotowy 2026-12-08 na projekcie próbnym)

Funkcje SQL strony (migracja `owner_web`), `web/` na GitHub Pages (Stan, Konta, Reguły, Ustawienia z sekcją Agent),
szyfrowanie haseł w przeglądarce, `cloud web-link`, podgląd `tools/web-preview.cs`. Sprawdzone na projekcie próbnym z
prawdziwym logowaniem (hasło + TOTP): konto i reguła dodane w panelu dotarły do agenta po ok. 1 min (HISTORIA.md).

- `web/` na GitHub Pages; logowanie (hasło + TOTP) przeniesione z Glebosaurusa; odnośnik z adresem projektu.
- Strony: Stan, Konta (hasła szyfrowane w przeglądarce), Reguły (formularze z katalogu definicji), Ustawienia, Agent.
- Testy strony (CSP, brak kodu inline i wstawiania HTML), podgląd lokalny na próbnym projekcie.

Gotowe, gdy: konto i regułę dodane w panelu agent stosuje najpóźniej po 15 min.

## Etap 5 – Raspberry Pi i przejście ze starego programu

Stan 2026-12-10: `install-linux.sh` (usługa, timer samoaktualizacji o 03:45, powrót do poprzedniej wersji),
`package-linux.ps1`, próba instalacji (lokalnie bez systemd, w CI pełna na arm64), workflow wydania, `cloud import
--rules-only`, instrukcja [INSTALACJA.md](INSTALACJA.md), wydanie v0.1.0 (2026-12-10) – gotowe. Wdrożone 2026-12-10:
prawdziwy projekt Supabase, agent `rasp3` na Pi, reguły starego programu jako próbne. Dalej: konta i nadawca w panelu,
kilka dni równolegle ze starym programem, reguły aktywne, wyłączenie starego programu i zmiana haseł.

- `package-linux.ps1`, `install-linux.sh`, jednostki systemd, samoaktualizacja (z Glebosaurusa); próba instalacji w CI.
- Wydanie v0.1.0 (tag – na prośbę użytkownika); instalację na Pi wykonuje użytkownik.
- Reguły starego programu jako instancje w trybie **próbnym** (lista wyciągnięta z jego DLL), kilka dni równolegle ze
  starym programem, porównanie raportów, przełączenie reguł na aktywne.
- Wyłączenie starego programu, usunięcie jego katalogu z Pi, **zmiana haseł wszystkich kont** (stare są jawnym tekstem w
  jego DLL) i wpisanie nowych w panelu.

Gotowe, gdy: na Pi działa tylko nowy agent, a stare hasła są nieważne.

## Później

- Reguły włączane i wyłączane per konto.
- Inni dostawcy: ogólny IMAP (host, port, folder) i profile WP, Onet, Interia, Gmail (hasło aplikacji).
- Wyjątki (biała lista nadawców), kopia zapasowa konfiguracji z chmury, ewentualnie historia wyciętych w panelu.
