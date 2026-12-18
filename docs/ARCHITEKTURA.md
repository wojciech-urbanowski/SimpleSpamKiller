# SimpleSpamKiller – architektura

Cel: bezobsługowy agent .NET 11 na Raspberry Pi OS (usługa systemd, ten sam wzorzec co Glebosaurus), który pilnuje skrzynek
pocztowych (na razie o2.pl) i przenosi do folderu Spam wiadomości pasujące do reguł. Konfigurację (konta, reguły,
ustawienia) zmienia się na statycznej stronie WWW dostępnej z internetu, z logowaniem; strona i agent rozmawiają z bazą w
chmurze (Supabase, darmowy plan). Na koniec dnia agent wysyła raport mailem z konta Gmail (jak LibrusNotifier).
Plan prac: [ROADMAP.md](ROADMAP.md).

## Komponenty

```
 Skrzynki o2 (IMAP, poczta.o2.pl:993, TLS)
        ▲  IMAP: IDLE albo sprawdzanie co N min (per konto); MOVE do Spam, flaga \Seen
 ┌──────┴──────────────────────────────┐
 │ Raspberry Pi – agent .NET 11          │ usługa systemd; SQLite: stan kont, dziennik akcji;
 │ silnik reguł, raport dzienny          │ klucz prywatny agenta, ostatnia dobra kopia konfiguracji
 └──────┬───────────────────┬──────────┘
        │                   └── SMTP Gmail (osobne konto nadawcy, hasło aplikacji) – raport
        │ HTTPS co 15 min: agent_poll(token, znana wersja, krótki stan)
        │   → „bez zmian” (kilkadziesiąt bajtów) albo nowa konfiguracja
 ┌──────┴──────────────────────────────────────────┐
 │ SUPABASE – nowy projekt (osobne konto, plan Free) │ schemat spamkiller, RLS bez zasad, tylko funkcje SQL;
 │ konta, instancje reguł, ustawienia, stan agenta   │ hasła wyłącznie jako szyfrogram dla klucza agenta
 └──────┬──────────────────────────────────────────┘
        │ HTTPS, Supabase Auth: hasło + TOTP, funkcje owner_*
 Panel WWW – statyczna strona na GitHub Pages (komputer, telefon; z internetu)
```

## Decyzje (użytkownik, 2026-12-08)

1. **Chmura: nowy projekt Supabase na osobnym koncie Supabase** (inny adres e-mail), żeby zostać na darmowym planie –
   konto Glebosaurusa ma już oba darmowe projekty. Na nowym koncie: projekt prawdziwy i próbny (testy SQL, podgląd panelu).
2. **Hasła skrzynek szyfrowane kluczem agenta** (niżej, „Hasła”) – chmura przechowuje tylko szyfrogram.
3. **Akcja reguły spamowej: przeniesienie do folderu Spam** (jak stary program; odwracalne).
4. **Repozytorium publiczne** (`wojciech-urbanowski/SimpleSpamKiller`): GitHub Pages za darmo, samoaktualizacja na Pi z
   wydań bez tokenu. W repozytorium nie ma adresów kont, haseł ani adresu projektu Supabase.
5. **„Oznacz stare nieprzeczytane jako przeczytane” to typ reguły** (stary program: nieprzeczytane starsze niż 7 dni).
6. **Sprawdzanie skrzynek konfigurowane per konto:** odstęp w minutach i opcjonalnie IMAP IDLE.
7. **Agent odsyła do chmury krótki stan** (przy sprawdzaniu konfiguracji): wersja, ostatni kontakt, stan każdego konta,
   liczniki dnia – bez nadawców i tematów wiadomości.
8. **Problemy tylko w raporcie dziennym** – bez natychmiastowych maili.
9. **Panel zapisuje każdą zmianę od razu** (przycisk przy koncie, regule, ustawieniach – bez szkicu i „Opublikuj”); każdy
   zapis to nowa wersja konfiguracji z kontrolą współbieżności.
10. **Nowa reguła dodana w panelu startuje jako próbna** – raport pokazuje, co by wycięła; aktywną robi się ją jednym
    kliknięciem.
11. **Panel publikowany na GitHub Pages po każdym pushu do main zmieniającym `web/`** (i ręcznie).

Założenia (do zmiany na prośbę): licencja AGPL-3.0-or-later (część kodu przejdzie z Glebosaurusa – strona, logowanie,
skrypty instalacji); agent stoi na tym samym Pi co nadawca Glebosaurusa (rasp3, runtime .NET 11 w `/opt/dotnet`).

## Reguły

**Definicja reguły** jest w kodzie (C#, `Core/Rules/RuleCatalog.cs`): stały identyfikator (np. `subject-ends-with`),
nazwa i opis po polsku, lista parametrów (rodzaje: tekst, lista tekstów, adres, lista adresów, lista domen, liczba dni),
akcja (przenieś do Spam albo oznacz jako przeczytane) i funkcja dopasowania. Treść wiadomości pobiera dopiero reguła,
która jej potrzebuje, i tylko gdy przeszedł jej warunek na nadawcę. Nowa definicja = nowa wersja programu.

**Instancja reguły** powstaje w panelu: definicja + wartości parametrów, nazwa/notatka i tryb:

- **aktywna** – akcja jest wykonywana;
- **próbna** – dopasowanie trafia tylko do dziennika i raportu („byłoby wycięte”) – do sprawdzania nowych reguł;
- **wyłączona**.

Kolejność sprawdzania: najpierw reguły aktywne (pierwsza pasująca przenosi wiadomość), potem próbne – reguła próbna nigdy
nie zasłania aktywnej. Instancja z błędnymi parametrami albo nieznaną definicją jest pomijana i zgłaszana, pozostałe
działają. Instancje są na razie globalne (wszystkie konta). Reguły per konto to później osobna tabela wyjątków – zmiana addytywna,
bez przebudowy obecnego modelu.

**Katalog definicji publikuje agent** (`catalog_put` przy starcie, gdy zmienił się skrót katalogu), a panel buduje z niego
formularze. Jedno źródło prawdy (kod C#), panel nie oferuje definicji, której agent nie zna, a baza sprawdza parametry
instancji względem katalogu.

Dopasowanie: bez rozróżniania wielkości liter, na nagłówkach zdekodowanych z RFC 2047 (MimeKit), po normalizacji Unicode
NFC. Spacje na brzegach parametru się liczą (przykład: `" /o2"`), więc panel pokazuje je wyraźnie.

### Katalog startowy

| Identyfikator | Reguła | Parametry | Skąd |
|---|---|---|---|
| `sender-address-in` | adres nadawcy jest jednym z [adresy] | lista adresów | stara czarna lista (pełne adresy) |
| `sender-domain-in` | adres nadawcy jest w domenie [domeny] lub jej poddomenie | lista domen | stara czarna lista (wpisy `@domena`) |
| `sender-contains` | nadawca w postaci „Nazwa <adres>” zawiera [tekst] | tekst | – |
| `sender-name-ends-with` | adres nadawcy [adres], a nazwa nadawcy kończy się na [tekst] | adres, tekst | stara reguła „o2 spam” (`o2@o2.pl` + `" /o2"`) |
| `subject-ends-with` | temat kończy się na [tekst] | tekst | przykład z założeń |
| `subject-contains` | temat zawiera [tekst] | tekst | – |
| `sender-and-body-contains-any` | nadawca zawiera [tekst], a treść zawiera którykolwiek z [lista] | tekst, lista | stara reguła z treścią (OLX + skracacze linków) |
| `mark-old-read` | oznacz jako przeczytane nieprzeczytane starsze niż [N] dni | liczba | stare „Mark old as read” (7 dni) |

Czarna lista to listy w jednej instancji (decyzja z 2026-12-08), a nie osobna instancja na każdy adres – stara lista
miała ponad 20 wpisów. Wpisy domen wolno podać jak w starym programie (`@domena.pl>`) – są normalizowane.

Uwagi ze starego programu (odtworzone z DLL, kodu źródłowego nie było):

- reguła „o2 spam” sprawdzała `" /o2"` w nagłówku **From** (nazwa nadawcy), nie w temacie – i słusznie: reklamy o2 mają
  postać `"Marka /o2" <o2@o2.pl>` ze zwykłym tematem (sprawdzone 2026-12-08, HISTORIA.md);
- czarna lista porównywała **cały** nagłówek From z wpisem (`HashSet.Contains` – równość, nie „zawiera”), więc wpisy w
  rodzaju `@domena.pl>` najpewniej nigdy nie trafiały; nowe definicje porównują adres i domenę wprost;
- porównania były wrażliwe na wielkość liter; nowe nie są.

## Agent

- **Konto = osobna pętla** (`AccountWorker`, zadanie): stałe połączenie IMAP między sprawdzeniami. Sprawdzenie zaczyna
  się od ponownego `SELECT` Odebranych (świeże `UIDNEXT`; przy otwartym folderze serwer go nie odświeża); gdy `UIDNEXT`
  się nie zmienił – koniec, inaczej `UID SEARCH` nowszych niż ostatni sprawdzony i pobranie tylko ich.
  - Tryb **odstępu** (domyślnie co 2 min): sprawdzenie, potem czekanie.
  - Tryb **IDLE**: po sprawdzeniu czekanie na nową pocztę przez `ImapIdleSession` z MailKit 5 (sam odnawia IDLE co 9 min,
    bez IDLE przechodzi na NOOP); kończy je tylko nowa wiadomość (nie zmiana flag), a odstęp konta zostaje siatką
    bezpieczeństwa – pełne sprawdzenie najpóźniej po nim. Na o2 reakcja w ok. 3 s (HISTORIA.md).
  - **Błędy:** połączenie zamykane, ponowienie po 1, 2, 5, 10, 15, potem co 30 min; odrzucone logowanie – co 60 min (żeby
    serwer nie zablokował konta). Sukces zeruje licznik. Błąd w trakcie IDLE → nowe połączenie przy następnym sprawdzeniu.
  - **Krótkie przerwy:** zerwanie połączenia naprawione w ciągu 15 min (`BriefOutage`, od pierwszej nieudanej próby) zostaje
    tylko w dzienniku programu – bez wpisu w SQLite, więc nie ma go w raporcie ani w liczniku błędów w panelu. Dłuższa
    przerwa jest zapisywana ze wszystkimi próbami; odrzucone logowanie i błędy inne niż zerwanie
    (`IMailboxConnector.IsConnectionLoss`) – od razu.
  - **Zerwanie przy pobieraniu treści** przerywa całe sprawdzenie: ostatni UID się nie przesuwa, nic nie jest przenoszone
    ani zapisywane, a ponowienie ocenia te same wiadomości od nowa. Wiadomość, przy której połączenie zerwało się 3 razy
    (`MaxLossesPerMessage`), jest pomijana z wpisem błędu – inaczej zatrzymałaby konto na stałe. Inny błąd jednej
    wiadomości nie zatrzymuje pozostałych.
- **Stan konta** w SQLite: `UIDVALIDITY`, ostatni sprawdzony UID i skrót reguł (`RuleSet.Fingerprint`). Zmiana
  `UIDVALIDITY` → przegląd okna wstecznego.
- **Przegląd wsteczny:** przy pierwszym sprawdzeniu konta i po każdej zmianie reguł (inny skrót: definicja, tryb, parametry)
  – raz wiadomości z ostatnich N dni (ustawienie, domyślnie 7). Dzięki temu nowa reguła działa też na spam, który już leży.
- **Pobieranie oszczędne:** najpierw koperta i potrzebne nagłówki; treść (tylko części tekstowe, z limitem rozmiaru) –
  dopiero gdy reguła treściowa przeszła wstępny warunek (np. nadawca OLX).
- **Akcja:** `UID MOVE` do Spam (folder wskazany w koncie, inaczej z atrybutem `\Junk` z SPECIAL-USE albo XLIST, inaczej
  z profilu dostawcy – w o2 „Spam”); o2 ma MOVE i UIDPLUS (HISTORIA.md, 2026-12-08). `mark-old-read` to wyszukanie po stronie serwera
  (`UNSEEN BEFORE data`) i `STORE +FLAGS \Seen` – raz na godzinę i przy przeglądzie wstecznym.
- **Dostawcy:** profil `o2` (host, port, folder Spam). Później ogólny IMAP (host, port, folder) i profile innych dostawców.
- **Konfiguracja** przez `IConfigSource`: na razie lokalny plik sprawdzany co 30 s (`LocalFileConfigSource`; po zmianie
  pętle kont startują od nowa, błędny plik – zostaje poprzednia konfiguracja); w etapie 3 chmura co 15 min (odstęp
  ustawiany w panelu), ostatnia dobra kopia na dysku – agent startuje i pracuje bez sieci.
- **Raport dzienny** o ustalonej porze (domyślnie 23:55, Europe/Warsaw), HTML pod telefon: dla każdego konta wycięte
  wiadomości (godzina, nadawca, temat, reguła), liczba oznaczonych jako przeczytane, dopasowania reguł próbnych,
  problemy (logowanie, połączenie, brak IDLE, brak hasła dla klucza agenta); stan agenta (wersja, czas pracy, wersja
  konfiguracji, ostatni kontakt z chmurą, odkąd chmura nie odpowiada). Wysyłany zawsze – brak raportu sam mówi, że agent
  nie działa. Raport, który nie wyszedł o swojej porze (agent wyłączony), wychodzi po starcie; każdy dzień najwyżej raz
  (klucz dnia w SQLite). Raport obejmuje okres od końca poprzedniego raportu do chwili wysyłki – bez luk i powtórzeń;
  nieudana wysyłka – ponowienie po 15 min, a odrzucone logowanie do Gmaila – po 2 h albo od razu po zmianie konta lub
  hasła w konfiguracji. Pierwszy raport w historii agenta jest tylko za porę po jego starcie (bez „zaległego” za dzień
  sprzed instalacji). Błędy jednego konta są grupowane (treść, liczba, od–do), listy do 50 pozycji. Konto, które nie
  działa w chwili wysyłki, jest problemem także przy przerwie krótszej niż 15 min (jeszcze nie wiadomo, ile potrwa).
  Wygląd bez wysyłania: `mail-preview --sample` albo z dziennika agenta.
- **Lokalnie** (`/opt/simplespamkiller/data`, właściciel – użytkownik systemowy usługi, prawa 700): plik agenta (adres
  projektu, klucz publikowalny), token agenta i klucz prywatny (pliki 600), kopia konfiguracji (hasła w niej nadal jako
  szyfrogram), `simplespamkiller.db` (SQLite w trybie WAL: stan kont, dziennik akcji z retencją 90 dni, wysłane raporty),
  dzienniki dzienne `logs/simplespamkiller-RRRRMMDD.log` (30 dni; to samo na konsoli, czyli w journalctl).
- **Jedna instancja** na katalog danych: plik blokady `simplespamkiller.run.lock` otwarty bez współdzielenia (drugi `run` –
  kod wyjścia 4). **Zatrzymanie:** SIGTERM (`systemctl stop`) albo Ctrl+C – pętle kont kończą bieżące polecenie i zamykają
  połączenia.
- Czas przez `TimeProvider`, poczta, chmura i baza przez interfejsy – silnik testuje się na atrapach.

## Chmura (Supabase)

Tabele w prywatnym schemacie `spamkiller`, RLS włączone bez zasad; agent i strona wołają wyłącznie funkcje
`security definer` z `public` (jak w Glebosaurusie: `execute` odebrane `PUBLIC`, nadane tylko właściwej roli).

Schemat: `supabase/migrations/` (zastosowanej migracji nie wolno zmieniać – suma kontrolna; zmiana = nowa migracja),
wbudowany w `SimpleSpamKiller.Cloud.Admin`.

- `settings` (jeden wiersz): `config_version`, odstęp sprawdzania konfiguracji (`poll_minutes`, domyślnie 15), pora raportu,
  strefa, odbiorcy raportu, okno przeglądu wstecznego, adres Gmail nadawcy i szyfrogram jego hasła aplikacji.
- `accounts`: adres (unikalny bez względu na wielkość liter), login, dostawca, włączone, odstęp (min), IDLE, folder spamu
  (opcjonalnie), szyfrogram hasła i odcisk klucza, dla którego go zaszyfrowano.
- `rule_definitions` + `catalog` (skrót): katalog od agenta. `rule_instances`: identyfikator, definicja, parametry
  (`jsonb`), tryb, nazwa, notatka, kolejność.
- `agents`: nazwa, skrót tokenu, klucz publiczny (SPKI) i jego odcisk, ostatni kontakt, wersja programu, znana wersja
  konfiguracji, stan (`jsonb`), odwołany. **Jeden aktywny agent** – rejestracja odwołuje poprzednich.
  `enrollment_codes`: skrót jednorazowego kodu z nazwą agenta i ważnością. `owners`: konta Auth właściciela.
- Wyzwalacze: zmiana kont, reguł albo ustawień podbija `config_version` – najwyżej o 1 na transakcję (import albo zapis z
  panelu to jedna zmiana).

Funkcje agenta (rola `anon`, token w parametrze, w bazie tylko skrót tokenu; błąd tokenu = SQLSTATE 28000 → HTTP 403):

- `agent_enroll(kod, klucz publiczny)` → token, nazwa, odcisk klucza zapisanego w chmurze;
- `agent_poll(token, znana wersja, skrót katalogu, wersja programu, stan)` → `{version, pollMinutes, catalogNeeded}` i pełna
  konfiguracja (`config`) **tylko gdy wersja się zmieniła**; u agenta zapisuje stan i wersję, którą agent po tej odpowiedzi
  zna. Po nowej konfiguracji agent zgłasza się ponownie po 2 min (stan kont po restarcie pętli), potem co `pollMinutes`;
- `agent_catalog_put(token, skrót, definicje, wersja programu)`.

Stan agenta (decyzja 7): wersja, komputer, start, odcisk klucza i dla każdego konta tryb, ostatnie sprawdzenie i sukces,
błąd, liczniki dnia (przeniesione, próbne, oznaczone, błędy); problemy konfiguracji (hasło nadawcy dla innego klucza,
pominięte reguły) i ostatni raport (dzień, wysyłka, powód, dla którego nie wyszedł) – bez nadawców i tematów.

**Dlaczego to „ekstra lekkie”:** jedno wywołanie HTTPS co 15 min (96 dziennie), zapytanie ok. 300 B, odpowiedź bez zmian
ok. 50 B, w bazie odczyt jednego wiersza po indeksie i aktualizacja wiersza agenta. Stan jedzie tym samym wywołaniem – bez
osobnych zapytań. Przy okazji wywołania utrzymują darmowy projekt w ruchu (Supabase usypia go po 7 dniach bez aktywności).
Koszt: zmiana z panelu dociera do agenta najpóźniej po 15 min (panel podaje przybliżoną godzinę).

Funkcje strony (rola `authenticated`, każda zaczyna od `require_owner()`: konto w `owners` i token `aal2`, czyli
zalogowanie z TOTP; migracja `owner_web`):

- `owner_info` – przy wejściu na stronę: e-mail, czas bazy, zastosowane migracje (strona sprawdza, czy ma swoją);
- `owner_config` – cała konfiguracja bez sekretów (hasło tylko jako „ustawione, dla klucza …, kiedy”), katalog definicji,
  aktywny agent z kluczem publicznym (do szyfrowania haseł) i stanem, niewykorzystany kod rejestracji;
- zapis (decyzja 9) – `owner_account_save | owner_account_delete | owner_rule_save | owner_rule_mode | owner_rule_delete |
  owner_settings_save`, każdy z wersją konfiguracji, którą widziała strona: inna wersja w bazie to konflikt (SQLSTATE
  PT409, HTTP 409 – druga karta albo import zmieniły konfigurację; 40001 odpada, bo Data API ponawia po nim transakcję w
  kółko). Baza sprawdza dane jak program: parametry reguł względem katalogu definicji (adresy i domeny normalizowane,
  teksty bez zmian), szyfrogram hasła tylko z odciskiem aktywnego agenta;
- `owner_agent_code` (jednorazowy kod rejestracji, widoczny tylko w odpowiedzi) i `owner_agent_revoke`.

Administracja z komputera właściciela (Npgsql przez pooler sesji, `VerifyFull` z wbudowanym certyfikatem głównym Supabase,
hasło bazy tylko w `local/cloud-admin*.json`): `simplespamkiller cloud migrate | status | owner | agent-code | import`;
zmieniające chmurę bez `--confirm` pokazują tylko plan. `import` zastępuje konfigurację w chmurze zawartością lokalnego
pliku (konta po adresie, reguły po identyfikatorze; czego nie ma w pliku – usuwa), a hasła szyfruje kluczem publicznym
aktywnego agenta – przydaje się przed powstaniem panelu. `import --rules-only` przenosi same reguły (np. starego programu):
nowe dochodzą jako próbne, istniejące o tym samym identyfikatorze dostają nazwę i parametry z pliku, ale tryb zostaje;
konta i ustawienia – bez zmian.

Na agencie plik agenta (`examples/agent.json`: adres projektu i klucz publikowalny) i obok niego token, klucz prywatny i
kopia ostatniej konfiguracji (`simplespamkiller-cloud-config.json`, hasła nadal jako szyfrogram) – pliki 600. `run` z
plikiem agenta bierze konfigurację z chmury (`CloudConfigSource`), z lokalnym plikiem kont i reguł – z pliku.

## Hasła (szyfrowanie kluczem agenta)

- `enroll` na Pi tworzy parę kluczy RSA-3072 (zapis klucza przed rejestracją); klucz prywatny zostaje obok pliku agenta
  (PEM PKCS#8, plik 600), publiczny (SPKI) idzie do chmury.
- Panel szyfruje hasło w przeglądarce (WebCrypto, RSA-OAEP z SHA-256) i zapisuje szyfrogram z odciskiem klucza. Hasła nie
  da się z panelu odczytać – tylko ustawić na nowo.
- Agent odszyfrowuje hasło w pamięci przy łączeniu się ze skrzynką. To samo dotyczy hasła aplikacji Gmail do raportu
  (najlepiej osobnego, tylko dla SimpleSpamKillera – da się je odwołać niezależnie od innych programów).
- Chmura zna adresy kont, reguły i stan, ale nie hasła. Wyciek bazy albo hasła do Supabase nie otwiera skrzynek.
- Nowy Pi (nowy klucz) → panel oznacza hasła zaszyfrowane dla innego klucza jako „do wpisania”, a agent zgłasza w stanie
  „brak hasła dla mojego klucza”. Ponowna rejestracja tego samego Pi **zachowuje** istniejący klucz (hasła dalej działają);
  nowy – tylko jawnie, `enroll --new-key`.

## Panel WWW

- Statyczna strona w `web/` (moduły ES bez budowania i bez npm), GitHub Pages z tego repozytorium
  (`.github/workflows/pages.yml`, decyzja 11). Logowanie Supabase Auth (hasło → TOTP → token `aal2`; TOTP dodaje strona
  przy pierwszym logowaniu), `fetch` bez supabase-js. `supabase.js`, `shell.js`, `ui.js`, `format.js`, `qr.js` i arkusz
  pochodzą z Glebosaurusa.
- Adres projektu Supabase nie jest w kodzie: strona dostaje go z odnośnika `…#url=…&key=…` (`simplespamkiller cloud web-link
  --admin PLIK`) i zapamiętuje w przeglądarce. Odnośnik do innego projektu – tylko po potwierdzeniu.
- Strona leży pod tym samym źródłem co strona Glebosaurusa (`wojciech-urbanowski.github.io`), więc dzieli z nią
  `localStorage` – klucze z przedrostkiem `simplespamkiller.`, osobna sesja.
- CSP w `<meta>`, bez skryptów inline, dane wstawiane wyłącznie jako tekst, wyjście z cudzej ramki, układ pod telefon,
  motyw jasny i ciemny.
- Zakładki: **Stan** (czy agent zna najnowszą wersję i kiedy dostanie zmiany; agent: kontakt, wersja, problemy, ostatni
  raport; konta: ostatnie sprawdzenie, błąd z podpowiedzią o IMAP w o2, liczniki dnia; odświeżanie co minutę), **Konta**
  (adres, login – domyślnie część przed @, odstęp, IDLE, hasło, folder spamu), **Reguły** (formularz z katalogu
  definicji, spacje na brzegach tekstów pokazane jako ␣, przełącznik trybu, nowa – próbna), **Ustawienia** (raport,
  nadawca Gmail, sprawdzanie konfiguracji i przegląd wsteczny, agent: kod rejestracji i odwołanie).
- Hasła (skrzynek i Gmaila) szyfruje `crypto.js` w przeglądarce (WebCrypto RSA-OAEP SHA-256) kluczem publicznym agenta z
  `owner_config`, po sprawdzeniu, że odcisk policzony w przeglądarce zgadza się z odciskiem z bazy.
- Podgląd: `dotnet run tools/web-preview.cs -- seed | serve | passwords | static` – dane pokazowe na próbnym projekcie,
  strona z udawanym logowaniem na prawdziwych funkcjach SQL, sprawdzenie odszyfrowania haseł wpisanych na stronie,
  same pliki do prawdziwego logowania.

## Struktura repozytorium

```
src/SimpleSpamKiller.Core         konfiguracja, katalog definicji i silnik reguł, pętle kont (logika), raport (HTML),
                                  stan; interfejsy IMailbox, ICloudApi, IReportSender, IAgentStore + TimeProvider
src/SimpleSpamKiller.Mail         MailKit: skrzynki IMAP (odstęp, IDLE, MOVE), profile dostawców, wysyłka Gmail (SMTP)
src/SimpleSpamKiller.Data         SQLite: stan kont, dziennik akcji, wysłane raporty
src/SimpleSpamKiller.Cloud        klient Supabase (HttpClient, RPC), klucze i odszyfrowanie, token, kopia konfiguracji
src/SimpleSpamKiller.Cloud.Admin  migracje, właściciel, import (Npgsql), odnośnik do panelu
src/SimpleSpamKiller.Agent        CLI: run, check [--dry-run], enroll, stop, mail-preview, cloud …
web/                              panel (GitHub Pages)
tools/web-preview.cs              podgląd panelu na próbnym projekcie (dotnet run plik.cs)
supabase/migrations/              schemat i funkcje SQL
deploy/                           package-linux.ps1, install-linux.sh (z jednostkami systemd), test-install-linux.sh
tests/                            Core na atrapach; integracyjne IMAP i SQL – na żądanie
examples/                         wzory: plik agenta, plik administratora, plik konta testowego
local/                            poza repozytorium: pliki administratora, dane konta testowego, robocze bazy
```

Konwencje jak w Glebosaurusie: komunikaty, dokumentacja i maile po polsku, identyfikatory po angielsku;
`TreatWarningsAsErrors`; xunit.v3 na Microsoft Testing Platform; NuGet – najnowsze stabilne wersje; wersja w jednym
miejscu (`Directory.Build.props`); każda zmiana zachowania z testem.

## Testy

- **Core:** definicje reguł na wiadomościach zbudowanych w MimeKit (polskie znaki, RFC 2047, spacje na brzegach), silnik i
  pętle kont na atrapie skrzynki z ręcznie sterowanym czasem, raport, mapowanie konfiguracji.
- **IMAP na żywo** (na żądanie: zmienna `SSK_IMAP_TESTS=1` i plik `local/test-account.json` z danymi konta testowego o2 – nigdy w repozytorium):
  testy **wkładają** spreparowane wiadomości do Odebranych poleceniem IMAP `APPEND` – bez wysyłania maili – uruchamiają
  silnik, sprawdzają przeniesienie do Spam i sprzątają. Przy okazji rozpoznanie o2: IDLE, MOVE, SPECIAL-USE.
- **SQL** na próbnym projekcie Supabase (na żądanie), jak w Glebosaurusie: funkcje agenta przez prawdziwe Data API, funkcje
  strony jako rola `authenticated` z żądaniami tokenu (konto testowe w `auth.users` zakładane i usuwane przez test);
  **strona**: CSP, brak kodu inline i wstawiania HTML, każda funkcja wołana przez stronę w migracjach z uprawnieniem,
  zgodność szyfrowania `web/crypto.js` z programem (Node – w CI); **instalacja Linux** w CI na `ubuntu-24.04-arm`.

## Raspberry Pi

Jak Glebosaurus (jego zasada 7; decyzje użytkownika z 2026-12-10: ten sam Pi co Glebosaurus, samoaktualizacja jak tam),
instrukcja: [INSTALACJA.md](INSTALACJA.md).

- `deploy/install-linux.sh` (sudo) instaluje, aktualizuje i odinstalowuje; układ `/opt/simplespamkiller/{app,app.old,data,
  updates}`, `install.conf` (ustawienia instalacji) i kopia skryptu; użytkownik systemowy `simplespamkiller` (bez logowania);
  `data/` należy do niego (700): `agent.json` (adres projektu i klucz publikowalny), token i klucz prywatny (600), kopia
  konfiguracji, SQLite, dzienniki. Polecenie `sudo simplespamkiller …` działa jako użytkownik usługi w `data/`.
- `simplespamkiller.service`: `run --config data/agent.json --data data`, `Restart=on-failure`, `NoNewPrivileges`,
  `ProtectSystem=full`, `ProtectHome`, `PrivateTmp`; bez `agent.json` nie startuje; SIGTERM = czyste zatrzymanie po bieżącym
  poleceniu IMAP (`TimeoutStopSec=90`).
- `simplespamkiller-update.timer`: przy starcie (po 7 min) i codziennie o 03:45 – kwadrans po Glebosaurusie na tym samym
  Pi; najnowsze wydanie z GitHuba instaluje skrypt z tego wydania, sprawdzony z `SHA256SUMS`; nowa wersja musi działać 45 s
  bez restartu, inaczej wraca poprzednia, a nieudana wersja czeka dobę.
- Paczka zależna od frameworka: `deploy/package-linux.ps1` → `SimpleSpamKiller-<wersja>-linux-arm64.tar.gz`, wystarczy
  `Microsoft.NETCore.App` 11 (ASP.NET Core Runtime Glebosaurusa go zawiera). Wydanie: tag `v<wersja>` →
  `.github/workflows/release.yml` (testy, paczka, próba instalacji na arm64, wydanie na GitHubie). CI przy każdym pushu
  sprawdza skrypt (`shellcheck`) i pełną instalację z systemd na `ubuntu-24.04-arm` (`deploy/test-install-linux.sh`:
  samoaktualizacja z udawanego wydania, zepsute wydanie, powrót, odinstalowanie).
- Jedna instancja przez blokadę pliku. Prawdziwą usługę instaluje i aktualizuje użytkownik.

## Ryzyka i niewiadome

- o2 odrzuca logowanie IMAP, dopóki w ustawieniach skrzynki na poczta.o2.pl nie jest włączony dostęp z programów
  pocztowych – komunikat jest ten sam co przy złym haśle, więc panel i raport muszą o tym podpowiadać. Logowanie działa
  krótkim loginem (część adresu przed `@`); pełnego adresu jako loginu nie sprawdzono przy włączonym IMAP.
- o2 może ograniczać częste logowania – dlatego stałe połączenia zamiast logowania przy każdym sprawdzeniu.
- Darmowy Supabase: uśpienie po 7 dniach bez ruchu (prawdziwy projekt podtrzymuje agent, próbny trzeba czasem wznowić
  ręcznie); brak kopii zapasowych (dane konfiguracji są małe – kopia przez `cloud backup` albo eksport z panelu, później).
- Hasło aplikacji Gmail daje pełny dostęp do skrzynki nadawcy – osobne hasło aplikacji dla tego programu.
- Stary program ma hasła kont jawnym tekstem w DLL na Pi – po przejściu usunąć jego katalog i zmienić hasła kont
  (ROADMAP, etap 5).
