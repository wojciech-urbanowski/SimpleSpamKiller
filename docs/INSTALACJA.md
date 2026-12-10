# SimpleSpamKiller – instalacja na Raspberry Pi i przejście ze starego programu

Kolejność etapu 5 ([ROADMAP.md](ROADMAP.md)): chmura i panel → usługa na Pi → konta i reguły (reguły jako próbne) → kilka
dni równolegle ze starym programem → reguły aktywne → wyłączenie starego programu i **zmiana haseł wszystkich kont**.
Polecenia `simplespamkiller cloud …` uruchamia się na komputerze właściciela (z plikiem administratora – nigdy na Pi),
polecenia `sudo …` – na Raspberry Pi.

## 1. Chmura i panel (komputer właściciela)

1. Prawdziwy projekt Supabase na osobnym koncie (to samo co projekt próbny: plan Free, Central EU – Frankfurt) i plik
   administratora `local/cloud-admin.json` według [examples/cloud-admin.json](../examples/cloud-admin.json). Plik zawiera
   hasło bazy – zostaje w `local/`.
2. Schemat bazy:
   ```powershell
   dotnet run --project src/SimpleSpamKiller.Agent -- cloud migrate --admin local/cloud-admin.json --confirm
   ```
3. W panelu Supabase: Authentication → Users → Add user (swój e-mail i hasło, Auto Confirm User); Authentication →
   Sign In / Providers – wyłącz „Allow new users to sign up”.
4. Odnośnik do panelu (adres projektu i klucz publikowalny – bez sekretów; otwórz go raz w każdej przeglądarce):
   ```powershell
   dotnet run --project src/SimpleSpamKiller.Agent -- cloud web-link --admin local/cloud-admin.json
   ```
   Zaloguj się, zeskanuj kod QR w aplikacji uwierzytelniającej (TOTP), a potem nadaj kontu właściciela:
   ```powershell
   dotnet run --project src/SimpleSpamKiller.Agent -- cloud owner --admin local/cloud-admin.json --email ADRES --confirm
   ```
5. W panelu: Ustawienia → Raport dzienny (pora, odbiorcy) i Ustawienia → Agent → kod rejestracji (nazwa np. `rasp3`).

## 2. Usługa na Raspberry Pi

Wymaga 64-bitowego Raspberry Pi OS i .NET Runtime 11 w `/opt/dotnet` (na Pi z Glebosaurusem już jest – sprawdzenie:
`dotnet --list-runtimes` pokazuje `Microsoft.NETCore.App 11.…`). Bez runtime'u skrypt instalacji podaje polecenia
instalacji.

```bash
curl -fsSLO https://github.com/wojciech-urbanowski/SimpleSpamKiller/releases/latest/download/install-linux.sh
sudo bash install-linux.sh
sudo install -o simplespamkiller -g simplespamkiller -m 600 /opt/simplespamkiller/data/agent.example.json /opt/simplespamkiller/data/agent.json
sudo nano /opt/simplespamkiller/data/agent.json      # url i publishableKey prawdziwego projektu (z local/cloud-admin.json)
sudo simplespamkiller enroll --config agent.json     # zapyta o kod z panelu (punkt 1.5)
sudo systemctl start simplespamkiller
journalctl -u simplespamkiller -f                    # dziennik (też w /opt/simplespamkiller/data/logs)
```

`sudo simplespamkiller …` działa jako użytkownik usługi w `/opt/simplespamkiller/data` – tam powstają token i klucz
prywatny agenta (pliki 600). Do pliku agenta wpisuje się wyłącznie adres projektu i klucz publikowalny – nigdy klucz tajny
ani hasło bazy. Po pierwszym kontakcie agenta zakładka Stan pokazuje „w kontakcie”, a panel dostaje katalog reguł.

## 3. Konta i reguły

1. Panel → Konta: każde pilnowane konto o2 (adres, obecne hasło, IMAP IDLE). Hasło szyfruje przeglądarka kluczem agenta –
   dlatego konta wpisuje się dopiero po rejestracji agenta. Zakładka Stan po 1–2 min pokaże ostatnie sprawdzenie każdego
   konta.
2. Reguły starego programu (odtworzone z jego DLL; plik `local/old-rules.json` – poza repozytorium), wszystkie jako
   **próbne**:
   ```powershell
   dotnet run --project src/SimpleSpamKiller.Agent -- cloud import --admin local/cloud-admin.json --config local/old-rules.json --rules-only
   dotnet run --project src/SimpleSpamKiller.Agent -- cloud import --admin local/cloud-admin.json --config local/old-rules.json --rules-only --confirm
   ```
   Pierwsze polecenie pokazuje tylko plan. Konta i ustawienia import pomija; ponowny import zmienia nazwy i parametry, ale
   nie tryb.
3. Panel → Ustawienia → Nadawca raportu: adres Gmail i hasło aplikacji (najlepiej osobne dla SimpleSpamKillera).

## 4. Kilka dni równolegle ze starym programem

Stary program dalej przenosi spam; nowy agent z regułami próbnymi niczego nie rusza, a raport dzienny pokazuje „byłoby
wycięte” przy każdym koncie. Porównaj raporty z tym, co znika ze skrzynek. Gdy się zgadza – w panelu (Reguły) przełącz
reguły na **aktywne**. Po zmianie reguł agent raz przegląda ostatnie dni (Ustawienia → Przegląd wsteczny).

## 5. Wyłączenie starego programu i zmiana haseł

1. Zatrzymaj i wyłącz stary program na Pi (tak, jak był uruchamiany) i **usuń jego katalog** – jego DLL ma hasła wszystkich
   kont jawnym tekstem.
2. Zmień hasło każdego konta o2 (poczta.o2.pl) i od razu wpisz nowe w panelu (Konta → Zmień → Hasło). Do czasu wpisania
   agent zgłasza w Stanie „Logowanie odrzucone” i ponawia co godzinę, żeby o2 nie zablokowało konta.

## Aktualizacje, diagnostyka, odinstalowanie

- **Samoaktualizacja:** timer przy starcie systemu i codziennie o 03:45 (kwadrans po Glebosaurusie) instaluje nowe wydanie z
  GitHuba (sprawdzone z SHA256SUMS); gdy nowa wersja nie działa, wraca poprzednia. Stan: `systemctl list-timers
  simplespamkiller-update.timer`, dziennik: `journalctl -u simplespamkiller-update`. Wyłączenie: `sudo bash
  /opt/simplespamkiller/install-linux.sh --auto-updates off`.
- **Ręcznie:** `sudo bash /opt/simplespamkiller/install-linux.sh` (najnowsze wydanie) albo `--version X` (także powrót).
- **Runtime .NET** aktualizuje się osobno: polecenia z komunikatu skryptu (`dotnet-install.sh … --install-dir /opt/dotnet`),
  potem `sudo systemctl restart simplespamkiller` (i Glebosaurus).
- **Stan i dziennik:** `systemctl status simplespamkiller`, `journalctl -u simplespamkiller -n 100`, zakładka Stan w panelu.
- **Odinstalowanie:** `sudo bash /opt/simplespamkiller/install-linux.sh --uninstall` (dane zostają) albo z `--remove-data`
  (także token, klucz i użytkownik usługi). Agenta w chmurze odwołuje panel: Ustawienia → Agent → Odwołaj agenta.
