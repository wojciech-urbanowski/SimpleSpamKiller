# SimpleSpamKiller – kontekst dla pracy nad projektem

Agent .NET 11 na Raspberry Pi OS (usługa systemd) przenosi do folderu Spam wiadomości ze skrzynek o2 pasujące do reguł;
konfiguracja (konta, instancje reguł, ustawienia) w chmurze Supabase, edytowana na statycznej stronie WWW (GitHub Pages,
logowanie hasłem i TOTP); raport dzienny przez Gmail. Wzorzec całości: projekt Glebosaurus
(`D:\Wojtek\DEV\NET\Glebosaurus`) – strona, logowanie, funkcje SQL, instalacja na Pi przechodzą stamtąd.

Przeczytaj najpierw: [docs/ARCHITEKTURA.md](docs/ARCHITEKTURA.md) (projekt i decyzje użytkownika),
[docs/ROADMAP.md](docs/ROADMAP.md) (etapy), [docs/HISTORIA.md](docs/HISTORIA.md) (dziennik prób i decyzji z datami).

## Komendy

```powershell
dotnet build SimpleSpamKiller.slnx -c Release
dotnet test --solution SimpleSpamKiller.slnx -c Release        # xunit.v3 na Microsoft Testing Platform (global.json)
dotnet run --project src/SimpleSpamKiller.Agent -- --help
dotnet run --project src/SimpleSpamKiller.Agent -- check --config local/dev-config.json --dry-run   # jedno sprawdzenie, tylko odczyt
dotnet run --project src/SimpleSpamKiller.Agent -- run --config local/run-config.json --data local/run --minutes 5 --verbose   # praca ciągła
dotnet run --project src/SimpleSpamKiller.Agent -- mail-preview --sample --out local/preview/raport.html   # wygląd raportu, bez wysyłania
$env:SSK_IMAP_TESTS='1'; dotnet test --solution SimpleSpamKiller.slnx -c Release   # z próbami na żywo (local/test-account.json)
$env:SSK_CLOUD_TESTS='1'; dotnet test --solution SimpleSpamKiller.slnx -c Release  # SQL na PRÓBNYM Supabase (czyści go; local/cloud-admin.test.json)
dotnet run --project src/SimpleSpamKiller.Agent -- cloud status --admin local/cloud-admin.test.json   # cloud migrate|owner|agent-code|import: bez --confirm tylko plan
dotnet run --project src/SimpleSpamKiller.Agent -- cloud web-link --admin local/cloud-admin.test.json [--page http://127.0.0.1:8483/]   # odnośnik do panelu
dotnet run tools/web-preview.cs -- seed      # dane pokazowe na PRÓBNYM projekcie (czyści go), potem:
dotnet run tools/web-preview.cs -- serve     # panel z udawanym logowaniem na prawdziwych funkcjach SQL (.claude/launch.json: panel-podglad)
dotnet run tools/web-preview.cs -- reset     # czyści dane i właściciela pokazowego (prawdziwi właściciele zostają)
./deploy/package-linux.ps1 -Version 0.0.1 -Runtime linux-x64 -OutputDir <katalog>   # paczka do prób (wydania: linux-arm64)
bash deploy/test-install-linux.sh /c/…/stara /c/…/nowa   # próba install-linux.sh bez systemd (Git Bash: ścieżki /c/…, nie C:/)
```

Próby na żywo wkładają wiadomości do Odebranych konta testowego (IMAP APPEND), nic nie wysyłają i sprzątają po sobie;
reguła „oznacz stare jako przeczytane” oznacza przy tym stare nieprzeczytane wiadomości konta testowego. **Wyszukiwanie
IMAP w o2 nie dopasowuje fragmentu nagłówka** (np. części Message-ID) – szukaj pełną wartością albo po stronie klienta w
kopertach. `check` i `run` bez `--dry-run` naprawdę przenoszą wiadomości – na kontach innych niż testowe tylko na prośbę
użytkownika.

## Mapa

- `src/SimpleSpamKiller.Core` – logika bez wejścia/wyjścia: `Config` (model, `LocalConfigLoader`, `MailProviders`),
  `Rules` (`RuleCatalog` – definicje; identyfikatorów nie zmieniaj, `RuleSet`, `TextMatch`), `Mailbox` (interfejsy
  skrzynki), `Checking` (`AccountChecker` – jedno sprawdzenie konta), `Agent` (`AgentHost` – praca ciągła,
  `AccountWorker` – pętla konta z IDLE i ponowieniami, `AgentStatus`, `IAgentStore`), `Reports` (`ReportService` –
  harmonogram i wysyłka, `DailyReportBuilder` – HTML pod telefon, `ReportSamples`); `AppInfo`.
- `src/SimpleSpamKiller.Mail` – MailKit 5 (`ImapMailboxConnector`/`ImapMailboxSession` z IDLE, `GmailReportSender`).
- `src/SimpleSpamKiller.Data` – `SqliteAgentStore` (schemat w `user_version`; zmiana schematu = nowa wersja z migracją). `src/SimpleSpamKiller.Data` – SQLite agenta.
- `Core/Cloud` – protokół chmury (`CloudProtocol`), klucze agenta (`AgentKeys` – RSA-OAEP SHA-256), `CloudConfigMapper`
  (konfiguracja z chmury → model, odszyfrowanie haseł), `CloudConfigSource` (kopia z dysku, `agent_poll` co pollMinutes,
  stan agenta, katalog definicji – `Rules/RuleCatalogExport`).
- `src/SimpleSpamKiller.Cloud` – `SupabaseAgentApi` (Data API, sam HttpClient), `AgentCloudSettings` (plik agenta),
  `AgentFiles` (token, klucz – pliki 600), `FileCloudConfigCache`.
- `src/SimpleSpamKiller.Cloud.Admin` – narzędzia właściciela (Npgsql, `VerifyFull` z certyfikatem `supabase/prod-ca-2021.crt`):
  `MigrationRunner`, `CloudAdmin` (właściciel, kod rejestracji, stan, import).
- `supabase/migrations/` – schemat `spamkiller` i funkcje SQL. **Zastosowanej migracji nie zmieniaj** (suma kontrolna) –
  zmiana schematu to nowa migracja; każde UPDATE/DELETE z WHERE (pg_safeupdate w Data API, pilnuje test).
- `src/SimpleSpamKiller.Agent` – CLI `simplespamkiller`.
- `web/` – panel (GitHub Pages, `.github/workflows/pages.yml`): moduły ES bez budowania; `shell.js` (logowanie z TOTP,
  `REQUIRED_MIGRATION` – podbij przy nowej funkcji `owner_*`), `supabase.js`, `model.js` (zapis z wersją), `crypto.js`
  (szyfrowanie haseł kluczem agenta), strony `status|accounts|rules|settings.js`. Dane tylko jako tekst (bez
  `innerHTML`), CSP bez skryptów inline – pilnuje `WebPanelTests`. `tools/web-preview.cs` – podgląd na próbnym projekcie.
- `deploy/` – instalacja na Pi (wzorzec: Glebosaurus): `install-linux.sh` (usługa systemd, timer samoaktualizacji o 03:45,
  powrót po nieudanej aktualizacji; końce linii LF), `package-linux.ps1` (paczka zależna od frameworka + SHA256SUMS),
  `test-install-linux.sh` (próba w CI na arm64 z systemd). Wydanie: tag `v*` → `.github/workflows/release.yml`.
  Instrukcja dla użytkownika: `docs/INSTALACJA.md`.
- `tests/SimpleSpamKiller.Tests` – testy na atrapach (`Fakes.cs`: skrzynka, wiadomość, zegar), próby na żywo
  `ImapLiveTests`; pliki repozytorium przez `RepoFiles.Find`.
- `examples/` – wzory: `dev-config.json` (plik dla `check`), `test-account.json` (konto do prób na żywo).
- `local/` – **poza repozytorium** (`.gitignore`): plik administratora, dane konta testowego, robocze bazy i dzienniki.

## Konwencje

- Komunikaty, komentarze, dokumentacja i maile po polsku; identyfikatory w kodzie po angielsku.
- Licencja AGPL-3.0-or-later; kod obcy tylko na licencji zgodnej (MIT, Apache-2.0, BSD…).
- **NuGet: zawsze najnowsze stabilne wersje** (bez beta/preview/rc); wersję sprawdzać w API NuGet, nie z pamięci.
- `TreatWarningsAsErrors`; czas przez `TimeProvider`, poczta/chmura/baza przez interfejsy – silniki testują się na atrapach.
- Każda zmiana zachowania dostaje test; próby na żywo dopisuje się z datą do docs/HISTORIA.md, a ARCHITEKTURA.md opisuje
  stan obecny (bez dziennika).
- Wersja w jednym miejscu: `Directory.Build.props`; podbijana tylko na prośbę użytkownika (przy wydaniu).
- Maile projektowane pod wąski ekran telefonu (jak w Glebosaurusie i LibrusNotifier).

## Sekrety i czego nie robić bez zgody użytkownika

- **Repozytorium jest publiczne.** Nie wpisuj do niego adresów pilnowanych kont, haseł, tokenów, adresu projektu Supabase
  ani danych konta testowego.
- Konto testowe o2 (nie jest prywatne) – adres i hasło tylko w `local/test-account.json`, nigdy w repozytorium, commitach
  ani w wyniku poleceń; testy na żywo tylko na nim.
- Stary program (`D:\Wojtek\DEV\NET\OldSimpleSpamKiller`, same binaria) ma w DLL jawnym tekstem hasła wszystkich kont, także
  prywatnych kont rodziny – nigdy ich nie wypisuj, nie loguj i nie używaj. Nie zmieniaj niczego w jego katalogu.
- Nie wysyłaj maili (raport, testy SMTP) bez prośby – wygląd sprawdzaj podglądem do pliku.
- Prawdziwy projekt Supabase zmienia się tylko na prośbę (migracje i testy SQL – na projekcie próbnym). Sekrety
  właściciela: `local/cloud-admin.json` i `local/cloud-admin.test.json` (hasło bazy) – nigdy na Raspberry Pi ani w wyniku
  poleceń; na agencie tylko plik agenta (adres projektu, klucz publikowalny) i pliki tokenu i klucza z `enroll`.
  Adresów projektów Supabase nie wpisuj do repozytorium.
- Tag `v*` (wydanie, które zainstalowane usługi pobiorą same) i instalacja na Pi – tylko na prośbę; usługę na Pi
  instaluje użytkownik.
