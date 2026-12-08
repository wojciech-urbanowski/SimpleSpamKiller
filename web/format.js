// Wspólne narzędzia stron (z Glebosaurusa): składanie elementów, zegar serwera, formaty czasu, plakietki. Dane trafiają
// na stronę wyłącznie jako tekst (textContent / append(string)), nigdy jako HTML.

export const $ = (id) => document.getElementById(id);

const timeFmt = new Intl.DateTimeFormat('pl-PL', { hour: '2-digit', minute: '2-digit' });
export const dateFmt = new Intl.DateTimeFormat('pl-PL', { day: 'numeric', month: 'numeric' });

let skewMs = 0;   // zegar bazy minus zegar przeglądarki

/** Ustawia przesunięcie zegara według czasu bazy (ISO). */
export function syncClock(serverNowIso) {
  if (serverNowIso) skewMs = new Date(serverNowIso) - Date.now();
}

/** „Teraz” według zegara bazy. */
export const now = () => new Date(Date.now() + skewMs);

export function h(tag, cls, ...children) {
  const element = document.createElement(tag);
  if (cls) element.className = cls;
  for (const child of children) {
    if (child === null || child === undefined || child === false) continue;
    element.append(child instanceof Node ? child : String(child));
  }
  return element;
}

function sameDay(a, b) {
  return a.getFullYear() === b.getFullYear() && a.getMonth() === b.getMonth() && a.getDate() === b.getDate();
}

/** „14:05”, „wczoraj 14:05”, „jutro 14:05” albo „13.11 14:05”. */
export function when(iso) {
  if (!iso) return '–';
  const date = new Date(iso);
  const time = timeFmt.format(date);
  const today = now();
  if (sameDay(date, today)) return time;
  const yesterday = new Date(today);
  yesterday.setDate(today.getDate() - 1);
  if (sameDay(date, yesterday)) return `wczoraj ${time}`;
  const tomorrow = new Date(today);
  tomorrow.setDate(today.getDate() + 1);
  if (sameDay(date, tomorrow)) return `jutro ${time}`;
  return `${dateFmt.format(date)} ${time}`;
}

export function ago(iso) {
  if (!iso) return '–';
  const seconds = (now() - new Date(iso)) / 1000;
  if (seconds < 60) return 'przed chwilą';
  const minutes = Math.round(seconds / 60);
  if (minutes < 90) return `${minutes} min temu`;
  const hours = Math.round(minutes / 60);
  if (hours < 48) return `${hours} godz. temu`;
  return `${Math.round(hours / 24)} dni temu`;
}

/** Minuty od chwili (ISO) według zegara bazy; null bez chwili. */
export function minutesSince(iso) {
  return iso ? (now() - new Date(iso)) / 60000 : null;
}

export function plural(n, one, few, many) {
  if (n === 1) return one;
  const lastTwo = n % 100;
  const last = n % 10;
  return last >= 2 && last <= 4 && (lastTwo < 12 || lastTwo > 14) ? few : many;
}

export function badge(text, tone) {
  return h('span', `badge tone-${tone}`, text);
}

export function kv(pairs) {
  const list = h('dl', 'kv');
  for (const [key, value] of pairs) {
    if (value === null || value === undefined) continue;
    list.append(h('dt', null, key), h('dd', null, value));
  }
  return list;
}
