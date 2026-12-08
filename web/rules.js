// Zakładka Reguły: instancje reguł (globalne – wszystkie konta). Formularz powstaje z katalogu definicji, który publikuje
// agent (owner_config.definitions); baza sprawdza parametry tymi samymi zasadami co program. Nowa reguła startuje jako
// próbna (decyzja 2026-12-08): raport pokazuje, co by wycięła, a tryb zmienia się jednym kliknięciem.

import { start } from './shell.js';
import { h, kv } from './format.js';
import { ACTION_LABEL, definitionOf, loadConfig, MODE_LABEL, MODES, MODE_TONE, parameterSummary, save, visibleText } from './model.js';
import {
  button, confirmingButton, errorBox, field, form, input, intInput, intValue, linesValue, listValue, noteBox, select, submitButton, textarea
} from './ui.js';

const MODE_ORDER = { active: 0, test: 1, off: 2 };

start(async (cloud, main) => {
  const state = { config: await loadConfig(cloud) };
  const render = () => main.replaceChildren(...build(cloud, state, render));
  render();
});

function build(cloud, state, render) {
  const { config } = state;
  const parts = [
    h('h1', null, 'Reguły'),
    h('p', null, 'Reguły działają na wszystkich kontach. Aktywna przenosi pasującą wiadomość do Spam (albo oznacza stare jako ' +
      'przeczytane), próbna tylko trafia do raportu jako „byłoby wycięte”, wyłączona nic nie robi. Najpierw sprawdzane są ' +
      `aktywne, potem próbne. Po każdej zmianie agent raz przegląda wiadomości z ostatnich ${config.settings.lookBackDays} dni.`)
  ];
  if (config.definitions.length === 0) {
    parts.push(noteBox('Agent nie przysłał jeszcze katalogu reguł – pojawi się przy pierwszym kontakcie zarejestrowanego agenta.', 'amber'));
  }

  const rules = [...config.rules].sort((a, b) =>
    MODE_ORDER[a.mode] - MODE_ORDER[b.mode] || a.name.localeCompare(b.name, 'pl'));
  parts.push(rules.length === 0
    ? h('p', 'empty', 'Nie ma jeszcze reguł.')
    : h('div', 'cards', ...rules.map((rule) => ruleCard(cloud, state, rule, render))));

  if (config.definitions.length > 0) parts.push(addPanel(cloud, state, render));
  return parts;
}

function ruleCard(cloud, state, rule, render) {
  const definition = definitionOf(state.config, rule.definition);
  const card = h('div', `card accent-${MODE_TONE[rule.mode]}`,
    h('span', 'card-title', rule.name),
    h('div', 'definition', definition
      ? `${definition.name} – ${ACTION_LABEL[definition.action] || definition.action}`
      : `Rodzaj „${rule.definition}” nieznany agentowi – reguła jest pomijana.`));

  const error = errorBox('');
  const modes = h('div', 'modes');
  modes.setAttribute('role', 'group');
  modes.setAttribute('aria-label', 'Tryb reguły');
  for (const [mode, label] of MODES) {
    const choice = button(label, `small mode-${mode}`, async () => {
      if (mode === rule.mode) return;
      for (const b of modes.querySelectorAll('button')) b.disabled = true;
      error.hidden = true;
      try {
        await save(cloud, state, 'owner_rule_mode', { p_id: rule.id, p_mode: mode }, `Reguła „${rule.name}” – ${label}.`);
        render();
      } catch (failure) {
        error.textContent = failure.message;
        error.hidden = false;
        for (const b of modes.querySelectorAll('button')) b.disabled = false;
      }
    });
    choice.setAttribute('aria-pressed', String(mode === rule.mode));
    modes.append(choice);
  }
  card.append(modes, error, kv([...parameterSummary(definition, rule.parameters), ['Notatka', rule.note]]));

  if (definition) {
    card.append(h('details', 'editor', h('summary', null, 'Zmień'), ruleForm(cloud, state, definition, rule, render)));
  }
  card.append(h('div', 'card-actions', confirmingButton('Usuń regułę', `Usunąć regułę „${rule.name}”?`, 'Tak, usuń', async () => {
    await save(cloud, state, 'owner_rule_delete', { p_id: rule.id }, `Usunięto regułę „${rule.name}”.`);
    render();
  })));
  return card;
}

function addPanel(cloud, state, render) {
  const options = [['', '— wybierz rodzaj reguły —'], ...state.config.definitions.map((d) => [d.id, d.name])];
  const kind = select(options, '');
  const slot = h('div');
  kind.addEventListener('change', () => {
    const definition = definitionOf(state.config, kind.value);
    slot.replaceChildren(definition ? ruleForm(cloud, state, definition, null, render) : '');
  });
  const panel = h('details', 'add', h('summary', null, 'Dodaj regułę'), h('div', 'field', kind), slot);
  if (state.config.rules.length === 0) panel.open = true;
  return panel;
}

/** Pole formularza dla parametru definicji: { element, read() } – read rzuca błąd z etykietą. */
function parameterField(parameter, value) {
  const label = parameter.label;
  switch (parameter.kind) {
    case 'text': {
      const control = input('text', 'off', { value: value ?? '', spellcheck: false });
      const element = field(label, control, 'Dokładnie szukany fragment, bez cudzysłowów. Spacje na początku i końcu też się liczą.');
      // Podgląd na żywo: spacje na brzegach widoczne jako ␣ (przykład z reklam o2: nazwa nadawcy kończy się na „␣/o2”).
      const preview = h('div', 'muted small');
      const show = () => {
        preview.textContent = control.value === ''
          ? ''
          : `Szukany tekst: „${visibleText(control.value)}”${/^ | $/.test(control.value) ? ' (␣ = spacja)' : ''}`;
      };
      control.addEventListener('input', show);
      show();
      element.append(preview);
      return {
        element,
        read: () => {
          if (control.value.trim() === '') throw new Error(`${label}: wpisz tekst.`);
          return control.value;
        }
      };
    }
    case 'address': {
      const control = input('email', 'off', { value: value ?? '', spellcheck: false });
      return { element: field(label, control), read: () => control.value.trim().toLowerCase() };
    }
    case 'text-list': {
      const control = textarea(Array.isArray(value) ? value.join('\n') : '', 5);
      return {
        element: field(label, control, 'Jeden tekst w wierszu; spacje na brzegach się liczą.'),
        read: () => linesValue(control)
      };
    }
    case 'address-list': {
      const control = textarea(Array.isArray(value) ? value.join('\n') : '', 6);
      return { element: field(label, control, 'Jeden adres w wierszu (albo po przecinku).'), read: () => listValue(control) };
    }
    case 'domain-list': {
      const control = textarea(Array.isArray(value) ? value.join('\n') : '', 6);
      return {
        element: field(label, control, 'Jedna domena w wierszu, np. przyklad.pl – obejmuje też poddomeny (wolno „@przyklad.pl”).'),
        read: () => listValue(control)
      };
    }
    case 'days': {
      const control = intInput(value ?? 7, 1, 3650);
      return { element: field(label, control), read: () => intValue(control, label) };
    }
    default:
      return {
        element: errorBox(`${label}: rodzaj parametru „${parameter.kind}” – strona go nie zna (nowszy agent?).`),
        read: () => {
          throw new Error(`${label}: strona nie umie tego zapisać – odśwież ją (nowa wersja panelu).`);
        }
      };
  }
}

function ruleForm(cloud, state, definition, rule, render) {
  const name = input('text', 'off', { value: rule?.name || '', placeholder: definition.name, maxLength: 100 });
  const fields = definition.parameters.map((p) => ({ name: p.name, ...parameterField(p, rule?.parameters?.[p.name]) }));
  const mode = select(MODES, rule?.mode || 'test');
  const noteField = textarea(rule?.note, 2);

  const children = [
    h('p', 'muted small', definition.description),
    field('Nazwa', name, 'Pokazywana w raporcie dziennym.'),
    ...fields.map((f) => f.element),
    field('Tryb', mode, rule ? null : 'Nowa reguła najlepiej jako próbna: raport pokaże, co by wycięła.'),
    field('Notatka', noteField)
  ];
  return form(children, submitButton(rule ? 'Zapisz' : 'Dodaj regułę'), async () => {
    const nameValue = name.value.trim() || definition.name;
    const parameters = {};
    for (const f of fields) parameters[f.name] = f.read();
    const payload = { name: nameValue, mode: mode.value, parameters, note: noteField.value.trim() || null };
    if (rule) payload.id = rule.id;
    else payload.definition = definition.id;
    await save(cloud, state, 'owner_rule_save', { p: payload }, rule ? `Zapisano regułę „${nameValue}”.` : `Dodano regułę „${nameValue}” (${MODE_LABEL[mode.value]}).`);
    render();
  });
}

