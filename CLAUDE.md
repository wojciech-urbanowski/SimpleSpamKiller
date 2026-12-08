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
```

## Mapa

- `src/SimpleSpamKiller.Core` – logika bez wejścia/wyjścia (reguły, silnik, pętle kont, raport); `AppInfo` (wersja z
  `Directory.Build.props`, repozytorium).
- `src/SimpleSpamKiller.Mail` – MailKit (IMAP, SMTP Gmail). `src/SimpleSpamKiller.Data` – SQLite agenta.
- `src/SimpleSpamKiller.Cloud` – klient Supabase agenta. `src/SimpleSpamKiller.Cloud.Admin` – narzędzia właściciela (Npgsql).
- `src/SimpleSpamKiller.Agent` – CLI `simplespamkiller`.
- `tests/SimpleSpamKiller.Tests` – testy; pliki repozytorium przez `RepoFiles.Find`.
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
- Prawdziwy projekt Supabase zmienia się tylko na prośbę (migracje i testy SQL – na projekcie próbnym).
- Tag `v*` (wydanie, które zainstalowane usługi pobiorą same) i instalacja na Pi – tylko na prośbę; usługę na Pi
  instaluje użytkownik.
