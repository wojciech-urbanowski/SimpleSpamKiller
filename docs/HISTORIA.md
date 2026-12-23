# SimpleSpamKiller – historia

Dziennik prób na żywo i decyzji, z datami (najnowsze na górze). Stan obecny opisuje [ARCHITEKTURA.md](ARCHITEKTURA.md),
plan – [ROADMAP.md](ROADMAP.md).

## 2026-12-23 – wydanie v0.1.3

- Na prośbę użytkownika: wersja 0.1.3 i tag `v0.1.3` – MailKit 5.2.0 (niżej), bez zmian w działaniu. CI i workflow wydania
  przeszły (testy, próba instalacji na `ubuntu-24.04-arm`); pliki pobrane spod `releases/latest/download/…`, sumy zgodne,
  w paczce MailKit i MimeKit.Core 5.2.0. Wymagania bez zmian: .NET Runtime 11.0.0 lub nowszy 11.x.
- Wysyłka raportu z MailKit 5.2.0 niesprawdzona na żywo – pokaże ją pierwszy raport z Pi po aktualizacji.

## 2026-12-23 – przegląd zależności

- Na prośbę użytkownika podbity MailKit 5.1.1 → 5.2.0 (z MimeKit.Core 5.2.0), kod bez zmian. Pozostałe pakiety, akcje
  GitHub (wersje główne), `qrcode-generator` i runtime .NET (11.0.1) są najnowsze.
- 5.2.0 naprawia podatności ogłoszone 2026-12-22. Agenta może dotyczyć GHSA-6c7g-q9xg-mxxp (kwadratowy koszt głęboko
  zagnieżdżonego BODYSTRUCTURE), bo pobiera BODYSTRUCTURE każdej sprawdzanej wiadomości; czy o2 oddałoby tak zagnieżdżoną
  strukturę, nie sprawdzano. Pozostałe dotyczą S/MIME i TNEF (nieużywane), wczytywania całych wiadomości (agent pobiera
  tylko części tekstowe), .NET Framework oraz wrogiego serwera przy NTLM.
- Próby: 180 testów lokalnych i 2 na żywo na koncie testowym o2 zaliczone; równolegle `run --dry-run --minutes 1` bez sekcji
  raportu – agent zauważył przez IDLE pocztę włożoną przez testy. Pominięte 3 próby SQL w chmurze i test w Node (robi go
  CI). Dłuższe IDLE i wysyłka raportu z tą wersją nie były sprawdzane na żywo.

## 2026-12-18 – wydanie v0.1.2

- Na prośbę użytkownika: wersja 0.1.2 i tag `v0.1.2` – dwie zmiany opisane niżej (krótkie zerwania poza raportem, bez
  pomijania wiadomości po zerwaniu). CI i workflow wydania przeszły (testy, próba instalacji na `ubuntu-24.04-arm`); pliki
  pobrane spod `releases/latest/download/…`, sumy zgodne. Wymagania bez zmian: .NET Runtime 11.0.0 lub nowszy 11.x.
- Wersja 0.1.1 nie zdążyła się zainstalować na Pi (samoaktualizacja o 03:45), więc Pi przejdzie z 0.1.0 od razu na 0.1.2,
  razem z MailKit 5.1.1. Wysyłka raportu z tą wersją MailKit nadal niesprawdzona na żywo.

## 2026-12-18 – zerwanie przy pobieraniu treści nie pomija wiadomości

- Błąd znaleziony w kodzie przy okazji zerwań na Pi: zerwane połączenie przy pobieraniu treści (reguły treściowe, np. OLX)
  było liczone jak błąd jednej wiadomości. Jeśli potem nic już nie wołało serwera, sprawdzenie kończyło się sukcesem,
  zapisany UID przeskakiwał tę wiadomość i agent do niej nie wracał. W dzienniku z Pi takiego przypadku nie było.
- Teraz zerwanie przerywa całe sprawdzenie, a ponowienie zaczyna od tego samego UID. Wiadomość, która zrywa połączenie za
  każdym razem, po 3 próbach jest pomijana i zgłaszana w raporcie. Testy na atrapach najpierw odtworzyły błąd; próby na
  żywo na koncie testowym o2 przeszły (182 zaliczone, 4 pominięte), samego zerwania na żywo nie wywoływano.

## 2026-12-18 – krótkie zerwania poza raportem

- Dziennik z Pi (00:01–11:33): 22 razy „The IMAP server has unexpectedly disconnected”, wszystkie na koncie testowym o2
  sprawdzanym co 10 min bez IDLE. 15 zerwań wyszło na jaw przy sprawdzeniu po 10 min ciszy, 7 to nieudane ponowienia po
  minucie lub dwóch. Seriami, bez stałego limitu czasu (między 08:42 a 11:33 połączenie przetrwało wszystkie czekania).
  Agent za każdym razem połączył się sam; najdłuższa przerwa ok. 8 min. Pozostałe konta bez zerwań.
- **Decyzja użytkownika:** raport pomija zerwania naprawione w ciągu 15 min, żeby „problemy” w temacie znaczyły prawdziwy
  kłopot. Zostają w journalctl i dzienniku dziennym; nie liczy ich też licznik błędów w panelu (to samo źródło – SQLite).

## 2026-12-18 – wydanie v0.1.1

- Na prośbę użytkownika: wersja 0.1.1 i tag `v0.1.1` – aktualizacja zależności, bez zmian w działaniu. Workflow wydania i CI
  przeszły (testy, próba instalacji na `ubuntu-24.04-arm`); pliki pobrane spod `releases/latest/download/…`, sumy zgodne.
- Przed wydaniem próba IDLE z MailKit 5.1.1: `run --dry-run --minutes 3` na koncie testowym (bez sekcji raportu) – agent
  zauważył pocztę włożoną przez testy na żywo, sprawdził ją i zakończył się czysto. Wysyłka raportu nadal niesprawdzona na
  żywo z nową wersją.
- Paczka wymaga .NET Runtime 11.0.0 lub nowszego 11.x, więc działa też przed aktualizacją runtime'u na Pi.

## 2026-12-18 – przegląd zależności

- Na prośbę użytkownika podbite: MailKit 5.0.0 → 5.1.1 (z MimeKit.Core 5.1.1), Microsoft.Data.Sqlite 11.0.0 → 11.0.1,
  Microsoft.NET.Test.Sdk 18.12.0 → 18.13.0. Pozostałe pakiety, akcje GitHub (wersje główne) i `qrcode-generator` są
  najnowsze; natywne SQLite zostaje na 3.53.4 – dobiera je SQLitePCLRaw.
- MailKit/MimeKit 5.0.0 mają ogłoszone podatności (m.in. GHSA-qw4g-fx3x-rp2g, GHSA-8v94-wrm4-2848, GHSA-37vp-jm53-prgg),
  których `dotnet list package --vulnerable` jeszcze nie pokazywał. Agent nie używa dotkniętych ścieżek (nie szuka po
  nagłówkach, łączy się od razu przez TLS). Zmiany zachowania w 5.1 (sortowanie `Arrival`, adresy bez domeny) nie wymagały
  zmian w kodzie.
- Próba na koncie testowym o2 z MailKit 5.1.1 przeszła: przenoszenie, tryb próbny, oznaczanie starych, rozszerzenia serwera
  (169 testów zaliczonych, pominięte 3 próby SQL w chmurze i test w Node). Dłuższe IDLE i wysyłka raportu nie były
  sprawdzane na żywo.
- Runtime .NET 11.0.1 (2026-12-08) to wydanie z poprawkami bezpieczeństwa, m.in. CVE-2026-133284 (sprawdzanie certyfikatów
  TLS na Linuksie); na Pi aktualizuje się go osobno (INSTALACJA.md).

## 2026-12-10 – wdrożenie: prawdziwy projekt i agent na Pi

- Prawdziwy projekt Supabase (to samo konto co próbny): pierwsze połączenie odrzucone przez pooler („tenant/user … not
  found”) – nowy projekt trafił do innego klastra poolera niż próbny; poprawny host z Connect → Session pooler. Migracje
  zastosowane (3), właściciel nadany po dodaniu TOTP na stronie.
- Usługa na Raspberry Pi z Glebosaurusem: `install-linux.sh` z wydania v0.1.0, `enroll` kodem z panelu – agent `rasp3`
  w kontakcie, katalog reguł wysłany, konfiguracja pobrana.
- `cloud import --rules-only` z `local/old-rules.json`: 6 reguł starego programu jako próbne (wersja konfiguracji 3).
  Dalej: konta i nadawca Gmail w panelu, kilka dni równolegle ze starym programem.

## 2026-12-10 – wydanie v0.1.0

- Na prośbę użytkownika: wersja 0.1.0 i tag `v0.1.0`. Workflow wydania przeszedł (testy, paczka linux-arm64, próba instalacji
  i `--version` na `ubuntu-24.04-arm`); w wydaniu: `SimpleSpamKiller-0.1.0-linux-arm64.tar.gz`, `install-linux.sh`,
  `SHA256SUMS` – pobrane spod `releases/latest/download/…` (jak zrobi to Pi), sumy zgodne.
- CI z próbą instalacji z systemd na arm64 przeszło za trzecim razem: sprawdzenie przekazywania argumentów przez polecenie
  `simplespamkiller` zakładało `--version` z dodatkowymi argumentami (Glebosaurus je przyjmuje, ten program nie) – teraz
  nieznane polecenie wraca w komunikacie programu; potem `shellcheck` SC2024 (przekierowanie przy `sudo`).

## 2026-12-10 – etap 5: instalacja na Pi (kod)

- **Decyzje użytkownika:** agent na tym samym Raspberry Pi co Glebosaurus (64-bit, .NET 11 w `/opt/dotnet`); reguły
  starego programu przenosi polecenie importu samych reguł (wszystkie jako próbne); samoaktualizacja jak w Glebosaurusie
  (sprawdzanie wydań o 03:45 – kwadrans po nim, żeby obie usługi nie restartowały się naraz); prawdziwy projekt Supabase
  zakładany od razu – Pi rejestruje się od razu w nim.
- `install-linux.sh`, `package-linux.ps1`, `test-install-linux.sh` przeniesione z Glebosaurusa: wymagany sam .NET Runtime 11
  (`Microsoft.NETCore.App` – bez ASP.NET), plik agenta `data/agent.json`, usługa bez zależności od Bluetootha. Próba lokalna
  w Git Bash (paczki linux-x64, bez systemd) przeszła: instalacja, samoaktualizacja z udawanego wydania, zepsute wydanie
  odłożone o dobę, powrót do starszej wersji, odinstalowanie. Uwaga: `tar` w Git Bash bierze `C:/…` za host zdalny – ścieżki
  `/c/…`.
- `cloud import --rules-only`: nowe reguły jako próbne, istniejące – nowa nazwa i parametry, tryb bez zmian; test na
  projekcie próbnym. Plik `local/old-rules.json`: 6 reguł starego programu (bez „Reklamy o2 (temat)” – dodanej w etapie 1
  i zbędnej według rozpoznania o2).

## 2026-12-08 – etap 4: panel na Pages z prawdziwym logowaniem

- GitHub Pages włączone (źródło: GitHub Actions); workflow „Panel WWW” opublikował `web/` po pushu, CI zielone – test
  zgodności szyfrowania strony z programem wykonał się w Node (162 testy, pominięte tylko 4 próby na żywo).
- Projekt próbny: konto Supabase Auth założone przez użytkownika, logowanie na Pages hasłem i dodanie TOTP z kodu QR,
  `cloud owner` – panel działa na prawdziwym Auth i Data API.
- Przejście „panel → agent”: kod rejestracji z panelu, `enroll` agenta na komputerze (klucz zachowany), `run` z
  konfiguracją z chmury (odstęp sprawdzania konfiguracji ustawiony w panelu na 1 min). Konto testowe dodane w panelu z
  hasłem wpisanym w przeglądarce – agent pobrał wersję po ok. 1 min, odszyfrował hasło i zalogował się (IDLE, 27 wiadomości
  w oknie 7 dni); reguła próbna dodana w panelu – następna wersja po ok. 1 min, pętla konta od nowa z ponownym przeglądem
  wstecznym.
- Reguła próbna „Nadawca zawiera” z frazą „ /o2.pl” (typowa dla spamu – użytkownik) nic nie trafiła: w 7 dniach takiego
  nadawcy nie było. Na próbę zmieniona na „o2.pl” trafiła od razu zwykłą wiadomość od nadawcy z adresem w o2.pl – dlatego
  w regule zostaje fraza z ukośnikiem. Przy okazji podpowiedź pola tekstu bez przykładu „ /o2” i podgląd na żywo
  „Szukany tekst: „␣/o2.pl”” – spacje na brzegach widać przed zapisem.
- o2 zerwało IDLE 47 s po połączeniu („połączenie zostało gwałtownie zamknięte”) – nowe połączenie udało się od razu.

## 2026-12-08 – etap 4: panel WWW

- **Decyzje użytkownika:** każda zmiana w panelu zapisywana od razu (bez szkicu i „Opublikuj”; kontrola wersji jak w
  Glebosaurusie); nowa reguła startuje jako próbna; panel na GitHub Pages po każdym pushu do main zmieniającym `web/`.
- Migracja `owner_web`: `owner_config` (cała konfiguracja bez szyfrogramów, katalog definicji, agent ze stanem i kluczem
  publicznym), zapis konta, reguły, trybu reguły i ustawień z wersją (konflikt PT409 → HTTP 409), kod rejestracji i
  odwołanie agenta. Parametry reguł baza sprawdza i normalizuje jak program (`@Promo.Example>` → `promo.example`).
- Pułapki znalezione testem SQL: funkcja pomocnicza `STABLE` zwracająca wersję po zapisie widziała migawkę z początku
  zapytania, czyli wersję **sprzed** zapisu – teraz `VOLATILE`; `txid_current()` w punkcie zapisu to identyfikator całej
  transakcji, więc test wołający kilka funkcji w jednej transakcji widział jedno podbicie wersji – test woła teraz każdą
  funkcję we własnej transakcji, jak Data API. Testy SQL przebudowują schemat próbnego projektu, gdy migracja zmieniła się
  w trakcie prac (inna suma kontrolna), bo zastosowanej migracji runner słusznie nie przyjmuje.
- Postgres projektu może pisać w `auth.users` – test funkcji strony zakłada konto `ssk-test-…@example.com` i je usuwa.
- Podgląd (`tools/web-preview.cs serve`, udawane Auth, prawdziwe funkcje SQL próbnego projektu): wszystkie zakładki, dodanie
  konta z hasłem z polskimi znakami – szyfrogram z WebCrypto agent odszyfrował (25 bajtów UTF-8, `web-preview passwords`),
  przełączenie trybu reguły, odmowa złej domeny z komunikatem z bazy, konflikt wersji między kartami (409, „odśwież
  stronę”), kod rejestracji z panelu, układ na telefonie 375 px.
- Agent odsyła w stanie także problemy konfiguracji (hasło nadawcy dla innego klucza, reguły pominięte) i ostatni raport
  z jego problemem; po udanym sprawdzeniu po błędach loguje „połączenie przywrócone”.

## 2026-12-08 – etap 2: kilkugodzinny przebieg na koncie testowym

- `run` z IDLE od 10:00 do 13:00 na koncie testowym, raport z 10:04 wysłany. o2 zerwało połączenie IDLE dwa razy (10:29 i
  12:09, „The IMAP server has unexpectedly disconnected”); natychmiastowe ponowne połączenie zawiodło tym samym błędem, a
  ponowienie po minucie się udało (dziennik tego nie pokazywał – stąd wpis „połączenie przywrócone”). Poza tym bez błędów;
  koniec o 13:00:43 czysto (kod 0). Etap 2 gotowy.

## 2026-12-08 – etap 3: chmura na projekcie próbnym

- Projekt próbny Supabase (osobne konto, plan Free, Central EU – Frankfurt, pooler sesji `aws-1-eu-central-1`): połączenie
  właściciela z `VerifyFull` działa, migracja `core` zastosowana za pierwszym razem.
- `CloudSqlLiveTests` (prawdziwe Data API z kluczem publikowalnym) przeszedł za pierwszym razem: jednorazowy kod, rejestracja,
  `agent_poll` z konfiguracją tylko po zmianie wersji, katalog definicji, import z odszyfrowaniem haseł, odwołanie agenta
  przy nowej rejestracji (403 / 28000).
- Pełne przejście z programem: `cloud agent-code` → `enroll` → `cloud import` (konfiguracja z `local/run-config.json`) →
  `run` z plikiem agenta: katalog wysłany, konfiguracja pobrana, hasło odszyfrowane, logowanie do konta testowego, IDLE.
- Poprawki po przejściu (migracja `version_per_transaction` – pierwsza zasada „zastosowanej migracji nie zmieniamy”):
  wersja konfiguracji rosła o kilkadziesiąt na jeden import (wyzwalacze na instrukcję) – teraz najwyżej +1 na transakcję;
  chmura zapisywała u agenta wersję z zapytania („zna wersję 0”) – teraz aktualną. Agent po nowej konfiguracji zgłasza się
  ponownie po 2 min (stan kont po restarcie pętli), potem co `pollMinutes`.

## 2026-12-08 – etap 3: chmura (kod)

- Rejestracja: jeden aktywny agent (nowa rejestracja odwołuje poprzednich – skrzynek pilnuje jeden agent). Ponowna
  rejestracja domyślnie **zachowuje** klucz agenta, nowy tylko z `--new-key` (zmiana względem pierwotnego `--keep-key`:
  zgubienie haseł w chmurze nie powinno być skutkiem domyślnym).
- Funkcje strony właściciela (poza `owner_info` i `require_owner`) przesunięte do etapu 4 – projektowane razem z panelem.
- Szyfrowanie haseł: RSA-3072, OAEP z SHA-256 (WebCrypto „RSA-OAEP”/„SHA-256” to ten sam schemat), odcisk = 16 znaków
  szesnastkowych SHA-256 z SPKI, liczony tak samo w C# i w SQL.
- Build w Release w trakcie kilkugodzinnego przebiegu agenta z etapu 2 się nie udaje (pliki w `bin/Release` zablokowane) –
  prace etapu 3 w Debug.

## 2026-12-08 – etap 2: praca ciągła i raport dzienny

- **IDLE na o2 działa:** `run` z kontem w trybie IDLE przeniósł do Spamu włożoną (APPEND) „reklamę o2” **3 s** po jej
  pojawieniu się w Odebranych (`ImapIdleSession` z MailKit 5). Pierwsze sprawdzenie po starcie: okno 7 dni, 28 wiadomości,
  ok. 1 s.
- **Wyszukiwanie IMAP w o2 nie dopasowuje fragmentu nagłówka:** `SEARCH HEADER Message-Id <fragment>` zwraca pusto, pełny
  identyfikator znajduje. Przez to sprzątanie prób na żywo z etapu 1 nic nie usuwało, a sprawdzenie „pozostałości = 0”
  było fałszywe – na koncie testowym zostało 7 wiadomości z prób (usunięte ręcznie po wykryciu). Sprzątanie i sprawdzenie
  szukają teraz po stronie klienta w kopertach ostatnich wiadomości, a test na końcu sprawdza, że nic nie zostało.
- Raport dzienny: wygląd sprawdzony na danych pokazowych (`mail-preview --sample`) w widoku telefonu (375 px).
- **Pierwsza próba wysyłki raportu przez Gmail nie wyszła:** Gmail odpowiedział `535 5.7.8 Username and Password not
  accepted` na `AUTH PLAIN`, MailKit spróbował jeszcze `AUTH LOGIN`, a Gmail zerwał połączenie – w dzienniku zostało
  mylące „The SMTP server has unexpectedly disconnected”. Poprawki: tylko `AUTH PLAIN` (czytelny błąd logowania),
  odrzucone logowanie ponawiane co 2 h albo od razu po zmianie sekcji `gmail` w konfiguracji. Przyczyną był zły adres
  konta nadawcy w konfiguracji (hasło aplikacji było dobre); po poprawce Gmail przyjął logowanie (`235 2.7.0 Accepted`).
- **Pierwszy raport wysłany** 10:04 z `run` (pora ustawiona kilka minut naprzód; okres od startu agenta). Zmiana pory
  w pliku w trakcie pracy: agent wczytał ją po 30 s i uruchomił pętlę konta od nowa.
- Przy pustej bazie agent uznawał po starcie za należny raport za poprzedni dzień (pora minęła przed startem) – pierwszy
  raport w historii agenta jest teraz tylko za porę po starcie.

## 2026-12-08 – etap 1: silnik reguł i IMAP

- **Serwer IMAP o2** (`poczta.o2.pl:993`, TLS) przed zalogowaniem ogłasza: `IMAP4rev1 UIDPLUS LITERAL+ CHILDREN NAMESPACE
  XLIST ID IDLE MOVE XAOL-MOVE AUTH=PLAIN` – jest więc IDLE (tryb IDLE per konto ma sens), MOVE (przeniesienie jednym
  poleceniem, bez EXPUNGE całego folderu jak w starym programie), UIDPLUS (`UID EXPUNGE`) i XLIST (folder spamu
  rozpoznawalny bez nazwy). SPECIAL-USE przed zalogowaniem nie ma (po zalogowaniu – do sprawdzenia).
- **Logowanie na konto testowe** najpierw odrzucone (loginem krótkim i pełnym adresem): „Logowanie nie powiodło się.
  Sprawdź dane logowania lub aktywuj dostęp przez IMAP w interfejsie WWW”. Hasło ze starego programu było nieaktualne
  (stary program najpewniej od dawna nie sprawdzał tego konta – reklamy o2 leżały w Odebranych), a dostęp IMAP wyłączony.
  Po zmianie hasła i **włączeniu dostępu IMAP na poczta.o2.pl** logowanie działa **krótkim loginem** (część adresu przed
  `@`) – konto bez włączonego IMAP odrzuca każde logowanie tym samym komunikatem.
- **Po zalogowaniu** rozszerzenia te same (bez SPECIAL-USE). Foldery: `INBOX`, `Drafts`, `Sent`, `Spam` (`\Junk` z XLIST –
  `SpecialFolder.Junk` go znajduje), `Trash`. Odebrane konta testowego: ok. 10 tys. wiadomości.
- **Reklamy o2** mają końcówkę „ /o2” w **nazwie nadawcy**, a adres `o2@o2.pl`, np. `"Play /o2" <o2@o2.pl>`; temat jest
  zwykły. Wiadomości samej Poczty o2 (`poczta@o2.pl`, `co_nowego@o2.pl`, `powiadomienia@o2.pl`, nazwa „Poczta o2”) nie są
  reklamami partnerów. Reguła ze starego programu (`sender-name-ends-with`: `o2@o2.pl` + „ /o2”) jest więc trafna, a wariant
  z tematem niepotrzebny.
- **Próby na żywo** (`ImapLiveTests`, APPEND, bez wysyłania) przeszły: tryb próbny bez zmian, potem przeniesienie do Spam
  trzech dopasowanych (nazwa nadawcy, temat z polskimi znakami po RFC 2047, OLX z linkiem w HTML), reguła próbna tylko
  odnotowana, stara wiadomość oznaczona. Sprzątanie **nie zadziałało** (wyszukiwanie po fragmencie Message-ID – wpis z
  etapu 2), choć osobne sprawdzenie tą samą metodą pokazało 0. Skutek uboczny zgodny z opisem testu:
  reguła „oznacz stare” oznaczyła jako przeczytane 864 stare nieprzeczytane wiadomości konta testowego.
- **`check --dry-run --days 60`** z regułami starego programu (`local/dev-config.json`): 216 sprawdzonych wiadomości, 4
  reklamy o2 do przeniesienia, ok. 12 s.
- Uwaga na później: newsletter z tematem w 8-bitowym ISO-8859-2 bez deklaracji kodowania pokazuje się jako „Ju¿ jutro” –
  reguły na tematach z polskimi literami takich nadawców nie trafią (poprawka dekodowania – w razie potrzeby).
- **MailKit 5.0** (nowa wersja główna): możliwości serwera to zbiór (`Capabilities.Contains(ImapCapability.Idle)`), a nie
  flagi; jest `ImapIdleSession` (`client.CreateIdleSession()`, `WaitForChangesAsync()`) – sam odnawia IDLE i przechodzi
  na NOOP, gdy serwer IDLE nie ma; przyda się w etapie 2.

## 2026-12-08 – start projektu

- **Stary program** (`Urb.SimpleSpamKiller`, .NET 10, MailKit, uruchamiany na Pi skryptem) zachował się tylko jako binaria.
  Jego logikę odtworzono z IL biblioteki (skrypt na `System.Reflection.Metadata`):
  - konta o2 (`poczta.o2.pl:993`, TLS) zapisane w kodzie razem z hasłami; przy każdym koncie dzielnik częstotliwości
    (konto sprawdzane losowo co N-ty obieg); między kontami losowo 25–35 s przerwy; proces kończył się o północy z
    podsumowaniem dnia na konsoli;
  - sprawdzenie konta: gdy UID ostatniej wiadomości się nie zmienił – koniec; inaczej losowo 50–150 ostatnich wiadomości
    (w środy 500–1500), z pominięciem UID już sprawdzonych w tym procesie, pobierane paczkami po 16;
  - reguły: „o2 spam” (From zawiera `<no-response@o2.pl>` albo From zawiera `<o2@o2.pl>` i `" /o2"`), czarna lista
    nadawców (ok. 20 wpisów) i reguła z treścią (nadawca OLX, a treść tekstowa lub HTML zawiera link skracacza);
  - akcja: przeniesienie z Odebranych do folderu „Spam” i `EXPUNGE`;
  - dodatkowo: nieprzeczytane wiadomości starsze niż 7 dni oznaczane jako przeczytane (i z opcją `--markoldasread`
    – starsze niż 2 dni, przy starcie);
  - błędy: czarna lista porównywała cały nagłówek From z wpisem na równość (`HashSet.Contains`), więc wpisy w rodzaju
    `@domena.pl>` najpewniej nigdy nie trafiały; porównania wrażliwe na wielkość liter.
- **Decyzje użytkownika** (ARCHITEKTURA.md, „Decyzje”): nowy projekt Supabase na osobnym koncie, hasła szyfrowane kluczem
  agenta, akcja – przeniesienie do Spam, repozytorium publiczne, „oznacz stare jako przeczytane” jako typ reguły, odstęp
  sprawdzania i IMAP IDLE per konto, krótki stan agenta w chmurze, problemy tylko w raporcie dziennym.
- **Etap 0:** repozytorium `wojciech-urbanowski/SimpleSpamKiller`, szkielet rozwiązania, CI.
