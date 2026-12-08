// Zakładka Ustawienia: raport dzienny (pora, strefa, odbiorcy), nadawca raportu (Gmail i hasło aplikacji – szyfrowane w
// przeglądarce kluczem agenta), sprawdzanie konfiguracji i przegląd wsteczny, a na końcu agent: kod rejestracji
// (enroll na Raspberry Pi) i odwołanie.

import { banner, start } from './shell.js';
import { ago, h, kv, when } from './format.js';
import { encryptPassword } from './crypto.js';
import { loadConfig, passwordState, save, section } from './model.js';
import { confirmingButton, field, form, input, intInput, intValue, listValue, noteBox, optionalInput, submitButton, textarea } from './ui.js';

start(async (cloud, main) => {
  const state = { config: await loadConfig(cloud), code: null };
  const render = () => {
    main.replaceChildren(...build(cloud, state, render));
    if (window.location.hash) document.getElementById(window.location.hash.slice(1))?.scrollIntoView();
  };
  render();
});

function build(cloud, state, render) {
  return [
    h('h1', null, 'Ustawienia'),
    withId('report', reportSection(cloud, state, render)),
    withId('gmail', gmailSection(cloud, state, render)),
    withId('checking', checkingSection(cloud, state, render)),
    withId('agent', agentSection(cloud, state, render))
  ];
}

function withId(id, element) {
  element.id = id;
  return element;
}

function reportSection(cloud, state, render) {
  const settings = state.config.settings;
  const time = input('time', 'off', { value: settings.reportTime });
  const zone = input('text', 'off', { value: settings.reportTimeZone, spellcheck: false });
  const recipients = textarea(settings.reportRecipients.join('\n'), 3);
  return section('Raport dzienny',
    h('p', 'muted small', 'Raport idzie raz dziennie o tej porze: wycięte wiadomości, dopasowania reguł próbnych i problemy. ' +
      'Brak raportu sam mówi, że agent nie działa.'),
    form([
      h('div', 'field-row', field('Pora', time), field('Strefa czasowa', zone, 'np. Europe/Warsaw')),
      field('Odbiorcy', recipients, 'Jeden adres w wierszu. Bez odbiorców raport nie wychodzi.')
    ], submitButton('Zapisz raport'), async () => {
      if (!/^([01][0-9]|2[0-3]):[0-5][0-9]$/.test(time.value)) throw new Error('Pora: GG:MM, np. 23:55.');
      await save(cloud, state, 'owner_settings_save', {
        p: { reportTime: time.value, reportTimeZone: zone.value.trim(), reportRecipients: listValue(recipients) }
      }, 'Zapisano ustawienia raportu.');
      render();
    }));
}

function gmailSection(cloud, state, render) {
  const settings = state.config.settings;
  const agent = state.config.agent;
  const address = optionalInput(settings.gmailAddress, { type: 'email', placeholder: 'nadawca@gmail.com' });
  const password = input('password', 'new-password', { required: false, disabled: !agent });
  const current = settings.gmailAddress ? passwordState(settings.gmailPassword, agent) : null;

  return section('Nadawca raportu (Gmail)',
    h('p', 'muted small', 'Raport wysyła osobne konto Gmail przez SMTP z hasłem aplikacji (Konto Google → Bezpieczeństwo → ' +
      'Hasła do aplikacji) – najlepiej osobnym, tylko dla SimpleSpamKillera, żeby dało się je odwołać niezależnie.'),
    current ? noteBox(`Hasło aplikacji: ${current.text}.`, current.tone === 'green' ? 'grey' : current.tone) : null,
    form([
      field('Adres Gmail', address, 'Puste – bez nadawcy (raport nie wyjdzie). Zmiana adresu bez nowego hasła kasuje stare.'),
      field('Hasło aplikacji', password, agent
        ? 'Puste – bez zmian. Szyfrowane w przeglądarce kluczem agenta.'
        : 'Najpierw zarejestruj agenta – hasło szyfruje się jego kluczem.')
    ], submitButton('Zapisz nadawcę'), async () => {
      const p = { gmailAddress: address.value.trim() || null };
      if (password.value !== '') {
        if (!p.gmailAddress) throw new Error('Hasło aplikacji: najpierw podaj adres Gmail.');
        p.gmailPassword = await encryptPassword(agent, password.value.replace(/ /g, ''));
      }
      await save(cloud, state, 'owner_settings_save', { p }, 'Zapisano nadawcę raportu.');
      password.value = '';
      render();
    }));
}

function checkingSection(cloud, state, render) {
  const settings = state.config.settings;
  const poll = intInput(settings.pollMinutes, 1, 1440);
  const lookBack = intInput(settings.lookBackDays, 1, 365);
  return section('Agent i sprawdzanie',
    form([
      h('div', 'field-row',
        field('Konfiguracja co (min)', poll, 'Co tyle minut agent pyta chmurę o zmiany – jedno małe zapytanie (domyślnie 15).'),
        field('Przegląd wsteczny (dni)', lookBack, 'Po zmianie reguł agent raz przegląda wiadomości z tylu ostatnich dni.'))
    ], submitButton('Zapisz'), async () => {
      await save(cloud, state, 'owner_settings_save', {
        p: { pollMinutes: intValue(poll, 'Konfiguracja co (min)'), lookBackDays: intValue(lookBack, 'Przegląd wsteczny (dni)') }
      }, 'Zapisano.');
      render();
    }));
}

function agentSection(cloud, state, render) {
  const { agent, enrollmentCode } = state.config;
  const parts = [];
  if (agent) {
    parts.push(h('div', 'card accent-green', h('span', 'card-title', agent.name), kv([
      ['Zarejestrowany', when(agent.createdAt)],
      ['Ostatni kontakt', agent.lastSeenAt ? `${ago(agent.lastSeenAt)} (${when(agent.lastSeenAt)})` : 'jeszcze żaden'],
      ['Klucz', agent.keyFingerprint]
    ]), h('div', 'card-actions', confirmingButton('Odwołaj agenta',
      `Odwołać agenta ${agent.name}? Jego token przestanie działać: agent nie dostanie zmian i nie zgłosi stanu, dopóki go nie ` +
      'zarejestrujesz ponownie. Hasła zostają – zadziałają, jeśli ten sam Raspberry Pi zachowa swój klucz.', 'Tak, odwołaj',
      async () => {
        await cloud.rpc('owner_agent_revoke');
        state.config = await loadConfig(cloud);
        banner(`Odwołano agenta ${agent.name}.`, 'amber');
        render();
      }))));
  } else {
    parts.push(noteBox('Nie ma zarejestrowanego agenta.', 'amber'));
  }

  if (state.code) {
    parts.push(h('div', 'code-panel',
      h('strong', null, `Kod rejestracji agenta ${state.code.name} – jednorazowy, ważny do ${when(state.code.expiresAt)}:`),
      h('div', 'code', state.code.code),
      h('div', null, 'Na Raspberry Pi:'),
      h('code', null, `simplespamkiller enroll --config agent.json --code ${state.code.code}`),
      h('div', null, 'Kod widać tylko teraz (w bazie jest jego skrót). Rejestracja odwołuje obecnego agenta; ten sam Pi zachowuje ' +
        'swój klucz, więc hasła dalej działają.')));
  } else if (enrollmentCode) {
    parts.push(noteBox(`Czeka niewykorzystany kod rejestracji dla „${enrollmentCode.name}” (ważny do ${when(enrollmentCode.expiresAt)}).`, 'grey'));
  }

  const name = input('text', 'off', { value: agent?.name || 'rasp3', pattern: '[a-z0-9][a-z0-9_-]{0,39}', spellcheck: false });
  const hours = intInput(24, 1, 168);
  parts.push(h('details', 'add', h('summary', null, agent ? 'Nowy kod rejestracji (nowy albo ten sam Pi)' : 'Kod rejestracji agenta'),
    form([
      h('div', 'field-row',
        field('Nazwa agenta', name, 'Małe litery, cyfry, - i _'),
        field('Ważny (godz.)', hours))
    ], submitButton('Utwórz kod'), async () => {
      state.code = await cloud.rpc('owner_agent_code', { p_name: name.value.trim(), p_hours: intValue(hours, 'Ważny (godz.)') });
      state.config = await loadConfig(cloud);
      render();
    })));
  return section('Agent', ...parts);
}
