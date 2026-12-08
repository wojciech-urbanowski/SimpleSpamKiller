# SimpleSpamKiller – historia

Dziennik prób na żywo i decyzji, z datami (najnowsze na górze). Stan obecny opisuje [ARCHITEKTURA.md](ARCHITEKTURA.md),
plan – [ROADMAP.md](ROADMAP.md).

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
