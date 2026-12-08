// Zakładka Stan: czy agent ma najnowszą konfigurację, kontakt z agentem, jego problemy i ostatni raport, a dla każdego
// konta – ostatnie sprawdzenie, błąd i liczniki dnia (krótki stan od agenta, bez nadawców i tematów – decyzja 7).
// Odświeżanie co minutę.

import { start } from './shell.js';
import { ago, badge, h, kv, minutesSince, plural, when } from './format.js';
import { delivery, loadConfig, passwordState, section } from './model.js';
import { noteBox } from './ui.js';

start(async (cloud, main) => {
  const refresh = async () => {
    const config = await loadConfig(cloud);
    main.replaceChildren(...build(config));
  };
  await refresh();
  return refresh;
});

function build(config) {
  const info = delivery(config);
  return [h('h1', null, 'Stan'), noteBox(info.text, info.tone), agentSection(config), accountsSection(config), rulesSection(config)];
}

function agentSection(config) {
  const agent = config.agent;
  if (!agent) {
    const link = h('a', null, 'Ustawienia → Agent');
    link.href = 'settings.html#agent';
    return section('Agent', h('div', 'card accent-amber', h('span', 'card-title', 'Brak zarejestrowanego agenta'),
      h('div', 'lines', h('div', null, 'Wygeneruj kod rejestracji w ', link, ' i uruchom enroll na Raspberry Pi.'))));
  }

  const status = agent.status || {};
  const poll = config.settings.pollMinutes;
  const silent = minutesSince(agent.lastSeenAt);
  let tone = 'green';
  let contact = 'w kontakcie';
  if (silent === null) {
    tone = 'amber';
    contact = 'jeszcze się nie zgłosił';
  } else if (silent > 3 * poll + 10) {
    tone = 'red';
    contact = `milczy od ${ago(agent.lastSeenAt).replace(' temu', '')}`;
  } else if (silent > poll + 5) {
    tone = 'amber';
    contact = 'spóźnia się z kontaktem';
  }

  const report = status.report || {};
  const day = /^(\d{4})-(\d{2})-(\d{2})$/.exec(report.lastDay || '');
  const reportText = report.lastSentAt
    ? `ostatni wysłany ${when(report.lastSentAt)}${day ? ` (za ${Number(day[3])}.${day[2]})` : ''}`
    : 'jeszcze żaden nie wyszedł';
  const problems = [...(status.problems || [])];
  if (report.problem) problems.push(report.problem);

  const card = h('div', `card accent-${tone}`,
    h('span', 'card-title', agent.name),
    h('div', 'card-sub', [status.host, agent.agentVersion ? `wersja ${agent.agentVersion}` : null].filter(Boolean).join(' · ') || '–'),
    h('div', 'badges', badge(contact, tone)),
    kv([
      ['Ostatni kontakt', agent.lastSeenAt ? `${ago(agent.lastSeenAt)} (${when(agent.lastSeenAt)})` : '–'],
      ['Pracuje od', status.startedAt ? when(status.startedAt) : null],
      ['Konfiguracja', agent.configVersionSeen === null || agent.configVersionSeen === undefined
        ? '–' : `zna wersję ${agent.configVersionSeen} (najnowsza: ${config.configVersion})`],
      ['Raport dzienny', reportText],
      ['Klucz agenta', agent.keyFingerprint]
    ]));
  if (problems.length > 0) card.append(h('div', 'lines', ...problems.map((p) => h('div', 'problem', p))));
  return section('Agent', card);
}

function accountsSection(config) {
  if (config.accounts.length === 0) {
    const link = h('a', null, 'Konta');
    link.href = 'accounts.html';
    return section('Skrzynki', h('p', 'empty', 'Nie ma jeszcze kont – dodaj je w zakładce ', link, '.'));
  }
  const reported = new Map((config.agent?.status?.accounts || []).map((a) => [a.address.toLowerCase(), a]));
  const cards = config.accounts.map((account) => accountCard(account, reported.get(account.address.toLowerCase()), config));
  const stamp = config.agent?.lastSeenAt ? h('p', 'muted small', `Stan kont z ${when(config.agent.lastSeenAt)} (ostatni kontakt agenta).`) : null;
  return section('Skrzynki', h('div', 'cards', ...cards), stamp);
}

function accountCard(account, status, config) {
  const password = passwordState(account.password, config.agent);
  let tone = 'green';
  if (!account.enabled) tone = 'grey';
  else if (status?.lastError || password.tone === 'red') tone = 'red';
  else if (!status || password.tone === 'amber') tone = 'amber';

  const mode = status?.mode || (account.idle ? `IDLE, pełne sprawdzenie co ${account.intervalMinutes} min` : `co ${account.intervalMinutes} min`);
  const card = h('div', `card accent-${tone}`, h('span', 'card-title', account.address), h('div', 'card-sub', mode));
  const badges = h('div', 'badges');
  if (!account.enabled) badges.append(badge('wyłączone', 'grey'));
  if (password.tone !== 'green') badges.append(badge(`hasło: ${password.text}`, password.tone));
  if (badges.childElementCount > 0) card.append(badges);

  if (!account.enabled) {
    card.append(h('div', 'lines', h('div', 'muted', 'Agent nie sprawdza tego konta.')));
    return card;
  }
  if (!status) {
    card.append(h('div', 'lines', h('div', 'warning', 'Agent jeszcze nie zgłosił stanu tego konta (dostanie je przy najbliższym kontakcie).')));
    return card;
  }

  card.append(h('div', 'metrics',
    metric('Przeniesione', status.movedToday),
    metric('Próbne', status.testToday),
    metric('Oznaczone', status.markedToday),
    metric('Błędy', status.errorsToday, status.errorsToday > 0)));
  const lines = h('div', 'lines',
    h('div', null, `Ostatnie sprawdzenie: ${when(status.lastCheck)}${status.lastSuccess && status.lastSuccess !== status.lastCheck ? `, ostatnie udane: ${when(status.lastSuccess)}` : ''}`));
  if (status.lastError) {
    lines.append(h('div', 'problem', status.lastError));
    if (status.failingSince) {
      lines.append(h('div', 'problem', `Od ${when(status.failingSince)}, ${status.failures} ${plural(status.failures, 'próba', 'próby', 'prób')} z rzędu.`));
    }
    if (/logowanie odrzucone/i.test(status.lastError)) {
      lines.append(h('div', 'warning', 'Sprawdź hasło i czy w ustawieniach skrzynki (poczta.o2.pl) jest włączony dostęp IMAP – ' +
        'bez niego o2 odrzuca logowanie tak samo jak przy złym haśle.'));
    }
  }
  card.append(lines);
  return card;
}

function metric(label, value, bad) {
  return h('div', null, h('div', 'metric-label', label), h('div', bad ? 'metric-value ink-red' : 'metric-value', value ?? 0));
}

function rulesSection(config) {
  const count = (mode) => config.rules.filter((r) => r.mode === mode).length;
  const active = count('active');
  const test = count('test');
  const off = count('off');
  const link = h('a', null, 'Reguły');
  link.href = 'rules.html';
  const text = config.rules.length === 0
    ? 'Nie ma jeszcze reguł. '
    : `${active} ${plural(active, 'aktywna', 'aktywne', 'aktywnych')}, ${test} ${plural(test, 'próbna', 'próbne', 'próbnych')}, ` +
      `${off} ${plural(off, 'wyłączona', 'wyłączone', 'wyłączonych')}. `;
  return section('Reguły', h('p', null, text, 'Zmiany w zakładce ', link, '.'));
}
