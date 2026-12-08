// Zakładka Konta: skrzynki pilnowane przez agenta – adres, login, odstęp sprawdzania, IMAP IDLE, hasło (szyfrowane w
// przeglądarce kluczem agenta – crypto.js; z panelu nie da się go odczytać, tylko ustawić na nowo).

import { start } from './shell.js';
import { badge, h, kv } from './format.js';
import { encryptPassword } from './crypto.js';
import { loadConfig, passwordState, save, PROVIDERS } from './model.js';
import { checkbox, confirmingButton, field, form, input, intInput, intValue, noteBox, optionalInput, select, submitButton, textarea } from './ui.js';

start(async (cloud, main) => {
  const state = { config: await loadConfig(cloud) };
  const render = () => main.replaceChildren(...build(cloud, state, render));
  render();
});

function build(cloud, state, render) {
  const { config } = state;
  const parts = [
    h('h1', null, 'Konta'),
    h('p', null, 'Skrzynki, które agent sprawdza według reguł. W o2 trzeba włączyć dostęp z programów pocztowych (IMAP) ' +
      'w ustawieniach skrzynki na poczta.o2.pl – bez tego logowanie jest odrzucane tak samo jak przy złym haśle.')
  ];
  if (!config.agent) {
    parts.push(noteBox('Nie ma zarejestrowanego agenta. Hasła szyfruje się jego kluczem, więc wpiszesz je po rejestracji ' +
      '(Ustawienia → Agent). Konta bez haseł możesz dodać już teraz.', 'amber'));
  }
  parts.push(config.accounts.length === 0
    ? h('p', 'empty', 'Nie ma jeszcze kont.')
    : h('div', 'cards', ...config.accounts.map((account) => accountCard(cloud, state, account, render))));

  const add = h('details', 'add', h('summary', null, 'Dodaj konto'), accountForm(cloud, state, null, render));
  if (config.accounts.length === 0) add.open = true;
  parts.push(add);
  return parts;
}

function accountCard(cloud, state, account, render) {
  const password = passwordState(account.password, state.config.agent);
  const tone = !account.enabled ? 'grey' : password.tone;
  const mode = account.idle ? `IMAP IDLE, pełne sprawdzenie co ${account.intervalMinutes} min` : `sprawdzanie co ${account.intervalMinutes} min`;
  const provider = PROVIDERS.find(([id]) => id === account.provider)?.[1] || account.provider;

  const card = h('div', `card accent-${tone}`,
    h('span', 'card-title', account.address),
    h('div', 'card-sub', `${provider} · ${mode}`),
    h('div', 'badges', account.enabled ? null : badge('wyłączone', 'grey'), badge(`hasło: ${password.text}`, password.tone)),
    kv([
      ['Login', account.login || `${account.address} (pełny adres)`],
      ['Folder spamu', account.spamFolder],
      ['Notatka', account.note]
    ]));

  const editor = h('details', 'editor', h('summary', null, 'Zmień'), accountForm(cloud, state, account, render));
  const remove = confirmingButton('Usuń konto', `Usunąć ${account.address}? Agent przestanie je sprawdzać, a hasło zniknie z chmury.`,
    'Tak, usuń', async () => {
      await save(cloud, state, 'owner_account_delete', { p_id: account.id }, `Usunięto ${account.address}.`);
      render();
    });
  card.append(editor, h('div', 'card-actions', remove));
  return card;
}

function accountForm(cloud, state, account, render) {
  const agent = state.config.agent;
  const address = input('email', 'off', { value: account?.address || '', placeholder: 'jan.kowalski@o2.pl', spellcheck: false });
  const login = optionalInput(account?.login, { placeholder: 'część adresu przed @' });
  const password = input('password', 'new-password', { required: false, disabled: !agent });
  const provider = select(PROVIDERS, account?.provider || 'o2');
  const interval = intInput(account?.intervalMinutes ?? 2, 1, 1440);
  const idle = checkbox('IMAP IDLE – nowa poczta sprawdzana od razu (kilka sekund)', account ? account.idle : true);
  const enabled = checkbox('Włączone – agent sprawdza to konto', account ? account.enabled : true);
  const spamFolder = optionalInput(account?.spamFolder, { placeholder: 'domyślnie Spam (o2)' });
  const noteField = textarea(account?.note, 2);

  const passwordHint = !agent
    ? 'Najpierw zarejestruj agenta (Ustawienia → Agent) – hasło szyfruje się jego kluczem.'
    : account
      ? 'Puste – hasło bez zmian. Nowe hasło jest szyfrowane w przeglądarce kluczem agenta.'
      : 'Szyfrowane w przeglądarce kluczem agenta – w chmurze nie ma go jawnym tekstem.';

  const children = [
    field('Adres skrzynki', address),
    field('Hasło', password, passwordHint),
    field('Login IMAP', login, 'o2: część adresu przed @ (puste – ta część). Logowania pełnym adresem nie sprawdzano.'),
    h('div', 'field-row', field('Dostawca', provider), field('Pełne sprawdzenie co (min)', interval,
      'Przy IDLE to siatka bezpieczeństwa; bez IDLE – zwykły odstęp.')),
    idle.element,
    enabled.element,
    h('details', null, h('summary', null, 'Więcej'), h('div', 'stack',
      field('Folder spamu', spamFolder, 'Puste – folder oznaczony przez serwer jako spam, w o2 „Spam”.'),
      field('Notatka', noteField)))
  ];

  return form(children, submitButton(account ? 'Zapisz' : 'Dodaj konto'), async () => {
    const addressValue = address.value.trim().toLowerCase();
    if (!/^[^@\s]+@[^@\s]+$/.test(addressValue)) throw new Error('Adres skrzynki: to nie jest adres e-mail.');
    const payload = {
      address: addressValue,
      login: login.value.trim() || (provider.value === 'o2' ? addressValue.split('@')[0] : null),
      provider: provider.value,
      intervalMinutes: intValue(interval, 'Pełne sprawdzenie co (min)'),
      idle: idle.box.checked,
      enabled: enabled.box.checked,
      spamFolder: spamFolder.value.trim() || null,
      note: noteField.value.trim() || null
    };
    if (account) payload.id = account.id;
    if (password.value !== '') payload.password = await encryptPassword(agent, password.value);
    await save(cloud, state, 'owner_account_save', { p: payload }, account ? `Zapisano ${addressValue}.` : `Dodano ${addressValue}.`);
    password.value = '';
    render();
  });
}
