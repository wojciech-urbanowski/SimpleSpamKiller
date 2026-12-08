# SimpleSpamKiller – historia

Dziennik prób na żywo i decyzji, z datami (najnowsze na górze). Stan obecny opisuje [ARCHITEKTURA.md](ARCHITEKTURA.md),
plan – [ROADMAP.md](ROADMAP.md).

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
