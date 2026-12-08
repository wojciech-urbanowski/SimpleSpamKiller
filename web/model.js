// Wspólne dla zakładek: konfiguracja z owner_config, zapis z wersją (każda zmiana od razu – decyzja 2026-12-08), opis
// trybów reguł, stanu haseł i tego, kiedy zmiana dotrze do agenta (agent pyta o konfigurację co pollMinutes).

import { ago, h, now, syncClock, when } from './format.js';
import { banner } from './shell.js';

export const MODES = [['active', 'aktywna'], ['test', 'próbna'], ['off', 'wyłączona']];
export const MODE_LABEL = Object.fromEntries(MODES);
export const MODE_TONE = { active: 'green', test: 'amber', off: 'grey' };
export const PROVIDERS = [['o2', 'o2.pl']];
export const ACTION_LABEL = { 'move-to-spam': 'przenosi do Spam', 'mark-read': 'oznacza jako przeczytane' };

export async function loadConfig(cloud) {
  const config = await cloud.rpc('owner_config');
  syncClock(config.serverTime);
  return config;
}

/** Czy i kiedy agent pozna bieżącą wersję konfiguracji: { text, tone }. */
export function delivery(config) {
  const agent = config.agent;
  const poll = config.settings.pollMinutes;
  if (!agent) return { text: 'Nie ma zarejestrowanego agenta – konfiguracja czeka w chmurze (Ustawienia → Agent).', tone: 'amber' };
  if (agent.configVersionSeen === config.configVersion) {
    return { text: `Agent ma najnowszą konfigurację (wersja ${config.configVersion}).`, tone: 'green' };
  }
  if (!agent.lastSeenAt) return { text: 'Agent jeszcze się nie zgłosił – konfigurację dostanie przy pierwszym połączeniu.', tone: 'amber' };
  const due = new Date(new Date(agent.lastSeenAt).getTime() + poll * 60_000);
  if (due < new Date(now().getTime() - 5 * 60_000)) {
    return { text: `Zmiany czekają na agenta – ostatni kontakt ${ago(agent.lastSeenAt)}, a zgłasza się co ${poll} min.`, tone: 'amber' };
  }
  return { text: `Zmiany dotrą do agenta ok. ${when(due.toISOString())} (pyta o konfigurację co ${poll} min).`, tone: 'grey' };
}

/**
 * Zapis funkcją owner_* z wersją, którą strona widziała; potem świeża konfiguracja do state.config i baner. Konflikt
 * (zmiana w innej karcie albo importem) – błąd z prośbą o odświeżenie, pokazywany przy formularzu.
 */
export async function save(cloud, state, name, args, message) {
  const result = await cloud.rpc(name, { p_version: state.config.configVersion, ...args });
  state.config = await loadConfig(cloud);
  const info = delivery(state.config);
  banner(`${message} ${info.text}`, 'green');
  return result;
}

/** Stan hasła (owner_config: null albo { key, setAt, current }): { text, tone }. */
export function passwordState(state, agent) {
  if (!state) return { text: 'brak hasła – wpisz je', tone: 'red' };
  if (state.current) return { text: `ustawione ${when(state.setAt)}`, tone: 'green' };
  if (!agent) return { text: `zaszyfrowane kluczem ${state.key} – agent nie jest zarejestrowany`, tone: 'amber' };
  return { text: `zaszyfrowane innym kluczem (${state.key}) – wpisz je ponownie`, tone: 'red' };
}

/** Spacje na brzegach tekstu widoczne (␣) – w regułach się liczą. */
export function visibleText(text) {
  const match = /^( *)(.*?)( *)$/s.exec(text);
  return '␣'.repeat(match[1].length) + match[2] + '␣'.repeat(match[3].length);
}

export function definitionOf(config, id) {
  return config.definitions.find((d) => d.id === id) || null;
}

/** Wartości parametrów reguły do karty: [etykieta, element]. */
export function parameterSummary(definition, parameters) {
  if (!definition) return [['Parametry', JSON.stringify(parameters)]];
  return definition.parameters.map((parameter) => {
    const value = parameters?.[parameter.name];
    if (Array.isArray(value)) {
      const shown = value.slice(0, 8).map((item) => (parameter.kind === 'text-list' ? `„${visibleText(item)}”` : item));
      const more = value.length > 8 ? ` i ${value.length - 8} więcej` : '';
      return [parameter.label, `${shown.join(', ')}${more}`];
    }
    if (parameter.kind === 'text' && typeof value === 'string') return [parameter.label, h('code', null, visibleText(value))];
    return [parameter.label, value === undefined || value === null ? '–' : String(value)];
  });
}

/** Sekcja z nagłówkiem. */
export function section(title, ...children) {
  return h('section', null, h('h2', null, title), ...children);
}
