# SimpleSpamKiller

Bezobsługowy agent .NET 11 na Raspberry Pi, który pilnuje skrzynek pocztowych (na razie o2.pl) i przenosi do folderu
Spam wiadomości pasujące do reguł. Konta i reguły ustawia się na stronie WWW dostępnej z internetu (logowanie hasłem i
kodem TOTP); strona i agent rozmawiają z bazą w chmurze Supabase (darmowy plan). Na koniec dnia agent wysyła raport
mailem.

```
skrzynki o2 ◄── IMAP ── agent na Raspberry Pi ── co 15 min: „czy jest nowa konfiguracja?” ──► Supabase ◄── panel WWW
                              └── raport dzienny ──► Gmail
```

Reguły to definicje wbudowane w program (np. „temat kończy się na [tekst]”, „adres nadawcy jest w domenie [domena]”),
z których w panelu tworzy się instancje z parametrami (np. reklamy o2: nadawca `o2@o2.pl`, a jego nazwa kończy się na
`" /o2"`). Instancja może być aktywna,
próbna (tylko odnotowuje w raporcie, co by wycięła) albo wyłączona.

**Stan:** etap 4 – panel WWW ([web/](web/), GitHub Pages: Stan, Konta, Reguły, Ustawienia; logowanie hasłem i TOTP,
hasła skrzynek szyfrowane w przeglądarce kluczem agenta). Działają już: praca ciągła agenta (`run`) z konfiguracją z
lokalnego pliku albo z chmury Supabase (`enroll`, `cloud …`, wzory: [examples/agent.json](examples/agent.json),
[examples/cloud-admin.json](examples/cloud-admin.json)), pilnowanie kont co N minut albo przez IMAP IDLE, raport dzienny
przez Gmail. W toku etap 5 – usługa na Raspberry Pi z samoaktualizacją: [docs/INSTALACJA.md](docs/INSTALACJA.md).

Dokumenty: [docs/ARCHITEKTURA.md](docs/ARCHITEKTURA.md) – jak to jest zbudowane i dlaczego ·
[docs/ROADMAP.md](docs/ROADMAP.md) – plan etapów · [docs/HISTORIA.md](docs/HISTORIA.md) – dziennik prób i decyzji ·
[CLAUDE.md](CLAUDE.md) – kontekst dla pracy nad kodem z asystentem AI.

## Budowanie i testy

```powershell
dotnet build SimpleSpamKiller.slnx -c Release
dotnet test --solution SimpleSpamKiller.slnx -c Release
dotnet run --project src/SimpleSpamKiller.Agent -- --help
```

## Licencja

[AGPL-3.0-or-later](LICENSE).
